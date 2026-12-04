namespace RetroHub.Sync;

public static class DeviceIdentity
{
    public const string SignatureHeader = "X-RetroHub-Identity-Signature";
    public static string Create()
    { using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); return Convert.ToBase64String(key.ExportPkcs8PrivateKey()); }
    static ECDsa Private(string encoded)
    {
        var key = ECDsa.Create();
        try { key.ImportPkcs8PrivateKey(Convert.FromBase64String(encoded), out _); return key; }
        catch { key.Dispose(); throw; }
    }
    public static string PublicKey(string privateKey)
    { using var key = Private(privateKey); return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()); }
    public static bool ValidPublicKey(string? encoded)
    {
        if (encoded is not { Length: > 0 and <= 256 }) return false;
        try
        {
            using var key = ECDsa.Create(); var bytes = Convert.FromBase64String(encoded);
            key.ImportSubjectPublicKeyInfo(bytes, out int read);
            return read == bytes.Length && key.KeySize == 256 && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7";
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return false; }
    }
    public static string Sign(string privateKey, string text)
    { using var key = Private(privateKey); return Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256)); }
    public static bool Verify(string publicKey, string text, string? signature)
    {
        if (signature is not { Length: > 0 and <= 256 }) return false;
        try
        {
            using var key = ECDsa.Create(); key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(signature), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return false; }
    }
    public static byte[] SharedKey(string privateKey, string publicKey)
    {
        using var own = Private(privateKey);
        using var local = ECDiffieHellman.Create(own.ExportParameters(true));
        using var remote = ECDiffieHellman.Create(); remote.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return local.DeriveKeyFromHash(remote.PublicKey, HashAlgorithmName.SHA256, "RetroHub device group v2"u8.ToArray(), null);
    }
}
public sealed class DeviceIdentityResponse
{
    public string DeviceId { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string Proof { get; set; } = "";
}
