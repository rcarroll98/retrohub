using RetroHub.Sync;

namespace RetroHub.App;

public class PeersPage : ContentPage
{
    private readonly AppState _state;
    private readonly Entry _dns = Chrome.Input("This device's MagicDNS or Tailscale IP");
    private readonly Label _code = new()
    {
        TextColor = Palette.Text,
        FontSize = Chrome.Dp(28),
        HorizontalTextAlignment = TextAlignment.Start
    };
    private readonly Label _pending = new() { TextColor = Palette.Muted, HorizontalTextAlignment = TextAlignment.Start };
    private readonly Entry _peerHost = Chrome.Input("Peer MagicDNS or IP");
    private readonly Entry _peerPort = Chrome.Input("Port");
    private readonly Entry _peerCode = Chrome.Input("One-time code");
    private readonly VerticalStackLayout _peers = new() { Spacing = Chrome.Dp(8) };
    private readonly Label _status = new() { TextColor = Palette.Muted, HorizontalTextAlignment = TextAlignment.Start };
    private IDispatcherTimer? _timer;
    readonly Image _qr = new() { WidthRequest = 320, HeightRequest = 320, IsVisible = false, BackgroundColor = Colors.White, Aspect = Aspect.AspectFit };
    readonly Entry _invite = Chrome.Input("Paste RetroHub pairing link");
    DateTimeOffset? _qrExpires;
    string? _currentInvite;
    readonly VerticalStackLayout _nearby = new() { Spacing = Chrome.Dp(8) };
    readonly Label _selected = new() { TextColor = Palette.Muted, Text = "No nearby device selected." };
    readonly Entry _nearbyCode = Chrome.Input("Six-digit code from the selected device");
    NearbyDevice? _device;
    CancellationTokenSource? _nearbyWork;
    string? _shownPeerSignature;
    readonly Label _connectionSummary = new() { TextColor = Palette.Muted };

