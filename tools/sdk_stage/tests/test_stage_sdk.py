import tempfile
import unittest
from pathlib import Path
import subprocess
from unittest.mock import patch
from zipfile import ZipFile
import xml.etree.ElementTree as ET

import yaml

from tools.sdk_stage import stage_sdk


class StagingInventoryTests(unittest.TestCase):
    def compiler_payload(self):
        root = "tools/net10.0/any/"
        return {root + name for name in (
            "DotnetToolSettings.xml", "RetroSharp.Cli.dll",
            "RetroSharp.Cli.deps.json", "RetroSharp.Cli.runtimeconfig.json",
            "RetroSharp.Sdk.Portable2D.dll", "RetroSharp.Sdk.Portable2D.NES.dll",
        )}

    def tool_payload(self):
        root = "tools/net10.0/any/"
        names = self.compiler_payload() | {root + name for name in (
            "sdk/RetroSharp.Portable2D/retrosharp-library.json",
            "sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll",
        )}
        names.update(root + f"templates/{template}/{name}"
                     for template in ("minimal", "basic", "platformer")
                     for name in (".template.config/template.json", ".gitignore", "src/main.rcs", "game.retrosharp.json"))
        return names

    def test_tool_payload_preserves_installed_resources(self):
        stage_sdk.validate_tool_payload(self.tool_payload())

    def test_tool_rejects_generic_nuget_content(self):
        for name in ("content/main.rcs", "contentFiles/any/net10.0/main.rcs", "lib/net10.0/RetroSharp.Cli.dll"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "generic NuGet"):
                stage_sdk.validate_tool_payload(self.tool_payload() | {name})

    def test_tool_requires_hidden_template_files_and_plugin(self):
        for name in ("templates/minimal/.gitignore", "templates/basic/.template.config/template.json",
                     "sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "lacks installed resources"):
                stage_sdk.validate_tool_payload(self.tool_payload() - {"tools/net10.0/any/" + name})

    def test_compiler_only_tool_accepts_backends_but_rejects_each_bundled_resource(self):
        names = self.compiler_payload()
        stage_sdk.validate_tool_payload(names, bundled=False)
        for resource in self.tool_payload() - names | {"tools/net10.0/any/RetroSharp.Sdk.Plugins.Portable2D.dll"}:
            with self.subTest(resource=resource), self.assertRaisesRegex(ValueError, "contains bundled resources"):
                stage_sdk.validate_tool_payload(names | {resource}, bundled=False)

    def test_current_release_inventory_has_exact_authorized_ids(self):
        stage_sdk.inventory()

    def test_release_version_is_shared_while_plugin_abi_is_separate(self):
        default_version = ET.parse(stage_sdk.ROOT / "Directory.Build.props").getroot().findtext(".//Version")
        self.assertRegex(default_version or "", r"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$")
        for path in stage_sdk.EXPECTED.values():
            project = ET.parse(stage_sdk.ROOT / path).getroot()
            self.assertIsNone(project.findtext(".//Version"), path)
            self.assertIsNone(project.findtext(".//PackageVersion"), path)
        contract = ET.parse(stage_sdk.ROOT / stage_sdk.EXPECTED["RetroSharp.Sdk.Plugin.Abstractions"]).getroot()
        self.assertEqual("0.5.0-preview.1", contract.findtext(".//ContractVersion"))
        self.assertEqual("0.5.0.0", contract.findtext(".//AssemblyVersion"))

    def candidate(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        for path in ["deployer.yaml", *stage_sdk.EXPECTED.values()]:
            (root / path).parent.mkdir(parents=True, exist_ok=True)
            (root / path).write_bytes((stage_sdk.ROOT / path).read_bytes())
        self.enterContext(patch.object(stage_sdk, "ROOT", root))
        return root

    def test_fleet_requires_exactly_the_four_release_projects(self):
        config = self.candidate() / "deployer.yaml"
        document = yaml.safe_load(config.read_text())
        packages = document["nuget"]["packages"]
        other = {"project": "src/RetroSharp.Parser/RetroSharp.Parser.csproj"}
        for entries in (packages[:-1], packages + [other], packages + packages[:1],
                        packages[:-1] + [other], packages[:-1] + [{}]):
            document["nuget"]["packages"] = entries
            config.write_text(yaml.safe_dump(document))
            with self.subTest(entries=entries), self.assertRaisesRegex(ValueError, "deployer.yaml"):
                stage_sdk.inventory()

    def test_disabled_nuget_is_rejected_before_pack(self):
        config = self.candidate() / "deployer.yaml"
        document = yaml.safe_load(config.read_text())
        document["nuget"]["enabled"] = False
        config.write_text(yaml.safe_dump(document))
        with self.assertRaisesRegex(ValueError, "disabled"):
            stage_sdk.inventory()

    def test_each_package_id_must_match_its_project(self):
        root = self.candidate()
        for name, other in (("RetroSharp.Tool", "RetroSharp.Templates"), ("RetroSharp.Templates", "RetroSharp.Tool")):
            path = root / stage_sdk.EXPECTED[name]
            project = ET.parse(path)
            project.find(".//PackageId").text = other
            project.write(path)
        with self.assertRaisesRegex(ValueError, "RetroSharp.Tool"):
            stage_sdk.inventory()

    def test_extra_archive_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            feed = Path(directory)
            for name in ("RetroSharp.Tool.0.9.123.nupkg", "RetroSharp.Portable2D.0.9.123.nupkg", "RetroSharp.Sdk.Plugin.Abstractions.0.9.123.nupkg", "RetroSharp.Templates.0.9.123.nupkg", "RetroSharp.Parser.0.9.123.nupkg"):
                with ZipFile(feed / name, "w"):
                    pass
            with self.assertRaisesRegex(ValueError, "exactly four"):
                stage_sdk.package_files(feed, "0.9.123")

    def test_failed_build_leaves_requested_feed_absent(self):
        with tempfile.TemporaryDirectory() as directory:
            feed = Path(directory) / "local-feed"
            with patch("sys.argv", ["stage_sdk.py", "--feed", str(feed)]), \
                 patch.object(stage_sdk.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout="")), \
                 patch.object(stage_sdk.subprocess, "check_output", return_value="unchanged-revision\n"), \
                 patch.object(stage_sdk, "run", side_effect=subprocess.CalledProcessError(1, "dotnet build")):
                with self.assertRaises(subprocess.CalledProcessError):
                    stage_sdk.main()
            self.assertFalse(feed.exists())

    def test_interrupted_build_leaves_requested_feed_absent(self):
        with tempfile.TemporaryDirectory() as directory:
            feed = Path(directory) / "local-feed"
            with patch("sys.argv", ["stage_sdk.py", "--feed", str(feed)]), \
                 patch.object(stage_sdk.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout="")), \
                 patch.object(stage_sdk.subprocess, "check_output", return_value="unchanged-revision\n"), \
                 patch.object(stage_sdk, "run", side_effect=KeyboardInterrupt):
                with self.assertRaises(KeyboardInterrupt):
                    stage_sdk.main()
            self.assertFalse(feed.exists())


if __name__ == "__main__":
    unittest.main()
