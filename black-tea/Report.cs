// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BlackTea;

record Report(int Samples,double Median,double? AtBudget,int Hitches,int PipelineHitches,string Cache,double? NeuralMs,bool GuardActive)
{
    internal static string Percent(double value)=>value is >0 and <0.1?"<0.1%":$"{value:0.#}%";
    internal double? BusyP95 { get; init; }
    internal double? BusyP99 { get; init; }
    static readonly Regex Intervals=new(@"times between presents over \d+ frames: .*?95th percentile (\d+(?:\.\d+)?), 99th (\d+(?:\.\d+)?),",RegexOptions.CultureInvariant);
    internal string? TrialComparison {get;init;}
    internal double? HitchesPerMinute {get;init;}
    internal bool SettingsChanged {get;init;}
    internal int? EditHitches {get;init;}
    internal double? WorstEditMs {get;init;}
    internal string? GuestFault {get;init;}
    internal string? CostliestPass {get;init;}
    internal double? DeviceBusy {get;init;}
    internal double? PacingWaitMs {get;init;}
    internal string? PacingDetail => DeviceBusy==null && PacingWaitMs==null?null:string.Join("   /   ", new[]{
        DeviceBusy is double usage?$"Device-wide GPU busy {usage:0.0}%":null,
        PacingWaitMs is double delay?$"Frame-event wait {delay:0.00} ms":null,
    }.Where(x=>x!=null))+" (heavy intervals)";
    internal double? HeavyFps {get;init;}
    internal double? HeavySlow {get;init;}
    internal int HeavyWindows {get;init;}
    internal long? ExactFrames {get;init;}
    internal long SevereFrames {get;init;}
    internal bool DeviceLost {get;init;}
    internal int? CopyPeakMiB {get;init;}
    internal int? CopyGapMiB {get;init;}
    internal int? MinRoomMiB {get;init;}
    internal bool HasWindowPeaks {get;init;}
    internal int? WorkerWaitHitches {get;init;}
    internal int? InlineHitches {get;init;}
    internal int? EditPeakMiB {get;init;}
    internal int? EditExcessMiB {get;init;}
    internal string? EditSummary => EditHitches==null && EditPeakMiB==null?null:
        string.Join("   /   ",new[]{
            EditPeakMiB is int peak?$"Edit peak {peak:N0} MiB":null,
            EditExcessMiB is int excess?$"Over budget {excess:N0} MiB":null,
            EditHitches is int count?$"Edit hitches {count}":null,
            WorstEditMs is double ms?$"Worst {ms:0.0} ms":null
        }.Where(x=>x!=null));
    internal static string? CompareTrial(string line)
    {
        var match=Regex.Match(line,@"BLACK-TEA adaptive winner=(Serial|Parallel|Hybrid) serial_ms=([\d.]+) parallel_ms=([\d.]+) hybrid_ms=([\d.]+) p95_ms=([\d.]+) draws=\d+ serial_p95_ms=([\d.]+)");
        if(!match.Success)return null;
        int choice=match.Groups[1].Value switch {"Parallel"=>3,"Hybrid"=>4,_=>2};
        if(choice==2)return "Serial retained. No candidate met the timing thresholds.";
        var values=new double[7];
        for(int i=2;i<=6;i++)
            if(!double.TryParse(match.Groups[i].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out values[i])
                || !double.IsFinite(values[i]) || values[i]<=0)return null;
        double rate=(values[2]/values[choice]-1)*100,tail=(values[5]/values[6]-1)*100;
        return $"Trial vs Serial   •   estimated base FPS {rate:+0.0;-0.0;0.0}%   /   p95 frame time {tail:+0.0;-0.0;0.0}%";
    }
    internal string? Adaptive {get;init;}
    internal static string? AdaptiveResult(string line)
    {
        if(line.Contains("BLACK-TEA adaptive winner=Serial fallback=unstable_load"))
            return "Adaptive selected Serial (unstable load)";
        var m=Regex.Match(line,@"BLACK-TEA adaptive winner=(Serial|Parallel|Hybrid) serial_ms=(\d+\.\d+) parallel_ms=(\d+\.\d+) hybrid_ms=(\d+\.\d+) p95_ms=(\d+\.\d+)");
        return m.Success?$"Adaptive selected {m.Groups[1].Value}   •   S / P / H   {m.Groups[2].Value} / {m.Groups[3].Value} / {m.Groups[4].Value} ms   •   p95 {m.Groups[5].Value} ms":null;
    }
    internal int? TranslationHitches {get;init;}
    internal int? PeakMiB {get;init;}
    internal double? PrepMs {get;init;}
    internal bool BudgetWarning {get;init;}
    internal int MaxPressure {get;init;}
    internal int? Filtered {get;init;}
    internal int? Secondary {get;init;}
    internal string? RenderDetail => BudgetWarning || MaxPressure>0 || Filtered.HasValue ?
        string.Join("   /   ",new[]{
            BudgetWarning?"Streamline over budget":null,
            MaxPressure>0?$"Peak texture pressure {MaxPressure}/4":null,
            Filtered is int af?$"16× samplers changed {af}":null,
            Secondary is int b?$"Secondary bias applied {b}":null
        }.Where(x=>x!=null)):null;
    internal string Counters => string.Join("   /   ",new[]{
        DeviceBusy is double gpu?$"GPU {gpu:0}%":null,
        PrepMs is double prep?$"Prep {prep:0.0} ms":null,
        TranslationHitches is int t?$"List stalls {t}":null,
        BudgetWarning?"VRAM budget exceeded":PeakMiB is int peak?$"VRAM {peak:N0} MiB ({(HasWindowPeaks?"frame peak":"periodic")})":null
    }.Where(x=>x!=null));
    static readonly Regex Timing = new(@"(\d+(?:\.\d+)?) fps, [\d.]+ ms/frame .*?(\d+) draws/frame",RegexOptions.CultureInvariant);
    static readonly Regex Memory = new(@"budget_samples=(\d+) .*?at_budget_samples=(\d+)",RegexOptions.CultureInvariant);

