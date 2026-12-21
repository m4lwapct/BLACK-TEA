// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace BlackTea;

public partial class MainWindow : Window
{
    readonly Gpu gpu;
    readonly string configHome;
    Preferences prefs;
    bool busy;
    GameSession? session;
    Snapshot? source, target;
    internal MainWindow(Gpu device,Preferences options,string? settingsHome=null)
    {
        InitializeComponent();
        MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        gpu=device;
        configHome=settingsHome??Preferences.Home;
        prefs=Profile.Sync(options,configHome);
        machine=Machine.Read(gpu);
        Hardware.Text=machine.Summary;
        Hardware.ToolTip="Run Verify installation in System & logs to check D3D12 support.";
        BuildSettings();
        SyncFeatures();
        RefreshData();
        Closing+=(_,e)=>{if(busy){e.Cancel=true; Status.Text="Stop the game or wait for the operation to finish first.";}};
    }

    void BuildSettings()
    {
        foreach(var panel in new[]{Fixes,NrSizes,Priorities,Sizes,Caps,Details,Sharpness,Schedules})panel.Children.Clear();
        Choices(Fixes,Preferences.FixNames,prefs.Materials,i=>{
            prefs=prefs with {Materials=i};
            Status.Text=i switch {
                1=>"Full can rebuild many shaders. Use this only if Targeted still flickers.",
                2=>"Material fix disabled for comparison.",
                _=>"Targeted NVIDIA fixes apply with or without DLSS 5."
            };
        });
        Choices(NrSizes,Preferences.NrNames,prefs.Overrides.ContainsKey("neural_rendering_scale")?-1:prefs.NrScale,i=>prefs=prefs.Reset("neural_rendering_scale") with {NrScale=i});
        Choices(Priorities,Preferences.FocusNames,prefs.RenderFocus,i=>prefs=prefs with {RenderFocus=i});
        Choices(Sizes,["1080p","1440p","2160p"],prefs.Pick("output")==""?prefs.Size:-1,i=>prefs=prefs.SetOption("output","") with {Size=i});
        Choices(Caps,Preferences.Caps,prefs.Overrides.ContainsKey("frame_rate")?-1:prefs.Cap,i=>prefs=prefs.Reset("frame_rate") with {Cap=i});
        Choices(Details,Preferences.Details,prefs.Detail,i=>prefs=prefs.Reset("texture_detail") with {Detail=i});
        Choices(Sharpness,Preferences.Sharpness,prefs.Overrides.ContainsKey("upscaler_sharpening")?-1:prefs.Sharpen,i=>prefs=prefs.Reset("upscaler_sharpening") with {Sharpen=i});
        Choices(Schedules,["Standard","Recovery"],prefs.Schedule==2?1:0,i=>prefs=prefs with {Schedule=i==1?2:0});
    }

