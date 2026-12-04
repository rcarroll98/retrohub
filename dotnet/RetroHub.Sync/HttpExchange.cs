namespace RetroHub.Sync;

public sealed class IncomingRequest
{
    public required string Method { get; init; }
    public required string Target { get; init; }
    public required string Path { get; init; }
    public required Dictionary<string, string> Headers { get; init; }
    public required byte[] Body { get; init; }

    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

public sealed class IncomingResponse
{
    public required int Status { get; init; }
    public required Dictionary<string, string> Headers { get; init; }
    public required byte[] Body { get; init; }

    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

public sealed class OutgoingResponse
{
    public int Status { get; init; } = 200;
    public string Reason { get; init; } = "OK";
    public string ContentType { get; init; } = "text/plain; charset=utf-8";
    public byte[] Body { get; init; } = [];
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static OutgoingResponse Text(int status, string reason, string text) => new()
    {
        Status = status,
        Reason = reason,
        Body = Encoding.UTF8.GetBytes(text)
    };

    public static OutgoingResponse Json<T>(int status, string reason, T value) => new()
    {
        Status = status,
        Reason = reason,
        ContentType = "application/json",
        Body = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions.Value)
    };
}

public static class HttpExchange
{
    public const int MaxBody = 16 * 1024 * 1024;

    public static async Task<IncomingRequest> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var headerBytes = await ReadHeadersAsync(stream, ct);
        var (start, headers) = ParseHeaders(headerBytes);
        var parts = start.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new IOException("The request line is not HTTP.");
        var target = parts[1];
        var path = target.Split('?', 2)[0];
        var body = await ReadBodyAsync(stream, headers, ct);
        return new IncomingRequest
        {
            Method = parts[0],
            Target = target,
            Path = path,
            Headers = headers,
            Body = body
        };
    }

    public static async Task<IncomingResponse> ReadResponseAsync(Stream stream, CancellationToken ct)
    {
        var headerBytes = await ReadHeadersAsync(stream, ct);
        var (start, headers) = ParseHeaders(headerBytes);
        var parts = start.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var status))
            throw new IOException("The status line is not HTTP.");
        var body = await ReadBodyAsync(stream, headers, ct);
        return new IncomingResponse { Status = status, Headers = headers, Body = body };
    }

    public static async Task WriteResponseAsync(Stream stream, OutgoingResponse response, CancellationToken ct)
    {
        var builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(response.Reason).Append("\r\n");
        builder.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
        builder.Append("Content-Length: ").Append(response.Body.Length).Append("\r\n");
        builder.Append("Connection: close\r\n");
        foreach (var header in response.Headers)
            builder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        builder.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct);
        if (response.Body.Length > 0)
            await stream.WriteAsync(response.Body, ct);
    }

    public static async Task<IncomingResponse> SendAsync(
        string host,
        int port,
        string method,
        string target,
        byte[] body,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct,
        Func<string, int, CancellationToken, Task<Stream>>? connect = null)
    {
        if (connect is not null)
        {
            await using var tunnel = await connect(host, port, ct);
            return await SendOnStreamAsync(tunnel, host, method, target, body, headers, ct);
        }
        using var tcp = new TcpClient();
        using (var connection = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connection.CancelAfter(TimeSpan.FromSeconds(8));
            try { await tcp.ConnectAsync(host, port, connection.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The paired device did not respond to the connection."); }
        }
        await using var stream = tcp.GetStream();
        return await SendOnStreamAsync(stream, host, method, target, body, headers, ct);
    }

    static async Task<IncomingResponse> SendOnStreamAsync(Stream stream, string host, string method, string target,
        byte[] body, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        var builder = new StringBuilder();
        builder.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
        builder.Append("Host: ").Append(host).Append("\r\n");
        builder.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        builder.Append("Connection: close\r\n");
        if (headers is not null)
        {
            foreach (var header in headers)
                builder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }
        builder.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct);
        return await ReadResponseAsync(stream, ct);
    }

    private static async Task<byte[]> ReadHeadersAsync(Stream stream, CancellationToken ct)
    {
        var data = new byte[32 * 1024];
        var length = 0;
        while (length < data.Length)
        {
            var n = await stream.ReadAsync(data.AsMemory(length, 1), ct);
            if (n == 0) throw new IOException("The connection closed before the HTTP headers ended.");
            length += n;
            if (length >= 4 &&
                data[length - 4] == (byte)'\r' &&
                data[length - 3] == (byte)'\n' &&
                data[length - 2] == (byte)'\r' &&
                data[length - 1] == (byte)'\n')
                return data[..length];
        }
        throw new IOException("The HTTP headers are too large.");
    }

    private static (string Start, Dictionary<string, string> Headers) ParseHeaders(byte[] headerBytes)
    {
        var text = Encoding.ASCII.GetString(headerBytes);
        if (text.EndsWith("\r\n\r\n", StringComparison.Ordinal))
            text = text[..^4];
        var lines = text.Split("\r\n");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        return (lines[0], headers);
    }

    private static async Task<byte[]> ReadBodyAsync(Stream stream, Dictionary<string, string> headers, CancellationToken ct)
    {
        if (!headers.TryGetValue("Content-Length", out var text) || !int.TryParse(text, out var length) || length == 0)
            return [];
        if (length < 0 || length > MaxBody)
            throw new IOException("The HTTP body is larger than this peer accepts.");
        var body = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(body.AsMemory(read), ct);
            if (n == 0) throw new IOException("The connection closed before the HTTP body ended.");
            read += n;
        }
        return body;
    }
}
