using System.Text.Json;

namespace RetroHub.Sync;

// Directional approvals established by restoring the original state in the target core.
internal static class Ps2StateCompatibility
{
    internal sealed record Approval(string SourceBuild, string TargetBuild, string RomHash);

    internal static bool Allows(string path, string targetBuild, GameStateRecord state)
    {
        if (state.Engine != EmulatorEngine.Pcsx2) return false;
        try
        {
            var approvals = JsonSerializer.Deserialize<Approval[]>(File.ReadAllText(path));
            return approvals?.Any(a => a is not null && a.SourceBuild == state.CoreBuild
                && a.TargetBuild == targetBuild && a.RomHash == state.RomHash) == true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (JsonException) { return false; }
    }
}
