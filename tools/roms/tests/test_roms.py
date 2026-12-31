from __future__ import annotations

import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from tools.roms import build_all, diff_roms
from tools.test import suite, waits

# The targets as the CLI lists them (`retrosharp targets`), for the tests that do not run it.
TARGETS = {target.id: target for target in (
    build_all.Target("gb", ".gb", writes_runtime_abi=True, writes_symbols=True),
    build_all.Target("nes", ".nes", writes_runtime_abi=True, writes_symbols=True),
    build_all.Target("sms", ".sms", writes_runtime_abi=False, writes_symbols=True),
    build_all.Target("gg", ".gg", writes_runtime_abi=False, writes_symbols=True),
    build_all.Target("md", ".gen", writes_runtime_abi=False, writes_symbols=True),
)}
# What `retrosharp targets` prints for TARGETS.
TARGETS_JSON = json.dumps([{"id": target.id, "romExtension": target.rom_extension,
                            "writesRuntimeAbi": target.writes_runtime_abi, "writesSymbols": target.writes_symbols}
                           for target in TARGETS.values()])
# A CLI on PATH as `dotnet`: `build` makes the CLI's assembly, and running it answers `retrosharp targets` with TARGETS.
FAKE_CLI = ("if [ \"$1\" = build ]; then mkdir -p src/RetroSharp.Cli/bin/Release/net10.0 && "
            "touch src/RetroSharp.Cli/bin/Release/net10.0/RetroSharp.Cli.dll; exit 0; fi\n"
            f"echo '{TARGETS_JSON}'\n")


def checkout(repo: Path) -> Path:
    """A checkout whose manifests declare two games, a sample and a benchmark, so that no test reads a real game."""
    manifests = {
        "games": [{"id": "game", "path": "games/game/game.rcs", "targets": ["gb", "gg"]},
                  {"id": "other", "path": "games/other/other.rcs", "targets": ["nes", "gg"]}],
        "samples": [{"id": "sprite-draw", "path": "samples/sprite-draw/sprite.rcs", "targets": ["nes", "gg"]}],
        "benchmarks": [{"id": "game", "path": "benchmarks/game/game.rcs", "targets": ["gb"]}],
    }
    for kind, entries in manifests.items():
        (repo / kind).mkdir(parents=True)
        (repo / kind / "manifest.json").write_text(json.dumps({kind: entries}))
    return repo


def private_checkout(root: Path) -> Path:
    """One overlapping game with an SDK plugin, plus a private-only game."""
    games = root / "games"
    games.mkdir(parents=True)
    entries = [
        {"id": "game", "path": "games/alternate.rcs", "targets": ["gb"],
         "libraryPaths": ["sdk/AI"], "pluginProjects": ["src/AI/AI.csproj"]},
        {"id": "extra", "path": "games/extra.rcs", "targets": ["nes"]},
    ]
    (games / "manifest.json").write_text(json.dumps({"games": entries}))
    (games / "alternate.rcs").touch()
    (games / "extra.rcs").touch()
    return root


class BuildAllSelectionTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = checkout(Path(directory.name))

    def test_every_game_and_sample_is_built_for_each_declared_target_and_no_benchmark(self) -> None:
        builds = build_all.select_builds(self.repo, [], None, TARGETS)

        self.assertEqual(
            ["games/game.gb", "games/game.gg", "games/other.nes", "games/other.gg", "samples/sprite-draw.nes", "samples/sprite-draw.gg"],
            [f"{build.kind}/{build.name}" for build in builds],
        )

    def test_ids_and_target_narrow_the_selection(self) -> None:
        builds = build_all.select_builds(self.repo, ["other", "sprite-draw"], "gg", TARGETS)

        self.assertEqual(["games/other.gg", "samples/sprite-draw.gg"], [f"{build.kind}/{build.name}" for build in builds])

    def test_private_games_replace_overlapping_ids_and_leave_other_games_and_samples(self) -> None:
        self.fake_dotnet(FAKE_CLI)
        private = private_checkout(Path(self.enterContext(tempfile.TemporaryDirectory())))
        with mock.patch.dict(os.environ, {"RETROSHARP_PRIVATE_DIR": str(private)}), contextlib.redirect_stdout(io.StringIO()) as output:
            code = build_all.main(["--dry-run", "--repo", str(self.repo)])

        self.assertEqual(0, code)
        self.assertCountEqual([
            "games/other.nes <- games/other/other.rcs", "games/other.gg <- games/other/other.rcs",
            "samples/sprite-draw.nes <- samples/sprite-draw/sprite.rcs", "samples/sprite-draw.gg <- samples/sprite-draw/sprite.rcs",
            f"games/game.gb <- {private}/games/alternate.rcs", f"games/extra.nes <- {private}/games/extra.rcs",
        ], output.getvalue().splitlines())

    def test_invalid_private_checkout_never_silently_builds_public_games(self) -> None:
        private = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (private / "games").mkdir()
        manifest = private / "games/manifest.json"
        with mock.patch.dict(os.environ, {"RETROSHARP_PRIVATE_DIR": str(private)}):
            with contextlib.redirect_stderr(io.StringIO()) as errors:
                self.assertEqual(2, build_all.main(["--repo", str(self.repo)]))
            self.assertIn(str(manifest), errors.getvalue())
            for content in ("{", "{}", '{"games":[]}', '{"games":[{"path":"bad"}]}'):
                with self.subTest(content=content), contextlib.redirect_stderr(io.StringIO()) as errors:
                    manifest.write_text(content)
                    self.assertEqual(2, build_all.main(["--repo", str(self.repo)]))
                    self.assertIn("RETROSHARP_PRIVATE_DIR", errors.getvalue())

    def test_suite_private_is_opt_in_and_requires_a_separate_checkout(self) -> None:
        repo = private_checkout(Path(self.enterContext(tempfile.TemporaryDirectory())))
        (repo / "RetroSharp.sln").touch()
        with mock.patch.object(suite, "checkout_root", return_value=repo), mock.patch.dict(os.environ), \
                contextlib.redirect_stdout(io.StringIO()) as output:
            os.environ.pop("RETROSHARP_PRIVATE_DIR", None)
            self.assertEqual(2, suite.main(["full", "--private", "--list"]))
            os.environ["RETROSHARP_PRIVATE_DIR"] = str(repo)
            self.assertEqual(0, suite.main(["full", "--list"]))
            self.assertEqual(2, suite.main(["full", "--private", "--list"]))
        self.assertIn("separate checkout", output.getvalue())

    def test_suite_private_builds_only_private_games_and_fails_if_one_target_is_unknown(self) -> None:
        (self.repo / "RetroSharp.sln").touch()
        self.fake_dotnet(FAKE_CLI)
        private = private_checkout(Path(self.enterContext(tempfile.TemporaryDirectory())))
        manifest = private / "games/manifest.json"
        games = json.loads(manifest.read_text())["games"]
        manifest.write_text(json.dumps({"games": games[1:]}))
        with mock.patch.dict(os.environ, {"RETROSHARP_PRIVATE_DIR": str(private)}), \
                mock.patch.object(suite, "checkout_root", return_value=self.repo), mock.patch.object(suite, "stop_on_signals"), \
                mock.patch.object(suite, "execute", lambda *arguments: suite.run(*arguments, self.repo)), contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(0, suite.main(["full", "--private"]))
            self.assertIn("built games/extra.nes", output.getvalue())
            self.assertIn("Built 1 of 1 ROM", output.getvalue())
            games[0]["targets"] = ["unsupported"]
            manifest.write_text(json.dumps({"games": games}))
            with contextlib.redirect_stderr(io.StringIO()) as errors:
                self.assertEqual(2, suite.main(["full", "--private"]))
            self.assertIn("unsupported", errors.getvalue())

    def test_unknown_id_names_the_known_ones(self) -> None:
        with self.assertRaisesRegex(build_all.UnknownIds, r"Unknown id\(s\): nope"):
            build_all.select_builds(self.repo, ["nope"], None, TARGETS)

    def test_a_selection_the_checkout_cannot_build_is_skipped_by_bisect(self) -> None:
        self.fake_dotnet(FAKE_CLI)

        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            unknown_id = build_all.main(["nope", "--dry-run", "--repo", str(self.repo)])
            unknown_target = build_all.main(["--target", "z80", "--dry-run", "--repo", str(self.repo)])

        self.assertEqual([build_all.BISECT_SKIP, build_all.BISECT_SKIP], [unknown_id, unknown_target])
        self.assertIn("Unknown target: z80\nKnown targets: gb, nes, sms, gg", stderr.getvalue())

    def test_the_targets_and_their_sidecars_are_those_the_cli_lists(self) -> None:
        self.fake_dotnet(FAKE_CLI)

        self.assertEqual(TARGETS, build_all.checkout_targets(self.repo))

    def test_a_cli_from_before_the_targets_command_gets_them_from_its_checkouts_build_all(self) -> None:
        self.older_build_all(self.repo, 'RUNTIME_ABI_TARGETS = {"gb"}\nSYMBOL_TARGETS = {"gb", "nes"}\n')
        self.fake_dotnet("exit 1\n")

        targets = build_all.list_targets(self.repo, ["dotnet", "RetroSharp.Cli.dll"])

        self.assertEqual({"gb": build_all.Target("gb", ".gb", writes_runtime_abi=True, writes_symbols=True),
                          "nes": build_all.Target("nes", ".nes", writes_runtime_abi=False, writes_symbols=True)}, targets)

    def test_a_build_all_from_before_4212_gives_its_sidecar_targets_both_sidecars(self) -> None:
        older = self.repo / "older"
        self.older_build_all(older, 'SIDECAR_TARGETS = {"gb"}\n')

        self.assertEqual({"gb": build_all.Target("gb", ".gb", writes_runtime_abi=True, writes_symbols=True),
                          "nes": build_all.Target("nes", ".nes", writes_runtime_abi=False, writes_symbols=False)},
                         build_all.checkout_tables(older))

    @staticmethod
    def older_build_all(checkout: Path, sidecars: str) -> None:
        """An older tools/roms/build_all.py of `checkout`: its TARGET_EXTENSIONS, the `sidecars` tables and a dataclass,
        as it declares them."""
        (checkout / "tools" / "roms").mkdir(parents=True)
        (checkout / "tools" / "roms" / "build_all.py").write_text(
            "from __future__ import annotations\nfrom dataclasses import dataclass\n"
            'TARGET_EXTENSIONS = {"gb": ".gb", "nes": ".nes"}\n' + sidecars +
            "@dataclass(frozen=True)\nclass RomBuild:\n    id: str\n")

    def test_a_checkout_whose_cli_lists_no_targets_is_skipped_by_bisect(self) -> None:
        self.fake_dotnet("if [ \"$1\" = build ]; then mkdir -p src/RetroSharp.Cli/bin/Release/net10.0 && "
                         "touch src/RetroSharp.Cli/bin/Release/net10.0/RetroSharp.Cli.dll; exit 0; fi\nexit 1\n")

        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            status = build_all.main(["--dry-run", "--repo", str(self.repo)])

        self.assertEqual(build_all.BISECT_SKIP, status)
        self.assertIn("lists no targets", stderr.getvalue())

    def test_a_copy_outside_the_tree_runs_as_a_bisect_needs(self) -> None:
        self.fake_dotnet(FAKE_CLI)
        copy = Path(self.enterContext(tempfile.TemporaryDirectory())) / "build_all.py"
        shutil.copy(Path(build_all.__file__), copy)

        result = subprocess.run([sys.executable, str(copy), "--dry-run", "--repo", str(self.repo)], capture_output=True, text=True)

        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("games/game.gb <- games/game/game.rcs", result.stdout)

    def test_the_cli_builds_without_reusable_msbuild_nodes(self) -> None:
        seen = self.repo / "seen"
        self.fake_dotnet(f'echo "$MSBUILDDISABLENODEREUSE" > {seen}\n'
                         'mkdir -p src/RetroSharp.Cli/bin/Release/net10.0\ntouch src/RetroSharp.Cli/bin/Release/net10.0/RetroSharp.Cli.dll\n')
        os.environ.pop("MSBUILDDISABLENODEREUSE", None)

        cli = build_all.build_cli(self.repo)

        self.assertIsNotNone(cli)
        self.assertEqual("1\n", seen.read_text())

    def test_a_build_past_its_time_limit_is_stopped_and_named(self) -> None:
        # A build that is not stopped hangs this test, which the runner names.
        self.fake_dotnet(f"exec sleep {waits.UNTIL_STOPPED}\n")

        with mock.patch.object(build_all, "BUILD_TIMEOUT_SECONDS", 1), mock.patch("sys.stderr", new_callable=io.StringIO) as stderr:
            cli = build_all.build_cli(self.repo)

        self.assertIsNone(cli)
        self.assertIn("The RetroSharp CLI build (dotnet build", stderr.getvalue())
        self.assertIn("did not finish within 1 s", stderr.getvalue())

    def fake_dotnet(self, script: str) -> None:
        """A dotnet on PATH that runs `script` in the checkout, for this test alone."""
        bin = self.repo / "bin"
        bin.mkdir()
        (bin / "dotnet").write_text(f"#!/bin/sh\n{script}")
        (bin / "dotnet").chmod(0o755)
        self.enterContext(mock.patch.dict(os.environ, {"PATH": f"{bin}:{os.environ['PATH']}"}))

    def test_outputs_sit_under_the_kind_directory_named_by_the_targets_extension(self) -> None:
        # An extension that is not the target's id, as the CLI may list one.
        target = build_all.Target("nes", ".rom", writes_runtime_abi=True, writes_symbols=True)
        build = build_all.RomBuild("samples", "sprite-draw", target, Path("sprite.rcs"))
        out = Path("/out")

        self.assertEqual(Path("/out/samples/sprite-draw.rom"), build.rom(out))
        self.assertEqual(Path("/out/samples/sprite-draw.rom.runtime-abi.json"), build.runtime_abi(out))
        self.assertEqual(Path("/out/samples/sprite-draw.rom.build-report.json"), build.build_report(out))
        self.assertEqual(Path("/out/samples/sprite-draw.rom.inputs.json"), build.inputs(out))

    def test_the_inputs_record_lands_beside_the_rom_from_a_cli_run_at_the_checkout_root(self) -> None:
        cli_dir = self.repo / "src" / "RetroSharp.Cli"
        cli_dir.mkdir(parents=True)
        (cli_dir / "CommandLineParser.cs").write_text('"--build-report-out"')
        older = build_all.supported_options(self.repo)
        (cli_dir / "CommandLineParser.cs").write_text('"--build-report-out" "--inputs-out"')
        current = build_all.supported_options(self.repo)
        build = build_all.RomBuild("samples", "sprite-draw", TARGETS["gb"], self.repo / "samples/sprite-draw/sprite.rcs")
        seen: list[tuple[list[str], object]] = []

        def fake_run(command: list[str], **options: object) -> subprocess.CompletedProcess[str]:
            seen.append((command, options.get("cwd")))
            return subprocess.CompletedProcess(command, 0, "", "")

        with mock.patch("subprocess.run", side_effect=fake_run):
            self.assertIsNone(build_all.compile_rom(self.repo, ["retrosharp"], Path("/out"), build, older))
            self.assertIsNone(build_all.compile_rom(self.repo, ["retrosharp"], Path("/out"), build, current))

        self.assertNotIn("--inputs-out", seen[0][0])
        command, cwd = seen[1]
        self.assertEqual(str(build.inputs(Path("/out"))), command[command.index("--inputs-out") + 1])
        self.assertEqual(self.repo, cwd)

    def test_compile_rom_can_run_quietly_and_reports_a_timeout(self) -> None:
        build = build_all.RomBuild("inputs", "0", TARGETS["gb"], self.repo / "samples/sprite-draw/sprite.rcs")
        seen_limits: list[object] = []

        def fake_run(command: list[str], **options: object) -> subprocess.CompletedProcess[str]:
            seen_limits.append(options.get("timeout"))
            return subprocess.CompletedProcess(command, 0, "", "")

        with mock.patch("subprocess.run", side_effect=fake_run), contextlib.redirect_stdout(io.StringIO()) as quiet:
            self.assertIsNone(build_all.compile_rom(self.repo, ["retrosharp"], Path("/out"), build, {"--inputs-out"},
                                                    timeout_seconds=15, announce=False))
        with mock.patch("subprocess.run", side_effect=subprocess.TimeoutExpired(["retrosharp"], 15)):
            timed_out = build_all.compile_rom(self.repo, ["retrosharp"], Path("/out"), build, {"--inputs-out"},
                                              timeout_seconds=15, announce=False)

        self.assertEqual([15], seen_limits)
        self.assertEqual("", quiet.getvalue())
        self.assertIsNotNone(timed_out)
        self.assertIn("timed out after 15 s", timed_out)

    def test_the_sidecars_of_a_rom_are_those_its_target_writes(self) -> None:
        options = {"--runtime-abi-out", "--symbols-out", "--build-report-out"}
        seen: list[list[str]] = []

        def fake_run(command: list[str], **_: object) -> subprocess.CompletedProcess[str]:
            seen.append(command)
            return subprocess.CompletedProcess(command, 0, "", "")

        with mock.patch("subprocess.run", side_effect=fake_run):
            for target in ("gb", "sms"):
                build = build_all.RomBuild("samples", "sprite-draw", TARGETS[target], self.repo / "samples/sprite-draw/sprite.rcs")
                self.assertIsNone(build_all.compile_rom(self.repo, ["retrosharp"], Path("/out"), build, options))

        self.assertEqual([True, True], [option in seen[0] for option in ("--runtime-abi-out", "--symbols-out")])
        self.assertEqual([False, True], [option in seen[1] for option in ("--runtime-abi-out", "--symbols-out")])

    def test_select_builds_and_compile_rom_pass_sdk_plugin_packages_for_plugin_projects(self) -> None:
        manifest_path = self.repo / "samples" / "manifest.json"
        entries = json.loads(manifest_path.read_text())["samples"]
        entries.append(
            {
                "id": "ai-sample",
                "path": "samples/ai-sample/ai.retrosharp.json",
                "targets": ["gb"],
                "libraryPaths": ["sdk/RetroSharp.AI"],
                "pluginProjects": ["src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj"],
            }
        )
        manifest_path.write_text(json.dumps({"samples": entries}))

        builds = build_all.select_builds(self.repo, ["ai-sample"], "gb", TARGETS)
        self.assertEqual(1, len(builds))
        self.assertEqual(
            (self.repo / "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj",),
            builds[0].plugin_projects,
        )

        plugin_manifest = self.repo / "src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json"
        plugin_manifest.parent.mkdir(parents=True)
        plugin_manifest.write_text("{}")

        seen: list[list[str]] = []

        def fake_run(command: list[str], **_: object) -> subprocess.CompletedProcess[str]:
            seen.append(command)
            return subprocess.CompletedProcess(command, 0, "", "")

        with mock.patch("subprocess.run", side_effect=fake_run):
            self.assertIsNone(
                build_all.compile_rom(
                    self.repo,
                    ["retrosharp"],
                    Path("/out"),
                    builds[0],
                    {"--symbols-out", "--build-report-out"},
                    plugin_manifests={builds[0].plugin_projects[0]: plugin_manifest},
                )
            )

        self.assertEqual(1, len(seen))
        idx = seen[0].index("--sdk-plugin-path")
        self.assertEqual(str(plugin_manifest), seen[0][idx + 1])

    def test_build_plugins_builds_unique_projects_and_returns_staged_manifests(self) -> None:
        plugin = self.repo / "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj"
        builds = [
            build_all.RomBuild("samples", "ai-sample", TARGETS["gb"], self.repo / "samples/ai-sample/ai.retrosharp.json", plugin_projects=(plugin,)),
            build_all.RomBuild("samples", "ai-sample", TARGETS["sms"], self.repo / "samples/ai-sample/ai.retrosharp.json", plugin_projects=(plugin,)),
        ]
        self.fake_dotnet(
            "mkdir -p src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package\n"
            "touch src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/RetroSharp.Sdk.Plugins.AI.dll\n"
            "echo '{}' > src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json\n"
            'echo "$*" >> plugin-builds.log\n'
        )

        manifests = build_all.build_plugins(self.repo, builds)

        expected = self.repo / "src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json"
        self.assertEqual({plugin: expected}, manifests)
        self.assertEqual(1, len((self.repo / "plugin-builds.log").read_text().splitlines()))

        expected.unlink()
        (self.repo / "bin" / "dotnet").write_text(
            "#!/bin/sh\n"
            "mkdir -p src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0\n"
            "touch src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/RetroSharp.Sdk.Plugins.AI.dll\n"
        )
        (self.repo / "bin" / "dotnet").chmod(0o755)
        with mock.patch("sys.stderr", new_callable=io.StringIO) as stderr:
            missing = build_all.build_plugins(self.repo, builds)
        self.assertIsNone(missing)
        self.assertIn("did not stage", stderr.getvalue())


