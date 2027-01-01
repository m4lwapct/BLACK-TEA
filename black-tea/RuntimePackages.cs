// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace BlackTea;

internal static class RuntimePackages
{
    internal record Entry(string Name,string Hash,string Source);
    internal record Package(string Folder,string Url,string Archive,string Signer,Entry[] Files);
    internal static readonly Dictionary<string,Package> Catalog=ReadCatalog();
    static Dictionary<string,Package> ReadCatalog()
    {
        using var stream=typeof(RuntimePackages).Assembly.GetManifestResourceStream("BlackTea.runtimes.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,Package>>(stream)!;
    }
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromMinutes(8)};
    internal static IEnumerable<string> Select(Preferences p,Gpu gpu,bool recommended,bool shaders=false)
    {
        yield return "D3D12";
        if(shaders)yield break;
        if(gpu.IsRtx){
            if(recommended || Engine.RequiresDlss(p,false))yield return "DLSS";
            if(recommended || !p.AnrFg && p.FG>1 && p.Generator=="dlss")yield return "Streamline";
            if(p.UseRayReconstruction)yield return "DLSSRR";
            if(p.Overrides.GetValueOrDefault("frame_warp")=="on")yield return "DLSSLATEWARP";
            if(p.Pick("dlssInt8")!="")yield return "DLSSINT8";
            if(!p.AnrFg && p.FG>1 && p.UnlockerSelected && p.Pick("mfgUnlocker")=="")yield return "MFG";
        }
        if((recommended && !gpu.IsRtx) || !p.AnrEnabled && p.ActualUpscaler=="fsr" || (!p.AnrFg && p.FG>1 && p.Generator=="fsr"))yield return "FSR";
        if(!p.AnrEnabled && p.ActualUpscaler=="xess" || !p.AnrFg && p.FG>1 && p.Generator=="xess")yield return "XeSS";
        if(p.Pick("dsInput")=="sdl")yield return "SDL3";
    }

    internal static bool Ready(string root,string id)=>Engine.PackageReady(root,id,Catalog[id]);

    internal static string[] Missing(Preferences p,Gpu gpu,bool recommended,bool shaders=false) =>
        Select(p,gpu,recommended,shaders).Where(id=>!Ready(p.Runtime,id)).ToArray();

    static async Task Fetch(string url,string target,CancellationToken cancel)
    {
        if(!url.StartsWith("https://",StringComparison.OrdinalIgnoreCase))throw new IOException("HTTPS required.");
        for(int i=0;;i++) {
            try {
                using var response=await Client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,cancel);
                response.EnsureSuccessStatusCode();
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromMinutes(8));
                await using var output=new FileStream(target,FileMode.Create,FileAccess.Write,FileShare.None,81920,true);
                await response.Content.CopyToAsync(output,timeout.Token);
                return;
            } catch(HttpRequestException) when(i<2) { await Task.Delay((i+1)*900,cancel); }
        }
    }

    internal static async Task Install(string id,string root,IProgress<string> progress,CancellationToken cancel,
        Func<string,string,CancellationToken,Task>? download=null)
    {
        var pkg=Catalog[id];
        var folder=Path.Combine(root,pkg.Folder);
        Directory.CreateDirectory(folder);
        var stage=Directory.CreateTempSubdirectory("tea-runtime-");
        var pending=new List<(string Source,string Target)>();
        download??=Fetch;
        try {
            string? zip=null;
            foreach(var item in pkg.Files) {
                cancel.ThrowIfCancellationRequested();
                string dest=Path.Combine(folder,item.Name);
                if(Engine.Valid(dest,item.Hash))continue;
                progress.Report(id+"   /   "+item.Name);
                string temp=Path.Combine(stage.FullName,item.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                if(pkg.Archive.Length!=0) {
                    if(zip==null) {
                        zip=Path.Combine(stage.FullName,"package.zip");
                        await download(pkg.Url,zip,cancel);
                        if(!Engine.Valid(zip,pkg.Archive))throw new InvalidDataException(id+" archive verification failed.");
                    }
                    using var archive=ZipFile.OpenRead(zip);
                    var entry=archive.GetEntry(item.Source)??throw new InvalidDataException("Package missing "+item.Source);
                    entry.ExtractToFile(temp);
                } else await download(pkg.Url+"/"+item.Source,temp,cancel);
                if(!Engine.Valid(temp,item.Hash) || (pkg.Signer!="" && item.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)
                    && !RuntimeTrust.Signed(temp,pkg.Signer)))throw new InvalidDataException("Verification failed for "+item.Name+". Existing files were kept.");
                pending.Add((temp,dest));
            }
            cancel.ThrowIfCancellationRequested();
            Commit(pending);
        } finally { try {stage.Delete(true);} catch(IOException) {} catch(UnauthorizedAccessException) {} }
    }

    // Only switch files once the entire package has passed verification.
    internal static void Commit(List<(string Source,string Target)> pending)
    {
        var changed=new Stack<(string Target,string? Backup)>();
        try {
            foreach(var (src,dest) in pending) {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var tmp=dest+".part-"+Guid.NewGuid().ToString("N");
                try {
                    File.Copy(src,tmp);
                    string? backup=File.Exists(dest)?tmp+".old":null;
                    if(backup!=null)File.Replace(tmp,dest,backup);
                    else File.Move(tmp,dest);
                    changed.Push((dest,backup));
                } finally {if(File.Exists(tmp))File.Delete(tmp);}
            }
        } catch {
            foreach(var (dest,backup) in changed) {
                if(backup!=null)File.Move(backup,dest,true);
                else File.Delete(dest);
            }
            throw;
        }
        foreach(var (_,backup) in changed)if(backup!=null)File.Delete(backup);
    }
}
