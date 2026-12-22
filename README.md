# RetroLink

A controller-first game library with native emulator integrations, peer-to-peer
save synchronization, and an offline game-discovery catalog.

[Portfolio](https://rcarroll98.github.io/#retrolink)

[BuyMeACoffee](https://buymeacoffee.com/rcarroll98)

![RetroLink on Windows with Forza Horizon 2 selected in Recent beneath the GameCube, PlayStation and PlayStation 2 logos](docs/images/retrohub-library-windows.jpg)

*RetroLink 1.0.40 on Windows. [How the controller library changed](https://rcarroll98.github.io/retrolink/controller-first-library.html).*

The screenshot shows the current development build. This public source snapshot and earlier preview installers still use the original RetroHub name.

## Features

- Browse recent games or switch to a console library with a controller.
- Native emulator integrations for GameCube, PSP, PlayStation 2, original Xbox, and Wii U.
  Core availability depends on platform and processor.
- QR pairing, local Wi-Fi discovery, and camera-free pairing codes.
- Paired-device transfers for games, supported saves, catalog metadata, and artwork.
- Offline Wikipedia import and optional local-model collections with source evidence.
- Emulator settings with separate advanced controls.
- [Automatic per-game settings](native/EMULATOR_SETTINGS.md#automatic-title-settings) for supported cores, with local overrides.

RetroLink runs on Windows, Android, macOS, and Steam Deck. Windows and Android
builds have been used on a PC, RG Slide, and Samsung tablet; the project owner
has also confirmed Mac and Steam Deck operation. This personal project is under
active development. Mac uses Mac Catalyst; the separately maintained Linux
version used on Steam Deck is not included in this MAUI checkout.

## Architecture

`dotnet/RetroHub.App` is the .NET 10 MAUI frontend. `dotnet/RetroHub.Sync` contains
the SQLite catalog, pairing, transfers, save handling, and metadata logic.
`native/` contains the C/C++ integrations, C ABI, and Go/Tailcat bridge. The
cover-flow view uses Three.js inside the platform WebView.

The emulator cores are upstream projects, not emulators written by RetroLink.
Pinned versions and integration patches are in [native/patches](native/patches/README.md).
See [the build guide](docs/BUILDING.md) and [portfolio overview](docs/PORTFOLIO.md).

Start + Select opens the in-game menu. Save state remains an explicit menu action.
Local saving finishes independently of background device synchronization.

Save-state transfers require compatible game and core builds. Xbox uses normal
in-game saves between hakuX on Android and xemu on desktop; their emulator
snapshots are not interchangeable. See [save compatibility](STATE_SYNC.md).

## Documentation

Internet save sync uses Tailcat with two-minute QR pairing and explicit approval.
See [Internet sync setup, platform builds, and tests](INTERNET_SYNC.md).

For the Windows installer, startup sync and notification-area controls, see
[Windows installation and background mode](WINDOWS_INSTALLER.md).

[Automatic PS2 and Xbox BIOS sync](BIOS_SYNC.md).

[Pair once, device details, and group-wide unpairing](DEVICE_GROUPS.md).

[Free game descriptions, optional Windows local artwork, and selection glow](LOCAL_ARTWORK.md).

[Slow global discovery catalog, local LLM tags, series and sourced interest data](METADATA_CATALOG.md).

Controller navigation: LT/L2 selects the previous main section and RT/R2 selects
the next, cycling Library → Consoles → Peers. Release before pressing again;
holding a trigger does not repeat. These shortcuts apply only to those three
screens, outside dialogs; games retain their normal trigger input.

## Mac Catalyst

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
cd dotnet
dotnet build RetroHub.App/RetroHub.App.csproj -t:Run -f net10.0-maccatalyst
```

## Android

Android builds with the `maui-android` workload. `RetroHub.App` adds `net10.0-android` when that workload is installed. Mac Catalyst builds without it.

## Tests

```bash
cd dotnet
dotnet test RetroHub.Sync.Tests/RetroHub.Sync.Tests.csproj --nologo --filter "FullyQualifiedName!~EmulatorNativeTests&FullyQualifiedName!~HostProofTests"
```

## Host proof

The full suite also includes legacy native/SDL host checks which currently assume
a macOS-style `cc` toolchain. Use the filter above for shared logic on Windows;
native host verification needs its platform prerequisites.

The Host proof page starts `runtime/host/retrohub-host`. That directory is the SDL host and its Makefile. From `runtime/host`, `make` builds the binary when `sdl2-config` is on `PATH`.

## Source and assets

Native libraries must be built separately for gameplay. A frontend build alone
does not produce a fully linked emulator bundle.

This repository excludes ROMs, BIOS dumps, virtual console disks, saves, paired
device credentials, local databases, SDKs, and compiled app/emulator binaries.
Supply your own games and firmware where an emulator requires them.

See [third-party notices](THIRD_PARTY_NOTICES.md). Game artwork and console marks
in screenshots belong to their respective owners. No blanket license for original
RetroLink code has been selected in this snapshot; upstream code and integration
patches retain their applicable upstream licenses.
