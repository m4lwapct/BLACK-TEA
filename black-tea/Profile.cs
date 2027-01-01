// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;

namespace BlackTea;

record Option(string Key,string Group,string Timing,string Label,string[] Values,string Help);
static class Profile
{
    static string Resource(string name)
    {
        using var r=new StreamReader(typeof(Profile).Assembly.GetManifestResourceStream("BlackTea."+name)!);
        return r.ReadToEnd();
    }
    public static readonly Option[] Catalog=Resource("catalog.tsv").Split('\n',StringSplitOptions.RemoveEmptyEntries)
        .Select(row=>row.TrimEnd('\r').Split('\t')).Select(f=>new Option(f[0],f[1],f[2],f[3],f[4].Split('|'),f[5])).ToArray();
    public static readonly string BindTemplate=Resource("bindings.txt");

    public static string SettingPath(Preferences p,string home)=>Path.Combine(p.DataAt(home),Saves.Title,"settings.ini");
    static readonly Regex Pair=new(@"^([ \t]*([A-Za-z0-9_]+)[ \t]*=[ \t]*)([^#;\r\n]*?)([ \t]*(?:[;#][^\r\n]*)?\r?)$",RegexOptions.Multiline);
    public static readonly Dictionary<string,string> Keys=Parse(BindTemplate+"Enabled = 1\n");
    public static Dictionary<string,string> Parse(string text)
    {
        var dict=new Dictionary<string,string>();
        foreach(Match m in Pair.Matches(text))dict[m.Groups[2].Value]=m.Groups[3].Value.Trim();
        return dict;
    }
    public static Dictionary<string,string> Read(string path)=>File.Exists(path)?Parse(File.ReadAllText(path)):new();
    public static void Merge(string path,Dictionary<string,string> changes,string template="")
    {
        if(changes.Count==0)return;
        var pending=new Dictionary<string,string>(changes);
        foreach(var (key,val) in pending)
            if(!Regex.IsMatch(key,@"^[a-zA-Z0-9_]+$") || val.IndexOfAny(['\r','\n',';','#','\0'])>=0)
                throw new InvalidDataException("Invalid preference value for "+key);
        string? initial=File.Exists(path)?File.ReadAllText(path):null;
        string original=initial??template;
        string nl=original.Contains("\r\n")?"\r\n":"\n";
        string text=Pair.Replace(original,m=>{
            string k=m.Groups[2].Value;
            if(!changes.TryGetValue(k,out string? value))return m.Value;
            pending.Remove(k);
            return m.Groups[1].Value+value+m.Groups[4].Value;
        });
        if(pending.Count>0) text+=nl+"; BLACK-TEA"+nl+string.Join(nl,pending.Select(v=>v.Key+" = "+v.Value))+nl;
        if(text==initial)return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,text,new UTF8Encoding(false));
            if(initial!=null)
            {
                if(File.ReadAllText(path)!=initial)throw new IOException("Settings changed while launching. Please retry.");
                File.Replace(temp,path,path+".black-tea.bak");
            }
            else File.Move(temp,path);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    public static Dictionary<string,string> Values(Preferences p,Gpu gpu)
    {
        p=p.ForDevice(gpu);
        var m=new Dictionary<string,string>{
            ["draw_scale"]="100%",
            ["upscaler"]="dlss",["upscaler_mode"]=p.DlssMode.ToLowerInvariant(),
            ["neural_rendering"]=p.Neural?"on":"off",["neural_rendering_scale"]=p.ModelPercent(gpu)+"%",
            ["ray_reconstruction"]=p.UseRayReconstruction?"on":"off",["frame_rate"]=Preferences.Caps[p.Cap],
            ["frame_generation"]=p.FG==1?"off":p.FG+"x",["frame_generator"]="dlss",
            ["reflex"]=p.Boost?"boost":"on",["upscaler_sharpener"]="rcas",
            ["upscaler_sharpening"]=p.Sharpen switch {1=>"off",2=>"0.1",3=>"0.2",_=>p.Mode==1?"0.2":p.Mode==3?"0.1":"off"},
            ["texture_detail"]=p.Detail switch {1=>"full",2=>"1 level down",3=>"2 levels down",_=>p.Mode==1 && gpu.MiB is >0 and <13000?"1 level down":"full"}
        };
        foreach(var def in Catalog)
            if(def.Key!="resolution" && p.Overrides.TryGetValue(def.Key,out string? v) && (v=="default" || def.Values.Contains(v)))
                m[def.Key]=v;
        if(p.AnrEnabled)m["upscaler"]=p.EffectiveUpscaler;
        if(p.ReducedRt || p.AnrEnabled)m["ray_reconstruction"]="off";
        return m;
    }

