using System.IO.Pipes;
using System.Security.Principal;

namespace RetroHub.App;

// One process per interactive user session, independent of install/build path.
internal static class WindowsInstance
{
    public const string MutexName = "Local\\RetroHub.App";
    static Mutex? _mutex;
    static readonly CancellationTokenSource Stop = new();
    static Action<char>? _activate;
    static char? _pending;
    static readonly string PipeName = "RetroHub.Activate." + WindowsIdentity.GetCurrent().User!.Value + "." + System.Diagnostics.Process.GetCurrentProcess().SessionId;
    public static bool Background => Environment.GetCommandLineArgs().Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

    public static bool Enter()
    {
        _mutex = new Mutex(false, MutexName);
        bool primary;
        try { primary = _mutex.WaitOne(0); } catch (AbandonedMutexException) { primary = true; }
        char command = Environment.GetCommandLineArgs().Contains("--exit", StringComparer.OrdinalIgnoreCase) ? 'X' : Background ? 'B' : 'O';
        if (!primary)
        {
            Task.Run(async () =>
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.ConnectAsync(3000); await pipe.WriteAsync(new byte[] { (byte)command }); }
                catch (Exception ex) when (ex is IOException or TimeoutException) { }
            }).GetAwaiter().GetResult();
            return false;
        }
        if (command == 'X') return false;
        _ = Task.Run(ListenAsync); return true;
    }
    public static void Attach(Action<char> activate)
    {
        _activate = activate;
        if (_pending is char command) { _pending = null; activate(command); }
    }
    static async Task ListenAsync()
    {
        while (!Stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(Stop.Token);
                byte[] data = new byte[1];
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token); timeout.CancelAfter(3000);
                if (await pipe.ReadAsync(data, timeout.Token) != 1 || data[0] is not ((byte)'O' or (byte)'B' or (byte)'X')) continue;
                if (data[0] == 'B') continue; // Startup must not hide an already-open window.
                if (_activate is { } activate) activate((char)data[0]); else _pending = (char)data[0];
            }
            catch (OperationCanceledException) { }
            catch (IOException) { if (!Stop.IsCancellationRequested) await Task.Delay(200); }
        }
    }
    public static void Close() { Stop.Cancel(); _mutex?.Dispose(); _mutex = null; }
}
