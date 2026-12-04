using RetroHub.Sync;

namespace RetroHub.App;

public class HostProofPage : ContentPage
{
    private readonly Entry _host = Chrome.Input("retrohub-host path");
    private readonly Entry _core = Chrome.Input("Core path");
    private readonly Entry _rom = Chrome.Input("ROM path");
    private readonly Entry _saves = Chrome.Input("Save directory");
    private readonly Label _result = new() { TextColor = Palette.Text, HorizontalTextAlignment = TextAlignment.Start };

    public HostProofPage(AppState state)
    {
        Title = "Host proof";
        BackgroundColor = Palette.Background;
        var run = Chrome.Primary(new Button { Text = "Run host proof" });
        var note = new Label
        {
            TextColor = Palette.Muted,
            HorizontalTextAlignment = TextAlignment.Start,
            Text = "This checks that Mac Catalyst can start retrohub-host, show its window, wait for it to exit, and read the save files. It is not a play button."
        };
#if ANDROID
        run.IsEnabled = false;
        note.Text = "This phone does not launch games. Sync and the library still work while the app is open.";
#else
        run.Clicked += async (_, _) => await RunAsync();
#endif
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = Chrome.Thick(20),
                Spacing = Chrome.Dp(12),
                Children = { note, Chrome.Field(_host), Chrome.Field(_core), Chrome.Field(_rom), Chrome.Field(_saves), run, _result }
            }
        };
        _ = state;
    }

    private async Task RunAsync()
    {
        try
        {
            var result = await HostProof.RunAsync(new HostProofRequest(
                _host.Text?.Trim() ?? "",
                _core.Text?.Trim() ?? "",
                _rom.Text?.Trim() ?? "",
                _saves.Text?.Trim() ?? ""));
            var saves = result.SaveFiles.Count == 0 ? "no save files" : string.Join(", ", result.SaveFiles);
            _result.Text = result.Detail + " Exit " + (result.ExitCode?.ToString() ?? "none") + ". Saves: " + saves;
        }
        catch (Exception ex)
        {
            _result.Text = ex.Message;
        }
    }
}
