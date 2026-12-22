# Pair once and manage devices

All devices need an updated RetroLink build. Pair with any existing member using
the Wi-Fi code or internet QR/link. The normal sync loop exchanges trusted
device introductions. Other online members appear in Peers automatically and
can sync directly; offline members are introduced when they return. Introductions
include saved Tailcat routes, so no separate code is needed for each device.
Connectivity and internet-sync settings still determine whether a device is
reachable. Older builds continue direct sync but cannot introduce other devices.

Open Peers and select a named device's **Device details** button to see its
connection state, route, device ID and last successful sync. **Sync now** runs
the existing synchronization. **Unpair from all devices** asks for confirmation,
records a persistent group removal and notifies reachable members. Offline
members learn the removal at their next exchange with a surviving member.
Revocation cannot reach devices that remain disconnected from all survivors.
Already downloaded games, BIOS files and saves are preserved.

A removal takes precedence over older introductions. Only a new explicit pairing
with a current group member creates a later admission that can reconnect the
removed device. Manual pairing therefore remains the approval boundary for
joining or rejoining a group; a network-discovery result alone grants no access.

Each installation keeps a persistent P-256 private identity key in its existing
credential storage. Pairing pins public identities. Previously paired updated
builds authenticate a one-time public-key upgrade through their old pairing
credential, without requiring another code. Once pinned, requests require an
ECDSA signature; a legacy shared credential alone is insufficient. Introduced
devices receive public keys, not private keys or other devices' legacy secrets.
Device rosters use per-recipient ECDH/AES-GCM encryption and never enter the
game/save manifest. Names and public keys are stored in the catalog; private
keys remain in device credential storage. macOS shares this implementation but
still needs build and runtime verification on a Mac.

Membership records use persistent logical revisions with deterministic conflict
ordering. Removal records survive restarts and stale roster exchanges. Existing
pairing-version guards also prevent old sync completions from recreating deleted
peer rows. A removed device's local access is denied immediately; other members
deny it once they receive the removal.

Tests cover three-device introductions and direct save sync, removal and explicit
rejoin, offline removal delivery, stale-record rejection, legacy identity upgrade,
impersonation using an old shared secret, recipient-bound roster encryption,
simultaneous sync, and Tailcat route introductions/removals.

The isolated `native/tests/AndroidGroupSmoke` APK has also passed on the RG Slide:
three temporary Android nodes paired, introduced each other, synced a synthetic
save directly, and propagated group removal. It uses a separate application ID
and private storage, never the user's RetroLink catalog. The test APK was removed
after verification. Windows and Android builds pass; Mac runtime remains untested.
