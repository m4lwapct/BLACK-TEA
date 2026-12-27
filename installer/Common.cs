// BLACK-TEA | GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

static class Product {
    internal const string Id = "BLACK-TEA", Launcher = "BLACK-TEA.exe", RemoveExe = "Uninstall.exe";
    internal static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
#if FIXTURE
    internal static readonly string Sandbox = Environment.GetEnvironmentVariable("TEA_FIXTURE_ROOT");
    internal static string Root = Path.Combine(Sandbox, @"Programs\BLACK-TEA");
    internal static readonly string Start = Path.Combine(Sandbox, "Start", Id+".lnk");
    internal static readonly string Desktop = Path.Combine(Sandbox, "Desktop", Id+".lnk");
#else
    internal static string Root = RegisteredRoot();
    static string RegisteredRoot() {
        string saved=Registry.GetValue(@"HKEY_CURRENT_USER\"+Key,"InstallLocation",null) as string;
        if(!String.IsNullOrEmpty(saved) && Path.IsPathRooted(saved) && String.Equals(Path.GetFileName(saved),Id,StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(saved,RemoveExe)))return Path.GetFullPath(saved);
        return Path.Combine(Local,"Programs",Id);
    }
    internal static readonly string Start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),Id+".lnk");
    internal static readonly string Desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Id+".lnk");
#endif
    internal const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BLACK-TEA";
    internal static void ChooseRoot(string directory) {
        if(String.IsNullOrWhiteSpace(directory)||!Path.IsPathRooted(directory))throw new IOException("Select a local folder.");
        string path=Path.GetFullPath(directory);
        if(path.Length<3 || path[1]!=':' || path[2]!='\\')throw new IOException("Select a local drive.");
        if(path.Length>3)path=path.TrimEnd('\\');
        if(!String.Equals(Path.GetFileName(path),Id,StringComparison.OrdinalIgnoreCase))path=Path.Combine(path,Id);
        if(path.Length>174 || File.Exists(path))throw new IOException("Choose a shorter, available folder.");
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)Plain(dir.FullName);
        if(String.Equals(path,Path.Combine(Local,Id),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a folder outside the BLACK-TEA settings directory.");
        Root=path;
    }
    internal static string Target {get {return Path.Combine(Root,Launcher);}}
    internal static Stream Resource(string name) {
        var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if(stream==null)throw new IOException("Missing setup resource: "+name);
        return stream;
    }
    internal static string Hash(Stream stream) {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
    internal static bool Matches(string path,string hash) {
        if(!File.Exists(path))return false;
        using(var stream=File.OpenRead(path))return Hash(stream)==hash;
    }
    internal static void Plain(string path) {
        if((File.Exists(path)||Directory.Exists(path)) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Setup cannot follow a link at "+path);
    }
    internal static string Resolve(string root,string relative) {
        string path=root;
        Plain(path);
        foreach(string part in relative.Split('\\','/')) {
            if(part==""||part==".."||part=="."||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new IOException("Invalid package path.");
            path=Path.Combine(path,part);
            Plain(path);
        }
        return path;
    }
    // Both programs carry their own immutable release manifest.
    internal static Dictionary<string,string> Manifest(string resource) {
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using(var r=new StreamReader(Resource(resource))) {
            for(string line;(line=r.ReadLine())!=null;) files.Add(line.Substring(65),line.Substring(0,64));
        }
        return files;
    }
    internal static void CheckIdle() {
        foreach(var name in new[]{"BLACK-TEA","black-tea-core"}) {
            foreach(var p in Process.GetProcessesByName(name))
                using(p) {if(!p.HasExited)throw new IOException("Close BLACK-TEA and the game, then try again.");}
        }
        Plain(Root);
    }
    internal static void Shortcut(string file,bool remove) {
        var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic wsh=shell;
        if(!File.Exists(file) && remove)return;
        if(!remove)Directory.CreateDirectory(Path.GetDirectoryName(file));
        Plain(file);
        dynamic link=wsh.CreateShortcut(file);
        if(File.Exists(file) && !String.Equals(link.TargetPath,Target,StringComparison.OrdinalIgnoreCase))return;
        if(remove){File.Delete(file);return;}
        link.TargetPath=Target;link.WorkingDirectory=Root;
        link.Description="Launch BLACK-TEA";link.IconLocation=Target+",0";link.Save();
    }
    internal static void Register(bool remove) {
#if FIXTURE
        var stub=Path.Combine(Sandbox,"registration.txt");
        if(remove)File.Delete(stub);else File.WriteAllText(stub,Build.Version);
#else
        if(remove) {
            if(String.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\"+Key,"InstallLocation",null) as string,Root,StringComparison.OrdinalIgnoreCase))
                Registry.CurrentUser.DeleteSubKey(Key,false);
            return;
        }
        using(var k=Registry.CurrentUser.CreateSubKey(Key)) {
            k.SetValue("DisplayName",Id);k.SetValue("DisplayVersion",Build.Version);
            k.SetValue("DisplayIcon",Target);k.SetValue("InstallLocation",Root);
            k.SetValue("UninstallString","\""+Path.Combine(Root,RemoveExe)+"\"");
            k.SetValue("NoModify",1);k.SetValue("NoRepair",1);
        }
#endif
    }
    internal static void RemoveFiles() {
        CheckIdle();
        var dirs=new HashSet<string>();
        var files=Manifest("release");
        foreach(var pair in Manifest("runtime"))files.Add(pair.Key,pair.Value);
        foreach(var pair in files) {
            var path=Resolve(Root,pair.Key);
            if(!Matches(path,pair.Value))continue;
            File.Delete(path);
            for(string dir=Path.GetDirectoryName(path);dir!=Root;dir=Path.GetDirectoryName(dir))dirs.Add(dir);
        }
        foreach(string dir in dirs.OrderByDescending(x=>x.Length))
            if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
        Shortcut(Start,true);Shortcut(Desktop,true);
        Register(true);
    }
}
