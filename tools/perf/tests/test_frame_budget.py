from __future__ import annotations

import argparse
import contextlib
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

from tools.perf import frame_budget
from tools.roms import build_all
from tools.roms.tests.test_roms import TARGETS, checkout, private_checkout


ROOT = Path(__file__).resolve().parents[3]


class SelectionTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = checkout(Path(directory.name))

    def test_every_game_is_measured_by_default_and_samples_only_by_name(self) -> None:
        names = {f"{build.kind}/{build.name}" for build in frame_budget.select(self.repo, [], None, TARGETS)}

        self.assertEqual({"games/game.gb", "games/game.gg", "games/other.nes", "games/other.gg"}, names)
        self.assertEqual(
            {"samples/sprite-draw.nes"},
            {f"{build.kind}/{build.name}" for build in frame_budget.select(self.repo, ["sprite-draw"], ["nes"], TARGETS)})

    def test_targets_narrow_the_selection(self) -> None:
        builds = frame_budget.select(self.repo, ["game", "other"], ["gb", "nes"], TARGETS)

        self.assertEqual({"games/game.gb", "games/other.nes"}, {f"{build.kind}/{build.name}" for build in builds})

    def test_the_default_script_ships_with_the_tool(self) -> None:
        self.assertTrue(frame_budget.DEFAULT_SCRIPT.is_file())
        self.assertEqual(
            ["--script", "s.json", "--profile", "--profile-steps", "5", "--no-input-check"],
            frame_budget.tool_options(Path("s.json"), False, 5, True))


class BenchmarkTests(unittest.TestCase):
    """The frozen copies of benchmarks/: selected by name, played with their own scripts, never by default."""

    def test_every_benchmark_is_measured_on_every_target_it_declares(self) -> None:
        builds = frame_budget.select_benchmarks(ROOT, [], None, TARGETS)
        declared = json.loads((ROOT / "benchmarks" / "manifest.json").read_text())["benchmarks"]

        self.assertEqual(
            {(entry["id"], target) for entry in declared for target in entry["targets"]},
            {(build.id, build.target.id) for build in builds})
        self.assertEqual(sum(len(entry["targets"]) for entry in declared), len(builds))
        self.assertTrue(all(build.kind == "benchmarks" for build in builds))
        runner = frame_budget.select_benchmarks(ROOT, ["runner"], ["gb"], TARGETS)
        self.assertEqual([ROOT / "benchmarks" / "runner" / "runner.retrosharp.json"], [build.source for build in runner])
        self.assertEqual(Path("out/benchmarks/runner.gb"), runner[0].rom(Path("out")))

    def test_an_unknown_benchmark_is_named(self) -> None:
        with self.assertRaisesRegex(frame_budget.build_all.UnknownIds, "Unknown benchmark"):
            frame_budget.select_benchmarks(ROOT, ["push-box"], None, TARGETS)

    def test_a_benchmark_plays_its_own_script_unless_one_is_given(self) -> None:
        runner = frame_budget.select_benchmarks(ROOT, ["runner"], ["nes"], TARGETS)[0]
        game = build_all.RomBuild("games", "runner", TARGETS["nes"], Path("runner.rcs"))

        self.assertEqual(ROOT / "benchmarks" / "runner" / "script.json", frame_budget.script_for(ROOT, runner, None))
        self.assertEqual(frame_budget.DEFAULT_SCRIPT, frame_budget.script_for(ROOT, game, None))
        self.assertEqual(Path("s.json").resolve(), frame_budget.script_for(ROOT, runner, Path("s.json")))

    def test_write_baseline_needs_benchmarks_their_own_scripts_and_no_comparison(self) -> None:
        with mock.patch.object(frame_budget.build_all, "build_cli") as build_cli, mock.patch("sys.stderr") as stderr:
            self.assertEqual(2, frame_budget.main(["--write-baseline"]))
            self.assertEqual(2, frame_budget.main(["--benchmarks", "--write-baseline", "--compare", "origin/master"]))
            self.assertEqual(2, frame_budget.main(["--benchmarks", "runner", "--write-baseline", "--script", "tools/perf/default-script.json"]))

        build_cli.assert_not_called()
        self.assertIn("with neither --compare nor --script", "".join(str(call.args[0]) for call in stderr.write.call_args_list))


