# Internet save sync with Tailcat

RetroLink keeps its existing signed peer protocol, content-hash verification,
resumable transfers, save history, conflict handling, and emulator compatibility
rules. Tailcat supplies the encrypted internet connection without a Tailscale
account or a separate VPN installation. ROMs are not automatically downloaded.

## Pair devices

### Handhelds without cameras: nearby Wi-Fi pairing

1. Connect both devices to the same local Wi-Fi network.
2. On the PC or Mac open **Peers → Show Wi-Fi pairing code**.
3. On the handheld choose **Find nearby devices**, select the named device,
   enter its six-digit code, then choose **Pair selected device**.
4. Accept the request on the device showing the code. A code expires after two
   minutes, works for one approval, and allows at most five authentication attempts.

When both devices have internet sync ready, this exchange also stores their
Tailcat addresses, so subsequent sync can work across networks without entering
the code again. If internet is unavailable, local Wi-Fi pairing and save sync
remain available. Pair again with internet sync ready to enable remote access.

Nearby discovery uses one-hop IPv4 UDP multicast/broadcast on port 8742 and
advertises only while the user is showing a Wi-Fi code. It sends device ID, name,
pairing port, and a scan nonce, never a code, sync credential or Tailcat secret.
The discovered IP comes from the UDP sender, not an advertised hostname.
Secure pairing uses TCP port 8743, SRP-6a (3072-bit group, SHA-256) from the pinned
`srp` package, mutual proofs, and AES-GCM for the credential exchange. Numeric
codes cannot use the legacy plaintext pairing endpoint. Normal peer API port
8740 also listens on LAN interfaces; its signed-request authorization is retained.

Android acquires a Wi-Fi multicast lock while serving, and releases it on sleep.
The Mac app declares its local network usage description; allow Local Network
access if macOS asks. Guest Wi-Fi/client isolation or a host firewall may block
discovery; use a network that allows devices to communicate.

### QR or pairing link

1. Open **Peers → Show internet pairing QR** on the first device. Keep the page open.
2. On Android choose **Scan pairing QR with camera** and photograph the whole code.
   Any supported device can instead use **Import pairing QR image**. A received
   `retrohub://pair/v1#…` link can also be pasted into the pairing link field.
3. Choose **Accept pair request** on the device displaying the QR.
4. Pairing expires after two minutes or one approval. Once paired, saves sync
   using the existing periodic sync and game save actions while both apps are open.
   Pair each additional device the same way. Choose **Revoke** to remove trust.

Keys and remote Tailcat addresses are stored with device credentials, never in
the peer address column or diagnostic output. A QR contains a secret tunnel address
and a short-lived pairing code; treat it as private. It does not contain the
long-lived RetroLink sync credential. Images imported for scanning are decoded
locally, without uploading them. The app only exports its sync port through Tailcat.

Internet sync must be reachable on both devices. Android closes serving when the
app sleeps and reconnects on return; this does not provide unattended background
cloud storage. No save state is created automatically on exit. Transport cannot
make incompatible emulator save states portable. Xbox uses normal game saves.

Pairing and current connectivity are shown separately: a temporarily offline
paired device stays paired. Sync results update status only if the pairing
version and endpoint are still current; a delayed result cannot resurrect a
revoked device or overwrite a newer pairing. Known Tailcat addresses kept with
device credentials can recover stale LAN routes without pairing again. Incoming
route recovery requires a signed request and a previously remembered Tailcat
address; arbitrary remote addresses are never accepted as a repair.

## Build

The Go module pins Tailcat commit `e00cdde6ff787f801361ff85ed085775c775d4c5`;
`go.sum` checks downloaded modules. Install Go 1.27.2 or newer. Tailcat's hosted
DERP service bootstraps connections and relays them if direct traversal fails;
hosted relays are rate limited. See https://github.com/tailscale/tailcat.

Windows x64, with a working MinGW gcc on PATH:

```powershell
native/tailcat/build.ps1 -Target windows
dotnet build dotnet/RetroHub.App/RetroHub.App.csproj -f net10.0-windows10.0.19041.0 -p:OutputPath=bin/InternetSync/
```

Android ARM64, with the Android NDK:

```powershell
native/tailcat/build.ps1 -Target android -Ndk C:/path/to/android-ndk
```

Then build the existing Android project normally. The library goes into its
`Platforms/Android/libs/arm64-v8a` folder and is included in the signed APK.

On the target Mac (Xcode command-line tools and Go installed):

```sh
sh native/tailcat/build-mac.sh
# Build the existing Mac emulator libraries as usual, then:
cd dotnet
dotnet build RetroHub.App/RetroHub.App.csproj -t:Run -f net10.0-maccatalyst
```

The Mac project bundles `native/build/tailcat/libretrohub_tailcat.dylib` as a
dynamic native reference. This must be compiled and tested on the Mac; Windows
cannot validate Catalyst signing, keychain entitlements, or its runtime loading.

## Verification

Managed tests cover invite validation/expiry, explicit approval, two-way save
transfer using the transport interface, and revocation. Run the full managed suite
with native emulator/SDL tests excluded when those host binaries are unavailable:

Nearby pairing additionally tests real UDP discovery, SRP mutual authentication,
incorrect/expired/replayed codes, attempt limits, encrypted-payload tampering,
offline two-way saves, and Tailcat endpoint exchange. The connected Android phone
was discovered from Windows over Wi-Fi and paired using six digits and on-phone
approval. That test used a temporary identity with its file-sync API closed; the
temporary pairing was revoked afterward. Mac runtime testing is still required.

```sh
dotnet test dotnet/RetroHub.Sync.Tests/RetroHub.Sync.Tests.csproj --filter 'FullyQualifiedName!~EmulatorNativeTests&FullyQualifiedName!~HostProofTests'
```

The isolated native smoke runner uses actual Tailcat libraries, synthetic saves,
and temporary catalogs. Set `TS_DEBUG_ALWAYS_USE_DERP=true` to force relay-only
transport, exercising bidirectional callbacks, hash verification and reconnection
with a persisted identity. It never touches the user's catalog or game saves.

The Windows/Android verification also includes the actual connected ARM64 phone:
`native/tests/tailcat_android_smoke.c` loads the same Android shared library in
an isolated shell process, connects through a forced DERP relay, and checks a
fixed response from the Windows smoke runner's `--serve-phone` mode. Neither
side reads or serves real game files. The temporary test identity is discarded.

```powershell
$env:TS_DEBUG_ALWAYS_USE_DERP = 'true'
dotnet run --project native/tests/TailcatSmoke/TailcatSmoke.csproj -- native/build/tailcat
```