    void SyncFeatures()
    {
        bool Feature(CheckBox box,bool selected,string file)
        {
            bool exists=!gpu.IsGtx && Engine.Installed(prefs.Runtime,file);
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
        bool rr=Feature(Ray,prefs.Ray,Engine.RrFile);
        bool mfg=Feature(Mfg,prefs.Mfg,Engine.MfgFile);
        var found=new List<string>();
        if(nr)found.Add("DLSS 5");
        if(rr)found.Add("RR");
        if(mfg)found.Add("MFG");
        FilesInfo.Text=gpu.IsGtx?"GTX experimental   /   Game TAAU or FSR   /   Verify device in Diagnostics":found.Count>0 ? "Runtime files found   /   "+string.Join("   ·   ",found) :
            "Choose a runtime folder to enable optional graphics features.";
        RuntimePath.ToolTip=FilesInfo.ToolTip=string.IsNullOrEmpty(prefs.Runtime)?Engine.Bin:prefs.Runtime;
        Frames.Children.Clear();
        int max=prefs.MaxFG(gpu);
        prefs=prefs with {FG=Math.Clamp(prefs.FG,1,max)};
        Choices(Frames,new[]{"Off","2×","3×","4×"}.Take(max).ToArray(),prefs.FG-1,i=>prefs=prefs with {FG=i+1});
        Reuse.IsEnabled=Preferences.IsCache(prefs.Cache);
        Reuse.IsChecked=prefs.Shared!=null;
        FullPrep.IsChecked=prefs.FullPrep;
        FullPrep.ToolTip="Current mode: "+(prefs.FullPrep?"Full":prefs.Pick("prepareMode","Balanced"));
        CachePath.ToolTip=CacheInfo.ToolTip=Reuse.ToolTip=prefs.Shared ?? "Select a cache folder containing shaders or pipelines.";
        CacheInfo.Text=prefs.Shared==null ? "Local cache only" :
            "Read-only source   /   "+(Directory.GetParent(prefs.Cache)?.Name ?? "Shared cache");
    }

    void Features_Click(object sender,RoutedEventArgs e)=>Guard(()=>Set((sender==Boost?prefs.Reset("reflex"):sender==FullPrep?prefs.SetOption("prepareMode",""):prefs) with {
        Boost=Boost.IsChecked==true,Overlay=Overlay.IsChecked==true,Dred=Dred.IsChecked==true,NoTearing=Sync.IsChecked==true,
        Neural=Neural.IsChecked==true, Ray=Ray.IsChecked==true, Mfg=Mfg.IsChecked==true,
        FullPrep=FullPrep.IsChecked==true, Share=Reuse.IsChecked==true || !Reuse.IsEnabled
    }));

    void Choices(UniformGrid panel,string[] labels,int selected,Action<int> change)
    {
        panel.Columns=labels.Length;
        for(int i=0;i<labels.Length;i++)
        {
            int index=i;
            var button=new RadioButton {Content=labels[i],IsChecked=selected==i};
            button.Checked+=(_,_)=>Guard(()=>{change(index); Describe(); prefs.Store(configHome);});
            panel.Children.Add(button);
        }
    }

    void Describe()
    {
        OutputLabel.Text=prefs.Pick("output","Resolution");
        Activity.Text=prefs.Pick("pcPreset") is {Length:>0} name ? "PC   /   "+name.ToUpperInvariant()+"   •   BASE PRESET" :
            prefs.On("ultimateEdition")?"U L T I M A T E    E D I T I O N":"B L A C K - T E A";

        PolicyLabel.Text=(prefs.Overrides.ContainsKey("frame_rate")?"AUTO CAP":Preferences.Caps[prefs.Cap]+" FPS CAP");
        RenderSummary.Text=$"{prefs.Resolution}   /   {prefs.UpscaleLabel}   /   "+(prefs.FG>1?$"{prefs.FG}× FG":"FG off");
        PlayLabel.Text="Play • "+prefs.FocusName;
        StudioPlay.Content=PlayLabel.Text;
        ScheduleHint.Text=prefs.Schedule==2
            ?"Use a single graphics queue and validate indirect dispatches. Select Standard to restore overlap."
            :"Overlap graphics and compute where supported. Recovery is available if you experience GPU hangs.";
        QueueSummary.Text=prefs.Schedule==2?"Single queue    /    Serial submission":(prefs.Pick("asyncCompute")=="Off"?"Async off    /    ":"Async compute    /    ")+"Render splits off";
        NrSizes.IsEnabled=prefs.Neural;
        NrSizes.Opacity=prefs.Neural ? 1 : 0.43;
        if(prefs.Neural) FilesInfo.Text=$"DLSS 5 model   /   {prefs.ModelSize(gpu)}     •     Output   /   {prefs.Resolution.Replace("x"," × ")}";
        string model=prefs.Model(gpu)=="series-s"?"Series S":"Series X";
        ModeHint.Text=prefs.RenderFocus switch {
            0=>"Start translating busy command lists earlier.",
            2=>"Prepare texture uploads earlier while keeping your detail level.",
            _=>"Share CPU time between draw commands and texture streaming."
        };
        Subline.Text=$"{model}    /    {prefs.Resolution.Replace("x"," × ")}    /    {prefs.UpscaleLabel}";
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
        if (Browse("Select your VODKA runtime folder",prefs.Runtime) is not string folder)return;
        if(!File.Exists(Path.Combine(folder,"D3D12","D3D12Core.dll")) && !File.Exists(Path.Combine(folder,"dlss","nvngx_dlss.dll"))) throw new IOException("Choose the folder containing D3D12 or DLSS.");
        Set(prefs with { Runtime=folder, Source=Saves.Locate(folder)??prefs.Source,
            Cache=Preferences.IsCache(prefs.Cache)?prefs.Cache:Preferences.FindCache(folder,""),
            Mfg=prefs.Mfg && Engine.Installed(folder,Engine.MfgFile), Neural=prefs.Neural && Engine.Installed(folder,Engine.NrFile),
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
        HudLink.IsEnabled=Studio.IsEnabled=PresetPanel.IsEnabled=Quick.IsEnabled=StudioPlay.IsEnabled=!state;
        for(int i=4;i<Navigation.Children.Count;i++)Navigation.Children[i].IsEnabled=!state;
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
            var files=await Task.Run(()=>Engine.Prepare(prefs,gpu,shaders));
            if(gpu.IsGtx)
            {
                var checkedGpu=await Task.Run(()=>Gpu.Probe(true));
                if(checkedGpu.Id!=gpu.Id)throw new IOException("Windows selected a different graphics device. Check the high-performance adapter before launching.");
                if(checkedGpu.DeviceState!="dxr11" && !Confirm("Experimental GTX mode. DXR 1.1 is unavailable. Some lighting and reflection passes may be missing, and gameplay may fail. Continue?"))return;
            }
            CheckIdle();
            prefs=Profile.Write(prefs,gpu,Preferences.Home);
            prefs.Store(configHome);
            string file=Path.Combine(Preferences.Home,"logs",$"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{(shaders?"shaders":"play")}-{prefs.Mode}.log");
            using var run=new GameSession(Engine.StartInfo(prefs,gpu,shaders,Preferences.Home,files),shaders,file,Engine.Header(prefs,gpu));
            session=run;
            SetActivity(shaders);
            var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(500)};
            timer.Tick+=(_,_)=>{
                run.UiTick();
                if(WindowState==WindowState.Minimized)return;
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
                    var updated=Profile.Sync(current,Preferences.Home);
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
        Activity.Text=shaders?"P R E P A R I N G":"IN SESSION   /   "+prefs.FocusName.ToUpperInvariant();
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

    internal void ShowPage(int index)
    {
        if(index!=14 && incoming!=null)CancelPicture();
        section=index;
        bool presets=index==13;
        bool studio=index>=4;
        PresetPanel.Visibility=presets?Visibility.Visible:Visibility.Collapsed;
        Quick.Content=presets?"Back to Play":"PC presets";
        Hero.Visibility=GamePath.Visibility=studio?Visibility.Collapsed:Visibility.Visible;
        Studio.Visibility=StudioPlay.Visibility=studio && !presets?Visibility.Visible:Visibility.Collapsed;
        PageTitle.Text=index==15?"Frame display":index==14?"Transfer settings":presets?"PC presets":((RadioButton)Navigation.Children[index]).Content.ToString();
        for(int j=0;j<Navigation.Children.Count;j++)((RadioButton)Navigation.Children[j]).IsChecked=j==index;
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
        int index=Navigation.Children.IndexOf((UIElement)sender);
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
        ReviewFile.Text=review==null?"No session selected":review.Name+(review.Policy==null?"":"   /   "+review.Policy);
        var s=review?.Stats;
        Rate.Text=s==null?"—":$"{s.Median:0.0}";
        Stalls.Text=s==null?"—":s.Hitches.ToString();
        Budget.Text=s?.AtBudget is double value ? Report.Percent(value):"—";
        ReviewCounters.Text=s?.Counters??"";
        ReviewDetail.Text=review?.Detail()??"Play a session or inspect a local launcher log.";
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
