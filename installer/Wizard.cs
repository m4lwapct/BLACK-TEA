// BLACK-TEA | GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;

class Wizard : Window {
    static SolidColorBrush Paint(string hex) {return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);}
    static readonly Brush Red=Paint("#F23846"), Soft=Paint("#C2B9BA"), Ink=Paint("#101013");
    readonly TextBlock gpu=Label("Checking graphics adapter...",13,Brushes.White);
    readonly TextBlock line=Label("",13,Soft),status=Label("",13,Soft),caption=Label("CHECKING THIS PC",11,Red);
    readonly CheckBox desktop=Option("Create a desktop shortcut",true);
    readonly CheckBox microsoft=Option("",true);
    readonly CheckBox graphics=Option("",true);
    readonly Button browse=Button("Browse...",false),main=Button("Install",true),cancel=Button("Cancel",false);
    readonly StackPanel options=new StackPanel();
    readonly Border fill=new Border{Background=Red,HorizontalAlignment=HorizontalAlignment.Left,Width=0,CornerRadius=new CornerRadius(3)};
    string[] missing=new string[0];
    bool busy,done;
    static TextBlock Label(string text,double size,Brush color) {
        return new TextBlock{Text=text,Foreground=color,FontSize=size,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    }
    static CheckBox Option(string text,bool tick) {
        return new CheckBox{Content=text,IsChecked=tick,Foreground=Brushes.WhiteSmoke,FontSize=14,Padding=new Thickness(7,0,0,0),
            VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,5,0,5)};
    }
    static Button Button(string text,bool accent) {
        var b=new Button{Content=text,Width=accent?166:104,Height=41,FontSize=14,FontWeight=FontWeights.SemiBold,
            Background=accent?Paint("#CD1F32"):Paint("#28262A"),Foreground=Brushes.White,Margin=new Thickness(10,0,0,0),
            Cursor=System.Windows.Input.Cursors.Hand};
        b.Template=(ControlTemplate)XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>"+
            "<Border Name='bg' CornerRadius='7' Background='{TemplateBinding Background}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>"+
            "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Background' Value='"+(accent?"#EC2B40":"#3D393E")+"'/></Trigger>"+
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='bg' Property='Opacity' Value='0.5'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
        return b;
    }
    static BitmapImage Bitmap(string key) {
        var b=new BitmapImage();
        using(var stream=Product.Resource(key)){b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.StreamSource=stream;b.EndInit();b.Freeze();}
        return b;
    }
    internal Wizard() {
        Title="BLACK-TEA Setup";Icon=Bitmap("icon");Background=Ink;FontFamily=new FontFamily("Segoe UI");
        WindowStartupLocation=WindowStartupLocation.CenterScreen;ResizeMode=ResizeMode.CanMinimize;
        SizeToContent=SizeToContent.WidthAndHeight;
        var page=new StackPanel{Width=724,Background=Ink};
        Content=new Viewbox {Child=page,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
            MaxHeight=Math.Max(360,SystemParameters.WorkArea.Height-60),MaxWidth=Math.Max(400,SystemParameters.WorkArea.Width-24)};
        var top=new Grid{Height=157,Background=Brushes.Black,ClipToBounds=true};
        top.Children.Add(new Image{Source=Bitmap("art"),HorizontalAlignment=HorizontalAlignment.Left,Width=406,Stretch=Stretch.UniformToFill});
        var brand=new StackPanel{Margin=new Thickness(385,0,15,0),VerticalAlignment=VerticalAlignment.Center};
        var header=Label("BLACK-",36,Brushes.White);header.FontWeight=FontWeights.Black;
        header.Inlines.Add(new System.Windows.Documents.Run("TEA"){Foreground=Red});
        brand.Children.Add(header);
        var sub=Label("WINDOWS  x64     /     "+Build.Version.ToUpperInvariant(),12,Paint("#FF9A99"));
        sub.FontWeight=FontWeights.SemiBold;brand.Children.Add(sub);top.Children.Add(brand);page.Children.Add(top);
        var body=new StackPanel{Margin=new Thickness(30,22,30,22)};page.Children.Add(body);
        var title=Label(Install.Existing?"Update or repair BLACK-TEA":"Install BLACK-TEA",24,Brushes.White);
        title.FontWeight=FontWeights.SemiBold;body.Children.Add(title);
        var destination=new DockPanel{Margin=new Thickness(0,5,0,13)};
        var location=Label(Product.Root,13,Soft);
        location.ToolTip=Product.Root;
        browse.Height=32;
        browse.IsEnabled=false;
        if(Install.Existing) {
            browse.Visibility=Visibility.Collapsed;
            location.Text+="  (uninstall first to move)";
        }
        DockPanel.SetDock(browse,Dock.Right);
        destination.Children.Add(browse);destination.Children.Add(location);body.Children.Add(destination);
        browse.Click+=async delegate {
            if(busy||done)return;
            using(var picker=new System.Windows.Forms.FolderBrowserDialog()){
                picker.Description="Choose a destination. Setup creates a BLACK-TEA folder inside it.";
                picker.SelectedPath=Path.GetDirectoryName(Product.Root);
                if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                try {
                    Product.ChooseRoot(picker.SelectedPath);
                    location.Text=Product.Root;location.ToolTip=Product.Root;
                    title.Text=Install.Existing?"Update or repair BLACK-TEA":"Install BLACK-TEA";
                    await Probe();
                }catch(Exception e){status.Text=e.Message;}
            }
        };
        var info=new StackPanel{Margin=new Thickness(15,11,15,11)};info.Children.Add(gpu);
        line.Margin=new Thickness(0,4,0,0);info.Children.Add(line);
        body.Children.Add(new Border{Child=info,Background=Paint("#201A1E"),CornerRadius=new CornerRadius(8)});
        options.Margin=new Thickness(0,12,0,9);
        options.Children.Add(desktop);options.Children.Add(microsoft);options.Children.Add(graphics);
        body.Children.Add(options);
        body.Children.Add(Label("Start menu shortcut included. Saves, settings and caches stay in your profile.",13,Soft));
        var track=new Border{Height=6,Background=Paint("#383135"),CornerRadius=new CornerRadius(3),Child=fill,Margin=new Thickness(0,19,0,17)};
        body.Children.Add(track);
        var foot=new DockPanel();
        main.IsEnabled=false;main.Click+=Click;cancel.Click+=delegate {Close();};
        DockPanel.SetDock(main,Dock.Right);DockPanel.SetDock(cancel,Dock.Right);
        foot.Children.Add(main);foot.Children.Add(cancel);
        var note=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        caption.FontWeight=FontWeights.Bold;note.Children.Add(caption);status.Margin=new Thickness(0,3,0,0);note.Children.Add(status);
        foot.Children.Add(note);body.Children.Add(foot);
        Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
        Loaded+=async delegate{await Probe();};
    }
    internal async Task Probe() {
        browse.IsEnabled=main.IsEnabled=false;
        graphics.Visibility=Visibility.Visible;
        try {
            string adapter=await Task.Run(()=>Install.Gpu());
            gpu.Text=adapter;
            bool vodka=File.Exists(Install.VodkaConfig);
            line.Text=vodka?"VODKA detected. Open Saves & cache to import your progress.":"After setup, choose Game folder and Install missing. No previous runtime folder is needed.";
            var needs=new System.Collections.Generic.List<string>();
            if(!Install.HasDesktop)needs.Add(".NET 8 Desktop");
            if(!Install.HasVC)needs.Add("Visual C++ x64");
            if(needs.Count==0){microsoft.Visibility=Visibility.Collapsed;gpu.Text+="   /   Microsoft runtimes ready";}
            else microsoft.Content="Install "+String.Join(" and ",needs)+" from Microsoft (may ask for admin)";
            missing=await Task.Run(()=>Install.Missing(adapter));
#if FIXTURE
            gpu.Text="NVIDIA RTX   /   Microsoft runtimes ready";
            line.Text="VODKA detected. Open Saves & cache to import your progress.";
            missing=new[]{"D3D12","DLSS","Streamline"};
#endif
            if(missing.Length==0){graphics.Visibility=Visibility.Collapsed;gpu.Text+="   /   Graphics files found";}
            else graphics.Content="Download missing graphics files from publishers: "+String.Join(", ",missing);
            caption.Text="READY";status.Text="For this Windows account only.";
            main.Content=Install.Existing?"Update / repair":"Install";main.IsEnabled=true;
        }catch(Exception e){caption.Text="CHECK FAILED";status.Text=e.Message;}
        finally {browse.IsEnabled=true;}
    }
    internal void Update(int pct,string text) {
        fill.Width=664*Math.Min(100,pct)/100.0;
        caption.Text="INSTALLING     "+pct+"%";status.Text=text;
    }
    async void Click(object sender,RoutedEventArgs args) {
        if(busy)return;
        if(done){
            try {Process.Start(new ProcessStartInfo(Product.Target){WorkingDirectory=Product.Root,UseShellExecute=true});Close();}
            catch(Exception e){status.Text=e.Message;}
            return;
        }
        try {
            bool desk=desktop.IsChecked==true,ms=microsoft.IsChecked==true;
            var packages=graphics.IsChecked==true?missing:new string[0];
            busy=true;browse.IsEnabled=main.IsEnabled=cancel.IsEnabled=options.IsEnabled=false;
            var progress=new Progress<Tuple<int,string>>(p=>Update(p.Item1,p.Item2));
            IProgress<Tuple<int,string>> reporter=progress;
            string note=await Task.Run(()=>Install.Deploy(desk,ms,packages,(n,s)=>reporter.Report(Tuple.Create(n,s))));
            done=true;Update(100,"");caption.Text="INSTALLED";options.Visibility=Visibility.Collapsed;
            bool ready=Install.HasDesktop&&Install.HasVC;
            cancel.Content="Close";main.Content="Open launcher";
            status.Text=note??(!ready?"Install the missing Microsoft runtimes before playing.":
                packages.Length!=missing.Length?"Open the launcher and choose Install missing or Use local runtimes.":"Your launcher is ready.");
            main.IsEnabled=ready;
        }catch(Exception e){caption.Text="SETUP PAUSED";status.Text=e.Message;main.Content="Retry";main.IsEnabled=options.IsEnabled=true;}
        finally {busy=false;browse.IsEnabled=!done;cancel.IsEnabled=true;}
    }
    [STAThread] static int Main(string[] args) {
        try {
#if FIXTURE
            return Fixture.Run(args);
#else
            if(args.Length==1 && args[0]=="--verify") {
                string dir=Path.Combine(Path.GetTempPath(),"TeaCheck-"+Guid.NewGuid().ToString("N"));
                try {Directory.CreateDirectory(dir);Install.Extract(dir,(i,t)=>{});return 0;}
                catch {return 1;}
                finally {if(Directory.Exists(dir)) Install.ClearStage(dir);}
            }
            using(var mutex=new Mutex(false,@"Local\BlackTeaSetupLock")) {
                if(!mutex.WaitOne(0))throw new IOException("BLACK-TEA Setup is already open.");
                try {return new Application().Run(new Wizard());}
                finally {mutex.ReleaseMutex();}
            }
#endif
        } catch(Exception e){
#if FIXTURE
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture-error.txt"),e.ToString());
#else
            MessageBox.Show(e.Message,"BLACK-TEA Setup",MessageBoxButton.OK,MessageBoxImage.Error);
#endif
            return 1;
        }
    }
}