using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using RetroHub.Sync;
using Environment = System.Environment;

namespace RetroHub.App;

// hakuX owns process-global JIT/GPU workers. A dedicated process gives every
// launch a clean core without terminating the MAUI library or sync service.
[Activity(Name = "local.retrohub.app.XboxPlayerActivity", Process = ":xbox", Exported = false,
    Theme = "@android:style/Theme.Material.NoActionBar", ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class XboxPlayerActivity : Activity, Android.Hardware.Input.InputManager.IInputDeviceListener
{
    EmulatorSession? session;
    XboxPadSource pad;
    readonly ControllerMenuChord chord = new();
    bool menuStartHeld, menuSelectHeld;
    int starting, closing;
    bool paused;
    bool resumed, menuOpen, surfaceReady;
    nint currentSurface;
    LinearLayout? menu;
    Android.Widget.Button? menuButton;
    Android.Widget.Button[] menuActions = [];
    int menuFocus, menuAxis;
    Catalog? settingsCatalog;
    AlertDialog? settingsDialog;
    readonly Dictionary<Android.Widget.Button,string> menuTitles=new();
    void XboxSettings(bool advanced=false,string? section=null)
    {
        try
        {
            settingsCatalog??=Catalog.Open(Intent!.GetStringExtra("catalog")!,Intent.GetStringExtra("deviceId")!,DeviceInfo.Current.Name);
            var rows=EmulatorSettings.Schema(EmulatorEngine.Xbox).Where(r=>r.Advanced==advanced).ToArray();
            var labels=section is null?rows.Select(r=>r.Section).Distinct().Order().ToArray():rows.Where(r=>r.Section==section).Select(r=>r.Label+" · "+r.Display(EmulatorSettings.Effective(settingsCatalog,EmulatorEngine.Xbox,Intent!.GetStringExtra("gameId"),r))).ToArray();
            var builder=new AlertDialog.Builder(this);
            builder.SetTitle((advanced?"Advanced options":"Emulator settings")+" · Restart required");builder.SetNegativeButton("Back",(_,_)=>{});
            builder.SetItems(labels,(_,args)=>
            {
                if(section is null)XboxSettings(advanced,labels[args.Which]);
                else EditXboxSetting(rows.Where(r=>r.Section==section).ElementAt(args.Which),advanced,section);
            });
            settingsDialog=builder.Show();
        }
        catch(Exception ex){Toast.MakeText(this,ex.Message,ToastLength.Long)?.Show();}
    }
    void EditXboxSetting(EmulatorSetting setting,bool advanced,string section)
    {
        var catalog=settingsCatalog!;string? gameId=Intent!.GetStringExtra("gameId");
        void Save(string? value)
        {
            try {EmulatorSettings.Save(catalog,EmulatorEngine.Xbox,gameId,setting,value);Toast.MakeText(this,"Saved · Restart the game to apply",ToastLength.Short)?.Show();}
            catch(Exception ex){Toast.MakeText(this,ex.Message,ToastLength.Long)?.Show();}
            XboxSettings(advanced,section);
        }
        if(setting.ReadOnly.Length>0){var notice=new AlertDialog.Builder(this);notice.SetMessage(setting.ReadOnly);notice.SetPositiveButton("OK",(_,_)=>XboxSettings(advanced,section));settingsDialog=notice.Show();return;}
        var values=setting.Type=="bool"?new[]{"false","true"}:setting.Values;
        var dialog=new AlertDialog.Builder(this);dialog.SetTitle(setting.Label+" · Restart required");dialog.SetNegativeButton("Cancel",(_,_)=>XboxSettings(advanced,section));dialog.SetNeutralButton("Inherited default",(_,_)=>Save(null));
        if(values.Length>0)dialog.SetItems(setting.Type=="bool"?new[]{"Off","On"}:setting.Choices,(_,args)=>Save(values[args.Which]));
        else
        {
            var entry=new EditText(this){Text=EmulatorSettings.Effective(catalog,EmulatorEngine.Xbox,gameId,setting)};
            dialog.SetView(entry);dialog.SetPositiveButton("Save",(_,_)=>Save(entry.Text??""));
        }
        settingsDialog=dialog.Show();
    }
    PlayerBackCallback? backCallback;
    sealed class PlayerBackCallback(Action action) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => action();
    }
    long started;
    int? owner;
    readonly System.Diagnostics.Stopwatch clock = new();
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen);
        var layout = new Android.Widget.FrameLayout(this);
        var view = new RetroHubSurface(this);
        layout.AddView(view, new Android.Widget.FrameLayout.LayoutParams(-1, -1));
        menuButton = new Android.Widget.Button(this) { Text = "Pause" };
        var exitLayout = new Android.Widget.FrameLayout.LayoutParams(-2, -2, GravityFlags.Top | GravityFlags.Right);
        layout.AddView(menuButton, exitLayout);
        menuButton.Click += (_, _) => ShowMenu(!menuOpen);
        menu = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone };
        menu.SetPadding(32, 24, 32, 24);
        menu.SetBackgroundColor(Android.Graphics.Color.Argb(240, 24, 24, 24));
        var title = new TextView(this) { Text = "RetroHub · Xbox paused", TextSize = 22 };
        title.SetTextColor(Android.Graphics.Color.White);
        menu.AddView(title);
        var resume = new Android.Widget.Button(this) { Text = "Resume game" };
        var exit = new Android.Widget.Button(this) { Text = "Exit to library" };
        var settings = new Android.Widget.Button(this) { Text = "Emulator settings" };
        var advanced = new Android.Widget.Button(this) { Text = "Advanced options" };
        settings.Click+=(_,_)=>XboxSettings();advanced.Click+=(_,_)=>XboxSettings(true);
        resume.Click += (_, _) => ShowMenu(false);
        exit.Click += (_, _) => _ = CloseAsync();
        menuActions = [resume, settings, advanced, exit];
        foreach(var button in menuActions){menuTitles[button]=button.Text??"";menu.AddView(button);}
        var note = new TextView(this) { Text = "Save in the game's own menu before exiting. Normal saves sync to your paired devices." };
        note.SetTextColor(Android.Graphics.Color.White);
        menu.AddView(note);
        layout.AddView(menu, new Android.Widget.FrameLayout.LayoutParams(-2, -2, GravityFlags.Center));
        SetContentView(layout);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            backCallback = new PlayerBackCallback(() => ShowMenu(!menuOpen));
            OnBackInvokedDispatcher?.RegisterOnBackInvokedCallback(0, backCallback);
        }
        view.WindowReady += async (surface, width, height) =>
        {
            currentSurface = surface;
            surfaceReady = surface != 0;
            if (session is not null) session.Resize(width, height, surface);
            UpdatePause();
            if (surface == 0 || Interlocked.Exchange(ref starting, 1) != 0) return;
            try
            {
                session = EmulatorSession.Create(EmulatorEngine.Xbox);
                string game = Intent?.GetStringExtra("game") ?? throw new IOException("Game path missing.");
                string save = Intent?.GetStringExtra("save") ?? throw new IOException("Save folder missing.");
                bool ok = await Task.Run(() => session.Start(game, surface, null, save));
                if (!ok) throw new IOException(session.LastError ?? "hakuX could not start.");
                started = Environment.TickCount64;
                session.Resize(width, height, currentSurface);
                UpdatePause(force: true);
            }
            catch (Exception ex) { await CloseAsync(ex.Message); }
        };
    }
    protected override void OnPause()
    {
        resumed = false; UpdatePause(); pad = default; owner = null;
        XboxPadMap.Present(XboxPadMap.Map(default, true));
        (GetSystemService(InputService) as Android.Hardware.Input.InputManager)?.UnregisterInputDeviceListener(this);
        base.OnPause();
    }
    protected override void OnResume()
    {
        base.OnResume(); resumed = true;
        (GetSystemService(InputService) as Android.Hardware.Input.InputManager)?.RegisterInputDeviceListener(this, null);
        UpdatePause();
    }
    public void OnInputDeviceAdded(int deviceId) { }
    public void OnInputDeviceChanged(int deviceId) => OnInputDeviceRemoved(deviceId);
    public void OnInputDeviceRemoved(int deviceId)
    {
        if (owner != deviceId) return;
        owner = null; pad = default; XboxPadMap.Present(XboxPadMap.Map(default, true));
    }
    public override void OnBackPressed() => ShowMenu(!menuOpen);
    void UpdatePause(bool force = false)
    {
        bool next = !resumed || !surfaceReady || menuOpen;
        if (!force && paused == next) return;
        paused = next;
        if (started == 0) return;
        if (paused) { clock.Stop(); session?.Pause(); }
        else { session?.Resume(); clock.Start(); }
    }
    void ShowMenu(bool show)
    {
        if (closing != 0 || menu is null) return;
        menuOpen = show; menuAxis = 0; menuFocus = 0;
        menu.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
        if (menuButton is not null) menuButton.Text = show ? "Hide menu" : "Pause";
        XboxPadMap.Present(XboxPadMap.Map(default, true));
        pad = default;
        UpdatePause();
        if (show) FocusMenu(0);
    }
    void FocusMenu(int direction)
    {
        menuFocus = (menuFocus + direction + menuActions.Length) % menuActions.Length;
        for (int i = 0; i < menuActions.Length; i++)
            menuActions[i].Text = (i == menuFocus ? "▶ " : "") + menuTitles[menuActions[i]];
        menuActions[menuFocus].RequestFocus();
    }
    async Task CloseAsync(string? error = null)
    {
        if (Interlocked.Exchange(ref closing, 1) != 0) return;
        clock.Stop();
        try { if (session is not null) await Task.Run(session.Stop); }
        catch (Exception ex) { error ??= ex.Message; }
        var result = new Intent();
        if (error is not null) result.PutExtra("error", error);
        result.PutExtra("playedMs", clock.ElapsedMilliseconds);
        SetResult(error is null ? Result.Ok : Result.Canceled, result);
        Finish();
    }
    protected override void OnDestroy()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && backCallback is not null)
            OnBackInvokedDispatcher?.UnregisterOnBackInvokedCallback(backCallback);
        base.OnDestroy();
        settingsCatalog?.Dispose();
        // Upstream has no complete worker teardown. Only this :xbox process ends.
        Android.OS.Process.KillProcess(Android.OS.Process.MyPid());
    }
    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is null) return base.DispatchKeyEvent(e);
        if(settingsDialog?.IsShowing==true)
        {
            if(e.KeyCode==Keycode.ButtonB){if(e.Action==KeyEventActions.Down)settingsDialog.Cancel();return true;}
            if(e.KeyCode==Keycode.ButtonA){using var confirm=new KeyEvent(e.Action,Keycode.DpadCenter);settingsDialog.DispatchKeyEvent(confirm);return true;}
            return settingsDialog.DispatchKeyEvent(e)||base.DispatchKeyEvent(e);
        }
        bool down = e.Action == KeyEventActions.Down;
        if (e.KeyCode is Keycode.ButtonMode or Keycode.Back or Keycode.Escape or Keycode.Menu or Keycode.MediaPause)
        {
            if (down && e.RepeatCount == 0) ShowMenu(!menuOpen);
            return true;
        }
        // Track the chord independently: ShowMenu clears the guest pad, but
        // both physical buttons must be released before this shortcut rearms.
        if (e.KeyCode is Keycode.ButtonStart or Keycode.ButtonSelect)
        {
            if (owner is { } chordOwner && chordOwner != e.DeviceId) return true;
            owner ??= e.DeviceId;
            if (e.KeyCode == Keycode.ButtonStart) menuStartHeld = down;
            else menuSelectHeld = down;
            if (chord.Update(menuStartHeld, menuSelectHeld, true)) ShowMenu(true);
            if (chord.Consuming) return true;
        }
        if (menuOpen)
        {
            if (down && e.RepeatCount == 0)
            {
                if (e.KeyCode is Keycode.DpadUp or Keycode.DpadLeft) FocusMenu(-1);
                else if (e.KeyCode is Keycode.DpadDown or Keycode.DpadRight) FocusMenu(1);
                else if (e.KeyCode is Keycode.ButtonA or Keycode.DpadCenter or Keycode.Enter) menuActions[menuFocus].PerformClick();
                else if (e.KeyCode is Keycode.ButtonB or Keycode.ButtonStart) ShowMenu(false);
            }
            return true;
        }
        if (owner is { } keyOwner && keyOwner != e.DeviceId) return true;
        switch (e.KeyCode)
        {
            case Keycode.ButtonA: pad = pad with { South = down }; break;
            case Keycode.ButtonB: pad = pad with { East = down }; break;
            case Keycode.ButtonX: pad = pad with { West = down }; break;
            case Keycode.ButtonY: pad = pad with { North = down }; break;
            case Keycode.ButtonStart: pad = pad with { Start = down }; break;
            case Keycode.ButtonSelect: pad = pad with { Back = down }; break;
            case Keycode.ButtonL1: pad = pad with { LeftShoulder = down }; break;
            case Keycode.ButtonR1: pad = pad with { RightShoulder = down }; break;
            case Keycode.ButtonL2: pad = pad with { LeftTrigger = down ? 1 : 0 }; break;
            case Keycode.ButtonR2: pad = pad with { RightTrigger = down ? 1 : 0 }; break;
            case Keycode.ButtonThumbl: pad = pad with { LeftStick = down }; break;
            case Keycode.ButtonThumbr: pad = pad with { RightStick = down }; break;
            case Keycode.DpadUp: pad = pad with { Up = down }; break;
            case Keycode.DpadDown: pad = pad with { Down = down }; break;
            case Keycode.DpadLeft: pad = pad with { Left = down }; break;
            case Keycode.DpadRight: pad = pad with { Right = down }; break;
            default: return base.DispatchKeyEvent(e);
        }
        owner ??= e.DeviceId;
        XboxPadMap.Present(XboxPadMap.Map(chord.Consuming ? pad with { Start = false, Back = false } : pad, false));
        return true;
    }
    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e is null || (e.Source & InputSourceType.Joystick) == 0) return base.DispatchGenericMotionEvent(e);
        if (menuOpen)
        {
            float y = e.GetAxisValue(Android.Views.Axis.HatY);
            if (Math.Abs(y) < .55f) y = e.GetAxisValue(Android.Views.Axis.Y);
            int direction = Math.Abs(y) >= .55f ? Math.Sign(y) : 0;
            if (direction != 0 && direction != menuAxis)
            {
                if(settingsDialog?.IsShowing==true)
                {
                    var key=direction<0?Keycode.DpadUp:Keycode.DpadDown;
                    using var down=new KeyEvent(KeyEventActions.Down,key);using var up=new KeyEvent(KeyEventActions.Up,key);
                    settingsDialog.DispatchKeyEvent(down);settingsDialog.DispatchKeyEvent(up);
                }
                else FocusMenu(direction);
            }
            menuAxis = direction;
            return true;
        }
        if (owner is { } motionOwner && motionOwner != e.DeviceId) return true;
        owner ??= e.DeviceId;
        float Axis(Android.Views.Axis axis) { float v = e.GetAxisValue(axis); return Math.Abs(v) < 0.15f ? 0 : Math.Clamp(v, -1, 1); }
        bool zr = e.Device?.GetMotionRange(Android.Views.Axis.Z) is not null;
        pad = pad with { LeftX = Axis(Android.Views.Axis.X), LeftY = -Axis(Android.Views.Axis.Y),
            RightX = Axis(zr ? Android.Views.Axis.Z : Android.Views.Axis.Rx), RightY = -Axis(zr ? Android.Views.Axis.Rz : Android.Views.Axis.Ry),
            LeftTrigger = Math.Max(0, e.GetAxisValue(Android.Views.Axis.Ltrigger)), RightTrigger = Math.Max(0, e.GetAxisValue(Android.Views.Axis.Rtrigger)),
            Up = Axis(Android.Views.Axis.HatY) < 0, Down = Axis(Android.Views.Axis.HatY) > 0,
            Left = Axis(Android.Views.Axis.HatX) < 0, Right = Axis(Android.Views.Axis.HatX) > 0 };
        XboxPadMap.Present(XboxPadMap.Map(pad, false)); return true;
    }
}