class DiffRomsTests(unittest.TestCase):
    def setUp(self) -> None:
        self.directory = tempfile.TemporaryDirectory()
        self.base = Path(self.directory.name) / "base"
        self.head = Path(self.directory.name) / "head"

    def tearDown(self) -> None:
        self.directory.cleanup()

    def write(self, side: Path, name: str, rom: bytes, report: dict | None = None) -> None:
        path = side / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(rom)
        if report is not None:
            path.with_name(path.name + ".build-report.json").write_text(json.dumps(report), encoding="utf-8")

    @staticmethod
    def report(code_owners: list[dict], segments: list[dict], lower: int, version: int | None = 3) -> dict:
        return {
            **({} if version is None else {"version": version}),
            "segments": segments,
            **({"codeOwners": code_owners} if version is not None and version >= 3 else {}),
            "cpuWork": {
                "unit": "cycles",
                "frameWindow": 70224,
                "knownLower": lower,
                "knownUpper": lower,
                "status": "fits",
                "contributors": [{"id": "sprite.draw", "totalLower": lower, "totalUpper": lower}],
            },
        }

    def test_unchanged_added_and_removed_roms_are_classified(self) -> None:
        self.write(self.base, "samples/same.gb", b"\x01" * 0x8000)
        self.write(self.head, "samples/same.gb", b"\x01" * 0x8000)
        self.write(self.base, "samples/gone.gb", b"\x00" * 0x8000)
        self.write(self.head, "samples/new.sms", b"\x00" * 0x8000)
        # A directory of probe.py's, whose ROMs sit at their programs' paths, at any depth.
        self.write(self.base, "probes/deep/probe.rcs.nes", b"\x00" * 0x8010)
        self.write(self.head, "probes/deep/probe.rcs.nes", b"\x01" * 0x8010)

        statuses = {diff.name: diff.status for diff in diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)}

        self.assertEqual(
            {"samples/same.gb": "unchanged", "samples/gone.gb": "removed", "samples/new.sms": "added",
             "probes/deep/probe.rcs.nes": "changed"},
            statuses,
        )

    def test_changed_rom_reports_banks_segments_code_owners_and_cpu(self) -> None:
        base_rom = bytearray(0x8000)
        head_rom = bytearray(0x8000)
        head_rom[0x4000:0x4003] = b"\xFF\xFF\xFF"
        self.write(self.base, "games/runner.gb", bytes(base_rom), self.report(
            [{"owner": "Main", "address": 0x0150, "length": 176}, {"owner": "draw", "address": 0x0200, "length": 256}],
            [{"owner": "code", "bank": 0, "cpuAddress": 0x0150, "length": 100}],
            640))
        self.write(self.head, "games/runner.gb", bytes(head_rom), self.report(
            [{"owner": "Main", "address": 0x0150, "length": 192}, {"owner": "draw", "address": 0x0210, "length": 240}],
            [{"owner": "code", "bank": 0, "cpuAddress": 0x0150, "length": 116}],
            700))

        [diff] = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)

        self.assertEqual("changed", diff.status)
        self.assertIn("bank 1: 3 byte(s) differ", diff.lines)
        self.assertIn("segment code: 100 -> 116 bytes (+16)", diff.lines)
        self.assertIn("code Main: 176 -> 192 bytes (+16)", diff.lines)
        self.assertIn("code draw: 256 -> 240 bytes (-16)", diff.lines)
        self.assertIn("frame CPU (cycles): 640..640 fits -> 700..700 fits of 70224", diff.lines)
        self.assertIn("  sprite.draw: 640..640 -> 700..700", diff.lines)

    def test_code_is_compared_by_owner_over_all_its_runs(self) -> None:
        self.write(self.base, "games/game.gb", b"\x00" * 0x8000, self.report([
            {"owner": "Main", "address": 0x0150, "length": 100},
            {"owner": "draw", "address": 0x01B4, "length": 40},
            {"owner": "old", "address": 0x01DC, "length": 8},
            {"owner": "Main", "bank": 1, "address": 0x4000, "length": 50},
        ], [], 0))
        # Main gains a third run in bank 1, draw sits 16 bytes later, old goes and new comes.
        self.write(self.head, "games/game.gb", b"\x01" * 0x8000, self.report([
            {"owner": "Main", "address": 0x0150, "length": 100},
            {"owner": "draw", "address": 0x01C4, "length": 40},
            {"owner": "new", "address": 0x01EC, "length": 4},
            {"owner": "Main", "bank": 1, "address": 0x4000, "length": 50},
            {"owner": "Main", "bank": 1, "address": 0x4032, "length": 16},
        ], [], 0))

        [diff] = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 3)

        self.assertEqual(["code Main: 150 -> 166 bytes (+16), 2 -> 3 runs", "code old: removed (8 bytes)",
                          "code new: added (4 bytes)", "... 1 more code owner change(s)"],
                         [line for line in diff.lines if line.startswith(("code", "..."))])

    def test_a_moved_owner_names_its_runs_before_and_after(self) -> None:
        self.write(self.base, "games/game.gb", b"\x00" * 0x8000, self.report(
            [{"owner": "draw", "address": 0x01B4, "length": 40}, {"owner": "draw", "bank": 1, "address": 0x4000, "length": 8}], [], 0))
        self.write(self.head, "games/game.gb", b"\x01" * 0x8000, self.report(
            [{"owner": "draw", "address": 0x01C4, "length": 40}, {"owner": "draw", "bank": 1, "address": 0x4000, "length": 8}], [], 0))

        [diff] = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)

        self.assertEqual(["code draw: moved $01B4, 1:$4000 -> $01C4, 1:$4000"], [line for line in diff.lines if line.startswith("code")])

    def test_runs_that_trade_bytes_in_place_are_named_with_their_lengths(self) -> None:
        self.write(self.base, "games/game.gb", b"\x00" * 0x8000, self.report(
            [{"owner": "Main", "address": 0x0150, "length": 100}, {"owner": "Main", "bank": 1, "address": 0x4000, "length": 50}], [], 0))
        self.write(self.head, "games/game.gb", b"\x01" * 0x8000, self.report(
            [{"owner": "Main", "address": 0x0150, "length": 116}, {"owner": "Main", "bank": 1, "address": 0x4000, "length": 34}], [], 0))

        [diff] = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)

        self.assertEqual(["code Main: runs $0150 (100 bytes), 1:$4000 (50 bytes) -> $0150 (116 bytes), 1:$4000 (34 bytes)"],
                         [line for line in diff.lines if line.startswith("code")])

    def test_a_report_older_than_version_3_has_no_code_owners_to_compare(self) -> None:
        self.write(self.base, "games/game.gb", b"\x00" * 0x8000, self.report([], [], 0, version=2))
        self.write(self.head, "games/game.gb", b"\x01" * 0x8000, self.report([{"owner": "Main", "address": 0x0150, "length": 16}], [], 0))
        self.write(self.base, "games/old.gb", b"\x00" * 0x8000, self.report([], [], 0, version=None))
        self.write(self.head, "games/old.gb", b"\x01" * 0x8000, self.report([], [], 0, version=1))
        self.write(self.base, "games/new.gb", b"\x00" * 0x8000, self.report([{"owner": "Main", "address": 0x0150, "length": 16}], [], 0))
        self.write(self.head, "games/new.gb", b"\x01" * 0x8000, self.report([], [], 0, version=2))

        game, new, old = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)

        self.assertEqual(["code owners: none to compare: the base build report predates version 3"],
                         [line for line in game.lines if line.startswith("code")])
        self.assertEqual(["code owners: none to compare: the head build report predates version 3"],
                         [line for line in new.lines if line.startswith("code")])
        self.assertEqual(["code owners: none to compare: the base and head build reports predate version 3"],
                         [line for line in old.lines if line.startswith("code")])

    def test_runtime_arithmetic_changes_are_reported_per_function(self) -> None:
        def report(functions: list[dict]) -> dict:
            return {"runtimeArithmetic": {"unit": "cpu-cycles", "functions": functions}}

        self.write(self.base, "samples/math.nes", b"\x00" * 0x8000, report([
            {"function": "Main", "count": 1, "worstCaseTotal": 1150},
            {"function": "Score", "count": 1, "worstCaseTotal": 200},
        ]))
        self.write(self.head, "samples/math.nes", b"\x00" * 0x8000, report([
            {"function": "Main", "count": 2, "worstCaseTotal": 2300},
            {"function": "Score", "count": 1, "worstCaseTotal": 200},
        ]))

        [diff] = diff_roms.compare(self.base, self.head, diff_roms.extensions(TARGETS), 10)

        self.assertEqual(
            ["runtime arithmetic Main (cpu-cycles): 1 loop, worst case 1150 -> 2 loops, worst case 2300"],
            diff.lines,
        )

    def test_nes_banks_are_split_into_prg_and_chr(self) -> None:
        header = b"NES\x1a\x02\x01" + bytes(10)
        prg = bytearray(0x8000)
        chr_ = bytearray(0x2000)
        changed_chr = bytearray(chr_)
        changed_chr[5] = 1

        lines = diff_roms.bank_lines("x.nes", header + bytes(prg) + bytes(chr_), header + bytes(prg) + bytes(changed_chr))

        self.assertEqual(["CHR 0: 1 byte(s) differ"], lines)


