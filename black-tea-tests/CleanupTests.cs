// BLACK-TEA | GPL-3.0-or-later
using BlackTea;
using System.IO;
using System.Text;

internal static class CleanupTests
{
    public static void Run(string tmp, Action<bool,string> check)
    {
        Verify(Path.Combine(tmp,"synthetic-cache"),check);
        Verify(Path.Combine(tmp,"synthetic-cache-long",new string('x',124)),check);
    }

    static void Verify(string path, Action<bool,string> check)
    {
        string Write(string relative, char name, bool shader, bool old=true, string? content=null)
        {
            var dir=Directory.CreateDirectory(Path.Combine(path,relative,"0a"));
            var target=Path.Combine(dir.FullName,new string(name,shader?62:30));
            File.WriteAllBytes(target,Encoding.ASCII.GetBytes(content??(shader?"VSH5":"VICBLOB1")+new string('x',18)));
            if(old)File.SetLastWriteTimeUtc(target,DateTime.UtcNow.AddDays(-10));
            return target;
        }
        var a=Write("shaders",'a',true);
        var b=Write("pipelines/blobs",'b',false);
        var recent=Write("shaders",'c',true,false);
        var invalid=Write("shaders",'d',true,content:"not a shader entry");
        var locked=Write("shaders",'e',true);
        var changed=Write("shaders",'f',true);
        var other=Write("data/saves",'a',true);
        var unrelated=Write("pipelines/blobs-backup",'a',false);
        var storage=Write("dstorage",'a',true);
        var windows=Write("pipelines/blobs-windows-v1-"+new string('c',64)+"-00200000001006b2-plain",'1',false);
        var recording=Path.Combine(path,"pipelines","created-shaders.bin");
        File.WriteAllText(recording,"keep");
        var source=new ShaderCleanup.Location("TEST",path);
        var scan=ShaderCleanup.Scan(source,default);
        check(scan.Files.Count==7 && scan.Unreadable==0,"scan only hashed shader and PSO buckets");
        var cutoff=DateTime.UtcNow.AddDays(-7);
        check(ShaderCleanup.Remove(scan.Files,cutoff,default,()=>true).Stopped && File.Exists(a),"stop cleanup during play");
        check(ShaderCleanup.Remove(scan.Files,cutoff,new CancellationToken(true),()=>false).Stopped && File.Exists(a),"cancel before deletion");
        File.AppendAllText(changed,"modified");
        using(var held=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var result=ShaderCleanup.Remove(scan.Files,cutoff,default,()=>false);
            check(result is { Removed:3, Skipped:4, Stopped:false } && !File.Exists(a) && !File.Exists(b) && !File.Exists(windows),"remove only verified old entries from fixture");
        }
        check(new[]{recent,invalid,locked,changed,other,unrelated,storage,recording}.All(File.Exists),"preserve recent, unknown, locked, changed, save and recording data");
        check(ShaderCleanup.Remove(scan.Files,DateTime.UtcNow,default,()=>false).Removed==2 && !File.Exists(recent) && File.Exists(invalid),"all ages still requires valid headers and unchanged metadata");
    }
}
