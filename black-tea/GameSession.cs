// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackTea;

// Keep the process handle for the entire session. A same-name process
// started in another launcher never receives a close or terminate request.
record CompileBatch(long Done,long Total)
{
    internal double Ratio=>Math.Clamp((double)Done/Total,0,1);
    internal static CompileBatch? Parse(string text)
    {
        var m=Regex.Match(text,@"^PROGRESS\s+(\d+)/(\d+)\s*$");
        return m.Success && long.TryParse(m.Groups[1].Value,out long n) && long.TryParse(m.Groups[2].Value,out long total)
            && total>0 && n<=total?new(n,total):null;
    }
}

sealed class GameSession : IDisposable
{
    readonly GpuLoad? load;
    internal volatile int AllocationMiB=-1;
    readonly Process process;
    readonly TextWriter log;
    readonly string sessionPath;
    public bool GpuReportSaved { get; private set; }
    readonly Stopwatch clock=new();
    public bool Preparing {get;}
    public bool StopRequested {get; private set;}
    public bool Forced {get; private set;}
    volatile bool finished;
    public bool Finished => finished;
    volatile bool disposed;
    long lastUi;
    int lateUi;
    public void UiTick() => Interlocked.Exchange(ref lastUi, Environment.TickCount64);
    void Note(string message)
    {
        try {
            log.WriteLine($"[session] {Elapsed} {message}");
            log.Flush();
        } catch(IOException) { LogError=true; }
          catch(ObjectDisposedException) { }
    }
    void CheckUi(object? unused)
    {
        long lag=Environment.TickCount64-Interlocked.Read(ref lastUi);
        int next=lag>=5000?1:0;
        if(!finished && Interlocked.Exchange(ref lateUi,next)!=next)
            Note(next==1?$"Launcher dispatcher delay {lag} ms":"Launcher dispatcher resumed");
    }
    public string? GuestFault {get; private set;}
    public bool DeviceLost {get; private set;}
    public bool LogError {get; private set;}
    volatile string? progress,adaptive;
    internal string? Decision => adaptive?.StartsWith("Adaptive selected ")==true?adaptive:null;
    internal volatile CompileBatch? Batch;
    public string Status => adaptive ?? progress ?? (Preparing?"Reading shader containers…":"Game running");
    public string Elapsed => clock.Elapsed.ToString(@"hh\:mm\:ss");

    public GameSession(ProcessStartInfo info,bool shaders,string logPath,string header,bool sampleNvidia=false)
    {
        if(!shaders && sampleNvidia)load=new GpuLoad();
        sessionPath=logPath;
        Preparing=shaders;
        if(!shaders && info.Environment.ContainsKey("BLACK_TEA_ADAPTIVE"))
            adaptive="Adaptive requested   •   Waiting for the core";
        process=new Process {StartInfo=info};
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        log=TextWriter.Synchronized(new StreamWriter(logPath,false,Encoding.UTF8));
        log.WriteLine(header);
        log.WriteLine(info.Environment.ContainsKey("BLACK_TEA_CACHE_SOURCE") ?
            "External shader lookup enabled" : "Local shader cache only");
        process.OutputDataReceived+=Capture;
        process.ErrorDataReceived+=Capture;
    }

