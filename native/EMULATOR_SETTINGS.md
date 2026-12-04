# Embedded emulator settings

RetroHub reads scalar configuration definitions from the linked cores. The Settings shortcut beside Discover edits device defaults. The in-game pause menu edits overrides for that game, with Standard settings and Advanced options separated. Changes apply on the next game launch; the existing internal-resolution shortcut also applies immediately.

The native schema includes source section/key, default, type, native choices/ranges where available, and a reason for controls that the embedded frontend owns. Renderer, audio, input and path controls that this host cannot change remain read-only. This is the configuration surface of the cores compiled into this build, not every standalone emulator frontend feature.

Overrides are stored in local SQLite MetadataState rows under `emulator-settings-v1-*`. Device defaults are merged with game overrides and compiled native defaults before every launch. An atomic `retrohub-settings.profile` file supplies a complete configuration, preventing one game's overrides from leaking into another. xemu additionally receives three TOML fragments consumed by the embedded bridge. These device-specific profiles are excluded from normal save archives and catalog sharing.

PS2 definitions come from `VMManager::SetDefaultSettings`; PPSSPP uses its real `ConfigSectionMeta` tables, including native serialization for choice values. Dolphin's scalar `Config::Info` declarations and arrays are enumerated by `tools/generate_dolphin_settings.py`. xemu's schema is generated from `config_spec.yml`; hakuX exposes the options accepted by `nc_option` and its presentation API. Unknown/structured/host-owned controls are not silently made editable.

Build the native runtimes using `build-pcsx2-windows.ps1`, `build-ppsspp-windows.ps1`, `build-dolphin-windows.ps1`, `build-main-windows.ps1` and `build-android.ps1`. The Windows bridge script expects the existing embedded xemu import library. Regenerate xemu definitions with `tools/generate_xemu_settings.py` (PyYAML required). Run the `EmulatorSettingsTests` tests, then verify navigation, restart application and gameplay on the target devices. A Mac build and runtime check require macOS.

Native fingerprints change when settings code is rebuilt. Such builds can be added to manual state-format attempts after reviewing their serialization changes; they do not receive automatic cross-device state compatibility approval.
