namespace RetroHub.Sync.Tests;

public sealed class DolphinAudioTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "retrohub-audio-" + Guid.NewGuid());
    private string Ini => Path.Combine(_root, "Config", "Dolphin.ini");

    [Theory]
    [InlineData("")]
    [InlineData("[DSP]\nDSPThread = True\n")]
    [InlineData("[DSP]\nBackend = No Audio Output\n")]
    [InlineData("[DSP]\nBackend = Cubeb\n")]
    public void Missing_or_unavailable_backend_selects_windows_audio(string content)
    {
        Write(content);
        DolphinAudio.EnsureWindowsOutput(_root);
        var first = File.ReadAllText(Ini);
        Assert.Contains("Backend = WASAPI (Exclusive Mode)", first);
        DolphinAudio.EnsureWindowsOutput(_root);
        Assert.Equal(first, File.ReadAllText(Ini));
    }

    [Fact]
    public void Other_sections_and_user_volume_are_preserved()
    {
        Write("[Core]\nBackend = unrelated\n[DSP]\nVolume = 45\nMuted = True\n[Controls]\nPort = 1\n");
        DolphinAudio.EnsureWindowsOutput(_root);
        var text = File.ReadAllText(Ini).Replace("\r\n", "\n");
        Assert.Contains("[Core]\nBackend = unrelated\n", text);
        Assert.Contains("[DSP]\nBackend = WASAPI (Exclusive Mode)\nVolume = 45\nMuted = True\n[Controls]", text);
    }

    [Fact]
    public void Explicit_working_backend_is_preserved()
    {
        const string content = "[DSP]\nBackend = OpenAL\nVolume = 65\n";
        Write(content);
        DolphinAudio.EnsureWindowsOutput(_root);
        Assert.Equal(content, File.ReadAllText(Ini));
    }

    private void Write(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Ini)!);
        File.WriteAllText(Ini, content);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
