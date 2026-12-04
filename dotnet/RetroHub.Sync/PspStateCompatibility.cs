using System.Text.Json;

namespace RetroHub.Sync;

// Explicit, directional approvals from live native restore tests. Rebuilding
// either core invalidates the pair; other games retain the strict build check.
internal static class PspStateCompatibility
{
    internal sealed record Approval(string SourceBuild, string TargetBuild, string RomHash);

    internal static bool Allows(string path, string targetBuild, GameStateRecord state)
    {
        if (state.Engine != EmulatorEngine.Ppsspp) return false;
        try
        {
            var approvals = JsonSerializer.Deserialize<Approval[]>(File.ReadAllText(path));
            return approvals?.Any(a => a is not null && a.SourceBuild == state.CoreBuild && a.TargetBuild == targetBuild
                && a.RomHash == state.RomHash) == true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (JsonException) { return false; }
    }
}
