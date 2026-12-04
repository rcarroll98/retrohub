"""Fetch pinned upstream sources without changing an existing native checkout."""
import argparse
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[2]
PATCHES = ROOT / "native" / "patches"


def git(directory, *args):
    subprocess.run(["git", "-C", str(directory), *args], check=True)


def apply_node(root, node, check_only=False):
    directory = root / node["path"] if node["path"] else root
    actual = subprocess.check_output(
        ["git", "-C", str(directory), "rev-parse", "HEAD"], text=True
    ).strip()
    if actual != node["commit"]:
        if check_only:
            raise RuntimeError(f"Unexpected upstream revision: {directory}")
        git(directory, "checkout", "--detach", node["commit"])
    if "patch" in node:
        patch = PATCHES / node["patch"]
        if check_only:
            # The current source should already contain the exported changes.
            git(directory, "apply", "--reverse", "--check", str(patch))
        else:
            git(directory, "apply", "--check", str(patch))
            git(directory, "apply", str(patch))
    for child in node.get("submodules", []):
        # Child paths in the manifest are relative to the top-level core.
        apply_node(root, child, check_only)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--destination", type=Path, default=ROOT / "retro" / "third_party")
    parser.add_argument("--check", action="store_true", help="Verify patches against existing modified sources; do not fetch or edit.")
    args = parser.parse_args()
    sources = json.loads((PATCHES / "sources.json").read_text())
    if not args.check:
        existing = [args.destination / s["name"] for s in sources if (args.destination / s["name"]).exists()]
        if existing:
            parser.error("Refusing to overwrite existing source directories: " + ", ".join(map(str, existing)))
        args.destination.mkdir(parents=True, exist_ok=True)
    for source in sources:
        directory = args.destination / source["name"]
        if not args.check:
            subprocess.run(["git", "clone", "--no-checkout", source["url"], str(directory)], check=True)
            git(directory, "checkout", "--detach", source["commit"])
            git(directory, "submodule", "update", "--init", "--recursive")
        apply_node(directory, source, args.check)
        print(f"{source['name']}: {'verified' if args.check else 'prepared'}", flush=True)


if __name__ == "__main__":
    main()
