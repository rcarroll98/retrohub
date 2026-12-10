# Windows installer and background sync

Run `dist/RetroHub-Setup-x64.exe`. The installer installs RetroHub for the current
user under `%LOCALAPPDATA%\Programs\RetroHub`. It includes the .NET and Windows
App SDK runtimes, native emulator libraries and resources, plus Microsoft's signed
Visual C++ runtime installer for systems that need it.

Leave **Start RetroHub in the background when I sign in** selected to enable
startup sync. The installer creates a current-user Windows startup entry pointing
to the installed executable with `--background`. It starts when that user signs
in. You can change this later through the tray menu or Windows Startup Apps.

Closing the main window leaves RetroHub in the notification area and keeps its
paired-device save sync running. Open the Start menu shortcut or click the tray
icon to restore the same process. Right-click the tray icon for **Open RetroHub**,
**Sync now**, **Start with Windows**, and **Exit RetroHub**. Exit stops serving and
shuts the process down. A second launch never starts a second sync process in the
same Windows user session.

If a game is running when the window is closed, RetroHub stops it using the
existing Stop action before hiding. This exports normal in-game save files; it
does not create an emulator save state automatically. Controller polling pauses
while the window is hidden.

Pair devices through the existing Peers screen. Background mode uses the same
catalog, saves, device credentials, and internet-sync preference as the normal
app. Paired devices must be reachable to exchange saves. See `INTERNET_SYNC.md`.

Uninstall removes the program and its startup entry while preserving the user's
catalog, saves, pairing credentials, and ROMs. Exit RetroHub from its tray menu
before upgrading or uninstalling; Setup checks its running-instance mutex.

RetroHub opens the main window in fullscreen. In the Library, press the
controller's **View (Select)** and **Menu** buttons together to return to a
window and reveal its Close button. Press them together again to go fullscreen.

## Rebuild

Install Inno Setup 7 and obtain Microsoft's signed x64 Visual C++ redistributable:

```powershell
installer/windows/build.ps1 -Compiler 'C:/path/to/ISCC.exe' -VCRedist 'C:/path/to/vc_redist.x64.exe'
```

The script publishes Windows x64 Release as self-contained, verifies the runtime
and native payload, checks the Microsoft redistributable's digital signature,
then builds the installer under `dist/`. The compiler and runtime used in this
workspace are under `native/build/installer-tools`.

For diagnostics, `RetroHub.App.exe --background` starts hidden; a normal launch
opens the existing instance. `RetroHub.App.exe --exit` asks the current-user
instance to shut down through an authenticated local named pipe. The pipe accepts
only open/background/exit commands, not paths or arbitrary instructions.
