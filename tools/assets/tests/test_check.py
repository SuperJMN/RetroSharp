import gzip
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[3]
CHECK = "tools/assets/check.py"


def write(root, name, data):
    path = root / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def checkout(root):
    subprocess.run(["git", "init", "-q", "-b", "master"], cwd=root, check=True)
    subprocess.run(["git", "add", "."], cwd=root, check=True)


class MediaInventoryTests(unittest.TestCase):
    def test_public_inventory_covers_tracked_assets_and_reproduces_the_shipped_register_streams(self):
        subprocess.run([sys.executable, CHECK], cwd=ROOT, check=True)

    def audit(self, *, name="sample.vgm", files=("sample.vgm",), origin="Pulse", license_id="MIT",
              release=False, private=None, data=b"Vgm sample"):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        for notice in ("LICENSE", "games/ship/LICENSE", "benchmarks/ship/LICENSE", "games/push-box/README.md",
                       "tools/vscode/retrosharp/LICENSE", "ASSETS.md"):
            write(root, notice, b"notice")
        write(root, "tools/assets/audio.py", b"")
        write(root, "tools/assets/graphics.json", b"[]")
        write(root, "games/push-box/assets/music/generate_level_nes_vgz.py",
              b"from pathlib import Path\nPath(__file__).with_name('level.nes.vgz').write_bytes(b'theme')")
        group = {"origin": origin, "license": license_id, "files": files}
        write(root, "tools/assets/inventory.json", json.dumps([group]).encode())
        shutil.copyfile(ROOT / CHECK, root / CHECK)
        write(root, name, data)
        checkout(root)
        args = [sys.executable, CHECK]
        if release:
            args.append("--release")
        if private:
            separate = Path(self.enterContext(tempfile.TemporaryDirectory()))
            write(separate, "games/manifest.json", b"{}")
            write(separate, *private)
            checkout(separate)
            args.extend(["--private-dir", separate])
        return subprocess.run(args, cwd=root, text=True, capture_output=True)

    def test_missing_entry_or_attribution_fails(self):
        self.assertIn("unrecorded", self.audit(files=[]).stderr)
        self.assertIn("missing origin", self.audit(origin="").stderr)
        self.assertIn("unrecognized license", self.audit(license_id="").stderr)

    def test_excluded_name_fails_even_with_a_record(self):
        result = self.audit(name="games/runner/theme.vgm", files=["games/runner/theme.vgm"])
        self.assertNotEqual(0, result.returncode)
        self.assertIn("excluded name", result.stderr)

    def test_renamed_and_uncompressed_private_media_fails(self):
        result = self.audit(private=("overlays/music/other.vgz", gzip.compress(b"Vgm sample")))
        self.assertNotEqual(0, result.returncode)
        self.assertIn("sample.vgm: matches private media", result.stderr)

    def test_private_audio_cannot_replace_a_shared_tileset(self):
        tileset = "samples/shared/emberwick/assets/tilesets/world.tsj"
        result = self.audit(name=tileset, files=[tileset],
                            private=("overlays/music/other.vgz", gzip.compress(b"Vgm sample")))
        self.assertNotEqual(0, result.returncode)
        self.assertIn(f"{tileset}: matches private media", result.stderr)

    def test_original_tiled_definition_can_be_shared(self):
        tileset = "samples/shared/emberwick/assets/tilesets/world.tsj"
        definition = b'{"type":"tileset","name":"world"}'
        result = self.audit(name=tileset, files=[tileset], data=definition,
                            private=("games/emberwick/assets/tilesets/world.tsj", definition))
        self.assertEqual(0, result.returncode, result.stderr)

    def test_pending_origin_is_visible_locally_and_blocks_a_release(self):
        development = self.audit(license_id="NOASSERTION")
        release = self.audit(license_id="NOASSERTION", release=True)
        self.assertEqual(0, development.returncode)
        self.assertIn("sample.vgm", development.stderr)
        self.assertNotEqual(0, release.returncode)
        self.assertIn("sample.vgm", release.stderr)
