// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace BlackTea;

partial record Gpu(string Name, int MiB)
{
    public int MaxGeneration => Regex.IsMatch(Name, @"RTX\s+50\d\d",RegexOptions.IgnoreCase) ? 4 :
        Regex.IsMatch(Name, @"RTX\s+40\d\d",RegexOptions.IgnoreCase) ? 2 : 1;
    static Gpu DetectSmi()
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),
                "--query-gpu=name,memory.total --format=csv,noheader,nounits")
                { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true };
            using var proc = Process.Start(psi)!;
            if (proc.WaitForExit(3500) && proc.ExitCode == 0)
            {
                var values = proc.StandardOutput.ReadToEnd().Split('\n').Select(x => x.Split(','))
                    .Where(x => x.Length==2 && (x[0].Contains("RTX") || x[0].Contains("GTX")) && int.TryParse(x[1],out _))
                    .Select(x => new Gpu(x[0].Trim(),int.Parse(x[1]))).MaxBy(g => g.MiB);
                if (values != null) return values;
            }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) {}
        return new("Unknown",0);
    }
}

partial record Preferences(string Game, string Runtime, string Source, int Mode, int Size, int FG)
{
    public static readonly string[] Sizes = ["1920x1080","2560x1440","3840x2160"];
    public static readonly string[] Modes = ["Balanced","Performance","Baseline","Quality"];
    public string Cache { get; init; } = "";
    public bool Share { get; init; } = true;
    public bool Neural { get; init; }
    public bool Mfg { get; init; }
    public bool Ray { get; init; }
    public bool FullPrep { get; init; }
    // Zero defaults also apply when loading a 0.1/0.2 configuration.
    public int Materials { get; init; }
    public int Schedule { get; init; }
    public int RenderFocus { get; init; } = 1;
    // Saved identifiers and historic report keys stay stable across upgrades.
    internal static readonly int[] PlayOrder = [0,4,3];
    public static readonly string[] FocusNames = ["FPS", "GIVE THE BEST", "ULTRA"];
    internal int PlayId => FocusIndex is 0 or 3 ? FocusIndex : 4;
    // Revision 1 profiles can carry a previous PC preset or a saved 150% multiplier.
    // Migrate once, then retain explicit manual edits until a new preset is picked.
    internal Preferences CurrentStyle() => FocusRevision < 2 ? Focus(PlayId) : this;
    public int FocusRevision {get;init;}
    internal int FocusIndex => RenderFocus switch {3 when FocusRevision==0=>2, >=0 and <=4=>RenderFocus,_=>1};
    internal Preferences Focus(int index) => Reset("draw_scale") with {RenderFocus=index,FocusRevision=2};
    internal bool Ultra => FocusIndex==3;
    internal bool Best => FocusIndex==4;
    [System.Text.Json.Serialization.JsonIgnore]
    public string FocusName => FocusIndex switch {
        1=>"Balanced", 2=>"Graphics", _=>FocusNames[Array.IndexOf(PlayOrder,FocusIndex)]
    };
    public int Cap { get; init; }
    public int Detail { get; init; }
    public int Sharpen { get; init; }
    public bool Boost { get; init; }
    public bool Overlay { get; init; }
    public bool Dred { get; init; } = true;
    public bool NoTearing { get; init; }
    public static readonly string[] Scheduling = ["Stable","Fast","Recovery","Adaptive"];
    public static readonly string[] Caps = ["60","40","30","20"];
    public static readonly string[] Details = ["Auto","Full","−1 mip","−2 mips"];
    public static readonly string[] Sharpness = ["Preset","Off","10%","20%"];
    public Preferences SafeSettings() => this with {
        RenderFocus=4, Schedule=2, Materials=0, Dred=true, Mfg=false, FG=1, Neural=false, Ray=false,
        Mode=0, Size=Math.Min(Size,1), Detail=2, Boost=false, Cap=1, Sharpen=1
    };
    internal string PrepareMode=>FullPrep?"full":Pick("prepareMode","fast")=="balanced"?"balanced":"fast";
    public int NrScale { get; init; }
    public static readonly string[] FixNames = ["Targeted","Full","Off"];
    public static readonly string[] NrNames = ["Auto","50%","75%","100%","25%","200%"];
    // Adjust only the neural pass. The display and DLSS SR scale stay independent.
    public int ModelPercent(Gpu gpu)
    {
        if(Overrides.GetValueOrDefault("neural_rendering_scale")=="default")return 100;
        if(NrScale!=0) return NrScale switch {1=>50,2=>75,4=>25,5=>200,_=>100};
        if(Mode==2)return 100;
        if(Mode==1 || gpu.MiB is >0 and <10000 || Resolution.StartsWith("3840")) return 50;
        if(Mode==3 || Size==0 || gpu.MiB>=16000) return 75;
        return 50;
    }
    public string ModelSize(Gpu gpu)
    {
        int percent=ModelPercent(gpu);
        return string.Join(" × ",Resolution.Split('x').Select(n=>int.Parse(n)*percent/100));
    }
    public static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string Home => Path.Combine(Local,"BLACK-TEA");
    public static string Target => Path.Combine(Home,"data",Saves.Title,"saves");
    public static string Vodka => Path.Combine(Roaming,"app.skuza.vodka");
    public string Exe => Path.Combine(Game,"game_scarlett_master.exe");
    public string Resolution => Pick("output",Sizes[Size]);
    public string Scale => Mode switch {1 when Size==0=>"0.58",1=>"0.5",3=>"0.77",_=>"0.6666666666666666"};
    public string DlssMode => Scale switch {"0.58"=>"Balanced","0.5"=>"Performance","0.77"=>"Ultra Quality",_=>"Quality"};
    public static bool IsCache(string? root) => !string.IsNullOrWhiteSpace(root) &&
        Path.IsPathFullyQualified(root) && !Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            .Equals(Path.Combine(Home,"cache"),StringComparison.OrdinalIgnoreCase) &&
        (Directory.Exists(Path.Combine(root,"shaders")) || Directory.Exists(Path.Combine(root,"pipelines","blobs")));
    public string? Shared => Share && IsCache(Cache) ? Cache : null;
    public static string FindCache(string runtime,string configured) =>
        new[]{configured,Path.Combine(Local,"CNF-Larp-Community","cache"),Path.Combine(Local,"larp","cache"),
            Path.Combine(Vodka,"cache"),Path.Combine(runtime,"cache")}.FirstOrDefault(IsCache) ?? "";
    internal bool UnlockerSelected => Mfg && Generator=="dlss" && Pick("dlssInt8")=="";
    public int MaxFG(Gpu gpu) => Generator=="xess" && gpu.IsAmd?4:Generator is "fsr" or "xess"?2:UnlockerSelected && gpu.IsRtx ? 4 : gpu.MaxGeneration;
    internal Preferences ToggleMfg(bool enable,Gpu gpu)
    {
        if(enable && gpu.IsRtx)
            return Profile.WithValue(Reset("frame_generation").SetOption("dlssInt8",""),"frame_generator","dlss")
                with {Mfg=true,FG=Math.Clamp(FG,2,4)};
        var p=this with {Mfg=false};
        return p with {FG=Math.Clamp(FG,1,p.MaxFG(gpu))};
    }
    // The executable has two hardware contracts. Pro is a PC graphics
    // preset on the X contract and must never reach clap as a third model.
    internal const string ProPreset = "PS5 PRO+RT";
    internal static readonly string[] ConsoleChoices = ["Auto", "Series S", "Series X", ProPreset];
    internal string ConsoleChoice => Pick("console") switch {
        "PS5 Pro" => ProPreset, "Series S" or "Series X" or ProPreset => Pick("console"), _ => "Auto"
    };
    internal bool Pro => ConsoleChoice==ProPreset;
    public string Model(Gpu gpu) => ConsoleChoice switch {
        "Series S" => "series-s", "Series X" or ProPreset => "series-x",
        _ => Ultra?"series-x":"series-s"
    };
    internal string SceneProfile(Gpu gpu) => ConsoleChoice=="Auto" ? "auto" :
        Pro && Schedule!=2 ? "pro-rt" : Model(gpu);
    internal bool LowScene => ConsoleChoice=="Series S" || ConsoleChoice=="Auto" && PlayId==0;
    internal bool FullVram => On("fullVram") && Schedule!=2;
    internal int MaterialAf => Schedule==2 ? 0 : Pro ? 16 : Ultra ? 8 : Best ? 4 : 0;
    // RC10 stored Off. Keep the scene available to GI and shadow queries.
    internal bool ReducedRt => Pick("sceneRt") is "Reduced" or "Off";
    internal bool UseRayReconstruction => Ray && !ReducedRt && !AnrEnabled;
    internal bool EdgeControl(Gpu gpu) => gpu.IsAmd && Pick("fsrEdges")!="Manual";
    internal bool RadeonProfile {get;init;}
    internal Preferences ForDevice(Gpu gpu)
    {
        if(!gpu.IsAmd)return this;
        var p=this with {RadeonProfile=true, Neural=false, Ray=false, Boost=false, Mfg=false,
            FG=Generator is "fsr" or "xess"?Math.Clamp(FG,1,MaxFG(gpu)):1};
        if(ActualUpscaler is not ("fsr" or "xess" or "off"))
            p=Profile.WithValue(p,"upscaler",Engine.FsrReady(Runtime)?"fsr":"off").SetOption("anr",p.Pick("anr"));
        if(Generator is not ("fsr" or "xess"))p=Profile.WithValue(p,"frame_generator","fsr");
        p=p.Reset("neural_rendering","ray_reconstruction","frame_generation","reflex")
            .SetOption("dlssInt8","").SetOption("dlssPreset","").SetOption("mfgUnlocker","");
        p=Profile.WithValue(p,"reflex","off");
        return Profile.WithValue(p,"frame_warp","off");
    }
    public static Preferences Load(Gpu gpu,string? configHome=null)=>LoadSaved(gpu,configHome).ForDevice(gpu);
    static Preferences LoadSaved(Gpu gpu,string? configHome)
    {
        configHome ??= Home;
        var config=Path.Combine(configHome,"launcher.json");
        var amdConfig=Path.Combine(configHome,"launcher-radeon.json");
        if(gpu.IsAmd && File.Exists(amdConfig))config=amdConfig;
        string game="", runtime="", data="", resolution="", cache="";
        bool mfg=false, neural=false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Vodka,"launcher-config.json")));
            var paths=doc.RootElement.GetProperty("paths");
            string Read(string k) => paths.TryGetProperty(k,out var v) ? v.GetString() ?? "" : "";
            cache=Read("cacheDir"); game=Read("gameDir"); data=Read("dataDir"); runtime=Path.GetDirectoryName(Read("larpExe")) ?? "";
            var launch=doc.RootElement.GetProperty("launch");
            mfg=launch.TryGetProperty("useMfgUnlocker",out var flag) && flag.ValueKind==JsonValueKind.True;
            resolution=launch.GetProperty("resolution").GetString() ?? "";
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) {}
        try
        {
            var ini=Path.Combine(configHome,"data",Saves.Title,"settings.ini");
            neural=File.Exists(ini) && File.ReadLines(ini).Any(s=>Regex.IsMatch(s,@"^\s*neural_rendering\s*=\s*on\s*$",RegexOptions.IgnoreCase));
        }
        catch(Exception e) when (e is IOException or UnauthorizedAccessException) {}
        var candidates = new[]{data,Path.Combine(Vodka,"data"),runtime,Path.Combine(Local,"larp","data")};
        var source = candidates.Select(Saves.Locate).FirstOrDefault(p => p!=null) ?? "";
        int size=Array.IndexOf(Sizes,resolution);
        var found = new Preferences(game,runtime,source,0,size<0 ? 0 : size,Math.Min(2,gpu.MaxGeneration))
        {RenderFocus=4, FocusRevision=2, Cache=FindCache(runtime,cache), Mfg=mfg && Engine.Installed(runtime,Engine.MfgFile),
         Neural=neural && Engine.Installed(runtime,Engine.NrFile)};
        // Preserve upgrades. Only new installations start from a PC preset.
        if(!File.Exists(config) &&
           !File.Exists(Path.Combine(configHome,"data",Saves.Title,"settings.ini")))
        {
            var machine=Machine.Read(gpu);
            return PcPresets.Apply(found,machine,PcPresets.Recommend(machine).Tier,PcPresets.Dlss(found,gpu));
        }
        try
        {
            var json=File.ReadAllText(config);
            var p=JsonSerializer.Deserialize<Preferences>(json);
            if (p!=null && p.Size is >=0 and <3 && p.Mode is >=0 and <4 && p.Game!=null && p.Source!=null && p.Runtime!=null)
            {
                if(p.Launch==null || p.Bindings==null || p.Overrides==null || p.LastProfile==null)return found;
                if(!json.Contains("\"Share\"")) p=p with { Mfg=found.Mfg, Neural=found.Neural };
                return p with { Schedule=p.Schedule==2?2:0, RenderFocus=p.PlayId, FocusRevision=Math.Max(1,p.FocusRevision), Cap=p.Cap is >=0 and <4?p.Cap:0,
                    Detail=p.Detail is >=0 and <4?p.Detail:0, Sharpen=p.Sharpen is >=0 and <4?p.Sharpen:0,
                    Materials=p.Materials is >=0 and <3?p.Materials:0, NrScale=p.NrScale is >=0 and <6?p.NrScale:0,
                    FG=Math.Clamp(p.FG,1,p.MaxFG(gpu)), Source=Directory.Exists(p.Source)?p.Source:source,
                    Runtime=Directory.Exists(p.Runtime)?p.Runtime:runtime,
                    Cache=IsCache(p.Cache)?p.Cache:FindCache(p.Runtime,cache) };
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {}
        return found;
    }
    public void Store(string directory)
    {
        Directory.CreateDirectory(directory);
        var settings=Path.Combine(directory,RadeonProfile?"launcher-radeon.json":"launcher.json");
        var tmp = settings + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,JsonSerializer.Serialize(new{Game,Runtime,Source,Mode,Size,FG,Cache,Share,Neural,Mfg,Ray,FullPrep,Materials,NrScale,Schedule,RenderFocus,FocusRevision,Cap,Detail,Sharpen,Boost,Overlay,Dred,NoTearing,Launch,Overrides,Bindings,LastProfile}));
        File.Move(tmp,settings,true);
    }
}

