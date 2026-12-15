package local.retrohub.emulation;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ComponentName;
import android.content.Intent;
import android.content.ServiceConnection;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.Message;
import android.os.Messenger;
import android.os.RemoteException;
import android.os.SystemClock;
import android.util.Log;
import android.view.Gravity;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.channels.FileLock;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Locale;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;
import java.util.function.IntConsumer;

import xendroid.compose.Emulator;
import xendroid.compose.Utils;

/** Hosts the linked Xendroid core in RetroHub's own single-use game process. */
public final class Xbox360PlayerActivity extends Activity implements SurfaceHolder.Callback {
    private static final int XENDROID_ISO_FORMAT = 0;
    private static final String PAYDAY_2_TITLE_ID = "464F0800";
    private static final String TURNIP_DRIVER_ASSET = "xbox360/drivers/turnip-v32/libvulkan_freedreno.so";
    private static final int READY = 1, SAVE = 2, LIST = 3, LOAD = 4, SYNC = 5, NATIVE_RESULT = 6, PREPARE_NORMAL = 7;
    private static final int SAVE_FILE = 10, LOAD_FILE = 11, STATUS = 12, CHOICES = 13, SYNC_STATUS = 14, NORMAL_PREPARED = 15;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Messenger statePlayer = new Messenger(new Handler(Looper.getMainLooper(), this::stateMessage));
    private final int[] input = new int[24];
    private final int[] touchInput = new int[24];
    private final int[] gamepadInput = new int[24];
    private final CompletableFuture<Void> normalSavePrepared = new CompletableFuture<>();
    private Messenger stateHost;
    private boolean saveHostBound;
    private final ServiceConnection saveHostConnection = new ServiceConnection() {
        @Override public void onServiceConnected(ComponentName name, IBinder service) { }
        @Override public void onServiceDisconnected(ComponentName name) { }
    };
    private Emulator core;
    private RandomAccessFile lockFile;
    private FileLock storageLock;
    private TextView status;
    private LinearLayout leftControls;
    private LinearLayout rightControls;
    private AlertDialog menu;
    private AlertDialog guestDialog;
    private boolean booted;
    private boolean attached;
    private boolean ready;
    private boolean stopping;
    private boolean foreground;
    private boolean stateBusy;
    private boolean fullscreen = true;
    private int gamepadId = Integer.MIN_VALUE;
    private int keyButtons;
    private int hatButtons;
    private int leftTrigger;
    private int rightTrigger;
    private int menuDirection;
    private int menuSelection;
    private String stateStatus;
    private int menuButtons;
    private boolean menuChord;
    private long bootDeadline;
    private long playingSince;
    private long playedMs;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        if (Build.VERSION.SDK_INT >= 33) stateHost = getIntent().getParcelableExtra("stateHost", Messenger.class);
        else stateHost = getIntent().getParcelableExtra("stateHost");
        if (stateHost != null) {
            try {
                stateHost.getBinder().linkToDeath(() -> ui.post(this::stateHostLost), 0);
                var hostService = new Intent().setClassName(getPackageName(), "local.retrohub.emulation.Xbox360SaveHostService");
                saveHostBound = bindService(hostService, saveHostConnection, BIND_AUTO_CREATE);
            } catch (RemoteException failure) { stateHostLost(); }
        }
        Arrays.fill(input, Integer.MIN_VALUE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        FrameLayout frame = new FrameLayout(this);
        frame.setBackgroundColor(Color.BLACK);
        SurfaceView surface = new SurfaceView(this);
        frame.addView(surface, new FrameLayout.LayoutParams(-1, -1));
        status = new TextView(this);
        status.setTextColor(Color.WHITE);
        status.setText("Starting Xbox 360…");
        status.setGravity(Gravity.CENTER);
        frame.addView(status, new FrameLayout.LayoutParams(-1, -1));
        leftControls = controls(frame, Gravity.LEFT);
        rightControls = controls(frame, Gravity.RIGHT);
        buttons(leftControls, new String[]{"LB", "LT", "Up"}, new int[]{10, 14, 1});
        buttons(leftControls, new String[]{"Left", "Down", "Right"}, new int[]{0, 3, 2});
        buttons(leftControls, new String[]{"View", "Start"}, new int[]{8, 9});
        buttons(leftControls, new String[]{"←", "↑", "↓", "→"}, new int[]{16, 17, 19, 18});
        buttons(rightControls, new String[]{"RB", "RT", "Y"}, new int[]{11, 15, 7});
        buttons(rightControls, new String[]{"X", "A", "B"}, new int[]{6, 4, 5});
        frame.setOnApplyWindowInsetsListener((view, insets) -> {
            var cutout = insets.getDisplayCutout();
            int left = cutout == null ? 0 : cutout.getSafeInsetLeft();
            int right = cutout == null ? 0 : cutout.getSafeInsetRight();
            var leftPosition = (FrameLayout.LayoutParams) leftControls.getLayoutParams();
            var rightPosition = (FrameLayout.LayoutParams) rightControls.getLayoutParams();
            leftPosition.leftMargin = left;
            rightPosition.rightMargin = right;
            view.requestLayout();
            return insets;
        });
        setContentView(frame);
        applyFullscreen();
        new Thread(() -> {
            try {
                prepare(getIntent().getStringExtra("game"));
                ui.post(() -> {
                    if (stopping || isFinishing()) return;
                    var holder = surface.getHolder();
                    holder.addCallback(this);
                    if (holder.getSurface().isValid() && !attached) surfaceCreated(holder);
                });
            } catch (Exception | LinkageError failure) {
                ui.post(() -> fail(failure.getMessage()));
            }
        }, "Prepare Xbox 360").start();
        setTouchControls(!getIntent().getBooleanExtra("controller", false));
    }

