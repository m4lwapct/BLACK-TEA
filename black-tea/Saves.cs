// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackTea;

record Snapshot(string Root, int Slots, DateTime Newest, SortedDictionary<string,string> Hashes)
{
    public bool Same(Snapshot other) => Hashes.SequenceEqual(other.Hashes);
    public string Summary => $"{Slots} slots  •  {Newest.ToLocalTime():yyyy-MM-dd  HH:mm}";
}

// Only operate on the title's own default local account. Do not copy caches,
// settings, DLLs, crash dumps, or other accounts into the new installation.
static class Saves
{
    public const string Title = "7952987A";
    public const string Account = "0009000000000001";
    public const string Service = "00000000-0000-0000-0000-00007952987a";
    static readonly UTF8Encoding StrictUtf8 = new(false,true);
    static InvalidDataException Bad(string reason) => new("Cannot import saves. " + reason);
    static void Check(bool valid, string reason) { if (!valid) throw Bad(reason); }

    public static string? Locate(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        var full = Path.GetFullPath(folder);
        foreach (var path in new[]{full, Path.Combine(full,"saves"), Path.Combine(full,Title,"saves"),
                     Path.Combine(full,"data",Title,"saves")})
            if (Directory.Exists(Path.Combine(path,Account,Service))) return path;
        return null;
    }

    static void NoLinks(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (dir.Exists) Check(!dir.Attributes.HasFlag(FileAttributes.ReparsePoint), "Linked directories are not supported.");
    }