class DiffRomsJobsTests(unittest.TestCase):
    """diff_roms.main on a git repository of the test's own whose change touches sdk/, with build_all.main stubbed and a
    budget of cores of the test's own."""

    def setUp(self) -> None:
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.repo = root / "repo"
        self.repo.mkdir()
        (self.repo / "RetroSharp.sln").write_text("")
        for command in (["init", "-q"], ["add", "."], ["-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "base"]):
            subprocess.run(["git", *command], cwd=self.repo, check=True, capture_output=True)
        (self.repo / "sdk").mkdir()
        (self.repo / "sdk" / "new.rcs").write_text("a change a ROM is built from")
        self.work = root / "work"
        self.enterContext(mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(root / "cache"), diff_roms.suite.CORES_VARIABLE: str(root / "cores")}))
        self.enterContext(mock.patch.object(diff_roms.suite, "stop_on_signals"))
        self.enterContext(mock.patch.object(diff_roms.build_all, "checkout_root", return_value=self.repo))
        self.enterContext(mock.patch.object(diff_roms.build_all, "main", side_effect=self.build))
        self.enterContext(mock.patch.object(diff_roms.build_all, "checkout_targets", return_value=TARGETS))
        self.jobs: list[int] = []

    def build(self, argv: list[str]) -> int:
        self.jobs.append(int(argv[argv.index("--jobs") + 1]))
        out = Path(argv[argv.index("--out") + 1]) / "games"
        out.mkdir(parents=True, exist_ok=True)
        (out / "game.gb").write_bytes(bytes(0x8000))
        return 0

    def test_both_sides_build_with_the_free_cores_of_the_shared_budget_up_to_the_jobs_asked(self) -> None:
        every = len(os.sched_getaffinity(0))
        with contextlib.redirect_stdout(io.StringIO()) as output:
            with diff_roms.suite.cores(every - 2, lambda: False):
                code = diff_roms.main(["--base", "HEAD", "--jobs", str(every), "--out", str(self.work)])
            fewer = diff_roms.main(["--base", "HEAD", "--jobs", "1", "--out", str(self.work)])

        self.assertEqual((0, 0), (code, fewer), output.getvalue())
        self.assertEqual([2, 2, 1], self.jobs, "the merge base is built once, then reused")

    def test_private_comparisons_rebuild_both_sides_even_on_an_unchanged_public_checkout(self) -> None:
        private = private_checkout(self.repo.parent / "private")
        (self.repo / "sdk/new.rcs").unlink()
        with mock.patch.dict(os.environ, {"RETROSHARP_PRIVATE_DIR": str(private)}), contextlib.redirect_stdout(io.StringIO()):
            for _ in range(2):
                self.assertEqual(0, diff_roms.main(["--base", "HEAD", "--jobs", "1", "--out", str(self.work)]))
        self.assertEqual([1, 1, 1, 1], self.jobs)


class BaseRomCacheTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name) / "cache"
        self.builder = Path(directory.name) / "build_all.py"
        self.builder.write_text("one version of the builder")
        self.builds: list[list[str]] = []

    def build(self, out: Path, arguments: list[str]) -> int:
        self.builds.append(arguments)
        (out / "games").mkdir(parents=True)
        (out / "games" / "game.gb").write_text(" ".join(arguments))
        return 0

    def base(self, commit: str = "first", target: str | None = None, ids: tuple[str, ...] = (), builder: Path | None = None, build=None):
        return diff_roms.base_roms(self.root, commit, target, ids, builder or self.builder, build or self.build)

    def entries(self) -> list[str]:
        return sorted(path.name for path in self.root.iterdir()) if self.root.exists() else []

    def assert_builds_again(self, before: dict, after: dict) -> None:
        self.base(**before)
        self.base(**after)

        self.assertEqual(2, len(self.builds))

    def test_a_second_run_on_the_same_base_and_selection_reuses_its_roms(self) -> None:
        first = self.base(target="gb", ids=("sprite", "game"))
        second = self.base(target="gb", ids=("sprite", "game"))

        self.assertEqual(1, len(self.builds))
        self.assertEqual((False, True), (first.reused, second.reused))
        self.assertEqual(first.directory, second.directory)
        self.assertEqual("game sprite --target gb", (second.directory / "games" / "game.gb").read_text())

    def test_the_order_and_repetition_of_ids_do_not_change_the_selection(self) -> None:
        self.base(ids=("sprite", "game", "sprite"))
        self.base(ids=("game", "sprite"))

        self.assertEqual([["game", "sprite"]], self.builds)

    def test_another_target_builds_again(self) -> None:
        self.assert_builds_again({"target": "gb"}, {"target": "nes"})

    def test_other_ids_build_again(self) -> None:
        self.assert_builds_again({"ids": ("game",)}, {"ids": ("other",)})

    def test_another_commit_builds_again(self) -> None:
        self.assert_builds_again({"commit": "aaaa"}, {"commit": "bbbb"})

    def test_changed_builder_bytes_at_the_same_path_build_again(self) -> None:
        self.base()
        self.builder.write_text("another version of the builder")
        self.base()

        self.assertEqual(2, len(self.builds))

    def test_the_same_builder_bytes_at_another_path_reuse_the_roms(self) -> None:
        other_worktree = self.builder.parent / "other-worktree"
        other_worktree.mkdir()
        copy = other_worktree / "build_all.py"
        shutil.copyfile(self.builder, copy)

        first = self.base()
        second = self.base(builder=copy)

        self.assertEqual(1, len(self.builds))
        self.assertEqual((False, True), (first.reused, second.reused))

    def test_only_the_most_recently_used_entries_of_a_root_are_kept(self) -> None:
        kept = diff_roms.CACHE_ENTRIES
        for index in range(kept):
            self.base(commit=f"c{index}")
        oldest_reused = self.base(commit="c0")
        self.base(commit="newest")

        self.assertEqual(kept, len(self.entries()))
        self.assertTrue(oldest_reused.directory.is_dir())
        self.assertEqual(kept + 1, len(self.builds))
        self.assertTrue(self.base(commit="c0").reused)
        self.assertFalse(self.base(commit="c1").reused)

    def test_a_relative_cache_home_is_ignored_and_an_absolute_one_is_used(self) -> None:
        with mock.patch.dict(os.environ, {"XDG_CACHE_HOME": "relative/cache"}):
            self.assertEqual(Path.home() / ".cache" / "retrosharp" / "rom-diff", diff_roms.cache_root())
        with mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(self.root)}):
            self.assertEqual(self.root / "retrosharp" / "rom-diff", diff_roms.cache_root())

    def test_a_failed_build_publishes_nothing_and_the_next_run_builds(self) -> None:
        failed = self.base(build=lambda out, arguments: 1)

        self.assertEqual((None, 1, False), (failed.directory, failed.status, failed.reused))
        self.assertEqual([], self.entries())

        retried = self.base()

        self.assertEqual((0, False), (retried.status, retried.reused))
        self.assertEqual(1, len(self.builds))

    def test_an_interrupted_build_publishes_nothing(self) -> None:
        def interrupted(out: Path, arguments: list[str]) -> int:
            raise KeyboardInterrupt

        with self.assertRaises(KeyboardInterrupt):
            self.base(build=interrupted)

        self.assertEqual([], self.entries())

    def test_roms_published_by_another_run_during_the_build_are_used(self) -> None:
        def raced(out: Path, arguments: list[str]) -> int:
            self.base()  # another run builds and publishes the same key first
            return self.build(out, [*arguments, "raced"])

        result = self.base(build=raced)

        self.assertEqual("", (result.directory / "games" / "game.gb").read_text())
        self.assertEqual([result.directory.name], self.entries())

    def test_a_publication_that_fails_with_no_published_entry_is_an_error(self) -> None:
        def vanishing(out: Path, arguments: list[str]) -> int:
            shutil.rmtree(out)
            return 0

        with self.assertRaises(OSError):
            self.base(build=vanishing)

        self.assertEqual([], self.entries())


