"""Rebuild the offline Windows game profiles from a xenia-manager/optimized-settings checkout."""
import argparse
import json
import re
import subprocess
import tomllib
from pathlib import Path


def sections(path, table):
    values = {key: value for key, value in table.items() if not isinstance(value, dict)}
    if values:
        yield "[" + ".".join(json.dumps(key) for key in path) + "]"
        for key, value in sorted(values.items()):
            yield f"{json.dumps(key)} = {json.dumps(value, ensure_ascii=False, allow_nan=False)}"
    for key, child in sorted(table.items()):
        if isinstance(child, dict):
            yield from sections([*path, key], child)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path)
    options = parser.parse_args()
    checkout = options.checkout
    revision = subprocess.check_output(
        ["git", "-C", str(checkout), "rev-parse", "HEAD"], text=True
    ).strip()
    index = json.loads((checkout / "data/settings.json").read_text("utf-8-sig"))
    titles = {row["id"].upper(): row["title"] for row in index}
    files = {path.stem.upper(): path for path in (checkout / "settings").glob("*.toml")}
    if len(titles) != len(index) or titles.keys() != files.keys():
        raise ValueError("The title index and settings files differ")
    database = {}
    lines = [f"# Source: https://github.com/xenia-manager/optimized-settings/tree/{revision}"]
    for ident, title in sorted(titles.items()):
        if not re.fullmatch(r"[0-9A-F]{8}", ident):
            raise ValueError(f"Invalid Xbox title ID {ident!r}")
        entry = tomllib.loads(files[ident].read_text("utf-8-sig"))
        database[ident] = entry
        lines.extend(["", "# " + " ".join(title.splitlines()), *sections([ident], entry)])
    result = "\n".join(lines) + "\n"
    if tomllib.loads(result) != database:
        raise ValueError("The generated database differs from its source")
    project = Path(__file__).resolve().parents[1]
    target = project / "dotnet/RetroHub.App/Platforms/Windows/XeniaProfiles/game-settings.toml"
    target.write_bytes(result.encode("utf-8"))
    print(f"Wrote {len(database)} Xbox 360 profiles to {target}")


if __name__ == "__main__":
    main()