    // Only import keys that actually changed in F10. Never infer a new preset
    // from an unchanged value, or replace a pending launcher edit.
    public static Preferences WithValue(Preferences p,string key,string v)
    {
        if(key=="upscaler") {
            if(v is "anr-sr" or "anr-rr")return p.SetOption("anr",v[4..]);
            // An explicit switch in either UI also releases the Home override.
            p=p.SetOption("anr","");
        }
        var d=new Dictionary<string,string>(p.Overrides);
        d.Remove(key);
        if(v!="preset") d[key]=v;
        p=p with {Overrides=d};
        if(key=="frame_generator" && v!="dlss" && p.Mfg)p=p with {Mfg=false,FG=Math.Min(2,p.FG)};
        if(v=="preset")return p;
        switch(key)
        {
            case "neural_rendering": d.Remove(key);return p with {Neural=v=="on"};
            case "ray_reconstruction": d.Remove(key);return p with {Ray=v=="on"};
            case "frame_generation": d.Remove(key);return p with {FG=v switch {"2x"=>2,"3x"=>3,"4x"=>4,_=>1}};
            case "neural_rendering_scale" when Array.IndexOf(Preferences.NrNames,v) is int n && n>=0:
                d.Remove(key);return p with {NrScale=n};
            case "frame_rate" when Array.IndexOf(Preferences.Caps,v) is int i && i>=0:
                d.Remove(key);return p with {Cap=i};
            case "reflex":if(v=="boost" || v=="on")d.Remove(key);return p with {Boost=v=="boost"};
            case "texture_detail":
                if(v!="default")d.Remove(key);
                return p with {Detail=v switch {"full"=>1,"1 level down"=>2,"2 levels down"=>3,_=>0}};
            case "upscaler_sharpening":
                int sharp=v switch {"off"=>1,"0.1"=>2,"0.2"=>3,_=>0};
                if(sharp>0)d.Remove(key);
                return p with {Sharpen=sharp};
            default:return p;
        }
    }

    public static Preferences Write(Preferences p,Gpu gpu,string home)
    {
        p=p.ForDevice(gpu);
        var values=Values(p,gpu);
        string path=SettingPath(p,home);
        Merge(path,values,"; BLACK-TEA / F10\n[picture]\n");
        File.WriteAllText(path+".black-tea-device",gpu.IsAmd?"amd":"standard");
        var keys=p.Bindings.Where(x=>Keys.ContainsKey(x.Key)).ToDictionary();
        Merge(p.KeysAt(home),keys,BindTemplate);
        return p with {LastProfile=Read(path),Bindings=new()};
    }
    public static Preferences Sync(Preferences p,string home)
    {
        if(p.LastProfile.Count==0)return p;
        string path=SettingPath(p,home);
        if(File.Exists(path+".black-tea-device") &&
            File.ReadAllText(path+".black-tea-device")!=(p.RadeonProfile?"amd":"standard"))return p;
        var file=Read(path);
        foreach(var def in Catalog)
            if(!(p.ReducedRt && def.Key=="ray_reconstruction") && def.Key!="resolution" && file.TryGetValue(def.Key,out var value) &&
                p.LastProfile.GetValueOrDefault(def.Key)!=value && (value=="default" || def.Values.Contains(value)))
                p=WithValue(p,def.Key,value);
        return p with {LastProfile=file};
    }
    public static string Fingerprint(Preferences p)
    {
        var raw=string.Join('\n',p.Overrides.Concat(p.Launch).OrderBy(k=>k.Key).Select(k=>k.Key+"="+k.Value));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..12];
    }
}

