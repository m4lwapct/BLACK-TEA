// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace BlackTea;

public partial class MainWindow
{
    static readonly string[] QualityValues=["native","ultra quality","quality","balanced","performance","ultra performance","default"];
    static readonly string[] PrepValues=["fast","balanced","full"];
    static readonly string[] ReflectionValues=["Game","Enhanced","RAW"];
    CancellationTokenSource? setupCancellation;
    Preferences? beforeResponse;

    void BuildQuickSettings()
    {
        PrepChoices.Children.Clear();
        Reflections.Children.Clear();
        Choices(PrepChoices,["Fast","Balanced","Full"],Array.IndexOf(PrepValues,prefs.PrepareMode),
            i=>prefs=prefs.Preparation(PrepValues[i]));
        Choices(Reflections,ReflectionValues,Array.IndexOf(ReflectionValues,prefs.ReflectionMode),
            i=>prefs=prefs.Reflection(ReflectionValues[i]));
        ScalingHeaders.Visibility=GenerationHeaders.Visibility=gpu.IsAmd?Visibility.Collapsed:Visibility.Visible;
    }

    static readonly int[] LaunchScales=[0,4,1,2,3,5];
    static readonly string[] NoiseChoices=["Balanced","Strong","Original"];
    static readonly string[] RateChoices=["Auto","Off","On"];

    static readonly string[] AutoS=["Auto · Series S","Series S","Series X","PS5 PRO+RT"];
    static readonly string[] AutoX=["Auto · Series X","Series S","Series X","PS5 PRO+RT"];

    void SyncLaunchPicks()
    {
        QuickConsole.ItemsSource=prefs.Ultra?AutoX:AutoS;
        QuickConsole.SelectedIndex=Array.IndexOf(Preferences.ConsoleChoices,prefs.ConsoleChoice);
        ConsoleRow.ToolTip=prefs.Pro
            ? "Ultra textures, RT sun and local shadows and 16× filtering. Recovery uses the Series X profile. Reduced RT keeps the lighter shadow path."
            : "Auto scales scene quality with Play style. Series S keeps most settings Low, even on Ultra. Series X ranges from Medium to High with extra texture detail.";
        QuickNrRow.Visibility=QuickPassRow.Visibility=gpu.IsRtx?Visibility.Visible:Visibility.Collapsed;
        QuickVrsRow.Visibility=QuickNoiseRow.Visibility=gpu.IsRtx || gpu.NativeRadeon
            ?Visibility.Visible:Visibility.Collapsed;
        QuickVrs.IsEnabled=QuickNoise.IsEnabled=prefs.Schedule!=2;
        QuickNr.ItemsSource??=new[]{"Off","Auto","25%","50%","75%","100%","200% · 2× resolution"};
        QuickPass.ItemsSource??=new[]{"Once","Twice · 2 passes"};
        QuickCap.ItemsSource??=Preferences.Caps.Append("Game default").ToArray();
        QuickNoise.ItemsSource??=NoiseChoices;
        QuickVrs.ItemsSource??=RateChoices;
        QuickNr.SelectedIndex=!prefs.Neural?0:prefs.Overrides.ContainsKey("neural_rendering_scale")
            ?5:1+Array.IndexOf(LaunchScales,prefs.NrScale);
        QuickPass.IsEnabled=RepeatNr.IsEnabled=prefs.Neural;
        QuickPass.SelectedIndex=prefs.On("nrTwice")?1:0;
        RepeatNr.IsChecked=prefs.On("nrTwice");
        QuickCap.SelectedIndex=prefs.Overrides.ContainsKey("frame_rate")?Preferences.Caps.Length:prefs.Cap;
        QuickNoise.SelectedIndex=Array.IndexOf(NoiseChoices,prefs.Pick("noiseGuard","Balanced"));
        QuickVrs.SelectedIndex=Array.IndexOf(RateChoices,prefs.Pick("materialVrs","Auto"));
        QuickVsync.IsChecked=prefs.On("vsync");
        QuickHud.IsChecked=prefs.Overlay;
    }

