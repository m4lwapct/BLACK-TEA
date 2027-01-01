using BlackTea;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class Tests
{
    static int checks;
    static void Check(bool pass,string name)
    {
        if(!pass)throw new Exception(name);
        Console.WriteLine("OK "+name);checks++;
    }
    static void Reject(Action operation,string name)
    {
        try{ operation(); }
        catch(InvalidDataException){Check(true,name);return;}
        throw new Exception("accepted "+name);
    }
    static string Fake(string root,string content,int day)
    {
        var path=Path.Combine(root,Saves.Account,Saves.Service,"SARC0000~f3a9b4e1a0576c96","v1");
        Directory.CreateDirectory(path);
        using var w=new BinaryWriter(File.Create(Path.Combine(path,"manifest")));
        foreach(var f in new[]{"SARC0000","SARC0000","Save Game Data","Save Game Header"})
        {
            byte[] data=Encoding.UTF8.GetBytes(f);
            w.Write(data.Length);w.Write(data);
        }
        File.WriteAllBytes(Path.Combine(path,"blobs"),BitConverter.GetBytes(2));
        File.WriteAllText(Path.Combine(path,"0"),content);
        File.SetLastWriteTimeUtc(Path.Combine(path,"0"),new DateTime(2026,1,day,0,0,0,DateTimeKind.Utc));
        File.WriteAllText(Path.Combine(path,"1"),"header");
        return path;
    }

    [STAThread]
    static void Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--verify-anr") {
            var verified=AnrRuntime.Resolve(args[1]);
            var pending=new Dictionary<string,string>();
            var pref=new Preferences("","","",0,1,1);
            AnrRuntime.Register(pending,pref,args[1]);
            Check(!pref.AnrEnabled && pending["BLACK_TEA_ANR_DLL"]==verified,"F10 can opt in after non-ANR launch");
            pending.Clear();
            AnrRuntime.Register(pending,pref with {Schedule=2},args[1]);
            Check(pending.Count==0,"Recovery skips optional registration");
            Console.WriteLine(verified);
            return;
        }
        if(args.Length>=2 && args[0]=="--scan-only")
        {
            foreach(var path in args.Skip(1))
            {
                var scan=ShaderCleanup.Scan(new("Review",path),default);
                Console.WriteLine(Path.GetFileName(Path.GetDirectoryName(path))+" "+scan.Files.Count+" errors="+scan.Unreadable);
                foreach(var age in new[]{0,1,2,7,30})
                    Console.WriteLine(age+"d "+ShaderCleanup.Size(scan.Files.Where(x=>x.Written<DateTime.UtcNow.AddDays(-age)).Sum(x=>x.Bytes)));
            }
            return;
        }
        if(args.Length>=2 && args[0]=="--review")
        {
            foreach(var file in args.Skip(1))
            {
                var review=SessionReview.Read(file);
                var report=review.Stats ?? throw new InvalidDataException("No usable intervals");
                Console.WriteLine($"{review.Policy} frames={report.ExactFrames} fps={report.HeavyFps:F3} slow={report.HeavySlow:F2}% severe={report.SevereFrames} mixed={report.SettingsChanged} {report.Counters} {report.RenderDetail}");
            }
            return;
        }
        if(args.Contains("--child"))
        {
            if(args.Contains("--window"))
            {
                var app=new Application();
                var w=new Window { ShowInTaskbar=true, Width=40,Height=40,Left=-30000,Top=-30000,Opacity=0,ShowActivated=false };
                w.Loaded+=(_,_)=>Console.WriteLine("ready");
                app.Run(w);
            }
            else Thread.Sleep(15000);
            return;
        }
        string tmp=Directory.CreateTempSubdirectory("black-tea-test-").FullName;
        try
        {
            CleanupTests.Run(tmp,Check);
            SetupChecks.Run(tmp,Check);
            var crashFixture=Path.Combine(tmp,"synthetic-gpu.log");
            File.WriteAllLines(crashFixture,[
                "BLACK-TEA 0.8.2-rc.5 | FSR native | Focus FPS",
                @"host ray tracing: private file C:\Users\Tester\private.dll",
                "AMD DXR prepare submission=23 queue=0 frame=42 lists=5 readers=2 writers=1",
                .. Enumerable.Repeat("host GPU failure: 0x887A0005",32),
                "BLACK-TEA GPU fault frame=42 blocked_tlas=2",
                "BLACK-TEA DRED; a list stopped at command 2 of 8 (op 5 ExecuteIndirect) list=0x101",
                "larp: host GPU failure: device removed (0x887A0006)"
            ]);
            Check(GpuCrashReport.DeviceExit(-2005270523) && !GpuCrashReport.DeviceExit(0) &&
                GpuCrashReport.TrySave(crashFixture,-2005270523),"write a local GPU incident summary");
            var incident=File.ReadAllText(Path.ChangeExtension(crashFixture,"gpu-crash.txt"));
            Check(incident.Contains("ExecuteIndirect") && incident.Contains("blocked_tlas=2") && incident.Contains("0x887A0006") &&
                incident.Contains("submission=23") && !incident.Contains("private.dll") &&
                SessionReview.Read(crashFixture).IndirectStopped, "DRED evidence, submission order and path filtering");
            Check(!GpuCrashReport.TrySave(crashFixture,-2005270523),"preserve the first GPU incident report");
            var a=Path.Combine(tmp,"a");
            var b=Path.Combine(tmp,"b");
            var to=Path.Combine(tmp,"out","saves");
            var dir=Fake(a,"v1",1); Fake(b,"v2",2);
            var first=Saves.Inspect(a);
            var second=Saves.Inspect(b);
            Check(Saves.Import(first,to,null) && Saves.Inspect(to).Same(first),"first import");
            Check(!Saves.Import(first,to,first),"identical is a no-op");
            Reject(()=>Saves.Import(first,a,null),"same source and destination");
            Reject(()=>Saves.Import(second,to,null),"target changed");
            Check(Saves.Import(second,to,first),"replace after snapshot");
            var backup=Saves.LatestBackup(to)!;
            Check(Saves.Inspect(backup).Same(first),"backup preserves old hashes");
            Reject(()=>Saves.Import(first,to,second),"older input");
            Check(Saves.Import(Saves.Inspect(backup),to,second,true) && Saves.Inspect(to).Same(first),"restore");
            Check(Saves.Inspect(Saves.LatestBackup(to)!).Same(second),"restore is reversible");
            File.WriteAllText(Path.Combine(dir,"0"),"changed");
            Reject(()=>Saves.Import(first,to,first),"source changed during preview");
            File.WriteAllBytes(Path.Combine(dir,"blobs"),BitConverter.GetBytes(3));
            Reject(()=>Saves.Inspect(a),"invalid count");
            File.Delete(Path.Combine(dir,"blobs"));
            Check(Saves.Inspect(a).Slots==1,"manifest without count");
            File.Delete(Path.Combine(dir,"1"));
            Reject(()=>Saves.Inspect(a),"missing payload");
            Check(Saves.Inspect(to).Same(first),"destination intact");
            // The NVIDIA environment assertions must also run on GPU-less CI workers.
            // Only explicit local checks and previews may depend on the host's adapter and profile.
            int configIndex=Array.IndexOf(args,"--config-home");
            bool local=args.Contains("--local-test") || configIndex>=0 || args.Contains("--test-nvml");
            var gpu=local ? Gpu.Detect() : new Gpu("NVIDIA GeForce RTX 5080",16384);
            var p=local ? Preferences.Load(gpu,configIndex>=0 ? args[configIndex+1] : null)
                        : new Preferences("", "", "",0,0,2);
            Console.WriteLine($"GPU memory {gpu.MiB} MiB");
            Check(new Gpu("NVIDIA GeForce RTX 3080",10000).MaxGeneration==1 &&
                new Gpu("NVIDIA GeForce RTX 4070 Ti",12000).MaxGeneration==2 &&
                new Gpu("NVIDIA GeForce RTX 5080",12000).MaxGeneration==4,"generation bounds");
            var fresh=Preferences.Load(new Gpu("NVIDIA GeForce RTX 3050",4096),Path.Combine(tmp,"new"));
            Check(fresh.Pick("pcPreset")=="Minimum" && fresh.FG==1 && !fresh.Neural,"new low-memory setup");
            var pictureFile=Path.Combine(tmp,"sample.ini");
            File.WriteAllText(pictureFile,"[picture]\ntexture_detail = full\ngamma = 17\nmotion_blur = off\ntraffic_density = 50%\nupscaler = fsr\nframe_generation = 4x\nmods = On\ngame = private\nlod_scale = 1\nvignette = bad\n");
            var validated=PictureTransfer.Load(pictureFile);
            Check(validated.Count==4 && validated["gamma"]=="17","only valid portable picture fields");
            var migrated=PictureTransfer.Apply(fresh,validated);
            Check(migrated.Detail==1 && migrated.FG==fresh.FG && migrated.Game==fresh.Game && !fresh.Overrides.ContainsKey("gamma") && migrated.Overrides["gamma"]=="17","isolated picture import");
            var portable=PictureTransfer.Export(Profile.Parse(File.ReadAllText(pictureFile)));
            Check(Profile.Parse(portable).Count==4 && !portable.Contains("private") && !portable.Contains("mods"),"private data excluded from profile");
            Reject(()=>PictureTransfer.Load(WriteInvalid(tmp)),"reject unrelated settings files");
            static string WriteInvalid(string tmp){var f=Path.Combine(tmp,"invalid.ini");File.WriteAllText(f,"mods=On\ngamma=NaN");return f;}
            var legacyPath=Path.Combine(tmp,"old");
            Directory.CreateDirectory(legacyPath);
            File.WriteAllText(Path.Combine(legacyPath,"launcher.json"),"""{"Game":"path","Runtime":"path","Source":"path","Mode":3,"Size":1,"FG":2,"Share":true,"Neural":true}""");
            var legacy=Preferences.Load(gpu,legacyPath);
            Check(legacy.Materials==0 && legacy.NrScale==0 && legacy.Neural && legacy.Mode==3,"upgrade old settings to targeted and auto");
            var card=new Gpu("NVIDIA RTX",12288);
            var fixedInfo=Engine.StartInfo(legacy,card,false,tmp);
            var priorControl=Environment.GetEnvironmentVariable("TEA_QUEUE_CONTROL");
            try {
                var queuePrefs=legacy with {Schedule=0};
                Environment.SetEnvironmentVariable("TEA_QUEUE_CONTROL","1");
                var queueBase=Engine.StartInfo(queuePrefs,card,false,tmp).Environment;
                Environment.SetEnvironmentVariable("TEA_QUEUE_CONTROL",null);
                var tweaked=Engine.StartInfo(queuePrefs,card,false,tmp).Environment;
                Check(tweaked["TEA_DRIVE_CASE"]=="rtx_overlap" && tweaked["LARP_SUBRENDER_WORKERS"]=="5"
                    && tweaked.Count==queueBase.Count+2 && queueBase.All(kv=>tweaked[kv.Key]==kv.Value),
                    "only worker count and overlap experiment differ");
                Check(!Engine.StartInfo(queuePrefs,card,true,tmp).Environment.ContainsKey("TEA_DRIVE_CASE") &&
                    !Engine.StartInfo(queuePrefs,new Gpu("NVIDIA GeForce GTX 1080",8192),false,tmp).Environment.ContainsKey("TEA_DRIVE_CASE") &&
                    Enumerable.Range(1,3).All(s=>!Engine.StartInfo(queuePrefs with {Schedule=s},card,false,tmp).Environment.ContainsKey("TEA_DRIVE_CASE")),
                    "skip preparation, GTX and non-Stable");
                Check(!Engine.StartInfo(queuePrefs.SetOption("asyncCompute","Off"),card,false,tmp).Environment.ContainsKey("TEA_DRIVE_CASE") &&
                    Engine.StartInfo(queuePrefs.SetOption("subrenderWorkers","7"),card,false,tmp).Environment["LARP_SUBRENDER_WORKERS"]=="7",
                    "respect explicit scheduling");
            } finally { Environment.SetEnvironmentVariable("TEA_QUEUE_CONTROL",priorControl); }
            Check(fixedInfo.Environment["LARP_NVIDIA_MATERIAL_FLICKER"]=="1" && !fixedInfo.Environment.ContainsKey("LARP_PROMOTE_BINDINGS"),"targeted material binding guard");
            Check(Profile.Values(legacy,card)["neural_rendering_scale"]=="75%" && legacy.ModelSize(card)=="1920 × 1080" && fixedInfo.Environment["LARP_RESOLUTION"]=="2560x1440","quality neural scale keeps display at 1440p");
            Check(!fixedInfo.Environment.ContainsKey("LARP_KEEP_GRAPHICS_PIPELINES"),"avoid extra PSO retention during neural rendering");
            Check((legacy with {Mode=0}).ModelPercent(card)==50 && (legacy with {Mode=1}).ModelPercent(card)==50,"balanced and performance model cost");
            Check((legacy with {NrScale=3,Mode=1}).ModelPercent(card)==100 && (legacy with {Mode=2}).ModelPercent(card)==100,"manual model and baseline");
            var prep=Engine.StartInfo(legacy,card,true,tmp);
            Check(prep.Environment.ContainsKey("LARP_NVIDIA_MATERIAL_FLICKER") && !prep.Environment.ContainsKey("BLACK_TEA_NR_SCALE"),"shader prep matches the material fix, not the presentation model");
            var off=Engine.StartInfo(legacy with {Neural=false},card,false,tmp);
            Check(off.Environment.ContainsKey("LARP_NVIDIA_MATERIAL_FLICKER") && !off.Environment.ContainsKey("BLACK_TEA_NR"),"guard without neural rendering");
            var full=Engine.StartInfo(legacy with {Materials=1},card,false,tmp);
            Check(full.Environment["LARP_PROMOTE_BINDINGS"]=="0" && !full.Environment.ContainsKey("LARP_NVIDIA_MATERIAL_FLICKER"),"full compatibility mode");
            var original=Engine.StartInfo(legacy with {Materials=2},card,false,tmp);
            Check(!original.Environment.ContainsKey("LARP_PROMOTE_BINDINGS") && !original.Environment.ContainsKey("LARP_NVIDIA_MATERIAL_FLICKER"),"disable material fix");
            Check(fixedInfo.Environment["LARP_LIGHTING_SPLIT"]=="0" && fixedInfo.Environment["LARP_P11_SPLIT"]=="0" &&
                fixedInfo.Environment["LARP_ASYNC_COMPUTE"]=="1" && fixedInfo.Environment["LARP_D3D12_DRED"]=="hw","stable rendering and hardware DRED");
            var fast=legacy with {Schedule=1,Dred=false,Overlay=true,Cap=1,Boost=true,Detail=2,Sharpen=3};
            var speed=Engine.StartInfo(fast,card,false,tmp).Environment;
            var badge=fast.SetOption("hudMode","FPS only").SetOption("hudCorner","Bottom right");
            var badgeEnv=Engine.StartInfo(badge,card,false,tmp).Environment;
            Check(badgeEnv["LARP_PERF_OVERLAY"]=="fps" && badgeEnv["BLACK_TEA_HUD_CORNER"]=="Bottom right","F9 startup mode and position");
            Check(Engine.StartInfo(badge.SetOption("hudMode","Timing"),card,false,tmp).Environment["LARP_PERF_OVERLAY"]=="mini","F9 timing mode");
            var prepEnv=Engine.StartInfo(badge,card,true,tmp).Environment;
            Check(!prepEnv.ContainsKey("LARP_PERF_OVERLAY") && !prepEnv.ContainsKey("BLACK_TEA_HUD_CORNER"),"HUD disabled for offline preparation");
            var fastSettings=Profile.Values(fast,card);
            Check(!speed.ContainsKey("LARP_LIGHTING_SPLIT") && !speed.ContainsKey("LARP_D3D12_DRED") &&
                fastSettings["frame_rate"]=="40" && fastSettings["reflex"]=="boost" && fastSettings["texture_detail"]=="1 level down" &&
                fastSettings["upscaler_sharpening"]=="0.2" && speed["LARP_PERF_OVERLAY"]=="1","fast profile and display controls");
            var safe=Engine.StartInfo(legacy.SafeSettings(),card,false,tmp).Environment;
            Check(safe["LARP_ONE_QUEUE"]=="1" && safe["LARP_ASYNC_COMPUTE"]=="0" && Profile.Values(legacy.Recovery(),card)["neural_rendering"]=="off" &&
                Profile.Values(legacy.Recovery(),card)["frame_generation"]=="off" && safe["LARP_SEND_AS_PREPARED"]=="0" && !safe.ContainsKey("LARP_MFG_UNLOCKER"),"safe launch fallback");
            Check(safe["BLACK_TEA_CHECK_DISPATCH"]=="1" && !speed.ContainsKey("BLACK_TEA_CHECK_DISPATCH") &&
                !Engine.StartInfo(legacy with {Schedule=2},card,true,tmp).Environment.ContainsKey("BLACK_TEA_CHECK_DISPATCH"),
                "indirect dispatch check only during Recovery play");
            string sampleLog=Path.Combine(tmp,"hang.log");
            File.WriteAllLines(sampleLog,["GPU failure (0x887A0005). DXGI_ERROR_DEVICE_HUNG (0x887A0006).","[launcher] Play • vodka.exe","WARN Streamline: unexpected state"]);
            Check(!SessionReview.Read(sampleLog).DeviceLost,"prior session failure ignored");
            File.AppendAllLines(sampleLog,["card wait ended ms=4855","host GPU device removed after 16 submissions; no GPU diagnostics requested", "0x887A0006"]);
            Check(SessionReview.Read(sampleLog) is {Hung:true,DeviceLost:true,DredMissing:true,RelayWait:not null},"hang recognition and missing DRED");
            File.AppendAllLines(sampleLog,["[launcher] Play stopped on an error"]);
            Check(SessionReview.Read(sampleLog).Hung,"failure message retains session history");
            File.AppendAllLines(sampleLog,["a list stopped at command 0 of 99 (op 5 ExecuteIndirect)"]);
            Check(!SessionReview.Read(sampleLog).IndirectStopped,"ignore unstarted indirect lists");
            File.AppendAllLines(sampleLog,["a list stopped at command 416 of 495 (op 5 ExecuteIndirect)"]);
            Check(SessionReview.Read(sampleLog).Detail().Contains("ExecuteIndirect"),"report a partially completed indirect list");
            var fgLog=Path.Combine(tmp,"fg-sample.log");
            File.WriteAllLines(fgLog,["MFG Unlocker: DLL loaded","DLSS frame generation: running status=0x0 presented_each=1 most_generated=5"]);
            Check(SessionReview.Read(fgLog).Generation=="MFG loaded / Last DLSS-G sample 1x","loaded DLL does not imply active MFG");
            File.AppendAllLines(fgLog,["DLSS frame generation: running status=0x0 presented_each=3 most_generated=5"]);
            Check(SessionReview.Read(fgLog).Generation=="MFG loaded / Last DLSS-G sample 3x","display observed presentation sample");
            File.WriteAllLines(fgLog,["MFG Unlocker: could not load the DLL"]);
            Check(SessionReview.Read(fgLog).Generation=="MFG load failed","failed MFG diagnostics");
            int crashInput=Array.IndexOf(args,"--crash-log");
            if(crashInput>=0) Check(SessionReview.Read(args[crashInput+1]) is {Hung:true,DeviceLost:true,DredMissing:true},"actual device-hung log");
            var baseline=Engine.StartInfo(p with { Mode=2 },gpu,false,tmp);
            var tuned=Engine.StartInfo(p with { Mode=0 },gpu,false,tmp);
            Check(baseline.Environment["BLACK_TEA_VRAM"]=="base" && tuned.Environment["BLACK_TEA_VRAM"]=="balanced" &&
                baseline.ArgumentList.SequenceEqual(tuned.ArgumentList) &&
                Profile.Values(p with { Mode=2 },gpu)["upscaler_mode"]==Profile.Values(p with {Mode=0},gpu)["upscaler_mode"],"comparable presets");
            Check(tuned.Environment["LARP_DATA_DIR"]==Path.Combine(tmp,"data") &&
                tuned.Environment["LARP_CACHE_DIR"]==Path.Combine(tmp,"cache"),"isolated data and cache");
            Check(!Engine.StartInfo(p,gpu,true,tmp).ArgumentList.Contains("--execute"),"offline shaders");
            Check(Engine.StartInfo(p with {FullPrep=true},gpu,true,tmp).ArgumentList.Contains("full"),"full offline pipeline preparation");
            var external=Path.Combine(tmp,"external");
            Directory.CreateDirectory(Path.Combine(external,"shaders"));
            var custom=p with { Cache=external,Share=true,Mode=3,Neural=true,Ray=true,Mfg=true,FG=4 };
            var verified=new RuntimeFiles(Path.Combine(external,"dlss"),Path.Combine(external,"streamline"),Path.Combine(external,Engine.MfgFile));
            var cfg=Engine.StartInfo(custom,gpu,false,tmp,verified).Environment;
            Check(cfg["BLACK_TEA_CACHE_SOURCE"]==external && cfg["LARP_CACHE_DIR"]!=external,"read-only cache source");
            Check(!Engine.StartInfo(custom with {Share=false},gpu,false,tmp).Environment.ContainsKey("BLACK_TEA_CACHE_SOURCE"),"local only");
            Check(Profile.Values(custom,gpu)["neural_rendering"]=="on" && Profile.Values(custom,gpu)["ray_reconstruction"]=="on" && Profile.Values(custom,gpu)["upscaler_mode"]=="ultra quality","neural and quality graphics");
            Check(cfg["LARP_MFG_UNLOCKER"]==verified.Mfg && Profile.Values(custom,gpu)["frame_generation"]=="4x","use explicitly selected MFG");
            Check(!Engine.StartInfo(custom,gpu,true,tmp,verified).Environment.ContainsKey("LARP_MFG_UNLOCKER"),"no MFG in shader preparation");
            Check(!Engine.StartInfo(custom with {FG=1},gpu,false,tmp,verified).Environment.ContainsKey("LARP_MFG_UNLOCKER"),"no MFG when generation disabled");
            Check(Engine.StartInfo(custom with {FG=1},gpu,false,tmp,verified).Environment["LARP_STREAMLINE_DIR"]==verified.Streamline,"Reflex paths without generated frames");
            Check((p with {Mode=1,Size=1}).Scale=="0.5","performance rendering scale");
            var demo=new Preferences("unused","","",3,1,2){Mfg=true};
            Check(Profile.Catalog.Length==117 && Profile.Catalog.Select(o=>o.Key).Distinct().Count()==117 && Profile.Keys.Count>50,"core catalog and key bindings");
            var env=Engine.StartInfo(demo,card,false,tmp).Environment;
            Check(new[]{"LARP_UPSCALER","LARP_UPSCALER_SCALE","BLACK_TEA_NR","BLACK_TEA_NR_SCALE","LARP_RR","LARP_FRAME_GENERATOR","LARP_FRAME_GENERATION","LARP_FRAME_RATE","LARP_SHARPENING","LARP_SHARPENER","LARP_REFLEX","LARP_TEXTURE_DETAIL"}.All(k=>!env.ContainsKey(k)),"all F10 fields unlocked");
            Check(env["LARP_ALIAS_SHARE"]=="1" && !Engine.StartInfo(demo with {Mode=2},card,false,tmp).Environment.ContainsKey("LARP_ALIAS_SHARE"),"12 GB alias policy leaves baseline intact");
            var path=Profile.SettingPath(demo,tmp);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,"; keep me\r\n[picture]\r\nneural_rendering = on ; keep this comment\r\nvignette = off\r\n");
            var saved=Profile.Write(demo,card,tmp);
            Check(Profile.Read(path)["neural_rendering"]=="off" && File.ReadAllText(path).Contains("off ; keep this comment") && File.Exists(path+".black-tea.bak"),"launcher seeds INI and retains comments");
            Profile.Merge(path,new(){["neural_rendering"]="on",["neural_rendering_scale"]="50%",["upscaler_mode"]="balanced",["frame_rate"]="40",["texture_detail"]="1 level down",["frame_generation"]="off",["crowd_density"]="85%"});
            var changed=Profile.Sync(saved,tmp);
            Check(changed.Neural && changed.NrScale==1 && changed.Cap==1 && changed.Detail==2 && changed.FG==1 && changed.Overrides["upscaler_mode"]=="balanced","F10 edits imported into launcher");
            var again=Profile.Write(changed,card,tmp);
            Check(again.LastProfile["vignette"]=="off" && again.LastProfile["crowd_density"]=="85%" && again.LastProfile["neural_rendering"]=="on","F10 edits survive relaunch");
            var edited=Profile.Sync(again with {Neural=false},tmp);
            Check(!edited.Neural,"pending launcher changes win over unchanged INI");
            var selected=demo.SetOption("console","Series S").SetOption("ultimateEdition","On").SetOption("viceCityPack","On").SetOption("skipIntro","On")
                .SetOption("streamBudget","4096").SetOption("gameLanguage","en-US").SetOption("output","1920x1200").SetOption("prepareMode","fast");
            var si=Engine.StartInfo(selected,card,false,tmp);
            Check(si.ArgumentList.Contains("series-s") && si.ArgumentList.Contains("-skipToIIS") && si.ArgumentList.Contains("4096") && si.Environment["LARP_RESOLUTION"]=="1920x1200","explicit profile, budgets and screen size");
            Check(si.Environment["LARP_OWNED"]=="9PN4LLBR8RCH,9PLVSSH8849X" && si.Environment["LARP_GAME_LANGUAGE"]=="en-US" && !env.ContainsKey("LARP_OWNED"),"optional content and language");
            Check(Engine.StartInfo(selected,card,true,tmp).ArgumentList.Contains("fast") && selected.SetOption("console","Series X").Model(card)=="series-x","fast prep and profile selection");
            var keyboard=Profile.Write(demo with {Bindings=new(){["MoveUp"]="Up",["SprintMode"]="holda"}},card,tmp);
            Check(Profile.Read(keyboard.KeysAt(tmp))["MoveUp"]=="Up" && Profile.Read(keyboard.KeysAt(tmp))["Prompts"]=="auto","keyboard edits preserve unmapped options");
            var ampere=new Gpu("NVIDIA GeForce RTX 3060",12288);
            var unlocked=Profile.WithValue(demo.SetOption("dlssInt8","m-int8"),"frame_generator","xess").ToggleMfg(true,ampere);
            Check(unlocked.FG==2 && unlocked.MaxFG(ampere)==4 && unlocked.Generator=="dlss" && unlocked.Pick("dlssInt8")=="" && unlocked.ToggleMfg(false,ampere).FG==1,"RTX 30 MFG path and rollback");
            Check(!unlocked.SetOption("dlssInt8","m-int8").Mfg && !unlocked.ToggleMfg(true,new Gpu("GTX 1660",6144)).Mfg,"INT8 and GTX protection");
            var ampereRun=Engine.StartInfo(unlocked with {FG=4},ampere,false,tmp,verified);
            Check(ampereRun.Environment["LARP_MFG_UNLOCKER"]==verified.Mfg && Profile.Values(unlocked with {FG=4},ampere)["frame_generation"]=="4x","RTX 30 launch request");
            var ada=new Gpu("NVIDIA GeForce RTX 4070 Ti SUPER",16384);
            var plainAda=(demo with {Mfg=false,FG=2}).Reset("frame_generation","frame_generator","upscaler");
            Check(plainAda.MaxFG(ada)==2,"Ada native FG limit");
            foreach(int multiplier in new[]{3,4}) {
                var opt=plainAda.ToggleMfg(true,ada) with {FG=multiplier};
                var adaHome=Path.Combine(tmp,"ada-"+multiplier);
                var loaded=Profile.Write(opt,ada,adaHome);
                loaded.Store(adaHome);
                var restoredAda=Profile.Sync(Preferences.Load(ada,adaHome),adaHome);
                Check(restoredAda.FG==multiplier && restoredAda.UnlockerSelected &&
                    Profile.Read(Profile.SettingPath(loaded,adaHome))["frame_generation"]==multiplier+"x" &&
                    Engine.StartInfo(restoredAda,ada,false,adaHome,verified).Environment["LARP_MFG_UNLOCKER"]==verified.Mfg,"Ada launch and round trip "+multiplier);
                var intelFg=Profile.WithValue(restoredAda,"frame_generator","xess");
                var xeEnv=Engine.StartInfo(intelFg,ada,false,adaHome,verified).Environment;
                Check(!intelFg.Mfg && intelFg.Generator=="xess" && intelFg.ActualUpscaler=="dlss" && intelFg.FG==2 &&
                    !xeEnv.ContainsKey("LARP_MFG_UNLOCKER") && xeEnv["LARP_XESS_FG"]=="2","Ada independent XeSS generation "+multiplier);
            }
            File.WriteAllLines(fgLog,["MFG Unlocker: DLL loaded","DLSS frame generation: running status=0x0 presented_each=2 most_generated=1 requested_x=4 configured_x=3 hudless=true"]);
            Check(SessionReview.Read(fgLog).Generation=="MFG loaded / DLSS-G 4x requested / 3x configured / 2x last sample","Ada requested, accepted and reported output remain distinct");
            var legacyScale=Profile.WithValue(demo with {FocusRevision=1},"draw_scale","150%");
            var migratedScale=legacyScale.CurrentStyle();
            var customScale=Profile.WithValue(migratedScale,"draw_scale","125%");
            Check(Profile.Values(migratedScale,card)["draw_scale"]=="100%" &&
                Profile.Values(customScale.CurrentStyle(),card)["draw_scale"]=="125%",
                "one-time distance migration and explicit manual override");
            foreach(var model in Preferences.ConsoleChoices)
                Check(Profile.Values(customScale.SetOption("console",model),card)["draw_scale"]=="100%", "distance reset by "+model);
            foreach(var style in Preferences.PlayOrder)
                Check(Profile.Values(customScale.Focus(style),card)["draw_scale"]=="100%", "distance reset by style "+style);
            var scaleHome=Path.Combine(tmp,"scale-upgrade");
            var scaleFile=Profile.SettingPath(legacyScale,scaleHome);
            Profile.Merge(scaleFile,new(){["draw_scale"]="150%"});
            Profile.Write(migratedScale,card,scaleHome);
            Check(Profile.Read(scaleFile)["draw_scale"]=="100%","stale ini distance is replaced on upgrade");
            var ultraTest=Profile.WithValue(demo.Focus(3),"draw_scale","75%").SetOption("rawReflections","On");
            var ue=Engine.StartInfo(ultraTest,card,false,tmp);
            var bestTest=Engine.StartInfo(ultraTest.Focus(4).SetOption("rawReflections",""),card,false,tmp);
            Check(ue.ArgumentList.Contains("series-x") && ue.Environment["BLACK_TEA_SCENE_PROFILE"]=="auto" && ue.Environment["BLACK_TEA_FOCUS"]=="ULTRA" && ue.Environment["LARP_TEXTURE_DETAIL"]=="full" && !ue.Environment.ContainsKey("LARP_DRAW_SCALE") && ue.Environment["BLACK_TEA_REFLECTIONS"]=="raw" && !ue.Environment.ContainsKey("LARP_TITLE_DENOISERS"),"ULTRA and RAW");
            Check(bestTest.ArgumentList.Contains("series-s") && !bestTest.Environment.ContainsKey("BLACK_TEA_ULTRA") && !bestTest.Environment.ContainsKey("LARP_TITLE_DENOISERS") && bestTest.Environment["BLACK_TEA_VRAM"]=="best","best stays independent of ultra and raw");
            var desktop=new Machine(new Gpu("NVIDIA GeForce RTX 5080",16384),32768,16,3840,2160);
            Check(Gpu.Parse("TEA_GPU\t10de\t8192\tdxgi\tNVIDIA GeForce RTX 4060\r\n") is {IsRtx:true,MiB:8192} &&
                Gpu.Parse("TEA_GPU\t10de\t-1\tdxgi\tBad")==null,"GPU protocol");
            int[] memory=[4096,6144,8192,12288,16384];
            for(int tier=0;tier<memory.Length;tier++)
            {
                var pc=desktop with {Gpu=desktop.Gpu with {MiB=memory[tier]}};
                var plan=PcPresets.Apply(Profile.WithValue(demo,"draw_scale","60%"),pc,tier,true);
                var actual=Profile.Values(plan,pc.Gpu);
                Check(actual["draw_scale"]=="100%" && PcPresets.Recommend(pc).Tier==tier && plan.Resolution==PcPresets.Outputs[tier] &&
                    plan.Model(pc.Gpu)==(tier==4?"series-x":"series-s") && plan.ActualUpscaler=="dlss" &&
                    !plan.Neural && !plan.Ray && !plan.Mfg && plan.FG==1 &&
                    Profile.Catalog.Where(o=>actual.ContainsKey(o.Key)).All(o=>o.Values.Contains(actual[o.Key])),
                    "preset "+PcPresets.Plans[tier].Name);
            }
            Check(PcPresets.Recommend(desktop with {Gpu=new("NVIDIA GeForce RTX 3050",8192)}).Tier==1 &&
                PcPresets.Recommend(desktop with {Gpu=new("NVIDIA GeForce RTX 3060",12288)}).Tier==2 &&
                PcPresets.Recommend(desktop with {Gpu=new("NVIDIA GeForce RTX 5090 Laptop GPU",24576)}).Tier==3 &&
                PcPresets.Recommend(desktop with {RamMiB=8192}).Tier==0 &&
                PcPresets.Recommend(desktop with {Threads=4}).Tier==1,"GPU class, CPU and RAM limits");
            var gtx=desktop with {Gpu=new("NVIDIA GeForce GTX 1660 SUPER",6144)};
            var lowGtx=gtx with {Gpu=new("NVIDIA GeForce GTX 1650",4096)};
            var compatible=PcPresets.Apply(demo with {Neural=true,Ray=true},gtx,1,true,true);
            Check(gtx.Gpu.IsGtx && !gtx.Gpu.IsRtx && PcPresets.Recommend(gtx).Tier==1 &&
                PcPresets.Recommend(lowGtx).Tier==0 && compatible.ActualUpscaler=="off" &&
                !Engine.RequiresDlss(compatible,false) && compatible.FG==1,"GTX route skips RTX-only effects");
            var flagship=desktop with {Gpu=new("NVIDIA GeForce RTX 5090",32768)};
            var native=PcPresets.Apply(demo,flagship,4,true,true);
            Check(PcPresets.Recommend(flagship).Tier==4 && native.Resolution=="3840x2160" && native.Sharpen==1 &&
                Profile.Values(native,flagship.Gpu)["upscaler_mode"]=="native" && native.Detail==1 &&
                native.UpscaleLabel=="DLAA Native","opt-in Ultra 4K native DLAA");
            Check(PcPresets.Apply(demo,flagship,4,true).UpscaleLabel=="DLSS Ultra Quality" &&
                PcPresets.Apply(demo,flagship,4,false,true).ActualUpscaler=="off","native mode requires both DLSS and opt-in");
            Check(Engine.StartInfo(compatible,gtx.Gpu,false,tmp).Environment["LARP_CARD_HEAP_MB"]=="32" &&
                Engine.StartInfo(compatible,card,false,tmp).Environment["LARP_CARD_HEAP_MB"]=="64" &&
                !Engine.StartInfo(native,flagship.Gpu,false,tmp).Environment.ContainsKey("LARP_CARD_HEAP_MB") &&
                !Engine.StartInfo(compatible with {Mode=2},gtx.Gpu,false,tmp).Environment.ContainsKey("LARP_CARD_HEAP_MB") &&
                !Engine.StartInfo(compatible with {Schedule=2},gtx.Gpu,false,tmp).Environment.ContainsKey("LARP_CARD_HEAP_MB"),"card heaps scale without touching Baseline or Recovery");
            var pressure=new Report(10,45,20,0,0,"",null,false);
            Check(PcPresets.Recommend(desktop,pressure).Tier==3 && PcPresets.Recommend(desktop,pressure with {Samples=5}).Tier==4 &&
                PcPresets.Recommend(desktop,pressure with {AtBudget=null,Median=25}).Tier==3,"session headroom");
            var minimum=PcPresets.Apply(selected,desktop,0,false);
            var explicitX=PcPresets.Apply(demo.SetOption("console","Series X"),desktop,0,false);
            Check(PcPresets.Apply(selected,desktop,4,true).Resolution=="3840x2160" && minimum.On("ultimateEdition") && explicitX.Model(card)=="series-x" &&
                PcPresets.Apply(selected,desktop with {Width=1920,Height=1080},4,true).Model(card)=="series-s" &&
                PcPresets.Apply(demo,desktop with {Width=1366,Height=768},4,true).Resolution=="1280x720","preserve console and edition, clamp display");
            foreach(var pcGpu in new[] {card,new Gpu("AMD Radeon RX 7800 XT",16384)}) {
                foreach(int focus in Enumerable.Range(0,5)) {
                    var autoConsole=demo.SetOption("console","").Focus(focus);
                    Check(autoConsole.Model(pcGpu)==(focus==3?"series-x":"series-s") &&
                        autoConsole.SetOption("console","invalid").Model(pcGpu)==autoConsole.Model(pcGpu),"automatic console "+focus);
                    var forced=demo.SetOption("console","Series S").Focus(focus);
                    var pro=demo.SetOption("console",Preferences.ProPreset).Focus(focus);
                    var proInfo=Engine.StartInfo(pro,pcGpu,false,tmp);
                    var xInfo=Engine.StartInfo(forced.SetOption("console","Series X"),pcGpu,false,tmp);
                    const string sceneKey="BLACK_TEA_SCENE_PROFILE";
                    var sInfo=Engine.StartInfo(forced,pcGpu,false,tmp);
                    var autoInfo=Engine.StartInfo(autoConsole,pcGpu,false,tmp);
                    Check(sInfo.ArgumentList.Contains("series-s") && sInfo.Environment[sceneKey]=="series-s" &&
                        xInfo.Environment[sceneKey]=="series-x" && proInfo.Environment[sceneKey]=="pro-rt" &&
                        new[]{sInfo,xInfo,proInfo}.All(start=>!start.Environment.ContainsKey("BLACK_TEA_ULTRA") &&
                            start.Environment["LARP_RESOLUTION"]==autoInfo.Environment["LARP_RESOLUTION"]) &&
                        autoInfo.Environment[sceneKey]=="auto" && !autoInfo.Environment.ContainsKey("BLACK_TEA_ULTRA") &&
                        !Engine.StartInfo(pro,pcGpu,true,tmp).Environment.ContainsKey(sceneKey) &&
                        Engine.StartInfo(pro.Recovery(),pcGpu,false,tmp).Environment[sceneKey]=="series-x",
                        "scene profile independent of focus, resolution and shader preparation "+focus);
                    Check(forced.Model(pcGpu)=="series-s" && xInfo.ArgumentList.Contains("series-x") &&
                        proInfo.ArgumentList.SequenceEqual(xInfo.ArgumentList) && proInfo.Environment["BLACK_TEA_MATERIAL_AF"]=="16" &&
                        (xInfo.Environment.TryGetValue("BLACK_TEA_MATERIAL_AF",out var af)?af:null)== (focus==3?"8":focus==4?"4":null) &&
                        proInfo.Environment.Where(kv=>kv.Key!="BLACK_TEA_MATERIAL_AF" && kv.Key!="BLACK_TEA_SCENE_PROFILE").OrderBy(kv=>kv.Key)
                            .SequenceEqual(xInfo.Environment.Where(kv=>kv.Key!="BLACK_TEA_MATERIAL_AF" && kv.Key!="BLACK_TEA_SCENE_PROFILE").OrderBy(kv=>kv.Key)) &&
                        Engine.Header(pro,pcGpu).Contains("Console PS5 PRO+RT") && !Engine.StartInfo(pro,pcGpu,true,tmp).Environment.ContainsKey("BLACK_TEA_MATERIAL_AF"),
                        "manual console, Pro filtering and shader isolation "+focus);
                }
            }
            var limits=demo.SetOption("cardBudget","8192").SetOption("streamBudget","3072").SetOption("keptMipsMb","200");
            var fullPolicy=limits.SetOption("fullVram","On");
            foreach(var device in new[]{card,new Gpu("AMD Radeon RX 7800 XT",16384)}) {
                var more=Engine.StartInfo(fullPolicy,device,false,tmp);
                var regular=Engine.StartInfo(limits,device,false,tmp);
                Check(more.Environment["BLACK_TEA_VRAM"]=="full" && more.Environment["LARP_TEXTURE_DETAIL"]=="full" &&
                    int.Parse(more.Environment["LARP_KEPT_MIPS_MB"]!)>200 && !more.ArgumentList.Contains("--card-budget") &&
                    !more.ArgumentList.Contains("--stream-budget") && regular.ArgumentList.Contains("--stream-budget") &&
                    regular.ArgumentList.Contains("--card-budget") && regular.Environment["LARP_KEPT_MIPS_MB"]=="200" &&
                    Engine.StartInfo(fullPolicy with {Schedule=2},device,false,tmp).Environment["BLACK_TEA_VRAM"]!="full" &&
                    Engine.StartInfo(fullPolicy,device,true,tmp).Environment["BLACK_TEA_VRAM"]!="full","optional VRAM policy "+device.Name);
                var low=Engine.StartInfo(demo.Focus(3).SetOption("console","Series S").Reflection("Enhanced"),device,false,tmp);
                Check(low.Environment["BLACK_TEA_REFLECTIONS"]=="enhanced" && !low.Environment.ContainsKey("LARP_TEXTURE_DETAIL") &&
                    low.Environment["BLACK_TEA_SCENE_PROFILE"]=="series-s","low profile can boost reflections independently");
            }
            var proMode=demo.SetOption("console",Preferences.ProPreset);
            Check(proMode.Recovery().Pro && proMode.Recovery().MaterialAf==0 && PcPresets.Apply(proMode,desktop,2,true).Pro,
                "preserve Pro choice across presets and suspend AF during recovery");
            Check(!Engine.RequiresDlss(minimum,false) && minimum.ActualUpscaler=="off" &&
                Engine.RequiresDlss(minimum with {Neural=true},false) && !Engine.RequiresDlss(demo,true),"optional DLSS runtime");
            var lowRam=new Dictionary<string,string?>{["LARP_KEEP_GRAPHICS_PIPELINES"]="1"};
            PcPresets.LimitMemory(lowRam,minimum,8192,4);
            Check(lowRam["LARP_ARENA_KEEP"]=="128" && lowRam["LARP_PIPELINE_WORKERS"]=="2" &&
                !lowRam.ContainsKey("LARP_KEEP_GRAPHICS_PIPELINES"),"low-memory working set");
            lowRam.Clear();
            PcPresets.LimitMemory(lowRam,minimum with {Mode=2},8192,4);
            Check(lowRam.Count==0,"baseline bypass");
            Check(CompileBatch.Parse("PROGRESS 10/20")?.Ratio==0.5 && CompileBatch.Parse("PROGRESS 7/0")==null && CompileBatch.Parse("PROGRESS 9/5")==null,"bounded preparation meter");
            foreach(var field in Profile.Catalog.Where(o=>o.Key!="resolution"))
                foreach(string value in field.Values)
                    if(Profile.Values(Profile.WithValue(demo,field.Key,value),card)[field.Key]!=value)
                        throw new Exception("round trip: "+field.Key+" "+value);
            Check(true,"every catalog value maps to a valid title setting");
            foreach(bool windowed in new[]{true,false})
            {
                var psi=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,windowed?"--child --window":"--child")
                    {UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
                using var session=new GameSession(psi,!windowed,Path.Combine(tmp,$"test-{windowed}.log"),"test");
                var running=session.Run();
                if(windowed)
                {
                    bool closed=session.RequestClose().GetAwaiter().GetResult();
                    if(!closed)session.ForceStop();
                    var code=running.GetAwaiter().GetResult();Console.WriteLine($"close={closed} exit={code}");Check(closed && code==0 && !session.Forced,"clean stop via WM_CLOSE");
                }
                else
                {
                    session.ForceStop();
                    running.GetAwaiter().GetResult();
                    Check(session.Forced && session.Finished,"cancel owned preparation process");
                }
            }
            {
                var psi=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,"--child")
                    {UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
                var lifecycle=Path.Combine(tmp,"timeout.log");
                using(var session=new GameSession(psi,false,lifecycle,"test")) {
                    var job=session.Run();
                    var timeout=session.RequestClose(250);
                    Check(!timeout.IsCompleted && !timeout.GetAwaiter().GetResult() && !session.Forced &&
                        session.StopRequested && !session.Finished,"a missing window times out without automatic termination");
                    session.ForceStop();
                    job.GetAwaiter().GetResult();
                    Check(session.Finished && session.Forced,"owned stop still works after timeout");
                }
                var log=File.ReadAllText(lifecycle);
                Check(log.Contains("Clean close timed out") && log.Contains("Core exited with code"),"preserve stop diagnostics");
            }
            string[] example = [
                "NVIDIA material flicker workaround: first pipeline using unpromoted bindings",
                "DLSS neural rendering: GPU timing serial=123 gpu_eval_us=2600.0 gpu_pass_us=3000.0",
                "hitch: frame interval exceeded threshold dt_ms=66.2 thin_wait_ms=12.4 pso_wait_ms=8.5",
                "cache reuse checkpoint=startup shared_shader_candidates=20 shared_pso_loaded=24 shader_hits=80 shader_misses=30",
                "60.0 fps, 16.7 ms/frame (1.0 ms preparing), 500 draws/frame",
                "20.0 fps, 50.0 ms/frame (4.1 ms preparing), 4000 draws/frame",
                "30.0 fps, 33.3 ms/frame (4.1 ms preparing), 5400 draws/frame",
                "40.0 fps, 25.0 ms/frame (4.1 ms preparing), 8010 draws/frame",
                "card memory summary card_mb=8100 budget_samples=900 over_target_samples=600 at_budget_samples=450"
            ];
            Check(Report.Parse(example) is {Median:30, Samples:3, AtBudget:50, NeuralMs:3, GuardActive:true,TranslationHitches:1,PrepMs:4.1,PeakMiB:8100,PipelineHitches:1, Hitches:1},"report skips low-draw intervals");
            const string interval="times between presents over 182 frames: shortest 17.0 ms, median 25.1, 95th percentile 30.6, 99th 36.2, longest 40.1";
            Check(Report.Parse(new[]{interval,"60 fps, 16.7 ms/frame () 5 draws/frame"}.Concat(example))?.BusyP95==null &&
                Report.Parse(new[]{interval,"40 fps, 25.0 ms/frame () 5500 draws/frame"}.Concat(example)) is {BusyP95:30.6,BusyP99:36.2},
                "pacing percentiles paired with busy intervals only");
            Check(Report.Parse(example.Concat([
                "card memory summary copy_live_mib=28 copy_kept_mib=80 card_mb=8000 window_peak_mib=8700 min_headroom_mb=210",
                "card memory summary copy_live_mib=44 copy_kept_mib=84 card_mb=8150 window_peak_mib=8300 min_headroom_mb=-1",
                "hitch: frame interval exceeded threshold thin_wait_ms=16.2 thin_inline_ms=7.1 thin_sleep_ms=8.7"
            ])) is {PeakMiB:8700,HasWindowPeaks:true,MinRoomMiB:-1,CopyPeakMiB:84,CopyGapMiB:52,WorkerWaitHitches:1,InlineHitches:0},
                "window peaks, paired copy costs, signed headroom and list timing breakdown");
            using(var load=new GpuLoad()) {
                foreach(uint x in new uint[]{95,100,101,93,97,90})load.Record(x);
                var actual=load.Drain();
                Check(actual==" device_busy_sum=475 device_busy_samples=5" && load.Drain()=="","reset device samples, ignore invalid values");
                var traffic="frame preparation: mean us per frame frames=150 over_40ms=10 frame_wait_us=250 heavy_frames=120 heavy_us=4000000 heavy_40=10 heavy_65=2";
                var light=traffic.Replace("heavy_frames=120","heavy_frames=10").Replace("frame_wait_us=250","frame_wait_us=25000");
                Check(Report.Parse(example.Concat([traffic+actual,traffic+actual,light+actual.Replace("475","50")])) is
                    {DeviceBusy:95,PacingWaitMs:0.25},"measure device use only with sustained heavy load");
                Check(Report.Parse(example.Concat([traffic+actual,traffic+actual.Replace("475","900")]))?.DeviceBusy==null,
                    "no estimate with invalid or insufficient utilization samples");
                const string trace="the card's time by what ran (LARP_CARD_TIMES), the longest stretch in ms): between lists 7.119 (8.0, 5.000); layer: test 2.127 (1.0, 2.128); compute abc 1.100 (1.0, 1.100); the draws of all pipelines";
                const string weighted="time by what ran (LARP_CARD_TIMES), per frame over 100 frames: the longest stretch in ms): first 4.00 (1.0, 5.0); second 1.00 (1.0, 1.5)";
                var longer=weighted.Replace("100 frames","400 frames").Replace("4.00","0.50").Replace("1.00","2.00");
                Check(Report.Parse(example.Concat([traffic,weighted,traffic,longer]))?.CostliestPass?.StartsWith("second")==true,
                    "weight recurring GPU passes by frames represented rather than number of reports");
                Check(Report.Parse(example.Concat([traffic,trace,traffic,trace]))?.CostliestPass?.StartsWith("layer: test")==true &&
                    Report.Parse(example.Concat([traffic,trace,light,trace]))?.CostliestPass==null,"rank recurring GPU passes without counting gaps or menus");
                if(args.Contains("--test-nvml")) {
                    using var cancelMemory=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    bool receivedMemory=false;
                    var memoryTask=Task.Run(()=>GpuLoad.WatchMemory((total,used)=>{
                        Console.WriteLine($"NVML memory sample {used}/{total} MiB");
                        if(total>0 && used>=0 && used<=total){receivedMemory=true;cancelMemory.Cancel();}
                    },cancelMemory.Token));
                    load.Start();
                    System.Threading.Thread.Sleep(3650);
                    Check(memoryTask.Wait(1200) && receivedMemory,"VRAM watcher exits promptly");
                    var readings=load.Drain();
                    Check(readings.Contains("device_busy_samples="),"hardware NVML device "+readings);
                }
            }
            Check(Report.Parse(example.Take(5))==null,"insufficient samples");
            Check(Report.Parse(example.Concat(["card memory summary copy_live_mib=40 copy_kept_mib=64", "host GPU failure"])) is
                {DeviceLost:true,CopyPeakMiB:64},"flag interrupted reports and separate retained copy memory");
            File.WriteAllLines(Path.Combine(tmp,"demo-play-0.log"),new[]{ Engine.Header(demo with { Mode=0 },card) }.Concat(example));
            Check(Report.Summary(tmp,demo,card).Contains("shared PSOs loaded 24") && !Report.Summary(tmp,demo with { Size=2 },card).Contains("FPS"),
                "matched resolution only");
            Check(PcPresets.Recent(tmp,card)?.AtBudget==50 && PcPresets.Recent(tmp,desktop.Gpu)==null,"session adapter isolation");
            File.WriteAllLines(Path.Combine(tmp,"rc1-play-0.log"),new[]{ Engine.Header(demo with { Mode=0 },card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.1 |") }.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"old-play-0.log"),new[]{ Engine.Header(demo with { Mode=0 },card).Replace(Engine.ReleaseVersion+" |","0.5 |") }.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"previous-play-0.log"),new[]{ Engine.Header(demo with { Mode=0 },card).Replace(Engine.ReleaseVersion+" |","0.5.1 |") }.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"stable60-play-0.log"),new[]{ Engine.Header(demo with { Mode=0 },card).Replace(Engine.ReleaseVersion+" |","0.6.0 |") }.Concat(example));
            foreach(int focus in new[]{0,2})
                File.WriteAllLines(Path.Combine(tmp,$"priority{focus}-play-0.log"),new[]{ Engine.Header(demo with {Mode=0,RenderFocus=focus},card) }.Concat(example));
            var syncOn=demo.SetOption("vsync","On") with {NoTearing=false};
            Check(Engine.Header(syncOn,card).Contains("PreventTearing False | VSync True") &&
                Engine.StartInfo(syncOn,card,false,tmp).Environment["LARP_VSYNC"]=="1","distinguish VSync from tearing");
            var oldSync=Engine.Header(demo with {Mode=0},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.14 |")
                .Replace(" | PreventTearing False | VSync False"," | Sync False");
            File.WriteAllLines(Path.Combine(tmp,"rc14-play-0.log"),new[]{oldSync}.Concat(example));
            var priorHeader=Engine.Header(demo with {Mode=0,RenderFocus=0},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.29 |");
            File.WriteAllLines(Path.Combine(tmp,"rc29-play-0.log"),new[]{priorHeader}.Concat(example));
            var rc9Header=Engine.Header(demo.Focus(3) with {Mode=0},card).Replace(Engine.ReleaseVersion+" |","0.8.2-rc.9 |");
            File.WriteAllLines(Path.Combine(tmp,"rc9-play-0.log"),new[]{rc9Header}.Concat(example));
            var comparison=Report.Summary(tmp,demo,card);
            Check(comparison.Contains("0.8.2-rc.9   /   ULTRA") &&
                !Report.Summary(tmp,demo.SetOption("console",Preferences.ProPreset),card).Contains("0.8.2-rc.9   /   ULTRA"),"keep previous Ultra logs separate from Pro");
            Check(comparison.Contains("0.7.0-rc.29   /   FPS"),"preserve RC29 comparisons");
            Check(comparison.Contains("0.7.0-rc.14   /"),"read previous no-tearing label");
            Check(comparison.Contains(Engine.ReleaseVersion+"   /   Graphics") && comparison.Contains(Engine.ReleaseVersion+"   /   FPS") &&
                comparison.Contains(Engine.ReleaseVersion+"   /   Balanced"),"show all priorities without merging their frame rates");
            var heavySample=System.Text.RegularExpressions.Regex.Replace(interval,@"over \d+ frames:", "over 100 frames:");
            var pairTest=Report.Parse(new[]{"frame preparation: frames=90 over_40ms=89",heavySample,"22 fps, 45.4 ms/frame () 5100 draws/frame",
                "frame preparation: frames=100 over_40ms=3",heavySample,"32 fps, 31.2 ms/frame () 5500 draws/frame"}.Concat(example));
            Check(pairTest is {HeavyWindows:1, HeavySlow:3, HeavyFps:32},"pair high draw counts with matching interval lengths only");
            Check(comparison.Contains("0.7.0-rc.1   /") && comparison.Contains(Engine.ReleaseVersion+"   /") && comparison.Contains("0.5.0   /") && comparison.Contains("0.5.1   /") && comparison.Contains("List stalls 1"),"A/B report matches old settings and separates releases");
            var directTest=Report.Parse(new[]{
                "frame preparation: frames=123 over_40ms=35 heavy_frames=60 heavy_us=3000000 heavy_40=30 heavy_65=2",
                "frame preparation: frames=90 over_40ms=15 heavy_frames=40 heavy_us=1000000 heavy_40=10 heavy_65=1",
                "frame preparation: frames=50 over_40ms=15 heavy_frames=150 heavy_us=1234567 heavy_40=12 heavy_65=0"
            }.Concat(example));
            Check(directTest is {ExactFrames:100,HeavyFps:25,HeavySlow:40,SevereFrames:3,HeavyWindows:2},
                "weight exact high-draw frames by elapsed time and reject invalid counts");
            File.WriteAllLines(Path.Combine(tmp,"rc3-play-0.log"),new[]{ Engine.Header(demo with {Mode=0,RenderFocus=2},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.3 |") }.Concat(example));
            Check(Report.Summary(tmp,demo,card).Contains("rc.3   /   Graphics"),"preserve RC3 render priority history");
            var rc4=Engine.Header(demo with {Mode=0,RenderFocus=0},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.4 |");
            File.WriteAllLines(Path.Combine(tmp,"rc4-play-0.log"),new[]{rc4}.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"rc4z-play-0.log"),new[]{rc4,"settings       menu: neural_rendering on -> off"}.Concat(example));
            var priorRc3=rc4.Replace("0.7.0-rc.4 |","0.8.2-rc.3 |").Replace(" | Game reflections","");
            File.WriteAllLines(Path.Combine(tmp,"old082-play-0.log"),new[]{priorRc3}.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"old082b-play-0.log"),new[]{priorRc3.Replace(" | Focus FPS"," | Enhanced reflections | Focus FPS")}.Concat(example));
            var cleanAndEdited=Report.Summary(tmp,demo,card);
            Check(cleanAndEdited.Split("0.8.2-rc.3   /   FPS").Length==2 &&
                !Report.Summary(tmp,demo.Reflection("RAW"),card).Contains("0.8.2-rc.3   /   FPS"),
                "prior RC3 reports stay separate by reflection mode");
            Check(cleanAndEdited.Split("0.7.0-rc.4   /   FPS").Length==3 && cleanAndEdited.Contains("MIXED SETTINGS"),
                "edited RC4 sessions do not displace unchanged sessions");
            using(var locked=new FileStream(Path.Combine(tmp,"zzz-play-0.log"),FileMode.Create,FileAccess.Write,FileShare.None))
                Check(Report.Summary(tmp,demo,card)==cleanAndEdited,"a locked session does not block the rest of the report");
            var log6=Path.Combine(tmp,"rc6-play-0.log");
            File.WriteAllLines(log6,new[]{ Engine.Header(demo with {Mode=0,RenderFocus=2},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.6 |").Replace("Focus Graphics","Focus Ultra"),
                "generic.cpp:744[manageVRAM] Allocated 12161.66MB which is more than allowed by the VRAM budget 10928.93MB",
                "streaming pressure: far streamed textures thinned to level 4 of 4 level=4 pool_mb=4115"}.Concat(example));
            var pressureReview=SessionReview.Read(log6);
            Check(pressureReview.Policy=="Ultra" && pressureReview.Stats is {BudgetWarning:true,MaxPressure:4} &&
                Report.Summary(tmp,demo,card).Contains("rc.6   /   Ultra"),"RC6 Ultra pressure warnings survive missing memory windows");
            Check(Report.Parse(example.Concat(new[]{"card memory summary ultra_samplers=31 secondary_bias_samplers=11"})) is {Filtered:31,Secondary:11},
                "actual sampler changes appear in diagnostic records");
            var log5=Path.Combine(tmp,"rc5-play-0.log");
            File.WriteAllLines(log5,new[]{Engine.Header(demo with {Mode=0,RenderFocus=2},card).Replace(Engine.ReleaseVersion+" |","0.7.0-rc.5 |"),"host GPU failure"}.Concat(example));
            Check(Report.Summary(tmp,demo,card).Contains("INTERRUPTED") && SessionReview.Read(log5).Policy=="Graphics",
                "separate interrupted runs and retain RC5 priority");
            var rx=Gpu.Parse("TEA_GPU\t1002\t16384\tdxr11\tAMD Radeon RX 9070 XT")!;
            var rx6=Gpu.Parse("TEA_GPU\t1002\t8192\tdxr11\tAMD Radeon RX 6600")!;
            var rtxPrefs=(demo with {Runtime=tmp,FG=4,Neural=true,Ray=true,Mfg=true,Boost=true}).SetOption("dlssInt8","auto-performance");
            var amd=rtxPrefs.ForDevice(rx);
            Check(Engine.StartInfo(amd with { Dred=true },rx,false,tmp).Environment["LARP_D3D12_DRED"]=="1"
                && !Engine.StartInfo(amd with { Dred=false },rx,false,tmp).Environment.ContainsKey("LARP_D3D12_DRED")
                && !Engine.StartInfo(amd with { Dred=true },rx,true,tmp).Environment.ContainsKey("LARP_D3D12_DRED"),
                "Radeon marker scope respects the diagnostic switch");
            var radeonHome=Path.Combine(tmp,"device-profiles");
            rtxPrefs.Store(radeonHome);
            var originalRtx=File.ReadAllText(Path.Combine(radeonHome,"launcher.json"));
            amd.Store(radeonHome);
            Check(Preferences.Load(rx,radeonHome).RadeonProfile && File.ReadAllText(Path.Combine(radeonHome,"launcher.json"))==originalRtx,"Radeon settings preserve RTX profile");
            Check(rx.IsAmd && rx.Family=="AMD Radeon" && PcPresets.Recommend(new(rx,32768,16,3840,2160)).Tier==4 &&
                PcPresets.Recommend(new(rx6,32768,16,1920,1080)).Tier==2,"Radeon tiers use model and memory");
            var radeonValues=Profile.Values(rtxPrefs,rx);
            Check(radeonValues["upscaler"]==(Engine.FsrReady(tmp)?"fsr":"off") && radeonValues["neural_rendering"]=="off" &&
                  radeonValues["frame_generator"]=="fsr" && radeonValues["frame_generation"]=="off" && radeonValues["reflex"]=="off" &&
                  radeonValues["ray_reconstruction"]=="off" && !amd.Mfg,"migrate RTX-only options safely");
            Check(!RadeonScheduling.UseOverlap(6,false) && RadeonScheduling.UseOverlap(8,true) &&
                !RadeonScheduling.UseOverlap(8,false) && RadeonScheduling.UseOverlap(12,false),"physical core scheduling");
            File.WriteAllLines(fgLog,["XeSS frame generation: XeLL low latency unavailable; using normal presentation"]);
            Check(SessionReview.Read(fgLog).Generation=="XeSS FG unavailable","XeLL initialization failure is visible");
            File.WriteAllLines(fgLog,["XeSS frame generation: its swap chain presents version=1.3 asked=4 most=2 multiplier=2",
                "XeSS frame generation: 30.0 presents a second, 56.0 pictures shown"]);
            Check(SessionReview.Read(fgLog).Generation=="XeSS 4x requested / 2x configured / 30.0 base / 56.0 output FPS","XeSS reports measured frames independently of request");
            var fsr=Profile.WithValue(amd,"upscaler","fsr") with {FG=2};
            foreach(int requested in new[]{2,3,4}) {
                var xe=Profile.WithValue(fsr,"frame_generator","xess") with {FG=requested};
                var e=Engine.StartInfo(xe,rx,false,tmp).Environment;
                Check(xe.ForDevice(rx).FG==requested && e["LARP_XESS_FG"]==requested.ToString() &&
                    !e.ContainsKey("LARP_MFG_UNLOCKER") && Profile.Values(xe,rx)["frame_generator"]=="xess" && xe.ActualUpscaler=="fsr","independent XeSS request "+requested);
            }
            Check(Engine.StartInfo(fsr.SetOption("asyncCompute","On"),rx,false,tmp).Environment["LARP_ASYNC_COMPUTE"]=="1" &&
                Engine.StartInfo(fsr.SetOption("asyncCompute","On") with {Schedule=2},rx,false,tmp).Environment["LARP_ASYNC_COMPUTE"]=="0","Radeon scheduling override and recovery");
            Check(fsr.ForDevice(rx).FG==2 && fsr.ForDevice(rx).ActualUpscaler=="fsr" && fsr.MaxFG(rx)==2,"Radeon FSR 2x remains selectable");
            foreach(bool prepare in new[]{true,false}) {
                var re=Engine.StartInfo(rtxPrefs,rx,prepare,tmp,new("dlss","sl","mfg",new(){["LARP_DLSS_INT8"]="on"})).Environment;
                Check(Path.GetFileName(re["LARP_SHADER_REPLACE"])=="shader-radeon","separate AMD replacement set "+prepare);
                Check(!re.Keys.Any(k=>k.StartsWith("LARP_NVIDIA")||k.Contains("DLSS")||k.Contains("MFG")||k.Contains("STREAMLINE")||k=="TEA_DRIVE_CASE"),"Radeon clean launch "+prepare);
            }
            var baselineEnv=Engine.StartInfo(demo,card,false,tmp).Environment;
            var disabled=rtxPrefs.SetOption("sceneRt","Off");
            foreach(var adapter in new[]{card,rx})
            foreach(var prepMode in new[]{true,false})
            {
                var normal=Engine.StartInfo(rtxPrefs,adapter,prepMode,tmp).Environment;
                Check(normal["LARP_RT"]=="hardware" && !normal.ContainsKey("BLACK_TEA_RT_DISTANT_LIGHTS"),
                    "default scene shadows "+adapter.Family+" preparation "+prepMode);
                foreach(var choice in new[]{"Off","Reduced"})
                {
                    var reduced=rtxPrefs.SetOption("sceneRt",choice);
                    var launch=Engine.StartInfo(reduced,adapter,prepMode,tmp).Environment;
                    Check(launch["LARP_RT"]=="hardware" && launch["BLACK_TEA_RT_DISTANT_LIGHTS"]=="off" &&
                        Profile.Values(reduced,adapter)["ray_reconstruction"]=="off",
                        "keep lighting structures for "+choice+" on "+adapter.Family+" preparation "+prepMode);
                }
            }
            var savedOff=Profile.Write(disabled,card,Path.Combine(tmp,"rt-off"));
            Check(savedOff.Ray && !savedOff.UseRayReconstruction && savedOff.SetOption("sceneRt","").UseRayReconstruction &&
                Engine.Header(savedOff,card).Contains("Scene RT Reduced"),"Reduced RT preserves saved RR choice and labels session");
            Check(!baselineEnv.ContainsKey("BLACK_TEA_FSR_EDGES") &&
                Engine.StartInfo(fsr,rx,false,tmp).Environment["BLACK_TEA_FSR_EDGES"]=="1" &&
                !Engine.StartInfo(fsr.SetOption("fsrEdges","Manual"),rx,false,tmp).Environment.ContainsKey("BLACK_TEA_FSR_EDGES"),
                "Radeon FSR edge guard is reversible and vendor scoped");
            Check(Path.GetFileName(baselineEnv["LARP_SHADER_REPLACE"])=="shader-replace","preserve RC5 NVIDIA replacement set");
            Check((demo with {RenderFocus=3}).PlayId==4 && Preferences.FocusNames.SequenceEqual(new[]{"FPS","GIVE THE BEST","ULTRA"}) &&
                Preferences.PlayOrder.SequenceEqual(new[]{0,4,3}),"legacy priorities migrate to middle style");
            foreach(int focus in new[]{0,1,2}) {
                var focused=demo with {RenderFocus=focus};
                var e=Engine.StartInfo(focused,card,false,tmp).Environment;
                bool tiled=card.IsRtx && focused.Schedule!=2;
                bool planned=(card.IsRtx || focus==0) && focused.Schedule!=2;
                Check(e["BLACK_TEA_FOCUS"]==focused.FocusName && e.Count==baselineEnv.Count+(planned?1:0)-(baselineEnv.ContainsKey("BLACK_TEA_BIND_PLAN")?1:0)+
                        (focus==0 && tiled?1:0)-(baselineEnv.ContainsKey("BLACK_TEA_VRS")?1:0)+(focus==4?1:0) &&
                    (e.TryGetValue("BLACK_TEA_MATERIAL_AF",out var level)?level:null)==(focus==4?"4":null) &&
                    e.ContainsKey("BLACK_TEA_VRS")== (focus==0 && tiled) &&
                    e.ContainsKey("BLACK_TEA_BIND_PLAN")==planned &&
                    e.ContainsKey("LARP_SHARPEN_RCAS_TILE")==tiled &&
                    e.All(pair=>pair.Key is "BLACK_TEA_FOCUS" or "BLACK_TEA_VRS" or "LARP_SHARPEN_RCAS_TILE" or "BLACK_TEA_BIND_PLAN" or "BLACK_TEA_MATERIAL_AF" || baselineEnv[pair.Key]==pair.Value) &&
                    Profile.Values(demo,card).OrderBy(x=>x.Key).SequenceEqual(Profile.Values(focused,card).OrderBy(x=>x.Key)) &&
                    !Engine.StartInfo(focused,card,true,tmp).Environment.ContainsKey("BLACK_TEA_FOCUS"),
                    "render priority policy preserves the saved profile "+focus);
            }
            var priorFullRate=Environment.GetEnvironmentVariable("BLACK_TEA_FULL_RATE");
            try {
                Environment.SetEnvironmentVariable("BLACK_TEA_FULL_RATE","1");
                Check(Engine.StartInfo(demo.Focus(0),card,false,tmp).Environment["BLACK_TEA_FULL_RATE"]=="1" &&
                    !Engine.StartInfo(demo.Focus(0),card,true,tmp).Environment.ContainsKey("BLACK_TEA_FULL_RATE") &&
                    !Engine.StartInfo(demo.Focus(1),card,false,tmp).Environment.ContainsKey("BLACK_TEA_FULL_RATE"),
                    "full-rate override reaches only FPS gameplay");
                Environment.SetEnvironmentVariable("BLACK_TEA_FULL_RATE","0");
                Check(!Engine.StartInfo(demo.Focus(0),card,false,tmp).Environment.ContainsKey("BLACK_TEA_FULL_RATE"),
                    "ignore disabled full-rate override");
            } finally { Environment.SetEnvironmentVariable("BLACK_TEA_FULL_RATE",priorFullRate); }
            var rx7=Gpu.Parse("TEA_GPU\t1002\t12288\tdxr11\tAMD Radeon RX 7700 XT")!;
            var rx5=Gpu.Parse("TEA_GPU\t1002\t8192\tdxr10\tAMD Radeon RX 5700 XT")!;
            Check(rx7.RadeonFamily==7 && rx.RadeonFamily==9 && rx6.RadeonFamily==6 &&
                !rx5.NativeRadeon && !card.NativeRadeon,"native Radeon adapter selection");
            Check(RadeonScheduling.UseOverlap(rx7,8,false) && RadeonScheduling.UseOverlap(rx,8,false)
                && !RadeonScheduling.UseOverlap(rx6,8,false) && !RadeonScheduling.UseOverlap(rx7,6,false)
                && !RadeonScheduling.UseOverlap(rx6 with {MiB=4096},12,false)
                && RadeonScheduling.UseOverlap(rx6 with {MiB=12288},10,false),"Radeon overlap headroom");
            Check(Engine.StartInfo(fsr.SetOption("asyncCompute","Off"),rx,false,tmp).Environment["LARP_ASYNC_COMPUTE"]=="0",
                "Radeon manual scheduling wins over automatic overlap");
            foreach(var board in new[]{card,rx,rx6,rx7,rx5})
            foreach(int priority in Enumerable.Range(0,5)) {
                var policy=demo.Focus(priority) with {Schedule=0};
                var normal=Engine.StartInfo(policy,board,false,tmp).Environment;
                var recovery=Engine.StartInfo(policy with {Schedule=2},board,false,tmp).Environment;
                var planPrep=Engine.StartInfo(policy,board,true,tmp).Environment;
                const string key="BLACK_TEA_BIND_PLAN";
                foreach (var nativeOption in new[]{"BLACK_TEA_NATIVE_HDR","BLACK_TEA_NATIVE_MESH"}) {
                    Check(normal.ContainsKey(nativeOption)==(board.IsRtx || board.RadeonFamily is 7 or 9 && nativeOption=="BLACK_TEA_NATIVE_MESH") &&
                        (!normal.ContainsKey(nativeOption) || normal[nativeOption]=="1") &&
                        !recovery.ContainsKey(nativeOption) && !planPrep.ContainsKey(nativeOption),
                        "native graphics scope "+nativeOption+" "+board.Name+" "+priority);
                }
                const string vrs="BLACK_TEA_RADEON_VRS";
                bool supported=board.IsRtx || board.NativeRadeon;
                var on=Engine.StartInfo(policy.SetOption("materialVrs","On"),board,false,tmp).Environment;
                var vrsOff=Engine.StartInfo(policy.SetOption("materialVrs","Off").SetOption("noiseGuard","Original").SetOption("objectUploads","Queued"),board,false,tmp).Environment;
                Check(on.ContainsKey("BLACK_TEA_VRS")==supported && vrsOff.ContainsKey("BLACK_TEA_FULL_RATE") &&
                    !vrsOff.ContainsKey("BLACK_TEA_VRS") && !vrsOff.ContainsKey(vrs) && !vrsOff.ContainsKey("BLACK_TEA_NOISE") &&
                    !vrsOff.ContainsKey("LARP_OBJECT_DIRECT") && !vrsOff.ContainsKey("BLACK_TEA_PARTIAL_UPLOADS"),
                    "manual VRS, original filter and queued uploads "+board.Name+" "+priority);
                Check(normal.ContainsKey("BLACK_TEA_VRS")== (supported && priority==0) &&
                    normal.ContainsKey("BLACK_TEA_NOISE")==supported &&
                    normal.ContainsKey("BLACK_TEA_FSR_DENOISE")==board.NativeRadeon &&
                    normal.ContainsKey("BLACK_TEA_DLSS_PHASES")==board.IsRtx &&
                    normal.ContainsKey("LARP_OBJECT_DIRECT")== (supported && board.MiB>=6000 && policy.Mode!=2),
                    "auto material and transfer policy "+board.Name+" "+priority);
                foreach(var opt in new[]{"BLACK_TEA_VRS","BLACK_TEA_NOISE","BLACK_TEA_FSR_DENOISE","BLACK_TEA_DLSS_PHASES","LARP_OBJECT_DIRECT","BLACK_TEA_PARTIAL_UPLOADS"})
                    Check(!planPrep.ContainsKey(opt) && !recovery.ContainsKey(opt),"recovery and prep "+opt+" "+board.Name+" "+priority);
                Check(normal.ContainsKey(vrs)==(board.NativeRadeon && priority==0 && !normal.ContainsKey("BLACK_TEA_FULL_RATE"))
                    && !planPrep.ContainsKey(vrs) && !recovery.ContainsKey(vrs),"Radeon VRS scope "+board.Name+" "+priority);
                Check(normal.ContainsKey(key)==(board.RadeonFamily!=6 && (board.IsRtx || board.NativeRadeon || priority is 0 or 4)) &&
                    (!normal.ContainsKey(key) || normal[key]=="1") &&
                    !recovery.ContainsKey(key) && !planPrep.ContainsKey(key) &&
                    normal["LARP_RESOLUTION"]==policy.Resolution,
                    "binding plan scope "+board.Name+" "+priority);
                Check(!normal.ContainsKey("BLACK_TEA_PIXEL_BUDGET") &&
                    !planPrep.ContainsKey("BLACK_TEA_PIXEL_BUDGET"),
                    "no scene override "+board.Name+" "+priority);
            }
            Check(SessionReview.ReadFault("larp: unhandled exception 0xc0000005 at larp-image-1234.dll+0xdbdb32 (read 0xe80: nothing mapped there)")?.Contains("read 0xe80")==true &&
                SessionReview.ReadFault("larp: first-chance exception 0xc0000005 at larp-image-1234.dll+0xdbdb32 (read 0xe80: nothing mapped there)")==null,"identify guest fault without reporting handled exceptions");
            var adaptive=demo with {Mode=0,Schedule=3};
            var ae=Engine.StartInfo(adaptive,card,false,tmp).Environment;
            var se=Engine.StartInfo(adaptive with {Schedule=0},card,false,tmp).Environment;
            Check(ae["BLACK_TEA_ADAPTIVE"]=="1" && ae["LARP_P11_SPLIT"]=="1" && ae["LARP_LIGHTING_SPLIT"]=="1" &&
                !se.ContainsKey("BLACK_TEA_ADAPTIVE") && !Engine.StartInfo(adaptive,card,true,tmp).Environment.ContainsKey("BLACK_TEA_ADAPTIVE") &&
                se.All(pair=>pair.Key is "LARP_LIGHTING_SPLIT" or "LARP_P11_SPLIT" || (pair.Key is "LARP_SUBRENDER_WORKERS" or "TEA_DRIVE_CASE" ? !ae.ContainsKey(pair.Key) : ae[pair.Key]==pair.Value)),
                "adaptive changes CPU scheduling only during play");
            var logPath=Path.Combine(tmp,"adaptive-play-0.log");
            const string trial="BLACK-TEA adaptive winner=Hybrid serial_ms=26.42 parallel_ms=26.11 hybrid_ms=23.01 p95_ms=25.80 draws=7400";
            File.WriteAllLines(logPath,new[]{Engine.Header(adaptive,card),trial}.Concat(example));
            var paced=new[]{interval+" total interval 5000000 us","30 fps, 33.3 ms/frame () 4000 draws/frame"};
            var sample=new[]{"settings       menu: neural_rendering on -> default (off)","hitch: frame interval exceeded draws=7012",
                "hitch: frame interval exceeded draws=34"}.Concat(paced).Concat(paced).Concat(paced);
            Check(Report.Parse(sample) is {SettingsChanged:true,HitchesPerMinute:4},"busy hitch rate excludes low draws and flags F10 changes");
            var detailed=trial+" serial_p95_ms=30.00 parallel_p95_ms=32.00 hybrid_p95_ms=25.80";
            Check(Report.CompareTrial(detailed) is {} delta && delta.Contains("+14") && delta.Contains("-14") &&
                Report.CompareTrial(trial)==null && Report.CompareTrial(detailed.Replace("23.01","0.00"))==null &&
                SessionReview.Read(logPath).Policy=="Adaptive","trial comparison, legacy logs and invalid times");
            File.WriteAllLines(Path.Combine(tmp,"adaptive62-play-0.log"),new[]{ Engine.Header(adaptive,card).Replace(Engine.ReleaseVersion+" |","0.6.2 |") }.Concat(example));
            File.WriteAllLines(Path.Combine(tmp,"oldadaptive-play-0.log"),new[]{ Engine.Header(adaptive,card).Replace(Engine.ReleaseVersion+" |","0.6.1 |") }.Concat(example));
            var edits=new[]{detailed,"BLACK-TEA adaptive restarting after graphics edit",
                "hitch: frame interval exceeded threshold graphics_edit=true dt_ms=72.1",
                "hitch: frame interval exceeded threshold graphics_edit=false dt_ms=98.7",
                "BLACK-TEA graphics transition frames=45 peak_mib=9100 over_mib=12 min_cached_mib=130",
                "BLACK-TEA graphics transition frames=63 peak_mib=9200 over_mib=0 min_cached_mib=100"};
            Check(Report.Parse(example.Concat(edits)) is {EditPeakMiB:9200,EditExcessMiB:12,EditHitches:1,WorstEditMs:72.1,TrialComparison:null} &&
                Report.Parse(example)!.EditSummary==null,"graphics edits use their own memory and hitch samples and invalidate stale trials");
            var ab=Report.Summary(tmp,adaptive,card);
            Check(ab.Contains("0.6.2 Adaptive") && ab.Contains("0.6.1 Adaptive") && ab.Contains("0.6.0 Stable") && ab.Contains(Engine.ReleaseVersion+" Adaptive") && ab.Contains(Engine.ReleaseVersion+" Stable") && ab.Contains("0.5.1   /") && ab.Contains("26.42 / 26.11 / 23.01") &&
                SessionReview.Read(logPath).Detail().Contains("selected Hybrid") && Report.AdaptiveResult("BLACK-TEA adaptive winner=Serial fallback=unstable_load")!.Contains("unstable") &&
                Report.AdaptiveResult("BLACK-TEA adaptive winner=unknown")==null,"adaptive diagnostics and matching Stable sessions");
            if(args.Contains("--local-test"))
            {
                var real=Saves.Inspect(p.Source);
                var outDir=Path.Combine(tmp,"verification","saves");
                Check(Saves.Import(real,outDir,null) && Saves.Inspect(outDir).Same(real) && Saves.Inspect(p.Source).Same(real),
                    $"local copy, {real.Slots} slots, {real.Hashes.Count} SHA-256 matches");
                Check(File.Exists(p.Exe),"game auto-detection");
                if(Array.IndexOf(args,"--verify-layout") is int j && j>=0)
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(args[j+1]) {UseShellExecute=false};
                    psi.ArgumentList.Add(Path.Combine(outDir,Saves.Account,Saves.Service));
                    using var proc = System.Diagnostics.Process.Start(psi)!;
                    proc.WaitForExit();
                    Check(proc.ExitCode==0,"native XGameSave parser");
                }
                if(args.Contains("--verify-engine"))
                {
                    var verifiedFiles=Engine.Prepare(p with {FG=2,Neural=true,Mfg=true,Ray=true},gpu);
                    var customMfg=(p with {FG=1,Mfg=false}).SetOption("mfgUnlocker",verifiedFiles.Mfg!).ToggleMfg(true,ampere);
                    var customFiles=Engine.Prepare(customMfg,ampere);
                    Check(customFiles.Mfg==verifiedFiles.Mfg && Engine.StartInfo(customMfg,ampere,false,tmp,customFiles).Environment["LARP_MFG_UNLOCKER"]==verifiedFiles.Mfg,"verified RTX 30 custom MFG launch path");
                    var sharedMfg=Path.Combine(p.Runtime,Engine.MfgFile);
                    Check(Engine.VerifiedMfg(p.SetOption("mfgUnlocker",sharedMfg))==sharedMfg,"verified shared MFG 1.7.3 remains supported");
                    Check(Engine.VerifiedMfg(p.SetOption("mfgUnlocker",fgLog))==null,"invalid explicit DLL cannot silently fall back");
                    if(File.Exists(Path.Combine(Engine.Bin,Engine.MfgFile))) {
                        Check(Engine.VerifiedMfg(p)==Path.Combine(Engine.Bin,Engine.MfgFile),"local MFG update preferred over legacy shared copy");
                        Check(Engine.MfgReport(verifiedFiles).Contains("MFG plug-in=1.8.1."),"DLSS-G and MFG version reporting");
                    }
                    var adaMfg=p.ToggleMfg(true,ada) with {FG=4};
                    var adaFiles=Engine.Prepare(adaMfg,ada);
                    Check(adaFiles.Mfg==verifiedFiles.Mfg && adaFiles.Mfg!=null &&
                        Engine.StartInfo(adaMfg,ada,false,tmp,adaFiles).Environment["LARP_MFG_UNLOCKER"]==adaFiles.Mfg,"verified RTX 40 optional MFG path");
                    if(Engine.Installed(p.Runtime,@"xess\libxess_fg.dll")) {
                        foreach(var chip in new[]{ada,rx}) {
                            var xeProfile=Profile.WithValue(p.ForDevice(chip),"frame_generator","xess") with {FG=2};
                            xeProfile=Profile.WithValue(xeProfile,"upscaler","xess");
                            var xeRuntime=Engine.Prepare(xeProfile,chip);
                            var xeStart=Engine.StartInfo(xeProfile,chip,false,tmp,xeRuntime).Environment;
                            Check(xeStart["LARP_XESS_FG"]=="2" && File.Exists(Path.Combine(xeStart["LARP_XESS_PATH"]!,"libxess_fg.dll")) &&
                                !xeStart.ContainsKey("LARP_MFG_UNLOCKER"),"verified XeSS runtime selection "+chip.Name);
                        }
                    }
                    var simulatedGtx=PcPresets.Apply(p,gtx,1,false);
                    var gtxFiles=Engine.Prepare(simulatedGtx,gtx.Gpu);
                    Check(gtxFiles.Dlss=="" && gtxFiles.Mfg==null &&
                        !Engine.StartInfo(simulatedGtx,gtx.Gpu,false,tmp,gtxFiles).Environment.ContainsKey("LARP_DLSS_PATH"),
                        "GTX runtime does not expose RTX models even when installed");
                    var amdFiles=Engine.Prepare(p.ForDevice(rx),rx);
                    Check(amdFiles.Streamline=="" && amdFiles.Dlss=="" && amdFiles.Mfg==null,"Radeon validates runtime without NVIDIA packages");
                    // Exercise the fresh-setup path with just D3D12 installed next to the core.
                    var onlyD3d=Directory.CreateDirectory(Path.Combine(tmp,"empty-runtime")).FullName;
                    foreach(var adapter in new[]{rx6,Gpu.Parse("TEA_GPU\t1002\t12288\tdxr11\tAMD Radeon RX 7700 XT")!,rx})
                    {
                        var clean=(p with {Runtime=onlyD3d,FG=1}).ForDevice(adapter);
                        clean=Profile.WithValue(clean,"upscaler","off");
                        foreach(var preparingRadeon in new[]{false,true})
                        {
                            var files=Engine.Prepare(clean,adapter,preparingRadeon);
                            var vars=Engine.StartInfo(clean,adapter,preparingRadeon,tmp,files).Environment;
                            Check(files is {Dlss:"",Streamline:"",Mfg:null} &&
                                vars["LARP_SHADER_REPLACE"]==Engine.Replacements(adapter) &&
                                !vars.Keys.Any(x=>x.Contains("DLSS")||x.StartsWith("LARP_NVIDIA")||x.Contains("STREAMLINE")) &&
                                !Engine.RequiresDlss(clean,preparingRadeon),"D3D12-only Radeon "+adapter.Name+" preparingRadeon="+preparingRadeon);
                        }
                    }
                    var device=Gpu.Probe(true);
                    Check(device.DeviceState=="dxr11" && device.Id==gpu.Id,"native adapter, D3D12 and DXR 1.1");
                    Check(verifiedFiles.Dlss==Path.Combine(p.Runtime,"dlss") && verifiedFiles.Streamline==Path.Combine(p.Runtime,"streamline") &&
                        verifiedFiles.Mfg!=null && verifiedFiles.Mfg==Engine.VerifiedMfg(p),"actual VODKA runtime hashes and paths, including NR/RR/MFG");
                    Check(p.Shared!=null && File.Exists(Path.Combine(p.Shared,"pipelines","drawn-pipelines.txt")),"auto-detect configured cache");
                    Console.WriteLine($"Detected flags MFG={p.Mfg}, NR={p.Neural}, FG={p.FG}, cache={p.Shared!=null}");
                    Check(File.Exists(Engine.Core),"runtime hashes and core");
                    var info=Engine.StartInfo(p,gpu,false,tmp,verifiedFiles);
                    info.ArgumentList.Clear();
                    info.ArgumentList.Add("config");
                    using var proc=System.Diagnostics.Process.Start(info)!;
                    string stdout=proc.StandardOutput.ReadToEnd();
                    string stderr=proc.StandardError.ReadToEnd();
                    proc.WaitForExit();
                    Console.WriteLine(stdout);
                    Console.WriteLine(stderr);
                    Check(proc.ExitCode==0 && stdout.Contains(tmp),"core isolated config");
                }
            }
            if(Array.IndexOf(args,"--preview") is int i && i>=0)
            {
                var app=new Application();
                var window=new MainWindow(gpu,p,tmp);
                foreach(var adapter in new[]{new Gpu("NVIDIA RTX 5070",12288),new Gpu("AMD Radeon RX 7800 XT",16384)}) {
                    string playHome=Path.Combine(tmp,"console-test-"+adapter.Id);
                    var preview=new MainWindow(adapter,new Preferences("","","",0,1,1).SetOption("pcPreset","Clarity").ForDevice(adapter),playHome);
                    preview.ShowPage(0);
                    preview.Surface.Measure(new Size(1136,742));
                    preview.Surface.Arrange(new Rect(0,0,1136,742));
                    preview.Surface.UpdateLayout();
                    Check(preview.QuickConsole.Items.Count==4 && preview.QuickConsole.SelectedIndex==0 &&
                        preview.QuickHud.TranslatePoint(new Point(0,preview.QuickHud.ActualHeight),preview.SetupPane).Y<preview.SetupPane.ActualHeight,
                        "console picker fits quick settings "+adapter.Name);
                    foreach(int index in new[]{1,2,3,0}) {
                        preview.QuickConsole.SelectedIndex=index;
                        int focus=index is 1 or 3?3:4;
                        ((System.Windows.Controls.RadioButton)preview.Priorities.Children[Array.IndexOf(Preferences.PlayOrder,focus)]).IsChecked=true;
                        var loaded=Preferences.Load(adapter,playHome);
                        Check(preview.QuickConsole.SelectedIndex==index && loaded.ConsoleChoice==Preferences.ConsoleChoices[index] &&
                            loaded.Model(adapter)==(index is 1 or 0?"series-s":"series-x") && loaded.FocusIndex==focus,
                            "console choice saved "+index+" "+adapter.Name);
                    }
                    Check(preview.Activity.Text=="AUTO → SERIES S   /   GIVE THE BEST","Auto label reflects current mode");
                    ((System.Windows.Controls.RadioButton)preview.Priorities.Children[2]).IsChecked=true;
                    Check(preview.Activity.Text=="AUTO → SERIES X   /   ULTRA","Auto tracks Ultra");
                    preview.QuickConsole.SelectedIndex=1;
                    Check(preview.Activity.Text=="SERIES S   /   ULTRA","manual S beats Auto while Ultra");
                    ((System.Windows.Controls.RadioButton)preview.Priorities.Children[1]).IsChecked=true;
                    Check(preview.Activity.Text=="SERIES S   /   GIVE THE BEST","manual S persists through mode changes");
                    preview.QuickConsole.SelectedIndex=2;
                    Check(preview.Activity.Text=="SERIES X   /   GIVE THE BEST","manual X beats Auto");
                    preview.QuickConsole.SelectedIndex=3;
                    Check(preview.Activity.Text=="PS5 PRO+RT   /   GIVE THE BEST" && !preview.Activity.ToolTip.ToString()!.Contains("Clarity"),"legacy label does not mask Pro");
                    preview.ModeTab.IsChecked=true;
                    preview.SetupTab.IsChecked=true;
                    preview.Surface.Measure(new Size(1136,742));
                    preview.Surface.Arrange(new Rect(0,0,1136,742));
                    preview.Surface.UpdateLayout();
                    Check(preview.SearchPc.ActualWidth>50 && preview.GetPackages.ActualWidth>90 && preview.FullVram.ActualHeight>0 &&
                        preview.PackageSummary.TranslatePoint(new Point(preview.PackageSummary.ActualWidth,0),preview.SearchPc).X<=0,
                        "both runtime actions fit next to the summary");
                    preview.FullVram.IsChecked=true;
                    preview.FullVram.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.CheckBox.ClickEvent));
                    Check(Preferences.Load(adapter,playHome).FullVram,"VRAM switch persists");
                    preview.SetActivity(false);
                    Check(preview.Activity.Text=="IN SESSION   /   PS5 PRO+RT   /   GIVE THE BEST","session label shows profile and priority");
                    preview.OpenHome();
                    var beforeAnr=Preferences.Load(adapter,playHome);
                    Check(preview.AnrOff.IsChecked==true && !preview.AnrFgPick.IsEnabled,"ANR defaults off, "+adapter.Name);
                    preview.HomePortrait.Follow(-3,2);
                    Check(preview.HomePortrait.Angle==-8,"home pointer clamps to eight degrees");
                    preview.HomePortrait.Follow(0,0);
                    Check(preview.HomePortrait.Angle==0,"home pointer returns to neutral");
                    void ClickAnr(System.Windows.Controls.Primitives.ToggleButton button) {
                        button.IsChecked=true;
                        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    }
                    ClickAnr(preview.AnrSr);
                    var srChoice=Preferences.Load(adapter,playHome);
                    Check(srChoice.AnrMode=="sr" && preview.AnrFgPick.IsEnabled && preview.RenderSummary.Text.Contains("ANR SR"),"SR persists without changing the profile");
                    ClickAnr(preview.AnrRr);
                    ClickAnr(preview.AnrFgPick);
                    var rrChoice=Preferences.Load(adapter,playHome);
                    var anrEnv=Engine.StartInfo(rrChoice,adapter,false,playHome,new RuntimeFiles("","",null,new(){["BLACK_TEA_ANR_DLL"]="sdk"})).Environment;
                    Check(rrChoice.AnrFg && !rrChoice.UseRayReconstruction && rrChoice.OutputFg==2 &&
                          anrEnv["BLACK_TEA_ANR"]=="rr" && anrEnv["BLACK_TEA_ANR_FG"]=="1" && anrEnv["BLACK_TEA_ANR_DLL"]=="sdk" &&
                          anrEnv["LARP_FRAME_GENERATOR"]=="fsr" && anrEnv["LARP_FRAME_GENERATION"]=="2" &&
                          preview.RenderSummary.Text.Contains("ANR RR") && preview.RenderSummary.Text.Contains("ANR 2× FG"),
                          "ANR RR with 2x provider, "+adapter.Name);
                    Check(!RuntimePackages.Select(rrChoice,adapter,false).Any(x=>x is "FSR" or "Streamline" or "DLSSRR" or "DLSS" or "XeSS"),
                          "native ANR does not require the other SDKs");
                    Check(!Engine.StartInfo(rrChoice,adapter,true,playHome).Environment.Keys.Any(k=>k.StartsWith("BLACK_TEA_ANR")),"no ANR in shader prep");
                    Check(rrChoice.SetOption("sceneRt","Reduced").AnrMode=="sr" && !(rrChoice with {Schedule=2}).AnrEnabled,"respect RT and Recovery modes");
                    Check(!rrChoice.SetOption("anr","unknown").AnrEnabled,"unrecognized provider defaults off");
                    ClickAnr(preview.AnrOff);
                    var restored=Preferences.Load(adapter,playHome);
                    Check(!restored.AnrEnabled && !restored.AnrFg && restored.FG==beforeAnr.FG &&
                          restored.ActualUpscaler==beforeAnr.ActualUpscaler && restored.Generator==beforeAnr.Generator &&
                          !Engine.StartInfo(restored,adapter,false,playHome).Environment.Keys.Any(k=>k.StartsWith("BLACK_TEA_ANR")),
                          "off restores prior settings and generator");
                    preview.ShowPage(0);
                    var up=preview.QuickScaling;
                    var gen=preview.QuickGeneration;
                    void ChooseProvider(System.Windows.Controls.ComboBox box,string label) {
                        Check(box.IsEnabled && box.Visibility==Visibility.Visible && box.Items.Count>1,"picker remains interactive for "+label);
                        box.SelectedItem=box.Items.Cast<object>().Single(m=>m.ToString()==label);
                        Check(box.Text==label,"picker confirms "+label);
                    }
                    ChooseProvider(up,"ANR SR · Beta");
                    Check(preview.AnrSr.IsChecked==true && preview.QualityPick.IsEnabled,"Launch SR updates Home");
                    ChooseProvider(up,"ANR RR · Beta");
                    Check(preview.AnrRr.IsChecked==true,"Launch RR updates Home");
                    ChooseProvider(gen,"FSR FG");
                    Check(!preview.AnrFgPick.IsChecked.GetValueOrDefault() && preview.Frames.IsEnabled,"ANR generator can be changed from Launch");
                    ChooseProvider(gen,"ANR FG");
                    Check(preview.AnrFgPick.IsChecked==true && preview.Frames.Children.Count==2,"switch back to ANR 2x");
                    ChooseProvider(up,"FSR SR");
                    Check(preview.AnrOff.IsChecked==true && !preview.AnrFgPick.IsEnabled &&
                          !Preferences.Load(adapter,playHome).AnrEnabled,"Launch releases ANR");
                    ClickAnr(preview.AnrSr);
                    Check(up.IsEnabled && up.Text=="ANR SR · Beta" && up.Items.Count>=5,"Home keeps Launch usable");
                    var synced=Profile.Write(Preferences.Load(adapter,playHome),adapter,playHome);
                    var syncedFile=Profile.SettingPath(synced,playHome);
                    Check(Profile.Read(syncedFile)["upscaler"]=="anr-sr" && synced.ActualUpscaler=="fsr","launcher writes SR without losing fallback");
                    foreach(var value in new[]{"anr-rr","xess","anr-sr","off"}) {
                        Profile.Merge(syncedFile,new(){["upscaler"]=value});
                        synced=Profile.Sync(synced,playHome).ForDevice(adapter);
                        Check(synced.EffectiveUpscaler==value && Profile.Values(synced,adapter)["upscaler"]==value,
                              "F10 sync "+value+" "+adapter.Name);
                    }
                    ChooseProvider(up,"Game TAAU");
                    preview.OpenHome();
                    for(int model=0;model<4;model++)
                    for(int style=0;style<3;style++)
                    for(int reflection=0;reflection<3;reflection++) {
                        ((System.Windows.Controls.RadioButton)preview.HomeProfiles.Children[model]).IsChecked=true;
                        ((System.Windows.Controls.RadioButton)preview.HomeStyles.Children[style]).IsChecked=true;
                        ((System.Windows.Controls.RadioButton)preview.HomeReflections.Children[reflection]).IsChecked=true;
                        var choice=Preferences.Load(adapter,playHome);
                        var homeEnv=Engine.StartInfo(choice,adapter,false,playHome).Environment;
                        Check(choice.ConsoleChoice==Preferences.ConsoleChoices[model] &&
                            choice.PlayId==Preferences.PlayOrder[style] &&
                            homeEnv["BLACK_TEA_SCENE_PROFILE"]==choice.SceneProfile(adapter) &&
                            homeEnv["BLACK_TEA_FOCUS"]==Preferences.FocusNames[style] &&
                            (homeEnv.TryGetValue("BLACK_TEA_REFLECTIONS",out var mode)?mode:"game")==new[]{"game","enhanced","raw"}[reflection] &&
                            !homeEnv.ContainsKey("LARP_TITLE_DENOISERS") &&
                            preview.Reflections.IsEnabled && choice.ReflectionMode==new[]{"Game","Enhanced","RAW"}[reflection] &&
                            Profile.Values(choice,adapter)["draw_scale"]=="100%",
                            $"home profile {model} style {style} reflections {reflection} on {adapter.Name}");
                    }
                    preview.Close();
                }
                // The normal executable constructs its window before Application.Run.
                // With a preview home we must explicitly exercise that startup probe.
                var previousContext=SynchronizationContext.Current;
                try {
                    SynchronizationContext.SetSynchronizationContext(null);
                    window.RefreshRuntimeStatus(RuntimePackages.Select(p,gpu,true).ToArray());
                    Check(window.SetupState.Text=="CHECKING","runtime check queued before the WPF message loop");
                    var deadline=System.Diagnostics.Stopwatch.StartNew();
                    while(window.SetupState.Text=="CHECKING" && deadline.ElapsedMilliseconds<15000) {
                        Thread.Sleep(10);
                        window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    }
                    var result=window.SetupState.Text;
                    Check(result=="FILES READY" || result=="MODEL REQUIRED" || result.EndsWith(" MISSING"),
                        "startup runtime check returns to the window dispatcher without a synchronization context");
                } finally {SynchronizationContext.SetSynchronizationContext(previousContext);}
                if(args.Contains("--demo"))
                {
                    // Fixed sample data for screenshots. No installation paths or save details.
                    window=new MainWindow(new Gpu("NVIDIA RTX 5080",16384),
                        new Preferences("","","",0,1,2){Neural=true,Mfg=true,Schedule=args.Contains("--adaptive")?3:0},tmp);
                    window.machine=desktop;
                    window.Hardware.Text=desktop.Summary;
                    window.SourceInfo.Text="6 slots";
                    window.TargetInfo.Text="6 slots";
                    window.Headline.Text="Ready to continue";
                    window.Transfer.Content="Saves match";
                    window.Status.Text="Your saves and new cache entries stay in BLACK-TEA.";
                    window.GamePath.Text=@"D:\Games\Example\game";
                    window.Reuse.IsEnabled=true;
                    window.Reuse.IsChecked=true;
                    window.CacheInfo.Text="Read-only source   /   VODKA";
                    window.Neural.IsEnabled=window.Ray.IsEnabled=window.Mfg.IsEnabled=true;
                }
                if(args.Contains("--native-preview"))
                {
                    window=new MainWindow(flagship.Gpu,p,tmp);
                    window.machine=flagship;
                    window.Hardware.Text=flagship.Summary;
                    window.ShowPage(13);
                    Check(window.NativeAA.Visibility==Visibility.Visible,"DLAA option on a simulated flagship with trusted runtime");
                    window.NativeAA.IsChecked=true;
                    window.NativeAA.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check(window.PlanDetails.Text.Contains("DLAA Native"),"native preview updates");
                }
                if(args.Contains("--playing"))window.SetActivity(false);
                if(args.Contains("--preparing")){window.SetActivity(true);window.Meter(new(16257,24693),"00:02:15");window.Status.Text="Shaders   16,257 / 24,693";}
                int page=Array.IndexOf(args,"--page");
                if(page>=0)window.ShowPage(int.Parse(args[page+1]));
                if(args.Contains("--transfer"))window.PreviewPicture(pictureFile);
                int review=Array.IndexOf(args,"--inspect");
                if(review>=0)window.RenderReview(SessionReview.Read(args[review+1]));
                if(args.Contains("--all-pages"))
                {
                    for(int j=0;j<13;j++)
                    {
                        window.ShowPage(j);
                        if(j>=4)Check(window.Rows.Children.Count>0,"visible options on page "+j);
                        window.Surface.Measure(new Size(1136,742));
                        window.Surface.Arrange(new Rect(0,0,1136,742));window.Surface.UpdateLayout();
                    }
                    var priorStatus=window.Status.Text;
                    window.PreviewPicture(pictureFile);
                    Check(window.Rows.Children.Count>=6,"transfer preview with differences");
                    window.ShowPage(15);
                    Check(window.Status.Text==priorStatus,"leaving transfer preview restores status");
                    Check(window.Rows.Children.Count==6,"frame display example and controls");
                    window.Meter(null,"00:00:00");
                    Check(window.Gauge.Data==null,"no fictitious progress");
                    window.Meter(new(1,1),"00:01:02");
                    Check(window.Percent.Text=="100%" && window.Gauge.Data is EllipseGeometry,"complete progress ring");
                    window.ShowPage(13);
                    Check(window.PcCards.Children.Count==5 && window.PlanDetails.Text.Contains("FPS"),"PC preset page");
                    var amdWindow=new MainWindow(rx,rtxPrefs,radeonHome);
                    Check(amdWindow.QuickScaling.Items.Count==5 && amdWindow.QuickScaling.IsEnabled && amdWindow.RtxRow.Visibility==Visibility.Collapsed &&
                        !amdWindow.Boost.IsEnabled && amdWindow.Frames.Children.Count==2,"Radeon device-specific Play controls");
                    amdWindow.QuickScaling.SelectedIndex=1;
                    Check(Preferences.Load(rx,radeonHome).ActualUpscaler=="fsr","Radeon quick switch selects FSR");
                    amdWindow.QuickScaling.SelectedIndex=0;
                    Check(Preferences.Load(rx,radeonHome).ActualUpscaler=="off","Radeon quick switch restores TAAU");
                    amdWindow.QuickGeneration.SelectedIndex=1;
                    Check(amdWindow.Frames.Children.Count==4,"XeSS request selector");
                    ((System.Windows.Controls.RadioButton)amdWindow.Frames.Children[3]).IsChecked=true;
                    amdWindow.QuickScaling.SelectedIndex=1;
                    if(args.Contains("--amd-preview")) {
                        var surface=amdWindow.Surface;
                        surface.Measure(new Size(1136,742));
                        surface.Arrange(new Rect(0,0,1136,742));surface.UpdateLayout();
                        var shot=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                        shot.Render(surface);
                        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(shot));
                        using var dest=File.Create(Path.ChangeExtension(args[i+1],"radeon.png"));
                        enc.Save(dest);
                    }
                    var stored=Preferences.Load(rx,radeonHome);
                    Check(stored.FG==4 && stored.Generator=="xess" && stored.ActualUpscaler=="fsr","Radeon saves XeSS maximum independently");
                    amdWindow.QuickGeneration.SelectedIndex=0;
                    Check(Preferences.Load(rx,radeonHome).FG==2,"returning to FSR restores the 2x ceiling");
                    amdWindow.QuickScaling.SelectedIndex=0;
                    amdWindow.ShowPage(5);
                    Check(amdWindow.Rows.Children.Count>=5,"Radeon upscaling page");
                    static System.Windows.Controls.ComboBox ChoiceAt(MainWindow view, int idx) =>
                        (System.Windows.Controls.ComboBox)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)view.Rows.Children[idx]).Child).Children[1];
                    ChoiceAt(amdWindow,0).SelectedIndex=2;
                    Check(Preferences.Load(rx,radeonHome).Pick("materialVrs")=="On","Radeon VRS selection persists");
                    ChoiceAt(amdWindow,1).SelectedIndex=1;
                    Check(Preferences.Load(rx,radeonHome).Pick("noiseGuard")=="Strong","Radeon noise filter selection persists");
                    ChoiceAt(amdWindow,2).SelectedIndex=1;
                    Check(!Preferences.Load(rx,radeonHome).EdgeControl(rx),"manual FSR edge selection persists");
                    amdWindow.ShowPage(12);
                    amdWindow.Close();
                    var adaUiHome=Path.Combine(tmp,"ada-ui");
                    var adaWindow=new MainWindow(ada,plainAda.SetOption("mfgUnlocker",fgLog),adaUiHome);
                    Check(adaWindow.QuickGeneration.SelectedIndex==0 && adaWindow.Frames.Children.Count==2,"Ada UI native");
                    adaWindow.Mfg.IsChecked=true;
                    adaWindow.Mfg.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    ((System.Windows.Controls.RadioButton)adaWindow.Frames.Children[3]).IsChecked=true;
                    Check(Preferences.Load(ada,adaUiHome).FG==4,"Ada UI unlocker 4x");
                    adaWindow.QuickGeneration.SelectedIndex=2;
                    var xeUi=Preferences.Load(ada,adaUiHome);
                    Check(xeUi.Generator=="xess" && !xeUi.Mfg && xeUi.FG==2 && xeUi.ActualUpscaler=="dlss" &&
                        adaWindow.Frames.Children.Count==2 && adaWindow.Mfg.IsChecked==false,"Ada UI XeSS FG independent of DLSS");
                    adaWindow.QuickScaling.SelectedIndex=2;
                    Check(Preferences.Load(ada,adaUiHome).ActualUpscaler=="xess","Ada UI XeSS SR");
                    adaWindow.Close();
                    var testHome=Path.Combine(tmp,"ampere");
                    var oldMfg=Profile.WithValue(demo with {FG=1,Mfg=false},"frame_generator","xess").SetOption("mfgUnlocker",fgLog);
                    var rtxWindow=new MainWindow(ampere,oldMfg,testHome);
                    Check(rtxWindow.Mfg.IsEnabled,"custom MFG path enables selection before runtime validation");
                    rtxWindow.Mfg.IsChecked=true;
                    rtxWindow.Mfg.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var enabledMfg=Preferences.Load(ampere,testHome);
                    Check(enabledMfg.UnlockerSelected && enabledMfg.FG==2 && rtxWindow.Frames.Children.Count==4,"RTX 30 UI chooses DLSS and exposes multipliers");
                    rtxWindow.Mfg.IsChecked=false;
                    rtxWindow.Mfg.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check(Preferences.Load(ampere,testHome).FG==1 && rtxWindow.Frames.Children.Count==1,"RTX 30 UI restores native limit");
                    Click(rtxWindow.RtxOptions);
                    Check(rtxWindow.RtxPane.Visibility==Visibility.Visible && rtxWindow.RenderPane.Visibility==Visibility.Collapsed,
                        "RTX options stay out of primary render choices");
                    Click(rtxWindow.LibraryLink);
                    Check(rtxWindow.LibraryPane.Visibility==Visibility.Visible && rtxWindow.SetupPane.Visibility==Visibility.Collapsed,
                        "Saves and cache opens from Play");
                    Click(rtxWindow.LibraryLink);
                    rtxWindow.QualityPick.SelectedIndex=0;
                    Check(Preferences.Load(ampere,testHome).UpscaleLabel=="DLAA Native","direct quality selection");
                    ((System.Windows.Controls.RadioButton)rtxWindow.PrepChoices.Children[1]).IsChecked=true;
                    ((System.Windows.Controls.RadioButton)rtxWindow.Reflections.Children[1]).IsChecked=true;
                    var quick=Preferences.Load(ampere,testHome);
                    Check(quick.PrepareMode=="balanced" && quick.ReflectionMode=="Enhanced" && !quick.On("rawReflections"),
                        "quick setup stores shader preparation and filtered reflections");
                    rtxWindow.Close();
                    var fixture=new MainWindow(desktop.Gpu,demo,tmp);
                    fixture.machine=desktop;
                    fixture.ShowPage(13);
                    static void Click(System.Windows.Controls.Button b)=>b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Click((System.Windows.Controls.Button)fixture.PcCards.Children[0]);
                    Check(!File.Exists(Path.Combine(tmp,"launcher.json")) && fixture.PlanDetails.Text.Contains("1280x720"),"preview has no side effects");
                    Click(fixture.ApplyPreset);
                    Check(fixture.UndoPreset.IsEnabled && Preferences.Load(desktop.Gpu,tmp).Pick("pcPreset")=="Minimum","apply from PC preset page");
                    Click(fixture.UndoPreset);
                    var restored=Preferences.Load(desktop.Gpu,tmp);
                    Check(!fixture.UndoPreset.IsEnabled && restored.Pick("pcPreset")=="" && restored.Size==demo.Size && restored.Mfg,"restore previous settings");
                    fixture.ShowPage(6);
                    var rawRow=(System.Windows.Controls.Border)fixture.Rows.Children[1];
                    var rawPicker=(System.Windows.Controls.ComboBox)((System.Windows.Controls.Grid)rawRow.Child).Children[1];
                    rawPicker.SelectedIndex=1;
                    Check(Preferences.Load(desktop.Gpu,tmp).On("rawReflections"),"RAW reflections toggle stored");
                    rawPicker.SelectedIndex=0;
                    Check(!Preferences.Load(desktop.Gpu,tmp).On("rawReflections"),"RAW reflections toggle cleared");
                    var rtChoice=ChoiceAt(fixture,0);
                    rtChoice.SelectedIndex=1;
                    Check(Preferences.Load(desktop.Gpu,tmp).ReducedRt && !fixture.Ray.IsEnabled,"reduced scene RT stored and denoiser disabled");
                    rtChoice.SelectedIndex=0;
                    Check(!Preferences.Load(desktop.Gpu,tmp).ReducedRt,"hardware ray tracing restored");
                    fixture.ShowPage(0);
                    Click(fixture.HudLink);
                    var startupRow=(System.Windows.Controls.Border)fixture.Rows.Children[1];
                    var modePicker=(System.Windows.Controls.ComboBox)((System.Windows.Controls.Grid)startupRow.Child).Children[1];
                    modePicker.SelectedIndex=1;
                    var hudPrefs=Preferences.Load(desktop.Gpu,tmp);
                    Check(hudPrefs.Overlay && hudPrefs.Pick("hudMode")=="FPS only","save FPS-only startup view from the launcher");
                    modePicker.SelectedIndex=0;
                    Check(!Preferences.Load(desktop.Gpu,tmp).Overlay,"turn startup overlay off from the launcher");
                    Click(fixture.HudLink);
                    Check(fixture.Priorities.Children.Count==3 && fixture.Schedules.Children.Count==2,"three priorities and separate compatibility controls");
                    var beforeFocus=Preferences.Load(desktop.Gpu,tmp);
                    foreach(var idx in new[]{0,2,1})
                    {
                        ((System.Windows.Controls.RadioButton)fixture.Priorities.Children[idx]).IsChecked=true;
                        var selectedFocus=Preferences.Load(desktop.Gpu,tmp);
                        Check(selectedFocus.RenderFocus==Preferences.PlayOrder[idx] && selectedFocus.Schedule==beforeFocus.Schedule &&
                            selectedFocus.Mode==beforeFocus.Mode && selectedFocus.Size==beforeFocus.Size &&
                            selectedFocus.UpscaleLabel==beforeFocus.UpscaleLabel && selectedFocus.FG==beforeFocus.FG &&
                            fixture.PlayLabel.Text=="Play • "+selectedFocus.FocusName,"persist independent priority "+idx);
                    }
                    window.ShowPage(5);
                    window.Filter.Text="DLSS 5";
                    Check(window.Rows.Children.Cast<FrameworkElement>().Any(e=>e.Visibility==Visibility.Visible),"search neural options");
                    var firstRow=(System.Windows.Controls.Border)window.Rows.Children[0];
                    var picker=(System.Windows.Controls.ComboBox)((System.Windows.Controls.Grid)firstRow.Child).Children[1];
                    picker.ApplyTemplate();
                    Check(picker.Template.FindName("PART_Popup",picker)!=null && !string.IsNullOrEmpty(picker.Text),"selector supports opening and selected text");
                    window.ShowPage(0);
                }
                if(args.Contains("--all-pages"))
                {
                    var target=Path.Combine(tmp,"synthetic-cache");
                    var dialog=new CleanupDialog(window,[new("Fixture",target)]);
                    var load=dialog.Dispatcher.InvokeAsync(()=>dialog.Scan()).Task.Unwrap();
                    var until=DateTime.UtcNow.AddSeconds(8);
                    while(!load.IsCompleted && DateTime.UtcNow<until)
                        dialog.Dispatcher.Invoke(()=>{}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    if(load.IsFaulted)throw load.Exception!;
                    Check(load.IsCompletedSuccessfully && !dialog.CanClear,"no cache preselected on open");
                    var check=dialog.SourceBox(0);
                    check.IsChecked=true;
                    check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check(dialog.CanClear,"selection enables cleanup preview");
                    var panel=(FrameworkElement)dialog.Content;
                    panel.Measure(new Size(650,550));panel.Arrange(new Rect(0,0,650,550));panel.UpdateLayout();
                    var shot=new RenderTargetBitmap(650,550,96,96,PixelFormats.Pbgra32);
                    shot.Render(panel);
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(shot));
                    using var dest=File.Create(Path.ChangeExtension(args[i+1],"cleanup.png"));
                    enc.Save(dest);
                }
                var view=window.Surface;
                var portrait=window.Portrait;
                Check(portrait.Vertices>1000,"portrait is a volumetric mesh");
                window.VideoMemory(16384,3500,false);
                var cool=portrait.GlassAngle;
                window.VideoMemory(16384,15600,false);
                Check(portrait.GlassAngle>cool && window.MemoryBar.Width>155 && window.MemoryLabel.Text.Contains("VRAM"),"VRAM pressure changes pose and meter");
                portrait.Rotate(100,-12);
                Check(portrait.Angle==11 && portrait.Pitch>=-9,"portrait rotation stays bounded");
                if(args.Contains("--amd-preview")) {
                    view.Measure(new Size(1136,742));
                    view.Arrange(new Rect(0,0,1136,742));
                    view.UpdateLayout();
                    var raised=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                    raised.Render(view);
                    var frame=new PngBitmapEncoder();frame.Frames.Add(BitmapFrame.Create(raised));
                    using var preview=File.Create(Path.ChangeExtension(args[i+1],"high.png"));
                    frame.Save(preview);
                }
                portrait.Rotate(0,0);
                window.VideoMemory(0,null,false);
                Check(portrait.Angle==0 && window.MemoryTrack.Visibility!=Visibility.Visible,"portrait reset and unknown memory");
                window.VideoMemory(window.machine.Gpu.MiB,null,false);
                if(args.Contains("--demo"))window.VideoMemory(16384,5920,false);
                Check(string.Join(",",window.NrSizes.Children.Cast<System.Windows.Controls.RadioButton>().Select(x=>x.Content))=="Auto,25%,50%,75%,100%,200%","scale order");
                view.Measure(new Size(1136,742));
                view.Arrange(new Rect(0,0,1136,742));
                view.UpdateLayout();
                window.ShowPage(0);
                window.SetupTab.IsChecked=true;
                window.ModeTab.IsChecked=true;
                view.Measure(new Size(1136,742));view.Arrange(new Rect(0,0,1136,742));view.UpdateLayout();
                if(args.Contains("--anr-preview")) {
                    window.OutputTab.IsChecked=true;
                    window.QuickTab.IsChecked=true;
                    window.QuickScaling.SelectedItem=window.QuickScaling.Items.Cast<object>().Single(m=>m.ToString()=="ANR RR · Beta");
                    window.QuickGeneration.SelectedItem=window.QuickGeneration.Items.Cast<object>().Single(m=>m.ToString()=="ANR FG");
                    view.Measure(new Size(1136,742));view.Arrange(new Rect(0,0,1136,742));view.UpdateLayout();
                }
                var optionsBitmap=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                optionsBitmap.Render(view);
                var optionsPng=new PngBitmapEncoder();optionsPng.Frames.Add(BitmapFrame.Create(optionsBitmap));
                using(var optionsFile=File.Create(Path.ChangeExtension(args[i+1],"options.png")))optionsPng.Save(optionsFile);
                window.OpenHome();
                window.HomeAction.Text="Play";
                view.Measure(new Size(1136,742));view.Arrange(new Rect(0,0,1136,742));view.UpdateLayout();
                var bitmap=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                bitmap.Render(view);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=File.Create(args[i+1]);
                png.Save(output);
                if(args.Contains("--demo")) {
                    window.AnrRr.IsChecked=true;
                    window.AnrRr.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    window.AnrFgPick.IsChecked=true;
                    window.AnrFgPick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    window.Headline.Text="Ready to continue";
                    window.HomeAction.Text="Play";
                    window.HomePortrait.Follow(-.88,.53);
                    view.Measure(new Size(1136,742));view.Arrange(new Rect(0,0,1136,742));view.UpdateLayout();
                    var pose=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                    pose.Render(view);
                    var motion=new PngBitmapEncoder();motion.Frames.Add(BitmapFrame.Create(pose));
                    using(var active=File.Create(Path.ChangeExtension(args[i+1],"anr.png")))motion.Save(active);
                    window.HomePortrait.Follow(0,0);
                }
                portrait.Pose(4);
                Check(portrait.Angle>4 && portrait.Angle<5,"slow 3D turn moves to the right");
                portrait.Pose(12);
                Check(portrait.Angle< -4 && portrait.Angle> -5,"slow 3D turn returns through center");
                portrait.Rotate(11,5);
                portrait.Pose(4);
                Check(portrait.Angle==11,"idle respects manual yaw limits");
                portrait.Rotate(0,0);
                portrait.AllowMotion(false);
                Check(!portrait.IsDrifting,"background launcher suspends idle work");
                Check(!window.InvitationVisible && window.Workspace.IsEnabled,"no dialog on an isolated preview");
                window.InviteOnce(false);
                Check(window.InvitationVisible && !window.Workspace.IsEnabled &&
                    MainWindow.ChannelUrl=="https://t.me/blacktea_vi" &&
                    window.JoinInvite.ToolTip.ToString()==MainWindow.ChannelUrl,"invitation shows the official Telegram channel");
                view.Measure(new Size(1136,742));
                view.Arrange(new Rect(0,0,1136,742));
                view.UpdateLayout();
                Check(window.InviteCard.ActualHeight is >300 and <650 && window.JoinInvite.ActualWidth>=210 &&
                    window.LaterInvite.ActualWidth>=110,"invitation fits and offers two clear actions");
                var popup=new RenderTargetBitmap(1136,742,96,96,PixelFormats.Pbgra32);
                popup.Render(view);
                var invitePng=new PngBitmapEncoder();invitePng.Frames.Add(BitmapFrame.Create(popup));
                using(var shot=File.Create(Path.ChangeExtension(args[i+1],"invite.png")))invitePng.Save(shot);
                window.LaterInvite.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(!window.InvitationVisible && window.Workspace.IsEnabled,"Not now restores launcher controls");
                window.InviteOnce(false);
                Check(!window.InvitationVisible,"does not repeat when restoring this window");
                var nextLaunch=new MainWindow(gpu,p,tmp);
                nextLaunch.InviteOnce(false);
                Check(nextLaunch.InvitationVisible,"fresh launch offers a new invitation");
                nextLaunch.CloseInvite.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(!nextLaunch.InvitationVisible && nextLaunch.Workspace.IsEnabled,"close also dismisses the invitation");
            }
            Console.WriteLine($"Passed {checks} checks.");
        }
        finally{Directory.Delete(tmp,true);}
    }
}