partial record Preferences
{
    public Dictionary<string,string> Launch {get;init;}=new();
    public Dictionary<string,string> Bindings {get;init;}=new();
    public Dictionary<string,string> Overrides {get;init;}=new();
    public Dictionary<string,string> LastProfile {get;init;}=new();
    public string Pick(string key,string alt="")=>Launch.TryGetValue(key,out var v)&&!string.IsNullOrWhiteSpace(v)?v:alt;
    internal string ReflectionMode=>On("rawReflections")?"RAW":On("enhancedReflections")?"Enhanced":"Game";
    internal Preferences Reflection(string mode)=>SetOption("rawReflections",mode=="RAW"?"On":"")
        .SetOption("enhancedReflections",mode=="Enhanced"?"On":"");
    internal Preferences Preparation(string mode)=>SetOption("prepareMode",mode=="balanced"?mode:"") with {FullPrep=mode=="full"};
    internal Preferences Responsive() {
        var p=Reset("reflex","frame_generation","frame_rate").SetOption("vsync","").SetOption("dlssInt8","")
            with {Boost=true,FG=1,Mfg=false,NoTearing=false,Cap=0};
        return Profile.WithValue(p,"frame_warp","off");
    }
    public bool On(string key)=>Pick(key)=="On";
    public Preferences SetOption(string key,string value)
    {
        if(key=="dlssInt8" && value!="" && Mfg)
            return (this with {Mfg=false,FG=1}).SetOption(key,value);
        var d=new Dictionary<string,string>(Launch);
        if(string.IsNullOrEmpty(value))d.Remove(key);else d[key]=value;
        var next=this with {Launch=d};
        return key=="console" ? next.Reset("draw_scale") : next;
    }
    public string DataAt(string home)=>Pick("dataDir",Path.Combine(home,"data"));
    public string CacheAt(string home)=>Pick("cacheDir",Path.Combine(home,"cache"));
    public string KeysAt(string home)=>Pick("bindings",Path.Combine(home,"bindings.ini"));
    public string SavePath=>Path.Combine(DataAt(Home),Saves.Title,"saves");
    public string ActualUpscaler=>Overrides.GetValueOrDefault("upscaler","dlss");
    public string Generator=>Overrides.GetValueOrDefault("frame_generator","dlss");
    public string UpscaleLabel=>AnrEnabled?AnrLabel+" "+Overrides.GetValueOrDefault("upscaler_mode",DlssMode):ActualUpscaler=="dlss" && Overrides.GetValueOrDefault("upscaler_mode")=="native"?"DLAA Native":ActualUpscaler switch {"off"=>"Game TAAU","default"=>"Auto",_=>(ActualUpscaler=="xess"?"XeSS":ActualUpscaler.ToUpperInvariant())+" "+Overrides.GetValueOrDefault("upscaler_mode",DlssMode)};
    public Preferences Reset(params string[] fields)=>this with { Overrides=Overrides.Where(k=>!fields.Contains(k.Key)).ToDictionary() };
    public Preferences Recovery()
    {
        var p=SafeSettings() with { Overrides=Overrides.Keys.ToDictionary(k=>k,k=>"default") };
        return p.Reset("upscaler","upscaler_mode","frame_rate","upscaler_sharpener","upscaler_sharpening","frame_generator","frame_generation","neural_rendering","neural_rendering_scale","ray_reconstruction","texture_detail","reflex")
            .SetOption("pcPreset","").SetOption("dlssInt8","").SetOption("alias","Off").SetOption("mods","Off").SetOption("output","").Focus(4);
    }
}

