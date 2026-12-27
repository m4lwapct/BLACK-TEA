// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackTea;

partial record Gpu
{
    internal string Vendor {get;init;}="unknown";
    internal bool IsRtx=>Regex.IsMatch(Name,@"\bRTX\b",RegexOptions.IgnoreCase);
    internal bool IsGtx=>Regex.IsMatch(Name,@"\bGTX\b",RegexOptions.IgnoreCase);
    internal bool IsAmd=>Vendor.Equals("1002",StringComparison.OrdinalIgnoreCase) ||
        (Vendor=="unknown" && Name.Contains("Radeon",StringComparison.OrdinalIgnoreCase));
    // Keep unclassified adapters and integrated graphics on the general path.
    internal int RadeonFamily {
        get {
            if(!IsAmd)return 0;
            var rx=Regex.Match(Name,@"\bRX\s*([679])\d{3}(?:[A-Z]{0,3})\b",RegexOptions.IgnoreCase);
            return rx.Success?rx.Groups[1].Value[0]-'0':0;
        }
    }
    internal bool NativeRadeon=>RadeonFamily!=0;
    internal string Family=>IsAmd?"AMD Radeon":IsRtx?"NVIDIA RTX":IsGtx?"NVIDIA GTX":Vendor=="10de"?"NVIDIA":Vendor=="unknown"?"GPU unknown":"Other GPU";
    internal string Id=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Name)))[..12];
    internal static Gpu? Parse(string result)
    {
        foreach(string row in result.Split('\n'))
        {
            var f=row.Trim().Split('\t');
            if(f.Length==5 && f[0]=="TEA_GPU" && f[4].Length>0 && int.TryParse(f[2],out int mem) && mem>=0)
                return new(f[4],mem){Vendor=f[1].ToLowerInvariant(),DeviceState=f[3]};
        }
        return null;
    }
    public string DeviceState {get;init;}="unknown";

    internal static bool CpuReady()
    {
        if(!(X86Base.X64.IsSupported && Avx2.IsSupported && Bmi1.IsSupported && Bmi2.IsSupported &&
             Fma.IsSupported && Lzcnt.IsSupported && Popcnt.IsSupported && Sse42.IsSupported))return false;
        const int flags=(1<<13)|(1<<22)|(1<<26)|(1<<29); // CX16, MOVBE, XSAVE, F16C
        return (X86Base.CpuId(1,0).Ecx & flags)==flags;
    }

    internal static Gpu Probe(bool check)
    {
        if(!CpuReady())throw new IOException("The x64 core needs an x86-64-v3 CPU including AVX2. A lower preset cannot enable missing CPU instructions.");
        var psi=new ProcessStartInfo(Engine.Core,check?"hardware --check":"hardware")
        {
            WorkingDirectory=Engine.Bin,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
        };
        using var proc=Process.Start(psi)!;
        var output=proc.StandardOutput.ReadToEndAsync();
        var error=proc.StandardError.ReadToEndAsync();
        if(!proc.WaitForExit(check?15000:4000))
        {
            if(!proc.HasExited)proc.Kill();
            throw new IOException("The GPU check timed out. Check the display driver.");
        }
        if(proc.ExitCode==0 && Parse(output.GetAwaiter().GetResult()) is Gpu gpu)return gpu;
        var detail=error.GetAwaiter().GetResult().Trim().Split('\n').LastOrDefault();
        throw new IOException("Graphics device check failed. "+detail);
    }

    public static Gpu Detect()
    {
        if(File.Exists(Engine.Core))
            try {return Probe(false);}
            catch(Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {}
        return DetectSmi();
    }
}

record Machine(Gpu Gpu,int RamMiB,int Threads,int Width,int Height)
{
    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public uint Size,Load;
        public ulong Total,Available,Page,FreePage,Virtual,FreeVirtual,Extended;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref Status status);
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    internal static Machine Read(Gpu gpu)
    {
        var mem=new Status{Size=(uint)Marshal.SizeOf<Status>()};
        int ram=GlobalMemoryStatusEx(ref mem)?(int)(mem.Total>>20):0;
        var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try{return new(gpu,ram,Environment.ProcessorCount,GetSystemMetrics(0),GetSystemMetrics(1));}
        finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
    }
    public string Summary=>$"{Gpu.Family}   /   {(Gpu.MiB>0?$"{Gpu.MiB/1024.0:0.#} GB VRAM":"VRAM unknown")}   /   {RamMiB/1024.0:0} GB RAM   /   {Threads} threads";
}

// Radeon preview. Use physical core classes rather than counting SMT siblings.
// Keep manual On and Recovery independent of the topology recommendation.
static class RadeonScheduling
{
    static readonly Lazy<(int Fast,bool Hybrid)> Topology=new(Detect);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetLogicalProcessorInformationEx(int relation,[Out] byte[]? data,ref uint bytes);

    internal static bool UseOverlap(int fast,bool hybrid)=>fast>=(hybrid?8:12);

    internal static bool UseOverlap(Gpu board,int fast,bool hybrid)
    {
        if(board.MiB is >0 and <8192)return false;
        // Allow recent discrete boards with headroom on eight-core CPUs.
        // Leave mixed-core, unidentified and memory-constrained PCs conservative.
        if(!hybrid && board.RadeonFamily is 7 or 9 && board.MiB>=12288)return fast>=8;
        if(!hybrid && board.RadeonFamily==6 && board.MiB>=10240)return fast>=10;
        return UseOverlap(fast,hybrid);
    }

    internal static bool Auto(Gpu board)=>UseOverlap(board,Topology.Value.Fast,Topology.Value.Hybrid);

    static (int Fast,bool Hybrid) Detect()
    {
        uint bytes=0;
        GetLogicalProcessorInformationEx(0,null,ref bytes);
        if(bytes is <10 or >1048576)return default;
        var data=new byte[bytes];
        if(!GetLogicalProcessorInformationEx(0,data,ref bytes))return default;
        var classes=new List<byte>();
        for(int pos=0;pos+10<=bytes;)
        {
            int length=BitConverter.ToInt32(data,pos+4);
            if(length<10 || length>bytes-pos)return default;
            if(BitConverter.ToInt32(data,pos)==0)classes.Add(data[pos+9]);
            pos+=length;
        }
        if(classes.Count==0)return default;
        byte high=classes.Max();
        return (classes.Count(c=>c==high),classes.Any(c=>c!=high));
    }
}
