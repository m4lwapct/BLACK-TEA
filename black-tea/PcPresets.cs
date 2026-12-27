// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Text.RegularExpressions;

namespace BlackTea;

record PcPlan(string Name,string Target,int Output,int Mode,int Cap,int Mips,string Draw,string Population,string Summary);
record Recommendation(int Tier,string Reason);

static class PcPresets
{
    internal static readonly string[] Outputs=["1280x720","1664x936","1920x1080","2560x1440","3840x2160"];
    internal static readonly PcPlan[] Plans=[
        new("Minimum","4–6 GB",0,1,2,3,"60%","50%","Smallest working set"),
        new("Light","6–8 GB",1,1,1,2,"80%","65%","Lower city load"),
        new("Balanced","8–12 GB",2,0,0,2,"90%","85%","Smooth movement"),
        new("High","12–16 GB",3,0,0,1,"100%","100%","Full textures"),
        new("Ultra","16+ GB",4,3,0,1,"100%","100%","Highest detail")
    ];

    // VRAM is a ceiling. Lower a tier for entry chips, older laptops and
    // limited system RAM. Never infer GPU speed from frame generation.
    internal static Recommendation Recommend(Machine m, Report? recent=null)
    {
        int tier=m.Gpu.MiB switch {<5600=>0,<7600=>1,<11200=>2,<15400=>3,_=>4};
        var why=new List<string>();
        void Limit(int to,string reason){if(to<tier){tier=to;why.Add(reason);}}
        if(m.Gpu.IsGtx)
        {
            tier=Math.Min(tier,1);
            why.Add("GTX experimental · verify D3D12 and DXR support");
        }
        else if(m.Gpu.IsAmd)
        {
            var rx=Regex.Match(m.Gpu.Name,@"\bRX\s+(?:(?<gen>[67])(?<tier>\d)\d{2}|(?<gen>9)0(?<tier>\d)\d)(?!\d)",RegexOptions.IgnoreCase);
            if(!rx.Success)Limit(2,"check Radeon device support");
            else if(int.Parse(rx.Groups["tier"].Value)<=5)Limit(1,"entry Radeon");
            else if(rx.Groups["tier"].Value=="6")Limit(2,"midrange Radeon");
            else if(rx.Groups["gen"].Value=="6" || rx.Groups["tier"].Value=="7" && rx.Groups["gen"].Value=="7")Limit(3,"GPU class");
            why.Add("Radeon preview · check DXR 1.1");
        }
        else if(!m.Gpu.IsRtx)Limit(1,"RTX unavailable");
        var chip=Regex.Match(m.Gpu.Name,@"\bRTX\s+([2-5]0)([5-9]0)",RegexOptions.IgnoreCase);
        if(chip.Success)
        {
            int gen=int.Parse(chip.Groups[1].Value),model=int.Parse(chip.Groups[2].Value);
            if(model==50) Limit(1,"entry GPU");
            else if(model==60 || gen==20) Limit(2,"GPU class");
            else if(model==70 || gen==30) Limit(3,"GPU class");
        }
        if(m.Gpu.Name.Contains("Laptop",StringComparison.OrdinalIgnoreCase))Limit(3,"mobile GPU");
        if(m.RamMiB<11500 || m.Threads<4)Limit(0,"limited system resources");
        else if(m.RamMiB<15000 || m.Threads<6)Limit(1,"limited RAM or CPU");
        else if(m.RamMiB<22000 || m.Threads<8)Limit(2,"RAM or CPU headroom");
        else if(m.RamMiB<30000 || m.Threads<12)Limit(3,"RAM or CPU headroom");
        if(recent is {Samples:>=6})
        {
            if(recent.AtBudget>=10 || recent.Median<28)
            {
                tier=Math.Max(0,tier-1);
                why.Add(recent.AtBudget>=10?$"{recent.AtBudget:0.#}% at VRAM limit":"low base FPS");
            }
        }
        if(m.Gpu.MiB==0)why.Add("unknown VRAM");
        else if(m.Gpu.MiB<3800)why.Add("very low VRAM, launch may fail");
        return new(tier,why.Count==0?"Based on GPU class, memory and CPU":string.Join(" · ",why));
    }