record RuntimeFiles(string Dlss,string Streamline,string? Mfg,Dictionary<string,string>? Extras=null);

static class Engine
{
    internal const string ReleaseVersion="0.8.8";
    public static string Bin => AppContext.BaseDirectory;
    public static string Core => Path.Combine(Bin,"black-tea-core.exe");
    public static bool Running => new[]{"vodka","black-tea-core","larp"}.Any(n =>
    {
        var list=Process.GetProcessesByName(n);
        foreach (var proc in list) proc.Dispose();
        return list.Length>0;
    });

    // Same x64 runtime digests as scripts/get-runtimes.ps1 at VODKA v0.7.5.
    // Keep proprietary add-ons out of source control and out of the portable ZIP.
    static readonly Dictionary<string,string> Required = new(){
        [@"D3D12\D3D12Core.dll"]="70A6D47D335B4A15180544C01A35B84474522A369DC582D85FE057313A3AEAA0",
        [@"dlss\nvngx_dlss.dll"]="D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E",
        [@"streamline\sl.interposer.dll"]="B1D7395AEBD7B9722841D64DCF7433680020B6A8E421F851C16D5BA0C2182EDF",
        [@"streamline\sl.common.dll"]="38EEA3B4209AFC455636EA372B5933D65FCC13BECEC6C84D101DCFC4D8648F75",
        [@"streamline\sl.dlss_g.dll"]="3ED9538DF724993BEA8A050195A6A78B9C8C8A566D5B05ADE477AAB3C390E90F",
        [@"streamline\sl.reflex.dll"]="443577E869352436FF7EC8F4D9C90418D3E95368436CE219261E0F4F07A38122",
        [@"streamline\sl.pcl.dll"]="5698C38E722318681F215C9FE68E45B9BEDD51378ACC699D8EEE26E961E57770",
        [@"streamline\nvngx_dlssg.dll"]="8D59D49B36410DD6B62FEF2503A5871D347415BD85D943FA0848563A95DD50C7"
    };
    internal static bool Valid(string file,string hash)
    {
        if (!File.Exists(file)) return false;
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    }
    public const string NrFile=@"dlss\nvngx_dlssnr.dll";
    public const string RrFile=@"dlss\nvngx_dlssd.dll";
    public const string MfgFile=@"mfg\MFGUnlocker.dll";
    static readonly Dictionary<string,string> Optional=new(){
        [@"dlss-int8\dlssg_sm86.dll"]="898190FE1521027CD6B3A2A881A2558A993BE7DBF9C94EC90C6128E36F634A56",
        [@"dlss-int8\dlssg_sm86\backend\sm86_backend.dll"]="2E73FF16DB16CF75BD9AECFDBE918520C112DB4595572602BAB0BE311E472FDB",
        [@"dlss-int8\dlssg_sm86\kernels\fg_kernels.dll"]="1B98A185873EDEFBFAC0FBC2874B1DA85289B84C963D340F87C7CC5E7EAFF7B3",
        [@"dlss-int8\dlssg_sm86\runtime\nvngx_dlssg.dll"]="CADEE1AA6DB3907BABDC3285DA2AEBC4553D92B89C38BA3EAE8ABD8BBA1BEA72",
        [@"dlss-int8\dlssg_sm86\sr\nvngx_dlss.dll"]="858CCFF96360C3098DB9264CD6F13D04A027E09B6CE7AD5BBC297570E824B4F2",
        [@"dlss-int8\dlssg_sm86\sr\sr_kernels.dll"]="DA77FB2EE39137145545511B68A179C85942B32615DDC615DCC4807A9C48801C",
        [@"dlss-int8\dlssg_sm86\rr\nvngx_dlssd.dll"]="8BE37E0DA7A04852A84E45315F7D231CA59A3C3C71F6B4EA9680E883966B3CBF",
        [@"dlss-int8\dlssg_sm86\rr\rr_kernels.dll"]="66450C1E516C8341323ADB95EB4B872B8165EE6BEC0EDC0C7919368C94D4CC7A",
        [@"fsr\amd_fidelityfx_loader_dx12.dll"]="E2191D3C0828BE45EB8AFFD4E3EC0378F2293ADC345B772A7170EDCF3B021ECB",
        [@"fsr\amd_fidelityfx_upscaler_dx12.dll"]="AAD4FCCCCB29084A655F9A4F9F613BD22C8C03FB4A0F8840148CC6543B4CCACE",
        [@"fsr\amd_fidelityfx_framegeneration_dx12.dll"]="E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6",
        [@"xess\libxess.dll"]="251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7",
        [@"xess\libxess_fg.dll"]="EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27",
        [@"xess\libxell.dll"]="D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7",
        [@"SDL3.dll"]="66844F10251CC1C10619ED5D8E4E3224F564900EE6D69BA87D63DE782ADDAE40",
        [NrFile]="2BC19BC09A7B89DD44F73E2AC0108FCC586E2154BDD0830F242F4F040E28789F",
        [RrFile]="B49435AE346F227FEAFE7BBE937D88277EA0EE7323975EC06488F377FDB46CEE",
        [MfgFile]="9E2173A119684B0352F3390CD762905239FFCC23AD52B1011949700C5D1E8FA7"
    };
    internal static string NrHash=>Optional[NrFile];
    internal static string? RuntimeRoot(string path) {
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach(string? root in new[]{full,Path.GetDirectoryName(full)}) {
            if(root==null)continue;
            if(Required.Keys.Concat(Optional.Keys).Any(key=>key.Contains('\\') &&
                (root==full || string.Equals(Path.GetFileName(full),key.Split('\\')[0],StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(Path.Combine(root,key))))return root;
        }
        return null;
    }
    static IEnumerable<string> Locations(string root) =>
        new[]{root,Bin}.Where(r=>!string.IsNullOrWhiteSpace(r) && Path.IsPathFullyQualified(r))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    internal static IEnumerable<string> MfgCandidates(Preferences p)
    {
        if(p.Pick("mfgUnlocker") is {Length:>0} custom) {yield return custom; yield break;}
        foreach(var root in Locations(p.Runtime)) {
            yield return Path.Combine(root,MfgFile);
            yield return Path.Combine(root,"MFGUnlocker.dll");
            yield return Path.Combine(root,"dlss","MFGUnlocker.dll");
        }
    }

    // Explicit paths stay authoritative. For automatic discovery, a
    // verified update in BLACK-TEA must win over an older shared copy.
    internal static string? VerifiedMfg(Preferences p)
    {
        const string legacy="AE31D1D40AD47C017E7A61C94B40EE828475EBC544BF4A84711C70B7FA46DB7C";
        string? fallback=null;
        foreach(var path in MfgCandidates(p)) {
            if(!File.Exists(path))continue;
            using var input=File.OpenRead(path);
            var digest=Convert.ToHexString(SHA256.HashData(input));
            if(digest==Optional[MfgFile])return path;
            if(digest==legacy)fallback??=path;
        }
        return fallback;
    }

    internal static string MfgReport(RuntimeFiles files)
    {
        if(files.Mfg is not string plugin)return "";
        static string Version(string path) {
            var v=FileVersionInfo.GetVersionInfo(path);
            return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}";
        }
        var provider=Path.Combine(files.Streamline,"nvngx_dlssg.dll");
        return $"\n[renderer] NVIDIA DLSS-G package={Version(provider)} MFG plug-in={Version(plugin)}";
    }

    internal static string Replacements(Gpu gpu)=>Path.Combine(Bin,gpu.IsAmd?"shader-radeon":"shader-replace");

    internal static bool Accept(string path,string relative,string hash) =>
        Valid(path,hash) || (File.Exists(path) && RuntimeTrust.Compatible(path,relative));

    static bool SetReady(string root,string[] files)
    {
        string? groupVersion=null;
        foreach(string rel in files) {
            var path=Path.Combine(root,rel);
            if(!Accept(path,rel,Required.TryGetValue(rel,out var hash)?hash:Optional[rel]))return false;
            if(rel.StartsWith(@"streamline\sl.")) {
                string v=FileVersionInfo.GetVersionInfo(path).FileVersion??"";
                groupVersion??=v;
                if(v!=groupVersion)return false;
            }
        }
        return true;
    }

    internal static bool PackageReady(string root,string id,RuntimePackages.Package package)
    {
        var files=package.Files.Where(e=>e.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
            .Select(e=>Path.Combine(package.Folder,e.Name.Replace('/','\\'))).ToArray();
        foreach(var dir in Locations(root)) {
            if(id=="D3D12" && File.Exists(Path.Combine(Bin,files[0])))return Valid(Path.Combine(Bin,files[0]),Required[files[0]]);
            if(id=="DLSSLATEWARP"){
                if(Accept(Path.Combine(dir,files[0]),files[0],package.Files[0].Hash))return true;
            } else if(SetReady(dir,files))return true;
        }
        return false;
    }

    internal static bool FsrReady(string root)
    {
        var files=Optional.Where(k=>k.Key.StartsWith(@"fsr\")).ToArray();
        try { return files.Length==3 && Locations(root).Any(dir=>files.All(k=>Accept(Path.Combine(dir,k.Key),k.Key,k.Value))); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }
    public static bool Installed(string root,string relative) => Locations(root).Any(r=>File.Exists(Path.Combine(r,relative)));

    internal static bool RequiresDlss(Preferences p,bool shaders) =>
        !shaders && ((!p.AnrEnabled && p.ActualUpscaler=="dlss") || p.Neural || p.UseRayReconstruction || p.Pick("dlssInt8")!="" || (!p.AnrFg && p.FG>1 && p.Generator=="dlss"));

    public static RuntimeFiles Prepare(Preferences p,Gpu gpu,bool shaders=false)
    {
        p=p.ForDevice(gpu);
        if(!Gpu.CpuReady())throw new IOException("This core requires an x86-64-v3 CPU with AVX2.");
        if (!File.Exists(Core) || !File.Exists(Path.Combine(Bin,gpu.IsAmd?@"shader-radeon\02737aba304c298a.compute.dxil":@"shader-replace\nvidia-od\191ecaed66eea3b1.compute.dxil")))
            throw new IOException("Extract the full BLACK-TEA archive before launching.");
        if(p.Pick("larpExe") is {Length:>0} custom)
        {
            using var input=File.OpenRead(Core);
            if(!Valid(custom,Convert.ToHexString(SHA256.HashData(input))))throw new IOException("Choose the matching BLACK-TEA core from this build.");
        }
        if (!File.Exists(p.Exe)) throw new IOException("Select the folder containing game_scarlett_master.exe.");
        if(gpu.IsGtx && RequiresDlss(p,shaders))
            throw new IOException("GTX needs a non-DLSS profile. Apply a PC preset for game TAAU, or choose FSR in Upscaling and turn off RTX features.");
        var roots=Locations(p.Runtime);
        string Resolve(string subfolder,IEnumerable<string> names)
        {
            var files=names.ToArray();
            foreach(string root in roots)
                if(SetReady(root,files))
                    return Path.Combine(root,subfolder);
            if(subfolder is "fsr" or "xess")
                throw new IOException($"Install {subfolder.ToUpperInvariant()} in System & logs or select game TAAU with frame generation off. All matching runtime files must be in one folder.");
            throw new IOException("Missing or incompatible graphics files. Choose Download from GitHub in Setup or choose an existing runtime folder.\n\n"+string.Join("\n",files));
        }
        var dlssFiles=new List<string>{@"dlss\nvngx_dlss.dll"};
        if(p.Neural && !shaders) dlssFiles.Add(NrFile);
        if(p.UseRayReconstruction && !shaders) dlssFiles.Add(RrFile);
        // F10 can enable NR or RR even if initially off. Validate any installed
        // optional model in the selected directory before exposing it to NGX.
        var dlss="";
        if(!shaders && !gpu.IsGtx && !gpu.IsAmd)
        {
            // Separate installations may have different optional file sets.
            var choices=roots.Select(r=>Path.Combine(r,"dlss")).OrderByDescending(r=>File.Exists(Path.Combine(r,Path.GetFileName(NrFile))));
            dlss=choices.FirstOrDefault(r=>dlssFiles.All(f=>Accept(Path.Combine(r,Path.GetFileName(f)),f,
                Required.TryGetValue(f,out var hash)?hash:Optional[f])) && new[]{NrFile,RrFile}.All(f=>{
                    var full=Path.Combine(r,Path.GetFileName(f));
                    return !File.Exists(full)||Accept(full,f,Optional[f]);
                })) ?? "";
            if(dlss=="" && RequiresDlss(p,shaders))
                throw new IOException("DLSS needs compatible models in the same folder. Install the selected packages under System & logs. DLSS 5 requires a separately supplied nvngx_dlssnr.dll.");
        }
        var extras=new Dictionary<string,string>();
        if(!shaders)AnrRuntime.Register(extras,p,Bin);
        if(!shaders)
        {
            foreach(var (folder,name) in new[]{("fsr","LARP_FSR_PATH"),("xess","LARP_XESS_PATH"),("dlss-int8","LARP_DLSS_INT8_DIR")})
            {
                var files=Optional.Keys.Where(k=>k.StartsWith(folder+@"\")).ToArray();
                bool needed=folder=="dlss-int8"?p.Pick("dlssInt8")!="":(!p.AnrEnabled && p.ActualUpscaler==folder)||(!p.AnrFg && p.FG>1 && p.Generator==folder);
                if(!needed && (folder=="dlss-int8" || !files.All(k=>Installed(p.Runtime,k)))) continue;
                try {extras[name]=Resolve(folder,files);}
                catch(IOException) when(!needed) { }
            }
            if(p.Pick("dsInput")=="sdl" || Installed(p.Runtime,"SDL3.dll"))
            {
                try { extras["LARP_SDL_PATH"]=Resolve("",["SDL3.dll"]); }
                catch(IOException) when(p.Pick("dsInput")!="sdl") { }
            }
            if(p.Pick("dlssInt8")!="") extras["LARP_DLSS_INT8"]=p.Pick("dlssInt8");
        }
        bool frameGen=!p.AnrFg && p.FG>1 && p.Generator=="dlss" && !shaders;
        // Streamline also provides Reflex on gameplay runs without generated frames.
        string sl="";
        if(!shaders && !gpu.IsAmd)
        {
            try { sl=Resolve("streamline",Required.Keys.Where(k=>k.StartsWith("streamline"))); }
            catch(IOException) when(!frameGen) { /* allow the native Reflex backend */ }
        }
        string? mfg=null;
        if(!shaders && gpu.IsRtx && p.Overrides.GetValueOrDefault("frame_warp")=="on"){
            const string relWarp=@"dlss\nvngx_latewarp.dll";
            var found=Locations(p.Runtime).FirstOrDefault(dir=>Accept(Path.Combine(dir,relWarp),relWarp,
                RuntimePackages.Catalog["DLSSLATEWARP"].Files[0].Hash));
            if(found!=null)extras["LARP_LATEWARP_PATH"]=Path.Combine(found,"dlss");
        }
        if(frameGen && p.UnlockerSelected && gpu.IsRtx)
        {
            mfg=VerifiedMfg(p);
            if(mfg==null)throw new IOException("Missing or incompatible MFG Unlocker. Install MFG in System & logs or select the verified DLL in Files & mods.");
        }

        // Agility SDK resolves D3D12Core relative to the application, unlike NGX.
        const string rel=@"D3D12\D3D12Core.dll";
        var dest=Path.Combine(Bin,rel);
        if (!Valid(dest,Required[rel]))
        {
            if(File.Exists(dest)) throw new IOException("Use Download from GitHub to repair Direct3D 12.");
            var src=Path.Combine(Resolve("D3D12",[rel]),"D3D12Core.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var temp = dest + ".part-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(src,temp);
                if (!Valid(temp,Required[rel])) throw new IOException("D3D12 file verification failed.");
                File.Move(temp,dest);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return new(dlss,sl,mfg,extras);
    }

    public static ProcessStartInfo StartInfo(Preferences p,Gpu gpu,bool shaders,string home,RuntimeFiles? files=null)
    {
        p=p.ForDevice(gpu);
        var info = new ProcessStartInfo(p.Pick("larpExe",Core)) { WorkingDirectory=Bin, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8 };
        string[] args = shaders ? ["prepare-shaders",p.Game,"--prepare-mode",p.PrepareMode]
            : ["run",p.Exe,"--execute","--console",p.Model(gpu)];
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var env=info.Environment;
        foreach(var key in env.Keys.Where(k=>k.StartsWith("LARP_",StringComparison.OrdinalIgnoreCase) ||
                        k.StartsWith("BLACK_TEA_",StringComparison.OrdinalIgnoreCase) || k.StartsWith("VODKA_",StringComparison.OrdinalIgnoreCase)).ToList()) env.Remove(key);
        env["LARP_GAME_DIR"]=p.Game;
        env["LARP_LOG"]="info";
        env["NO_COLOR"]="1";
        env["LARP_MNK_BINDINGS"]=Path.Combine(home,"bindings.ini");
        env["LARP_DATA_DIR"]=Path.Combine(home,"data");
        env["LARP_CACHE_DIR"]=Path.Combine(home,"cache");
        if(p.Shared is string shared) env["BLACK_TEA_CACHE_SOURCE"]=shared;
        if(!gpu.IsAmd && files?.Dlss is {Length:>0} dlss)env["LARP_DLSS_PATH"]=dlss;
        if(!gpu.IsAmd && !shaders && files?.Streamline is { Length: >0 } plugins)
        {
            env["LARP_STREAMLINE_DIR"]=plugins;
            if(p.FG>1 && gpu.IsRtx && p.UnlockerSelected && files.Mfg is string path) env["LARP_MFG_UNLOCKER"]=path;
        }
        // Use the same translation variant during preparation and gameplay.
        // Leave the global promotion switch untouched in Targeted mode.
        if(!gpu.IsAmd && p.Materials==0) env["LARP_NVIDIA_MATERIAL_FLICKER"]="1";
        if(p.Materials==1) env["LARP_PROMOTE_BINDINGS"]="0";
        // Keep launch-only overrides out of the user INI.
        env["LARP_NO_MODS"]="1";
        env["LARP_RESOLUTION"]=p.Resolution;
        if(!shaders && files?.Extras is {} extra)foreach(var pair in extra) env[pair.Key]=pair.Value;
        if(p.NoTearing) env["LARP_NO_TEARING"]="1";
        if(!shaders)
        {
            if(p.Overlay)env["LARP_PERF_OVERLAY"]=p.Pick("hudMode") switch {"FPS only"=>"fps","Timing"=>"mini",_=>"1"};
            if(p.Pick("hudCorner") is "Top right" or "Bottom left" or "Bottom right")env["BLACK_TEA_HUD_CORNER"]=p.Pick("hudCorner");
        }
        if(p.Dred && !shaders) env["LARP_D3D12_DRED"]=gpu.IsAmd?"1":"hw";
        env["LARP_RT"]="hardware";
        if(p.ReducedRt)env["BLACK_TEA_RT_DISTANT_LIGHTS"]="off";
        if(p.EdgeControl(gpu) && !shaders)env["BLACK_TEA_FSR_EDGES"]="1";
        // Keep GPU overlap on Stable, serialize lighting and phase 11 on
        // the CPU. Recovery additionally removes auxiliary queue overlap.
        env["LARP_ASYNC_COMPUTE"]=p.Schedule==2 || (gpu.IsAmd && p.Pick("asyncCompute")!="On" && !RadeonScheduling.Auto(gpu)) ? "0" : "1";
        if(p.Schedule==3 && !shaders)
        {
            // Adaptive starts serial. Only the core can open a split per wave.
            env["BLACK_TEA_ADAPTIVE"]="1";
            env["LARP_LIGHTING_SPLIT"]="1";
            env["LARP_P11_SPLIT"]="1";
            env["LARP_LIGHTING_SPLIT_3WAY"]="0";
            env["LARP_LIGHTING_SPLIT_4WAY"]="0";
        }
        else if(p.Schedule!=1)
        {
            env["LARP_LIGHTING_SPLIT"]="0";
            env["LARP_P11_SPLIT"]="0";
        }
        if(p.Schedule==2)
        {
            if(!shaders) env["BLACK_TEA_CHECK_DISPATCH"]="1";
            env["LARP_ONE_QUEUE"]="1";
            env["LARP_SEND_AS_PREPARED"]="0";
            env["LARP_OPT_FEED_UNLOCKED"]="0";
        }
        env["BLACK_TEA_VRAM"]=p.Mode switch {0 or 3=>"balanced",1=>"fast",_=>"base"};
        env["BLACK_TEA_FG"]=!shaders && p.FG>1?"1":"0";
        if(p.Mode!=2 && p.Schedule!=2)
        {
            if(!shaders && (gpu.IsRtx || gpu.NativeRadeon) && gpu.MiB>=6000 &&
                p.Pick("objectUploads")!="Queued" && !env.ContainsKey("LARP_OBJECT_DIRECT")) {
                env["LARP_OBJECT_DIRECT"]="auto";
                env["BLACK_TEA_PARTIAL_UPLOADS"]="1";
            }
            // Recover startup workers after a memory dip. During play keep
            // capacity for draw requests without taking all logical CPUs.
            env["LARP_PIPELINE_RECOVERY"]="1";
            // Card-only heaps. Keep upload, readback and large resources on the
            // original path. Never reduce texture resolution to fit this pool.
            if((gpu.IsGtx || gpu.IsRtx) && gpu.MiB is >0 and <13000)
                env["LARP_CARD_HEAP_MB"]=gpu.MiB<=6400?"32":"64";
            env["LARP_IN_WORLD_PIPELINE_WORKERS"]=Math.Clamp(Environment.ProcessorCount/4,1,4).ToString();
            // The NR model and frame buffers compete with the resident PSOs.
            // Keep normal drawn preloads, skip speculative retention under load.
            env["LARP_TEXTURE_AT_CACHE"]="1";
            if(!gpu.IsAmd && gpu.MiB is >0 and <16000) env["LARP_DLSS_KEEP_SR"]="0";
            if(!p.Neural && !p.UseRayReconstruction && gpu.MiB>=16000 && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 24L<<30)
            {
                env["LARP_KEEP_GRAPHICS_PIPELINES"]="base";
                env["LARP_KEEP_MIN_FREE_MB"]="6144";
            }
        }
        LaunchPolicy.Apply(info,p,gpu,shaders,home);
        if(gpu.IsAmd)
        {
            foreach(var key in env.Keys.Where(k=>k.StartsWith("LARP_DLSS") || k.StartsWith("LARP_NVIDIA") ||
                k is "LARP_MFG_UNLOCKER" or "LARP_STREAMLINE_DIR" or "LARP_REFLEX").ToArray())env.Remove(key);
        }
        env.Remove("BLACK_TEA_FOCUS");
        env.Remove("BLACK_TEA_BIND_PLAN");
        env.Remove("BLACK_TEA_NATIVE_MESH");
        env.Remove("BLACK_TEA_NATIVE_HDR");
        env.Remove("BLACK_TEA_RADEON_VRS");
        env.Remove("BLACK_TEA_NR_PASSES");
        if(!shaders && gpu.IsRtx && p.On("nrTwice"))
            env["BLACK_TEA_NR_PASSES"]="2";
        if(!shaders) {
            env["BLACK_TEA_FOCUS"]=p.FocusName;
            // Keep native scale, denoisers, draw distance, VRS and frame generation independent.
            if(p.MaterialAf>0)env["BLACK_TEA_MATERIAL_AF"]=p.MaterialAf.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // The full-rate shortcut takes precedence over an explicit VRS request.
            string rate=p.Pick("materialVrs","Auto");
            bool request=rate=="On" || (rate!="Off" && p.FocusIndex==0);
            bool eligible=p.Schedule!=2 && (gpu.IsRtx || gpu.NativeRadeon);
            bool pair=eligible && request && Environment.GetEnvironmentVariable("BLACK_TEA_FULL_RATE")!="1";
            if(pair) {
                env["BLACK_TEA_VRS"]="1";
                if(gpu.NativeRadeon)env["BLACK_TEA_RADEON_VRS"]="1";
            } else if(request || p.FocusIndex==0 || rate=="Off")env["BLACK_TEA_FULL_RATE"]="1";
            if(eligible && p.Pick("noiseGuard")!="Original") {
                env["BLACK_TEA_NOISE"]=p.Pick("noiseGuard")=="Strong"?"2":"1";
                if(gpu.NativeRadeon)env["BLACK_TEA_FSR_DENOISE"]="1";
                if(gpu.IsRtx)env["BLACK_TEA_DLSS_PHASES"]="1";
            }
            // Isolate the recent root-binding fast paths on RX 6000.
            // Keep the user's VRS, upscaler and game profile independent.
            bool optimizedBindings=p.Schedule!=2 && gpu.RadeonFamily!=6;
            bool nativeMesh=optimizedBindings && (gpu.IsRtx || gpu.NativeRadeon);
            if(optimizedBindings && (nativeMesh || p.FocusIndex is 0 or 4))env["BLACK_TEA_BIND_PLAN"]="1";
            if(nativeMesh)env["BLACK_TEA_NATIVE_MESH"]="1";
            if(p.Best && p.Schedule!=2)env["BLACK_TEA_VRAM"]="best";
            if(gpu.IsRtx && p.Schedule!=2) {
                env["BLACK_TEA_NATIVE_HDR"]="1";
                env["LARP_SHARPEN_RCAS_TILE"]="1";
            }
            env["BLACK_TEA_SCENE_PROFILE"]=p.SceneProfile(gpu);
            if(p.FullVram) {
                // Keep DXGI pressure handling and emergency trimming intact.
                env["BLACK_TEA_VRAM"]="full";
                if(gpu.MiB>0) env["LARP_KEPT_MIPS_MB"]=Math.Clamp(gpu.MiB/10,256,2048).ToString(System.Globalization.CultureInfo.InvariantCulture);
                env["LARP_TEXTURE_DETAIL"]="full";
            } else if(p.Ultra && p.Schedule!=2 && !p.LowScene) env["LARP_TEXTURE_DETAIL"]="full";
        }
        // Prepare the same DXIL variants used at launch. Retain the game's
        // spatial resolve for glass and leave denoiser selection independent.
        if(p.ReflectionMode!="Game")env["BLACK_TEA_REFLECTIONS"]=p.ReflectionMode.ToLowerInvariant();
        PcPresets.LimitMemory(env,p,Machine.Read(gpu).RamMiB,Environment.ProcessorCount);
        env.Remove("TEA_DRIVE_CASE");
        env.Remove("TEA_QUEUE_CONTROL");
        if (!shaders && gpu.IsRtx && p.Schedule==0 && env["LARP_ASYNC_COMPUTE"]=="1"
            && !env.ContainsKey("LARP_SUBRENDER_WORKERS") && !env.ContainsKey("LARP_ONE_QUEUE")
            && Environment.GetEnvironmentVariable("TEA_QUEUE_CONTROL")!="1")
        {
            // Five native workers fit both sets of contexts without extending
            // the title's arrays or disabling its compute queue.
            env["LARP_SUBRENDER_WORKERS"]="5";
            env["TEA_DRIVE_CASE"]="rtx_overlap";
        }
        if(!shaders)AnrRuntime.Apply(env,p);
        return info;
    }

    public static string Header(Preferences p,Gpu gpu) =>
        $"BLACK-TEA {ReleaseVersion} | {gpu.Id} | {p.Model(gpu)} | {p.Resolution} | {p.UpscaleLabel} | PC {p.Pick("pcPreset","Custom")} | Profile {Profile.Fingerprint(p)} | FG {p.OutputFg}{(p.AnrFg?" ANR":p.FG>1 && p.Generator!="dlss"?" requested "+p.Generator:"")} | NR {(p.Neural?p.ModelPercent(gpu):0)} | Materials {Preferences.FixNames[p.Materials]} | RR {p.UseRayReconstruction || p.AnrMode=="rr"} | MFG {p.Mfg} | {Preferences.Modes[p.Mode]} | {Preferences.Scheduling[p.Schedule]} | Cap {Preferences.Caps[p.Cap]} | Mip {p.Detail} | Sharp {p.Sharpen} | Boost {p.Boost} | DRED {p.Dred} | PreventTearing {p.NoTearing} | VSync {p.On("vsync")}"+(p.ReducedRt?" | Scene RT Reduced":"")+(p.EdgeControl(gpu)?" | FSR edges Gentle":"")+(p.On("rawReflections")?" | RAW reflections":p.On("enhancedReflections")?" | Enhanced reflections":" | Game reflections") + (p.Pick("materialVrs","Auto")=="Auto"?"":" | VRS "+p.Pick("materialVrs"))+
            (p.Pick("noiseGuard","Balanced")=="Balanced"?"":" | Noise "+p.Pick("noiseGuard"))+
            (p.FullVram?" | VRAM Full":"")+
            (p.ConsoleChoice=="Auto"?"":" | Console "+p.ConsoleChoice)+
            (p.Pick("objectUploads","Auto")=="Auto"?"":" | Upload "+p.Pick("objectUploads"))+(p.FocusName=="Balanced"?"":" | Focus "+p.FocusName);
}
