using RetroHub.Sync;

namespace RetroHub.App;

public sealed class DevicePage : ContentPage
{
    readonly AppState _state;
    readonly string _id;
    readonly Label _status = new() { TextColor = Palette.Muted };
    readonly Label _connection = new() { TextColor = Palette.Text };
    readonly Label _address = new() { TextColor = Palette.Muted, LineBreakMode = LineBreakMode.CharacterWrap };
    readonly Label _lastSync = new() { TextColor = Palette.Muted };
    readonly Button _unpair;
    readonly Button _sync;
    IDispatcherTimer? _timer;
    bool _busy;

    public DevicePage(AppState state, string id)
    {
        _state = state; _id = id;
        Title = state.Catalog?.DeviceName(id) ?? "Device";
        AutomationId = "DeviceDetails";
        BackgroundColor = Palette.Background;
        _sync = Chrome.Plain(new Button { Text = "Sync now" });
        _unpair = Chrome.Plain(new Button { Text = "Unpair from all devices" });
        _sync.Clicked += async (_, _) =>
        {
            _busy = true; Refresh(); _status.Text = "Syncing…";
            try { await state.SyncAllAsync(); _status.Text = state.LastError ?? "Sync complete."; }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _busy = false; Refresh(); }
        };
        _unpair.Clicked += async (_, _) =>
        {
            bool confirmed = await DisplayAlertAsync("Unpair " + Title + "?",
                "Remove this device from your paired device group? Offline devices receive the removal when they reconnect. Games, BIOS copies and saves already stored on each device are kept. Pair again with a code to reconnect it.", "Unpair", "Cancel");
            if (!confirmed) return;
            _busy = true; Refresh();
            _status.Text = "Unpairing and notifying connected devices…";
            try { await state.UnpairDeviceAsync(id); _status.Text = "Unpaired. Removal will reach offline devices when they reconnect."; }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _busy = false; Refresh(); }
        };
        Content = new ScrollView { Content = new VerticalStackLayout
        {
            Padding = Chrome.Thick(24), Spacing = Chrome.Dp(16), Children =
            {
                _connection, _address,
                new Label { Text = "Device ID · " + id, TextColor = Palette.Muted, LineBreakMode = LineBreakMode.CharacterWrap },
                _lastSync,
                new Label { Text = "Pair once with any device in your group. Updated paired devices introduce each other automatically; reachable devices sync saves and BIOS files.", TextColor = Palette.Muted },
                _sync, _unpair, _status
            }
        }};
    }
    protected override void OnAppearing()
    {
        base.OnAppearing(); Refresh();
        _timer = Dispatcher.CreateTimer(); _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Refresh(); _timer.Start();
    }
    protected override void OnDisappearing() { _timer?.Stop(); base.OnDisappearing(); }
    void Refresh()
    {
        var peer = _state.Catalog?.FindPeer(_id);
        _connection.Text = peer is null ? "Unpaired" : PeerConnectionStatus.Detail(peer);
        _address.Text = peer is null ? "Automatic introductions are blocked until this device is explicitly paired again."
            : InternetPeer.IsHost(peer.MagicDns) ? "Connection · Internet / Tailcat" : "Connection · " + peer.MagicDns + ":" + peer.Port;
        _lastSync.Text = _state.Catalog?.LastPeerSync(_id) is { } at ? "Last successful sync · " + at.ToLocalTime().ToString("g") : "No successful sync yet.";
        _sync.IsEnabled = _unpair.IsEnabled = peer is not null && !_busy;
    }
}
