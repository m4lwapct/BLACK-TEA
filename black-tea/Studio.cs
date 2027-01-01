// BLACK-TEA | GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace BlackTea;

public partial class MainWindow
{
    int section;
    static readonly string[] Hints=[
        "","","","",
        "Choose the game language and content you own.",
        "Live settings can change in F10. Reset rebuilds render targets during play.",
        "Adjust visibility, traffic, camera and lighting. Restart settings apply on launch.",
        "PlayStation input, haptics and adaptive triggers. SDL requires SDL3.dll.",
        "Enter one or more keys separated by commas. Changes apply at launch.",
        "Fine-tune the renderer. Leave memory limits blank for automatic sizing.",
        "Experimental game settings. Some values have no visible effect or can cause instability.",
        "Manage local storage, bindings, graphics packages and trusted native mods.",
        "Review local sessions, export progress or verify your graphics packages."
    ];
    static readonly string[] Upscale=["upscaler","upscaler_mode","frame_generator","frame_generation","neural_rendering","neural_rendering_scale","ray_reconstruction","reflex","frame_warp","frame_warp_reach","upscaler_sharpener","upscaler_sharpening"];
    static readonly string[] Video=["display_mode","hdr","frame_rate","gamma","panel_scale","sync_interval","scaling_mode","taa"];
    static readonly string[] World=["texture_detail","draw_scale","crowd_density","traffic_density","depth_of_field","first_person","first_person_fov","vignette","aim_vignette","dark_edges","heat_haze","motion_blur","motion_blur_limit","motion_blur_scale","rain_fix"];
    static readonly SolidColorBrush Muted=new(Color.FromRgb(205,199,201));
    static readonly SolidColorBrush Gold=new(Color.FromRgb(255,116,121));

