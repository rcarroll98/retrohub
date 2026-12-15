# Third-party code and assets

RetroHub integrates upstream projects. It does not claim authorship of their
emulation cores or grant a different license for their code. Native source
revisions and integration patches are recorded in `native/patches/sources.json`.
Top-level upstream notices are preserved under `native/patches/licenses/`.

- ARMSX2: https://github.com/ARMSX2/ARMSX2 — see `COPYING.GPLv3`.
- Dolphin: https://github.com/dolphin-emu/dolphin — see `COPYING` and individual files.
- PPSSPP: https://github.com/hrydgard/ppsspp — see `LICENSE.TXT` and dependencies.
- hakuX: https://github.com/rfandango/hakuX — see `LICENSE` and `COPYING`.
- xemu: https://github.com/xemu-project/xemu — see `LICENSE`, `COPYING`, and `COPYING.LIB`.
- The Wii U default configuration files come from [Cemu’s game profiles](https://github.com/WizzardSK/cemu-libretro/tree/290dd22993e5c0fac82346c05b8a8392aacac960/bin/gameProfiles/default). See [Cemu’s license](native/patches/licenses/cemu-LICENSE.txt).
- The Xbox 360 title settings come from [Xenia Manager’s optimized settings](https://github.com/xenia-manager/optimized-settings/tree/97376120cce09e58635bc4ddca8afd1baa70921f/settings). Android builds stage [Xendroid+ recommendations](https://github.com/phforner0/Xendroid-Plus/blob/55120644dc243ca9f84b6f54d0810648134831c4/app/src/main/assets/settings-profiles/recommended.json) from the same checkout as their core.
- Tailcat: https://github.com/tailscale/tailcat — notice in `native/tailcat/LICENSE-tailcat.txt`.
- Three.js: `dotnet/RetroHub.App/Resources/Raw/recent-media/LICENSE-three.txt`.
- SkiaSharp: `dotnet/RetroHub.App/Resources/Raw/recent-media/LICENSE-SkiaSharp.txt`.
- Arimo: `dotnet/RetroHub.App/Resources/Raw/recent-media/LICENSE-Arimo.txt`.
- Console logo sources: `native/assets/console-logos/SOURCES.json`.
- Wikipedia descriptions: source article URLs and attribution are retained by the
  metadata pipeline. The imported database is not bundled in this source snapshot.

NuGet dependencies are declared in the project files. Go dependencies and pinned
versions are in `native/tailcat/go.mod` and `go.sum`. Python import dependencies
are in `tools/zim-games/requirements.txt`. Their licenses remain applicable.

Game covers and console marks shown in interface screenshots belong to their
respective owners. Screenshots document the software interface; the repository
does not include game files, console firmware, or a redistributable cover database.

No blanket license for independently authored RetroHub code has been selected in
this source snapshot. Public source visibility is not itself an open-source
license. Before distributing combined emulator binaries, preserve and review the
notices and source requirements of the specific linked components.
