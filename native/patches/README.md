# Native source snapshots

`sources.json` records the upstream Git URLs and commits used by this checkout.
The patches preserve local integration changes, including modified submodules.
Upstream projects and their dependencies retain their own license terms.
Copies of the top-level upstream notices are under `licenses/`.

The source repository deliberately excludes full emulator checkouts and compiled
libraries. To reconstruct the sources into a new dependency workspace:

```sh
python native/tools/fetch-emulator-sources.py
```

The default destination, `retro/third_party`, matches the current build scripts.
The helper refuses to overwrite any existing core directory. For a separate
checkout, use `--destination /path/to/empty/dependency-directory` and adjust
the build paths. Fetching needs Git, Python, network access, and substantial space.

To verify that the saved patches match an existing modified checkout without
fetching or changing it:

```sh
python native/tools/fetch-emulator-sources.py --check
```

Filesystem-only executable-bit changes and missing symlinks caused by the local
Windows export are omitted. Actual source changes and two new ARMSX2 helper files
are preserved. Building the reconstructed native dependencies on a fresh machine
has not yet been verified; follow each upstream project's prerequisite guidance.