    void AddRow(string name,string hint,FrameworkElement editor,string timing="")
    {
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(249)});
        var label=new StackPanel{Margin=new Thickness(0,0,20,0),VerticalAlignment=VerticalAlignment.Center};
        var top=new StackPanel{Orientation=Orientation.Horizontal};
        top.Children.Add(new TextBlock{Text=name,FontSize=15,FontWeight=FontWeights.SemiBold,MaxWidth=455,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=name});
        if(timing!="")top.Children.Add(new TextBlock{Text=timing.ToUpperInvariant(),Margin=new Thickness(12,4,0,0),FontSize=10,
            FontWeight=FontWeights.Bold,Foreground=timing=="Live"?Brushes.LightGreen:Gold});
        label.Children.Add(top);
        if(hint!="")label.Children.Add(new TextBlock{Text=hint,Foreground=Muted,TextWrapping=TextWrapping.Wrap,FontSize=12,
            Margin=new Thickness(0,4,0,0),MaxHeight=34,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=hint});
        editor.VerticalAlignment=VerticalAlignment.Center;editor.Height=36;
        Grid.SetColumn(editor,1);grid.Children.Add(label);grid.Children.Add(editor);
        Rows.Children.Add(new Border{Background=new SolidColorBrush(Color.FromArgb(175,34,31,34)),BorderBrush=new SolidColorBrush(Color.FromArgb(48,255,217,217)),BorderThickness=new Thickness(0,0,0,1),CornerRadius=new CornerRadius(6),
            Margin=new Thickness(0,0,0,7),Padding=section==15?new Thickness(18,8,16,8):new Thickness(18,12,16,12),Child=grid,Tag=name+" "+hint});
    }

    void PickRow(string title,string hint,string[] list,string value,Action<string> save,string timing="")
    {
        static string Pretty(string v)=>v switch {
            "anr-sr"=>"ANR SR · Beta","anr-rr"=>"ANR RR · Beta",
            "dlss"=>"DLSS","fsr"=>"FSR","xess"=>"XeSS","rcas"=>"RCAS","cas"=>"CAS","sdl"=>"SDL",
            "default"=>"Game default", "native"=>"Native","2x"=>"2×","3x"=>"3×","4x"=>"4×",
            _=>v.Length>0?char.ToUpperInvariant(v[0])+v[1..]:v
        };
        var box=new ComboBox{Style=(Style)FindResource("Picker"),ItemsSource=list.Select(Pretty).ToArray(),SelectedIndex=Math.Max(0,Array.IndexOf(list,value))};
        box.PreviewMouseWheel+=(_,e)=>{if(!box.IsDropDownOpen){e.Handled=true;StudioScroll.ScrollToVerticalOffset(StudioScroll.VerticalOffset-e.Delta);}};
        box.SelectionChanged+=(_,_)=>Guard(()=>{
            if(box.SelectedIndex<0)return;
            save(list[box.SelectedIndex]);BuildSettings();SyncFeatures();Describe();prefs.Store(configHome);Status.Text=title+" saved.";
            if(title is "Frame generator" or "Upscaler")
                Dispatcher.BeginInvoke(new Action(()=>{if(section==5)Guard(RenderSection);}));
        });
        AddRow(title,hint,box,timing);
    }
    void LaunchRow(string key,string title,string hint,string choices="Off|On")
    {
        string[] list=choices.Split('|');
        PickRow(title,hint,list,prefs.Pick(key,list[0]),v=>prefs=prefs.SetOption(key,v==list[0]?"":v));
    }
    void ButtonRow(string title,string hint,string text,Action act)
    {
        var b=new Button{Content=text,Foreground=Gold};
        b.Click+=(_,_)=>Guard(act);
        AddRow(title,hint,b);
    }
    void EditRow(string title,string hint,string value,Action<string> accept)
    {
        var box=new TextBox{Text=value};
        string prior=value;
        void SaveEdit()
        {
            if(prior==box.Text)return;
            try {string v=box.Text.Trim();accept(v);prefs.Store(configHome);prior=box.Text=v;Status.Text=title+" saved.";}
            catch(Exception e){box.Text=prior;ShowError(e);}
        }
        box.LostKeyboardFocus+=(_,_)=>SaveEdit();
        box.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){SaveEdit();e.Handled=true;}};
        AddRow(title,hint,box);
    }
    void Number(string key,string title,string hint,bool bias=false)
    {
        EditRow(title,hint,prefs.Pick(key),v=>{
            if(v!="")
            {
                if(bias){
                    if(!double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out double x)|| !double.IsFinite(x)||Math.Abs(x)>16)
                        throw new IOException("Use a decimal between -16 and 16.");
                }else if(!uint.TryParse(v,out uint n) || (n==0&&key!="dstorageCacheGb"))
                    throw new IOException("Enter a positive whole number or leave blank for Auto.");
            }
            prefs=prefs.SetOption(key,v);
        });
    }

    void Picture(params string[] fields)
    {
        var effective=Profile.Values(prefs,gpu);
        var saved=Profile.Read(Profile.SettingPath(prefs,configHome));
        foreach(string key in fields)
        {
            if((gpu.IsAmd || gpu.IsGtx) && key is "neural_rendering" or "neural_rendering_scale" or "ray_reconstruction" or "reflex" or "frame_warp" or "frame_warp_reach")continue;
            if((prefs.ReducedRt || prefs.AnrEnabled) && key=="ray_reconstruction")continue;
            var def=Profile.Catalog.Single(o=>o.Key==key);
            string current=effective.GetValueOrDefault(key,saved.GetValueOrDefault(key,"default"));
            if(key=="upscaler") {
                string[] available=def.Values.Where(v=>prefs.SupportsUpscaler(v) && (v!="dlss" || gpu.IsRtx)).ToArray();
                if(gpu.IsRtx)available=["default",..available];
                PickRow(def.Label,def.Help,available,current,v=>prefs=Profile.WithValue(prefs,key,v),def.Timing);
                continue;
            }
            PickRow(key=="panel_scale"?"F9   /   Display size":def.Label,gpu.IsAmd && key=="frame_generation" && prefs.Generator=="xess"?"Requested XeSS ceiling. Radeon currently supports up to 2x. Check Diagnostics for measured output.":def.Help.Replace("vodka.exe","the core").Replace("Get Runtimes in System.","See System & logs."),
                (gpu.IsAmd || gpu.IsGtx) && key=="frame_generator" ? def.Values.Where(v=>v!="dlss").ToArray() : ["default",..(key=="frame_generation"?def.Values.Take(prefs.MaxFG(gpu)):def.Values)],current,v=>prefs=Profile.WithValue(prefs,key,v),def.Timing);
        }
    }

    void FolderOption(string key,string title,string original,bool storage=false)
    {
        ButtonRow(title,prefs.Pick(key,original),"Choose folder",()=>{
            if(Browse(title,prefs.Pick(key,original)) is not string path)return;
            // Keep storage isolated even when a parent is shared with another launcher.
            if(storage)path=Path.Combine(path,"BLACK-TEA",key=="dataDir"?"data":"cache");
            if(key=="shaderReplace"&&!Directory.EnumerateFiles(path,"*.dxil",SearchOption.AllDirectories).Any())
                throw new IOException("Select a folder containing replacement shaders.");
            Set(prefs.SetOption(key,path) with {LastProfile=new()});
        });
    }
    void FileOption(string key,string title,string filter)
    {
        ButtonRow(title,prefs.Pick(key,"Use the built-in location"),"Browse",()=>{
            var d=new OpenFileDialog{Title=title,Filter=filter};
            if(d.ShowDialog(this)!=true)return;
            if(key=="bindings")
            {
                var values=Profile.Read(d.FileName);
                Set(prefs with {Bindings=values.Where(k=>Profile.Keys.ContainsKey(k.Key)).ToDictionary()});
                Status.Text="Bindings copied into the launcher profile. Original file unchanged.";
            }
            else Set(prefs.SetOption(key,d.FileName));
        });
    }
    static void Reveal(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
    }
    void Export()
    {
        CheckIdle();
        var to=Browse("Choose a parent folder for a new save backup",Preferences.Home);
        if(to==null)return;
        var copy=Path.Combine(to,"BLACK-TEA-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),"saves");
        var from=Saves.Inspect(prefs.SavePath);
        Saves.Import(from,copy,null);
        Status.Text="Verified "+from.Slots+" exported saves.";
    }
    void FramePreview()
    {
        var strip=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        void Sample(string label,string name,int width)
        {
            var sample=new StackPanel{Width=width,Margin=new Thickness(10,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            sample.Children.Add(new TextBlock{Text=label,Foreground=Gold,FontSize=12,FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(0,0,0,10),HorizontalAlignment=HorizontalAlignment.Center});
            var picture=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/BLACK-TEA;component/"+name+".png"));
            sample.Children.Add(new Image{Source=picture,Width=width,Stretch=Stretch.Uniform});
            strip.Children.Add(sample);
        }
        Sample("FPS ONLY","fps",126);
        Sample("TIMING","timing",276);
        Sample("PIPELINE BUILD","pipelines",310);
        Rows.Children.Add(new Border{Child=strip,Background=new SolidColorBrush(Color.FromRgb(23,23,26)),
            CornerRadius=new CornerRadius(10),Margin=new Thickness(0,0,0,6),Padding=new Thickness(10,7,10,7),Tag="F9 sample FPS timing pipeline"});
    }

    void RenderSection()
    {
        if(section<4 || section==13)return;
        Rows.Children.Clear();
        SectionHint.Text=section==15?"F9 cycles the views in game. F10 opens live settings. Preview numbers are examples.":section==14?"Copy picture settings from VODKA or share a profile. Game files and saves stay separate.":Hints[section];
        switch(section)
        {
            case 4:
                PickRow("Output resolution","Includes ultrawide and 16:10 modes.",Profile.Catalog.First(o=>o.Key=="resolution").Values,prefs.Resolution,v=>{
                    int i=Array.IndexOf(Preferences.Sizes,v);
                    prefs=i<0?prefs.SetOption("output",v):prefs.SetOption("output","") with {Size=i};
                },"Restart");
                LaunchRow("ultimateEdition","Ultimate Edition","Select only if you own this edition.");
                LaunchRow("viceCityPack","Vice City Pack","Select only if you own this content.");
                LaunchRow("gameLanguage","Game language","Launcher text stays in English.","System|en-US|fr-FR|de-DE|it-IT|es-ES|es-MX|pt-BR|pt-PT|ru-RU|pl-PL|ko-KR|zh-CN|zh-TW");
                LaunchRow("skipIntro","Skip intro movies","Go straight to the game startup sequence.");
                LaunchRow("autoMinimize","Minimize on play","Restore BLACK-TEA when the session ends.");
                LaunchRow("ultrawide","Ultrawide","Use the built-in widescreen adjustments.");
                LaunchRow("vsync","VSync","Synchronize presentation with the display.");
                LaunchRow("weatherFix","Dynamic weather fix","Experimental weather transitions.");
                LaunchRow("rainFix","Rain fix","Restore free-roam rainfall. The F10 override takes precedence.");
                Picture(Video);break;
            case 5:
                if(gpu.IsRtx || gpu.NativeRadeon) {
                    LaunchRow("materialVrs","Variable Rate Shading (VRS)",
                        "Auto follows FPS priority. On pairs selected opaque surfaces at 2×1 after warmup. Off keeps full rate. Requires Tier 2. Restart to apply.",
                        "Auto|Off|On");
                    LaunchRow("noiseGuard","Noise reduction",
                        gpu.IsAmd ? "Smooth faint grain after FSR in linear HDR. Original keeps the FSR output. Restart to apply."
                                  : "Protect edges while filtering faint grain on DLSS or DLAA with RCAS. Original restores the rc.4 filter and jitter. Restart to apply.",
                        "Balanced|Strong|Original");
                }
                if(gpu.IsAmd)
                    PickRow("FSR edge control","Gentle limits FSR sharpening to 0.2 and adjusts eligible material mips at lower render scales. Manual uses your original settings.",
                        ["Gentle","Manual"],prefs.EdgeControl(gpu)?"Gentle":"Manual",v=>prefs=prefs.SetOption("fsrEdges",v=="Manual"?v:""),"Restart");
                Picture(Upscale);
                if(!gpu.IsRtx)break;
                LaunchRow("dlssPreset","DLSS model preset","Auto uses the default model.","Auto|M|L|K|J|E|D|C|B|A");
                LaunchRow("dlssInt8","DLSS INT8","Requires the optional INT8 package. Replaces the MFG plug-in.","Off|auto-precision|auto-performance|m-int8|m-perf|l-int8|l-perf");
                break;
            case 6:
                PickRow("Scene ray tracing","Reduced keeps scene lighting and disables distant light RT shadows and Ray Reconstruction. Replaces RC10 Off. Requires DXR 1.1.",
                    ["Hardware","Reduced"],prefs.ReducedRt?"Reduced":"Hardware",v=>prefs=prefs.SetOption("sceneRt",v=="Reduced"?v:""),"Restart");
                PickRow("Reflections","Choose a reflection mode for the next launch.",
                    ["Game","RAW","Enhanced"],prefs.ReflectionMode,v=>prefs=prefs.Reflection(v),"Restart");
                Picture(World);break;
            case 7:
                LaunchRow("dsInput","PlayStation input","Choose the input backend.","Auto|native|sdl");
                LaunchRow("dsTriggers","Adaptive triggers","Use supported DualSense triggers.","Auto|Off");
                LaunchRow("dsTriggerStrength","Trigger strength","Set trigger resistance.","Auto|strong|medium|weak|off");
                LaunchRow("dsLightbar","Light bar","Follow the game or use a fixed color.","Dynamic|off|blue|red|amber|magenta|white");
                LaunchRow("dsHaptics","USB haptics","Detailed vibration requires USB.","Auto|Off");break;
            case 8:
                var active=Profile.Read(prefs.KeysAt(Preferences.Home));
                ButtonRow("Defaults","Restore the original controls at next launch.","Reset controls",()=>{
                    if(!Confirm("Reset all keyboard and mouse controls?"))return;
                    Set(prefs with {Bindings=new(Profile.Keys)});
                });
                FileOption("bindings","Import keyboard layout","Bindings|*.ini");
                foreach(var (key,def) in Profile.Keys)
                {
                    var value=prefs.Bindings.GetValueOrDefault(key,active.GetValueOrDefault(key,def));
                    void Assign(string t)
                    {
                        if(t.Length is 0 or >128 || t.IndexOfAny([';','#','\r','\n','='])>=0)throw new IOException("Use a key name or none.");
                        if(key.Contains("Sensitivity") && (!double.TryParse(t,CultureInfo.InvariantCulture,out var num)||!double.IsFinite(num)||num<=0))throw new IOException("Use a positive decimal.");
                        prefs=prefs with { Bindings=new(prefs.Bindings){[key]=t} };
                    }
                    var items=key switch {"Prompts"=>"auto|keys|xbox|playstation","SprintMode"=>"tap|holda|click|hold","VehicleAutoCenter"=>"auto|off|on",_=>def is "0" or "1"?"1|0":""};
                    var label=System.Text.RegularExpressions.Regex.Replace(key,"(?<=[a-z])(?=[A-Z])"," ");
                    if(items!="")PickRow(label,"Default   /   "+def,items.Split('|'),value,Assign);
                    else EditRow(label,"Default   /   "+def,value,Assign);
                }
                break;
            case 14: TransferRows(); break;
            case 15:
                FramePreview();
                PickRow("F9   /   Startup view","F9 cycles FPS, timing, full stats and off. The number in large type is base FPS.",
                    ["Off","FPS only","Timing","Full"],prefs.Overlay?prefs.Pick("hudMode","Full"):"Off",v=>{
                        prefs=(v=="Off"?prefs:prefs.SetOption("hudMode",v=="Full"?"":v)) with {Overlay=v!="Off"};
                    });
                LaunchRow("hudCorner","F9   /   Screen corner","Choose where the frame display appears on the next launch.","Top left|Top right|Bottom left|Bottom right");
                Picture("panel_scale");
                LaunchRow("theme","In-game palette","The previews above show Black Tea. This selection also applies to F10.","Black Tea|ember|obsidian|zinc|ink|paper|chalk");
                LaunchRow("hidePipelineBanner","Hide compilation meter","Hide the in-game pipeline progress bar.");
                break;
            case 9:
                ButtonRow("F9   /   Frame display","Select the startup view, corner, size and in-game colors.","Open frame display",()=>ShowPage(15));
                LaunchRow("alias","Shared GPU memory","Reuse compatible render targets on cards up to 12 GB. Off can help diagnose artifacts.","Auto|On|Off");
                if((gpu.IsRtx || gpu.NativeRadeon) && gpu.MiB>=6000)
                    LaunchRow("objectUploads","Buffer uploads","Auto uses mapped VRAM when available and updates validated write ranges. Queued restores whole-buffer copies. Restart to apply.","Auto|Queued");
                LaunchRow("asyncCompute","Async compute",gpu.IsAmd?"Auto checks physical CPU cores. Recovery always disables overlap.":"Recovery always disables this queue.",gpu.IsAmd?"Auto|On|Off":"Auto|Off");
                LaunchRow("subrenderWorkers","Rendering threads","Let the core choose or set the worker count.","Auto|5|6|7|8");
                LaunchRow("lazyPipelines","Lazy compilation","Shorten startup at the risk of hitches or missing draws.");
                PickRow("Shader preparation","Fast translates shaders. Balanced also warms pipelines and reuses successful compute checks. Full rechecks all pipelines.",
                    ["fast","balanced","full"],prefs.PrepareMode,v=>prefs=prefs.Preparation(v));
                LaunchRow("theme","In-game palette","Colors used by F9 and F10.","Black Tea|ember|obsidian|zinc|ink|paper|chalk");
                LaunchRow("hidePipelineBanner","Hide compilation meter","Hide the in-game pipeline progress bar.");
                Number("mipBias","Texture mip bias","Negative values sharpen textures but may increase shimmer.",true);
                Number("streamBudget","Streaming budget","MB");
                Number("cardBudget","Video memory limit","MB");
                Number("keptMipsMb","Texture cache","MiB");
                Number("dstorageCacheGb","DirectStorage cache limit","GB");
                break;
            case 10:Picture(Profile.Catalog.Where(o=>o.Group=="Untested").Select(o=>o.Key).ToArray());break;
            case 11:
                var materialNames=gpu.IsAmd?new[]{"Auto","Full"}:Preferences.FixNames;
                PickRow("Material fix",gpu.IsAmd?"Auto uses the Radeon shader path. Full disables binding promotion.":
                    "Targeted protects known materials. Full can cause a large shader rebuild.",
                    materialNames,materialNames[gpu.IsAmd && prefs.Materials==2?0:prefs.Materials],
                    v=>prefs=prefs with {Materials=Array.IndexOf(materialNames,v)},"Restart");
                LaunchRow("mods","Native mods","Loads DLL and ASI code from both mods folders. Enable only for trusted files.");
                string mods=prefs.Pick("modsDir",Path.Combine(Preferences.Home,"mods"));
                ButtonRow("Local mods",mods,"Open mods folder",()=>Reveal(mods));
                FolderOption("modsDir","Custom mods directory",mods);
                FolderOption("dataDir","Storage parent for saves and settings",prefs.DataAt(Preferences.Home),true);
                FolderOption("cacheDir","Storage parent for local cache",prefs.CacheAt(Preferences.Home),true);
                FolderOption("shaderReplace","Shader replacements",Engine.Replacements(gpu));
                FileOption("larpExe","Matching BLACK-TEA core","Core|black-tea-core.exe");
                if(!gpu.IsAmd)FileOption("mfgUnlocker","MFG library (verified version)","MFG plug-in|*.dll");
                ButtonRow("Restore default paths","Existing files stay in place. Custom storage is disconnected.","Reset paths",()=>{
                    if(!Confirm("Return to the default local storage and mod paths?"))return;
                    var p=prefs;
                    foreach(var k in new[]{"larpExe","modsDir","mods","dataDir","cacheDir","shaderReplace","mfgUnlocker"})p=p.SetOption(k,"");
                    Set(p with {LastProfile=new()});RenderSection();
                });
                foreach(var folder in new[]{mods,Path.Combine(Engine.Bin,"mods")}.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
                    foreach(var file in Directory.GetFiles(folder).Where(IsMod))
                    {
                        bool off=file.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase);
                        ButtonRow(Path.GetFileName(file),folder,off?"Enable":"Disable",()=>{
                            CheckIdle();if(!Confirm((off?"Enable ":"Disable ")+Path.GetFileName(file)+"?"))return;
                            File.Move(file,off?file[..^9]:file+".disabled");RenderSection();
                        });
                    }
                break;
            case 12:
                ButtonRow("Local save backup","Export a verified, timestamped copy of your current slots.","Export saves",Export);
                ButtonRow("Graphics files","Check game files, runtime packages and D3D12 device features.","Verify installation",()=>Verify_Click(Verify,new RoutedEventArgs()));
                if(!gpu.IsAmd)ButtonRow("NVIDIA shader profile","Request the core's per-application shader heap setting. Changes the NVIDIA driver profile.","Apply profile",()=>RunTool("nvprofile"));
                PickRow("Graphics package","Choose a runtime to install into the BLACK-TEA application directory.",gpu.IsAmd?["D3D12","FSR","XeSS","SDL3"]:RuntimeIds,package,v=>package=v);
                ButtonRow("Install package","Downloads from the publisher. Existing files in this package may be replaced.","Install selected",()=>RunTool(package));
                ButtonRow("Runtime installer","Open the included PowerShell script folder. See README for package options.","Open scripts",()=>Reveal(Path.Combine(Engine.Bin,"scripts")));
                ButtonRow("Game preferences",Profile.SettingPath(prefs,Preferences.Home),"Open folder",()=>Reveal(Path.GetDirectoryName(Profile.SettingPath(prefs,Preferences.Home))!));
                ButtonRow("Shader cleanup","Review and clear old BLACK-TEA and VODKA cache entries.","Clear shaders",ManageCache);
                ButtonRow("Shader cache",prefs.CacheAt(Preferences.Home),"Open local cache",()=>Reveal(prefs.CacheAt(Preferences.Home)));
                ButtonRow("Log viewer","Filter errors, warnings and frame statistics in a local log.","Read a log",ViewLog);
                ButtonRow("Session archive","Logs can contain personal paths. Check them before sharing.","Open logs",()=>Logs_Click(this,new RoutedEventArgs()));
                ButtonRow("Save slots",prefs.SavePath,"Open saves",()=>Reveal(prefs.SavePath));
                var parent=Path.GetDirectoryName(prefs.SavePath)!;
                if(Directory.Exists(parent))
                    foreach(var path in Directory.GetDirectories(parent,"backup-*").OrderDescending())
                    {
                        string id=Path.GetFileName(path);
                        ButtonRow("Save backup",id,"Restore",()=>_=Import(true,path));
                    }
                var logs=Path.Combine(Preferences.Home,"logs");
                if(Directory.Exists(logs))
                    foreach(string path in Directory.GetFiles(logs,"*.log").OrderDescending().Take(40))
                        ButtonRow(Path.GetFileName(path),$"{new FileInfo(path).Length/1024:N0} KB","Inspect",()=>{ShowPage(3);_=LoadReviewAsync(path);});
                break;
        }
        Filter_Changed(null!,null!);
    }
    async void ViewLog()
    {
        try
        {
            var choose=new OpenFileDialog{Title="Read a session log",Filter="Session logs|*.log;*.txt",InitialDirectory=Path.Combine(Preferences.Home,"logs")};
            if(choose.ShowDialog(this)!=true)return;
            var path=choose.FileName;
            var tail=await Task.Run(()=>{
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                if(input.Length>4*1024*1024)input.Seek(-4*1024*1024,SeekOrigin.End);
                using var reader=new StreamReader(input);
                return reader.ReadToEnd().Split('\n');
            });
            if(!IsVisible)return;
            var panel=new DockPanel{Margin=new Thickness(16)};
            var search=new TextBox{Height=38,ToolTip="Filter by text",Margin=new Thickness(0,0,0,10)};
            DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);
            var modes=new ComboBox{ItemsSource=new[]{"All entries","Warnings and errors","Frame timing","Shader cache"},SelectedIndex=0,Height=34,Style=(Style)FindResource("Picker"),Margin=new Thickness(0,0,0,10)};
            DockPanel.SetDock(modes,Dock.Top);panel.Children.Add(modes);
            var body=new TextBox{IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=13,TextWrapping=TextWrapping.NoWrap,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top};
            panel.Children.Add(body);
            void FilterTail()
            {
                string[] terms=modes.SelectedIndex switch {1=>["error","warn","fail"],2=>["fps,","hitch:","gpu_pass_us"],3=>["shader","pipeline","pso"],_=>[]};
                body.Text=string.Join("\n",tail.Where(l=>l.Contains(search.Text,StringComparison.OrdinalIgnoreCase) && (terms.Length==0 || terms.Any(t=>l.Contains(t,StringComparison.OrdinalIgnoreCase)))).TakeLast(1000));
                body.ScrollToEnd();
            }
            search.TextChanged+=(_,_)=>FilterTail();modes.SelectionChanged+=(_,_)=>FilterTail();FilterTail();
            new Window{Owner=this,Title="BLACK-TEA  /  "+Path.GetFileName(path)+"  /  Last 1,000 matches in 4 MiB",Background=Background,
                Content=panel,Width=Math.Min(970,ActualWidth),Height=Math.Min(640,ActualHeight),WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
        }catch(Exception e){ShowError(e);}
    }

    string package="D3D12";
    static readonly string[] RuntimeIds=["D3D12","DLSS","DLSSRR","DLSSLATEWARP","DLSSINT8","Streamline","MFG","FSR","XeSS","SDL3"];
    async void RunTool(string tool)
    {
        if(tool!="nvprofile"){
            try {
                CheckIdle();Block(true);
                if(!RuntimeIds.Contains(tool))throw new IOException("Unknown graphics package.");
                await InstallPackages([tool]);
            } catch(Exception error){ShowError(error);}
            finally{Block(false);}
            return;
        }
        if(!Confirm("Apply the NVIDIA shader heap setting for BLACK-TEA? This changes the driver profile."))return;
        Block(true);
        try {
            CheckIdle();
            var info=new ProcessStartInfo(Engine.Core,"nvprofile"){WorkingDirectory=Engine.Bin,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            Status.Text="Applying driver profile…";
            using var process=Process.Start(info)!;
            var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var folder=Path.Combine(Preferences.Home,"logs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,$"{DateTime.Now:yyyyMMdd-HHmmss}-setup-{tool}.log"),await output+"\n"+await errors);
            if(process.ExitCode!=0)throw new IOException(process.ExitCode==2?"The driver requires administrator access. The profile was not applied.":"Setup failed. See Logs for the details.");
            Status.Text="Driver profile applied.";
        }
        catch(Exception ex){ShowError(ex);}
        finally{Block(false);}
    }
    static bool IsMod(string file)=>System.Text.RegularExpressions.Regex.IsMatch(file,@"\.(dll|asi)(\.disabled)?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    void Filter_Changed(object sender,TextChangedEventArgs e)
    {
        if(Rows==null)return;
        string search=Filter.Text.Trim();
        SearchHint.Visibility=search==""?Visibility.Visible:Visibility.Collapsed;
        foreach(FrameworkElement row in Rows.Children)
            row.Visibility=(row.Tag?.ToString()??"").Contains(search,StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        StudioScroll.ScrollToHome();
    }
}