# A dotnet whose CLI build makes the CLI at once and whose CLI runs (a ROM's compile, a probe's check) log their
# arguments to $RUNS and take a second. Where $BLOCK_AT says (cli: the merge base's CLI build, in its temporary
# checkout; run: the first CLI run) it marks that it started, so a test can stop a tool there. A stopped tool stops the
# CLI build, which then waits until it is stopped, and lets the CLI run it waits on end.
FAKE_DOTNET = f"""#!/bin/sh
if [ "$1" = build ]; then
  case "$PWD" in
    */retrosharp-checkout-*) if [ "$BLOCK_AT" = cli ]; then touch "$BLOCKED"; exec sleep {waits.UNTIL_STOPPED} >/dev/null 2>&1; fi ;;
  esac
  mkdir -p src/RetroSharp.Cli/bin/Release/net10.0
  touch src/RetroSharp.Cli/bin/Release/net10.0/RetroSharp.Cli.dll
  exit 0
fi
if [ "$2" = targets ]; then
  echo '{TARGETS_JSON}'
  exit 0
fi
echo "$*" >> "$RUNS"
touch "$BLOCKED"
sleep 1
"""
TOOLS = Path(__file__).resolve().parents[2]
SOLUTION = r"""Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "RetroSharp.Cli", "src\RetroSharp.Cli\RetroSharp.Cli.csproj", "{1}"
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "RetroSharp.Core", "src\RetroSharp.Core\RetroSharp.Core.csproj", "{2}"
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "RetroSharp.Cli.Tests", "src\RetroSharp.Cli.Tests\RetroSharp.Cli.Tests.csproj", "{3}"
"""
PROJECTS = {
    "RetroSharp.Cli": r'<Project><ItemGroup><ProjectReference Include="..\RetroSharp.Core\RetroSharp.Core.csproj" /></ItemGroup></Project>',
    "RetroSharp.Core": "<Project />",
    "RetroSharp.Cli.Tests": r'<Project><ItemGroup><ProjectReference Include="..\RetroSharp.Cli\RetroSharp.Cli.csproj" /></ItemGroup></Project>',
}


def tool_repo(repo: Path) -> Path:
    """A committed checkout (origin/master at HEAD) with the manifests of checkout(), a game's source, the ROM and probe
    scripts with the job module suite.py imports, and a solution of the CLI, a project it references and a test project
    that references it."""
    checkout(repo)
    for script in ("roms/build_all.py", "roms/diff_roms.py", "agent/probe.py", "agent/issue.py", "test/suite.py"):
        (repo / "tools" / script).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy(TOOLS / script, repo / "tools" / script)
    (repo / "games" / "game").mkdir()
    (repo / "games" / "game" / "game.rcs").write_text("game")
    # As the repository's, so that the scripts' bytecode is no change.
    (repo / ".gitignore").write_text("__pycache__/\n")
    (repo / "RetroSharp.sln").write_text(SOLUTION)
    for name, text in PROJECTS.items():
        (repo / "src" / name).mkdir(parents=True)
        (repo / "src" / name / f"{name}.csproj").write_text(text)
    git = ["git", "-c", "user.name=t", "-c", "user.email=t@t"]
    for command in (["init", "-q"], ["add", "."], ["commit", "-q", "-m", "base"], ["update-ref", "refs/remotes/origin/master", "HEAD"]):
        subprocess.run([*git, *command], cwd=repo, check=True, capture_output=True)
    return repo