class WorkDirectoryTests(unittest.TestCase):
    def test_a_run_empties_only_its_own_outputs(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            for side in ("head", "base"):
                (work / side / "games").mkdir(parents=True)
                (work / side / "games" / "old.gb").write_bytes(b"rom")
            (work / "notes.txt").write_text("keep me")

            frame_budget.prepare_work(work)

            self.assertEqual(["notes.txt"], sorted(path.name for path in work.iterdir()))

    def test_a_ref_without_a_merge_base_stops_before_building(self) -> None:
        with mock.patch.object(frame_budget.build_all, "build_cli") as build_cli, \
                mock.patch("sys.stderr") as stderr:
            status = frame_budget.main(["--benchmarks", "runner", "--target", "gb", "--compare", "no-such-ref-for-frame-budget"])

        self.assertEqual(2, status)
        build_cli.assert_not_called()
        self.assertIn("Cannot compare with 'no-such-ref-for-frame-budget'",
                      "".join(str(call.args[0]) for call in stderr.write.call_args_list))


class BaseSourceTests(unittest.TestCase):
    """The base compiler builds the working tree's game, or the base's own when it cannot."""

    def setUp(self) -> None:
        self.directory = tempfile.TemporaryDirectory()
        self.repo = Path(self.directory.name) / "repo"
        self.base = Path(self.directory.name) / "base"
        for checkout in (self.repo, self.base):
            (checkout / "games" / "game").mkdir(parents=True)
            (checkout / "games" / "game" / "game.rcs").write_text("void Main() { }\n")
        self.build = build_all.RomBuild("games", "game", TARGETS["gb"], self.repo / "games" / "game" / "game.rcs")
        self.compiled: list[Path] = []
        # The record of the files the working tree's build read, by repository path, and the paths the working tree
        # changes since the base: together they say whether it changes the game.
        self.inputs = Path(self.directory.name) / "game.gb.inputs.json"
        self.reads(["games/game/game.rcs", "sdk/walk.rcs"])
        self.changed: set[str] = set()

    def tearDown(self) -> None:
        self.directory.cleanup()

    def reads(self, paths: list[str]) -> None:
        self.inputs.write_text(json.dumps({"version": build_all.INPUTS_VERSION, "inputs": paths}))

    def compile_base(self, accepts) -> frame_budget.Side:
        def compile_rom(repo, cli, out, build, options, plugin_manifests=None):
            self.compiled.append(build.source)
            if not accepts(build.source):
                return f"FAILED {build.name}"
            build.rom(out).write_bytes(b"rom")
            return None

        # The script imports build_all by its own path: patch the module it uses.
        with mock.patch.object(frame_budget.build_all, "compile_rom", compile_rom), \
                mock.patch.object(frame_budget.build_all, "supported_options", lambda repo: set()):
            return frame_budget.compile_base_side(self.base, ["cli"], self.base / "out", self.build, self.repo, {}, self.inputs,
                                                 self.changed)

    def test_the_working_tree_game_is_built_with_the_base_compiler_when_it_compiles(self) -> None:
        side = self.compile_base(lambda source: True)

        self.assertIsNone(side.error)
        self.assertEqual(frame_budget.WORKING_TREE, side.source)
        self.assertEqual([self.repo / "games" / "game" / "game.rcs"], self.compiled)

    def test_the_base_game_is_used_when_the_working_tree_game_does_not_compile(self) -> None:
        side = self.compile_base(lambda source: self.base in source.parents)

        self.assertIsNone(side.error)
        self.assertEqual(frame_budget.BASE_OWN, side.source)
        self.assertEqual(self.base / "games" / "game" / "game.rcs", self.compiled[-1])

    def test_private_comparison_uses_the_same_game_and_each_compilers_own_packages(self) -> None:
        private = private_checkout(self.repo.parent / "private")
        with mock.patch.dict(os.environ, {"RETROSHARP_PRIVATE_DIR": str(private)}):
            head, = frame_budget.select(self.repo, ["game"], ["gb"], TARGETS)
        self.assertEqual((self.repo / "sdk/AI",), head.library_paths)
        self.assertEqual((self.repo / "src/AI/AI.csproj",), head.plugin_projects)
        self.build = frame_budget.in_checkout(head, self.base, self.repo)
        self.assertEqual((self.base / "sdk/AI",), self.build.library_paths)
        self.assertEqual((self.base / "src/AI/AI.csproj",), self.build.plugin_projects)
        self.assertIsNone(self.compile_base(lambda source: True).error)
        self.assertEqual([private / "games/alternate.rcs"], self.compiled)

    def test_a_changed_game_the_base_does_not_compile_is_an_error(self) -> None:
        self.changed = {"games/game/game.rcs"}

        side = self.compile_base(lambda source: False)

        self.assertIsNone(side.rom)
        self.assertIn("the base's own game does not compile with the base compiler", side.error)
        self.assertEqual([self.base / "games" / "game" / "game.rcs"], self.compiled)

    def test_a_change_outside_the_games_and_samples_leaves_the_working_tree_game(self) -> None:
        # The base side already builds with the base's own SDK: a change to it is not a change to the game.
        self.changed = {"sdk/walk.rcs", "games/other/other.rcs"}

        side = self.compile_base(lambda source: True)

        self.assertEqual(frame_budget.WORKING_TREE, side.source)
        self.assertEqual([self.repo / "games" / "game" / "game.rcs"], self.compiled)

    def test_a_working_tree_build_without_a_record_of_its_inputs_leaves_the_working_tree_game(self) -> None:
        self.changed = {"games/game/game.rcs"}
        self.inputs.unlink()

        self.assertEqual(frame_budget.WORKING_TREE, self.compile_base(lambda source: True).source)

    def test_a_benchmark_the_base_does_not_compile_is_not_replaced_by_the_base_copy(self) -> None:
        self.build = build_all.RomBuild("benchmarks", "game", TARGETS["gb"], self.repo / "games" / "game" / "game.rcs")

        side = self.compile_base(lambda source: self.base in source.parents)

        self.assertIsNone(side.rom)
        self.assertIn("the benchmark game does not compile with the base compiler", side.error)
        self.assertEqual([self.repo / "games" / "game" / "game.rcs"], self.compiled)

    def test_a_game_neither_side_compiles_is_an_error(self) -> None:
        side = self.compile_base(lambda source: False)

        self.assertIsNone(side.rom)
        self.assertIn("compiles neither from the working tree nor from the base", side.error)


class PluginTests(unittest.TestCase):
    """A sample that names an SDK plugin and a library is compiled with the package the plugin's project stages and
    the library, on each side the plugin built from that side's checkout and that checkout's library (#4498)."""

    def setUp(self) -> None:
        self.directory = tempfile.TemporaryDirectory()
        self.repo = Path(self.directory.name) / "repo"
        self.base = Path(self.directory.name) / "base"
        self.plugin = Path("src") / "Plugin" / "Plugin.csproj"
        self.library = Path("sdk") / "Library"
        for checkout in (self.repo, self.base):
            (checkout / "samples" / "sample").mkdir(parents=True)
            (checkout / "samples" / "sample" / "sample.rcs").write_text("void Main() { }\n")
        self.build = build_all.RomBuild(
            "samples", "sample", TARGETS["gb"], self.repo / "samples" / "sample" / "sample.rcs",
            library_paths=(self.repo / self.library,), plugin_projects=(self.repo / self.plugin,))
        self.manifests: list[dict[Path, Path] | None] = []
        self.libraries: list[tuple[Path, ...]] = []
        self.sources: list[Path] = []

    def tearDown(self) -> None:
        self.directory.cleanup()

    def sides(self, changed: tuple[str, ...] = (), *, broken_meter: Path | None = None) -> frame_budget.Measurement:
        """Builds both sides, the working tree changing the `changed` paths since the base."""
        def compile_rom(repo, cli, out, build, options, plugin_manifests=None):
            self.manifests.append(plugin_manifests)
            self.libraries.append(build.library_paths)
            self.sources.append(build.source)
            build.rom(out).parent.mkdir(parents=True, exist_ok=True)
            build.rom(out).write_bytes(b"rom")
            build.inputs(out).write_text(json.dumps({"version": build_all.INPUTS_VERSION, "inputs": ["samples/sample/sample.rcs"]}))
            return None

        def build_plugins(checkout, builds):
            return {project: checkout / "staged" / "retrosharp-package.json" for build in builds for project in build.plugin_projects}

        @contextlib.contextmanager
        def detached_checkout(repo, commit):
            yield self.base

        def build_tool(checkout, *args):
            if checkout == broken_meter:
                return None
            tool = checkout / "measure.py"
            tool.write_text("import json\nfrom pathlib import Path\nname = Path(__file__).parent.name\n"
                            "print(json.dumps({'tool': name, 'warmupPictures': [name], 'steps': []}))\n")
            return [sys.executable, str(tool)]

        measurement = frame_budget.Measurement(game="sample", target="gb")
        with mock.patch.object(frame_budget.build_all, "compile_rom", compile_rom), \
                mock.patch.object(frame_budget.build_all, "build_cli", lambda checkout: ["cli"]), \
                mock.patch.object(frame_budget.build_all, "build_assembly", build_tool), \
                mock.patch.object(frame_budget.build_all, "build_plugins", build_plugins), \
                mock.patch.object(frame_budget.build_all, "detached_checkout", detached_checkout), \
                mock.patch.object(frame_budget.suite, "changed_paths", lambda repo, reference: list(changed)), \
                mock.patch.object(frame_budget.build_all, "supported_options", lambda repo: set()):
            args = argparse.Namespace(jobs=1, profile=False, profile_steps=None, no_input_check=False)
            tool = frame_budget.build_and_measure(self.repo, ["cli"], self.repo / "work", [self.build], [measurement], "base", args)
        self.assertIsNotNone(tool)
        return measurement

    def test_each_side_reads_its_rom_with_the_meter_that_understands_its_marks(self) -> None:
        measurement = self.sides()

        self.assertIsNone(measurement.head.error)
        self.assertIsNone(measurement.base.error)
        # The working tree's meter draws the pictures of both.
        self.assertEqual({"tool": "repo", "warmupPictures": ["repo"], "steps": []}, json.loads(measurement.head.report.read_text()))
        self.assertEqual({"tool": "base", "warmupPictures": ["repo"], "steps": []}, json.loads(measurement.base.report.read_text()))

    def test_a_base_meter_that_does_not_build_leaves_the_working_tree_measurement(self) -> None:
        measurement = self.sides(broken_meter=self.base)

        self.assertIn("frame budget tool", measurement.base.error)
        self.assertIsNone(measurement.base.report)
        self.assertEqual("repo", json.loads(measurement.head.report.read_text())["tool"])

    def test_each_side_compiles_the_sample_with_its_own_build_of_the_plugin(self) -> None:
        measurement = self.sides()

        self.assertIsNone(measurement.head.error)
        self.assertIsNone(measurement.base.error)
        self.assertEqual(
            [{self.repo / self.plugin: self.repo / "staged" / "retrosharp-package.json"},
             {self.base / self.plugin: self.base / "staged" / "retrosharp-package.json"}],
            self.manifests)

    def test_each_side_compiles_the_sample_with_its_own_checkout_of_the_library(self) -> None:
        measurement = self.sides()

        self.assertIsNone(measurement.base.error)
        self.assertEqual([(self.repo / self.library,), (self.base / self.library,)], self.libraries)

    def test_a_sample_the_working_tree_changes_is_built_from_the_base_source_on_the_base_side(self) -> None:
        unchanged = self.sides()
        self.assertEqual(frame_budget.WORKING_TREE, unchanged.base.source)
        self.sources.clear()

        changed = self.sides(changed=("samples/sample/sample.rcs",))

        self.assertEqual(frame_budget.BASE_CHANGED, changed.base.source)
        self.assertEqual([self.repo / "samples" / "sample" / "sample.rcs", self.base / "samples" / "sample" / "sample.rcs"],
                         self.sources)


class CompareTests(unittest.TestCase):
    """What the script hands the tool's compare command: each side's report, beside its ROM, and the plan naming them."""

    def test_a_measured_side_keeps_its_report_beside_its_rom_and_a_failed_one_its_error(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            fake = Path(directory) / "tool.py"
            fake.write_text("import sys\n"
                            "if '--rom' not in sys.argv: sys.exit('no ROM')\n"
                            "print('{\"target\": \"gb\"}')\n")
            side = frame_budget.Side(rom=Path(directory) / "game.gb")

            frame_budget.measure([sys.executable, str(fake)], "gb", side, [])

            self.assertEqual(Path(directory) / "game.gb.frame-budget.json", side.report)
            self.assertEqual('{"target": "gb"}\n', side.report.read_text())
            failed = frame_budget.Side(rom=Path(directory) / "game.gb")
            frame_budget.measure([sys.executable, "-c", "import sys; sys.exit('Two frame waits ended 100 cycles apart.')"],
                                 "gb", failed, [])
            self.assertIsNone(failed.report)
            self.assertEqual("Two frame waits ended 100 cycles apart.", failed.error)

    def test_the_working_trees_tool_draws_the_bases_pictures_and_leaves_its_other_numbers(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            def tool(name: str, body: str) -> list[str]:
                path = Path(directory) / name
                path.write_text(body)
                return [sys.executable, str(path)]

            def report(cycles: int, first: int) -> dict:
                return {"warmupPictures": [first], "lateSteps": [cycles],
                        "steps": [{"cycles": cycles, "picture": first + 1}, {"cycles": cycles, "picture": 2**64 - first}]}

            base = frame_budget.Side(rom=Path(directory) / "game.gb")
            measurement = frame_budget.Measurement("game", "gb", base=base)
            frame_budget.measure(tool("base.py", f"print({json.dumps(json.dumps(report(100, 1)))})"), "gb", base, [])

            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                frame_budget.redraw(tool("old.py", "import sys; sys.exit('no marks')"), measurement)
            self.assertEqual(report(100, 1), json.loads(base.report.read_text()))
            self.assertIn("cannot play the base's ROM", stderr.getvalue())
            self.assertIn("no marks", stderr.getvalue())

            frame_budget.redraw(tool("head.py", f"print({json.dumps(json.dumps(report(999, 7)))})"), measurement)
            redrawn = report(100, 7)
            self.assertEqual(redrawn, json.loads(base.report.read_text()))

    def test_the_plan_names_each_sides_report_source_and_error(self) -> None:
        measurement = frame_budget.Measurement(
            "game", "gb", frame_budget.Side(rom=Path("/w/game.gb"), report=Path("/w/game.gb.frame-budget.json")),
            script=Path("/s.json"))
        measurement.base = frame_budget.Side(source=frame_budget.BASE_CHANGED, error="FAILED")

        plan = frame_budget.plan_of(Path("/repo"), [measurement], "origin/master", None, False)

        self.assertEqual({
            "repository": "/repo", "compare": "origin/master", "script": str(frame_budget.DEFAULT_SCRIPT), "benchmarks": False,
            "measurements": [{
                "game": "game", "target": "gb", "script": "/s.json",
                "head": {"source": "workingTree", "error": None, "report": "/w/game.gb.frame-budget.json"},
                "base": {"source": "baseChanged", "error": "FAILED", "report": None}}]}, plan)
        self.assertIsNone(frame_budget.plan_of(Path("/repo"), [], None, None, False)["compare"])

    def test_a_side_that_did_not_build_or_a_failed_comparison_fails_the_run_with_2(self) -> None:
        built = frame_budget.Measurement("game", "gb", frame_budget.Side(rom=Path("game.gb")))
        unbuilt = frame_budget.Measurement("game", "gb", frame_budget.Side(rom=Path("game.gb")))
        unbuilt.base = frame_budget.Side(error="FAILED")

        self.assertEqual(0, frame_budget.status_of([built], 0))
        self.assertEqual(1, frame_budget.status_of([built], 1))
        self.assertEqual(2, frame_budget.status_of([built], 3))
        self.assertEqual(2, frame_budget.status_of([built, unbuilt], 1))

    def test_frozen_benchmarks_name_no_script_unless_one_is_given(self) -> None:
        # No script: each benchmark plays its own, and the tool holds it to its limits.
        self.assertIsNone(frame_budget.plan_of(ROOT, [], None, None, True)["script"])
        self.assertEqual(str(Path("s.json").resolve()), frame_budget.plan_of(ROOT, [], None, Path("s.json"), True)["script"])


if __name__ == "__main__":
    unittest.main()
