namespace RetroHub.Sync;

public static class RequestSigning
{
    public const string DeviceHeader = "X-RetroHub-Device";
    public const string TimestampHeader = "X-RetroHub-Timestamp";
    public const string SignatureHeader = "X-RetroHub-Signature";
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(5);

    public static string NewCredential() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static string Canonical(string method, string target, long unixSeconds, byte[] body, string? range)
    {
        var hash = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        var rangeText = string.IsNullOrEmpty(range) ? "-" : range;
        return $"{unixSeconds}\n{method.ToUpperInvariant()}\n{target}\n{hash}\n{rangeText}";
    }

    public static string Sign(string credential, string canonical)
    {
        var key = Convert.FromBase64String(credential);
        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
    }

    public static bool Verify(string credential, IncomingRequest request, DateTimeOffset now)
    {
        if (!long.TryParse(request.Header(TimestampHeader), out var unix)) return false;
        var sent = DateTimeOffset.FromUnixTimeSeconds(unix);
        if (sent - now > Skew || now - sent > Skew) return false;
        var actual = request.Header(SignatureHeader);
        if (string.IsNullOrEmpty(actual)) return false;
        var expected = Sign(credential, Canonical(request.Method, request.Target, unix, request.Body, request.Header("Range")));
        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(actual);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    public static Dictionary<string, string> Headers(string deviceId, string credential, string method, string target, byte[] body, string? range, DateTimeOffset now)
    {
        var unix = now.ToUnixTimeSeconds();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [DeviceHeader] = deviceId,
            [TimestampHeader] = unix.ToString(),
            [SignatureHeader] = Sign(credential, Canonical(method, target, unix, body, range))
        };
    }
}

public interface ICredentialStore
{
    string LocalDeviceId { get; }
    string LocalCredential { get; }
    string LocalSigningKey { get; }
    Task RememberPeerAsync(string deviceId, string credential, CancellationToken ct = default);
    bool TryGetPeer(string deviceId, out string credential);
    Task RevokeAsync(string deviceId, CancellationToken ct = default);
}

public sealed class MemoryCredentialStore : ICredentialStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _peers = new(StringComparer.Ordinal);

    public MemoryCredentialStore(string deviceId, string? credential = null)
    {
        LocalDeviceId = deviceId;
        LocalCredential = credential ?? RequestSigning.NewCredential();
    }

    public string LocalDeviceId { get; }
    public string LocalCredential { get; }
    public string LocalSigningKey { get; } = DeviceIdentity.Create();

    public Task RememberPeerAsync(string deviceId, string credential, CancellationToken ct = default)
    {
        _peers[deviceId] = credential;
        return Task.CompletedTask;
    }

    public bool TryGetPeer(string deviceId, out string credential) => _peers.TryGetValue(deviceId, out credential!);

    public Task RevokeAsync(string deviceId, CancellationToken ct = default)
    {
        _peers.TryRemove(deviceId, out _);
        return Task.CompletedTask;
    }
}
