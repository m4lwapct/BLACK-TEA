// BLACK-TEA | GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

static class Remove {
    [STAThread] static int Main(string[] args) {
        try {
            string self=Application.ExecutablePath;
            bool finish=args.Length==3 && args[0]=="--finish";
            string folder=finish?args[2]:Path.GetDirectoryName(self);
            if(!String.Equals(Path.GetFileName(folder),Product.Id,StringComparison.OrdinalIgnoreCase))return 5;
            Product.ChooseRoot(folder);
            string original=Product.Resolve(Product.Root,Product.RemoveExe);
            if(finish) {
                int pid;
                if(!int.TryParse(args[1],out pid)||Path.GetDirectoryName(self)!=Path.GetTempPath().TrimEnd('\\'))return 2;
                try {using(var parent=Process.GetProcessById(pid))if(!parent.WaitForExit(10000))return 3;}
                catch(ArgumentException){}
                using(var input=File.OpenRead(self))
                    if(!Product.Matches(original,Product.Hash(input)))return 4;
                File.Delete(original);
                if(!Directory.EnumerateFileSystemEntries(Product.Root).Any())Directory.Delete(Product.Root);
                return 0;
            }
            if(!String.Equals(original,self,StringComparison.OrdinalIgnoreCase))return 5;
#if !FIXTURE
            if(MessageBox.Show("Remove BLACK-TEA from this PC?\n\nYour saves, backups, settings, shader cache and VODKA files will stay in place.",
                "Uninstall BLACK-TEA",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 0;
#endif
            using(var gate=new System.Threading.Mutex(false,@"Local\BlackTeaSetupLock")) {
                if(!gate.WaitOne(0))throw new IOException("Setup is already running.");
                try {
                    string temp=Path.Combine(Path.GetTempPath(),"BlackTeaRemove-"+Guid.NewGuid().ToString("N")+".exe");
                    File.Copy(self,temp);
                    Product.RemoveFiles();
                    Process.Start(new ProcessStartInfo(temp,"--finish "+Process.GetCurrentProcess().Id+" \""+Product.Root+"\""){UseShellExecute=false,WorkingDirectory=Path.GetTempPath()});
                } finally { gate.ReleaseMutex(); }
            }
            return 0;
        }catch(Exception e) {
#if FIXTURE
            File.WriteAllText(Path.Combine(Path.GetTempPath(),"remove-test-error.txt"),e.ToString());
#else
            MessageBox.Show(e.Message,"BLACK-TEA could not finish removal",MessageBoxButtons.OK,MessageBoxIcon.Error);
#endif
            return 1;
        }
    }
}