class RomSourceTests(unittest.TestCase):
    """What diff_roms.py builds: nothing when the change touches no file a ROM is built from."""

    def setUp(self) -> None:
        self.directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.repo = tool_repo(self.directory / "repo")

    def test_a_change_to_docs_alone_builds_nothing_and_says_why(self) -> None:
        (self.repo / "docs").mkdir()
        (self.repo / "docs" / "notes.md").write_text("notes")
        bin = self.directory / "bin"
        bin.mkdir()
        (bin / "dotnet").write_text('#!/bin/sh\ntouch "$CALLED"\nexit 1\n')
        (bin / "dotnet").chmod(0o755)
        called = self.directory / "called"
        environment = {**os.environ, "PATH": f"{bin}:{os.environ['PATH']}", "CALLED": str(called),
                       "XDG_CACHE_HOME": str(self.directory / "cache")}

        result = subprocess.run([sys.executable, "tools/roms/diff_roms.py"], cwd=self.repo, env=environment,
                                capture_output=True, text=True)

        output = result.stdout + result.stderr
        self.assertEqual(diff_roms.NOTHING_TO_CHECK, result.returncode, output)
        self.assertIn("touches no file a ROM is built from", output)
        self.assertFalse(called.exists(), output)

    def inputs(self, edits: dict[str, str | None]) -> str:
        """The digest diff_roms.py --inputs prints after committing the edits: a path's new text, or None to delete it."""
        for path, text in edits.items():
            file = self.repo / path
            if text is None:
                file.unlink()
            else:
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text(text)
        git = ["git", "-c", "user.name=t", "-c", "user.email=t@t"]
        for command in (["add", "--all"], ["commit", "-q", "--allow-empty", "-m", "edit"]):
            subprocess.run([*git, *command], cwd=self.repo, check=True, capture_output=True)
        result = subprocess.run([sys.executable, "tools/roms/diff_roms.py", "--inputs"], cwd=self.repo, capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stderr)
        return result.stdout

    def test_the_inputs_move_with_a_file_a_rom_or_the_run_is_built_from_and_not_with_a_test_or_a_document(self) -> None:
        first = self.inputs({})
        tested = self.inputs({"src/RetroSharp.Cli.Tests/CliTests.cs": "a test", "docs/notes.md": "notes"})
        fixed = self.inputs({"src/RetroSharp.Core/Emitter.cs": "a fix"})
        deleted = self.inputs({"games/game/game.rcs": None})
        script = self.inputs({"tools/test/suite.py": (self.repo / "tools/test/suite.py").read_text() + "\n# A change.\n"})

        self.assertEqual(first, tested)
        self.assertEqual(4, len({first, fixed, deleted, script}))

    def test_a_path_can_change_a_rom_when_the_cli_builds_or_compiles_it(self) -> None:
        projects = diff_roms.suite.load_projects(self.repo)
        can = ["src/RetroSharp.Cli/Program.cs", "src/RetroSharp.Core/Emitter.cs", "sdk/core/sprite.rcs", "games/game/game.rcs",
               "samples/manifest.json", "tools/roms/build_all.py", "Directory.Build.props", "global.json", "RetroSharp.sln"]
        cannot = ["docs/notes.md", ".claude/skills/issue/SKILL.md", "src/RetroSharp.Cli.Tests/CliTests.cs",
                  "tools/test/suite.py", "tools/agent/issue.py", "README.md"]

        self.assertEqual({path: True for path in can} | {path: False for path in cannot},
                         {path: diff_roms.can_change_roms(projects)(path) for path in can + cannot})

    def test_a_manifest_plugin_project_can_change_roms(self) -> None:
        plugin_dir = self.repo / "src" / "RetroSharp.Sdk.Plugins.AI"
        plugin_dir.mkdir(parents=True)
        (plugin_dir / "RetroSharp.Sdk.Plugins.AI.csproj").write_text("<Project />")
        (plugin_dir / "AIPlugin.cs").write_text("// plugin")
        sln = self.repo / "RetroSharp.sln"
        sln.write_text(
            sln.read_text()
            + '\nProject("{0}") = "RetroSharp.Sdk.Plugins.AI", "src\\RetroSharp.Sdk.Plugins.AI\\RetroSharp.Sdk.Plugins.AI.csproj", "{4}"\nEndProject\n'
        )
        manifest = self.repo / "samples" / "manifest.json"
        data = json.loads(manifest.read_text())
        data["samples"].append(
            {
                "id": "ai-sample",
                "path": "samples/ai-sample/ai.retrosharp.json",
                "targets": ["gb"],
                "pluginProjects": ["src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj"],
            }
        )
        manifest.write_text(json.dumps(data))

        projects = diff_roms.suite.load_projects(self.repo)
        plugin_projects = diff_roms.manifest_plugin_projects(self.repo)
        self.assertEqual({"RetroSharp.Sdk.Plugins.AI"}, plugin_projects)
        self.assertFalse(diff_roms.can_change_roms(projects)("src/RetroSharp.Sdk.Plugins.AI/AIPlugin.cs"))
        self.assertTrue(diff_roms.can_change_roms(projects, plugin_projects)("src/RetroSharp.Sdk.Plugins.AI/AIPlugin.cs"))


