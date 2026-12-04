namespace RetroHub.Sync;

public sealed class TcpPeerListener : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> _handler;
    private Task? _loop;

    public IPEndPoint Endpoint { get; }
    public BindChoice Bind { get; }

    private TcpPeerListener(TcpListener listener, BindChoice bind, Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler)
    {
        _listener = listener;
        _handler = handler;
        Bind = bind;
        Endpoint = (IPEndPoint)listener.LocalEndpoint;
    }

    public static TcpPeerListener ListenPublic(
        int port,
        Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler,
        IReadOnlyList<IPAddress>? candidates = null, bool allInterfaces = false)
    {
        var pool = candidates ?? BindAddress.LocalUnicast();
        var choice = BindAddress.Choose(pool);
        try
        {
            return Listen(choice, port, handler, allInterfaces);
        }
        catch (SocketException) when (choice.UsedTailscale)
        {
            var fallback = BindAddress.Choose(pool.Where(address => !BindAddress.IsTailscale(address)));
            return Listen(fallback with { Note = "fallback-after-bind-failure" }, port, handler, allInterfaces);
        }
    }

    public static TcpPeerListener Start(
        int port,
        Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler,
        IReadOnlyList<IPAddress>? candidates = null)
    {
        var pool = candidates ?? BindAddress.LocalUnicast();
        var choice = BindAddress.Choose(pool);
        TcpPeerListener listener;
        try
        {
            listener = Listen(choice, port, handler);
        }
        catch (SocketException) when (choice.UsedTailscale)
        {
            var fallback = BindAddress.Choose(pool.Where(address => !BindAddress.IsTailscale(address)));
            listener = Listen(fallback with { Note = "fallback-after-bind-failure" }, port, handler);
        }
        listener.Begin();
        return listener;
    }

    public void Begin()
    {
        if (_loop is not null) return;
        _loop = Task.Run(() => AcceptLoop(_handler, _cts.Token));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            if (_loop is not null)
                await _loop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }
        _cts.Dispose();
    }

    private static TcpPeerListener Listen(
        BindChoice choice,
        int port,
        Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler, bool allInterfaces = false)
    {
        var listener = new TcpListener(allInterfaces ? IPAddress.Any : choice.Address, port);
        listener.Start();
        return new TcpPeerListener(listener, choice, handler);
    }

    private async Task AcceptLoop(Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            _ = Task.Run(() => ServeAsync(client, handler, ct), CancellationToken.None);
        }
    }

    private static async Task ServeAsync(TcpClient client, Func<IncomingRequest, CancellationToken, Task<OutgoingResponse>> handler, CancellationToken stopped)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                await using var stream = client.GetStream();
                var request = await HttpExchange.ReadRequestAsync(stream, timeout.Token);
                var response = await handler(request, timeout.Token);
                await HttpExchange.WriteResponseAsync(stream, response, timeout.Token);
            }
            catch (IOException)
            {
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
        }
    }
}
