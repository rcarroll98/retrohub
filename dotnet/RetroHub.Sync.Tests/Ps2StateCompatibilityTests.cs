using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class Ps2StateCompatibilityTests
{
    [Fact]
    public void Approval_is_limited_to_tested_source_target_game_and_engine()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] {
                new Ps2StateCompatibility.Approval("phone", "pc", "rom") }));
            var state = new GameStateRecord("state", "game", "rom", EmulatorEngine.Pcsx2,
                "phone", "content", 1, "device", DateTimeOffset.UtcNow, null);
            Assert.True(Ps2StateCompatibility.Allows(path, "pc", state));
            Assert.False(Ps2StateCompatibility.Allows(path, "rebuilt-pc", state));
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state with { RomHash = "other-rom" }));
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state with { CoreBuild = "rebuilt-phone" }));
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state with { Engine = EmulatorEngine.Dolphin }));
            Assert.False(Ps2StateCompatibility.Allows(path, "phone", state with { CoreBuild = "pc" }));
            File.WriteAllText(path, "[null]");
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state));
            File.WriteAllText(path, "invalid json");
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state));
            File.Delete(path);
            Assert.False(Ps2StateCompatibility.Allows(path, "pc", state));
        }
        finally { File.Delete(path); }
    }
}

