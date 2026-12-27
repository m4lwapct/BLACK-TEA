// BLACK-TEA | GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace BlackTea;

// Local, device-wide utilization. Never call a driver from the render,
// output-reader or dispatcher threads. Reject ambiguous multi-GPU setups.
internal sealed class GpuLoad : IDisposable
{
    const string Library="nvml.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlInit_v2")] static extern int Init();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlDeviceGetCount_v2")] static extern int Devices(out uint n);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlDeviceGetHandleByIndex_v2")] static extern int Device(uint index,out IntPtr device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlDeviceGetUtilizationRates")] static extern int Read(IntPtr device,out Rates rates);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlShutdown")] static extern int Shutdown();
    [StructLayout(LayoutKind.Sequential)]
    struct Rates { public uint Gpu, Memory; }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo { public ulong Total, Free, Used; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, EntryPoint="nvmlDeviceGetMemoryInfo")]
    static extern int ReadMemory(IntPtr device,out MemoryInfo info);

    // Usage is not the memory-controller utilization reported by Read().
    // Keep this path independent of frame rate telemetry and launch settings.
    internal static async Task WatchMemory(Action<int,int> update,CancellationToken cancel)
    {
        try {
            if(cancel.IsCancellationRequested || Init()!=0)return;
            try {
                if(Devices(out uint n)!=0 || n!=1 || Device(0,out var gpu)!=0)return;
                while(!cancel.IsCancellationRequested){
                    if(ReadMemory(gpu,out var m)!=0 || m.Total<1048576 || m.Used>m.Total)return;
                    update((int)(m.Total>>20),(int)(m.Used>>20));
                    await Task.Delay(3000,cancel).ConfigureAwait(false);
                }
            } finally {Shutdown();}
        } catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or OperationCanceledException) { }
    }

    readonly object gate=new();
    volatile bool stop;
    int sum,count;
    public void Start() => _=Task.Run(Poll);
    async Task Poll()
    {
        try {
            if(stop || Init()!=0)return;
            try {
                if(Devices(out uint n)!=0 || n!=1 || Device(0,out var gpu)!=0)return;
                while(!stop) {
                    if(Read(gpu,out var value)!=0)return;
                    Record(value.Gpu);
                    await Task.Delay(1000).ConfigureAwait(false);
                }
            } finally { Shutdown(); }
        } catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }
    internal void Record(uint value)
    {
        if(value>100)return;
        lock(gate){ sum+=(int)value; count++; }
    }
    public string Drain()
    {
        lock(gate) {
            var line=count is >=3 and <=8?$" device_busy_sum={sum} device_busy_samples={count}":"";
            (sum,count)=(0,0);
            return line;
        }
    }
    public void Dispose()=>stop=true;
}
