namespace RetroHub.Sync;

public enum PairDecision
{
    Accepted,
    Rejected,
    Busy
}

public sealed class PairingMode
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private string? _code;
    private DateTimeOffset _expires;
    private TaskCompletionSource<bool>? _pending;
    private int _shortAttempts;
    public bool UsesShortCode { get; private set; }

    public PairingMode(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);

    public bool IsEnabled { get; private set; }
    public string? Code { get { lock (_gate) return IsEnabled ? _code : null; } }
    public bool HasPending { get { lock (_gate) return _pending is not null; } }

    public void Enable(TimeSpan ttl, bool shortCode = false)
    {
        lock (_gate)
        {
            UsesShortCode = shortCode;
            _shortAttempts = 0;
            _code = shortCode ? RandomNumberGenerator.GetInt32(1000000).ToString("D6") : CreateCode();
            _expires = _now().Add(ttl);
            IsEnabled = true;
            _pending?.TrySetResult(false);
            _pending = null;
        }
    }

    internal string? ReserveShortAttempt()
    {
        lock (_gate)
        {
            if (!IsEnabled || !UsesShortCode || _now() >= _expires || _shortAttempts >= 5) return null;
            _shortAttempts++; return _code;
        }
    }

    public void Disable()
    {
        lock (_gate)
        {
            IsEnabled = false;
            _code = null;
            _pending?.TrySetResult(false);
            _pending = null;
        }
    }

    public bool Matches(string code)
    {
        lock (_gate)
        {
            if (!IsEnabled || _code is null || _now() > _expires) return false;
            var left = Encoding.UTF8.GetBytes(_code);
            var right = Encoding.UTF8.GetBytes(code);
            return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
        }
    }

    public TimeSpan Remaining()
    {
        lock (_gate)
        {
            var left = _expires - _now();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public async Task<PairDecision> WaitForAcceptAsync(CancellationToken ct)
    {
        TaskCompletionSource<bool> pending;
        lock (_gate)
        {
            if (!IsEnabled) return PairDecision.Rejected;
            if (_pending is not null) return PairDecision.Busy;
            _pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = _pending;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var remaining = Remaining();
            if (remaining <= TimeSpan.Zero) return PairDecision.Rejected;
            timeout.CancelAfter(remaining);
            var accepted = await pending.Task.WaitAsync(timeout.Token);
            return accepted ? PairDecision.Accepted : PairDecision.Rejected;
        }
        catch (OperationCanceledException)
        {
            pending.TrySetResult(false);
            return PairDecision.Rejected;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, pending))
                    _pending = null;
            }
        }
    }

    public void Accept()
    {
        lock (_gate)
            _pending?.TrySetResult(true);
    }

    public void Reject()
    {
        lock (_gate)
            _pending?.TrySetResult(false);
    }

    private static string CreateCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(8);
        var chars = new char[8];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        return new string(chars);
    }
}
