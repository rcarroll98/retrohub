"""Check that an APK contains real ARM64 emulator cores and required assets."""
import argparse
import struct
import zipfile
import subprocess
import tempfile
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("apk")
parser.add_argument("--readelf")
args = parser.parse_args()
with zipfile.ZipFile(args.apk) as apk:
    managed = [n for n in apk.namelist() if n.startswith("assemblies/") or
               (n.startswith("lib/") and ("libassemblies." in n or "/lib_" in n))]
    assert managed, "APK is missing managed assemblies (Fast Deployment APK cannot be sideloaded)"
    print(f"Managed application payload: {len(managed)} entries")
    for name in ("libretrohub_emu.so", "libdolphin_runtime.so", "libhakux_runtime.so", "libppsspp_runtime.so", "libc++_shared.so"):
        payload = apk.read("lib/arm64-v8a/" + name)
        assert payload[:4] == b"\x7fELF" and payload[4] == 2, f"Not ELF64: {name}"
        assert struct.unpack_from("<H", payload, 18)[0] == 183, f"Not AArch64: {name}"
        assert len(payload) > 100_000, f"Stub or truncated library: {name}"
        print(f"{name}: ARM64, {len(payload):,} bytes")
        if args.readelf and name != "libc++_shared.so":
            with tempfile.TemporaryDirectory() as temporary:
                binary = Path(temporary) / name
                binary.write_bytes(payload)
                symbols = subprocess.check_output([args.readelf, "--dyn-syms", "--wide", str(binary)], text=True)
            required = {"libretrohub_emu.so": ("rh_emu_create", "rh_emu_start", "rh_ps2_state", "rh_ps2_pad_set", "rh_ps2_resolution", "rh_ps2_settings_json"),
                        "libdolphin_runtime.so": ("rh_dolphin_core_start", "rh_dolphin_state", "rh_dolphin_pad_set", "rh_dolphin_resize", "rh_dolphin_resolution", "rh_dolphin_settings_json"),
                        "libhakux_runtime.so": ("rh_hakux_start", "rh_hakux_stop", "rh_hakux_surface", "rh_xbox_pad_set", "rh_hakux_settings_json"),
                        "libppsspp_runtime.so": ("rh_ppsspp_core_start", "rh_ppsspp_core_stop", "rh_ppsspp_pad_set", "rh_ppsspp_state", "rh_ppsspp_set_jni_env", "rh_ppsspp_resolution", "rh_ppsspp_settings_json", "rh_ppsspp_host_active")}[name]
            for symbol in required:
                assert any(line.split()[-1:] == [symbol] and " UND " not in line for line in symbols.splitlines()), f"Missing exported API: {symbol}"
            print("  Native exports verified: " + ", ".join(required))
    names = apk.namelist()
    for prefix in ("assets/native-resources/ps2/", "assets/native-resources/dolphin/", "assets/native-resources/ppsspp/"):
        assets = [n for n in names if n.startswith(prefix) and not n.endswith("/")]
        assert assets, f"Missing emulator assets: {prefix}"
        print(f"{prefix}: {len(assets)} files")
print("APK contains ARM64 emulator libraries and resources; device execution still needs validation.")
