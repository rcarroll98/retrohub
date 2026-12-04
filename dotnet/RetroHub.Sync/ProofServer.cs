namespace RetroHub.Sync;

public sealed class ProofFetch
{
    public required int Status { get; init; }
    public required byte[] Body { get; init; }
    public required string Bind { get; init; }
}

public sealed class ProofServer : IAsyncDisposable
{
    public const string Path = "/proof";
    public const string Payload = "retrohub-proof-v1";

    private TcpPeerListener _listener = null!;

    public IPEndPoint Endpoint => _listener.Endpoint;
    public BindChoice Bind => _listener.Bind;

    public static ProofServer Start(int port = 0, IReadOnlyList<IPAddress>? candidates = null)
    {
        var server = new ProofServer();
        var listener = TcpPeerListener.ListenPublic(port, server.Handle, candidates);
        server._listener = listener;
        listener.Begin();
        return server;
    }

    private Task<OutgoingResponse> Handle(IncomingRequest request, CancellationToken _)
    {
        if (request.Method == "GET" && request.Path == Path)
        {
            var response = OutgoingResponse.Text(200, "OK", Payload);
            response.Headers["X-RetroHub-Bind"] = _listener.Bind.Note + " " + _listener.Bind.Address;
            return Task.FromResult(response);
        }
        return Task.FromResult(OutgoingResponse.Text(404, "Not Found", "not found"));
    }

    public static async Task<ProofFetch> FetchAsync(string host, int port, CancellationToken ct = default)
    {
        var response = await HttpExchange.SendAsync(host, port, "GET", Path, [], null, ct);
        return new ProofFetch
        {
            Status = response.Status,
            Body = response.Body,
            Bind = response.Header("X-RetroHub-Bind") ?? ""
        };
    }

    public ValueTask DisposeAsync() => _listener.DisposeAsync();
}
