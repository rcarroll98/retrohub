# RetroLink

[View on Riley Carroll's portfolio](https://rcarroll98.github.io/#retrolink)

A controller-driven game library combining native emulation, paired-device save
synchronization, and offline game discovery. Built with C#/.NET MAUI, C/C++, Go,
SQLite, and Three.js.

## Engineering work

- Integrated existing emulator cores behind a common native interface, including
  platform-specific display, audio, input, settings, and lifecycle handling.
- Built paired-device transfers for games, artwork, metadata, and saves, with
  save compatibility checked by game and emulator build.
- Separated durable local saving from background network synchronization so
  unreachable peers do not keep save/load controls busy.
- Created a Wikipedia import pipeline and optional local-model collection process
  with source quotations, separate evidence review, and persistent progress.
- Developed controller focus restoration and animated 3D cover flow shared across
  Windows and Android interfaces.

## Current scope

RetroLink runs on Windows, Android, macOS, and Steam Deck. Windows and Android
builds have been used on a PC, RG Slide handheld, and Samsung tablet. The project
owner has confirmed operation on Mac and Steam Deck as well. Mac uses Mac
Catalyst; the Steam Deck Linux version is maintained separately from this MAUI
checkout. Emulator compatibility and cross-device state support vary by game
and core build.

RetroLink uses upstream emulators. The project's work is their integration, the
library interface, metadata processing, and device synchronization. No games,
firmware, personal save databases, or device identities are included in source.
