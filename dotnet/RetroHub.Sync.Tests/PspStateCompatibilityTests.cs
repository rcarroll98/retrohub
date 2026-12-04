using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class PspStateCompatibilityTests
{
    [Fact]
    public void Approval_is_limited_to_tested_source_target_game_and_engine()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] {
                new PspStateCompatibility.Approval("phone", "pc", "rom") }));
            var state = new GameStateRecord("state", "game", "rom", EmulatorEngine.Ppsspp,
                "phone", "content", 1, "device", DateTimeOffset.UtcNow, null);
            Assert.True(PspStateCompatibility.Allows(path, "pc", state));
            Assert.False(PspStateCompatibility.Allows(path, "rebuilt-pc", state));
            Assert.False(PspStateCompatibility.Allows(path, "pc", state with { RomHash = "other-rom" }));
            Assert.False(PspStateCompatibility.Allows(path, "pc", state with { CoreBuild = "rebuilt-phone" }));
            Assert.False(PspStateCompatibility.Allows(path, "pc", state with { Engine = EmulatorEngine.Dolphin }));
            Assert.False(PspStateCompatibility.Allows(path, "phone", state with { CoreBuild = "pc" }));
            File.WriteAllText(path, "[null]");
            Assert.False(PspStateCompatibility.Allows(path, "pc", state));
            File.WriteAllText(path, "invalid json");
            Assert.False(PspStateCompatibility.Allows(path, "pc", state));
            File.Delete(path);
            Assert.False(PspStateCompatibility.Allows(path, "pc", state));
        }
        finally { File.Delete(path); }
    }
}
