// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BlackTea;

record SessionReview(string Name, Report? Stats, List<double> History, bool DeviceLost, bool Hung,
                     bool DredMissing, string? RelayWait, bool Matched)
{
    internal string? Generation {get;init;}
    internal string? Policy {get;init;}
    internal string? GuestFault {get;init;}
    internal static string? ReadFault(string line)
    {
        if(!line.Contains("unhandled exception",StringComparison.OrdinalIgnoreCase))return null;
        var fault=Regex.Match(line,@"unhandled exception 0xc0000005 at larp-image-[a-f0-9]+\.dll\+(0x[0-9a-f]{1,16})\s+\((read|write|execute) (0x[0-9a-f]{1,16})\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return fault.Success?$"Game access violation at +{fault.Groups[1].Value} ({fault.Groups[2].Value} {fault.Groups[3].Value}). See Logs.":null;
    }
    internal bool IndirectStopped {get;init;}
    internal static bool IsDeviceFailure(string text) => text.Contains("BLACK-TEA GPU fault frame=",StringComparison.Ordinal)
        || text.Contains("host GPU device removed",StringComparison.OrdinalIgnoreCase)
        || text.Contains("host GPU failure",StringComparison.OrdinalIgnoreCase)
        || text.Contains("0x887A0005",StringComparison.OrdinalIgnoreCase)
        || text.Contains("0x887A0006",StringComparison.OrdinalIgnoreCase)
        || text.Contains("DXGI_ERROR_DEVICE_HUNG",StringComparison.OrdinalIgnoreCase);

    internal static SessionReview? Latest(string directory)
    {
        if(!Directory.Exists(directory))return null;
        string? path=Directory.EnumerateFiles(directory,"*-play-*.log").MaxBy(File.GetLastWriteTimeUtc);
        return path==null?null:Read(path);
    }

    // The local reader never interprets commands or file references in logs.
    // Isolate the last Play session for launchers that append across runs.
    internal static SessionReview Read(string path)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(input,Encoding.UTF8,true);
        var rates=new List<double>();
        var recent=new List<string>();
        bool lost=false,hung=false,missing=false,matched=false,indirect=false;
        string? wait=null,policy=null,fault=null,plugin=null,fg=null;
        while(reader.ReadLine() is string line)
        {
            if(line.StartsWith("[launcher] Play • ",StringComparison.OrdinalIgnoreCase))
            {
                recent.Clear();
                lost=hung=missing=matched=indirect=false;
                wait=policy=fault=plugin=fg=null;
            }
            if(line.StartsWith("BLACK-TEA ") && Regex.Match(line,@"\| (Stable|Fast|Recovery|Adaptive) \| Cap ") is { Success:true } mode)
                policy=(line.StartsWith($"BLACK-TEA {Engine.ReleaseVersion} ",StringComparison.Ordinal)
                    || line.StartsWith("BLACK-TEA 0.8.1 ",StringComparison.Ordinal)
                    || line.StartsWith("BLACK-TEA 0.8.0 ",StringComparison.Ordinal)
                    || Regex.IsMatch(line,@"^BLACK-TEA 0\.7\.0-rc\.(?:[3-9]|1\d|2\d) ")) && mode.Groups[1].Value=="Stable"
                    ?(line.EndsWith(" | Focus GIVE THE BEST")?"GIVE THE BEST":line.EndsWith(" | Focus GIVE ME BEST")?"GIVE ME BEST":line.EndsWith(" | Focus ULTRA")?"ULTRA":line.EndsWith(" | Focus FPS")?"FPS":line.EndsWith(" | Focus Graphics")?"Graphics":line.EndsWith(" | Focus Ultra")?"Ultra":"Balanced")
                    :mode.Groups[1].Value;
            if(line.StartsWith("BLACK-TEA ") && line.Contains(" | MFG True | "))
                plugin=line.Contains(" | FG 1 | ")?"MFG selected, FG off":"MFG load unconfirmed";
            if(line.Contains("MFG Unlocker: DLL loaded"))plugin="MFG loaded";
            else if(line.Contains("MFG Unlocker: could not") || line.Contains("MFG Unlocker: not loaded"))plugin="MFG load failed";
            if(line.Contains("DLSS frame generation: running") &&
               Regex.Match(line,@"status=(0x[0-9a-fA-F]+)\s+presented_each=(\d+)") is {Success:true} sample)
            {
                fg=sample.Groups[1].Value=="0x0"?"Last DLSS-G sample "+sample.Groups[2].Value+"x":"DLSS-G status "+sample.Groups[1].Value;
                if(sample.Groups[1].Value=="0x0" && Regex.Match(line,@"requested_x=(\d+)\s+configured_x=(\d+)") is {Success:true} detail)
                    fg=$"DLSS-G {detail.Groups[1].Value}x requested / {detail.Groups[2].Value}x configured / {sample.Groups[2].Value}x last sample";
            }
            if(line.Contains("XeSS frame generation:")) {
                if(Regex.Match(line,@"its swap chain presents.*asked=(\d+).*multiplier=(\d+)") is {Success:true} cfg)
                    plugin=$"XeSS {cfg.Groups[1].Value}x requested / {cfg.Groups[2].Value}x configured";
                if(Regex.Match(line,@"([\d.]+) presents a second, ([\d.]+) pictures shown") is {Success:true} meter)
                    fg=$"{meter.Groups[1].Value} base / {meter.Groups[2].Value} output FPS";
                if(line.Contains("not loaded") || line.Contains("without it") || line.Contains("no multiplier accepted") || line.Contains("using normal presentation"))
                    plugin="XeSS FG unavailable";
            }
            fault??=ReadFault(line);
            if(IsDeviceFailure(line))lost=true;
            if(!indirect && line.Contains("ExecuteIndirect") &&
                Regex.IsMatch(line,@"a list stopped at command [1-9]\d* of \d+ \(op 5 ExecuteIndirect\)"))indirect=true;
            if(line.Contains("0x887A0006",StringComparison.OrdinalIgnoreCase) || line.Contains("DXGI_ERROR_DEVICE_HUNG"))hung=true;
            if(line.Contains("no GPU diagnostics requested"))missing=true;
            if(line.Contains("NVIDIA material flicker workaround: first pipeline"))matched=true;
            if(line.Contains("card wait ended") && Regex.Match(line,@"\bms=(\d+)") is {Success:true} m &&
               int.TryParse(m.Groups[1].Value,out int ms) && ms>100)wait=(ms/1000d).ToString("0.00",CultureInfo.InvariantCulture);
            if(line.Contains("time by what ran (LARP_CARD_TIMES)") || line.Contains("frame preparation:") || line.Contains("BLACK-TEA graphics transition ") || line.Contains("BLACK-TEA adaptive restarting") || line.Contains("settings       menu:") || line.Contains("times between presents over ") || line.Contains("BLACK-TEA adaptive winner=") || line.Contains("draws/frame") || line.Contains("streaming pressure:") || line.Contains("[manageVRAM]") || line.Contains("card memory summary") || line.Contains("cache reuse checkpoint=")
                || line.Contains("hitch: frame interval exceeded") || line.Contains("DLSS neural rendering: GPU timing"))
                recent.Add(line);
        }
        var stats=Report.Parse(recent,rates);
        return new(Path.GetFileName(path),stats,rates,lost,hung,missing,wait,matched){Generation=plugin==null?fg:fg==null?plugin:plugin+" / "+fg,Policy=policy,GuestFault=fault,IndirectStopped=indirect};
    }

    public string Detail()
    {
        if(DeviceLost)
        {
            var code=Hung?"GPU stopped responding (0x887A0006).":"GPU device lost.";
            if(IndirectStopped)return code+" DRED stopped at ExecuteIndirect. Try Stability → Recovery.";
            return code+(RelayWait==null?"":$" GPU wait {RelayWait} s.")+
                (DredMissing?" No DRED data.":"")+" Try Recovery under Stability.";
        }
        if(GuestFault is {} fault)return fault;
        if(Stats is not { } report)return "At least three busy intervals are needed for a performance report.";
        if(report.ExactFrames is >0 && report.HeavyFps is double heavy && report.HeavySlow is double slow)
            return $"5,000+ draws  •  {heavy:0.00} FPS  /  {Report.Percent(slow)} ≥40 ms  /  {report.SevereFrames} ≥65 ms"+(report.SettingsChanged?"  •  Mixed settings":"");
        if(report.EditSummary is {} edits)
        {
            string note=report.Adaptive??(Policy=="Adaptive"?"No completed trial.":"");
            int sep=note.IndexOf("   •   ",StringComparison.Ordinal);
            return (sep<0?note:note[..sep])+"  "+edits;
        }
        if(Policy=="Adaptive" && report.Adaptive==null)return "Adaptive requested. No completed trial was logged.";
        var summary=Matched?"Targeted materials matched. ":"";
        if(report.NeuralMs is double ms)summary+=$"DLSS 5 median GPU time {ms:0.00} ms. ";
        if(report.AtBudget>=10)summary+="High VRAM use. Try lowering texture detail or the active DLSS 5 scale.";
        else summary+=$"{report.PipelineHitches} hitches with pipeline waits of at least 8 ms.";
        return report.Adaptive==null?summary:report.Adaptive;
    }
}