    void LaunchPick_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(syncingQuick || sender is not ComboBox box || box.SelectedIndex<0)return;
        int i=box.SelectedIndex;
        Guard(()=>{
            var next=prefs;
            if(box==QuickConsole)next=next.SetOption("console",i==0?"":Preferences.ConsoleChoices[i]);
            else if(box==QuickNr) {
                if(i>0 && !Engine.Installed(prefs.Runtime,Engine.NrFile)) {
                    QuickSummary();
                    Status.Text=@"Select the runtime folder containing dlss\nvngx_dlssnr.dll to use DLSS 5.";
                    Runtime_Click(sender,e);
                    if(!Engine.Installed(prefs.Runtime,Engine.NrFile))return;
                    next=prefs;
                }
                if(i>0 && next.ActualUpscaler=="off") {
                    QuickSummary();
                    Status.Text="Choose an upscaler before enabling DLSS 5.";
                    return;
                }
                next=next.Reset("neural_rendering") with {Neural=i>0};
                if(i>0)next=next.Reset("neural_rendering_scale") with {NrScale=LaunchScales[i-1]};
            } else if(box==QuickPass)next=next.SetOption("nrTwice",i==1?"On":"");
            else if(box==QuickNoise)next=next.SetOption("noiseGuard",i==0?"":NoiseChoices[i]);
            else if(box==QuickVrs)next=next.SetOption("materialVrs",i==0?"":RateChoices[i]);
            else if(box==QuickCap)next=Profile.WithValue(next,"frame_rate",i==Preferences.Caps.Length?"default":Preferences.Caps[i]);
            else return;
            prefs=next;
            BuildSettings();
            Set(next);
            if(box==QuickConsole && next.Pro)
                Status.Text=next.Schedule==2?"Recovery uses the Series X profile without the Pro enhancements.":"PS5 PRO+RT uses Series X with 16× filtering. Full Scene RT enables the RT shadow preset.";
            else if(box==QuickConsole && next.Model(gpu)=="series-s" && next.Overrides.GetValueOrDefault("upscaler_mode")=="native")
                Status.Text="Series S native requires DLSS at a supported resolution up to 1440p. Unsupported modes fall back to Quality.";
        });
    }

    void RepeatNr_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set(prefs.SetOption("nrTwice",RepeatNr.IsChecked==true?"On":"")));
    void FullVram_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set(prefs.SetOption("fullVram",FullVram.IsChecked==true?"On":"")));
    void QuickVsync_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set(prefs.SetOption("vsync",QuickVsync.IsChecked==true?"On":"")));
    void QuickHud_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set(prefs with {Overlay=QuickHud.IsChecked==true}));

    void QuickSummary()
    {
        syncingQuick=true;
        try {
            SyncLaunchPicks();
            var quality=Profile.Values(prefs,gpu)["upscaler_mode"];
            QualityPick.ItemsSource??=new[]{"Native","Ultra quality","Quality","Balanced","Performance","Ultra performance","Game default"};
            QualityPick.SelectedIndex=Array.IndexOf(QualityValues,quality);
            QualityPick.IsEnabled=prefs.ActualUpscaler!="off";
            OptionsBar.Visibility=gpu.IsAmd?Visibility.Collapsed:Visibility.Visible;
            RtxOptions.Content=gpu.IsRtx?"RTX options  ›":"Upscaling  ›";
        } finally {syncingQuick=false;}
        Warm.Content="Shaders · "+char.ToUpperInvariant(prefs.PrepareMode[0])+prefs.PrepareMode[1..];
        PrepHelp.Text=prefs.PrepareMode switch {
            "full"=>"All pipeline checks. Allow extra startup time.",
            "balanced"=>"Warm pipelines and reuse previous compute checks.",
            _=>"Translate shaders only. Some pipelines build in play."
        };
        Reflections.IsEnabled=!prefs.LowScene;
        ReflectionHelp.Text=prefs.LowScene?"Low reflections active. Enhanced and RAW are saved for other profiles.":prefs.ReflectionMode switch {
            "RAW"=>"Enhanced detail without spatial filtering. Noise may be visible on moving surfaces.",
            "Enhanced"=>"Ultra mirrors, 8 samples and 2048 × 1024 water with filtering. Restart required.",
            _=>"Use the selected scene profile and standard reflection filtering."
        };
        ReflectionHelp.ToolTip="Restart to apply. Enhanced requests higher-quality mirrors and water with spatial filtering. RAW removes that filter. Water reflection resolution and the ray grid are separate. Higher settings can cost GPU time.";
        string[] labels=RuntimePackages.Select(prefs,gpu,true).ToArray();
        if(configHome!=Preferences.Home || packageKey==null)PackageSummary.Text=string.Join(" · ",labels);
        PackageSummary.ToolTip="Download missing packages from GitHub. Microsoft D3D12 comes from NuGet. "+string.Join(" · ",labels);
        LatencyInfo.Text=(prefs.FG>1?$"{prefs.FG}× FG":"FG off")+(gpu.IsRtx?(prefs.Boost?" · Boost":" · Reflex "+(prefs.Overrides.GetValueOrDefault("reflex")=="off"?"off":"on")):"")+(prefs.On("vsync")?" · VSync":"");
        if(gpu.IsAmd && prefs.Generator=="xess"){
            GenerationLabel.Text="Requested limit";
            if(prefs.FG>=2)LatencyInfo.Text="XeSS FG · current limit 2×";
        } else if(gpu.IsAmd)GenerationLabel.Text="Multiplier";
        LatencyInfo.ToolTip=LatencyInfo.Text;
        if(gpu.IsRtx && gpu.MaxGeneration==1 && prefs.FG>1){
            LatencyInfo.Text="FG on · may increase input lag";
            LatencyInfo.ToolTip="Generated frames do not sample new controls. Reduce latency turns them off and enables Reflex Boost.";
        }
        Response.Content=beforeResponse!=null?"Undo changes":"Reduce latency";
        Response.ToolTip="60 FPS cap, VSync and frame generation off. RTX uses Reflex Boost with Frame Warp off. May increase power or show tearing.";
        if(prefs.ActualUpscaler=="off" && prefs.FG>1)FilesInfo.Text="Select an upscaler for frame generation, or turn FG off.";
        if(gpu.IsRtx && gpu.MaxGeneration==1 && prefs.FG>1)
            FilesInfo.Text="For lower input lag on RTX 30, try Reduce latency.";
        AdvancedHint.Text=FilesInfo.Text;
        if(gpu.IsRtx && prefs.FG>1 && prefs.Overrides.GetValueOrDefault("frame_warp")=="on")
            FilesInfo.Text="Frame Warp + FG · watch for startup stalls";
        else if(prefs.ActualUpscaler!="off" || prefs.FG<=1) {
            var features=new List<string>();
            if(prefs.Neural)features.Add($"DLSS 5 {prefs.ModelPercent(gpu)}%"+(prefs.On("nrTwice")?" · 2 passes":""));
            if(prefs.UseRayReconstruction)features.Add("Ray Reconstruction");
            if(prefs.UnlockerSelected)features.Add("MFG");
            FilesInfo.Text=features.Count>0?string.Join("  ·  ",features):"Choose scaling and generated frames separately.";
        }
        FilesInfo.ToolTip=AdvancedHint.Text;
        if(configHome==Preferences.Home)RefreshRuntimeStatus(labels);
    }

    string? packageKey;
    int packageRequest;

    internal void RefreshRuntimeStatus(string[] ids)
    {
        Dispatcher.VerifyAccess();
        var snapshot=prefs;
        var key=snapshot.Runtime+"|"+snapshot.Neural+"|"+string.Join(",",ids);
        if(key==packageKey)return;
        packageKey=key;
        var request=++packageRequest;
        GetPackages.Content="Download from GitHub";
        SetupState.Text="CHECKING";
        SetupState.Foreground=Gold;
        PackageSummary.Text=string.Join(" · ",ids);

        // Startup calls this before Application.Run establishes a WPF context.
        // Never rely on an await continuation to own the window.
        var ui=Dispatcher;
        var device=gpu;
        _=Task.Run(()=>{
            string[]? missing=null;
            bool needModel=false;
            try {
                needModel=snapshot.Neural && !Engine.Installed(snapshot.Runtime,Engine.NrFile);
                missing=RuntimePackages.Missing(snapshot,device,true);
            } catch(Exception error) {
                System.Diagnostics.Trace.TraceWarning("Runtime check failed: {0}",error.Message);
            }
            if(ui.HasShutdownStarted)return;
            ui.InvokeAsync(()=>{
                if(request!=packageRequest || ui.HasShutdownStarted)return;
                if(missing==null) {
                    SetupState.Text="CHECK FILES";
                    PackageSummary.Text="Retry download";
                } else if(needModel) {
                    SetupState.Text="MODEL REQUIRED";
                    PackageSummary.Text="Select your local DLSS 5 model folder";
                    PackageSummary.ToolTip="Use local runtimes to locate dlss\\nvngx_dlssnr.dll or turn DLSS 5 off in RTX options.";
                } else {
                    SetupState.Text=missing.Length==0?"FILES READY":missing.Length+" MISSING";
                    SetupState.Foreground=missing.Length==0?System.Windows.Media.Brushes.PaleGreen:Gold;
                    PackageSummary.Text=missing.Length==0?"DLLs ready":string.Join(" · ",missing);
                    GetPackages.Content="Download from GitHub";
                }
            });
        });
    }

    void Page_ClickMore(object sender,RoutedEventArgs e)=>ShowPage(5);
    void RtxOptions_Click(object sender,RoutedEventArgs e)
    {
        if(!gpu.IsRtx){ShowPage(5);return;}
        bool open=RtxPane.Visibility!=Visibility.Visible;
        RtxPane.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        RenderPane.Visibility=open?Visibility.Collapsed:Visibility.Visible;
    }

    void Quality_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(syncingQuick || QualityPick.SelectedIndex<0)return;
        Guard(()=>Set(Profile.WithValue(prefs,"upscaler_mode",QualityValues[QualityPick.SelectedIndex])));
    }

    void Response_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        CheckIdle();
        if(beforeResponse!=null) {
            var old=beforeResponse;
            // Undo only the fields affected by the one-click action.
            var result=prefs with {FG=old.FG, Boost=old.Boost, Mfg=old.Mfg, NoTearing=old.NoTearing, Cap=old.Cap};
            result=result.SetOption("vsync",old.Pick("vsync")).SetOption("dlssInt8",old.Pick("dlssInt8"));
            foreach(string k in new[]{"reflex","frame_generation","frame_rate","frame_warp"})
                result=old.Overrides.TryGetValue(k,out var v)?Profile.WithValue(result,k,v):result.Reset(k);
            prefs=result;
            beforeResponse=null;
        } else {
            if(!Confirm("Use a 60 FPS cap and turn off VSync, Prevent tearing and frame generation?"+
                (gpu.IsRtx?" Reflex Boost will be on and Frame Warp and INT8 will be off.":"")+
                "\n\nThis can increase power use and allow tearing. Resolution and texture quality stay the same."))return;
            beforeResponse=prefs;
            prefs=gpu.IsRtx?prefs.Responsive():prefs.Reset("frame_generation","frame_rate").SetOption("vsync","") with {FG=1,NoTearing=false,Cap=0};
        }
        BuildSettings();Set(prefs);
    });
    void Library_Click(object sender,RoutedEventArgs e)
    {
        bool open=section!=0 || LibraryPane.Visibility!=Visibility.Visible;
        ShowPage(0);
        LibraryPane.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        SetupPane.Visibility=open?Visibility.Collapsed:Visibility.Visible;
        LibraryLink.Content=open?"Back to setup":"Saves & cache";
    }

    async void GetPackages_Click(object sender,RoutedEventArgs e)
    {
        try {
            CheckIdle();Block(true);
            Status.Text="Checking installed packages…";
            var ids=await Task.Run(()=>RuntimePackages.Missing(prefs,gpu,true));
            if(ids.Length==0){packageKey=null;QuickSummary();Status.Text="Recommended graphics runtimes are ready.";return;}
            if(await InstallPackages(ids))Status.Text="Graphics runtimes ready. Choose your upscaler or use Tune for my PC.";
        } catch(Exception error){ShowError(error);}
        finally {Block(false);}
    }

    void CancelPackages_Click(object sender,RoutedEventArgs e)=>setupCancellation?.Cancel();

    async Task<bool> InstallPackages(string[] ids)
    {
        if(ids.Length==0)return true;
        if(!Confirm("Install "+string.Join(", ",ids)+" in BLACK-TEA?\n\nDownloads use GitHub and Microsoft NuGet for D3D12. All files are verified before replacement.")){
            Status.Text="Installation cancelled.";return false;
        }
        using var source=new CancellationTokenSource();
        setupCancellation=source;
        CancelPackages.Visibility=Visibility.Visible;
        Status.MaxWidth=520;
        try {
            for(int i=0;i<ids.Length;i++) {
                string prefix=$"{i+1} / {ids.Length}   ";
                var progress=new Progress<string>(s=>{if(setupCancellation==source)Status.Text=prefix+s;});
                Status.Text=prefix+"Verifying "+ids[i];
                var package=ids[i];
                try {
                    CheckIdle();
                    await Task.Run(()=>RuntimePackages.Install(package,Engine.Bin,progress,source.Token));
                } catch(Exception ex) when(!source.IsCancellationRequested) {
                    throw new IOException(package+" could not be installed.\n"+ex.Message+
                        "\n\nRetry Download from GitHub, or select Use local runtimes. Completed packages are kept.",ex);
                }
            }
            SyncFeatures();Describe();
            Status.Text="Verified "+string.Join(", ",ids)+".";
            return true;
        } catch(OperationCanceledException) when(source.IsCancellationRequested) {
            Status.Text="Download cancelled. Completed packages were kept.";return false;
        } finally {
            packageKey=null;
            RefreshRuntimeStatus(RuntimePackages.Select(prefs,gpu,true).ToArray());
            CancelPackages.Visibility=Visibility.Collapsed;
            Status.MaxWidth=665;setupCancellation=null;
        }
    }

    async Task<RuntimeFiles?> PrepareForLaunch(bool shaders)
    {
        if(!shaders && gpu.IsRtx && prefs.Neural && !Engine.Installed(prefs.Runtime,Engine.NrFile))
            throw new IOException("DLSS 5 needs a separately supplied nvngx_dlssnr.dll. Choose Use local runtimes or turn DLSS 5 off in RTX options.");
        try {return await Task.Run(()=>Engine.Prepare(prefs,gpu,shaders));}
        catch(IOException) when(File.Exists(Engine.Core) && File.Exists(prefs.Exe)) {
            var ids=await Task.Run(()=>RuntimePackages.Missing(prefs,gpu,false,shaders));
            if(ids.Length==0)throw;
            if(!await InstallPackages(ids))return null;
            return await Task.Run(()=>Engine.Prepare(prefs,gpu,shaders));
        }
    }
}