    public static Report? Parse(IEnumerable<string> lines,List<double>? history=null)
    {
        long frames=0,over=0;
        int hitches=0,pipelineHitches=0;
        string cache="";
        string? adaptive=null,trial=null;
        bool changed=false,lost=false,budgetWarning=false;
        int maxPressure=0;
        int? filtered=null,secondary=null;
        int? copyPeak=null,gap=null,minRoom=null,worker=null,inline=null;
        bool windows=false;
        int? editPeak=null,excess=null,editHitches=null;
        double? worstEdit=null;
        long elapsedUs=0,intervalUs=0;
        int burst=0,busyHitches=0;
        int? peak=null,translation=null;
        var prep=new List<double>();
        var nr=new List<double>();
        bool guardActive=false;
        var fps=new List<double>();
        var heavy=new List<double>();
        string? fault=null;
        long heavyFrames=0,heavyOver=0,exactFrames=0,exactUs=0,exactSlow=0,exactSevere=0,legacyUs=0;
        bool direct=false;
        int exactWindows=0;
        var topPasses=new Dictionary<string,(double cost,long frames,int count)>();
        bool traceEligible=false;
        long gpuSum=0,gpuSamples=0;
        double eventUs=0,eventFrames=0;
        bool completeTimes=true;
        int nFrames=0,slow=0;
        bool paired=false;
        var p95=new List<double>();
        var p99=new List<double>();
        (double p95,double p99)? pending=null;
        static double? Middle(List<double> values)
        {
            if(values.Count==0)return null;
            values.Sort();
            return (values[(values.Count-1)/2]+values[values.Count/2])/2;
        }
        foreach (var line in lines)
        {
            if(line.Contains("[manageVRAM]") && line.Contains("more than allowed by the VRAM budget"))budgetWarning=true;
            if(line.Contains("streaming pressure:") && Regex.Match(line,@"\blevel=([0-4])\b") is {Success:true} level)
                maxPressure=Math.Max(maxPressure,int.Parse(level.Groups[1].Value));
            if(line.Contains("ultra_samplers=") && Regex.Match(line,@"ultra_samplers=(\d+) secondary_bias_samplers=(\d+)") is {Success:true} filters &&
                int.TryParse(filters.Groups[1].Value,out int af) && int.TryParse(filters.Groups[2].Value,out int bias))
            {
                filtered=Math.Max(filtered??0,af);
                secondary=Math.Max(secondary??0,bias);
            }
            if(line.Contains("time by what ran (LARP_CARD_TIMES)") && traceEligible) {
                traceEligible=false;
                // Queue waits can overlap execution. Only rank measured work.
                var sampleCount=Regex.Match(line,@"per frame over (\d+) frames:");
                int weight=int.TryParse(sampleCount.Groups[1].Value,out int traceFrames) && traceFrames is >0 and <=100000 ? traceFrames : 1;
                int marker=line.IndexOf("the longest stretch in ms): ",StringComparison.Ordinal);
                if(marker>=0) {
                    var passList=line[(marker+"the longest stretch in ms): ".Length)..];
                    foreach(var entry in passList.Split("; ",42)) {
                        if(entry.StartsWith("between lists") || entry.StartsWith("the draws of"))continue;
                        var passMatch=Regex.Match(entry,@"^(.{1,160}?) ([0-9.]+) \([0-9.]+, [0-9.]+\)$");
                        if(!passMatch.Success || !double.TryParse(passMatch.Groups[2].Value,CultureInfo.InvariantCulture,out double passMs) ||
                           !double.IsFinite(passMs) || passMs<0 || passMs>1000)continue;
                        string name=passMatch.Groups[1].Value;
                        var old=topPasses.GetValueOrDefault(name);
                        topPasses[name]=(old.cost+passMs*weight,old.frames+weight,old.count+1);
                    }
                }
            }
            if(line.Contains("frame preparation:"))traceEligible=false;
            if(line.Contains("heavy_frames=") && line.Contains("frame preparation:")) {
                direct=true;
                var m4=Regex.Match(line,@"\bframes=(\d+) .*?\bheavy_frames=(\d+) heavy_us=(\d+) heavy_40=(\d+) heavy_65=(\d+)\b");
                if(m4.Success && int.TryParse(m4.Groups[1].Value,out int all4) &&
                   int.TryParse(m4.Groups[2].Value,out int n4) && long.TryParse(m4.Groups[3].Value,out long us4) &&
                   int.TryParse(m4.Groups[4].Value,out int slow4) && int.TryParse(m4.Groups[5].Value,out int severe4) &&
                   n4>0 && n4<=all4 && slow4<=n4 && severe4<=slow4 && us4>=n4 &&
                   us4>=40000L*slow4+25000L*severe4 && us4<=uint.MaxValue*(long)n4) {
                    // Never attribute loading screens or mostly light intervals to traffic.
                    if(5L*n4>=4L*all4 && all4>=60) {
                        traceEligible=true;
                        if(Regex.Match(line,@"\bdevice_busy_sum=(\d+) device_busy_samples=(\d+)\b") is {Success:true} util &&
                           int.TryParse(util.Groups[1].Value,out int sum) && int.TryParse(util.Groups[2].Value,out int samples) &&
                           samples is >=3 and <=8 && sum<=samples*100) {
                            gpuSum+=sum; gpuSamples+=samples;
                        }
                        if(Regex.Match(line,@"\bframe_wait_us=(\d+)\b") is {Success:true} waitTime &&
                           uint.TryParse(waitTime.Groups[1].Value,out uint waitedUs)) {
                            eventUs+=waitedUs*(double)all4; eventFrames+=all4;
                        }
                    }
                    exactFrames+=n4; exactUs+=us4; exactSlow+=slow4; exactSevere+=severe4; exactWindows++;
                }
            }
            if(!lost && SessionReview.IsDeviceFailure(line))lost=true;
            fault??=SessionReview.ReadFault(line);
            if(line.Contains("frame preparation:")) {
                paired=false;
                nFrames=0;
                if(Regex.Match(line,@"\bframes=(\d+) over_40ms=(\d+)") is {Success:true} z &&
                   int.TryParse(z.Groups[1].Value,out int n) && int.TryParse(z.Groups[2].Value,out int bad) &&
                   n>0 && bad<=n) (nFrames,slow)=(n,bad);
            }
            if(line.Contains("copy_kept_mib=") && Regex.Match(line,@"\bcopy_kept_mib=(\d+)") is {Success:true} retained &&
               int.TryParse(retained.Groups[1].Value,out int kept))
            {
                copyPeak=Math.Max(copyPeak??0,kept);
                // Subtract paired samples only. Separate maxima can occur minutes apart.
                if(Regex.Match(line,@"\bcopy_live_mib=(\d+)") is {Success:true} active &&
                   int.TryParse(active.Groups[1].Value,out int live) && kept>=live)
                    gap=Math.Max(gap??0,kept-live);
            }
            if(line.Contains("settings       menu:") && line.Contains(" -> "))changed=true;
            if(line.Contains("BLACK-TEA adaptive restarting after graphics edit"))
            {
                adaptive="Adaptive restarted after an edit. Waiting for comparable frames.";
                trial=null;
            }
            if(line.Contains("BLACK-TEA graphics transition ") &&
                Regex.Match(line,@"frames=\d+ peak_mib=(\d+) over_mib=(\d+)") is {Success:true} memory &&
                int.TryParse(memory.Groups[1].Value,out int editMiB) && int.TryParse(memory.Groups[2].Value,out int overMiB))
            {
                editPeak=Math.Max(editPeak??0,editMiB);
                excess=Math.Max(excess??0,overMiB);
                editHitches??=0;
            }
            if(line.Contains("BLACK-TEA adaptive winner=") && AdaptiveResult(line) is {} verdict)
            {
                adaptive=verdict;
                trial=CompareTrial(line);
            }
            if(line.Contains("NVIDIA material flicker workaround: first pipeline")) guardActive=true;
            if(line.Contains("DLSS neural rendering: GPU timing") &&
               Regex.Match(line,@"gpu_pass_us=([\d.]+)") is {Success:true} timestamp &&
               double.TryParse(timestamp.Groups[1].Value,CultureInfo.InvariantCulture,out double us) && double.IsFinite(us))
                nr.Add(us/1000);
            if(line.Contains("hitch: frame interval exceeded"))
            {
                hitches++;
                if(line.Contains("graphics_edit=true"))
                {
                    editHitches=(editHitches??0)+1;
                    if(Regex.Match(line,@"\bdt_ms=([\d.]+)") is {Success:true} elapsed &&
                        double.TryParse(elapsed.Groups[1].Value,CultureInfo.InvariantCulture,out double msEdit) && double.IsFinite(msEdit))
                        worstEdit=Math.Max(worstEdit??0,msEdit);
                }
                if(Regex.Match(line,@"\bdraws=(\d+)") is {Success:true} d && int.TryParse(d.Groups[1].Value,out int countDraws) && countDraws>=3000)burst++;
                if(Regex.Match(line,@"\bthin_wait_ms=([\d.]+)") is {Success:true} thin &&
                   double.TryParse(thin.Groups[1].Value,CultureInfo.InvariantCulture,out double thinMs) && double.IsFinite(thinMs))
                    translation=(translation??0)+(thinMs>=8?1:0);
                if(Regex.Match(line,@"\bthin_sleep_ms=([\d.]+)") is {Success:true} asleep &&
                   double.TryParse(asleep.Groups[1].Value,CultureInfo.InvariantCulture,out double sleepMs) && double.IsFinite(sleepMs))
                    worker=(worker??0)+(sleepMs>=8?1:0);
                if(Regex.Match(line,@"\bthin_inline_ms=([\d.]+)") is {Success:true} help &&
                   double.TryParse(help.Groups[1].Value,CultureInfo.InvariantCulture,out double helpMs) && double.IsFinite(helpMs))
                    inline=(inline??0)+(helpMs>=8?1:0);
                if(Regex.Match(line,@"pso_wait_ms=([\d.]+)") is {Success:true} wait &&
                   double.TryParse(wait.Groups[1].Value,CultureInfo.InvariantCulture,out double ms) && ms>=8)
                    pipelineHitches++;
            }
            if(line.Contains("cache reuse checkpoint=") &&
               Regex.Match(line,@"shared_shader_candidates=(\d+) shared_pso_loaded=(\d+) shader_hits=(\d+) shader_misses=(\d+)") is {Success:true} c)
                cache=$"Shader hits {c.Groups[3].Value}   /   compiled {c.Groups[4].Value}   /   shared PSOs loaded {c.Groups[2].Value}";
            // The interval summary precedes its rate line. Always consume
            // the pair, even when the frame count is from a menu.
            if(line.Contains("times between presents over "))
            {
                pending=null;
                paired=!paired && nFrames>0 && line.Contains($"times between presents over {nFrames} frames:");
                if(!paired)nFrames=0;
                intervalUs=0;
                if(Regex.Match(line,@"total interval (\d+) us") is {Success:true} span && long.TryParse(span.Groups[1].Value,out long dt) && dt is >0 and <=60000000)
                    intervalUs=dt;
                if(Intervals.Match(line) is {Success:true} interval &&
                    double.TryParse(interval.Groups[1].Value,CultureInfo.InvariantCulture,out double a) &&
                    double.TryParse(interval.Groups[2].Value,CultureInfo.InvariantCulture,out double b) &&
                    double.IsFinite(b) && a>0 && a<=b)pending=(a,b);
            }
            if(line.Contains("draws/frame") && Timing.Match(line) is { Success:true } t &&
               int.TryParse(t.Groups[2].Value,out int draws) && draws>=3000 &&
               double.TryParse(t.Groups[1].Value, CultureInfo.InvariantCulture,out double f) && double.IsFinite(f))
            {
                if(pending is {} pair){p95.Add(pair.p95);p99.Add(pair.p99);}
                if(intervalUs>0){elapsedUs+=intervalUs;busyHitches+=burst;}
                fps.Add(f); history?.Add(f);
                if(draws>=5000 && paired && pending!=null && f>0) {
                    heavy.Add(f);
                    if(intervalUs>0)legacyUs+=intervalUs; else completeTimes=false;
                    heavyFrames+=nFrames;
                    heavyOver+=slow;
                }
                if(Regex.Match(line,@"\(([\d.]+) ms preparing") is {Success:true} cost &&
                   double.TryParse(cost.Groups[1].Value,CultureInfo.InvariantCulture,out double duration) && double.IsFinite(duration))
                    prep.Add(duration);
            }
            if(line.Contains("draws/frame")){pending=null;burst=0;intervalUs=0;nFrames=0;paired=false;}
            if(line.Contains("card memory summary") && Regex.Match(line,@"\bcard_mb=(\d+)") is {Success:true} usage &&
               int.TryParse(usage.Groups[1].Value,out int mib))
                peak=Math.Max(peak??0,mib);
            if(line.Contains("card memory summary") && Regex.Match(line,@"\bwindow_peak_mib=(\d+)") is {Success:true} high &&
               int.TryParse(high.Groups[1].Value,out int max))
            {
                peak=Math.Max(peak??0,max);
                windows=true;
            }
            if(line.Contains("card memory summary") && Regex.Match(line,@"\bmin_headroom_mb=(-?\d+)") is {Success:true} minimum &&
               int.TryParse(minimum.Groups[1].Value,out int room))
                minRoom=Math.Min(minRoom??room,room);
            if(line.Contains("card memory summary") && Memory.Match(line) is { Success:true } m &&
               int.TryParse(m.Groups[1].Value,out int count) && int.TryParse(m.Groups[2].Value,out int used) && used<=count)
            { frames+=count; over+=used; }
        }
        if(fps.Count<3 && (exactWindows<3 || fps.Count==0))return null;
        fps.Sort();
        return new Report(fps.Count,(fps[(fps.Count-1)/2]+fps[fps.Count/2])/2,frames>0 ? 100.0*over/frames : null,hitches,pipelineHitches,cache,Middle(nr),guardActive)
        {
            CostliestPass=topPasses.Where(x=>x.Value.count>=2).OrderByDescending(x=>x.Value.cost)
                .Select(x=>$"{x.Key}   {x.Value.cost/x.Value.frames:0.00} ms/frame in {x.Value.count} sampled intervals").FirstOrDefault(),
            DeviceBusy=gpuSamples>=9?(double)gpuSum/gpuSamples:null,
            PacingWaitMs=eventFrames>0?eventUs/eventFrames/1000:null,
            BudgetWarning=budgetWarning,MaxPressure=maxPressure,Filtered=filtered,Secondary=secondary,
            GuestFault=fault,ExactFrames=direct?exactFrames:null,SevereFrames=exactSevere,
            HeavyFps=direct?(exactUs>0?1e6*exactFrames/exactUs:null):(completeTimes && legacyUs>0?1e6*heavyFrames/legacyUs:Middle(heavy)),
            HeavyWindows=direct?exactWindows:heavy.Count,
            HeavySlow=direct?(exactFrames>0?100d*exactSlow/exactFrames:null):(heavyFrames>0?100d*heavyOver/heavyFrames:null),
            DeviceLost=lost,CopyPeakMiB=copyPeak,CopyGapMiB=gap,MinRoomMiB=minRoom,HasWindowPeaks=windows,
            WorkerWaitHitches=worker,InlineHitches=inline,
            EditHitches=editHitches,WorstEditMs=worstEdit,EditPeakMiB=editPeak,EditExcessMiB=excess,
            TrialComparison=trial,SettingsChanged=changed,HitchesPerMinute=elapsedUs>0?busyHitches*60000000d/elapsedUs:null,
            Adaptive=adaptive,TranslationHitches=translation,PeakMiB=budgetWarning && over==0?null:peak,
            PrepMs=Middle(prep),BusyP95=Middle(p95),BusyP99=Middle(p99)
        };
    }

