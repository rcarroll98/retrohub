using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class DeviceIdentityUpgradeTests
{
    [Fact]
    public async Task Legacy_upgrade_does_not_accept_an_attacker_signature_or_an_altered_key_body()
    {
        await using var a = TestNode.Create(); await using var b = TestNode.Create();
        await a.Node.Credentials.RememberPeerAsync(b.Node.Catalog.DeviceId, b.Node.Credentials.LocalCredential);
        a.Node.Catalog.UpsertPeer(b.Node.Catalog.DeviceId, "127.0.0.1", b.Node.Port, "paired");
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new DeviceIdentityResponse
        { DeviceId = b.Node.Catalog.DeviceId, PublicKey = DeviceIdentity.PublicKey(b.Node.Credentials.LocalSigningKey) }, JsonOptions.Value);
        var headers = RequestSigning.Headers(b.Node.Catalog.DeviceId, b.Node.Credentials.LocalCredential, "POST", "/v1/identity", body, null, DateTimeOffset.UtcNow);
        headers[DeviceIdentity.SignatureHeader] = DeviceIdentity.Sign(DeviceIdentity.Create(),
            RequestSigning.Canonical("POST", "/v1/identity", long.Parse(headers[RequestSigning.TimestampHeader]), body, null));
        var response = await HttpExchange.SendAsync("127.0.0.1", a.Node.Port, "POST", "/v1/identity", body, headers, CancellationToken.None);
        Assert.Equal(401, response.Status); Assert.Null(a.Node.Catalog.DevicePublicKey(b.Node.Catalog.DeviceId));
        string attacker = DeviceIdentity.Create();
        byte[] altered = JsonSerializer.SerializeToUtf8Bytes(new DeviceIdentityResponse
        { DeviceId = b.Node.Catalog.DeviceId, PublicKey = DeviceIdentity.PublicKey(attacker) }, JsonOptions.Value);
        headers[DeviceIdentity.SignatureHeader] = DeviceIdentity.Sign(attacker,
            RequestSigning.Canonical("POST", "/v1/identity", long.Parse(headers[RequestSigning.TimestampHeader]), altered, null));
        response = await HttpExchange.SendAsync("127.0.0.1", a.Node.Port, "POST", "/v1/identity", altered, headers, CancellationToken.None);
        Assert.Equal(401, response.Status); Assert.Null(a.Node.Catalog.DevicePublicKey(b.Node.Catalog.DeviceId));
    }
}