    internal static Report? Recent(string folder,Gpu gpu)
    {
        if(!Directory.Exists(folder))return null;
        var path=Directory.EnumerateFiles(folder,"*-play-*.log").MaxBy(File.GetLastWriteTimeUtc);
        if(path==null)return null;
        using var lines=File.ReadLines(path).GetEnumerator();
        if(!lines.MoveNext() || lines.Current.Contains(" | GPU Trace | ") || !lines.Current.StartsWith("BLACK-TEA ") || !lines.Current.Contains(" | "+gpu.Id+" | "))return null;
        // Ignore an intentional 20 FPS cap when assessing a slow session.
        var stats=Report.Parse(File.ReadLines(path).Skip(1));
        if(lines.Current.Contains(" | Cap 20 | ") && stats is {AtBudget:null or <10})return null;
        return stats;
    }

    internal static int OutputIndex(Machine machine,int max)
    {
        if(machine.Width<=0 || machine.Height<=0)return Math.Min(2,max);
        while(max>0)
        {
            var size=Outputs[max].Split('x');
            if(int.Parse(size[0])<=machine.Width && int.Parse(size[1])<=machine.Height)break;
            max--;
        }
        return max;
    }
    internal static bool Dlss(Preferences p,Gpu gpu)=>gpu.IsRtx && Engine.Installed(p.Runtime,@"dlss\nvngx_dlss.dll");
    internal static Preferences Apply(Preferences p,Machine m,int tier,bool dlss,bool native=false)
    {
        var plan=Plans[tier];
        int ceiling=plan.Output;
        var output=OutputIndex(m,ceiling);
        var next=p.Reset("upscaler","upscaler_mode","upscaler_sharpening","upscaler_sharpener","neural_rendering","neural_rendering_scale",
            "ray_reconstruction","frame_rate","frame_generator","frame_generation","reflex","texture_detail","frame_warp");
        next=next.Focus(tier==4?3:p.Ultra?1:p.FocusIndex);
        next=next.SetOption("output",output<2?Outputs[output]:"").SetOption("pcPreset",plan.Name)
            .SetOption("alias","").SetOption("dlssInt8","").SetOption("dlssPreset","");
        foreach(var key in new[]{"cardBudget","streamBudget","keptMipsMb","dstorageCacheGb","mipBias","subrenderWorkers"})
            next=next.SetOption(key,"");
        next=next with {Size=Math.Max(0,output-2),Mode=plan.Mode,Cap=plan.Cap,Detail=plan.Mips,Sharpen=tier<2?3:2,
            Materials=0,Schedule=p.Schedule==3?3:0,Boost=false,Neural=false,Ray=false,Mfg=false,FG=1,NrScale=0};
        next=Profile.WithValue(next,"draw_scale",plan.Draw);
        next=Profile.WithValue(next,"crowd_density",plan.Population);
        next=Profile.WithValue(next,"traffic_density",plan.Population);
        next=Profile.WithValue(next,"frame_warp","off");
        if(m.Gpu.IsAmd)return next.ForDevice(m.Gpu);
        if(!dlss || !m.Gpu.IsRtx)next=Profile.WithValue(next,"upscaler","off");
        else if(native && tier==4)
        {
            next=Profile.WithValue(next,"upscaler_mode","native");
            next=next with {Sharpen=1};
        }
        return next;
    }

    internal static void LimitMemory(IDictionary<string,string?> env,Preferences p,int ramMiB,int threads)
    {
        if(p.Mode==2 || p.Schedule==2)return;
        bool low=ramMiB is >0 and <18000;
        if(low || p.Pick("pcPreset") is "Minimum" or "Light")
        {
            env["LARP_ARENA_KEEP"]=low?"128":"256";
            env["LARP_IN_WORLD_PIPELINE_WORKERS"]=threads<8?"1":"2";
            if(low)env["LARP_PIPELINE_WORKERS"]=Math.Clamp(threads/2,1,4).ToString();
            env.Remove("LARP_KEEP_GRAPHICS_PIPELINES");
            env.Remove("LARP_KEEP_MIN_FREE_MB");
        }
    }
}
