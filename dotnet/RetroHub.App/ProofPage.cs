using System.Text;
using RetroHub.Sync;

namespace RetroHub.App;

public class ProofPage : ContentPage
{
    private readonly AppState _state;
    private readonly Entry _host = Chrome.Input("Other device host");
    private readonly Entry _port = Chrome.Input("Port");
    private readonly Label _bind = new() { TextColor = Palette.Text, HorizontalTextAlignment = TextAlignment.Start };
    private readonly Label _result = new() { TextColor = Palette.Text, HorizontalTextAlignment = TextAlignment.Start };

    public ProofPage(AppState state)
    {
        _state = state;
        Title = "Network proof";
        BackgroundColor = Palette.Background;
        _port.Text = AppState.ProofPort.ToString();
        _port.Keyboard = Keyboard.Numeric;
        var fetch = Chrome.Primary(new Button { Text = "Fetch fixed payload" });
        fetch.Clicked += async (_, _) => await FetchAsync();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = Chrome.Thick(20),
                Spacing = Chrome.Dp(12),
                Children =
                {
                    new Label
                    {
                        Text = "This page serves one fixed payload and can retrieve the same payload from the other device. It does not send games or saves. In the Tailscale app on Android, RetroHub must be included in the VPN. If split tunneling excludes it, these sockets never enter the tailnet.",
                        TextColor = Palette.Muted,
                        HorizontalTextAlignment = TextAlignment.Start
                    },
                    _bind,
                    Chrome.Field(_host),
                    Chrome.Field(_port),
                    fetch,
                    _result
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await _state.EnsureAsync();
            _bind.Text = Describe();
        }
        catch (Exception ex)
        {
            _result.Text = ex.Message;
        }
    }

    private string Describe()
    {
        var bind = _state.Proof?.Bind;
        if (bind is null || _state.Proof is null) return "The proof listener is not running.";
        return $"Serving {ProofServer.Payload} on {bind.Note} {bind.Address}:{_state.Proof.Endpoint.Port}.";
    }

    private async Task FetchAsync()
    {
        if (!int.TryParse(_port.Text, out var port))
        {
            _result.Text = "Enter the other device's proof port.";
            return;
        }
        try
        {
            var fetch = await ProofServer.FetchAsync(_host.Text?.Trim() ?? "", port);
            _result.Text = fetch.Status + " " + Encoding.ASCII.GetString(fetch.Body) + " (" + fetch.Bind + ")";
        }
        catch (Exception ex)
        {
            _result.Text = ex.Message;
        }
    }
}
