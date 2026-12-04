using System.IO.Compression;

namespace RetroHub.Sync;

public sealed class BiosPackage
{
    public string System { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public long Size { get; set; }
}

// Only immutable firmware goes here. Disks, EEPROMs, NVRAM and saves are local.
public static class BiosSync
{
    static readonly object InstallGate = new();
    public const long MaximumBytes = 64 * 1024 * 1024;
    public static bool Valid(BiosPackage p) => p.System is "ps2" or "xbox"
        && Identifiers.IsSha256(p.ContentHash) && p.Size is > 0 and <= MaximumBytes;

    internal static bool Allowed(string system, string path, long size)
    {
        if (!SafePath(path) || size <= 0) return false;
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name.Contains("eeprom") || name.Contains("nvram")) return false;
        string ext = Path.GetExtension(name);
        return system switch
        {
            "ps2" => (ext is ".bin" or ".rom" or ".rom0" or ".rom1" or ".rom2" or ".erom")
                && size <= 8 * 1024 * 1024,
            "xbox" => (ext is ".bin" or ".rom")
                && (size == 512 || size is >= 256 * 1024 and <= 4 * 1024 * 1024 && size % 65536 == 0),
            _ => false
        };
    }

    static bool SafePath(string path) => path.Length is > 0 and <= 240 && !path.Contains('\\')
        && path.Split('/').Length <= 5 && path.Split('/').All(p => p.Length > 0 && p is not "." and not ".."
            && p == p.TrimEnd(' ', '.') && !p.Any(c => c < 32 || "<>:\"|?*".Contains(c))
            && !Reserved(p.Split('.')[0]));
    static bool Reserved(string name) => new[] { "CON", "PRN", "AUX", "NUL" }.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && name[3] is >= '1' and <= '9';

    static void CopyExact(Stream input, Stream output, long length)
    {
        byte[] buffer = new byte[81920]; long copied = 0; int count;
        while ((count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, length - copied + 1))) > 0)
        {
            copied += count;
            if (copied > length) throw new InvalidDataException("BIOS size changed or exceeds its declared length.");
            output.Write(buffer, 0, count);
        }
        if (copied != length) throw new InvalidDataException("BIOS data is incomplete.");
    }

    public static BiosPackage? Publish(Catalog catalog, FileStore files, string system, string? directory)
    {
        if (system is not ("ps2" or "xbox")) throw new ArgumentException("Unknown BIOS system.");
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        var candidates = new List<(string Path, string Name, long Size)>();
        var pending = new Stack<(string Path, int Depth)>(); pending.Push((directory, 0));
        int entries = 0; long total = 0;
        while (pending.TryPop(out var folder))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder.Path))
            {
                if (++entries > 4096) throw new IOException("Select a BIOS-only folder to sync firmware.");
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (folder.Depth < 4) pending.Push((path, folder.Depth + 1));
                    continue;
                }
                var info = new FileInfo(path);
                string name = Path.GetRelativePath(directory, path).Replace('\\', '/');
                if (!Allowed(system, name, info.Length)) continue;
                total += info.Length;
                if (total > MaximumBytes || candidates.Count >= 128) throw new IOException("BIOS sync is limited to 128 files / 64 MB per folder.");
                candidates.Add((path, name, info.Length));
            }
        }
        if (candidates.Count == 0) return null;
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in candidates.OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (!names.Add(file.Name)) throw new IOException("BIOS names must be unique across devices.");
                var entry = archive.CreateEntry(file.Name, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var source = File.OpenRead(file.Path); using var destination = entry.Open();
                CopyExact(source, destination, file.Size);
                if (source.Length != file.Size) throw new IOException("BIOS changed during sync. Retry.");
            }
        }
        if (output.Length > MaximumBytes) throw new IOException("BIOS package exceeds 64 MB.");
        output.Position = 0;
        var package = new BiosPackage { System = system, ContentHash = files.Import(output), Size = output.Length };
        catalog.AddBiosPackage(package); catalog.NoteFile(package.ContentHash, package.Size);
        return package;
    }

    public static void Import(ManifestDocument manifest, Catalog catalog, FileStore files)
    {
        foreach (var package in manifest.Bios.Where(Valid).Take(128))
        {
            if (!files.Contains(package.ContentHash) || files.Length(package.ContentHash) != package.Size) continue;
            using var stream = files.Open(package.ContentHash);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            Validate(archive, package.System);
            catalog.AddBiosPackage(package);
        }
    }

    static void Validate(ZipArchive archive, string system)
    {
        if (archive.Entries.Count is 0 or > 128) throw new InvalidDataException("Invalid BIOS package.");
        long total = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            total += entry.Length;
            if (!Allowed(system, entry.FullName, entry.Length) || total > MaximumBytes || !names.Add(entry.FullName))
                throw new InvalidDataException("Invalid BIOS package entry.");
        }
    }

    // Content-addressed bundles never overwrite the user's existing BIOS files.
    public static string? InstallAvailable(Catalog catalog, FileStore files, string system, string root)
    {
        lock (InstallGate) return Install(catalog, files, system, root);
    }
    static string? Install(Catalog catalog, FileStore files, string system, string root)
    {
        foreach (var package in catalog.BiosPackages().Where(p => p.System == system && files.Contains(p.ContentHash)))
        {
            string destination = Path.Combine(root, system, package.ContentHash);
            if (Directory.Exists(destination)) return destination;
            string staging = destination + "." + Guid.NewGuid().ToString("N");
            try
            {
                using var stream = files.Open(package.ContentHash);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                Validate(archive, system);
                Directory.CreateDirectory(staging);
                foreach (var entry in archive.Entries)
                {
                    string path = Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var source = entry.Open(); using var target = File.Create(path); CopyExact(source, target, entry.Length);
                }
                Directory.Move(staging, destination);
                return destination;
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }
        return null;
    }
}

public sealed partial class Catalog
{
    void EnsureBios() => Execute("CREATE TABLE IF NOT EXISTS BiosPackages (SystemName TEXT NOT NULL, ContentHash TEXT NOT NULL, Size INTEGER NOT NULL, PRIMARY KEY(SystemName, ContentHash))");
    public void AddBiosPackage(BiosPackage package)
    {
        if (!BiosSync.Valid(package)) throw new ArgumentException("Invalid BIOS package.");
        lock (_gate)
        {
            EnsureBios();
            Execute("INSERT OR IGNORE INTO BiosPackages (SystemName,ContentHash,Size) VALUES ($system,$hash,$size)",
                ("$system", package.System), ("$hash", package.ContentHash), ("$size", package.Size));
        }
    }
    public IReadOnlyList<BiosPackage> BiosPackages()
    {
        lock (_gate)
        {
            EnsureBios();
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT SystemName,ContentHash,Size FROM BiosPackages ORDER BY rowid";
            using var reader = command.ExecuteReader(); var result = new List<BiosPackage>();
            while (reader.Read()) result.Add(new() { System = reader.GetString(0), ContentHash = reader.GetString(1), Size = reader.GetInt64(2) });
            return result;
        }
    }
}
