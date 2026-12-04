namespace RetroHub.Sync;

// Contains a short-lived pairing code and a secret tunnel address, never the
// device's long-lived sync credential. Never log the payload.
public sealed record InternetPairingInvite(string DeviceId, string Address, string Code, DateTimeOffset ExpiresAt)
{
    const string Prefix = "retrohub://pair/v1#";
    public string Encode()
    {
        using var m = new MemoryStream();
        using (var w = new Utf8JsonWriter(m))
        {
            w.WriteStartObject(); w.WriteString("device", DeviceId); w.WriteString("address", Address);
            w.WriteString("code", Code); w.WriteNumber("expires", ExpiresAt.ToUnixTimeSeconds()); w.WriteEndObject();
        }
        return Prefix + Convert.ToBase64String(m.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
    public static InternetPairingInvite Parse(string text, DateTimeOffset now)
    {
        try
        {
            if (text.Length > 4096 || !text.StartsWith(Prefix, StringComparison.Ordinal)) throw new FormatException();
            string b64 = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            using var d = JsonDocument.Parse(Convert.FromBase64String(b64.PadRight((b64.Length + 3) / 4 * 4, '=')));
            var v = d.RootElement;
            var result = new InternetPairingInvite(v.GetProperty("device").GetString()!, v.GetProperty("address").GetString()!,
                v.GetProperty("code").GetString()!, DateTimeOffset.FromUnixTimeSeconds(v.GetProperty("expires").GetInt64()));
            if (result.DeviceId.Length != 32 || !result.DeviceId.All(c => char.IsAsciiHexDigit(c)) || !InternetPeer.IsAddress(result.Address)
                || result.Code.Length is < 6 or > 64 || result.Code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
                || result.ExpiresAt <= now || result.ExpiresAt > now.AddMinutes(5)) throw new FormatException();
            return result;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException or KeyNotFoundException or NullReferenceException)
        { throw new FormatException("This pairing QR code is invalid or expired. Create a new code on the other device."); }
    }
}