static class LaunchPolicy
{
    public static void Apply(ProcessStartInfo info,Preferences p,Gpu gpu,bool prep,string home)
    {
        var env=info.Environment;
        void Flag(string key,string name,string value="1"){if(p.On(key))env[name]=value;}
        void Copy(string key,string name){if(p.Pick(key) is {Length:>0} value)env[name]=value;}
        env["LARP_OVERLAY_THEME"]="bg=#10080B;bg-elevated=#370D16;surface=#271015;surface-hover=#541521;border=#671824;border-strong=#C02236;fg=#FFF5F5;fg-muted=#E7C8CD;fg-subtle=#C6959D;accent=#FF4958;ok=#FF919A;warn=#FFB79C;danger=#FF5964";
        if(p.Pick("theme") is not ("" or "Black Tea" or "ember"))Copy("theme","LARP_OVERLAY_THEME");
        env["LARP_DATA_DIR"]=p.DataAt(home);
        env["LARP_CACHE_DIR"]=p.CacheAt(home);
        env["LARP_MNK_BINDINGS"]=p.KeysAt(home);
        env["LARP_SHADER_REPLACE"]=p.Pick("shaderReplace",Engine.Replacements(gpu));
        if(p.Pick("alias")=="On" || (p.Pick("alias")=="" && p.Mode!=2 && p.Schedule!=2 && gpu.MiB is >0 and <13000))
            env["LARP_ALIAS_SHARE"]="1";
        if(p.Pick("alias")=="Off")env["LARP_ALIAS_SHARE"]="0";
        if(p.On("mods") && !prep)
        {
            env.Remove("LARP_NO_MODS");
            env["LARP_MODS_DIR"]=p.Pick("modsDir",Path.Combine(home,"mods"));
        }
        if(p.Pick("asyncCompute")=="Off")env["LARP_ASYNC_COMPUTE"]="0";
        Flag("ultrawide","LARP_ULTRAWIDE"); Flag("vsync","LARP_VSYNC");
        Flag("weatherFix","LARP_WEATHER_FIX");Flag("rainFix","LARP_RAIN_FIX");
        Flag("hidePipelineBanner","LARP_HIDE_PIPELINE_BANNER");
        Flag("lazyPipelines","LARP_LAZY_PIPELINES");
        Copy("gameLanguage","LARP_GAME_LANGUAGE");Copy("dlssPreset","LARP_DLSS_PRESET");
        Copy("subrenderWorkers","LARP_SUBRENDER_WORKERS");Copy("mipBias","LARP_MIP_BIAS");
        if(!p.FullVram || prep)Copy("keptMipsMb","LARP_KEPT_MIPS_MB");
        Copy("dstorageCacheGb","LARP_DSTORAGE_CACHE_GB");
        if(p.Pick("dsInput")!="")
        {
            env["LARP_DUALSENSE"]=p.Pick("dsInput")=="native"?"native":"auto";
            env["LARP_DS_SDL"]=p.Pick("dsInput")=="sdl"?"1":"0";
        }
        if(p.Pick("dsTriggers")=="Off")env["LARP_DS_TRIGGERS"]="0";
        if(p.Pick("dsHaptics")=="Off")env["LARP_DS_HAPTICS"]="0";
        Copy("dsTriggerStrength","LARP_DS_TRIGGER_STRENGTH");Copy("dsLightbar","LARP_DS_LIGHTBAR");
        var owned=new List<string>();
        if(p.On("ultimateEdition"))owned.Add("9PN4LLBR8RCH");
        if(p.On("viceCityPack"))owned.Add("9PLVSSH8849X");
        if(owned.Count>0)env["LARP_OWNED"]=string.Join(",",owned);
        if(prep)return;
        if(p.Generator=="xess" && p.FG>1)env["LARP_XESS_FG"]=p.FG.ToString();
        foreach(var (key,flag) in new[]{("streamBudget","--stream-budget"),("cardBudget","--card-budget")})
            if(!p.FullVram && p.Pick(key) is {Length:>0} n && uint.TryParse(n,out var value)&&value>0)
            {info.ArgumentList.Add(flag);info.ArgumentList.Add(value.ToString(CultureInfo.InvariantCulture));}
        if(p.On("skipIntro")){info.ArgumentList.Add("--");info.ArgumentList.Add("-skipToIIS");}
    }
}
