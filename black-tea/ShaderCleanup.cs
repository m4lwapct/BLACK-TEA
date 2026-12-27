// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace BlackTea;

// Only hashed translations and driver PSO blobs. Pipeline recordings, vendor
// caches, streaming archives, saves and bundled replacements are never targets.
internal static class ShaderCleanup
{
    internal record Location(string Label, string Root);
    internal readonly record struct Entry(string Bucket, string Name, long Bytes, DateTime Written, bool Shader);
    internal record Snapshot(Location Source, List<Entry> Files, int Unreadable);
    internal record Result(int Removed, long Bytes, int Skipped, bool Stopped);

    static readonly Regex Blobs = new(@"^blobs(?:-pix|-[0-9a-f]{16}|-windows-v1-[0-9a-f]{64}-[0-9a-f]{16}-[a-z0-9-]{1,48})?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static bool Hex(string s, int size) => s.Length == size && s.All(char.IsAsciiHexDigit);
    static bool Regular(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.System)) == 0;

    internal static List<Location> Sources(Preferences prefs, string home)
    {
        var list = new List<Location>();
        void Add(string title, string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\")) return;
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (path.Length <= 3 || !Directory.Exists(path) || path[1] != ':') return;
            int pos = list.FindIndex(x => x.Root.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (pos < 0) list.Add(new(title, path));
            else if (title.StartsWith("VODKA") && list[pos].Label.StartsWith("BLACK-TEA"))
                list[pos] = new("BLACK-TEA + VODKA (shared)", path);
        }
        Add("BLACK-TEA", prefs.CacheAt(home));
        Add("BLACK-TEA default", Path.Combine(home, "cache"));
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Preferences.Vodka, "launcher-config.json")));
            if (json.RootElement.GetProperty("paths").TryGetProperty("cacheDir", out var path))
                Add("VODKA (configured)", path.GetString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) {}
        Add("VODKA default", Path.Combine(Preferences.Vodka, "cache"));
        Add("Shared source", prefs.Cache);
        return list;
    }

    static bool PlainTree(DirectoryInfo? dir)
    {
        for (; dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    internal static Snapshot Scan(Location source, CancellationToken token)
    {
        var files = new List<Entry>();
        int errors = 0;
        var root = new DirectoryInfo(source.Root);
        if (!PlainTree(root) || root.Parent == null) return new(source, files, 1);
        void Visit(DirectoryInfo dir, Action<DirectoryInfo> action)
        {
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            try
            {
                foreach (var child in dir.EnumerateDirectories())
                {
                    token.ThrowIfCancellationRequested();
                    if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint)) action(child);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors++; }
        }
        void Collect(DirectoryInfo tree, bool shader)
        {
            Visit(tree, bucket => {
                if (!Hex(bucket.Name, 2)) return;
                try
                {
                    foreach (var f in bucket.EnumerateFiles())
                    {
                        token.ThrowIfCancellationRequested();
                        if (Regular(f.Attributes) && Hex(f.Name, shader ? 62 : 30) && f.Length >= 12)
                            files.Add(new(bucket.FullName, f.Name, f.Length, f.LastWriteTimeUtc, shader));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors++; }
            });
        }
        Collect(new(Path.Combine(root.FullName, "shaders")), true);
        Visit(new(Path.Combine(root.FullName, "pipelines")), d => { if (Blobs.IsMatch(d.Name)) Collect(d, false); });
        return new(source, files, errors);
    }

    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824d:0.00} GiB" :
        bytes >= 1L << 20 ? $"{bytes / 1048576d:0.0} MiB" : bytes >= 1024 ? $"{bytes / 1024d:0.#} KiB" : $"{bytes} B";

    internal static Result Remove(IEnumerable<Entry> selected, DateTime cutoff, CancellationToken token,
        Func<bool> running, IProgress<int>? progress = null)
    {
        // Share a bounded pool across all selected roots. Each file still has
        // its own validated exclusive handle. Only one worker polls processes.
        int removed = 0, processed = 0, stopped = 0;
        long bytes = 0, nextCheck = 0;
        object gate = new();
        bool Stop()
        {
            if (token.IsCancellationRequested || Volatile.Read(ref stopped) != 0) return true;
            if (Environment.TickCount64 < Volatile.Read(ref nextCheck)) return false;
            lock (gate)
            {
                if (stopped != 0 || token.IsCancellationRequested) return true;
                if (Environment.TickCount64 >= nextCheck)
                {
                    if (running()) { Volatile.Write(ref stopped, 1); return true; }
                    Volatile.Write(ref nextCheck, Environment.TickCount64 + 150);
                }
                return false;
            }
        }
        if (Stop()) return new(0, 0, 0, true);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        Parallel.ForEach(selected, options, (entry, loop) =>
        {
            if (Stop()) { loop.Stop(); return; }
            if (entry.Written < cutoff && TryRemove(entry))
            {
                Interlocked.Increment(ref removed);
                Interlocked.Add(ref bytes, entry.Bytes);
            }
            int done = Interlocked.Increment(ref processed);
            if ((done & 255) == 0) progress?.Report(done);
        });
        progress?.Report(processed);
        return new(removed, bytes, processed - removed, stopped != 0 || token.IsCancellationRequested);
    }

    [ThreadStatic] static char[]? pathBuffer;

    // Open without following file links. Validate and mark the same exclusive
    // handle for deletion so a concurrent rename cannot swap in another file.
    static bool TryRemove(Entry item)
    {
        try
        {
            string path = Path.Combine(item.Bucket, item.Name);
            if (!Hex(item.Name, item.Shader ? 62 : 30) || !Hex(Path.GetFileName(item.Bucket), 2)) return false;
            string parent = Path.GetDirectoryName(item.Bucket)!;
            if (item.Shader ? Path.GetFileName(parent) != "shaders" :
                !Blobs.IsMatch(Path.GetFileName(parent)) || Path.GetFileName(Path.GetDirectoryName(parent)) != "pipelines") return false;
            // Windows pipeline buckets can reach MAX_PATH even under an ordinary
            // profile. Use extended syntax only for canonical local drive paths.
            string openPath = path;
            if (path.Length >= 260)
            {
                if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                    !Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path) return false;
                openPath = @"\\?\" + path;
            }
            using var h = CreateFileW(openPath, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (h.IsInvalid || !GetFileInformationByHandle(h, out var info) || !Regular(info.Attributes) || info.Links != 1 ||
                (((long)info.SizeHigh << 32) | info.SizeLow) != item.Bytes ||
                (((long)info.WriteHigh << 32) | info.WriteLow) != item.Written.ToFileTimeUtc()) return false;
            if (pathBuffer == null || pathBuffer.Length < path.Length + 8)
                pathBuffer = new char[Math.Max(512, path.Length + 8)];
            uint len = GetFinalPathNameByHandleW(h, pathBuffer, (uint)pathBuffer.Length, 0);
            if (len != path.Length + 4 || !pathBuffer.AsSpan(0,4).SequenceEqual(@"\\?\") ||
                !MemoryExtensions.Equals(pathBuffer.AsSpan(4,path.Length),path.AsSpan(), StringComparison.OrdinalIgnoreCase)) return false;
            Span<byte> tag = stackalloc byte[8];
            if (RandomAccess.Read(h, tag, 0) != 8) return false;
            if (item.Shader ? !tag[..3].SequenceEqual("VSH"u8) || tag[3] < '1' || tag[3] > '5' :
                !tag.SequenceEqual("VICBLOB1"u8)) return false;
            int delete = 1;
            return SetFileInformationByHandle(h, 4, ref delete, sizeof(int));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public FileAttributes Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] buffer, uint size, uint flags);
    [DllImport("kernel32.dll")]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref int data, uint size);
}
