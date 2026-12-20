#!/usr/bin/env python3
"""Check tracked media against the public inventory, optionally comparing a separate private checkout."""
import argparse
import gzip
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
INVENTORY = "tools/assets/inventory.json"
AUDIO = "tools/assets/audio.py"
GRAPHICS = "tools/assets/graphics.json"
COMPOSER = "games/push-box/assets/music/generate_level_nes_vgz.py"
MEDIA = set("""
    .png .jpg .jpeg .bmp .gif .webp .avif .ico .svg .ase .aseprite .psd .xcf .tga
    .tmx .tsx .tmj .tsj .world .tiled-project .ldtk .ttf .otf .woff .woff2
    .vgm .vgz .wav .mid .midi .mp3 .ogg .flac .uge .mod .xm .it .s3m .fur .nsf .gbs
    .mp4 .mov .webm .zip .7z .gb .nes .sms .gg .bin .chr
""".split())
EXCLUDED = re.compile(r"mario|goomba|ninji|snow[-_ ]?bros|zelda|smb(?:[123]|[-_.])|^games/(?:emberwick|runner)(?:[-/]|$)", re.I)
# The private games also use these original map definitions. No artwork or audio is exempt.
SHARED_TILED = {
    "benchmarks/emberwick-regions/assets/maps/vault.tmj": "games/emberwick/assets/maps/vault.tmj",
    "benchmarks/emberwick-regions/assets/tilesets/world.tsj": "games/emberwick/assets/tilesets/world.tsj",
    "benchmarks/frost-arena/assets/maps/stage1.tsx": "games/snow-bros-jr/assets/tilesets/stage1.tsx",
    "benchmarks/runner-hud/assets/maps/stage1.tsx": "games/runner/assets/tilesets/stage1.tsx",
    "samples/shared/emberwick/assets/maps/lair.tmj": "games/emberwick/assets/maps/lair.tmj",
    "samples/shared/emberwick/assets/tilesets/world.tsj": "games/emberwick/assets/tilesets/world.tsj",
    "validation/fixtures/emberwick-v1/assets/tilesets/world.tsj": "games/emberwick/assets/tilesets/world.tsj",
}


def tracked(root):
    paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=root).decode().split("\0")
    return set(filter(None, paths))


def media(root, paths):
    for name in paths:
        path = root / name
        if path.suffix.lower() in MEDIA or name.lower().endswith(".immutable.json"):
            yield name
        elif path.is_file() and not path.is_symlink():
            with path.open("rb") as stream:
                if b"\0" in stream.read(8192):
                    yield name


def content(path):
    data = path.read_bytes()
    # Different gzip metadata and deflate settings can encode the same VGM log.
    return gzip.decompress(data) if data.startswith(b"\x1f\x8b") else data


def generated_audio(root):
    with tempfile.TemporaryDirectory() as directory:
        output = Path(directory)
        for source in (AUDIO, COMPOSER):
            script = output / source
            script.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(root / source, script)
            subprocess.run([sys.executable, source], cwd=output, check=True, stdout=subprocess.DEVNULL)
        return {p.relative_to(output).as_posix(): content(p) for p in output.rglob("*.vg[mz]")}


def inventory(groups, outputs, release):
    licenses = {}
    for group in groups:
        license_id = group.get("license")
        if not group.get("origin", "").strip() or license_id not in ("MIT", "WTFPL", "CC0-1.0", "NOASSERTION"):
            raise ValueError(f"{INVENTORY}: missing origin or unrecognized license in {group}")
        paths = outputs[group["outputs"]] if "outputs" in group else group["files"]
        for name in paths:
            if name in licenses:
                raise ValueError(f"{name}: duplicate inventory entry")
            licenses[name] = license_id
    pending = sorted(name for name, license_id in licenses.items() if license_id == "NOASSERTION")
    if pending:
        message = "Pending origin and license confirmation:\n" + "\n".join(pending)
        if release:
            raise ValueError(message)
        print(message, file=sys.stderr)
    return licenses


def check(root, private, release):
    paths = tracked(root)
    for name in sorted(paths):
        if EXCLUDED.search(name):
            raise ValueError(f"{name}: excluded name")
    for notice in ("LICENSE", "games/ship/LICENSE", "benchmarks/ship/LICENSE", "games/push-box/README.md",
                   "tools/vscode/retrosharp/LICENSE", "ASSETS.md", INVENTORY):
        if notice not in paths or not (root / notice).read_text().strip():
            raise ValueError(f"{notice}: required notice or inventory missing")
    audio = generated_audio(root)
    theme = audio.pop("games/push-box/assets/music/level.nes.vgz")
    graphics = json.loads((root / GRAPHICS).read_text())
    outputs = {GRAPHICS: [p for sheet in graphics for p in sheet["paths"]], AUDIO: audio}
    licenses = inventory(json.loads((root / INVENTORY).read_text()), outputs, release)
    assets = set(media(root, paths))
    if assets != licenses.keys():
        raise ValueError(f"{INVENTORY}: unrecorded {sorted(assets - licenses.keys())}, "
                         f"not tracked as media {sorted(licenses.keys() - assets)}")
    forbidden = {}
    if private:
        private_paths = tracked(private)
        if "games/manifest.json" not in private_paths or private.resolve() == root:
            raise ValueError("Expected a separate private games checkout")
        for name in media(private, private_paths):
            forbidden.setdefault(content(private / name), set()).add(name)
        forbidden.pop(theme, None)  # The private overlay carries the original CC0 score too.
    for name in sorted(assets):
        path = root / name
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"{name}: expected a regular file")
        data = content(path)
        if name in audio and data != audio[name]:
            raise ValueError(f"{name}: regenerate with {AUDIO}")
        if licenses[name] == "CC0-1.0" and data != theme:
            raise ValueError(f"{name}: expected Crate Circuit from {COMPOSER}")
        if data in forbidden and forbidden[data] != {SHARED_TILED.get(name)}:
            raise ValueError(f"{name}: matches private media")
    print(f"Checked {len(assets)} tracked media files.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--private-dir", type=Path, help="compare against tracked media in this private checkout")
    parser.add_argument("--release", action="store_true", help="reject pending provenance")
    args = parser.parse_args()
    try:
        check(ROOT, args.private_dir, args.release)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
