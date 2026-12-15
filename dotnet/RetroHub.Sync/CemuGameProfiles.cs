using System.IO.Compression;

namespace RetroHub.Sync;

public static class CemuGameProfiles
{
    // The direct Android core and the desktop Cemu frontend resolve system folders differently.
    internal static string DataDirectory(string? system, string saves, bool directAndroid)
    {
        if (string.IsNullOrEmpty(system))
            return Path.Combine(saves, "Cemu");
        system = Path.TrimEndingDirectorySeparator(system);
        if (File.Exists(Path.Combine(system, "keys.txt"))) return system;
        var nested = Path.Combine(system, "Cemu");
        return directAndroid ? (Directory.Exists(nested) ? nested : system)
            : (Path.GetFileName(system) == "Cemu" ? system : nested);
    }

    static readonly object Gate = new();
    static readonly Lazy<byte[]> Bundle = new(() =>
    {
        using var stream = typeof(CemuGameProfiles).Assembly.GetManifestResourceStream("RetroHub.Cemu.GameProfiles")
            ?? throw new InvalidDataException("The bundled Wii U game profiles are missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    });
    static readonly Lazy<string> BundleVersion = new(() => Convert.ToHexString(SHA256.HashData(Bundle.Value)));

    public static void Prepare(string? system, string saves, bool directAndroid)
    {
        var directory = Path.Combine(DataDirectory(system, saves, directAndroid), "gameProfiles", "default");
        lock (Gate)
        {
            Directory.CreateDirectory(directory);
            var marker = Path.Combine(directory, ".retrohub-profiles");
            var previous = File.Exists(marker) ? File.ReadAllLines(marker) : [];
            if (previous.FirstOrDefault() == BundleVersion.Value) return;
            // Never replace a locally edited default. Cemu also checks the user's
            // gameProfiles/<title>.ini in the parent directory before these defaults.
            var owned = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in previous.Skip(1))
            {
                var fields = line.Split(' ', 2);
                if (fields.Length == 2 && fields[0].Length == 20 && fields[0].EndsWith(".ini", StringComparison.Ordinal)
                    && fields[0][..16].All(Uri.IsHexDigit))
                    owned[fields[0]] = fields[1];
            }
            var installed = new StringBuilder().AppendLine(BundleVersion.Value);
            using var zip = new ZipArchive(new MemoryStream(Bundle.Value, writable: false), ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                string destination = Path.Combine(directory, entry.Name);
                owned.Remove(entry.Name, out string? priorHash);
                using var input = entry.Open();
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                bytes.Position = 0;
                string hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (File.Exists(destination))
                {
                    string existing = FileHash(destination);
                    if (existing != hash && existing != priorHash) continue;
                    if (existing == hash)
                    {
                        installed.AppendLine(entry.Name + " " + hash);
                        continue;
                    }
                }
                bytes.Position = 0;
                AtomicWrite(destination, bytes);
                installed.AppendLine(entry.Name + " " + hash);
            }
            foreach (var (name, hash) in owned)
            {
                var path = Path.Combine(directory, name);
                if (File.Exists(path) && FileHash(path) == hash) File.Delete(path);
            }
            using var version = new MemoryStream(Encoding.ASCII.GetBytes(installed.ToString()));
            AtomicWrite(marker, version);
        }
    }

    static string FileHash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    static void AtomicWrite(string path, Stream input)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(file);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
