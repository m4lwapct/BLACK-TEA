// BLACK-TEA | GPL-3.0-or-later
#if FIXTURE
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using System.Threading;
static class Fixture {
    static void Check(bool ok,string name) {
        if(!ok)throw new Exception(name);
        File.AppendAllText("results.txt","OK "+name+Environment.NewLine);
    }
    static void Preview(Wizard wizard,string file) {
        wizard.Measure(new Size(724,900));
        wizard.Arrange(new Rect(wizard.DesiredSize));wizard.UpdateLayout();
        var panel=(FrameworkElement)wizard.Content;
        panel.Measure(new Size(724,900));panel.Arrange(new Rect(panel.DesiredSize));panel.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        using(var stream=File.Create(file))encoder.Save(stream);
    }
    static void Quiet(int n,string s){}
    internal static int Run(string[] args) {
        var dir=AppDomain.CurrentDomain.BaseDirectory;
        Directory.SetCurrentDirectory(dir);
        string root=Product.Sandbox;
        if(!String.Equals(Path.GetDirectoryName(Path.GetFullPath(root)),dir.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)||Directory.Exists(root))
            throw new Exception("Choose a fresh child fixture path.");
        File.WriteAllText("results.txt","");
        if(args.Length==1 && args[0]=="--network") {
            string files=Path.Combine(root,"graphics");
            Directory.CreateDirectory(files);
            Install.Graphics(files,new[]{"D3D12"},Quiet);
            Check(Install.Runtime.Where(x=>x.Key.StartsWith("D3D12")).All(x=>Product.Matches(Product.Resolve(files,x.Key),x.Value)),"D3D12 verified download");
            return 0;
        }
        if(args.Length==1) {
            var vc=Path.GetFullPath(args[0]);
            using(var input=File.OpenRead(vc))Install.VerifyMicrosoft(input,vc,dir,false);
            Check(true,"Microsoft VC digest and signature matched");
            try {using(var input=new MemoryStream(new byte[64]))Install.VerifyMicrosoft(input,vc,dir,false);throw new Exception("accepted tampered file");}
            catch(IOException){Check(true,"invalid Microsoft payload refused");}
        }
        var app=new Application();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var wizard=new Wizard();
        var probe=wizard.Probe();
        while(!probe.IsCompleted)Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));
        probe.GetAwaiter().GetResult();
        Preview(wizard,"ready.png");
        wizard.Update(73,"Installing   80 / 205");
        Preview(wizard,"progress.png");
        string user=Path.Combine(root,"BLACK-TEA","data","save.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(user));File.WriteAllText(user,"progress");
        var parent=Path.Combine(root,"Test Library");
        Product.ChooseRoot(parent);
        var old=Product.Root;
        Product.ChooseRoot(old);
        Check(Product.Root==Path.Combine(parent,Product.Id) && Install.Uninstaller==Path.Combine(old,Product.RemoveExe),"custom path with spaces and no nested folder");
        Directory.CreateDirectory(old);
        string extra=Path.Combine(old,"user-mod.txt");
        File.WriteAllText(extra,"keep");
        try {Install.Deploy(true,false,new string[0],Quiet);throw new Exception("foreign folder not blocked");}
        catch(IOException){Check(File.ReadAllText(extra)=="keep","foreign folder protected");}
        File.Delete(extra);
        var note=Install.Deploy(true,false,new string[0],Quiet);
        Check(note==null,"shortcuts created: "+note);
        Check(File.Exists(Product.Start)&&File.Exists(Product.Desktop),"desktop and Start menu");
        var manifest=Product.Manifest("release");
        Check(manifest.Count==387&&manifest.All(x=>Product.Matches(Product.Resolve(old,x.Key),x.Value)),"387 installed files verified");
        Check(Product.Matches(Install.Uninstaller,Build.RemoveHash),"uninstaller verified");
        File.WriteAllText(extra,"keep");
        File.WriteAllText(Product.Target,"older launcher");
        File.WriteAllText(Path.Combine(old,"README.md"),"older readme");
        bool fault=false;
        try { Install.Deploy(false,false,new string[0],(n,t)=>{if(n>=85)throw new IOException("injected");});}
        catch(IOException e){fault=e.Message=="injected";}
        Check(fault && File.ReadAllText(Product.Target)=="older launcher","rollback after simulated write failure");
        note=Install.Deploy(false,false,new string[0],Quiet);
        Check(note==null&&manifest.All(x=>Product.Matches(Product.Resolve(old,x.Key),x.Value)),"upgrade and repair");
        Check(!File.Exists(Product.Desktop)&&File.Exists(Product.Start),"shortcut preference");
        File.WriteAllText(Path.Combine(old,"README.md"),"keep edited file");
        using(var process=Process.Start(new ProcessStartInfo(Install.Uninstaller){UseShellExecute=false})) {
            Check(process.WaitForExit(15000)&&process.ExitCode==0,"uninstall returned success");
        }
        for(int i=0;i<60&&File.Exists(Install.Uninstaller);i++)Thread.Sleep(100);
        Check(!File.Exists(Install.Uninstaller)&&!File.Exists(Product.Target)&&!File.Exists(Product.Start)&&!File.Exists(Path.Combine(root,"registration.txt")),"uninstall removed app and shortcuts");
        Check(File.ReadAllText(user)=="progress"&&File.ReadAllText(extra)=="keep"&&File.ReadAllText(Path.Combine(old,"README.md"))=="keep edited file","user files and saves preserved");
        Check(Directory.GetFiles(old,"*",SearchOption.AllDirectories).Length==2,"no other managed files left");
        app.Shutdown();
        return 0;
    }
}
#endif