    static void ValidateVersion(string folder, string id, List<FileInfo> files)
    {
        var manifest = new FileInfo(Path.Combine(folder,"manifest"));
        Check(manifest.Exists && manifest.Length is > 0 and <= 65536, "Missing or incomplete manifest.");
        using var r = new BinaryReader(manifest.OpenRead());
        var fields = new List<string>();
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            int n = r.ReadInt32();
            Check(n >= 0 && n <= r.BaseStream.Length - r.BaseStream.Position && fields.Count < 258, "Invalid manifest length.");
            fields.Add(StrictUtf8.GetString(r.ReadBytes(n)));
        }
        Check(fields.Count >= 3, "Missing save data.");
        var name = fields[0];
        ulong hash = 14695981039346656037UL;
        foreach (var b in StrictUtf8.GetBytes(name)) hash = unchecked((hash ^ b) * 1099511628211UL);
        var readable = string.Concat(StrictUtf8.GetBytes(name).Select(b =>
            char.IsAsciiLetterOrDigit((char)b) || b == '-' || b == '_' ? ((char)b).ToString() : $"%{b:X2}"));
        readable = readable[..Math.Min(100,readable.Length)];
        Check(id.Equals($"{readable}~{hash:x16}", StringComparison.OrdinalIgnoreCase), "The save folder does not match the manifest.");
        int count = fields.Count - 2;
        Check(fields.Skip(2).Distinct().Count() == count, "Duplicate manifest entry.");
        var marker = new FileInfo(Path.Combine(folder,"blobs"));
        if (marker.Exists)
            Check(marker.Length == 4 && BitConverter.ToInt32(File.ReadAllBytes(marker.FullName)) == count, "The file count does not match the manifest.");
        for (int i = 0; i < count; i++)
            Check(files.Any(f => f.Name == i.ToString() && f.Length > 0), "Missing or empty save file.");
        Check(files.Count == count + (marker.Exists ? 2 : 1), "Unexpected file in a save slot.");
        if (Regex.IsMatch(name, @"^SARC\d{4}$"))
            Check(fields.Skip(2).Contains("Save Game Data") && fields.Skip(2).Contains("Save Game Header"),
                "Missing slot data or header.");
    }

    static FileSystemInfo[] Children(string path)
    {
        var entries = new DirectoryInfo(path).EnumerateFileSystemInfos().Take(2049).ToArray();
        Check(entries.Length <= 2048 && entries.All(e => !e.Attributes.HasFlag(FileAttributes.ReparsePoint)), "Linked paths or too many files.");
        return entries;
    }

    public static Snapshot Inspect(string root, bool requireSlots = true)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        NoLinks(root);
        string parent = root;
        foreach (string part in new[]{Account,Service})
        {
            var entries = Children(parent);
            Check(entries.Length == 1 && entries[0] is DirectoryInfo && entries[0].Name.Equals(part, StringComparison.OrdinalIgnoreCase),
                "This account or game ID is incompatible.");
            parent = entries[0].FullName;
        }
        var hashes = new SortedDictionary<string,string>(StringComparer.Ordinal);
        long total = 0;
        int slots = 0;
        DateTime newest = DateTime.MinValue;
        foreach (var container in Children(parent))
        {
            Check(container is DirectoryInfo && Regex.IsMatch(container.Name, @"^[A-Za-z0-9%_-]+~[0-9a-fA-F]{16}$"), "Unknown save folder name.");
            var versions = Children(container.FullName);
            if (versions.Length == 0) continue; // deleted slots may leave an empty directory
            bool isSlot = Regex.IsMatch(container.Name, @"^SARC[0-9]{4}~");
            foreach (var version in versions)
            {
                Check(version is DirectoryInfo && Regex.IsMatch(version.Name, @"^v[1-9][0-9]*$") &&
                    ulong.TryParse(version.Name[1..],out _), "Unknown save version.");
                var entries = Children(version.FullName);
                Check(entries.All(e => e is FileInfo), "Unexpected directory in a save slot.");
                var files = entries.Cast<FileInfo>().ToList();
                ValidateVersion(version.FullName,container.Name,files);
                foreach (var file in files)
                {
                    Check(file.Length <= 128L << 20 && (total += file.Length) <= 256L << 20 && hashes.Count < 8192, "Save data is too large.");
                    using var stream = file.OpenRead();
                    hashes.Add(Path.GetRelativePath(root,file.FullName),Convert.ToHexString(SHA256.HashData(stream)));
                    if (isSlot && file.Name == "0" && file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc;
                }
            }
            if (isSlot) slots++;
        }
        Check(slots > 0 || !requireSlots, "No save slots found.");
        return new(root,slots,newest,hashes);
    }

    public static string? LatestBackup(string target) => Directory.Exists(Path.GetDirectoryName(target))
        ? Directory.GetDirectories(Path.GetDirectoryName(target)!, "backup-*").OrderDescending(StringComparer.Ordinal).FirstOrDefault() : null;

    // Source is opened read-only. Move the old tree aside only after all hashes
    // and both snapshots match. Backups and staging stay on the same volume.
    public static bool Import(Snapshot preview, string target, Snapshot? previous, bool allowOlder = false, bool restore = false)
    {
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        NoLinks(target);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        using var gate = new FileStream(Path.Combine(parent,"transfer.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        string src = preview.Root + Path.DirectorySeparatorChar, dst = target + Path.DirectorySeparatorChar;
        Check(!src.StartsWith(dst,StringComparison.OrdinalIgnoreCase) && !dst.StartsWith(src,StringComparison.OrdinalIgnoreCase),
              "Choose a separate source and destination.");
        Check(Inspect(preview.Root,!restore).Same(preview),"The source changed. Check it again.");
        if (previous != null && previous.Same(preview) && Inspect(target,false).Same(previous)) return false;
        Check(allowOlder || previous == null || preview.Newest >= previous.Newest, "The current save is newer.");
        var staging = Path.Combine(parent,"stage-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(parent,$"backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(staging,Account,Service));
            foreach (var key in preview.Hashes.Keys)
            {
                var outFile = Path.Combine(staging,key);
                Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
                File.Copy(Path.Combine(preview.Root,key),outFile,false);
            }
            Check(Inspect(staging,!restore).Same(preview) && Inspect(preview.Root,!restore).Same(preview), "Files changed during transfer.");
            bool exists = Directory.Exists(target);
            Check(previous == null ? !exists || Children(target).Length == 0 : exists && Inspect(target,false).Same(previous),
                  "The destination changed. Check it again.");
            if (exists) Directory.Move(target,backup);
            try { Directory.Move(staging,target); }
            catch
            {
                if (exists && !Directory.Exists(target)) Directory.Move(backup,target);
                throw;
            }
            if (exists && previous == null) Directory.Delete(backup,false);
            return true;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
    }

    public static Snapshot? Existing(string target)
    {
        if (!Directory.Exists(target)) return null;
        NoLinks(target);
        return Children(target).Length == 0 ? null : Inspect(target,false);
    }
}
