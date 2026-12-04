namespace RetroHub.Sync;

public static class DolphinAudio
{
    // The embedded Windows build has WASAPI but no Cubeb. Dolphin otherwise
    // defaults to NullSound, which discards samples without reporting an error.
    public static void EnsureWindowsOutput(string saveDirectory)
    {
        var directory = Path.Combine(saveDirectory, "Config");
        var path = Path.Combine(directory, "Dolphin.ini");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        var inDsp = false;
        var insertAt = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inDsp)
                    break;
                inDsp = line.Equals("[DSP]", StringComparison.OrdinalIgnoreCase);
                if (inDsp)
                    insertAt = i + 1;
                continue;
            }
            if (!inDsp)
                continue;
            var equals = line.IndexOf('=');
            if (equals < 0 || !line[..equals].Trim().Equals("Backend", StringComparison.OrdinalIgnoreCase))
                continue;
            var backend = line[(equals + 1)..].Trim().Trim('"');
            // Keep an explicitly selected working backend and all volume,
            // mute, controller and memory-card settings.
            if (backend.Length > 0 && backend != "No Audio Output" && backend != "Null" && backend != "Cubeb")
                return;
            lines[i] = "Backend = WASAPI (Exclusive Mode)";
            Directory.CreateDirectory(directory);
            File.WriteAllLines(path, lines);
            return;
        }
        if (insertAt < 0)
        {
            lines.Add("[DSP]");
            insertAt = lines.Count;
        }
        lines.Insert(insertAt, "Backend = WASAPI (Exclusive Mode)");
        Directory.CreateDirectory(directory);
        File.WriteAllLines(path, lines);
    }
}
