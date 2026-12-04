namespace RetroHub.Sync;

public sealed record HostProofRequest(string HostPath, string CorePath, string RomPath, string SaveDirectory);

public sealed record HostProofResult(bool Started, int? ExitCode, bool WindowOpened, IReadOnlyList<string> SaveFiles, string Detail);

public static class HostProof
{
    public static ProcessStartInfo CreateStartInfo(HostProofRequest request)
    {
        var info = new ProcessStartInfo(request.HostPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        info.ArgumentList.Add("--core");
        info.ArgumentList.Add(request.CorePath);
        info.ArgumentList.Add("--rom");
        info.ArgumentList.Add(request.RomPath);
        info.ArgumentList.Add("--save-dir");
        info.ArgumentList.Add(request.SaveDirectory);
        return info;
    }

    public static async Task<HostProofResult> RunAsync(HostProofRequest request, CancellationToken ct = default)
    {
        if (!File.Exists(request.HostPath))
        {
            return new HostProofResult(
                false,
                null,
                false,
                [],
                "retrohub-host was not found. The shared library stays in place. Mac launch needs a native host when Mac Catalyst cannot start this binary.");
        }
        Directory.CreateDirectory(request.SaveDirectory);
        Process? process;
        try
        {
            process = Process.Start(CreateStartInfo(request));
        }
        catch (Exception ex)
        {
            return new HostProofResult(
                false,
                null,
                false,
                [],
                "Mac Catalyst could not start retrohub-host. The shared library stays in place. Use a native macOS host for launch. " + ex.Message);
        }
        if (process is null)
        {
            return new HostProofResult(false, null, false, [], "retrohub-host did not start.");
        }
        using (process)
        {
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var stderr = await stderrTask;
            await stdoutTask;
            var saves = Directory.Exists(request.SaveDirectory)
                ? Directory.GetFiles(request.SaveDirectory).Select(Path.GetFileName).Where(name => name is not null).Select(name => name!).OrderBy(name => name, StringComparer.Ordinal).ToList()
                : [];
            var window = process.ExitCode == 0 && !stderr.Contains("could not open a window", StringComparison.Ordinal);
            var detail = window ? "retrohub-host opened its window and exited." : stderr.Trim();
            return new HostProofResult(true, process.ExitCode, window, saves, detail);
        }
    }
}
