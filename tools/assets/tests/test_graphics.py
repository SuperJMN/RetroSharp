import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import zlib


ROOT = Path(__file__).resolve().parents[3]
ASSETS = Path("tools/assets")


def image(path):
    data = path.read_bytes()
    if path.suffix == ".aseprite":
        return data
    # The generator writes one IDAT chunk. Compression can vary between zlib versions.
    return data[:33], zlib.decompress(data[41:-16])


class GraphicsGenerationTests(unittest.TestCase):
    def test_clean_generation_reproduces_the_shipped_sheets(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory)
            (output / ASSETS).mkdir(parents=True)
            for name in ("graphics.py", "graphics.json", "characters.json"):
                shutil.copyfile(ROOT / ASSETS / name, output / ASSETS / name)

            subprocess.run([sys.executable, ASSETS / "graphics.py"], cwd=output, check=True)

            profiles = json.loads((ROOT / ASSETS / "graphics.json").read_text())
            paths = [path for sheet in profiles for path in sheet["paths"]]
            self.assertEqual(len(paths), len(set(paths)))
            self.assertCountEqual(paths, [p.relative_to(output).as_posix() for kind in ("*.png", "*.aseprite")
                                          for p in output.rglob(kind)])
            for relative in paths:
                with self.subTest(path=relative):
                    self.assertTrue(image(output / relative) == image(ROOT / relative),
                                    f"{relative} needs regeneration")