    private void prepare(String path) throws Exception {
        if (path == null || path.trim().isEmpty()) throw new IOException("The game file is missing.");
        var root = new File(getFilesDir(), "xbox360");
        var content = new File(root, "content");
        Files.createDirectories(content.toPath());
        lockFile = new RandomAccessFile(new File(root, "session.lock"), "rw");
        storageLock = lockFile.getChannel().tryLock();
        if (storageLock == null) throw new IOException("An Xbox 360 game is already running.");
        if (path.startsWith("content://")) {
            try (var disc = getContentResolver().openFileDescriptor(Uri.parse(path), "r")) {
                if (disc == null) throw new IOException("RetroHub could not open this disc image.");
            }
        } else if (!new File(path).isFile()) {
            throw new IOException("The disc image could not be found.");
        }
        xendroid.compose.Application.ctx = getApplicationContext();
        Emulator.load_library();
        core = Emulator.get;
        core.setup_context(this);
        var config = new File(root, "xenia-canary.config.toml");
        Emulator.ProfileInfo[] profiles = core.list_profiles(content.getAbsolutePath());
        String activeProfile = null;
        if (config.exists() && profiles != null && profiles.length > 0) {
            var settings = Emulator.Config.open_config_file(config.getAbsolutePath());
            try {
                String configured = settings.load_config_entry("Profiles|logged_profile_slot_0_xuid");
                for (var profile : profiles) {
                    if (profile.xuid.equalsIgnoreCase(configured)) { activeProfile = profile.xuid; break; }
                }
            } finally { settings.free_config(); }
        }
        if (activeProfile == null) {
            activeProfile = profiles == null || profiles.length == 0
                ? core.create_profile(content.getAbsolutePath(), "RetroHub", 1, 103)
                : profiles[0].xuid;
            if (activeProfile == null) throw new IOException("The local Xbox 360 profile could not be created.");
            if (config.exists()) {
                var settings = Emulator.Config.open_config_file(config.getAbsolutePath());
                settings.save_config_entry("Profiles|logged_profile_slot_0_xuid", "\"" + activeProfile + "\"");
                settings.close_config_file();
            } else {
                Files.write(config.toPath(), ("[Profiles]\nlogged_profile_slot_0_xuid = \"" + activeProfile + "\"\n")
                    .getBytes(StandardCharsets.UTF_8));
            }
        }
        String title = getIntent().getStringExtra("titleId");
        if (title == null && !path.startsWith("content://")) {
            String lower = path.toLowerCase(Locale.ROOT);
            int format = lower.endsWith(".zar") ? 2 : lower.endsWith(".xex") ? 1 : XENDROID_ISO_FORMAT;
            title = core.title_id_from_path(path, format);
        }
        if (title != null && stateHost != null) prepareNormalSave(title, activeProfile);
        var args = new ArrayList<String>();
        args.add("--storage_root=" + root.getAbsolutePath());
        args.add("--config=" + config.getAbsolutePath());
        args.add("--log_file=" + new File(root, "xenia.log").getAbsolutePath());
        int resolution = getPreferences(MODE_PRIVATE).getInt("resolution", 0);
        if (resolution > 0) {
            args.add("--draw_resolution_scale_x=" + resolution);
            args.add("--draw_resolution_scale_y=" + resolution);
        }
        addPayday2Driver(title, config, args);
        addGameProfile(root, title, args);
        core.setup_game_path(path);
        core.setup_launch_args(args.toArray(new String[0]));
        core.set_fatal_report_path(new File(root, "boot-error.txt").getAbsolutePath());
        core.setup_uri_info_list_file(new File(root, "uri_info_list.json").getAbsolutePath());
    }

