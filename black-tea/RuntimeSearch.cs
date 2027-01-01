// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Diagnostics;
using System.Windows;

namespace BlackTea;

// No DLL is loaded during discovery. Accept the same versions as Engine.Prepare,
// keep provider groups together and re-check the staged bytes before committing.
internal static class RuntimeSearch
{
    internal record Match(string Id,string Directory);
    static readonly EnumerationOptions Options=new() {
        IgnoreInaccessible=true, AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Offline
    };

    static IEnumerable<string> Roots(Preferences p)
    {
        yield return p.Runtime;
        yield return p.Game;
        yield return Preferences.Vodka;
        yield return Path.Combine(Preferences.Local,"larp");
        yield return Path.Combine(Preferences.Local,"Programs");
        yield return Path.Combine(Preferences.Local,"BLACK-TEA");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        // Only look at related sibling installations, never recurse into the entire parent drive.
        var parent=Directory.GetParent(Path.TrimEndingDirectorySeparator(Engine.Bin));
        if(parent!=null)foreach(var path in Subdirs(parent.FullName)) {
            var name=Path.GetFileName(path);
            if(new[]{"black-tea","tequila","vodka","larp","clancy"}.Any(n=>name.Contains(n,StringComparison.OrdinalIgnoreCase)))
                yield return path;
        }
        foreach(var program in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}) {
            string path=Environment.GetFolderPath(program);
            foreach(var sub in new[]{@"Steam\steamapps\common","Epic Games","NVIDIA Corporation","GOG Galaxy","Ubisoft"})
                yield return Path.Combine(path,sub);
        }
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))
            foreach(var sub in new[]{@"SteamLibrary\steamapps\common","Games","XboxGames","Epic Games","GOG Games"})
                yield return Path.Combine(drive.Name,sub);
    }

    static IEnumerable<string> Subdirs(string path)
    {
        try {return Directory.GetDirectories(path,"*",Options);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return [];}
    }

    static bool Safe(string path) => !path.StartsWith(@"\\",StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)!=Path.TrimEndingDirectorySeparator(path) &&
        Directory.Exists(path) && (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0;

    static IEnumerable<(string Name,string Relative,string Hash)> Files(string id) {
        if(id=="DLSSNR") {
            yield return (Path.GetFileName(Engine.NrFile),Engine.NrFile,Engine.NrHash);
            yield break;
        }
        var pkg=RuntimePackages.Catalog[id];
        foreach(var item in pkg.Files.Where(f=>f.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)))
            yield return (item.Name,Path.Combine(pkg.Folder,item.Name.Replace('/','\\')),item.Hash);
    }

    static bool ValidGroup(string id,string dir,CancellationToken cancel) {
        string? version=null;
        bool any=false;
        foreach(var f in Files(id)) {
            cancel.ThrowIfCancellationRequested();
            string src=Path.Combine(dir,f.Name);
            if(!File.Exists(src) || (File.GetAttributes(src)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0 ||
                !Engine.Accept(src,f.Relative,f.Hash))return false;
            if(id=="Streamline" && f.Name.StartsWith("sl.")) {
                string v=FileVersionInfo.GetVersionInfo(src).FileVersion??"";
                version??=v;
                if(v!=version)return false;
            }
            any=true;
        }
        return any;
    }

    internal static List<Match> Find(IEnumerable<string> roots,IEnumerable<string> ids,
        CancellationToken cancel,IProgress<string>? progress=null)
    {
        var missing=ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result=new List<Match>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue=new Queue<(string Path,int Depth)>();
        foreach(var path in roots)if(!string.IsNullOrWhiteSpace(path))queue.Enqueue((path,0));
        while(missing.Count>0 && queue.TryDequeue(out var item)) {
            cancel.ThrowIfCancellationRequested();
            try {
                if(!Safe(item.Path))continue;
                var dir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.Path));
                if(!seen.Add(dir))continue;
                if(seen.Count%250==0)progress?.Report($"Searching {seen.Count:N0} folders • {result.Count} packages found");
                foreach(var id in missing.ToArray()) {
                    if(!ValidGroup(id,dir,cancel))continue;
                    result.Add(new(id,dir));
                    missing.Remove(id);
                }
                if(item.Depth>=9)continue;
                foreach(var sub in Subdirs(dir)) {
                    if(Path.GetFileName(sub).ToLowerInvariant() is "cache" or "shadercache" or "node_modules" or ".git" or "pipelines")continue;
                    queue.Enqueue((sub,item.Depth+1));
                }
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) {}
        }
        return result;
    }

    internal static List<Match> Discover(Preferences p,Gpu gpu,CancellationToken cancel,IProgress<string> progress)
    {
        var ids=RuntimePackages.Missing(p,gpu,true).ToList();
        if(gpu.IsRtx) {
            if(!RuntimePackages.Ready(p.Runtime,"DLSSRR") && !ids.Contains("DLSSRR"))ids.Add("DLSSRR");
            if(!Engine.Installed(p.Runtime,Engine.NrFile))ids.Add("DLSSNR");
            // Local optional models need a verified base in the same output folder.
            if(ids.Any(i=>i is "DLSSRR" or "DLSSNR") && !RuntimePackages.Ready("","DLSS"))ids.Add("DLSS");
        }
        var found=Find(Roots(p),ids,cancel,progress);
        if(!found.Any(m=>m.Id=="DLSS") && !RuntimePackages.Ready("","DLSS"))
            found.RemoveAll(m=>m.Id is "DLSSRR" or "DLSSNR");
        return found;
    }

    internal static void Import(IEnumerable<Match> matches,string root,CancellationToken cancel)
    {
        var stage=Directory.CreateTempSubdirectory("tea-local-");
        var pending=new List<(string Source,string Target)>();
        try {
            foreach(var match in matches) {
                var dir=Path.Combine(stage.FullName,match.Id);
                foreach(var f in Files(match.Id)) {
                    cancel.ThrowIfCancellationRequested();
                    var temp=Path.Combine(dir,f.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                    File.Copy(Path.Combine(match.Directory,f.Name),temp);
                    pending.Add((temp,Path.Combine(root,f.Relative)));
                }
                if(!ValidGroup(match.Id,dir,cancel))throw new InvalidDataException(match.Id+" failed verification.");
            }
            cancel.ThrowIfCancellationRequested();
            RuntimePackages.Commit(pending);
        } finally {try{stage.Delete(true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}

public partial class MainWindow
{
    async void SearchPc_Click(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        using var source=new CancellationTokenSource();
        try {
            CheckIdle();
            Block(true);
            setupCancellation=source;
            CancelPackages.Visibility=Visibility.Visible;
            Status.MaxWidth=520;
            Status.Text="Searching game libraries and installed runtimes…";
            var progress=new Progress<string>(s=>{if(setupCancellation==source)Status.Text=s;});
            var snapshot=prefs;
            var found=await Task.Run(()=>RuntimeSearch.Discover(snapshot,gpu,source.Token,progress));
            source.Token.ThrowIfCancellationRequested();
            if(found.Count==0) {
                Status.Text="No additional compatible DLLs found. Try Download from GitHub or Use local runtimes.";
                return;
            }
            if(!Confirm("Copy verified DLLs into BLACK-TEA? Original folders stay unchanged. Existing files in these packages may be replaced.\n\n"+
                string.Join("\n",found.Select(m=>m.Id+"  •  "+m.Directory)))) {
                Status.Text="No files copied.";return;
            }
            CheckIdle();
            Status.Text="Verifying and copying graphics DLLs…";
            await Task.Run(()=>RuntimeSearch.Import(found,Engine.Bin,source.Token));
            packageKey=null;
            SyncFeatures();
            Describe();
            Status.Text="Installed "+string.Join(", ",found.Select(m=>m.Id))+" from this PC.";
        } catch(OperationCanceledException) when(source.IsCancellationRequested) {
            Status.Text="Search cancelled.";
        } catch(Exception ex){ShowError(ex);}
        finally {
            setupCancellation=null;
            CancelPackages.Visibility=Visibility.Collapsed;
            Status.MaxWidth=665;
            Block(false);
        }
    }
}
