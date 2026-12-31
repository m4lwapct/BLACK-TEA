// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Text;

namespace BlackTea;

// Local summaries are generated only on a GPU failure after both output
// streams have drained. Never interpret a path supplied by a log line.
internal static class GpuCrashReport
{
    internal static bool DeviceExit(int code) => unchecked((uint)code) is
        0x887A0005 or 0x887A0006 or 0x887A0007 or 0x887A0020;

    static readonly string[] Device = [
        "host device: selected hardware adapter", "BLACK-TEA Radeon DXR guard",
        "device-removed data (DRED)", "Series S native mode unavailable",
        "recording threads:", "XeSS frame generation: its swap chain presents",
        "FSR: the title's upscaler context made", "FSR edge control active",
        "horizontal material shading active", "material shading capability"
    ];
    static readonly string[] Events = [
        "AMD DXR prepare submission=", "DXR skipped shader=", "host ray tracing:",
        "indirect execution: dropped", "frame interval exceeded threshold",
        "BLACK-TEA reset retired", "device instance has been suspended",
        "frame preparation: mean", "card memory summary", "XeSS frame generation:",
        "draws/frame", "feature made render=", "first frame evaluated input=",
        "upscaler: the settings' choice taken", "unordered buffer view:"
    ];
    static bool ContainsAny(string line, string[] terms)
    {
        foreach(string term in terms)if(line.Contains(term,StringComparison.Ordinal))return true;
        return false;
    }

    internal static bool TrySave(string source,int code)
    {
        try {
            var setup=new List<string>();
            var recent=new Queue<string>();
            var fault=new List<string>();
            string? evidence=null, counters=null, reason=null;
            using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(input,Encoding.UTF8,true);
            while(reader.ReadLine() is string line) {
                // Omit paths, file selections and unrelated process output.
                if(line.Contains(@":\") || line.Contains(":/") || line.Contains(@"\\"))continue;
                bool report=line.Contains("BLACK-TEA DRED;");
                // Other threads may log dozens of failed allocations first.
                // Reserve separate slots for the one-shot removal evidence.
                if(report) {
                    evidence??=Trim(line,131072);
                } else if(line.Contains("BLACK-TEA GPU fault frame=")) {
                    counters??=Trim(line,1536);
                } else if(line.Contains("0x887A0006",StringComparison.OrdinalIgnoreCase) ||
                          line.Contains("DXGI_ERROR_DEVICE_HUNG",StringComparison.OrdinalIgnoreCase)) {
                    reason??=Trim(line,1536);
                } else if(SessionReview.IsDeviceFailure(line)) {
                    if(fault.Count<16)fault.Add(Trim(line,1536));
                } else if(line.StartsWith("BLACK-TEA ",StringComparison.Ordinal) || ContainsAny(line,Device)) {
                    if(setup.Count<28)setup.Add(Trim(line,768));
                } else if(ContainsAny(line,Events)) {
                    if(recent.Count>=64)recent.Dequeue();
                    recent.Enqueue(Trim(line,1200));
                }
            }
            string destination=Path.ChangeExtension(source,"gpu-crash.txt");
            using var file=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            using var writer=new StreamWriter(file,new UTF8Encoding(false));
            writer.WriteLine($"BLACK-TEA GPU incident | exit {code} (0x{unchecked((uint)code):X8})");
            writer.WriteLine("Local report. Review before sharing. A breadcrumb identifies observed progress, not proof of cause.");
            foreach(string l in setup)writer.WriteLine(l);
            writer.WriteLine("\nDevice removal");
            if(reason!=null)writer.WriteLine(reason);
            if(counters!=null)writer.WriteLine(counters);
            writer.WriteLine(evidence??"No DRED report captured. See the matching session log.");
            foreach(string l in fault)writer.WriteLine(l);
            writer.WriteLine("\nRecent events (oldest first)");
            foreach(string l in recent)writer.WriteLine(l);
            return true;
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            return false;
        }
    }

    static string Trim(string text,int limit)=>text.Length<=limit?text:text[..limit]+" [truncated in summary]";
}
