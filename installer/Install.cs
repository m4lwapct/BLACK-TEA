// BLACK-TEA | GPL-3.0-or-later
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static class Install {
    internal static readonly Dictionary<string,string> Runtime=Product.Manifest("runtime");
    internal static string Uninstaller {get {return Path.Combine(Product.Root,Product.RemoveExe);}}
    internal static bool Existing {get {return File.Exists(Uninstaller);}}
    internal static bool HasDesktop {
        get {
            var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"dotnet\shared\Microsoft.WindowsDesktop.App");
            return Directory.Exists(dir)&&Directory.GetDirectories(dir,"8.0.*").Any(p=>File.Exists(Path.Combine(p,"PresentationFramework.dll")));
        }
    }
    internal static bool HasVC {get {return Object.Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64","Installed",0),1);}}
    internal static string Gpu() {
        var devices=new List<string>();
        try {
        using(var cards=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}")) {
            if(cards!=null)foreach(string n in cards.GetSubKeyNames().Where(s=>s.Length==4&&Char.IsDigit(s[0])))
                using(var card=cards.OpenSubKey(n)) {
                    string label=card==null?null:card.GetValue("DriverDesc") as string;
                    if(!String.IsNullOrEmpty(label))devices.Add(label);
                }
        }
        }catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
        return devices.OrderByDescending(n=>n.Contains("RTX")?2:n.Contains("Radeon RX")?1:0).FirstOrDefault()??"Detected at first launch";
    }
    internal static readonly string VodkaHome=Path.Combine(Product.Roaming,"app.skuza.vodka");
    internal static readonly string VodkaConfig=Path.Combine(VodkaHome,"launcher-config.json");
    static string ReadFolder(string file,string key,bool vodka) {
        try {
            if(!File.Exists(file)||new FileInfo(file).Length>1048576)return null;
            var dict=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(file));
            if(vodka)dict=(Dictionary<string,object>)dict["paths"];
            string s=dict[key] as string;
            if(vodka)s=Path.GetDirectoryName(s);
            if(!String.IsNullOrEmpty(s)&&s.Length>2&&s[1]==':'&&s[2]=='\\'&&Directory.Exists(s))return s;
        }catch(Exception){}
        return null;
    }
    static bool ReadableMatch(string path,string hash) {
        try {return Product.Matches(path,hash);}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    internal static string[] Missing(string gpu) {
        string source=ReadFolder(Path.Combine(Product.Local,@"BLACK-TEA\launcher.json"),"Runtime",false)??ReadFolder(VodkaConfig,"larpExe",true);
        var packages=new List<string>();
        foreach(string package in gpu.Contains("RTX")?new[]{"D3D12","DLSS","Streamline"}:new[]{"D3D12"}) {
            var dlls=Runtime.Where(x=>x.Key.StartsWith(package+"\\",StringComparison.OrdinalIgnoreCase)&&x.Key.EndsWith(".dll"));
            if(!new[]{Product.Root,source}.Any(dir=>dir!=null && dlls.All(x=>ReadableMatch(Path.Combine(dir,x.Key),x.Value))))
                packages.Add(package);
        }
        return packages.ToArray();
    }
    internal static void Extract(string stage,Action<int,string> progress) {
        var manifest=Product.Manifest("release");
        using(var data=Product.Resource("portable")) {
            if(Product.Hash(data)!=Build.PackageHash)throw new IOException("Package checksum mismatch. Download a fresh copy.");
            data.Position=0;
            using(var zip=new ZipArchive(data,ZipArchiveMode.Read)) {
                int i=0;
                foreach(var entry in zip.Entries) {
                    var path=entry.FullName.Substring(entry.FullName.IndexOf('/')+1).Replace('/','\\');
                    string hash;
                    if(!manifest.TryGetValue(path,out hash))throw new IOException("Unexpected file in package.");
                    var dest=Product.Resolve(stage,path);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using(var output=File.Open(dest,FileMode.CreateNew,FileAccess.Write))
                    using(var input=entry.Open())input.CopyTo(output);
                    if(!Product.Matches(dest,hash))throw new IOException("Failed verification: "+path);
                    manifest.Remove(path);
                    if(++i%8==0)progress(5+i*30/zip.Entries.Count,"Verifying files   "+i+" / "+zip.Entries.Count);
                }
            }
        }
        if(manifest.Count!=0)throw new IOException("Incomplete archive.");
        string remove=Path.Combine(stage,Product.RemoveExe);
        using(var data=Product.Resource("remove"))
        using(var output=File.Create(remove))data.CopyTo(output);
        if(!Product.Matches(remove,Build.RemoveHash))throw new IOException("Uninstaller verification failed.");
    }

    static int Run(string app,string args,string cwd,string signedFile) {
        var info=new ProcessStartInfo(app,args){UseShellExecute=false,WorkingDirectory=cwd};
        if(app.EndsWith("powershell.exe")) {
            info.CreateNoWindow=true;
            info.EnvironmentVariables["PATH"]=Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            info.EnvironmentVariables.Remove("PSModulePath");
            if(signedFile!=null)info.EnvironmentVariables["BT_VERIFY_PATH"]=signedFile;
        }
        using(var proc=Process.Start(info)){proc.WaitForExit();return proc.ExitCode;}
    }
    static string PS {get{return Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");}}
    static void MicrosoftPackage(string dir,bool desktop) {
        string url=desktop?"https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.34/windowsdesktop-runtime-8.0.34-win-x64.exe":"https://download.visualstudio.microsoft.com/download/pr/c5d455ba-0384-409f-a5c4-c8faba4b0205/7ACA0477C32519E54D888102ECF02495C8C05F83D61858A73BF75958DDC29835/VC_redist.x64.exe";
        string output=Path.Combine(dir,desktop?"windowsdesktop-runtime.exe":"vc_redist.x64.exe");
        Download(url,output);
        using(var guard=File.Open(output,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            VerifyMicrosoft(guard,output,dir,desktop);
            int code=Run(output,"/install /passive /norestart",dir,null);
            if(code==3010)throw new IOException("Restart Windows to complete Microsoft setup, then run BLACK-TEA Setup again.");
            if(code!=0)throw new IOException("Microsoft setup returned "+code+". Install the prerequisite and try again.");
        }
    }
    internal static void VerifyMicrosoft(Stream guard,string output,string dir,bool desktop) {
            using(var sha=SHA512.Create())
                if(BitConverter.ToString(sha.ComputeHash(guard)).Replace("-","").ToLowerInvariant()!=
                   (desktop?"e5d9049668425fdf88029005b33b563cd4793d5afc6841c9b9e1622119a06466536a60cb09708e0b6d58457c1c0c49ac415decba47ec7a06ebdf828aff903f62":
                   "f4caba86cf681a2ca4f445f4ef6027ffc2f90e6dc31b97373a69c1141be7bafd1396a016418ccf7b433f61a7f43051d4123c62011f05b7bc931d02c9c2a94105"))
                    throw new IOException("Microsoft runtime checksum mismatch.");
            VerifySignature(output,dir,true);
    }
    static void VerifySignature(string file,string dir,bool microsoft) {
        string signer=microsoft?"Microsoft Corporation":"NVIDIA Corporation";
        string verify="-NoProfile -NonInteractive -Command \"Import-Module ($PSHOME+'\\Modules\\Microsoft.PowerShell.Security\\Microsoft.PowerShell.Security.psd1') -ErrorAction Stop; $s=Get-AuthenticodeSignature -LiteralPath $env:BT_VERIFY_PATH -ErrorAction Stop; if($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch '^CN="+signer+"(,|$)'){exit 1}; exit 0\"";
        if(Run(PS,verify,dir,file)!=0)throw new IOException("Signature check failed: "+Path.GetFileName(file));
    }
    static void Download(string url,string output) {
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var request=(HttpWebRequest)WebRequest.Create(url);
        request.UserAgent="BLACK-TEA Setup/"+Build.Version;
        request.Timeout=60000;request.ReadWriteTimeout=60000;
        using(var response=(HttpWebResponse)request.GetResponse()) {
            if(response.ResponseUri.Scheme!="https")throw new IOException("Rejected an insecure download.");
            using(var input=response.GetResponseStream())
            using(var target=File.Open(output,FileMode.CreateNew,FileAccess.Write))input.CopyTo(target);
        }
    }
    internal static void Graphics(string stage,string[] packages,Action<int,string> progress) {
        var list=new List<string[]>();
        using(var reader=new StreamReader(Product.Resource("downloads")))
            for(string line;(line=reader.ReadLine())!=null;)list.Add(line.Split('|'));
        int i=0;
        foreach(var pkg in packages) {
            var entries=list.Where(x=>x[0].StartsWith(pkg+"\\",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(entries.Length==0)throw new IOException("Missing graphics package manifest.");
            progress(46+(i++*13/packages.Length),"Downloading and checking "+pkg);
            ZipArchive zip=null;
            try {
                if(entries[0][3].Length>0) {
                    var path=Path.Combine(Path.GetDirectoryName(stage),pkg+".zip");
                    Download(entries[0][2],path);
                    if(!Product.Matches(path,entries[0][3]))throw new IOException("Package checksum mismatch: "+pkg);
                    zip=new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read);
                }
                foreach(var e in entries) {
                    string file=Product.Resolve(stage,e[0]);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    if(zip==null)Download(e[2]+"/"+e[1],file);
                    else {
                        var entry=zip.GetEntry(e[1]);
                        if(entry==null)throw new IOException("Missing archive entry: "+e[1]);
                        using(var input=entry.Open())
                        using(var output=File.Open(file,FileMode.CreateNew,FileAccess.Write))input.CopyTo(output);
                    }
                    if(!Product.Matches(file,Runtime[e[0]]))throw new IOException("File checksum mismatch: "+e[0]);
                    if(file.EndsWith(".dll"))VerifySignature(file,stage,pkg=="D3D12");
                }
            } finally {if(zip!=null)zip.Dispose();}
        }
    }
    internal static string Deploy(bool desktop,bool microsoft,string[] graphics,Action<int,string> progress) {
        Product.CheckIdle();
        string root=Product.Root;
        if(!Existing&&Directory.Exists(root)&&Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("This folder already contains a different installation. Keep your portable copy outside "+root);
        var parent=Path.GetDirectoryName(root);
        var temp=Path.Combine(parent,".tea-"+Guid.NewGuid().ToString("N"));
        var stage=Path.Combine(temp,"new");
        var backup=Path.Combine(temp,"backup");
        bool preserve=false;
        try {
            Directory.CreateDirectory(stage);
            progress(3,"Checking package integrity");
            Extract(stage,progress);
            if(microsoft&&!HasDesktop){progress(37,"Installing .NET 8 Desktop Runtime");MicrosoftPackage(temp,true);}
            if(microsoft&&!HasVC){progress(44,"Installing Visual C++ x64");MicrosoftPackage(temp,false);}
            if(microsoft&&(!HasDesktop||!HasVC))throw new IOException("Restart Windows and check the Microsoft prerequisites.");
            string note=null;
            if(graphics.Length>0) {
                try {Graphics(stage,graphics,progress);}
                catch(Exception e) {
                    // Nothing from an incomplete graphics download enters the payload.
                    // Existing files remain in place. The launcher can repair packages.
                    note="Installed without new graphics packages. Open BLACK-TEA and choose Install missing. "+e.Message;
                }
            }
            Product.CheckIdle();
            var payload=Product.Manifest("release");
            payload.Add(Product.RemoveExe,Build.RemoveHash);
            if(note==null)foreach(var pair in Runtime)if(File.Exists(Product.Resolve(stage,pair.Key)))payload.Add(pair.Key,pair.Value);
            var undo=new Stack<Action>();
            try {
                int count=0;
                foreach(var pair in payload) {
                    string dest=Product.Resolve(root,pair.Key), src=Product.Resolve(stage,pair.Key);
                    if(++count%10==0)progress(60+count*35/payload.Count,"Installing   "+count+" / "+payload.Count);
                    if(!Product.Matches(src,pair.Value))throw new IOException("File changed before installation.");
                    if(Product.Matches(dest,pair.Value))continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    if(File.Exists(dest)) {
                        var old=Product.Resolve(backup,pair.Key);
                        Directory.CreateDirectory(Path.GetDirectoryName(old));
                        File.Move(dest,old);
                        undo.Push(()=>File.Move(old,dest));
                    }
                    File.Move(src,dest);
                    undo.Push(()=>File.Move(dest,src));
                }
                Product.Register(false);
            } catch {
                while(undo.Count>0)try{undo.Pop()();}catch{preserve=true;}
                if(preserve)throw new IOException("Could not roll back every file. Your previous files remain at "+backup);
                throw;
            }
            progress(98,"Creating shortcuts");
            try {Product.Shortcut(Product.Start,false);Product.Shortcut(Product.Desktop,!desktop);}
            catch(Exception){return "Installed. A shortcut could not be updated. Open BLACK-TEA.exe in the install folder.";}
            return note;
        }finally {
            if(!preserve && Directory.Exists(temp) && Path.GetDirectoryName(temp)==parent && Path.GetFileName(temp).StartsWith(".tea-"))
                try {ClearStage(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static void ClearStage(string dir) {
        Product.Plain(dir);
        foreach(string file in Directory.GetFiles(dir)){Product.Plain(file);File.Delete(file);}
        foreach(string sub in Directory.GetDirectories(dir))ClearStage(sub);
        Directory.Delete(dir);
    }
}