    public PeersPage(AppState state)
    {
        _state = state;
        Title = "Peers";
        BackgroundColor = Palette.Background;
        _peerPort.Text = AppState.PeerPort.ToString();
        _peerPort.Keyboard = Keyboard.Numeric;
        _nearbyCode.Keyboard = Keyboard.Numeric; _nearbyCode.MaxLength = 6;
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = Chrome.Thick(20),
                Spacing = Chrome.Dp(12),
                Children =
                {
                    _status,
                    _connectionSummary,
                    new Label { Text = "Pair with one existing device to join your device group. Updated devices introduce one another automatically. Select a device below for details or to unpair it from all devices.", TextColor = Palette.Muted },
                    _peers,
                    Button("Show Wi-Fi pairing code", ShowWifiCode, primary: true),
                    _code,
                    _pending,
                    Button("Accept pair request", Accept),
                    Button("Cancel pairing", CancelPairing),
                    Button("Find nearby devices", FindNearby, primary: true),
                    _nearby,
                    _selected,
                    Chrome.Field(_nearbyCode),
                    Button("Pair selected device", PairNearby),
                    Button("Enable internet sync", EnableInternet),
                    Button("Show internet pairing QR", ShowInternetQr, primary: true),
                    _qr,
                    Button("Copy pairing link", CopyPairingLink),
                    Button("Import pairing QR image", () => ReadInternetQr(false)),
#if ANDROID
                    Button("Scan pairing QR with camera", () => ReadInternetQr(true)),
#endif
                    Chrome.Field(_invite),
                    Button("Pair using link", () => PairInternet(_invite.Text ?? "")),
                    Button("Turn off internet sync", DisableInternet),
                    Chrome.Field(_dns),
                    Button("Save this device name", SaveDns),
                    Button("Start pairing", StartPairing, primary: true),
                    Chrome.Field(_peerHost),
                    Chrome.Field(_peerPort),
                    Chrome.Field(_peerCode),
                    Button("Pair with code", PairAsync)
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
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            return;
        }
        _dns.Text = _state.Node?.MagicDns;
        _status.Text = _state.InternetStatus;
        ShowPeers();
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) =>
        {
            var peers = _state.Catalog?.ListPeers() ?? [];
            if (PeerSignature(peers) != _shownPeerSignature) ShowPeers();
            bool enabled = _state.Node?.Pairing.IsEnabled == true && _state.Node.Pairing.Remaining() > TimeSpan.Zero;
            if (!enabled || (_qrExpires is not null && DateTimeOffset.UtcNow >= _qrExpires)) ClearQr();
            if (!enabled) _code.Text = "";
            _pending.Text = _state.Node?.Pairing.HasPending == true
                ? "A device is waiting. Choose Accept pair request to approve it."
                : enabled ? "Pairing code expires in " + (int)_state.Node!.Pairing.Remaining().TotalSeconds + " seconds." : "Pairing is off.";
        };
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        _timer?.Stop();
        _nearbyWork?.Cancel();
        _state.Node?.Pairing.Disable();
        ClearQr();
        base.OnDisappearing();
    }

    private void SaveDns()
    {
        _state.SaveMagicDns(_dns.Text ?? "");
        _status.Text = "This device will introduce itself as " + _state.Node?.MagicDns + ".";
    }

    private async Task StartPairing()
    {
        ClearQr();
        await _state.EnsureAsync();
        _state.Node!.Pairing.Enable(TimeSpan.FromMinutes(2));
        _code.Text = _state.Node.Pairing.Code;
        _status.Text = "Tell the other device this code. Pairing mode turns off after one accept.";
    }

    private void Accept() => _state.Node?.Pairing.Accept();

    private void CancelPairing()
    {
        _nearbyWork?.Cancel();
        ClearQr();
        _state.Node?.Pairing.Disable();
        _code.Text = "";
        _status.Text = "Pairing mode is off.";
    }

    async Task ShowWifiCode()
    {
        try
        {
            ClearQr(); _status.Text = "Preparing nearby pairing…";
            await _state.StartNearbyPairingAsync();
            _code.Text = _state.Node!.Pairing.Code;
            _status.Text = "On your handheld, choose Find nearby devices on the same Wi-Fi, select this device, and enter this code. Then accept its request here.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    async Task FindNearby()
    {
        _nearbyWork?.Cancel(); _nearbyWork = new(); var token = _nearbyWork.Token;
        try
        {
            await _state.EnsureAsync(); _nearby.Children.Clear(); _device = null;
            _selected.Text = "No nearby device selected."; _status.Text = "Finding RetroHub devices on your Wi-Fi…";
            var devices = await LocalDiscovery.FindAsync(_state.Credentials.LocalDeviceId, token);
            foreach (var device in devices)
            {
                var choose = Chrome.Plain(new Button { Text = device.Name + " · " + device.DeviceId[..Math.Min(8, device.DeviceId.Length)] });
                choose.Clicked += (_, _) => { _device = device; _selected.Text = "Selected: " + device.Name; _nearbyCode.Text = ""; _nearbyCode.Focus(); };
                _nearby.Add(choose);
            }
            _status.Text = devices.Count == 0 ? "No devices found. On the other device, open Peers → Show Wi-Fi pairing code. Use the same Wi-Fi; guest networks may block discovery." : "Select your device and enter its six-digit code.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    async Task PairNearby()
    {
        if (_device is null) { _status.Text = "Find and select a nearby device first."; return; }
        _nearbyWork?.Cancel(); _nearbyWork = new();
        try
        {
            _status.Text = "Connecting. Accept the pairing request on the other device…";
            await _state.PairNearbyAsync(_device, _nearbyCode.Text?.Trim() ?? "", _nearbyWork.Token);
            _nearbyCode.Text = ""; ShowPeers();
            await _state.SyncAllAsync();
            bool internet = _state.Catalog?.FindPeer(_device.DeviceId)?.MagicDns is string host && InternetPeer.IsHost(host);
            _status.Text = internet ? "Paired. Saves can now sync over Wi-Fi or the internet while both apps are open." : "Paired over local Wi-Fi. Keep both apps open to sync saves.";
            if (_state.LastError is not null) _status.Text += " Sync pending: " + _state.LastError;
        }
        catch (OperationCanceledException) { _status.Text = "Pairing canceled."; }
        catch (Exception ex) { _status.Text = "Could not pair. Check the code, show a new one, and retry. " + ex.Message; }
    }

    private async Task PairAsync()
    {
        try
        {
            await _state.EnsureAsync();
            if (!int.TryParse(_peerPort.Text, out var port))
            {
                _status.Text = "Enter the peer port.";
                return;
            }
            await _state.Node!.PairAsync(_peerHost.Text?.Trim() ?? "", port, _peerCode.Text?.Trim() ?? "");
            _status.Text = "Paired. The code on the other device is no longer valid.";
            ShowPeers();
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private void ShowPeers()
    {
        _peers.Children.Clear();
        if (_state.Catalog is null) return;
        var peers = _state.Catalog.ListPeers(); _shownPeerSignature = PeerSignature(peers);
        _connectionSummary.Text = _state.Catalog.GroupRemoved(_state.Credentials.LocalDeviceId)
            ? "This device was removed from the group. Pair with an existing device to join again."
            : PeerConnectionStatus.Summary(peers);
        foreach (var peer in peers)
        {
            var details = Chrome.Plain(new Button { Text = _state.Catalog.DeviceName(peer.DeviceId) + " · Device details" });
            var id = peer.DeviceId;
            details.Clicked += async (_, _) => await Navigation.PushAsync(new DevicePage(_state, id));
            var row = new VerticalStackLayout
            {
                Padding = Chrome.Thick(0, 8),
                Spacing = Chrome.Dp(4),
                Children =
                {
                    new Label
                    {
                        Text = InternetPeer.IsHost(peer.MagicDns) ? "Internet device · " + peer.DeviceId[..8] : peer.MagicDns + ":" + peer.Port,
                        TextColor = Palette.Text,
                        HorizontalTextAlignment = TextAlignment.Start
                    },
                    new Label
                    {
                        Text = PeerConnectionStatus.Detail(peer),
                        TextColor = Palette.Muted,
                        HorizontalTextAlignment = TextAlignment.Start
                    },
                    details,
                    Chrome.Rule()
                }
            };
            _peers.Children.Add(row);
        }
    }

    string PeerSignature(IReadOnlyList<PeerRecord> peers) => string.Join(';', peers.Select(p => $"{p.DeviceId}|{p.MagicDns}|{p.Port}|{p.ConnectionState}|{p.PairingStamp}|{_state.Catalog?.DeviceName(p.DeviceId)}"));

    void ClearQr() { _qr.Source = null; _qr.IsVisible = false; _qrExpires = null; _currentInvite = null; }

    async Task CopyPairingLink()
    {
        if (_currentInvite is null || _qrExpires <= DateTimeOffset.UtcNow) { _status.Text = "Show a new internet pairing QR first."; return; }
        await Clipboard.Default.SetTextAsync(_currentInvite);
        _status.Text = "Pairing link copied. Share it privately; it expires with this QR code.";
    }

    async Task EnableInternet()
    {
        try { _status.Text = "Connecting internet sync…"; await _state.EnableInternetAsync(); _status.Text = _state.InternetStatus; }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
    async Task DisableInternet()
    {
        CancelPairing(); await _state.DisableInternetAsync(); _status.Text = _state.InternetStatus;
    }
    async Task ShowInternetQr()
    {
        try
        {
            _status.Text = "Preparing pairing…";
            await _state.EnableInternetAsync();
            _state.Node!.Pairing.Enable(TimeSpan.FromMinutes(2));
            _qrExpires = DateTimeOffset.UtcNow.Add(_state.Node.Pairing.Remaining());
            var payload = new InternetPairingInvite(_state.Credentials.LocalDeviceId, _state.Internet!.Address, _state.Node.Pairing.Code!, _qrExpires.Value).Encode();
            _currentInvite = payload;
            byte[] png = PairingQr.Render(payload);
            _qr.Source = ImageSource.FromStream(() => new MemoryStream(png)); _qr.IsVisible = true;
            _code.Text = "";
            _status.Text = "Scan this QR on the other device, then accept its request here. Expires in 2 minutes. Keep this page open.";
        }
        catch (Exception ex) { ClearQr(); _status.Text = ex.Message; }
    }
    async Task ReadInternetQr(bool camera)
    {
        try { var text = await PairingQr.ReadAsync(camera); if (text is not null) await PairInternet(text); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
    async Task PairInternet(string text)
    {
        try
        {
            var invite = InternetPairingInvite.Parse(text.Trim(), DateTimeOffset.UtcNow);
            await _state.EnableInternetAsync();
            if (invite.DeviceId == _state.Credentials.LocalDeviceId) throw new IOException("Scan the QR code from your other device.");
            _status.Text = "Connecting. Accept the request on the device showing the QR code…";
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await _state.Node!.PairAsync(InternetPeer.Host(invite.DeviceId), InternetPeer.Port, invite.Code, timeout.Token, invite);
            _invite.Text = ""; _status.Text = "Paired over the internet. Syncing saves…"; ShowPeers();
            await _state.SyncAllAsync();
            _status.Text = _state.LastError is null ? "Paired. Saves are synced. Keep RetroHub open on both devices." : "Paired. Save sync pending: " + _state.LastError;
            ShowPeers();
        }
        catch (Exception ex) { _invite.Text = ""; _status.Text = ex.Message; }
    }

    private static Button Button(string text, Func<Task> action, bool primary = false)
    {
        var button = primary ? Chrome.Primary(new Button { Text = text }) : Chrome.Plain(new Button { Text = text });
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private static Button Button(string text, Action action, bool primary = false)
    {
        var button = primary ? Chrome.Primary(new Button { Text = text }) : Chrome.Plain(new Button { Text = text });
        button.Clicked += (_, _) => action();
        return button;
    }
}
