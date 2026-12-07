namespace RetroHub.Sync;

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Value = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = RetroJsonContext.Default
    };
}

public sealed class PairRequest
{
    public string PublicKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string? TailcatAddress { get; set; }
    public string Code { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string MagicDns { get; set; } = "";
    public int Port { get; set; }
    public string Credential { get; set; } = "";
}

public sealed class PairResponse
{
    public string PublicKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string? TailcatAddress { get; set; }
    public string DeviceId { get; set; } = "";
    public string MagicDns { get; set; } = "";
    public int Port { get; set; }
    public string Credential { get; set; } = "";
}

public sealed class SyncRequest
{
    public string MagicDns { get; set; } = "";
    public int Port { get; set; }
    public List<string> Hashes { get; set; } = [];
}

public sealed class SyncPullResult
{
    public int Pulled { get; set; }
}

public sealed class ManifestGame
{
    public string FileName { get; set; } = "";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string System { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

public sealed class ManifestSnapshot
{
    public string Id { get; set; } = "";
    public string GameId { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string AuthorDeviceId { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public List<string> ParentIds { get; set; } = [];
}

public sealed class ManifestDocument
{
    public string DeviceId { get; set; } = "";
    public List<ManifestGame> Games { get; set; } = [];
    public List<string>? AvailableGameHashes { get; set; }
    public List<string> Files { get; set; } = [];
    public List<ManifestSnapshot> Snapshots { get; set; } = [];
    public List<GameStateRecord> States { get; set; } = [];
    public List<BiosPackage> Bios { get; set; } = [];

    public IEnumerable<string> ContentHashes()
    {
        foreach (var hash in Files) yield return hash;
        foreach (var game in Games) yield return game.Sha256;
        foreach (var snapshot in Snapshots) yield return snapshot.ContentHash;
        foreach (var state in States) yield return state.ContentHash;
        foreach (var bios in Bios.Where(BiosSync.Valid).Take(128)) yield return bios.ContentHash;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(List<CatalogTable>))]
[JsonSerializable(typeof(CatalogPage))]
[JsonSerializable(typeof(List<SharedArtwork>))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairResponse))]
[JsonSerializable(typeof(SyncRequest))]
[JsonSerializable(typeof(SyncPullResult))]
[JsonSerializable(typeof(ManifestDocument))]
[JsonSerializable(typeof(DeviceGroupDocument))]
[JsonSerializable(typeof(DeviceIdentityResponse))]
[JsonSerializable(typeof(List<TagEvidence>))]
[JsonSerializable(typeof(List<GameStateRecord>))]
[JsonSerializable(typeof(List<ManifestSnapshot>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, string>), TypeInfoPropertyName = "LibraryAliasMap")]
internal partial class RetroJsonContext : JsonSerializerContext;