    void Capture(object sender,DataReceivedEventArgs e)
    {
        if(e.Data is not string line)return;
        if(line.Contains("card memory summary") && Regex.Match(line,@"\bcard_mb=(\d+)") is {Success:true} memory &&
            int.TryParse(memory.Groups[1].Value,out int used))AllocationMiB=used;
        bool firstFault=GuestFault==null && (GuestFault=SessionReview.ReadFault(line))!=null;
        if(SessionReview.IsDeviceFailure(line)) DeviceLost=true;
        try
        {
            if(load!=null && line.Contains("frame preparation: mean us per frame"))line+=load.Drain();
            log.WriteLine(line);
            if(firstFault || line.Contains("draws/frame") || line.Contains("host GPU failure") ||
               line.Contains("BLACK-TEA GPU fault") || line.Contains("BLACK-TEA DRED"))log.Flush();
        }
        catch(IOException){LogError=true;}
        catch(ObjectDisposedException) when(disposed){return;}
        if(line.Contains("BLACK-TEA adaptive active |"))adaptive="Adaptive active   •   Drive a steady route to compare frame times";
        if(line.Contains("BLACK-TEA adaptive restarting after graphics edit"))adaptive="Adaptive restarted   •   Waiting for comparable frames";
        if(line.Contains("BLACK-TEA adaptive winner="))adaptive=Report.AdaptiveResult(line)??adaptive;
        if(Preparing && line.StartsWith("PROGRESS ")) { Batch=CompileBatch.Parse(line);progress="Shaders   "+line[9..]; }
        else if(Preparing && line.StartsWith("containers   scanning") &&
            Regex.Match(line,@"unique shaders: (\d+), processed: (\d+)") is {Success:true} scan)
            progress=$"Scanning   •   {scan.Groups[2].Value} of {scan.Groups[1].Value} found shaders processed";
        else if(line.Contains("cache reuse checkpoint=") &&
            Regex.Match(line,@"shader_hits=(\d+) shader_misses=(\d+)") is { Success:true } cache)
            progress=$"Shader cache   •   {cache.Groups[1].Value} hits   /   {cache.Groups[2].Value} compiled";
    }

    public async Task<int> Run()
    {
        process.Start();
        load?.Start();
        clock.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        UiTick();
        using var health=new System.Threading.Timer(CheckUi,null,2000,2000);
        Note("Core started");
        await process.WaitForExitAsync().ConfigureAwait(false);
        load?.Dispose();
        Note($"Core exited with code {process.ExitCode}");
        // The dashboard may read the final crash lines before Dispose runs.
        try {log.Flush();}
        catch(IOException){LogError=true;}
        if(!Preparing && !Forced && (DeviceLost || GpuCrashReport.DeviceExit(process.ExitCode))) {
            DeviceLost=true;
            GpuReportSaved=GpuCrashReport.TrySave(sessionPath,process.ExitCode);
        }
        finished=true;
        clock.Stop();
        return process.ExitCode;
    }

    // Retry while the game is still opening its first window. WM_CLOSE
    // enters the core's normal exit path, including pending saves.
    public async Task<bool> RequestClose(int timeoutMs=8000)
    {
        StopRequested=true;
        // A window query can stall on a blocked desktop. Neither opening
        // nor closing another process's window belongs on the dispatcher.
        var timer=Stopwatch.StartNew();
        var request=Task.Run(async () => {
            Note("Clean close requested");
            while(!Finished && timer.ElapsedMilliseconds<timeoutMs)
            {
                try {
                    if(disposed || Finished || process.HasExited)return;
                    process.Refresh();
                    if(disposed || Finished || timer.ElapsedMilliseconds>=timeoutMs)return;
                    if(process.CloseMainWindow()){ Note("WM_CLOSE posted"); return; }
                } catch(InvalidOperationException) when(Finished || disposed) { return; }
                await Task.Delay(100).ConfigureAwait(false);
            }
        });
        while(!Finished && timer.ElapsedMilliseconds<timeoutMs)
        {
            if(request.IsFaulted)await request.ConfigureAwait(false);
            await Task.Delay(80).ConfigureAwait(false);
        }
        if(!Finished)Note("Clean close timed out");
        return Finished;
    }
    public void ForceStop()
    {
        if(Finished || process.HasExited)return;
        try { process.Kill(); Forced=true; StopRequested=true; }
        catch(InvalidOperationException) when(process.HasExited) { }
    }
    public void Dispose()
    {
        load?.Dispose();
        disposed=true;
        process.Dispose();
        try {log.Dispose();}
        catch(IOException){LogError=true;}
    }
}
