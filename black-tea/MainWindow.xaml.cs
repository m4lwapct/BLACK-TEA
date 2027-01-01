// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace BlackTea;

public partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref GlassMargins margins);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct GlassMargins {public int Left,Right,Top,Bottom;}
    void EnableGlass()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621) || SystemParameters.HighContrast)return;
        var hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int dark=1,acrylic=3;
        var margins=new GlassMargins{Left=-1,Right=-1,Top=-1,Bottom=-1};
        DwmSetWindowAttribute(hwnd,20,ref dark,4);
        if(DwmSetWindowAttribute(hwnd,38,ref acrylic,4)!=0 || DwmExtendFrameIntoClientArea(hwnd,ref margins)!=0)return;
        if(System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.CompositionTarget is {} target) {
            target.BackgroundColor=System.Windows.Media.Colors.Transparent;
            Background=System.Windows.Media.Brushes.Transparent;
        }
    }

    readonly Gpu gpu;
    readonly string configHome;
    Preferences prefs;
    bool busy;
    GameSession? session;
    Snapshot? source, target;
    internal MainWindow(Gpu device,Preferences options,string? settingsHome=null)
    {
        InitializeComponent();
        SourceInitialized+=(_,_)=>EnableGlass();
        MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        gpu=device;
        configHome=settingsHome??Preferences.Home;
        Closed+=(_,_)=>packageRequest++;
        prefs=Profile.Sync(options.ForDevice(gpu),configHome).ForDevice(gpu).CurrentStyle();
        if(gpu.IsAmd) {
            NrRow.Visibility=RtxRow.Visibility=Visibility.Collapsed;
            Boost.Visibility=Visibility.Collapsed;
            Boost.IsEnabled=false;
            package="FSR";
        }
        machine=Machine.Read(gpu);
        Hardware.Text=machine.Summary;
        VideoMemory(gpu.MiB,null,false);
        if(settingsHome==null && (gpu.IsRtx || gpu.IsGtx)){
            Loaded+=(_,_)=>ObserveMemory();
            Portrait.IsVisibleChanged+=(_,_)=>ObserveMemory();
            StateChanged+=(_,_)=>ObserveMemory();
            Closed+=(_,_)=>StopMemory();
        }
        if(settingsHome==null){
            Portrait.IsVisibleChanged+=(_,_)=>UpdatePortrait();
            Activated+=(_,_)=>UpdatePortrait();
            Deactivated+=(_,_)=>Portrait.AllowMotion(false);
            StateChanged+=(_,_)=>UpdatePortrait();
            Closed+=(_,_)=>Portrait.AllowMotion(false);
        }
        JoinInvite.MouseEnter+=(_,_)=>Fly(true);
        JoinInvite.MouseLeave+=(_,_)=>Fly(false);
        Hardware.ToolTip="Run Verify installation in System & logs to check D3D12 support.";
        BuildHome();
        BuildSettings();
        SyncFeatures();
        RefreshData();
        OpenHome();
        Closing+=(_,e)=>{if(busy){e.Cancel=true; Status.Text="Stop the game or wait for the operation to finish first.";}};
    }

    CancellationTokenSource? memorySource;
    bool liveMemory;
    void StopMemory()
    {
        var old=memorySource;
        memorySource=null;
        old?.Cancel();
        old?.Dispose();
        liveMemory=false;
    }

    void ObserveMemory()
    {
        if(!IsVisible || !IsLoaded || WindowState==WindowState.Minimized || !Portrait.IsVisible){
            StopMemory();
            return;
        }
        if(memorySource!=null)return;
        var source=memorySource=new CancellationTokenSource();
        var token=source.Token;
        VideoMemory(gpu.MiB,null,false);
        _=Task.Run(()=>GpuLoad.WatchMemory((total,used)=>{
            if(token.IsCancellationRequested || Dispatcher.HasShutdownStarted)return;
            Dispatcher.InvokeAsync(()=>{
                if(memorySource!=source || token.IsCancellationRequested)return;
                if(gpu.MiB>0 && Math.Abs(total-gpu.MiB)>Math.Max(512,gpu.MiB/8))return;
                liveMemory=true;
                VideoMemory(total,used,false);
            });
        },token));
    }

    internal void VideoMemory(int total,int? used,bool game)
    {
        if(total<=0 || used<0) used=null;
        double fraction=used.HasValue?Math.Clamp((double)used.Value/total,0,1):0;
        MemoryLabel.Text=total<=0?"VRAM unavailable":used is int current?
            $"{(game?"Game":"VRAM")}   {current/1024.0:0.0} / {total/1024.0:0.#} GB   ·   {fraction:P0}":
            $"VRAM   {total/1024.0:0.#} GB installed";
        MemoryBar.Width=169*fraction;
        MemoryLabel.ToolTip=used.HasValue?(game?"Game allocation from the last renderer sample":"Total GPU usage across all apps"):"Installed graphics memory";
        MemoryTrack.Visibility=used.HasValue?Visibility.Visible:Visibility.Hidden;
        MemoryBar.Background=fraction>=.9?System.Windows.Media.Brushes.Orange:System.Windows.Media.Brushes.Crimson;
        Portrait.Meter(total,used);
    }

    void BuildSettings()
    {
        BuildQuickSettings();
        foreach(var panel in new Panel[]{NrSizes,Priorities,Sizes,Caps,Details,Sharpness,Schedules})panel.Children.Clear();
        // Preserve the saved scale identifiers while ordering the UI by size.
        int[] scaleOrder=[0,4,1,2,3,5];
        Choices(NrSizes,scaleOrder.Select(i=>Preferences.NrNames[i]).ToArray(),
            prefs.Overrides.ContainsKey("neural_rendering_scale")?-1:Array.IndexOf(scaleOrder,prefs.NrScale),
            i=>prefs=prefs.Reset("neural_rendering_scale") with {NrScale=scaleOrder[i]});
        Choices(Priorities,Preferences.FocusNames,Array.IndexOf(Preferences.PlayOrder,prefs.PlayId),
            i=>prefs=prefs.Focus(Preferences.PlayOrder[i]));
        Choices(Sizes,["1080p","1440p","2160p"],prefs.Pick("output")==""?prefs.Size:-1,i=>prefs=prefs.SetOption("output","") with {Size=i});
        Choices(Caps,Preferences.Caps,prefs.Overrides.ContainsKey("frame_rate")?-1:prefs.Cap,i=>prefs=prefs.Reset("frame_rate") with {Cap=i});
        Choices(Details,Preferences.Details,prefs.Detail,i=>prefs=prefs.Reset("texture_detail") with {Detail=i});
        Choices(Sharpness,Preferences.Sharpness,prefs.Overrides.ContainsKey("upscaler_sharpening")?-1:prefs.Sharpen,i=>prefs=prefs.Reset("upscaler_sharpening") with {Sharpen=i});
        Choices(Schedules,["Standard","Recovery"],prefs.Schedule==2?1:0,i=>prefs=prefs with {Schedule=i==1?2:0});
    }

    public static string LauncherVersion => Engine.ReleaseVersion;
    bool syncingQuick;
    // Use stable setting keys, not menu indices: available providers depend
    // on the adapter and on whether the user has enabled Recovery or reduced RT.
    sealed record Provider(string Key,string Label)
    {
        public override string ToString()=>Label;
    }

    void SyncQuickOptions()
    {
        static void Pick(ComboBox box,List<Provider> items,string key)
        {
            if(box.ItemsSource is not List<Provider> current || !current.SequenceEqual(items))
                box.ItemsSource=items;
            box.SelectedIndex=items.FindIndex(item=>item.Key==key);
        }
        var scaling=new List<Provider>();
        var generators=new List<Provider>();
        if(gpu.IsRtx) {
            scaling.Add(new("dlss","DLSS SR"));
            generators.Add(new("dlss","DLSS FG"));
        }
        if(gpu.IsAmd)scaling.Add(new("off","Game TAAU"));
        scaling.Add(new("fsr","FSR SR"));
        scaling.Add(new("xess","XeSS SR"));
        if(!gpu.IsAmd)scaling.Add(new("off","Game TAAU"));
        generators.Add(new("fsr","FSR FG"));
        generators.Add(new("xess","XeSS FG"));
        if(gpu.IsRtx) {
            scaling.Add(new("default","Auto"));
            generators.Add(new("default","Auto FG"));
        }
        if(prefs.SupportsUpscaler("anr-sr"))scaling.Add(new("anr-sr","ANR SR · Beta"));
        if(prefs.SupportsUpscaler("anr-rr"))scaling.Add(new("anr-rr","ANR RR · Beta"));
        if(prefs.AnrEnabled)generators.Add(new("anr","ANR FG"));
        Pick(QuickScaling,scaling,prefs.EffectiveUpscaler);
        Pick(QuickGeneration,generators,prefs.AnrFg?"anr":prefs.Generator);
        QuickScaling.ToolTip=prefs.Schedule==2 ? "ANR is unavailable in Recovery." :
            prefs.ReducedRt ? "Select Hardware in World & effects for ANR RR." :
            "ANR SR · Super Resolution (Beta)\nANR RR · Ray Reconstruction with upscaling (Beta)";
        QuickGeneration.ToolTip=prefs.AnrEnabled?"ANR FG uses 2×. Select another generator to restore its multiplier.":"Select ANR SR or ANR RR for ANR 2× frame generation.";
    }

    void QuickOption_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(syncingQuick || busy || sender is not ComboBox {SelectedItem:Provider item} box)return;
        Guard(()=>{
            if(box==QuickScaling)
                prefs=Profile.WithValue(prefs,"upscaler",item.Key);
            else if(item.Key=="anr")
                prefs=prefs.SetOption("anrFg","On");
            else
                prefs=Profile.WithValue(prefs.SetOption("anrFg",""),"frame_generator",item.Key);
            Set(prefs);
            if(box==QuickScaling && item.Key=="fsr" && gpu.IsAmd && !Engine.FsrReady(prefs.Runtime))
                Status.Text="Choose Download from GitHub for FSR, or select TAAU.";
        });
    }

    void SyncFeatures()
    {
        if(gpu.IsAmd)prefs=prefs.ForDevice(gpu);
        bool Feature(CheckBox box,bool selected,string file)
        {
            bool exists=!gpu.IsAmd && !gpu.IsGtx && Engine.Installed(prefs.Runtime,file);
            box.IsEnabled=exists || selected;
            box.IsChecked=selected;
            ToolTipService.SetShowOnDisabled(box,true);
            return exists;
        }
        Boost.IsChecked=prefs.Boost;
        Overlay.IsChecked=prefs.Overlay;
        Dred.IsChecked=prefs.Dred;
        Sync.IsChecked=prefs.NoTearing;
        bool nr=Feature(Neural,prefs.Neural,Engine.NrFile);
        bool rr=Feature(Ray,prefs.UseRayReconstruction,Engine.RrFile);
        if(prefs.ReducedRt || prefs.AnrEnabled)Ray.IsEnabled=false;
        Ray.ToolTip=prefs.AnrEnabled?"Turn off ANR to use DLSS Ray Reconstruction.":prefs.ReducedRt?"Select Hardware in World & effects and restart to enable Ray Reconstruction.":"Use the DLSS ray denoiser for reflections and shadows.";
        bool mfg=gpu.IsRtx && Engine.MfgCandidates(prefs).Any(File.Exists);
        Mfg.IsChecked=prefs.UnlockerSelected && gpu.IsRtx;
        Mfg.IsEnabled=mfg || Mfg.IsChecked==true;
        ToolTipService.SetShowOnDisabled(Mfg,true);
        Mfg.ToolTip=mfg?"Experimental 3x / 4x on RTX 40. Selects DLSS FG and disables INT8. Use Follow game in the plug-in. Check Diagnostics for actual output.":"Select the supported MFG DLL in Files & mods or install MFG in System & logs.";
        var found=new List<string>();
        if(nr)found.Add("DLSS 5");
        if(rr)found.Add("RR");
        if(mfg)found.Add("MFG");
        FilesInfo.Text=gpu.IsAmd?"Radeon preview   /   DXR 1.1   /   Optional FSR in System & logs":gpu.IsGtx?"GTX experimental   /   Game TAAU or FSR   /   Verify device in Diagnostics":found.Count>0 ? "Runtime files found   /   "+string.Join("   ·   ",found) :
            "Choose a runtime folder to enable optional graphics features.";
        RuntimePath.ToolTip=FilesInfo.ToolTip=string.IsNullOrEmpty(prefs.Runtime)?Engine.Bin:prefs.Runtime;
        Frames.Children.Clear();
        int max=prefs.MaxFG(gpu);
        prefs=prefs with {FG=Math.Clamp(prefs.FG,1,max)};
        bool xe=gpu.IsAmd && prefs.Generator=="xess";
        Frames.ToolTip=xe?"Requested maximum. Current XeSS on Radeon supports 2x. Diagnostics reports actual output.":null;
        string[] labels=xe?["Off","2×","≤3×","≤4×"]:["Off","2×","3×","4×"];
        if(prefs.AnrFg)Choices(Frames,["Off","2×"],1,i=>{
            if(i==0)Set(prefs.SetOption("anrFg","").Reset("frame_generation") with {FG=1});
        });
        else Choices(Frames,labels.Take(max).ToArray(),prefs.FG-1,i=>prefs=prefs.Reset("frame_generation") with {FG=i+1});
        Reuse.IsEnabled=Preferences.IsCache(prefs.Cache);
        Reuse.IsChecked=prefs.Shared!=null;
        CachePath.ToolTip=CacheInfo.ToolTip=Reuse.ToolTip=prefs.Shared ?? "Select a cache folder containing shaders or pipelines.";
        CacheInfo.Text=prefs.Shared==null ? "Local cache only" :
            "Read-only source   /   "+(Directory.GetParent(prefs.Cache)?.Name ?? "Shared cache");
    }

    internal const string ChannelUrl="https://t.me/blacktea_vi";
    bool invited;
    internal bool InvitationVisible=>InviteShade.Visibility==Visibility.Visible;
    void UpdatePortrait()=>Portrait.AllowMotion(IsLoaded && IsActive && WindowState!=WindowState.Minimized &&
        Portrait.IsVisible && !busy && !InvitationVisible);

    internal void InviteOnce(bool animate)
    {
        if(invited)return;
        invited=true;
        Workspace.IsEnabled=false;
        InviteShade.Visibility=Visibility.Visible;
        UpdatePortrait();
        LaterInvite.Focus();
        if(animate && SystemParameters.ClientAreaAnimation) {
            var duration=TimeSpan.FromMilliseconds(250);
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
            InviteSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                new DoubleAnimation(16,0,duration){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
            InviteCard.BeginAnimation(OpacityProperty,
                new DoubleAnimation(.25,1,duration){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
        }
    }
    void Fly(bool over)
    {
        if(!SystemParameters.ClientAreaAnimation || !InvitationVisible)return;
        void Move(DependencyProperty property,double end) =>
            Flight.BeginAnimation(property,new DoubleAnimation(end,TimeSpan.FromMilliseconds(260)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        Move(System.Windows.Media.TranslateTransform.XProperty,over?9:0);
        Move(System.Windows.Media.TranslateTransform.YProperty,over?-6:0);
    }
    void DismissInvite()
    {
        InviteShade.Visibility=Visibility.Collapsed;
        Workspace.IsEnabled=true;
        if(Landing.Visibility==Visibility.Visible)LaunchNow.Focus();else Portrait.Focus();
        UpdatePortrait();
    }
    void DismissInvite_Click(object sender,RoutedEventArgs e)=>DismissInvite();
    void CopyInvite_Click(object sender,RoutedEventArgs e)
    {
        try { Clipboard.SetText(ChannelUrl);CopyHint.Text="Link copied"; }
        catch(System.Runtime.InteropServices.COMException){CopyHint.Text="Try again";}
    }
    static void OpenChannel()=>Process.Start(new ProcessStartInfo(ChannelUrl){UseShellExecute=true});
    void JoinInvite_Click(object sender,RoutedEventArgs e)
    {
        try { OpenChannel(); DismissInvite(); }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
            CopyHint.Text="Copy link instead";
        }
    }
    void Telegram_Click(object sender,RoutedEventArgs e)=>Guard(OpenChannel);
    void Features_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set((sender==Mfg?prefs.ToggleMfg(Mfg.IsChecked==true,gpu):sender==Boost?prefs.Reset("reflex"):prefs) with {
        Boost=Boost.IsChecked==true,Overlay=Overlay.IsChecked==true,Dred=Dred.IsChecked==true,NoTearing=Sync.IsChecked==true,
        Neural=Neural.IsChecked==true, Ray=prefs.ReducedRt?prefs.Ray:Ray.IsChecked==true, Mfg=Mfg.IsChecked==true,
        Share=Reuse.IsChecked==true || !Reuse.IsEnabled
    }));

    void Choices(Panel panel,string[] labels,int selected,Action<int> change)
    {
        if(panel is UniformGrid group && panel!=Priorities)group.Columns=labels.Length;
        for(int i=0;i<labels.Length;i++)
        {
            int index=i;
            var button=new RadioButton {Content=labels[i],IsChecked=selected==i};
            if(panel==NrSizes)button.FontSize=12;
            if(panel==Priorities) {
                button.Style=(Style)FindResource("PlayMode");
                button.FontSize=13.5;
                button.Tag=index switch { 0=>"\uE945",1=>"\uE9D2",_=>"\uE734" };
            }
            button.Checked+=(_,_)=>Guard(()=>{change(index); Describe(); prefs.Store(configHome);});
            panel.Children.Add(button);
        }
    }

    // Always use the same effective console as the launch arguments.
    string SessionLabel()
    {
        var model=prefs.Model(gpu)=="series-s"?"Series S":"Series X";
        var profile=prefs.Pro?Preferences.ProPreset:prefs.ConsoleChoice=="Auto"?"Auto → "+model:model;
        return profile.ToUpperInvariant()+"   /   "+prefs.FocusName.ToUpperInvariant();
    }

    void Describe()
    {
        Activity.Text=SessionLabel();
        var baseName=prefs.Pick("pcPreset");
        var plan=PcPresets.Plans.Any(x=>x.Name==baseName)?baseName:"Custom";
        Activity.ToolTip="Console profile and play style for this launch. Last PC preset — "+plan+
            (prefs.On("ultimateEdition")?"\nUltimate Edition":"");

        PolicyLabel.Text=(prefs.Overrides.ContainsKey("frame_rate")?"AUTO CAP":Preferences.Caps[prefs.Cap]+" FPS CAP");
        RenderSummary.Text=$"{prefs.Resolution}   /   {prefs.UpscaleLabel}   /   "+(prefs.AnrFg?"ANR 2× FG":prefs.FG>1?$"{(gpu.IsAmd && prefs.Generator=="xess"?"Up to ":"")}{prefs.FG}× FG":"FG off");
        PlayLabel.FontSize=prefs.Best?14:16;
        PlayLabel.Text="Play • "+prefs.FocusName;
        StudioPlay.Content=PlayLabel.Text;
        ScheduleHint.Text=prefs.Schedule==2
            ?"Use a single graphics queue and validate indirect dispatches. Select Standard to restore overlap."
            :"Overlap graphics and compute where supported. Recovery is available if you experience GPU hangs.";
        QueueSummary.Text=prefs.Schedule==2?"Single queue    /    Serial submission":(prefs.Pick("asyncCompute")=="Off" || (gpu.IsAmd && prefs.Pick("asyncCompute")!="On" && !RadeonScheduling.Auto(gpu))?"Async off    /    ":"Async compute    /    ")+"Render splits off";
        NrSizes.IsEnabled=prefs.Neural;
        NrSizes.Opacity=prefs.Neural ? 1 : 0.43;
        if(prefs.Neural) FilesInfo.Text=$"DLSS 5 model   /   {prefs.ModelSize(gpu)}     •     Output   /   {prefs.Resolution.Replace("x"," × ")}";
        if(prefs.UnlockerSelected && prefs.FG==1)FilesInfo.Text="MFG inactive   /   Choose 2× or higher under Frame generation.";
        else if(prefs.UnlockerSelected && gpu.MaxGeneration<prefs.FG)FilesInfo.Text="Experimental MFG   /   Follow game   /   Check Diagnostics after play.";
        else if(gpu.MaxGeneration==2 && !prefs.Mfg && prefs.Generator=="dlss")
            FilesInfo.Text=Mfg.IsEnabled?"3x and 4x require the experimental MFG Unlocker.":"Native 2x   /   Get optional MFG from System & logs for 3x or 4x.";
        if(gpu.IsAmd) {
            FilesInfo.Text=prefs.Generator=="xess"
                ?"XeSS requests a maximum. Current Radeon limit is 2×."
                :"FSR generation supports 2×. Select an FG engine independently.";
        }
        if(prefs.Generator=="xess" && prefs.FG>1)
            FilesInfo.Text="XeSS FG   /   Current AMD and NVIDIA runtime limit is 2x.";
        if((!prefs.AnrFg && prefs.Generator=="xess" && prefs.FG>1 || prefs.EffectiveUpscaler=="xess") &&
            !Engine.Installed(prefs.Runtime,@"xess\libxess_fg.dll"))
            FilesInfo.Text="Choose Download from GitHub in Setup for XeSS.";
        if(!prefs.AnrEnabled && prefs.FG>1 && prefs.ActualUpscaler=="off")
            FilesInfo.Text="Frame generation requires an upscaler. Select FSR or XeSS.";
        FullVram.IsChecked=prefs.On("fullVram");
        FullVram.IsEnabled=prefs.Schedule!=2;
        MemoryHint.Text=prefs.Schedule==2?"Recovery temporarily suspends extra VRAM use.":
            prefs.FullVram?"Full mips and faster upgrades. May stutter on small GPUs.":"Use more memory to keep detailed textures available.";
        QuickSummary();
        UpdateHome();
        Subline.Text=RenderSummary.Text.Replace(prefs.Resolution,prefs.Resolution.Replace("x"," × "));
    }
    record SaveStatus(Snapshot? Source,Snapshot? Target,bool Valid,bool Backup,string? Error);
    static SaveStatus ReadSaves(Preferences prefs)
    {
        Snapshot? source=null,target=null;
        string? error=null;
        try { if (Saves.Locate(prefs.Source) is string s) source=Saves.Inspect(s); }
        catch(Exception ex){ error=ex.Message; }
        bool targetValid=true;
        try { target=Saves.Existing(prefs.SavePath); }
        catch(Exception ex){ error=ex.Message; targetValid=false; }
        return new(source,target,targetValid,Saves.LatestBackup(prefs.SavePath)!=null,error);
    }
    void RefreshData() => ShowData(ReadSaves(prefs));
    void ShowData(SaveStatus status)
    {
        source=status.Source;
        target=status.Target;
        bool targetValid=status.Valid;
        string? error=status.Error;
        SourceInfo.Text=source?.Summary ?? "No saves found";
        TargetInfo.Text=!targetValid ? "Check save data" :
            target is {Slots: >0} ? target.Summary : "No saves yet";
        SourceInfo.ToolTip=prefs.Source;
        TargetInfo.ToolTip=prefs.SavePath;
        bool same=target!=null && source!=null && target.Same(source);
        Transfer.IsEnabled=source!=null && !same && error==null;
        Transfer.Content=same?"Saves match":"Import from VODKA";
        Undo.IsEnabled=status.Backup && targetValid;
        GamePath.Text=File.Exists(prefs.Exe) ? prefs.Game : "Choose your game folder";
        GamePath.ToolTip=prefs.Game;
        Headline.Text=!File.Exists(prefs.Exe)?"Select your game":target is {Slots: >0}?"Ready to continue":source!=null?"Continue your game":"Ready to play";
        Status.Text=error ?? (source!=null && target is not {Slots: >0}?"Import your VODKA saves before playing to keep your progress.":
            "Your saves and new cache entries stay in BLACK-TEA.");
        Describe();
    }

    void Guard(Action action)
    {
        try { action(); }
        catch(Exception ex){ShowError(ex);}
    }
    void ShowError(Exception ex)
    {
        Status.Text="Could not complete the operation. "+ex.Message;
        MessageBox.Show(this,ex.Message,"BLACK-TEA",MessageBoxButton.OK,MessageBoxImage.Warning,MessageBoxResult.OK);
    }
    bool Confirm(string msg) => MessageBox.Show(this,msg,"BLACK-TEA",MessageBoxButton.YesNo,MessageBoxImage.Question,
        MessageBoxResult.No)==MessageBoxResult.Yes;

    string? Browse(string title,string folder)
    {
        var dialog=new OpenFolderDialog {Title=title,Multiselect=false};
        if (Directory.Exists(folder)) dialog.InitialDirectory=folder;
        return dialog.ShowDialog(this)==true?dialog.FolderName:null;
    }
    void Set(Preferences p){prefs=p;SyncFeatures();prefs.Store(configHome);RefreshData();if(section==13)ShowPresets();else if(section>=4)RenderSection();}
    void Game_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(Browse("Select your game folder",prefs.Game) is not string dir)return;
        var chosen=prefs with {Game=dir};
        if(!File.Exists(chosen.Exe)) chosen=chosen with {Game=Path.Combine(dir,"game")};
        if(!File.Exists(chosen.Exe)) throw new IOException("Could not find game_scarlett_master.exe.");
        Set(chosen);
    });
    void Source_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(Browse("Select a VODKA data or saves folder",prefs.Source) is not string folder)return;
        var s=Saves.Locate(folder)??throw new IOException("No saves found for this title.");
        Saves.Inspect(s);
        Set(prefs with {Source=s});
    });
    void Runtime_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if (Browse("Select a folder with graphics runtimes",prefs.Runtime) is not string folder)return;
        folder=Engine.RuntimeRoot(folder)??throw new IOException("Choose a runtime root or its D3D12, DLSS, Streamline, FSR or XeSS folder.");
        Set(prefs with { Runtime=folder, Source=Saves.Locate(folder)??prefs.Source,
            Cache=Preferences.IsCache(prefs.Cache)?prefs.Cache:Preferences.FindCache(folder,""),
            Mfg=prefs.Mfg && Engine.MfgCandidates(prefs with {Runtime=folder}).Any(File.Exists), Neural=prefs.Neural && Engine.Installed(folder,Engine.NrFile),
            Ray=prefs.Ray && Engine.Installed(folder,Engine.RrFile) });
        Status.Text=prefs.ActualUpscaler=="off" && PcPresets.Dlss(prefs,gpu) ? "DLSS is available. Reapply a PC preset or select DLSS in Upscaling." : "Runtime folder saved.";
    });
    void Cache_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(Browse("Select the VODKA or LARP cache folder",prefs.Cache) is not string path)return;
        if(!Preferences.IsCache(path) && Path.GetFileName(path).ToLowerInvariant() is "shaders" or "pipelines")
            path=Path.GetDirectoryName(path) ?? path;
        if(!Preferences.IsCache(path)) throw new IOException("Select a separate cache containing shaders or pipelines\\blobs.");
        Set(prefs with {Cache=path,Share=true});
        Status.Text="Compatible entries will be read directly. New files stay in BLACK-TEA.";
    });
    void Logs_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        var folder=Path.Combine(Preferences.Home,"logs");
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
    });
    async void Compare_Click(object sender,RoutedEventArgs e)
    {
        var current=prefs;
        Compare.IsEnabled=false;
        try
        {
            var report=await Task.Run(()=>Report.Summary(Path.Combine(Preferences.Home,"logs"),current,gpu));
            if(!IsVisible)return;
            var content=new TextBox{
                Text=report,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontSize=14,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(22),
                Background=Background,Foreground=System.Windows.Media.Brushes.WhiteSmoke,BorderThickness=new Thickness(0)
            };
            var dialog=new Window{
                Owner=this,Title="BLACK-TEA   /   Performance report   /   "+current.Resolution,
                Content=content,Background=Background,Width=Math.Min(780,SystemParameters.WorkArea.Width),
                Height=Math.Min(680,SystemParameters.WorkArea.Height),WindowStartupLocation=WindowStartupLocation.CenterOwner
            };
            dialog.PreviewKeyDown+=(_,key)=>{if(key.Key==System.Windows.Input.Key.Escape)dialog.Close();};
            dialog.ShowDialog();
        }
        catch(Exception ex){if(IsVisible) ShowError(ex);}
        finally{Compare.IsEnabled=true;}
    }

    void Block(bool state)
    {
        busy=state;
        UpdatePortrait();
        TransferSettings.IsEnabled=HudLink.IsEnabled=Studio.IsEnabled=PresetPanel.IsEnabled=Quick.IsEnabled=StudioPlay.IsEnabled=!state;
        foreach(var tab in Sections.Skip(4))tab.IsEnabled=!state;
        Paths.IsEnabled=Controls.IsEnabled=Play.IsEnabled=Warm.IsEnabled=!state;
        DisplayView.IsEnabled=StabilityView.IsEnabled=Verify.IsEnabled=!state;
    }

    static void CheckIdle()
    {
        if(Engine.Running) throw new InvalidOperationException("Close the running game or VODKA core first.");
    }
    async Task Import(bool restore,string? choice=null)
    {
        try
        {
            CheckIdle();
            var path=restore ? choice??Saves.LatestBackup(prefs.SavePath) : Saves.Locate(prefs.Source);
            if(path==null) throw new IOException("Save folder not found.");
            var from=Saves.Inspect(path,!restore);
            var prior=Saves.Existing(prefs.SavePath);
            if(prior?.Same(from)==true){RefreshData();return;}
            string text=restore?"Restore the selected backup?":"Copy these saves from VODKA?";
            text+="\n"+from.Summary;
            if(prior!=null)
                text+="\nYour current saves will be backed up first.";
            bool older=prior!=null && prior.Newest>from.Newest;
            if(older) text+="\nWarning! The selected saves are older than your current saves.";
            if(!Confirm(text))return;
            CheckIdle();
            Block(true);
            Status.Text="Copying and verifying save data…";
            await Task.Run(()=>Saves.Import(from,prefs.SavePath,prior,older,restore));
            RefreshData();
            Status.Text=$"Copied {from.Slots} slots and verified all {from.Hashes.Count} files.";
        }
        catch(Exception e){ShowError(e);}
        finally{Block(false);}
    }
    async void Transfer_Click(object sender,RoutedEventArgs e)=>await Import(false);
    async void Undo_Click(object sender,RoutedEventArgs e)=>await Import(true);
    async void Play_Click(object sender,RoutedEventArgs e)=>await Launch(false);
    async void Warm_Click(object sender,RoutedEventArgs e)=>await Launch(true);

    async Task Launch(bool shaders)
    {
        try
        {
            CheckIdle();
            if(!File.Exists(prefs.Exe)){
                bool picking=Landing.Visibility==Visibility.Visible;
                Game_Click(this,new RoutedEventArgs());
                if(picking || !File.Exists(prefs.Exe))return;
            }
            if(!shaders && !prefs.AnrEnabled && prefs.FG>1 && prefs.ActualUpscaler=="off"){
                if(!Confirm("Game TAAU cannot supply frame generation. Turn frame generation off and continue?"))return;
                Set(prefs.Reset("frame_generation") with {FG=1,Mfg=false});
            }
            if(!shaders && prefs.On("mods") && !Confirm("Run native mods from the selected folder and the mods folder beside the core? These files can execute code on this PC. Continue only if you trust them."))return;
            if(!shaders && Saves.Existing(prefs.SavePath) is not {Slots: >0})
            {
                if(Saves.Locate(prefs.Source)!=null)
                {
                    if(Confirm("Import your VODKA saves before starting the game?"))
                    {
                        await Import(false);
                        if(Saves.Existing(prefs.SavePath) is not {Slots: >0})return;
                    }
                    else if(!Confirm("Continue without importing? You will start a new game."))return;
                }
                else if(!Confirm("No saves found. Start a new game?"))return;
            }
            ShowPage(0);
            Block(true);
            prefs.Store(configHome);
            Status.Text="Verifying graphics files…";
            var files=await PrepareForLaunch(shaders);
            if(files==null)return;
            if(gpu.IsGtx || gpu.IsAmd)
            {
                var checkedGpu=await Task.Run(()=>Gpu.Probe(true));
                if(checkedGpu.Id!=gpu.Id)throw new IOException("Windows selected a different graphics device. Check the high-performance adapter before launching.");
                if(checkedGpu.DeviceState!="dxr11" && !Confirm(gpu.Family+" preview. DXR 1.1 is unavailable. Some lighting and reflection passes may be missing, and gameplay may fail. Continue?"))return;
            }
            CheckIdle();
            prefs=Profile.Write(prefs,gpu,Preferences.Home);
            prefs.Store(configHome);
            string file=Path.Combine(Preferences.Home,"logs",$"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{(shaders?"shaders":"play")}-{prefs.Mode}.log");
            bool trace=!shaders && TraceNext.IsChecked==true;
            var launch=Engine.StartInfo(prefs,gpu,shaders,Preferences.Home,files);
            if(trace) {
                launch.Environment["LARP_CARD_TIMES"]="1";
                // Correlate long CPU-side list stalls with GPU gaps in this run only.
                launch.Environment.TryAdd("LARP_THIN_TRACE_MS","16");
                TraceNext.IsChecked=false;
            }
            string header=Engine.Header(prefs,gpu);
            if(trace)header=header.Replace(" | Profile "," | GPU Trace | Profile ");
            using var run=new GameSession(launch,shaders,file,header+Engine.MfgReport(files),gpu.IsRtx || gpu.IsGtx);
            session=run;
            SetActivity(shaders);
            var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(500)};
            int lastAllocation=-1;
            timer.Tick+=(_,_)=>{
                run.UiTick();
                if(WindowState==WindowState.Minimized)return;
                if(!liveMemory && run.AllocationMiB>=0 && run.AllocationMiB!=lastAllocation) {
                    lastAllocation=run.AllocationMiB;
                    VideoMemory(gpu.MiB,lastAllocation,true);
                }
                Elapsed.Text=run.Elapsed;
                if(shaders)Meter(run.Batch,run.Elapsed);
                if(!run.StopRequested) Status.Text=run.Status;
            };
            timer.Start();
            int code;
            bool minimize=!shaders && prefs.On("autoMinimize");
            try {
                var job=run.Run();
                if(minimize)WindowState=WindowState.Minimized;
                code=await job;
            }
            finally
            {
                timer.Stop();session=null;
                Stop.IsEnabled=false;
                if(minimize && WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
                var current=prefs;
                prefs=await Task.Run(()=>{
                    var updated=Profile.Sync(current,Preferences.Home).ForDevice(gpu);
                    updated.Store(configHome);
                    return updated;
                });
                BuildSettings();SyncFeatures();
            }
            ShowData(await Task.Run(()=>ReadSaves(prefs)));
            Status.Text=run.Forced ? (shaders?"Preparation stopped. Completed entries are kept.":"Game forced to stop. Check your last save.") :
                code!=0 ? $"Core exited with code {code}. See Logs for details." :
                shaders?"Shader preparation complete.":run.Decision??"Game closed.   /   "+prefs.FocusName;
            if(run.DeviceLost || run.GuestFault != null)
            {
                Status.Text=run.DeviceLost?"GPU device lost. See Diagnostics, then use Recovery under Stability.":run.GuestFault!;
                ReviewTab.IsChecked=true;
                ShowPage(3);
                await LoadReviewAsync(file);
                if(run.GpuReportSaved)Status.Text="GPU report saved locally. Open GPU report folder and look for .gpu-crash.txt.";
            }
            if(run.LogError) Status.Text+=" Log file incomplete.";
        }
        catch(Exception e){ShowError(e);}
        finally
        {
            session=null;
            Stop.Visibility=Elapsed.Visibility=Visibility.Collapsed;
            Play.Visibility=Warm.Visibility=Visibility.Visible;
            Brew.Visibility=Visibility.Collapsed;
            if(!liveMemory)VideoMemory(gpu.MiB,null,false);
            Describe();
            Block(false);
        }
    }

    internal void SetActivity(bool shaders)
    {
        Brew.Visibility=shaders?Visibility.Visible:Visibility.Collapsed;
        if(shaders)Meter(null,"00:00:00");
        Play.Visibility=Warm.Visibility=Visibility.Collapsed;
        Stop.Visibility=Elapsed.Visibility=Visibility.Visible;
        Stop.IsEnabled=true;
        StopText.Text=shaders?"Cancel prep":"Stop game";
        Activity.Text=shaders?"P R E P A R I N G":"IN SESSION   /   "+SessionLabel();
        Headline.Text=shaders?"Preparing shaders":"Game running";
        Elapsed.Text="00:00:00";
        Status.Text=shaders?"Scanning for shaders…":"Starting the game…";
    }

    async void Stop_Click(object sender,RoutedEventArgs e)
    {
        var run=session;
        if(run==null)return;
        Stop.IsEnabled=false;
        try
        {
            if(run.Preparing)
            {
                if(Confirm("Stop preparation? Completed shaders will be kept.") && run==session) run.ForceStop();
                return;
            }
            Status.Text="Requesting a clean exit. Waiting for the game to close…";
            if(!await run.RequestClose() && run==session)
            {
                if(Confirm("The game has not closed yet. Force stop? Unsaved progress may be lost.") && run==session)
                    run.ForceStop();
                else if(run==session) Status.Text="Waiting for the game to close. You can try Stop game again.";
            }
        }
        catch(Exception ex){if(run==session)ShowError(ex);}
        finally{if(run==session) Stop.IsEnabled=true;}
    }

    // Route by page identity so visual groups can move without changing settings IDs.
    RadioButton[] Sections => [HomeTab,DisplayTab,StableTab,ReviewTab,Tab4,Tab5,Tab6,Tab7,Tab8,Tab9,Tab10,Tab11,Tab12];

    internal void ShowPage(int index)
    {
        if(index!=14 && incoming!=null)CancelPicture();
        Landing.Visibility=Visibility.Collapsed;
        SettingsShell.Visibility=Visibility.Visible;
        if(QuickTab.IsChecked!=true && SetupTab.IsChecked!=true)QuickTab.IsChecked=true;
        if(OutputTab.IsChecked!=true && ModeTab.IsChecked!=true)OutputTab.IsChecked=true;
        section=index;
        RtxPane.Visibility=Visibility.Collapsed;
        RenderPane.Visibility=Visibility.Visible;
        SetupPane.Visibility=Visibility.Visible;
        LibraryPane.Visibility=Visibility.Collapsed;
        LibraryLink.Content="Saves & cache";
        bool presets=index==13;
        bool studio=index>=4;
        PresetPanel.Visibility=presets?Visibility.Visible:Visibility.Collapsed;
        Quick.Content=presets?"Back to Launch":"PC presets";
        TransferSettings.Visibility=studio?Visibility.Collapsed:Visibility.Visible;
        Hero.Visibility=GamePath.Visibility=studio?Visibility.Collapsed:Visibility.Visible;
        Studio.Visibility=StudioPlay.Visibility=studio && !presets?Visibility.Visible:Visibility.Collapsed;
        var tabs=Sections;
        PageTitle.Text=index==15?"Frame display":index==14?"Transfer settings":presets?"PC presets":tabs[index].Content.ToString();
        for(int j=0;j<tabs.Length;j++)tabs[j].IsChecked=j==index;
        if(presets)ShowPresets();
        else if(studio){Filter.Text="";Guard(RenderSection);}
        var views=new[]{Controls,DisplayView,StabilityView,ReviewView};
        for(int i=0;i<views.Length;i++)
        {
            views[i].Visibility=index==i?Visibility.Visible:Visibility.Collapsed;
        }
    }

    async void Page_Click(object sender,RoutedEventArgs e)
    {
        int index=Array.IndexOf(Sections,(RadioButton)sender);
        if(index<0)return;
        ShowPage(index);
        if(index==3)await LoadReviewAsync();
    }

    internal void Meter(CompileBatch? value,string elapsed)
    {
        double ratio=value?.Ratio??0;
        Percent.Text=value==null?"…":$"{Math.Floor(100*ratio)}%";
        Batch.Text=value==null?"Scanning files":ratio>=1?"Finalizing":"Building shaders";
        Elapsed.Text=elapsed;
        DoneCount.Text=value==null?"Collecting shader keys":$"{value.Done:N0} of {value.Total:N0} processed";
        if(ratio<=0){Gauge.Data=null;return;}
        if(ratio>=1){Gauge.Data=new System.Windows.Media.EllipseGeometry(new Point(58,58),50,50);return;}
        double angle=2*Math.PI*ratio;
        var arc=new System.Windows.Media.StreamGeometry();
        using(var path=arc.Open())
        {
            path.BeginFigure(new Point(58,8),false,false);
            path.ArcTo(new Point(58+50*Math.Sin(angle),58-50*Math.Cos(angle)),new Size(50,50),0,
                ratio>0.5,System.Windows.Media.SweepDirection.Clockwise,true,false);
        }
        arc.Freeze();
        Gauge.Data=arc;
    }

    void Hud_Click(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        ShowPage(section==15?0:15);
    }

    void LauncherKeys(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(InvitationVisible){
            if(e.Key==System.Windows.Input.Key.Escape){DismissInvite();e.Handled=true;}
            return;
        }
        if(!busy && e.Key==System.Windows.Input.Key.Escape && SettingsShell.Visibility==Visibility.Visible &&
            !(System.Windows.Input.Keyboard.FocusedElement is ComboBox { IsDropDownOpen:true })) {
            OpenHome(); e.Handled=true; return;
        }
        if(e.Key!=System.Windows.Input.Key.F9 || busy)return;
        if(!e.IsRepeat)Hud_Click(sender,e);
        e.Handled=true;
    }

    void Looks_Click(object sender,RoutedEventArgs e)=>ShowPage(14);

    void Safe_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(!Confirm("Apply the recovery settings shown here? This will replace your current graphics selections."))return;
        prefs=prefs.Recovery();
        if(!PcPresets.Dlss(prefs,gpu))prefs=Profile.WithValue(prefs,"upscaler","off");
        BuildSettings();
        Set(prefs);
        Status.Text="Recovery is ready. Click Play game to start.";
    });

    int reportGeneration;
    async Task LoadReviewAsync(string? file=null)
    {
        var gen=++reportGeneration;
        try
        {
            var review=await Task.Run(()=>file==null ? SessionReview.Latest(Path.Combine(Preferences.Home,"logs")) : SessionReview.Read(file));
            if(gen==reportGeneration) RenderReview(review);
        }
        catch(Exception ex){if(IsVisible && gen==reportGeneration)ShowError(ex);}
    }
    internal void RenderReview(SessionReview? review)
    {
        CrashLogs.Visibility=review?.DeviceLost==true ? Visibility.Visible : Visibility.Collapsed;
        ReviewFile.Text=review==null?"No session selected":review.Name+(review.Policy==null?"":"   /   "+review.Policy);
        if(review?.Generation is string fg)ReviewFile.Text+="   /   "+fg;
        ReviewFile.ToolTip=ReviewFile.Text;
        var s=review?.Stats;
        Rate.Text=s==null?"—":$"{s.Median:0.0}";
        Stalls.Text=s==null?"—":s.Hitches.ToString();
        Budget.Text=s?.BudgetWarning==true?"Over":s?.AtBudget is double value ? Report.Percent(value):"—";
        ReviewCounters.Text=s?.Counters??"";
        ReviewCounters.ToolTip=s?.PacingDetail??s?.RenderDetail??"Shows recorded VRAM and submission costs.";
        Budget.ToolTip=s?.BudgetWarning==true?"Streamline reported allocations above the VRAM budget. Sampled usage may miss the peak.":null;
        ReviewDetail.Text=review?.Detail()??"Play a session or inspect a local launcher log.";
        if(s?.CostliestPass is string hotspot && review?.DeviceLost==false)
            ReviewDetail.Text+="\nGPU trace   /   "+hotspot;
        ReviewDetail.ToolTip=s?.BusyP95 is double p95?$"Frame time (interval medians)   •   p95 {p95:0.0} ms   /   p99 {s.BusyP99:0.0} ms":null;
        ReviewDetail.Foreground=(review?.DeviceLost==true || review?.GuestFault!=null)
            ? System.Windows.Media.Brushes.LightSalmon : System.Windows.Media.Brushes.LightGray;
        var samples=review?.History.TakeLast(120).ToArray()??[];
        Trace.Points=new System.Windows.Media.PointCollection();
        Trace.ToolTip=null;
        EmptyGraph.Visibility=samples.Length>=3?Visibility.Collapsed:Visibility.Visible;
        if(samples.Length<3)return;
        double max=Math.Max(60,samples.Max());
        Trace.ToolTip=$"Frame rate   /   0–{max:0} FPS   /   {samples.Length} intervals";
        for(int i=0;i<samples.Length;i++)
            Trace.Points.Add(new Point(1+i*421.0/(samples.Length-1),66-samples[i]*64/max));
    }
    async void Latest_Click(object sender,RoutedEventArgs e)=>await LoadReviewAsync();
    async void LoadReview_Click(object sender,RoutedEventArgs e)
    {
        var open=new OpenFileDialog{Title="Inspect a local BLACK-TEA or VODKA log",Filter="Session logs|*.log;*.txt"};
        if(open.ShowDialog(this)==true)await LoadReviewAsync(open.FileName);
    }
    void OpenData_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        Directory.CreateDirectory(Preferences.Home);
        Process.Start(new ProcessStartInfo(Preferences.Home){UseShellExecute=true});
    });
    async void Verify_Click(object sender,RoutedEventArgs e)
    {
        Block(true);
        try
        {
            CheckIdle();
            Status.Text="Verifying the selected runtime files…";
            await Task.Run(()=>Engine.Prepare(prefs,gpu));
            var actual=await Task.Run(()=>Gpu.Probe(true));
            Status.Text=actual.DeviceState=="dxr11"?"Verified game path, runtimes and D3D12 device with DXR 1.1.":"D3D12 checks passed. DXR 1.1 unavailable. Rendering may be incomplete.";
            MessageBox.Show(this,Status.Text+"\n"+actual.Family+"  /  "+actual.MiB+" MiB dedicated memory","BLACK-TEA");
        }
        catch(Exception ex){ShowError(ex);}
        finally{Block(false);}
    }

    [STAThread]
    public static void Main()
    {
        using var single=new Mutex(true,@"Local\BLACK-TEA-Launcher-01",out bool first);
        if(!first){ MessageBox.Show("BLACK-TEA is already open.","BLACK-TEA");return; }
        // The launcher has its own process. Avoid waiting on WPF's GPU
        // compositor while the game owns a busy graphics device.
        System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        var app=new Application();
        try { var device=Gpu.Detect(); app.Run(new MainWindow(device,Preferences.Load(device))); }
        catch(Exception e){MessageBox.Show(e.Message,"BLACK-TEA");}
    }
}
