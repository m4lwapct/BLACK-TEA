// BLACK-TEA | GPL-3.0-or-later
using BlackTea;
using System.IO;

internal static class SetupChecks
{
    internal static void Run(string tmp,Action<bool,string> check)
    {
        var ampere=new Gpu("NVIDIA GeForce RTX 3060",12288);
        var radeon=new Gpu("AMD Radeon RX 6700 XT",12288);
        var p=new Preferences("","","",0,1,1);
        var setup=RuntimePackages.Select(p,ampere,true).ToArray();
        check(setup.SequenceEqual(new[]{"D3D12","DLSS","Streamline"}),"first install avoids optional plugins");
        check(RuntimePackages.Select(p.ForDevice(radeon),radeon,true).SequenceEqual(new[]{"D3D12","FSR"}),"Radeon setup");
        check(RuntimePackages.Select(p,ampere,false,true).SequenceEqual(new[]{"D3D12"}),"translation needs only Direct3D");
        check(RuntimePackages.Catalog.Count==10 && RuntimePackages.Catalog.Values.All(v=>v.Files.Length>0 &&
            v.Url.StartsWith("https://") && v.Files.All(f=>f.Hash.Length==64 && !f.Name.Contains("..") &&
            !Path.IsPathRooted(f.Name))),"runtime manifest");
        check(p.PrepareMode=="fast" && p.Preparation("balanced").PrepareMode=="balanced" &&
            p.Preparation("full").PrepareMode=="full","three preparation paths");
        var low=Profile.WithValue((p with {FG=2,Mfg=true,NoTearing=true}).SetOption("vsync","On"),"frame_warp","on").Responsive();
        var values=Profile.Values(low,ampere);
        check(values["frame_generation"]=="off" && values["reflex"]=="boost" && values["frame_warp"]=="off" &&
            !low.On("vsync") && !low.NoTearing && low.Resolution==p.Resolution,"RTX 30 input profile");
        var enhanced=p.Reflection("RAW").Reflection("Enhanced");
        var enhancedEnv=Engine.StartInfo(enhanced,ampere,false,tmp).Environment;
        foreach(var mode in new[]{"Enhanced","Game","RAW"}) {
            var active=enhanced.Reflection(mode).Focus(0);
            check(active.ReflectionMode==mode && Engine.Header(active,ampere).Contains(" | "+mode+" reflections") &&
                Engine.StartInfo(active,ampere,false,tmp).Environment.ContainsKey("BLACK_TEA_REFLECTIONS")== (mode!="Game") &&
                Engine.StartInfo(active,ampere,false,tmp).Environment.ContainsKey("LARP_TITLE_DENOISERS")== (mode=="RAW"),
                "FPS applies "+mode+" reflections");
        }
        check(enhancedEnv["BLACK_TEA_REFLECTIONS"]=="enhanced" && !enhancedEnv.ContainsKey("LARP_TITLE_DENOISERS") &&
            !Engine.StartInfo(enhanced.Reflection("Game"),ampere,false,tmp).Environment.ContainsKey("BLACK_TEA_REFLECTIONS"),
            "enhanced reflections retain filtering and revert");
        var dir=Directory.CreateDirectory(Path.Combine(tmp,"runtime-checks")).FullName;
        var sub=Directory.CreateDirectory(Path.Combine(dir,"dlss")).FullName;
        var dll=Path.Combine(sub,"nvngx_dlss.dll");
        File.WriteAllText(dll,"original");
        check(Engine.RuntimeRoot(sub)==dir && !RuntimeTrust.Compatible(dll,@"dlss\nvngx_dlss.dll"),"subfolder resolution and invalid DLL rejection");
        try {
            RuntimePackages.Install("DLSS",dir,new Progress<string>(),default,(_,target,_)=>File.WriteAllTextAsync(target,"bad download")).GetAwaiter().GetResult();
            throw new Exception("accepted modified download");
        } catch(InvalidDataException) {check(File.ReadAllText(dll)=="original","failed download preserves runtime");}
        check(RuntimeSearch.Find([dir],["DLSS"],default).Count==0,"system scan rejects corrupt local DLL");
        var fixture=RuntimePackages.Catalog["DLSS"];
        try {
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dll)));
            RuntimePackages.Catalog["DLSS"]=fixture with {Files=[fixture.Files[0] with {Hash=hash}]};
            var matches=RuntimeSearch.Find([dir,dir],["DLSS"],default);
            var target=Path.Combine(tmp,"copy");
            check(matches.Count==1,"scan finds a single valid nested runtime");
            RuntimeSearch.Import(matches,target,default);
            check(File.ReadAllText(Path.Combine(target,"dlss","nvngx_dlss.dll"))=="original","local import with verified bytes");
            File.WriteAllText(dll,"altered");
            try {
                RuntimeSearch.Import(matches,target,default);
                throw new Exception("modified local DLL accepted");
            } catch(InvalidDataException) {
                check(File.ReadAllText(Path.Combine(target,"dlss","nvngx_dlss.dll"))=="original","changed DLL rejected before commit");
            }
            File.WriteAllText(dll,"original");
        } finally {RuntimePackages.Catalog["DLSS"]=fixture;}
        var good=Path.Combine(dir,"new");
        File.WriteAllText(good,"replacement");
        try {
            RuntimePackages.Commit([(good,dll),(Path.Combine(dir,"missing"),Path.Combine(dir,"two"))]);
            throw new Exception("committed incomplete package");
        } catch(IOException) {check(File.ReadAllText(dll)=="original","partial runtime transaction rolled back");}
        if(Environment.GetEnvironmentVariable("TEA_CHECK_RUNTIME") is string local) {
            var nvidia=Path.Combine(local,"dlss","nvngx_dlss.dll");
            check(RuntimeTrust.Signed(nvidia,"NVIDIA Corporation") && !RuntimeTrust.Signed(nvidia,"Intel Corporation"),"publisher identity");
            check(Engine.Accept(nvidia,@"dlss\nvngx_dlss.dll",new string('A',64)) &&
                !Engine.Accept(nvidia,Engine.RrFile,new string('A',64)) && !Engine.Accept(nvidia,Engine.MfgFile,new string('A',64)),
                "signed alternate accepted only for matching runtime");
            check(RuntimePackages.Missing(p with {Runtime=local},ampere,true).Length==0,"recognized existing runtime directory");
            RuntimePackages.Install("DLSSRR",dir,new Progress<string>(),default,(_,target,_)=>{
                File.Copy(Path.Combine(local,Engine.RrFile),target);return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            check(Engine.Valid(Path.Combine(dir,Engine.RrFile),RuntimePackages.Catalog["DLSSRR"].Files[0].Hash),
                "signed local fixture through the installer");
            using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            try {
                RuntimePackages.Install("Streamline",dir,new Progress<string>(),cancel.Token).GetAwaiter().GetResult();
                throw new Exception("ignored cancellation");
            } catch(OperationCanceledException) {check(true,"cancel before download");}
        }
    }
}
