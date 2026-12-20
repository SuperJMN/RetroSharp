#!/usr/bin/env python3
"""Build the versioned Kinematics source-only NuGet archive (no compiler plugin)."""
import argparse
import json
from pathlib import Path
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("output", type=Path)
args = parser.parse_args()
library = Path(__file__).resolve().parents[2] / "sdk/RetroSharp.Kinematics"
version = (library / "VERSION").read_text().strip()
args.output.mkdir(parents=True, exist_ok=True)
archive = args.output / f"RetroSharp.Kinematics.{version}.nupkg"
with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as package:
    package.writestr("RetroSharp.Kinematics.nuspec", f"""<?xml version="1.0"?>
<package><metadata><id>RetroSharp.Kinematics</id><version>{version}</version>
<authors>RetroSharp</authors><description>Editable portable fixed-body kinematic source controller.</description>
</metadata></package>""")
    package.writestr("retrosharp-package.json", json.dumps({
        "schemaVersion": 1, "packageId": "RetroSharp.Kinematics", "version": version,
        "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json"}))
    for source in [library / "retrosharp-library.json", *sorted((library / "src").glob("*.rcs"))]:
        package.write(source, "retrosharp/" + source.relative_to(library).as_posix())
print(archive)
