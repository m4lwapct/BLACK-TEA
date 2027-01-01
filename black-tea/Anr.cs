// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace BlackTea;

partial record Preferences
{
    // Keep the selected provider and DLSS / FSR settings for fallback.
    internal string AnrMode => Schedule==2 ? "" : Pick("anr") switch {
        "sr" => "sr", "rr" => ReducedRt ? "sr" : "rr", _ => ""
    };
    // The regular upscaler is kept as a fallback. Only the effective choice
    // goes to the launcher controls and the F10 settings file.
    internal string EffectiveUpscaler => AnrEnabled ? "anr-"+AnrMode : ActualUpscaler;
    internal bool SupportsUpscaler(string key) => key switch {
        "anr-sr" => Schedule!=2,
        "anr-rr" => Schedule!=2 && !ReducedRt,
        _ => true
    };
    internal bool AnrEnabled => AnrMode!="";
    internal bool AnrFg => AnrEnabled && On("anrFg");
    internal int OutputFg => AnrFg ? 2 : FG;
    internal string AnrLabel => AnrMode=="rr" ? "ANR RR" : "ANR SR";
}

internal static class AnrRuntime
{
    // Pinned to the native Windows x64 SDK v0.2.1. Validate models too.
    internal const string Package = "ANR SDK 0.2.1 (67 MiB)";
    const string ZipUrl = "https://github.com/apex-compute/ANR/releases/download/v0.2.1/anr-sdk-windows-x64-0.2.1.zip";
    const string ZipHash = "3c12d3dc4f47dc25e51aa6de28649857a0b6fe6660cbeb13b7a19b521128e5c5";
    static string Cached => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BLACK-TEA","runtimes","anr-0.2.1");
    static string Location(string bin) => File.Exists(Path.Combine(bin,"anr","anr.dll")) ? Path.Combine(bin,"anr") : Cached;
    internal static bool Installed(string bin) => File.Exists(Path.Combine(Location(bin),"anr.dll"));
    internal static string Resolve(string bin) => Validate(Location(bin));

    internal static async Task Install(IProgress<string> progress,CancellationToken token)
    {
        string staging=Cached+"-"+Guid.NewGuid().ToString("N");
        string payload=Path.Combine(staging,"bin");
        string archive=Path.Combine(staging,"sdk.zip");
        Directory.CreateDirectory(payload);
        try {
            using var http=new HttpClient { Timeout=TimeSpan.FromMinutes(10), MaxResponseContentBufferSize=70477670 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BLACK-TEA/"+Engine.ReleaseVersion);
            progress.Report("Downloading ANR SDK 0.2.1 from GitHub…");
            using(var response=await http.GetAsync(ZipUrl,token)) {
                response.EnsureSuccessStatusCode();
                using var stream=File.Create(archive);
                await response.Content.CopyToAsync(stream,token);
            }
            progress.Report("Verifying ANR models and runtime…");
            if(!Matches(archive,ZipHash))throw new IOException("Unexpected ANR SDK checksum.");
            using var zip=ZipFile.OpenRead(archive);
            using var manifest=new StreamReader(typeof(AnrRuntime).Assembly.GetManifestResourceStream("BlackTea.anr.sha256")!);
            while(manifest.ReadLine() is string line) {
                token.ThrowIfCancellationRequested();
                string relative=line[66..];
                var file=zip.GetEntry("anr-sdk-windows-x64-0.2.1/bin/"+relative)
                    ?? throw new IOException("Missing ANR component "+relative);
                string dest=Path.Combine(payload,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                file.ExtractToFile(dest);
            }
            Validate(payload);
            token.ThrowIfCancellationRequested();
            if(Directory.Exists(Cached))Validate(Cached);
            else Directory.Move(payload,Cached);
        } finally {
            Directory.Delete(staging,true);
        }
    }

    static string Validate(string root)
    {
        using var manifest=new StreamReader(typeof(AnrRuntime).Assembly.GetManifestResourceStream("BlackTea.anr.sha256")!);
        while(manifest.ReadLine() is string line) {
            var path=Path.Combine(root,line[66..]);
            if(!File.Exists(path) || !Matches(path,line[..64]))
                throw new IOException($"ANR file missing or incompatible: {line[66..]}\nRestore the contents of the ANR 0.2.1 SDK bin folder in {root} or turn ANR off.");
        }
        return Path.Combine(root,"anr.dll");
    }

    internal static void Register(Dictionary<string,string> extras,Preferences p,string bin)
    {
        if(p.Schedule==2)return;
        // F10 can enable ANR even when this run starts on DLSS, FSR or TAAU.
        // A missing optional SDK must not prevent a non-ANR launch.
        try { extras["BLACK_TEA_ANR_DLL"]=Resolve(bin); }
        catch(Exception error) when(!p.AnrEnabled && error is IOException or UnauthorizedAccessException) { }
    }

    static bool Matches(string path,string hash)
    {
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    }

    internal static void Apply(IDictionary<string,string?> env,Preferences p)
    {
        if(!p.AnrEnabled)return;
        env["BLACK_TEA_ANR"]=p.AnrMode;
        env["BLACK_TEA_ANR_FALLBACK"]=p.ActualUpscaler;
        if(!p.AnrFg)return;
        // Use our existing 2x presenter with the ANR provider. Don't write
        // these per-session overrides back into the user's normal FG profile.
        env["BLACK_TEA_ANR_FG"]="1";
        env["LARP_FRAME_GENERATOR"]="fsr";
        env["LARP_FRAME_GENERATION"]="2";
        env["BLACK_TEA_FG"]="1";
        env.Remove("LARP_XESS_FG");
        env.Remove("LARP_MFG_UNLOCKER");
    }
}

public partial class MainWindow
{
    void Anr_Click(object sender,RoutedEventArgs e)
    {
        if(syncingHome || busy)return;
        Guard(()=>{
            var next=sender is RadioButton button
                ? prefs.SetOption("anr",button.Tag as string ?? "")
                : prefs.SetOption("anrFg",AnrFgPick.IsChecked==true ? "On" : "");
            prefs=next;
            BuildSettings();
            Set(next);
        });
    }

    void SyncAnr()
    {
        AnrOff.IsChecked=!prefs.AnrEnabled;
        AnrSr.IsChecked=prefs.AnrMode=="sr";
        AnrRr.IsChecked=prefs.AnrMode=="rr";
        AnrSr.IsEnabled=prefs.Schedule!=2;
        AnrRr.IsEnabled=AnrSr.IsEnabled && !prefs.ReducedRt;
        AnrFgPick.IsChecked=prefs.AnrFg;
        AnrFgPick.IsEnabled=prefs.AnrEnabled;
        AnrSr.ToolTip=prefs.Schedule==2?"Unavailable in Recovery.":"Rebuild detail at your selected upscaling quality. Off restores the previous upscaler.";
        AnrRr.ToolTip=prefs.Schedule==2?"Unavailable in Recovery.":prefs.ReducedRt?"Select Hardware in World & effects to enable ray reconstruction.":"Reconstruct lighting and upscale in one pass. Uses ANR SR when ray guides are missing.";
    }
}