    public static string Summary(string directory,Preferences prefs,Gpu gpu)
    {
        string help=prefs.Schedule==3?"Compare Stable and Adaptive over the same route with identical settings. S / P / H show Serial, Parallel and Hybrid trial times. Lower is better. Frame generation off is best for comparisons.":"Compare similar routes with the same picture settings. Reports separate render priorities. Edited or interrupted runs are flagged separately.";
        if(!Directory.Exists(directory)) return help;
        string text="";
        foreach (int i in new[]{2,0,1,3})
        {
            var p=prefs with {Mode=i,RenderFocus=1};
            var header=Engine.Header(p,gpu);
            var reference=p.Schedule==3?Engine.Header(p with {Schedule=0},gpu):header;
            const string current=Engine.ReleaseVersion;
            string ForVersion(string line,string version)=>line.Replace($"BLACK-TEA {current} |",$"BLACK-TEA {version} |");
            bool adaptive=p.Schedule==3;
            var versions=new Dictionary<string,string>{[header]=adaptive?current+" Adaptive":current};
            if(adaptive)versions[reference]=current+" Stable";
            const string rc2="0.7.0-rc.2";
            versions[ForVersion(reference,rc2)]=adaptive?rc2+" Stable":rc2;
            if(adaptive)versions[ForVersion(header,rc2)]=rc2+" Adaptive";
            const string rc1="0.7.0-rc.1";
            versions[ForVersion(reference,rc1)]=adaptive?rc1+" Stable":rc1;
            if(adaptive)versions[ForVersion(header,rc1)]=rc1+" Adaptive";
            for(int patch=8;patch>=0;patch--)
            {
                string version="0.6."+patch;
                versions[ForVersion(reference,version)]=adaptive?version+" Stable":version;
                if(adaptive)versions[ForVersion(header,version)]=version+" Adaptive";
            }
            versions[ForVersion(reference,"0.5.1")]="0.5.1";
            versions[ForVersion(reference,"0.5")]="0.5.0";
            var priorities=new Dictionary<string,string>();
            foreach(int focus in new[]{0,2,3,4}) {
                var alt=p.Focus(focus);
                string key=Engine.Header(alt,gpu);
                versions[key]=current;
                priorities[key]=alt.FocusName;
            }
            foreach(var (previous,rc) in Enumerable.Range(3,27).Reverse()
                .Select(i=>("0.7.0-rc."+i,i)).Prepend(("0.8.0",30)).Prepend(("0.8.1",31))
                .Prepend(("0.8.2-rc.1",32)).Prepend(("0.8.2-rc.2",33)).Prepend(("0.8.2-rc.3",34)).Prepend(("0.8.2-rc.4",35))
                .Concat(Enumerable.Range(5,5).Select(i=>("0.8.2-rc."+i,31+i))).Append(("0.8.5",41)).Append(("0.8.6-rc.1",42)))
            foreach(int focus in rc>=12 ? new[]{0,1,2,3,4} : rc is 6 or 7 ? new[]{0,1,2,3} : new[]{0,1,2}) {
                bool legacy=focus==3 && rc<12;
                var old=p.Focus(legacy?2:focus);
                string key=ForVersion(Engine.Header(old,gpu),previous).Replace(" | Focus GIVE THE BEST"," | Focus GIVE ME BEST");
                if(legacy)key=key.Replace(" | Focus Graphics"," | Focus Ultra");
                versions[key]=previous;
                priorities[key]=legacy?"Ultra":old.FocusName;
            }
            // Keep the most recent edited or interrupted run separate. It
            // must not hide a matching run with unchanged graphics settings.
            var shown=new HashSet<string>();
            var flagged=new HashSet<string>();
            foreach(var file in Directory.EnumerateFiles(directory,$"*-play-{i}.log").OrderDescending().Take(40))
            {
                string key;
                Report? r;
                try {
                    using var input=new StreamReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));
                    key=input.ReadLine()??"";
                    // Prior builds omitted the default reflection mode. Add
                    // only the missing default, leaving RAW and Enhanced apart.
                    if(!key.StartsWith($"BLACK-TEA {current} |",StringComparison.Ordinal)
                       && !key.Contains(" reflections",StringComparison.Ordinal)) {
                        int focus=key.IndexOf(" | Focus ",StringComparison.Ordinal);
                        key=key.Insert(focus<0?key.Length:focus," | Game reflections");
                    }
                    // Before RC15 Sync meant the no-tearing flag. VSync was
                    // already part of the launch profile fingerprint.
                    if(!key.StartsWith($"BLACK-TEA {current} |",StringComparison.Ordinal) &&
                       key.Contains(" | Sync ") && !key.Contains(" | VSync "))
                        key=key.Replace(" | Sync False",$" | PreventTearing False | VSync {p.On("vsync")}")
                               .Replace(" | Sync True",$" | PreventTearing True | VSync {p.On("vsync")}");
                    if(!versions.ContainsKey(key) || shown.Contains(key))continue;
                    static IEnumerable<string> Body(StreamReader reader) {
                        while(reader.ReadLine() is string line)yield return line;
                    }
                    r=Parse(Body(input));
                }
                catch(IOException) {continue;}
                catch(UnauthorizedAccessException) {continue;}
                if(r==null) continue;
                bool interrupted=r.DeviceLost || r.GuestFault!=null;
                bool exclude=r.SettingsChanged || interrupted;
                if(!(exclude?flagged:shown).Add(key))continue;
                string version=versions[key];
                string label=priorities.GetValueOrDefault(key,version.StartsWith(current)?"Balanced":"Legacy");
                if(exclude)text+=interrupted?"INTERRUPTED   /   Excluded from comparison\n":"MIXED SETTINGS   /   Excluded from comparison\n";
                string mem=r.BudgetWarning?"exceeded (Streamline)":r.AtBudget is double value ? Percent(value) : "unknown";
                text+=$"{version}   /   {label}   •   {Preferences.Modes[i]}{(p.Neural?$" (NR {p.ModelPercent(gpu)}%)":"")}   •   {r.Median:0.0} FPS   •   {r.Samples} intervals\n"+
                    $"Hitches {r.Hitches}   /   with pipeline wait ≥ 8 ms {r.PipelineHitches}   /   at VRAM budget {mem}\n"+
                    (r.HeavyFps is double heavy && r.HeavySlow is double slow?
                        $"5,000+ draws   •   {heavy:0.00} FPS   /   {Percent(slow)} ≥40 ms   /   {(r.ExactFrames is long n?$"{n} frames, {r.SevereFrames} ≥65 ms":$"{r.HeavyWindows} estimated intervals")}\n":"")+
                    (r.PacingDetail is {} timings?timings+"\n":"")+
                    (r.RenderDetail is {} detail?detail+"\n":"")+
                    (r.GuestFault is {} fault?fault+"\n":"")+
                    (r.BusyP95 is double tail?$"Frame time   •   p95 {tail:0.0} ms   /   p99 {r.BusyP99:0.0} ms (interval medians)\n":"")+
                    (r.HitchesPerMinute is double rate?$"Busy hitches per minute {rate:0.00}\n":"")+
                    (r.Adaptive??(version.EndsWith(" Adaptive")?"Adaptive requested. No completed trial was logged.":""))+
                    (r.Adaptive!=null || version.EndsWith(" Adaptive")?"\n":"")+
                    (r.TrialComparison==null?"":r.TrialComparison+"\n")+
                    (r.DeviceLost?"GPU device lost. This session ended early.\n":"")+
                    (r.CopyPeakMiB is int kept?$"Copy heaps   •   peak sampled {kept:N0} MiB\n":"")+
                    (r.CopyGapMiB is int gap?$"Largest sampled gap between copy heaps and live data   •   {gap:N0} MiB\n":"")+
                    (r.MinRoomMiB is int room?$"Minimum VRAM headroom   •   {room:N0} MiB\n":"")+
                    (r.WorkerWaitHitches is int waits && r.InlineHitches is int inline?$"List hitches ≥ 8 ms   •   waiting for workers {waits}   /   translating inline {inline}\n":"")+
                    (r.EditSummary is {} edits?edits+"\n":"")+
                    (r.SettingsChanged?"Settings changed during play. This session includes mixed settings.\n":"")+
                    (r.Counters==""?"":r.Counters+"\n")+
                    (r.NeuralMs is double ms ? $"DLSS 5 GPU time {ms:0.00} ms (sample median)\n" : "")+
                    (p.Materials==0 ? (r.GuardActive?"Targeted materials matched\n":"No targeted match logged\n") : "")+
                    (r.Cache==""?"":r.Cache+"\n")+"\n";
                if(shown.Count==versions.Count)break;
            }
        }
        return text=="" ? help+"\nAt least three busy intervals with matching settings are required." :
            text+"Median reported frame rate for intervals with at least 3,000 draws per frame. Prep is median CPU preparation time. List stalls count hitches with ≥ 8 ms in list submission. Frame peaks include all measured frames in completed reporting intervals. Older logs use periodic samples and can miss short spikes. Hitch categories overlap. Edit peaks and budget excess use per-frame samples around graphics changes. Edit hitches are included in the total. Initial settings can change via F10. Cache counters use the latest checkpoint. Performance and Quality use different render scales.\n\n"+help;
    }
}
