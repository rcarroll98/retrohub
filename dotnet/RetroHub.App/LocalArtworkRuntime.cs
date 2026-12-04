#if WINDOWS
using System.Diagnostics;

namespace RetroHub.App;

static class LocalArtworkRuntime
{
    public const string Checkpoint = "v1-5-pruned-emaonly.safetensors";
    static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RetroHub", "LocalArtwork", "ComfyUI_windows_portable");
    public static bool Installed => File.Exists(Path.Combine(Root, "python_embeded", "python.exe")) && File.Exists(Path.Combine(Root, "ComfyUI", "main.py"));
    public static bool HasModel => File.Exists(Path.Combine(Root, "ComfyUI", "models", "checkpoints", Checkpoint));
    public static async Task StartAsync()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        try { using var response = await http.GetAsync("http://127.0.0.1:8188/system_stats"); if (response.IsSuccessStatusCode) return; }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
        if (!Installed) throw new IOException("The local ComfyUI runtime is not installed on this PC.");
        var start = new ProcessStartInfo(Path.Combine(Root, "python_embeded", "python.exe"))
        { WorkingDirectory = Path.Combine(Root, "ComfyUI"), UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-s", "main.py", "--listen", "127.0.0.1", "--port", "8188", "--disable-auto-launch", "--disable-all-custom-nodes", "--offline", "--disable-assets" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("The local image server did not start.");
    }
}
#endif
