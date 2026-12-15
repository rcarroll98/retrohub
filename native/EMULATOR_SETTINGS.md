# Embedded emulator settings

RetroHub reads scalar configuration definitions from the linked cores. The Settings shortcut beside Discover edits device defaults. The in-game pause menu edits overrides for that game, with Standard settings and Advanced options separated. Changes apply on the next game launch; the existing internal-resolution shortcut also applies immediately.

The native schema includes source section/key, default, type, native choices/ranges where available, and a reason for controls that the embedded frontend owns. Renderer, audio, input and path controls that this host cannot change remain read-only. This is the configuration surface of the cores compiled into this build, not every standalone emulator frontend feature.

Overrides are stored in local SQLite MetadataState rows under `emulator-settings-v1-*`. Device defaults are merged with game overrides and compiled native defaults before every launch. An atomic `retrohub-settings.profile` file supplies a complete configuration, preventing one game's overrides from leaking into another. xemu additionally receives three TOML fragments consumed by the embedded bridge. These device-specific profiles are excluded from normal save archives and catalog sharing.

PS2 definitions come from `VMManager::SetDefaultSettings`; PPSSPP uses its real `ConfigSectionMeta` tables, including native serialization for choice values. Dolphin's scalar `Config::Info` declarations and arrays are enumerated by `tools/generate_dolphin_settings.py`. xemu's schema is generated from `config_spec.yml`; hakuX exposes the options accepted by `nc_option` and its presentation API. Unknown/structured/host-owned controls are not silently made editable.

## Automatic title settings

At launch PPSSPP reads `compat.ini` by disc ID. PCSX2 and ARMSX2 read `GameIndex.yaml` by disc serial. Dolphin reads its system and user GameSettings INIs by game ID and revision for both GameCube and Wii. SwanStation and Flycast select their compiled compatibility settings by disc serial or product ID. Their native compatibility controls still apply.

Cemu reads `gameProfiles/<title-id>.ini` first. RetroHub installs the upstream defaults in `gameProfiles/default` using lowercase title IDs so the same files work on Android. Local overrides and locally modified defaults survive an update. The defaults are excluded from game-save transfers. To refresh the bundle, run `python tools/import_cemu_profiles.py <cemu>/bin/gameProfiles/default dotnet/RetroHub.Sync/Data/cemu-game-profiles.zip`.

Windows Xenia matches the title ID in the game header against the bundled [Xenia Manager profiles](https://github.com/xenia-manager/optimized-settings). The settings apply before device initialization. An explicit launch option wins over a user's `xbox360/config/<TITLEID>.config.toml`, which wins over the bundled profile. A new game without an entry inherits the device settings. The Xenia log reports the number of recognized database and user settings for each launch. Use `tools/import_xenia_profiles.py` to refresh the shipped table from an upstream checkout.

Android Xendroid+ uses its native game quirks and the recommendations shipped in its own source revision. RetroHub applies a matching recommendation for that launch. Explicit title settings and host controls have priority. A recommendation that needs device information unavailable before launch is skipped. Original Xbox uses the settings stored for that game in RetroHub with xemu or hakuX. Neither integrated original Xbox core ships a comparable automatic settings catalogue.

Build the native runtimes using `build-pcsx2-windows.ps1`, `build-ppsspp-windows.ps1`, `build-dolphin-windows.ps1`, `build-main-windows.ps1` and `build-android.ps1`. The Windows bridge script expects the existing embedded xemu import library. Regenerate xemu definitions with `tools/generate_xemu_settings.py` (PyYAML required). Run the `EmulatorSettingsTests` tests, then verify navigation, restart application and gameplay on the target devices. A Mac build and runtime check require macOS.

Native fingerprints change when settings code is rebuilt. Such builds can be added to manual state-format attempts after reviewing their serialization changes; they do not receive automatic cross-device state compatibility approval.