    private void addGameProfile(File root, String title, ArrayList<String> args) {
        if (title == null || !title.matches("[0-9A-Fa-f]{8}")) return;
        File userFile = new File(new File(root, "config"), title.toUpperCase(Locale.ROOT) + ".config.toml");
        Emulator.Config user = null;
        try (var reader = new BufferedReader(new InputStreamReader(
                getAssets().open("xbox360/recommended.json"), StandardCharsets.UTF_8))) {
            if (userFile.isFile()) user = Emulator.Config.open_config_file(userFile.getAbsolutePath());
            var userSettings = user;
            var added = XendroidGameProfiles.arguments(
                reader.lines().collect(java.util.stream.Collectors.joining("\n")), title,
                Build.VERSION.SDK_INT, Build.MANUFACTURER, Build.MODEL, args,
                key -> userSettings != null && userSettings.load_config_entry(key) != null);
            args.addAll(added);
            Log.i("RetroHubXbox360", "Title " + title + " applied " + added.size() + " recommended settings");
        } catch (IOException | org.json.JSONException | RuntimeException | Emulator.ConfigFileException e) {
            Log.w("RetroHubXbox360", "Could not read the title settings for " + title, e);
        } finally {
            if (user != null) user.free_config();
        }
    }

    private void prepareNormalSave(String title, String profile) throws Exception {
        Message message = Message.obtain(null, PREPARE_NORMAL);
        message.replyTo = statePlayer;
        var data = new Bundle();
        data.putString("title", title);
        data.putString("profile", profile);
        message.setData(data);
        stateHost.send(message);
        normalSavePrepared.get(30, TimeUnit.SECONDS);
    }

    private void addPayday2Driver(String title, File config, ArrayList<String> args) {
        // On the SM8850, the stock Vulkan driver can leave the Safe House invisible at spawn.
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S || !"SM8850".equalsIgnoreCase(Build.SOC_MODEL)
            || !PAYDAY_2_TITLE_ID.equalsIgnoreCase(title)) return;