class RomSelectionTests(unittest.TestCase):
    """Which games and samples diff_roms.main builds at each side, and compares, for a change in the working tree of a
    checkout of tool_repo() (games game and other, sample sprite-draw) that also commits the files of READS, an SDK file and a
    README of sprite-draw, with build_all.main stubbed to write each selected ROM and the record of the files READS
    says it was built from."""

    READS = {"game": ["games/game/game.rcs", "games/shared/pilot/hero.png"],
             "other": ["games/other/other.rcs", "games/other/assets/tiles.png", "games/shared/pilot/hero.png"],
             "sprite-draw": ["samples/sprite-draw/sprite.rcs", "samples/sprite-draw/hero.png",
                             "games/other/assets/tiles.png"]}

    def setUp(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.repo = tool_repo(directory / "repo")
        self.work = directory / "work"
        self.enterContext(mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(directory / "cache"),
                                                       diff_roms.suite.CORES_VARIABLE: str(directory / "cores")}))
        self.enterContext(mock.patch.object(diff_roms.suite, "stop_on_signals"))
        self.enterContext(mock.patch.object(diff_roms.build_all, "checkout_root", return_value=self.repo))
        self.enterContext(mock.patch.object(diff_roms.build_all, "main", side_effect=self.build))
        self.enterContext(mock.patch.object(diff_roms.build_all, "checkout_targets", return_value=TARGETS))
        self.enterContext(mock.patch.dict(TARGETS, {"md": build_all.Target("md", ".md", False, True)}))
        self.selections: list[list[str]] = []
        # The version of the records the stub writes; None writes none.
        self.version: int | None = build_all.INPUTS_VERSION
        for path in {*(path for paths in self.READS.values() for path in paths), "samples/sprite-draw/README.md",
                     "sdk/core/sprite.rcs"}:
            (self.repo / path).parent.mkdir(parents=True, exist_ok=True)
            (self.repo / path).write_text("base")
        git = ["git", "-c", "user.name=t", "-c", "user.email=t@t"]
        for command in (["add", "."], ["commit", "-q", "-m", "files"], ["update-ref", "refs/remotes/origin/master", "HEAD"]):
            subprocess.run([*git, *command], cwd=self.repo, check=True, capture_output=True)

    def build(self, argv: list[str]) -> int:
        """Records the selection a side builds, and writes its ROMs, each with its record of self.version."""
        selection = argv[:argv.index("--jobs")]
        self.selections.append(selection)
        ids = [argument for argument in selection if argument != "--target" and argument not in TARGETS]
        target = selection[selection.index("--target") + 1] if "--target" in selection else None
        repo, out = (Path(argv[argv.index(option) + 1]) for option in ("--repo", "--out"))
        for rom in build_all.select_builds(repo, ids, target, TARGETS):
            rom.rom(out).parent.mkdir(parents=True, exist_ok=True)
            rom.rom(out).write_text("rom")
            catalog = out / rom.kind / (rom.name + ".ai-catalog")
            catalog.mkdir()
            (catalog / "companion.md").write_text("prompt")
            if self.version is not None:
                rom.inputs(out).write_text(json.dumps({"version": self.version, "inputs": self.READS[rom.id]}))
        return 0

    def run_on(self, *paths: str, arguments: tuple[str, ...] = ()) -> tuple[int, str]:
        """Writes each path in the working tree and runs diff_roms.main; returns its exit and its output."""
        for path in paths:
            (self.repo / path).parent.mkdir(parents=True, exist_ok=True)
            (self.repo / path).write_text("changed")
        with contextlib.redirect_stdout(io.StringIO()) as output:
            code = diff_roms.main(["--out", str(self.work), *arguments])
        return code, output.getvalue()

    def test_a_change_to_one_samples_files_builds_the_base_whole_and_compares_only_that_sample(self) -> None:
        code, output = self.run_on("samples/sprite-draw/sprite.rcs", "samples/sprite-draw/README.md",
                                   "src/RetroSharp.Cli.Tests/SpriteDrawTests.cs")

        self.assertEqual(0, code, output)
        self.assertEqual([[], ["sprite-draw"]], self.selections)
        self.assertIn("Comparing only sprite-draw: of the merge base's ROMs, only theirs were built from a file the "
                      "change touches, so no other ROM can differ.", output)
        self.assertIn("ROM diff: 2 unchanged\n", output)

    def test_a_change_to_files_of_a_sample_no_rom_read_builds_only_the_merge_base_and_has_nothing_to_check(self) -> None:
        code, output = self.run_on("samples/sprite-draw/README.md")

        self.assertEqual((diff_roms.NOTHING_TO_CHECK, [[]]), (code, self.selections), output)
        self.assertIn("Nothing to check: no ROM of the merge base was built from a file the change touches, and each "
                      "one a ROM could be built from is a file of a game or sample the change edits in place, so no ROM "
                      "can differ and the working tree is not built.", output)

    def test_a_change_to_two_entries_files_builds_both(self) -> None:
        code, output = self.run_on("games/game/game.rcs", "samples/sprite-draw/hero.png")

        self.assertEqual(0, code, output)
        self.assertEqual([[], ["game", "sprite-draw"]], self.selections)

    def test_a_change_to_a_file_another_entrys_rom_also_reads_builds_both(self) -> None:
        self.run_on("games/other/assets/tiles.png")

        self.assertEqual([[], ["other", "sprite-draw"]], self.selections)

    def test_a_narrowed_target_builds_only_the_ids_with_a_rom_for_it(self) -> None:
        self.run_on("games/shared/pilot/hero.png", arguments=("--target", "gb"))

        self.assertEqual([["--target", "gb"], ["game", "--target", "gb"]], self.selections)

    def test_a_change_that_also_touches_the_sdk_builds_everything_and_names_the_path(self) -> None:
        code, output = self.run_on("samples/sprite-draw/sprite.rcs", "sdk/core/sprite.rcs")

        self.assertEqual(0, code, output)
        self.assertEqual([[], []], self.selections)
        self.assertIn("Comparing every ROM: no record of the files the merge base's ROMs were built from names "
                      "sdk/core/sprite.rcs, as none names a file of the CLI, of the default SDK, a manifest or a file "
                      "the change adds or deletes, so any ROM may differ.", output)
        self.assertIn("ROM diff: 6 unchanged\n", output)

    def test_a_file_a_change_adds_to_a_samples_directory_builds_everything(self) -> None:
        self.run_on("samples/sprite-draw/hero.gb.png")

        self.assertEqual([[], []], self.selections)

    def test_a_file_of_a_sample_no_rom_read_that_the_change_deletes_builds_everything(self) -> None:
        (self.repo / "samples/sprite-draw/README.md").unlink()

        self.run_on()

        self.assertEqual([[], []], self.selections)

    def test_a_change_to_a_manifest_builds_everything(self) -> None:
        manifest = self.repo / "samples" / "manifest.json"
        manifest.write_text(manifest.read_text() + "\n")

        self.run_on()

        self.assertEqual([[], []], self.selections)

    def test_a_change_that_also_touches_the_cli_builds_everything(self) -> None:
        self.run_on("samples/sprite-draw/sprite.rcs", "src/RetroSharp.Core/RetroSharp.Core.csproj")

        self.assertEqual([[], []], self.selections)

    def test_a_merge_base_whose_roms_carry_no_record_builds_everything_and_says_why(self) -> None:
        self.version = None

        _, output = self.run_on("samples/sprite-draw/sprite.rcs")

        self.assertEqual([[], []], self.selections)
        self.assertIn("Comparing every ROM: the merge base's ROMs carry no record, of version 1, of the files they "
                      "were built from.", output)

    def test_a_merge_base_whose_records_are_of_another_version_builds_everything(self) -> None:
        self.version = build_all.INPUTS_VERSION + 1

        _, output = self.run_on("samples/sprite-draw/sprite.rcs")

        self.assertEqual([[], []], self.selections)
        self.assertIn("carry no record, of version 1,", output)

    def test_ids_given_are_built_as_given(self) -> None:
        self.run_on("samples/sprite-draw/sprite.rcs", arguments=("other",))

        self.assertEqual([["other"], ["other"]], self.selections)

    def test_ids_given_compare_every_rom_both_sides_built_when_the_change_drops_a_target_of_theirs(self) -> None:
        manifest = self.repo / "games" / "manifest.json"
        manifest.write_text(manifest.read_text().replace('"targets": ["gb", "gg"]', '"targets": ["gg"]'))

        _, output = self.run_on(arguments=("game",))

        self.assertIn("games/game.gb: removed", output)


class StoppedToolTests(unittest.TestCase):
    """diff_roms.py and probe.py, stopped by SIGTERM while they work on the merge base, as issue.py checks stops them."""

    def setUp(self) -> None:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.repo = tool_repo(directory / "repo")
        # A change a ROM is built from, so that diff_roms.py builds.
        (self.repo / "games" / "game" / "game.rcs").write_text("changed game")
        self.probes = directory / "probes"
        self.probes.mkdir()
        (self.probes / "probe.rcs").write_text("probe")
        bin = directory / "bin"
        bin.mkdir()
        (bin / "dotnet").write_text(FAKE_DOTNET)
        (bin / "dotnet").chmod(0o755)
        self.directory = directory

    def stop(self, block_at: str, *command: str) -> tuple[Path, str]:
        """Runs the tool with a cache and a temporary directory of its own, stops it where block_at says, and returns
        the run's directory and output."""
        run = Path(tempfile.mkdtemp(dir=self.directory))
        (run / "tmp").mkdir()
        blocked = run / "blocked"
        environment = {**os.environ, "PATH": f"{self.directory / 'bin'}:{os.environ['PATH']}", "TMPDIR": str(run / "tmp"),
                       "XDG_CACHE_HOME": str(run / "cache"), "BLOCKED": str(blocked), "BLOCK_AT": block_at, "RUNS": str(run / "runs"),
                       # A budget of cores of its own, so that the tool never waits for the machine's.
                       diff_roms.suite.CORES_VARIABLE: str(run / "cores")}
        tool = subprocess.Popen([sys.executable, *command, "--jobs", "1"], cwd=self.repo, env=environment,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        self.addCleanup(tool.kill)
        waits.until(blocked.exists, tool, f"the point {block_at} names")
        tool.send_signal(signal.SIGTERM)
        output, _ = tool.communicate()
        return run, output

    def test_a_stopped_tool_leaves_no_checkout_and_no_unpublished_build_and_starts_no_queued_run(self) -> None:
        for name, command in (("diff_roms", ["tools/roms/diff_roms.py"]), ("probe", ["tools/agent/probe.py", "--base", str(self.probes)])):
            # Stopped at the merge base's CLI build, no CLI ran; stopped at the first CLI run, only that one ran.
            for block_at, expected_runs in (("cli", 0), ("run", 1)):
                with self.subTest(f"{name} stopped at {block_at}"):
                    run, output = self.stop(block_at, *command)

                    worktrees = subprocess.run(["git", "worktree", "list", "--porcelain"], cwd=self.repo, capture_output=True, text=True).stdout
                    self.assertEqual(1, worktrees.count("worktree "), output)
                    self.assertEqual([], list((run / "tmp").iterdir()), output)
                    self.assertEqual([], [path.name for path in (run / "cache").rglob("building-*")], output)
                    runs = (run / "runs").read_text().splitlines() if (run / "runs").exists() else []
                    self.assertEqual(expected_runs, len(runs), output)

if __name__ == "__main__":
    unittest.main()
