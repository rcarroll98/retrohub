using System.Security.Cryptography;

namespace RetroHub.Sync.Tests;

public sealed class XboxSaveSigningTests
{
    [Fact]
    public void Phone_to_pc_to_phone_retains_payload_and_validates_signatures()
    {
        byte[] phone = new byte[41088]; RandomNumberGenerator.Fill(phone.AsSpan(20));
        HMACSHA1.HashData(new byte[16], phone.AsSpan(20)).CopyTo(phone, 0);
        byte[] original = (byte[])phone.Clone(); byte[] pcKey = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        byte[] pc = XboxSaveSigning.RecodeJsrf(phone, new byte[16], pcKey);
        Assert.Equal(original, phone);
        Assert.Equal(HMACSHA1.HashData(pcKey, pc.AsSpan(20)), pc[..20]);
        Assert.Equal(phone[20..], pc[20..]);
        Assert.Equal(phone, XboxSaveSigning.RecodeJsrf(pc, pcKey, new byte[16]));
        Assert.Equal(pc, XboxSaveSigning.RecodeJsrf(pc, new byte[16], pcKey));
    }

    [Fact]
    public void Corrupt_or_unknown_layout_is_not_resigned()
    {
        byte[] data = new byte[41088]; byte[] key = Enumerable.Repeat((byte)7, 16).ToArray();
        Assert.Throws<InvalidDataException>(() => XboxSaveSigning.RecodeJsrf(data, new byte[16], key));
        Assert.Throws<InvalidDataException>(() => XboxSaveSigning.RecodeJsrf(new byte[41089], new byte[16], key));
        Assert.All(data, b => Assert.Equal(0, b));
        Assert.Throws<InvalidDataException>(() => XboxSaveSigning.CertificateKey(new byte[512], new byte[0x40000]));
    }
}