        try {
            var settings = Emulator.Config.open_config_file(config.getAbsolutePath());
            try {
                String selectedDriver = settings.load_config_entry("Vulkan|vulkan_lib_path");
                if (selectedDriver != null && !selectedDriver.isBlank()) return;
            } finally {
                settings.free_config();
            }

            var driver = new File(getFilesDir(), TURNIP_DRIVER_ASSET);
            if (!driver.isFile()) {
                try (var asset = getAssets().open(TURNIP_DRIVER_ASSET)) {
                    Files.createDirectories(driver.getParentFile().toPath());
                    var temporaryDriver = new File(driver.getParentFile(), driver.getName() + ".tmp").toPath();
                    Files.copy(asset, temporaryDriver, StandardCopyOption.REPLACE_EXISTING);
                    Files.move(temporaryDriver, driver.toPath(), StandardCopyOption.ATOMIC_MOVE);
                }
            }
            args.add("--vulkan_lib_path=" + driver.getAbsolutePath());
        } catch (IOException | RuntimeException | Emulator.ConfigFileException failure) {
            Log.w("RetroHubXbox360", "Could not select the Payday 2 graphics driver", failure);
        }
    }

    @Override public void surfaceCreated(SurfaceHolder holder) {
        if (stopping || attached) return;
        core.setup_surface(holder.getSurface());
        attached = true;
        if (booted) {
            updatePause();
            return;
        }
        try {
            core.boot();
            booted = true;
            bootDeadline = SystemClock.elapsedRealtime() + 60_000;
            ui.post(this::inspectCore);
        } catch (Exception failure) {
            fail(failure.getMessage());
        }
    }

    @Override public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (booted && attached && width > 0 && height > 0) core.change_surface(width, height);
    }

    @Override public void surfaceDestroyed(SurfaceHolder holder) {
        attached = false;
        if (booted && !stopping) {
            updatePause();
            core.setup_surface(null);
        }
    }

    private void inspectCore() {
        if (stopping) return;
        String failure = core.boot_failure();
        if (failure != null) {
            fail("Xendroid+ could not start this game (" + failure + ").");
            return;
        }
        if (!ready) {
            String title = core.active_title_id();
            if (title != null && !title.isEmpty() && core.host_present_submission_count() > 0) {
                ready = true;
                playingSince = SystemClock.elapsedRealtime();
                status.setVisibility(View.GONE);
                Log.i("RetroHubXbox360", "Xendroid+ presented title " + title);
                core.set_audio_volume(getPreferences(MODE_PRIVATE).getInt("volume", core.audio_volume()));
                if (stateHost != null) beginStateAction(READY, 0, "Checking latest state…");
                updatePause();
            } else if (SystemClock.elapsedRealtime() >= bootDeadline) {
                fail("The Xbox 360 game did not start within one minute.");
                return;
            }
        }
        var request = core.msgbox_request();
        if (guestDialog == null && menu == null && foreground && !stateBusy && request != null) {
            guestDialog = new AlertDialog.Builder(this).setTitle(request.title).setMessage(request.text)
                .setItems(request.buttons, (dialog, button) -> core.msgbox_submit(request.id, button))
                .setCancelable(false).create();
            guestDialog.setOnDismissListener(dialog -> guestDialog = null);
            guestDialog.show();
        }
        ui.postDelayed(this::inspectCore, 250);
    }

    @Override protected void onResume() {
        super.onResume();
        foreground = true;
        updatePause();
    }

    @Override protected void onPause() {
        foreground = false;
        menuButtons = 0;
        menuChord = false;
        updatePause();
        super.onPause();
    }

    private void updatePause() {
        if (!ready || stopping) return;
        boolean play = attached && foreground && menu == null && !stateBusy;
        if (play && playingSince == 0) {
            core.resume();
            playingSince = SystemClock.elapsedRealtime();
        } else if (!play && playingSince != 0) {
            releaseInputs();
            playedMs += SystemClock.elapsedRealtime() - playingSince;
            playingSince = 0;
            core.pause();
        }
    }

    @Override public void onBackPressed() { showMenu(); }

    private void showMenu() {
        if (menu != null) return;
        showPauseActions();
    }

    private void showPauseActions() {
        if (guestDialog != null || stopping) return;
        String heading = stateStatus == null ? "Xbox 360 · Paused" : stateStatus;
        if (stateBusy) {
            if (menu != null) menu.setTitle(heading);
            return;
        }
        showItems(heading, new String[]{"Resume", "Save state", "Load state", "Save and sync in-game progress",
            "Emulator settings", "Advanced options", fullscreen ? "Exit fullscreen" : "Fullscreen",
            "Return to library"}, choice -> {
            switch (choice) {
                case 0 -> menu.dismiss();
                case 1 -> beginStateAction(SAVE, 0, "Saving state…");
                case 2 -> beginStateAction(LIST, 0, "Finding saved states…");
                case 3 -> beginStateAction(SYNC, 0, "Starting save sync…");
                case 4 -> showSettings();
                case 5 -> showResolution();
                case 6 -> {
                    fullscreen = !fullscreen;
                    applyFullscreen();
                    menu.dismiss();
                }
                case 7 -> stop(null);
            }
        });
    }

    private void showSettings() {
        boolean showTouch = leftControls.getVisibility() != View.VISIBLE;
        showItems("Emulator settings", new String[]{showTouch ? "Show touch controls" : "Hide touch controls",
            "Audio volume", "Back to pause menu"}, choice -> {
            if (choice == 0) {
                setTouchControls(showTouch);
                showSettings();
            } else if (choice == 1) {
                showItems("Audio volume", new String[]{"Muted", "25%", "50%", "75%", "100%", "Back to settings"}, volume -> {
                    if (volume < 5 && ready) {
                        core.set_audio_volume(volume * 25);
                        getPreferences(MODE_PRIVATE).edit().putInt("volume", volume * 25).apply();
                    }
                    showSettings();
                });
            } else showPauseActions();
        });
    }

    private void applyFullscreen() {
        var window = getWindow();
        var decor = window.getDecorView();
        var attributes = window.getAttributes();
        attributes.layoutInDisplayCutoutMode = !fullscreen
            ? WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_DEFAULT
            : Build.VERSION.SDK_INT >= 30
                ? WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
                : WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
        window.setAttributes(attributes);
        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(!fullscreen);
            var bars = decor.getWindowInsetsController();
            if (bars != null) {
                if (fullscreen) bars.hide(WindowInsets.Type.systemBars());
                else bars.show(WindowInsets.Type.systemBars());
            }
        }
        if (fullscreen) Utils.enable_fullscreen(window);
        else decor.setSystemUiVisibility(0);
        decor.requestApplyInsets();
    }

    private void showResolution() {
        showItems("Internal resolution · restart required",
            new String[]{"Default", "1× · required for save states", "2×", "3×", "Back to pause menu"}, choice -> {
                if (choice < 4) {
                    getPreferences(MODE_PRIVATE).edit().putInt("resolution", choice).apply();
                    stateStatus = "Resolution will change when you restart the game.";
                }
                showPauseActions();
            });
    }

    private void showItems(String title, String[] labels, IntConsumer select) {
        var previous = menu;
        var rows = new android.widget.ArrayAdapter<String>(this, android.R.layout.simple_list_item_1, labels) {
            @Override public View getView(int position, View recycled, ViewGroup parent) {
                View row = super.getView(position, recycled, parent);
                row.setBackgroundColor(position == menuSelection ? 0xff45585f : Color.TRANSPARENT);
                return row;
            }
        };
        var options = new AlertDialog.Builder(this).setTitle(title).setAdapter(
            rows, null).create();
        menu = options;
        android.content.DialogInterface.OnKeyListener menuKeys = (dialog, key, event) -> {
            if (handleMenuChord(event)) return true;
            if (key == KeyEvent.KEYCODE_BUTTON_B || key == KeyEvent.KEYCODE_BUTTON_MODE || key == KeyEvent.KEYCODE_BACK) {
                if (event.getAction() == KeyEvent.ACTION_UP && !stateBusy) dialog.dismiss();
                return true;
            }
            if (key == KeyEvent.KEYCODE_DPAD_UP || key == KeyEvent.KEYCODE_DPAD_DOWN) {
                if (event.getAction() == KeyEvent.ACTION_DOWN)
                    moveMenuSelection(key == KeyEvent.KEYCODE_DPAD_UP ? -1 : 1);
                return true;
            }
            if (key != KeyEvent.KEYCODE_BUTTON_A && key != KeyEvent.KEYCODE_DPAD_CENTER) return false;
            if (event.getAction() == KeyEvent.ACTION_UP && !stateBusy) {
                select.accept(menuSelection);
            }
            return true;
        };
        options.setOnKeyListener(menuKeys);
        options.setOnDismissListener(dialog -> {
            if (menu == options) { menu = null; updatePause(); }
        });
        options.setCanceledOnTouchOutside(false);
        options.show();
        var list = options.getListView();
        menuSelection = menuDirection = 0;
        list.setOnKeyListener((view, key, event) -> menuKeys.onKey(options, key, event));
        list.setOnItemClickListener((parent, view, position, id) -> {
            if (!stateBusy) select.accept(position);
        });
        list.setOnGenericMotionListener((view, event) -> moveMenu(event));
        list.requestFocusFromTouch();
        list.setSelection(0);
        if (previous != null) previous.dismiss();
        updatePause();
    }

    private void moveMenuSelection(int direction) {
        if (menu == null || stateBusy) return;
        var list = menu.getListView();
        menuSelection = Math.max(0, Math.min(list.getCount() - 1, menuSelection + direction));
        list.requestFocusFromTouch();
        list.smoothScrollToPosition(menuSelection);
        for (int row = 0; row < list.getChildCount(); row++) {
            list.getChildAt(row).setBackgroundColor(list.getFirstVisiblePosition() + row == menuSelection
                ? 0xff45585f : Color.TRANSPARENT);
        }
    }

    private boolean moveMenu(MotionEvent event) {
        if (!event.isFromSource(InputDevice.SOURCE_JOYSTICK)) return false;
        float position = event.getAxisValue(MotionEvent.AXIS_HAT_Y);
        if (Math.abs(position) < .55f) position = axis(event, MotionEvent.AXIS_Y, MotionEvent.AXIS_Y);
        int direction = Math.abs(position) < .55f ? 0 : position > 0 ? 1 : -1;
        if (direction != 0 && direction != menuDirection) moveMenuSelection(direction);
        menuDirection = direction;
        return true;
    }

    private void beginStateAction(int action, int value, String label) {
        if (!ready || stopping || stateBusy) return;
        if (stateHost == null) {
            showStateStatus("Save sync is unavailable in this build.");
            return;
        }
        stateBusy = true;
        showStateStatus(label);
        updatePause();
        if (!sendStateMessage(action, value, null)) {
            stateBusy = false;
            showStateStatus("RetroHub could not start this save operation.");
            updatePause();
        }
    }

    private boolean sendStateMessage(int action, int value, String error) {
        var recipient = stateHost;
        if (recipient == null) return false;
        Message message = Message.obtain(null, action, value, 0);
        message.replyTo = statePlayer;
        if (error != null) {
            var data = new Bundle();
            data.putString("text", error);
            message.setData(data);
        }
        try { recipient.send(message); return true; }
        catch (RemoteException failure) { return false; }
    }

    private void stateHostLost() {
        stateHost = null;
        normalSavePrepared.complete(null);
        if (stopping || status == null) return;
        stateBusy = false;
        showStateStatus("Save sync disconnected. Return to the library and reopen the game to reconnect.");
        updatePause();
    }

    private boolean stateMessage(Message message) {
        if (message.sendingUid != android.os.Process.myUid() || stopping) return true;
        String text = message.getData().getString("text");
        switch (message.what) {
            case SAVE_FILE, LOAD_FILE -> {
                int sequence = message.arg1;
                boolean save = message.what == SAVE_FILE;
                new Thread(() -> {
                    String error;
                    try {
                        int result = save ? core.xsav_save_file(text) : core.xsav_restore_file(text);
                        error = stateError(result);
                    } catch (RuntimeException | LinkageError failure) {
                        error = "The Xendroid+ state operation failed.";
                    }
                    sendStateMessage(NATIVE_RESULT, sequence, error);
                }, "Xbox 360 save state").start();
            }
            case STATUS -> {
                stateBusy = false;
                showStateStatus(text);
                if (message.arg1 == 1 && menu != null) menu.dismiss();
                if (message.arg1 == 2 && menu == null) showPauseActions();
                updatePause();
            }
            case CHOICES -> {
                stateBusy = false;
                String[] labels = message.getData().getStringArray("labels");
                if (labels == null || labels.length == 0) {
                    showStateStatus("No compatible states on this device. Sync saves to check your paired devices.");
                } else {
                    showItems("Load state", labels, position -> beginStateAction(LOAD, position, "Loading state…"));
                }
                updatePause();
            }
            case SYNC_STATUS -> { if (!stateBusy) showStateStatus(text); }
            case NORMAL_PREPARED -> normalSavePrepared.complete(null);
            default -> { }
        }
        return true;
    }

    private static String stateError(int result) {
        return switch (result) {
            case Emulator.XSAV_OK -> null;
            case Emulator.XSAV_NOT_READY -> "Wait until the game is running.";
            case Emulator.XSAV_UNSUPPORTED_RESOLUTION_SCALE -> "Set internal resolution to 1× and restart the game.";
            case Emulator.XSAV_TITLE_MISMATCH -> "This state belongs to a different game.";
            case Emulator.XSAV_CORRUPT_OR_TRUNCATED -> "The state file is damaged.";
            case Emulator.XSAV_UNRELOCATABLE_COLD_START -> "This state needs its original Xbox 360 session.";
            case Emulator.XSAV_AUDIO_PAUSE_TIMEOUT -> "Game audio did not pause in time. Try again.";
            default -> "Xendroid+ rejected the state (code " + result + ").";
        };
    }

    private void showStateStatus(String text) {
        stateStatus = text;
        if (text == null) return;
        if (menu != null) menu.setTitle(text);
        else if (!stateBusy) Toast.makeText(this, text, Toast.LENGTH_SHORT).show();
    }

    private void fail(String error) {
        if (!stopping) stop(error == null ? "The Xbox 360 game could not start." : error);
    }

    private void stop(String error) {
        if (stopping) return;
        stopping = true;
        if (menu != null) menu.dismiss();
        releaseInputs();
        if (playingSince != 0) playedMs += SystemClock.elapsedRealtime() - playingSince;
        status.setText("Closing Xbox 360…");
        status.setVisibility(View.VISIBLE);
        ui.postDelayed(() -> {
            if (isFinishing()) return;
            Log.w("RetroHubXbox360", "The core did not finish shutdown before the player closed.");
            finishStop(error, false);
        }, 5000);
        new Thread(() -> {
            if (booted) {
                core.msgbox_cancel_all();
                core.keyboard_cancel_all();
                core.disc_cancel_all();
                // The native teardown waits for guest and GPU workers to exit.
                if (ready) core.resume();
                core.quit();
            }
            ui.post(() -> finishStop(error, true));
        }, "Stop Xbox 360").start();
    }

    private void finishStop(String error, boolean cleanStop) {
        if (isFinishing()) return;
        var result = new Intent().putExtra("playedMs", playedMs).putExtra("cleanStop", cleanStop);
        if (error != null) result.putExtra("error", error);
        setResult(error == null ? RESULT_OK : RESULT_CANCELED, result);
        finish();
    }

    @Override protected void onDestroy() {
        if (saveHostBound) unbindService(saveHostConnection);
        super.onDestroy();
        // The native engine owns a single native app and boot thread per process.
        // Android closes the file, surface and storage lock as this process exits.
        ui.post(() -> android.os.Process.killProcess(android.os.Process.myPid()));
    }

    @Override public boolean dispatchKeyEvent(KeyEvent event) {
        if (ready && !stopping && handleMenuChord(event)) return true;
        if (event.getKeyCode() == KeyEvent.KEYCODE_BUTTON_MODE && menu == null) {
            if (event.getAction() == KeyEvent.ACTION_UP) showMenu();
            return true;
        }
        if (menu != null || guestDialog != null || !ready || stopping) return super.dispatchKeyEvent(event);
        int key = switch (event.getKeyCode()) {
            case KeyEvent.KEYCODE_DPAD_LEFT -> 0;
            case KeyEvent.KEYCODE_DPAD_UP -> 1;
            case KeyEvent.KEYCODE_DPAD_RIGHT -> 2;
            case KeyEvent.KEYCODE_DPAD_DOWN -> 3;
            case KeyEvent.KEYCODE_BUTTON_A -> 4;
            case KeyEvent.KEYCODE_BUTTON_B -> 5;
            case KeyEvent.KEYCODE_BUTTON_X -> 6;
            case KeyEvent.KEYCODE_BUTTON_Y -> 7;
            case KeyEvent.KEYCODE_BUTTON_SELECT -> 8;
            case KeyEvent.KEYCODE_BUTTON_START -> 9;
            case KeyEvent.KEYCODE_BUTTON_L1 -> 10;
            case KeyEvent.KEYCODE_BUTTON_R1 -> 11;
            case KeyEvent.KEYCODE_BUTTON_THUMBL -> 12;
            case KeyEvent.KEYCODE_BUTTON_THUMBR -> 13;
            case KeyEvent.KEYCODE_BUTTON_L2 -> 14;
            case KeyEvent.KEYCODE_BUTTON_R2 -> 15;
            default -> -1;
        };
        if (key < 0) return super.dispatchKeyEvent(event);
        if (stateBusy || !claimGamepad(event.getDeviceId())) return true;
        if (event.getAction() == KeyEvent.ACTION_DOWN) keyButtons |= 1 << key;
        if (event.getAction() == KeyEvent.ACTION_UP) keyButtons &= ~(1 << key);
        updateButtons();
        return true;
    }

    private boolean handleMenuChord(KeyEvent event) {
        int button = switch (event.getKeyCode()) {
            case KeyEvent.KEYCODE_BUTTON_START -> 1;
            case KeyEvent.KEYCODE_BUTTON_SELECT -> 2;
            default -> 0;
        };
        if (button == 0) return false;
        if (event.getAction() == KeyEvent.ACTION_DOWN) menuButtons |= button;
        if (event.getAction() == KeyEvent.ACTION_UP) menuButtons &= ~button;
        if (menuChord) {
            if (menuButtons == 0) menuChord = false;
            return true;
        }
        if (menuButtons != 3 || menu != null || guestDialog != null) return false;
        menuChord = true;
        showMenu();
        return true;
    }

    @Override public boolean dispatchGenericMotionEvent(MotionEvent event) {
        if (!event.isFromSource(InputDevice.SOURCE_JOYSTICK) || event.getActionMasked() != MotionEvent.ACTION_MOVE
            || !ready || stopping || guestDialog != null) {
            return super.dispatchGenericMotionEvent(event);
        }
        if (menu != null) return moveMenu(event);
        if (stateBusy || !claimGamepad(event.getDeviceId())) return true;
        stick(axis(event, MotionEvent.AXIS_X, MotionEvent.AXIS_X), 16);
        stick(axis(event, MotionEvent.AXIS_Y, MotionEvent.AXIS_Y), 17);
        stick(axis(event, MotionEvent.AXIS_Z, MotionEvent.AXIS_RX), 20);
        stick(axis(event, MotionEvent.AXIS_RZ, MotionEvent.AXIS_RY), 21);
        leftTrigger = trigger(event, MotionEvent.AXIS_LTRIGGER, MotionEvent.AXIS_BRAKE);
        rightTrigger = trigger(event, MotionEvent.AXIS_RTRIGGER, MotionEvent.AXIS_GAS);
        float x = event.getAxisValue(MotionEvent.AXIS_HAT_X);
        float y = event.getAxisValue(MotionEvent.AXIS_HAT_Y);
        hatButtons = (x < -.5f ? 1 : 0) | (y < -.5f ? 2 : 0) | (x > .5f ? 4 : 0) | (y > .5f ? 8 : 0);
        updateButtons();
        return true;
    }

    private boolean claimGamepad(int id) {
        if (id == gamepadId) return true;
        if (gamepadId >= 0 && InputDevice.getDevice(gamepadId) != null) return false;
        clearGamepad();
        gamepadId = id;
        return true;
    }

    private static InputDevice.MotionRange range(MotionEvent event, int axis) {
        InputDevice device = event.getDevice();
        return device == null ? null : device.getMotionRange(axis, InputDevice.SOURCE_JOYSTICK);
    }

    private static float axis(MotionEvent event, int primary, int fallback) {
        var motionRange = range(event, primary);
        int code = motionRange == null ? fallback : primary;
        if (motionRange == null) motionRange = range(event, fallback);
        float value = event.getAxisValue(code);
        float deadzone = Math.max(.12f, motionRange == null ? 0 : motionRange.getFlat());
        return Math.abs(value) <= deadzone ? 0 : Math.max(-1, Math.min(1, value));
    }

    private static int trigger(MotionEvent event, int primary, int fallback) {
        var motionRange = range(event, primary);
        int code = motionRange == null ? fallback : primary;
        if (motionRange == null) motionRange = range(event, fallback);
        float value = event.getAxisValue(code);
        if (motionRange != null && motionRange.getRange() > 0)
            value = (value - motionRange.getMin()) / motionRange.getRange();
        return Math.round(255 * Math.max(0, Math.min(1, value)));
    }

    private void updateButtons() {
        int held = keyButtons | hatButtons;
        for (int key = 0; key < 14; key++)
            updateGamepad(key, (held & (1 << key)) != 0 ? 1 : 0);
        updateGamepad(14, leftTrigger > 0 ? leftTrigger : (held & (1 << 14)) != 0 ? 255 : 0);
        updateGamepad(15, rightTrigger > 0 ? rightTrigger : (held & (1 << 15)) != 0 ? 255 : 0);
    }

    private void stick(float axis, int negative) {
        int value = Math.round(32767 * axis);
        updateGamepad(negative, Math.max(0, -value));
        updateGamepad(negative + 2, Math.max(0, value));
    }

    private void updateGamepad(int key, int value) {
        gamepadInput[key] = value;
        send(key, Math.max(value, touchInput[key]));
    }

    private void updateTouch(int key, boolean pressed) {
        touchInput[key] = pressed ? key < 14 ? 1 : key < 16 ? 255 : 32767 : 0;
        send(key, Math.max(touchInput[key], gamepadInput[key]));
    }

    private void send(int key, int value) {
        if (input[key] == value) return;
        input[key] = value;
        // Xendroid's directional keys carry the signed XInput axis value.
        // Android Y increases downwards, while XInput Y increases upwards.
        int amount = switch (key) {
            case 16, 19, 20, 23 -> -value;
            default -> value;
        };
        core.key_event(key, value != 0, key < 14 ? -1 : amount);
    }

    private void clearGamepad() {
        keyButtons = hatButtons = leftTrigger = rightTrigger = 0;
        for (int key = 0; key < input.length; key++) updateGamepad(key, 0);
    }

    private void releaseInputs() {
        if (!ready) return;
        Arrays.fill(touchInput, 0);
        clearGamepad();
        menuDirection = 0;
    }

    private LinearLayout controls(FrameLayout frame, int side) {
        var controls = new LinearLayout(this);
        controls.setOrientation(LinearLayout.VERTICAL);
        frame.addView(controls, new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | side));
        return controls;
    }

    private void buttons(LinearLayout parent, String[] labels, int[] keys) {
        var row = new LinearLayout(this);
        parent.addView(row);
        for (int i = 0; i < labels.length; i++) {
            final int key = keys[i];
            var button = new Button(this);
            button.setText(labels[i]);
            button.setAlpha(.72f);
            button.setOnTouchListener((view, event) -> {
                if (!ready || stopping || stateBusy) return true;
                if (event.getActionMasked() == MotionEvent.ACTION_DOWN) updateTouch(key, true);
                if (event.getActionMasked() == MotionEvent.ACTION_UP || event.getActionMasked() == MotionEvent.ACTION_CANCEL) updateTouch(key, false);
                return true;
            });
            row.addView(button);
        }
    }

    private void setTouchControls(boolean show) {
        leftControls.setVisibility(show ? View.VISIBLE : View.GONE);
        rightControls.setVisibility(show ? View.VISIBLE : View.GONE);
    }
}
