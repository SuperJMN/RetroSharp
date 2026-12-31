from __future__ import annotations

import argparse
import contextlib
import fcntl
import io
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
from typing import NamedTuple
import unittest
from unittest import mock

from tools.test import suite, waits


ROOT = Path(__file__).resolve().parents[3]
PROJECTS = suite.load_projects(ROOT)
MANIFESTS = suite.load_manifests(ROOT)
EVERY_TEST_PROJECT = {name for name, project in PROJECTS.items() if project.is_test}


def selected(*paths: str) -> set[str]:
    return set(suite.select_tests(list(paths), PROJECTS, MANIFESTS))


class FocusSelectionTests(unittest.TestCase):
    def test_a_target_selects_the_tests_that_reference_it_and_no_others(self) -> None:
        tests = selected("src/RetroSharp.Z80Family/Z80Emitter.cs")

        self.assertIn("RetroSharp.Z80Family.Tests", tests)
        self.assertIn("RetroSharp.MasterSystem.Tests", tests)
        self.assertNotIn("RetroSharp.Parser.Tests", tests)
        self.assertNotIn("RetroSharp.Core.Tests", tests)

    def test_a_test_project_change_selects_that_project(self) -> None:
        self.assertIn("RetroSharp.Core.Tests", selected("src/RetroSharp.Core.Tests/AnyTests.cs"))

    def test_a_folder_a_project_file_includes_belongs_to_that_project(self) -> None:
        tests = selected("sdk/RetroSharp.Portable2D/src/camera.rcs")

        self.assertIn("RetroSharp.Cli.Tests", tests)
        self.assertIn("RetroSharp.GameBoy.Tests", tests)
        self.assertNotIn("RetroSharp.Parser.Tests", tests)

    def test_a_linked_test_support_file_selects_only_the_projects_that_link_it(self) -> None:
        tests = selected("src/RetroSharp.TestSupport/RuntimeArithmeticCostCases.cs")

        self.assertLessEqual({"RetroSharp.Cli.Tests", "RetroSharp.GameBoy.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.NES.Tests"}, tests)
        self.assertNotIn("RetroSharp.Core.Tests", tests)
        self.assertNotIn("RetroSharp.Parser.Tests", tests)

    def test_documents_select_only_the_tests_that_read_them(self) -> None:
        self.assertEqual(set(), selected("CONTRIBUTING.md", "docs/history/ActorFrameworkRoadmap.md", "tools/vscode/package.json"))
        # The flow's production code, which the Architecture tests count.
        self.assertEqual(set(), selected("AGENTS.md", ".claude/settings.json", ".claude/skills/issue/SKILL.md"))
        flow = ["tools/agent/batch.py", "tools/agent/issue.py", "tools/test/suite.py", "tools/roms/diff_roms.py", "tools/perf/frame_budget.py"]
        self.assertEqual([{"RetroSharp.Architecture.Tests"}] * len(flow), [selected(path) for path in flow])
        self.assertEqual({"RetroSharp.Architecture.Tests"}, selected("docs/AgentWorkflow.md"))
        self.assertEqual({"RetroSharp.Architecture.Tests"}, selected("docs/RetroSharp.Language.md"))
        self.assertEqual({"RetroSharp.Architecture.Tests", "RetroSharp.Cli.Tests"}, selected("docs/Portable2DSdk.md"))

    def test_a_document_the_cli_embeds_selects_the_cli_tests_but_not_the_projects_that_depend_on_it(self) -> None:
        tests = selected("docs/GuideExamples.md")

        self.assertIn("RetroSharp.Cli.Tests", tests)
        self.assertNotIn("RetroSharp.GameBoy.Tests", tests)

    def test_readmes_of_samples_select_only_the_manifest_checks(self) -> None:
        self.assertEqual({"RetroSharp.Core.Tests"}, selected("samples/sprite-draw/README.md"))
        self.assertEqual(set(), selected("games/push-box/README.md", "validation/fixtures/kinematic-controller-v1/README.md"))
        self.assertIn("RetroSharp.Cli.Tests", selected("templates/RetroSharp.Templates/content/basic/README.md"))

    def test_games_select_no_test(self) -> None:
        # Tests play the frozen copies in benchmarks/ and validation/fixtures/, never the games themselves.
        self.assertEqual(
            set(),
            selected("games/runner/src/main.rcs", "games/push-box/assets/data/levels.immutable.json", "games/emberwick/src/main.rcs"),
        )

    def test_shared_emberwick_sample_assets_select_the_ai_host_tests(self) -> None:
        self.assertIn("RetroSharp.AI.Host.Tests", selected("samples/shared/emberwick/assets/maps/world.tmj"))

    def test_build_wide_files_and_unknown_paths_select_everything(self) -> None:
        self.assertEqual(EVERY_TEST_PROJECT, selected("global.json"))
        self.assertEqual(EVERY_TEST_PROJECT, selected("somewhere/new.txt"))

    def test_every_reason_is_reported(self) -> None:
        reasons = suite.select_tests(["samples/sprite-draw/src/main.rcs", "src/RetroSharp.GameBoy/Any.cs"], PROJECTS, MANIFESTS)

        self.assertEqual(["tests read samples/", "RetroSharp.GameBoy changed"], reasons["RetroSharp.GameBoy.Tests"])

    def test_templates_select_the_tests_that_create_projects_from_them(self) -> None:
        tests = selected("templates/RetroSharp.Templates/content/retrosharp-sdk-plugin/Plugin.cs")

        self.assertLessEqual({"RetroSharp.Cli.Tests", "RetroSharp.GameBoy.Tests"}, tests)

    def test_templates_select_the_tests_that_build_and_play_them(self) -> None:
        tests = selected("templates/RetroSharp.Templates/content/platformer/src/main.rcs")

        self.assertLessEqual({"RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.CrossTarget.Tests"}, tests)

    def test_sdk_sources_select_the_language_server_tests(self) -> None:
        self.assertIn("RetroSharp.LanguageServer.Tests", selected("sdk/RetroSharp.Portable2D/src/camera.rcs"))

    def test_any_source_selects_the_architecture_tests(self) -> None:
        self.assertIn("RetroSharp.Architecture.Tests", selected("src/RetroSharp.Parser/Any.cs"))
        self.assertIn("RetroSharp.Architecture.Tests", selected("src/RetroSharp.Core.Tests/AnyTests.cs"))

    def test_a_referenced_project_outside_the_solution_belongs_to_its_referrer(self) -> None:
        self.assertIn("RetroSharp.Cli.Tests", selected("src/RetroSharp.Sdk.Plugin.TestFixture/TestSdkPluginEntryPoint.cs"))

    def test_a_source_folder_no_project_owns_selects_everything(self) -> None:
        self.assertEqual(EVERY_TEST_PROJECT, selected("src/RetroSharp.Unknown/New.cs"))

    def test_sdk_libraries_select_the_tests_of_the_games_that_use_them(self) -> None:
        tests = selected("sdk/RetroSharp.Kinematics/src/controller.rcs")

        self.assertLessEqual({"RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.MasterSystem.Tests"}, tests)

    def test_the_frozen_benchmarks_run_for_their_data_the_sdk_and_the_compiler(self) -> None:
        benchmark = "RetroSharp.FrameBudget.Tests"

        # The targets' perception tests play the copies too, and the CLI tests build them.
        others = {"RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.Cli.Tests"}
        self.assertEqual({benchmark} | others, selected("benchmarks/runner/script.json", "benchmarks/runner-lift/src/main.rcs"))
        self.assertIn(benchmark, selected("sdk/RetroSharp.Kinematics/src/controller.rcs"))
        self.assertIn(benchmark, selected("sdk/RetroSharp.Portable2D/src/camera.rcs"))
        self.assertIn(benchmark, selected("src/RetroSharp.Z80Family/Z80Emitter.cs"))
        self.assertIn(benchmark, selected("src/RetroSharp.GameBoy/Any.cs"))

    def test_a_game_boy_or_nes_change_does_not_select_the_master_system_tests(self) -> None:
        self.assertNotIn("RetroSharp.MasterSystem.Tests", selected("src/RetroSharp.GameBoy/Any.cs", "src/RetroSharp.NES/Any.cs"))
        self.assertNotIn("RetroSharp.MasterSystem.Tests", selected("tools/perf/default-script.json"))

    def test_a_game_boy_change_does_not_select_the_nes_tests(self) -> None:
        tests = selected("src/RetroSharp.GameBoy/Any.cs")

        # The tests that compare both targets still run, from their own project.
        self.assertIn("RetroSharp.CrossTarget.Tests", tests)
        self.assertNotIn("RetroSharp.NES.Tests", tests)

    def test_nes_master_system_and_cli_changes_do_not_select_the_game_boy_tests(self) -> None:
        for path in ("src/RetroSharp.NES/Any.cs", "src/RetroSharp.MasterSystem/Any.cs", "src/RetroSharp.Cli/Any.cs"):
            with self.subTest(path=path):
                self.assertNotIn("RetroSharp.GameBoy.Tests", selected(path))
        self.assertNotIn("RetroSharp.Cli", PROJECTS["RetroSharp.GameBoy.Tests"].references)

    def test_single_target_samples_select_only_their_target_tests(self) -> None:
        gb_sample = selected("samples/tiled-gb-fast-diagonal/fast-diagonal.rcs")
        self.assertLessEqual({"RetroSharp.GameBoy.Tests", "RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests"}, gb_sample)
        self.assertNotIn("RetroSharp.NES.Tests", gb_sample)
        self.assertNotIn("RetroSharp.MasterSystem.Tests", gb_sample)
        self.assertNotIn("RetroSharp.CrossTarget.Tests", gb_sample)

        nes_sample = selected("samples/phase-banked-frame/phase-banked-frame.retrosharp.json")
        self.assertLessEqual({"RetroSharp.NES.Tests", "RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests"}, nes_sample)
        self.assertNotIn("RetroSharp.GameBoy.Tests", nes_sample)
        self.assertNotIn("RetroSharp.MasterSystem.Tests", nes_sample)
        self.assertNotIn("RetroSharp.CrossTarget.Tests", nes_sample)

    def test_subset_target_samples_select_only_their_targets_and_cross_target(self) -> None:
        gb_nes = selected("samples/audio-mixed-load/audio-mixed-load.retrosharp.json")
        self.assertLessEqual({"RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.CrossTarget.Tests", "RetroSharp.Cli.Tests"}, gb_nes)
        self.assertNotIn("RetroSharp.MasterSystem.Tests", gb_nes)

        nes_sms = selected("samples/executable-banking/executable-banking.rcs")
        self.assertLessEqual({"RetroSharp.NES.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.CrossTarget.Tests", "RetroSharp.Cli.Tests"}, nes_sms)
        self.assertNotIn("RetroSharp.GameBoy.Tests", nes_sms)

        gb_sms = selected("samples/music-switch/music-switch.rcs")
        self.assertLessEqual({"RetroSharp.GameBoy.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.CrossTarget.Tests", "RetroSharp.Cli.Tests"}, gb_sms)
        self.assertNotIn("RetroSharp.NES.Tests", gb_sms)

    def test_shared_sample_files_manifests_and_unregistered_samples_select_all_targets(self) -> None:
        all_targets = {"RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.CrossTarget.Tests"}
        for path in (
            "samples/manifest.json",
            "samples/shared/emberwick/assets/maps/world.tmj",
            "samples/unregistered-sample/main.rcs",
            "samples/sprite-draw/sprite.rcs",
        ):
            with self.subTest(path=path):
                self.assertLessEqual(all_targets, selected(path))

    def test_single_target_benchmarks_select_only_their_target_while_manifests_and_unknown_targets_select_all(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            write(root, {
                "benchmarks/manifest.json": json.dumps({
                    "benchmarks": [
                        {"id": "gb-only", "path": "benchmarks/gb-only/gb-only.retrosharp.json", "targets": ["gb"]},
                        {"id": "gg-only", "path": "benchmarks/gg-only/gg-only.retrosharp.json", "targets": ["gg"]},
                        {"id": "dual", "path": "benchmarks/dual/dual.retrosharp.json", "targets": ["gb", "nes"]},
                        {"id": "future", "path": "benchmarks/future/future.retrosharp.json", "targets": ["gb", "future-target"]},
                    ]
                }),
            })
            manifests = suite.load_manifests(root)

        def pick(*paths: str) -> set[str]:
            return set(suite.select_tests(list(paths), PROJECTS, manifests))

        self.assertEqual({"RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.GameBoy.Tests"}, pick("benchmarks/gb-only/src/main.rcs"))
        self.assertEqual({"RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.MasterSystem.Tests"}, pick("benchmarks/gg-only/script.json"))
        self.assertEqual({"RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests"}, pick("benchmarks/dual/src/main.rcs"))
        all_bench = {"RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.GameBoy.Tests", "RetroSharp.MasterSystem.Tests", "RetroSharp.NES.Tests"}
        self.assertEqual(all_bench, pick("benchmarks/manifest.json"))
        self.assertEqual(all_bench, pick("benchmarks/shared/common.rcs"))
        self.assertEqual(all_bench, pick("benchmarks/future/src/main.rcs"))

    def test_generated_code_performance_selects_frame_budget_and_not_game_boy(self) -> None:
        tests = selected("validation/generated-code-performance/baseline.tsv")
        self.assertEqual({"RetroSharp.FrameBudget.Tests", "RetroSharp.FunctionalAcceptance.Tests"}, tests)

    def test_the_sdk_frontend_tests_run_without_a_target(self) -> None:
        self.assertIn("RetroSharp.Sdk.Frontend.Tests", selected("src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs"))

        # Their project builds no target, so no target change runs them.
        for target in ("RetroSharp.NES", "RetroSharp.GameBoy", "RetroSharp.MasterSystem", "RetroSharp.Cli"):
            self.assertNotIn("RetroSharp.Sdk.Frontend.Tests", selected(f"src/{target}/Any.cs"), target)

    def test_the_cross_target_tests_run_for_the_data_they_read(self) -> None:
        for path in (
            "samples/cross-target-camera/camera.rcs",
            "validation/fixtures/world-activation-cross-target-v1/src/main.rcs",
            "sdk/RetroSharp.Portable2D/src/camera.rcs",
        ):
            self.assertIn("RetroSharp.CrossTarget.Tests", selected(path), path)

    def test_a_cs_path_that_builds_to_the_same_output_selects_only_the_tests_that_read_its_text(self) -> None:
        def cut_off(path: str) -> set[str]:
            return set(suite.select_tests([path], PROJECTS, MANIFESTS, cut_off={path}))

        self.assertEqual({"RetroSharp.Architecture.Tests"}, cut_off("src/RetroSharp.Language.Frontend/Binding/BoundTypes.Choice.cs"))
        self.assertEqual({"RetroSharp.Architecture.Tests"}, cut_off("src/RetroSharp.GameBoy.Tests/GameBoyRuntimeArithmeticCostTests.cs"))
        # The frozen SDK consumer edits the plugin's source as text.
        self.assertEqual({"RetroSharp.Architecture.Tests", "RetroSharp.Cli.Tests"}, cut_off("src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs"))
        self.assertEqual({"RetroSharp.Architecture.Tests"}, cut_off("src/RetroSharp.Sdk.Frontend/SdkResourceBinder.cs"))

    def test_every_runtime_data_entry_names_an_existing_test_project(self) -> None:
        short_names = {PROJECTS[name].short_name for name in EVERY_TEST_PROJECT}
        for prefix, names in suite.RUNTIME_DATA.items():
            for name in names:
                self.assertIn(name, short_names, prefix)


    def test_every_guard_names_a_test_of_a_test_project_that_a_change_to_its_source_selects(self) -> None:
        by_short_name = {project.short_name: name for name, project in PROJECTS.items() if not project.is_test}
        tests_by_short_name = {PROJECTS[name].short_name: name for name in EVERY_TEST_PROJECT}
        dependents = suite.reverse_closure(PROJECTS)
        for source, guards in suite.GUARDS.items():
            self.assertIn(source, by_short_name)
            for test_project, terms in guards.items():
                name = tests_by_short_name.get(test_project)
                self.assertIn(name, dependents[by_short_name[source]], source)
                sources = [path.read_text(encoding="utf-8") for path in (ROOT / PROJECTS[name].path.parent).rglob("*.cs")]
                for term in terms:
                    test_class, _, method = term.partition(".")
                    with self.subTest(term=term):
                        self.assertTrue(
                            [text for text in sources if f"class {test_class}" in text and (f" {method}(" if method else "") in text],
                            f"{term} names no test of {name}",
                        )

    def test_a_change_to_a_test_project_reaches_no_guard_of_the_project_it_tests(self) -> None:
        self.assertEqual({}, suite.guards_of(["src/RetroSharp.Parser.Tests/Any.cs", "src/RetroSharp.Cli.Tests/BuildErrorOutputTests.cs"], PROJECTS))


class ProjectOptionTests(unittest.TestCase):
    def test_a_project_is_found_by_any_of_its_names(self) -> None:
        tests = sorted(EVERY_TEST_PROJECT)
        for name in ["RetroSharp.GameBoy.Tests", "GameBoy.Tests", "GameBoy", "gameboy"]:
            with self.subTest(name=name):
                self.assertEqual("RetroSharp.GameBoy.Tests", suite.resolve_project(name, tests))

    def test_an_unknown_project_lists_the_known_ones(self) -> None:
        with self.assertRaisesRegex(ValueError, "RetroSharp.GameBoy.Tests"):
            suite.resolve_project("GameBoi", sorted(EVERY_TEST_PROJECT))


class PythonSelectionTests(unittest.TestCase):
    MODULES = ["tools.perf.tests.test_frame_budget", "tools.roms.tests.test_roms", "tools.test.tests.test_suite"]

    def test_a_tool_package_selects_its_own_tests(self) -> None:
        self.assertEqual(["tools.perf.tests.test_frame_budget"], suite.select_python_tests(["tools/perf/frame_budget.py"], self.MODULES))

    def test_a_shared_tool_package_selects_every_tool_test(self) -> None:
        self.assertEqual(self.MODULES, suite.select_python_tests(["tools/roms/build_all.py"], self.MODULES))

    def test_the_inputs_of_the_tool_tests_select_them(self) -> None:
        self.assertEqual(["tools.perf.tests.test_frame_budget"], suite.select_python_tests(["benchmarks/manifest.json"], self.MODULES))
        self.assertEqual(["tools.test.tests.test_suite"], suite.select_python_tests(["src/RetroSharp.Core/Any.cs"], self.MODULES))
        staging = "tools.sdk_stage.tests.test_stage_sdk"
        for path in ("deployer.yaml", "src/RetroSharp.Cli/RetroSharp.Cli.csproj",
                     "templates/RetroSharp.Templates/RetroSharp.Templates.csproj"):
            self.assertIn(staging, suite.select_python_tests([path], [*self.MODULES, staging]), path)

    def test_changes_to_shipped_media_select_the_asset_generators(self) -> None:
        assets = ["tools.assets.tests.test_check", "tools.assets.tests.test_graphics"]
        modules = [*self.MODULES, *assets]
        self.assertEqual(assets, suite.select_python_tests(["samples/shared/sprite-streaming/hero.aseprite"], modules))
        self.assertEqual(assets, suite.select_python_tests(["validation/generated-code-performance/assets/actor.aseprite"], modules))
        self.assertEqual(["tools.perf.tests.test_frame_budget", *assets],
                         suite.select_python_tests(["benchmarks/runner/assets/sfx/jump.vgm"], modules))

    def test_media_outside_the_generators_still_selects_the_inventory(self) -> None:
        inventory = "tools.assets.tests.test_check"
        modules = [*self.MODULES, inventory, "tools.assets.tests.test_graphics"]
        for path in ("cover.png", "docs/audio.vgm", "games/ship/assets/sprites/laser.png",
                     "templates/game/assets/music/theme.vgz", "tools/vscode/retrosharp/icon.png"):
            self.assertEqual([inventory], suite.select_python_tests([path], modules))

    def test_a_test_of_tools_selects_the_check_of_the_tests_waits_and_the_shared_waits_select_the_tests_that_use_them(self) -> None:
        modules = ["tools.agent.tests.test_issue", "tools.roms.tests.test_roms", "tools.test.tests.test_suite", "tools.test.tests.test_waits"]

        self.assertEqual([modules[0], modules[3]], suite.select_python_tests(["tools/agent/tests/test_issue.py"], modules))
        self.assertEqual(modules, suite.select_python_tests(["tools/test/waits.py"], modules))

    def test_batch_selects_the_agent_tools_tests(self) -> None:
        modules = ["tools.agent.tests.test_batch", *self.MODULES]
        self.assertEqual(modules[:1], suite.select_python_tests(["tools/agent/batch.py"], modules))

    def test_build_wide_files_select_every_tool_test(self) -> None:
        self.assertEqual(self.MODULES, suite.select_python_tests(["global.json"], self.MODULES))

    def test_other_changes_select_no_tool_tests(self) -> None:
        self.assertEqual([], suite.select_python_tests(["docs/AgentWorkflow.md", "tools/README.md", "games/manifest.json"], self.MODULES))

    def test_the_tool_tests_are_found(self) -> None:
        modules = suite.python_test_modules(ROOT)

        self.assertIn("tools.roms.tests.test_roms", modules)
        self.assertIn("tools.test.tests.test_suite", modules)


SAMPLE_TESTS = (
    "import unittest\n"
    "class Sample(unittest.TestCase):\n"
    "    def test_alpha(self): pass\n"
    "    def test_beta(self): pass\n"
)


class ToolPackageProjectTests(unittest.TestCase):
    def setUp(self) -> None:
        # The tests never read the machine's record of durations.
        self.durations = Path(self.enterContext(tempfile.TemporaryDirectory())) / "durations.json"
        self.enterContext(mock.patch.object(suite, "DURATIONS_FILE", self.durations))

    def test_a_tool_package_given_as_a_project_selects_only_its_python_tests(self) -> None:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main(["focus", "--project", "tools/test", "--filter", "X", "--list"])

        self.assertEqual(0, code)
        self.assertIn("tools.test.tests.test_suite", output.getvalue())
        self.assertNotIn("tools.roms", output.getvalue())
        self.assertNotIn("RetroSharp.", output.getvalue())

    def test_an_abbreviated_gate_is_refused_so_the_hook_sees_every_gate_written_in_a_command(self) -> None:
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as raised:
            suite.main(["focus", "--project", "GameBoy", "--gat", "--list"])

        self.assertEqual(2, raised.exception.code)

    def test_a_gate_that_builds_with_warnings_not_errors_is_refused(self) -> None:
        error = io.StringIO()
        with contextlib.redirect_stderr(error), self.assertRaises(SystemExit) as raised:
            suite.main(["focus", "--project", "GameBoy", "--gate", "--warnings-not-errors", "--list"])

        self.assertEqual(2, raised.exception.code)
        self.assertIn("not allowed with argument --gate", error.getvalue())

    def test_an_unknown_tool_package_is_refused(self) -> None:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main(["focus", "--project", "tools/nope", "--list"])

        self.assertEqual(2, code)
        self.assertIn("tools/nope", output.getvalue())

    def test_an_empty_filter_is_refused(self) -> None:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main(["focus", "--project", "tools/test", "--filter", "", "--list"])

        self.assertEqual(2, code)
        self.assertIn("--filter", output.getvalue())

    def test_a_filter_that_names_part_or_all_of_a_project_is_accepted(self) -> None:
        for expression in ["FullyQualifiedName~RetroSharp.MasterSystem.Tests", "MasterSystem", "SetTile", "Collectible|SetTile", "MasterSystem&SetTile"]:
            with self.subTest(expression):
                with contextlib.redirect_stdout(io.StringIO()):
                    code = suite.main(["focus", "--project", "MasterSystem", "--filter", expression, "--list"])

                self.assertEqual(0, code)

    def test_the_selection_marks_each_project_with_its_last_whole_run(self) -> None:
        self.durations.write_text(json.dumps({"RetroSharp.Architecture.Tests": 4.2, "RetroSharp.GameBoy.Tests": 180}))
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main(["focus", "--project", "Architecture", "--project", "GameBoy", "--project", "Cli", "--list"])

        self.assertEqual(0, code)
        self.assertIn("RetroSharp.Architecture.Tests (4s, cheap):", output.getvalue())
        self.assertIn("RetroSharp.GameBoy.Tests (3m00s):", output.getvalue())
        self.assertIn("RetroSharp.Cli.Tests (no record):", output.getvalue())

    def test_a_tool_directory_without_a_package_is_refused(self) -> None:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main(["focus", "--project", "tools/", "--filter", "X", "--list"])

        self.assertEqual(2, code)
        self.assertIn("tools/<package>", output.getvalue())

    def run_python_tests_with(self, pattern: str | None, source: str = SAMPLE_TESTS, hang_minutes: float = 10,
                              modules: dict[str, str] | None = None) -> suite.ProjectResult:
        # The sample module, and any other module given, is in the run's checkout, as the tool tests are in the real one.
        with tempfile.TemporaryDirectory() as directory:
            Path(directory, "sample_tests.py").write_text(source)
            for name, text in (modules or {}).items():
                Path(directory, f"{name}.py").write_text(text)
            with mock.patch.dict(os.environ, {"PYTHONPATH": directory}):
                job = suite.start_python_tests(Path(directory), ["sample_tests"], Path(directory), Path(directory), pattern, hang_minutes)
                job.process.wait()
                return job.finish()

    def test_the_filter_becomes_a_unittest_pattern_for_the_python_tests(self) -> None:
        result = self.run_python_tests_with("alpha")

        self.assertEqual(("passed", 1), (result.status, result.passed))

    def test_each_alternative_of_the_filter_selects_python_tests_as_for_a_test_project(self) -> None:
        result = self.run_python_tests_with("alpha | *_beta")

        self.assertEqual(("passed", 2), (result.status, result.passed))

    def test_a_filter_that_matches_no_python_test_is_not_a_failure_of_its_own(self) -> None:
        result = self.run_python_tests_with("gamma")

        self.assertTrue(result.ok)
        self.assertEqual(("no tests", 0), (result.status, result.total))

    def test_failing_and_erroring_python_tests_are_named_with_their_message_and_the_line_that_raised(self) -> None:
        # test_delta raises in a helper of the module, so the innermost frame of the checkout is not the test's.
        source = SAMPLE_TESTS + (
            "    def test_gamma(self): self.assertEqual(1, 2, 'first\\nsecond')\n"
            "    def test_delta(self): look_up()\n"
            "    def test_epsilon(self):\n        for n in (1, 2):\n            with self.subTest(n=n): self.fail('no')\n"
            "def look_up():\n    raise KeyError('missing')\n"
        )
        lines = source.splitlines()
        raised, failed, asserted = (next(number for number, text in enumerate(lines, 1) if word in text) for word in ("raise KeyError", "self.fail", "def test_gamma"))

        result = self.run_python_tests_with(None, source)

        self.assertEqual(("failed", 2, 3), (result.status, result.passed, result.failed))
        self.assertEqual(
            [
                suite.TestFailure("sample_tests.Sample.test_delta", "KeyError: 'missing'", f"at look_up in sample_tests.py:line {raised}"),
                suite.TestFailure("sample_tests.Sample.test_epsilon (n=1)", "AssertionError: no", f"at test_epsilon in sample_tests.py:line {failed}"),
                suite.TestFailure("sample_tests.Sample.test_epsilon (n=2)", "AssertionError: no", f"at test_epsilon in sample_tests.py:line {failed}"),
                suite.TestFailure("sample_tests.Sample.test_gamma", "AssertionError: 1 != 2 : first\nsecond", f"at test_gamma in sample_tests.py:line {asserted}"),
            ],
            sorted(result.failures, key=lambda failure: failure.name),
        )

    def test_a_python_fixture_that_fails_is_named_and_counts_no_test(self) -> None:
        source = "def setUpModule():\n    raise RuntimeError('the CLI did not build')\n" + SAMPLE_TESTS

        result = self.run_python_tests_with(None, source)

        self.assertEqual(("failed", 0, 0), (result.status, result.passed, result.failed))
        self.assertEqual([suite.TestFailure("setUpModule (sample_tests)", "RuntimeError: the CLI did not build", "at setUpModule in sample_tests.py:line 2")], result.failures)

    def test_a_hung_python_test_is_named_by_its_own_limit_or_a_lower_hang_limit(self) -> None:
        # The default --hang-minutes is sized for the .NET projects; the Python tests have a limit of their own. Either
        # limit unheeded leaves the loop to this test's own runner, whose limit, far below 10 minutes, names this test.
        source = SAMPLE_TESTS + "    def test_gamma(self):\n        while True: pass\n"
        for limit, hang_minutes in ((1, 10), (600, 1 / 60)):
            with self.subTest(limit=limit, hang_minutes=hang_minutes), mock.patch.object(suite, "PYTHON_TEST_SECONDS", limit):
                result = self.run_python_tests_with(None, source, hang_minutes)

                self.assertEqual(("hung", ["sample_tests.Sample.test_gamma"]), (result.status, result.unfinished))

    def test_the_python_tests_report_their_seconds_among_the_slowest(self) -> None:
        source = "import time\n" + SAMPLE_TESTS + "    def test_gamma(self): time.sleep(0.5)\n"

        result = self.run_python_tests_with(None, source)

        slowest_seconds, slowest_name = max(result.slowest)
        self.assertEqual((3, "sample_tests.Sample.test_gamma"), (len(result.slowest), slowest_name))
        self.assertGreaterEqual(slowest_seconds, 0.5)

    def test_a_python_fixture_that_hangs_ends_at_the_fixture_limit_and_says_where(self) -> None:
        loop = "while True: time.sleep(0.01)\n"
        later_class = "class Third(unittest.TestCase):\n    @classmethod\n    def setUpClass(cls):\n        " + loop + "    def test_never(self): pass\n"
        for source, position in (
            ("import time\ndef setUpModule():\n    " + loop + SAMPLE_TESTS, "before the first test"),
            ("import time\n" + SAMPLE_TESTS + later_class, "after sample_tests.Sample.test_beta"),
        ):
            # The fixture limit unheeded leaves the loop to this test's own runner, whose limit names this test.
            with self.subTest(position), mock.patch.object(suite, "PYTHON_FIXTURE_SECONDS", 1):
                result = self.run_python_tests_with(None, source)

                self.assertEqual(("hung", [position]), (result.status, result.unfinished))

    def test_a_python_test_that_ends_with_processes_it_started_still_running_fails_and_they_are_killed(self) -> None:
        # test_gamma starts a detached job, as issue.py start does, and a process whose parent has ended, both running on.
        with tempfile.TemporaryDirectory() as directory:
            pids = Path(directory, "pids")
            sleep = f"sleep {waits.UNTIL_STOPPED}"
            source = "import subprocess\n" + SAMPLE_TESTS + (
                "    def test_gamma(self):\n"
                f"        detached = subprocess.Popen({sleep.split()!r}, start_new_session=True)\n"
                f"        orphan = subprocess.run(['sh', '-c', '{sleep} > /dev/null 2>&1 & echo $!'], capture_output=True, text=True).stdout.strip()\n"
                f"        open({str(pids)!r}, 'w').write(f'{{detached.pid}} {{orphan}}')\n"
            )

            result = self.run_python_tests_with(None, source)

            self.assertEqual(("failed", 2, 1), (result.status, result.passed, result.failed))
            self.assertEqual(
                [suite.TestFailure("sample_tests.Sample.test_gamma", "AssertionError: the test ended with processes it started still "
                                   f"running, which the runner killed: {sleep}; {sleep}", "")],
                result.failures,
            )
            self.assertEqual([], [pid for pid in pids.read_text().split() if Path("/proc", pid).exists()])

    def test_the_compiler_server_a_tests_build_starts_is_no_leftover(self) -> None:
        # A build in a test starts the C# compiler server when none runs, which later builds reuse and which exits when idle.
        with tempfile.TemporaryDirectory() as directory:
            server, pid = Path(directory, suite.COMPILER_SERVER), Path(directory, "pid")
            shutil.copy(shutil.which("sleep"), server)
            source = "import subprocess\n" + SAMPLE_TESTS + (
                "    def test_gamma(self):\n"
                f"        open({str(pid)!r}, 'w').write(str(subprocess.Popen([{str(server)!r}, '{waits.UNTIL_STOPPED}'], start_new_session=True).pid))\n"
            )
            try:
                result = self.run_python_tests_with(None, source)
            finally:
                if pid.exists():
                    os.kill(int(pid.read_text()), signal.SIGKILL)

            self.assertEqual(("passed", 3), (result.status, result.passed))

    def test_a_test_that_imports_suite_or_issue_bare_gets_its_checkouts_not_the_runners(self) -> None:
        # As mutate.py, probe.py and diff_roms.py do, whose tests a mutation run judges with a copy of suite.py of its own.
        source = "import issue, suite\n" + SAMPLE_TESTS + "    def test_gamma(self): self.assertEqual(('checkout', 'checkout'), (suite.OWNER, issue.OWNER))\n"

        result = self.run_python_tests_with(None, source, modules={"suite": "OWNER = 'checkout'\n", "issue": "OWNER = 'checkout'\n"})

        self.assertEqual(("passed", 3), (result.status, result.passed))

    def test_a_process_a_module_fixture_keeps_for_its_tests_is_no_tests_leftover(self) -> None:
        source = ("import subprocess\n"
                  "def setUpModule():\n    global server\n    server = subprocess.Popen(['sleep', '60'])\n"
                  "def tearDownModule():\n    server.kill(); server.wait()\n" + SAMPLE_TESTS)

        result = self.run_python_tests_with(None, source)

        self.assertEqual(("passed", 2), (result.status, result.passed))

    def test_a_python_test_that_ends_its_process_is_a_crash_where_it_ran(self) -> None:
        source = SAMPLE_TESTS + "    def test_gamma(self):\n        import os; os._exit(3)\n"

        result = self.run_python_tests_with(None, source)

        self.assertEqual(("crashed", ["sample_tests.Sample.test_gamma"]), (result.status, result.unfinished))


class GateTests(unittest.TestCase):
    """Whole slow-project runs are allowed outside --gate; --filter without --project narrows slow projects while running cheap ones whole."""

    def setUp(self) -> None:
        self.directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.durations = self.directory / "durations.json"
        self.durations.write_text(json.dumps({"RetroSharp.Parser.Tests": 1.5, "RetroSharp.GameBoy.Tests": 180}))
        self.enterContext(mock.patch.object(suite, "DURATIONS_FILE", self.durations))
        # The run itself, which builds and starts dotnet, is replaced: these tests decide only whether it starts.
        self.executed = self.enterContext(mock.patch.object(suite, "execute", return_value=0))
        self.enterContext(mock.patch.object(suite.signal, "signal"))
        self.results = self.directory / "results"

    def main(self, *arguments: str) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.main([*arguments, "--out", str(self.results)])
        return code, output.getvalue()

    def test_a_whole_run_of_a_slow_project_is_allowed_outside_the_gate(self) -> None:
        for arguments, expected in (
            (["focus", "--project", "Parser", "--project", "GameBoy"], ["RetroSharp.GameBoy.Tests", "RetroSharp.Parser.Tests"]),
            (["focus", "--project", "Cli"], ["RetroSharp.Cli.Tests"]),
        ):
            with self.subTest(arguments=arguments):
                self.executed.reset_mock()
                code, output = self.main(*arguments)

                self.assertEqual(0, code, output)
                _, _, selection, _, _, args = self.executed.call_args.args
                self.assertEqual(expected, selection)
                self.assertEqual(set(), args.narrowed)
                self.assertFalse(args.gate)

    def test_a_focus_runs_all_selected_projects_whole_without_filter_and_narrows_slow_projects_with_filter(self) -> None:
        # Parser is cheap by the record, GameBoy is not and Architecture has no record.
        self.enterContext(mock.patch.object(suite, "changed_paths", return_value=["src/RetroSharp.GameBoy.Tests/AnyTests.cs", "src/RetroSharp.Parser.Tests/AnyTests.cs"]))
        slow = ["RetroSharp.Architecture.Tests", "RetroSharp.GameBoy.Tests"]

        code, output = self.main("focus", "--filter", "Camera")

        self.assertEqual(0, code, output)
        _, _, selection, python_modules, _, args = self.executed.call_args.args
        self.assertEqual([*slow, "RetroSharp.Parser.Tests"], selection)
        self.assertEqual(set(slow), args.narrowed, "the filter narrowed a cheap project or the Python tests, or left a slow one whole")
        self.assertTrue(python_modules, "the Python tests of the selection did not run")

        self.executed.reset_mock()
        code, output = self.main("focus")

        self.assertEqual(0, code, output)
        _, _, selection, python_modules, _, args = self.executed.call_args.args
        self.assertEqual([*slow, "RetroSharp.Parser.Tests"], selection)
        self.assertTrue(python_modules, "the Python tests of the selection did not run")
        self.assertEqual(set(), args.narrowed)

    def filter_of(self, project: suite.Project, args: argparse.Namespace) -> str:
        command = suite.test_command(project, self.results, args, 1)
        return command[command.index("--filter") + 1]

    def test_a_focus_filter_also_runs_the_guards_of_the_projects_whose_change_selected_a_narrowed_project(self) -> None:
        cli, game_boy = PROJECTS["RetroSharp.Cli.Tests"], PROJECTS["RetroSharp.GameBoy.Tests"]
        frontend_guards = "SpanInheritanceGuardTests|ValuePositionTests.The_program_writes_every_expression_statement_and_target_the_language_has"
        for changed, arguments, cli_filter in (
            # The CLI embeds the guide's documents, so the guide's checks run.
            ("docs/Portable2DSdk.md", ["focus", "--filter", "Camera"], "(Camera)|GuideCommandTests"),
            ("src/RetroSharp.Parser/Any.cs", ["focus", "--filter", "Camera"], f"(Camera)|{frontend_guards}"),
            ("src/RetroSharp.Language.Frontend/Any.cs", ["focus", "--filter", "Camera|Fade"], f"(Camera|Fade)|{frontend_guards}"),
            # A project the author names runs under the author's filter alone.
            ("docs/Portable2DSdk.md", ["focus", "--project", "Cli", "--filter", "Camera"], "Camera"),
        ):
            with self.subTest(changed=changed, arguments=arguments):
                self.executed.reset_mock()
                with mock.patch.object(suite, "changed_paths", return_value=[changed]):
                    code, output = self.main(*arguments, "--no-python")

                self.assertEqual(0, code, output)
                args = self.executed.call_args.args[-1]
                self.assertEqual(cli_filter, self.filter_of(cli, args))

        # A cheap project runs whole, and its guards with it.
        self.durations.write_text(json.dumps({"RetroSharp.Cli.Tests": 20}))
        with mock.patch.object(suite, "changed_paths", return_value=["docs/Portable2DSdk.md"]):
            code, output = self.main("focus", "--filter", "Camera", "--no-python")

        self.assertEqual(0, code, output)
        self.assertNotIn("guards", output)

        # The Parser change also narrows the Game Boy tests, which have no guard of the Parser.
        with mock.patch.object(suite, "changed_paths", return_value=["src/RetroSharp.Parser/Any.cs"]):
            code, output = self.main("focus", "--filter", "Camera", "--no-python")

        self.assertEqual(0, code, output)
        self.assertEqual("Camera", self.filter_of(game_boy, self.executed.call_args.args[-1]))

    def test_a_gate_since_a_passed_tree_runs_what_the_paths_changed_since_it_can_change(self) -> None:
        comment = "src/RetroSharp.GameBoy/Any.cs"
        passed = git(ROOT, "rev-parse", "HEAD^{tree}")
        self.enterContext(mock.patch.object(suite, "usable_tree", return_value=passed))
        self.enterContext(mock.patch.object(suite, "adopt_orphans"))
        self.enterContext(mock.patch.object(suite, "stop_strays"))
        self.enterContext(mock.patch.object(suite, "changed_paths", return_value=[comment]))
        cutoff = self.enterContext(mock.patch.object(suite, "same_output", return_value={comment}))

        code, output = self.main("focus", "--gate", "--since", passed)

        self.assertEqual(0, code, output)
        self.assertEqual((passed, [comment]), cutoff.call_args.args[1:3])
        self.assertEqual(["RetroSharp.Architecture.Tests"], self.executed.call_args.args[2])

    def test_a_gate_since_a_tree_that_passed_on_an_older_master_runs_only_what_the_branch_and_the_move_both_select(self) -> None:
        passed = git(ROOT, "rev-parse", "HEAD^{tree}")
        base = git(ROOT, "merge-base", "HEAD", "origin/master")
        both = "src/RetroSharp.GameBoy/Any.cs"
        # Since the tree that passed: the branch's later edit, and master's new commits; since the merge base: the branch.
        changes = {passed: [both, "src/RetroSharp.NES.Tests/AnyTests.cs", "tools/agent/issue.py"],
                   base: [both, "src/RetroSharp.Parser.Tests/AnyTests.cs"]}
        self.enterContext(mock.patch.object(suite, "usable_tree", return_value=passed))
        self.enterContext(mock.patch.object(suite, "adopt_orphans"))
        self.enterContext(mock.patch.object(suite, "stop_strays"))
        self.enterContext(mock.patch.object(suite, "changed_paths", side_effect=lambda root, reference: changes[reference]))
        cutoff = self.enterContext(mock.patch.object(suite, "same_output", return_value=set()))

        code, output = self.main("focus", "--gate", "--since", passed)

        self.assertEqual(0, code, output)
        self.assertEqual((passed, [both]), cutoff.call_args.args[1:3], "the cutoff built paths only master changed")
        _, _, selection, python_modules, _, _ = self.executed.call_args.args
        self.assertEqual(sorted(selected(both)), selection)
        self.assertIn("tools.test.tests.test_suite", python_modules)
        self.assertNotIn("tools.agent.tests.test_issue", python_modules, "a Python test only master's move selects ran")

    def test_cheap_projects_tool_packages_filtered_runs_and_the_gate_run(self) -> None:
        every_package = {module.split(".")[1] for module in suite.python_test_modules(ROOT)}
        for arguments, projects, packages in (
            (["focus", "--project", "Parser"], ["RetroSharp.Parser.Tests"], set()),
            (["focus", "--project", "tools/test"], [], {"test"}),
            (["focus", "--project", "GameBoy", "--filter", "Camera"], ["RetroSharp.GameBoy.Tests"], set()),
            (["focus", "--project", "GameBoy", "--gate"], ["RetroSharp.GameBoy.Tests"], set()),
            (["full", "--gate"], sorted(EVERY_TEST_PROJECT), every_package),
        ):
            with self.subTest(arguments=arguments):
                self.executed.reset_mock()

                code, output = self.main(*arguments)

                self.assertEqual(0, code, output)
                self.assertTrue(self.executed.called, output)
                _, _, selection, python_modules, _, args = self.executed.call_args.args
                self.assertEqual(projects, selection)
                self.assertEqual(packages, {module.split(".")[1] for module in python_modules})
                self.assertEqual("--gate" in arguments, args.gate)


def git(directory: Path, *arguments: str) -> str:
    return subprocess.run(["git", *arguments], cwd=directory, check=True, capture_output=True, text=True).stdout.strip()


def repository(files: dict[str, str]) -> Path:
    """A new git repository with one commit of the files, which the caller removes."""
    directory = Path(tempfile.mkdtemp(prefix="suite-since-"))
    git(directory, "init", "--quiet", "--initial-branch=master")
    git(directory, "config", "user.email", "suite@test")
    git(directory, "config", "user.name", "suite")
    write(directory, files)
    git(directory, "add", "-A")
    git(directory, "commit", "--quiet", "-m", "first")
    return directory


def write(directory: Path, files: dict[str, str]) -> None:
    for path, text in files.items():
        (directory / path).parent.mkdir(parents=True, exist_ok=True)
        (directory / path).write_text(text, encoding="utf-8")


def commit(directory: Path) -> str:
    git(directory, "add", "-A")
    git(directory, "commit", "--quiet", "-m", "next")
    return git(directory, "rev-parse", "HEAD^{tree}")


class SinceTests(unittest.TestCase):
    """focus --since diffs the checkout against a tree that passed the gate, as well as against the merge base."""

    def setUp(self) -> None:
        self.root = repository({suite.SELF: "rules", "a.txt": "a", "b.txt": "b", "c.txt": "c"})
        self.addCleanup(shutil.rmtree, self.root)
        git(self.root, "branch", "base")
        write(self.root, {"a.txt": "a2"})
        self.passed = commit(self.root)

    def quietly(self, call):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            return call(), output.getvalue()

    def test_the_paths_changed_since_the_tree_include_uncommitted_and_untracked_files(self) -> None:
        write(self.root, {"b.txt": "b2"})
        commit(self.root)
        write(self.root, {"c.txt": "c2", "new.txt": "n"})

        since, _ = self.quietly(lambda: suite.usable_tree(self.root, self.passed))

        self.assertEqual(self.passed, since)
        self.assertEqual(["b.txt", "c.txt", "new.txt"], suite.changed_paths(self.root, since))
        self.assertEqual(["a.txt", "b.txt", "c.txt", "new.txt"], suite.changed_paths(self.root, git(self.root, "merge-base", "HEAD", "base")))

    def test_an_unknown_tree_or_changed_selection_rules_fall_back_to_the_merge_base(self) -> None:
        unknown, output = self.quietly(lambda: suite.usable_tree(self.root, "0" * 40))
        self.assertIsNone(unknown)
        self.assertIn("merge base", output)

        write(self.root, {suite.SELF: "newer rules"})
        changed_rules, output = self.quietly(lambda: suite.usable_tree(self.root, self.passed))
        self.assertIsNone(changed_rules)
        self.assertIn(suite.SELF, output)


def linking_project(*links: str) -> str:
    items = "".join(f'    <Compile Include="..\\Shared\\{link}" Link="{link}" />\n' for link in links)
    return f'<Project Sdk="Microsoft.NET.Sdk">\n  <ItemGroup>\n{items}  </ItemGroup>\n</Project>\n'


class ReferenceOwnershipTests(unittest.TestCase):
    """A path the change deletes, or whose link it drops, is owned by the projects that built it at the reference."""

    def setUp(self) -> None:
        solution = "".join(f'Project("{{FAE04EC0}}") = "{name}", "{name}\\{name}.csproj", "{{0}}"\nEndProject\n' for name in ("A.Tests", "B.Tests"))
        self.root = repository({
            suite.SOLUTION: solution,
            "A.Tests/A.Tests.csproj": linking_project("Gone.cs", "Kept.cs"),
            "B.Tests/B.Tests.csproj": linking_project("Kept.cs"),
            "Shared/Gone.cs": "class Gone {}\n",
            "Shared/Kept.cs": "class Kept {}\n",
        })
        self.addCleanup(shutil.rmtree, self.root)
        self.enterContext(mock.patch.object(suite, "checkout_root", return_value=self.root))
        self.execute = self.enterContext(mock.patch.object(suite, "execute", return_value=0))
        self.enterContext(mock.patch.object(suite.signal, "signal"))

    def delete_gone(self) -> None:
        (self.root / "Shared/Gone.cs").unlink()
        write(self.root, {"A.Tests/A.Tests.csproj": linking_project("Kept.cs")})

    def select(self, *arguments: str) -> None:
        with contextlib.redirect_stdout(io.StringIO()) as output:
            code = suite.main(["focus", "--gate", "--no-python", *arguments])
        self.assertEqual(0, code, output.getvalue())

    def test_a_deleted_linked_file_selects_only_the_projects_that_linked_it_at_the_reference(self) -> None:
        base = git(self.root, "rev-parse", "HEAD")
        self.delete_gone()

        self.select("--base", base)

        # execute(root, projects, selection, python_modules, out, args)
        self.assertEqual(["A.Tests"], self.execute.call_args.args[2])

    def test_a_file_master_deleted_since_the_tree_that_passed_selects_only_the_projects_that_linked_it_there(self) -> None:
        git(self.root, "checkout", "--quiet", "-b", "branch")
        write(self.root, {"B.Tests/Added.cs": "class Added {}\n"})
        passed = commit(self.root)
        git(self.root, "checkout", "--quiet", "master")
        self.delete_gone()
        commit(self.root)
        master = git(self.root, "rev-parse", "HEAD")
        git(self.root, "merge", "--quiet", "--no-edit", "branch")

        # Since the tree, Gone.cs selects A.Tests, which the branch does not select: nothing is left to run.
        self.select("--base", master, "--since", passed)

        self.execute.assert_not_called()

    def test_reach_names_what_the_paths_between_two_commits_select(self) -> None:
        write(self.root, {"tools/test/tests/test_x.py": "", "tools/roms/tests/test_y.py": ""})
        first = commit(self.root)
        write(self.root, {"AGENTS.md": "Rules.\n", "docs/history/Old.md": "Then.\n"})
        unread = commit(self.root)
        self.delete_gone()
        write(self.root, {"tools/test/x.py": "x = 1\n"})
        gone = commit(self.root)
        write(self.root, {"Shared/Kept.cs": "class Kept { }\n"})
        kept = commit(self.root)

        def reach(old: str, new: str) -> dict:
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(0, suite.main(["reach", old, new]))
            return json.loads(output.getvalue())

        self.assertEqual({"projects": [], "python": []}, reach(first, unread))
        # Gone.cs, deleted, selects the project that linked it at the older commit; a tool selects its package's tests.
        self.assertEqual({"projects": ["A.Tests"], "python": ["tools.test.tests.test_x"]}, reach(unread, gone))
        self.assertEqual({"projects": ["A.Tests", "B.Tests"], "python": []}, reach(gone, kept))
        self.execute.assert_not_called()

    def test_focus_and_reach_use_the_checkouts_manifests_and_union_targets_across_references(self) -> None:
        names = ("RetroSharp.GameBoy.Tests", "RetroSharp.NES.Tests", "RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests")
        solution = "".join(f'Project("{{FAE04EC0}}") = "{name}", "{name}\\{name}.csproj", "{{0}}"\nEndProject\n' for name in names)
        manifest_gb = json.dumps({"samples": [{"id": "gb-only", "path": "samples/gb-only/main.rcs", "targets": ["gb"]}]})
        manifest_both = json.dumps({"samples": [{"id": "gb-only", "path": "samples/gb-only/main.rcs", "targets": ["gb", "nes"]}]})
        files = {
            suite.SOLUTION: solution,
            **{f"{name}/{name}.csproj": '<Project Sdk="Microsoft.NET.Sdk" />\n' for name in names},
            "samples/manifest.json": manifest_gb,
            "samples/gb-only/main.rcs": "void Main() {}\n",
        }
        repo = repository(files)
        self.addCleanup(shutil.rmtree, repo)
        base = git(repo, "rev-parse", "HEAD")
        write(repo, {"samples/gb-only/main.rcs": "void Main() { }\n"})
        edited = commit(repo)
        with mock.patch.object(suite, "checkout_root", return_value=repo):
            self.select("--base", base)
            self.assertEqual(["RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.GameBoy.Tests"], self.execute.call_args.args[2])

            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(0, suite.main(["reach", base, edited]))
            self.assertEqual(["RetroSharp.Cli.Tests", "RetroSharp.FrameBudget.Tests", "RetroSharp.GameBoy.Tests"], json.loads(output.getvalue())["projects"])

            # When a target was listed at the reference and later dropped in the working tree, unioning preserves it.
            write(repo, {"samples/manifest.json": manifest_both})
            both_ref = commit(repo)
            write(repo, {"samples/manifest.json": manifest_gb})
            unioned = suite.load_manifests(repo, both_ref)
            self.assertEqual({"GameBoy", "NES"}, unioned["samples/"]["samples/gb-only/"])


TINY_PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <!-- Like coverlet's source root map in every test project: the output holds the directory it was built in. -->
  <Target Name="WriteSourceRoot" AfterTargets="Build">
    <WriteLinesToFile File="$(OutDir)source-root.txt" Lines="$(MSBuildProjectDirectory)" Overwrite="true" />
  </Target>
</Project>
"""
GREETING = "public static class Greeting\n{\n    public static string Text => \"hello\";\n}\n"


class CutoffTests(unittest.TestCase):
    """A changed C# file whose project builds to the same output as at the passed tree selects no project of its own."""

    def test_a_comment_is_cut_off_and_a_code_change_is_not(self) -> None:
        root = repository({"Tiny/Tiny.csproj": TINY_PROJECT, "Tiny/Greeting.cs": GREETING})
        self.addCleanup(shutil.rmtree, root)
        tree = git(root, "rev-parse", "HEAD^{tree}")
        projects = {"Tiny": suite.Project("Tiny", PurePosixPath("Tiny/Tiny.csproj"), owned=[PurePosixPath("Tiny")])}
        # The edits are older than the builds, as the gate's checkout is: the cutoff must still compile them.
        for edited, cut_off in (
            ("// A comment the reviewer asked for.\n" + GREETING, {"Tiny/Greeting.cs"}),
            (GREETING.replace("hello", "hi"), set()),
        ):
            with self.subTest(edited=edited):
                write(root, {"Tiny/Greeting.cs": edited})

                self.assertEqual(cut_off, suite.same_output(root, tree, ["Tiny/Greeting.cs"], projects))


class ProjectFileTests(unittest.TestCase):
    def test_the_literal_prefix_stops_at_the_first_wildcard(self) -> None:
        self.assertEqual("../../sdk/RetroSharp.Portable2D", suite.literal_prefix("../../sdk/RetroSharp.Portable2D/**/*"))
        self.assertEqual("../X/File.cs", suite.literal_prefix("../X/File.cs"))
        self.assertEqual("../out", suite.literal_prefix("../out/$(Configuration)/a.dll"))

    def test_normalize_resolves_parent_segments(self) -> None:
        self.assertEqual(PurePosixPath("sdk/A"), suite.normalize(PurePosixPath("src/RetroSharp.Cli/../../sdk/A")))


class EnvironmentTests(unittest.TestCase):
    def test_test_processes_get_a_managed_heap_limit(self) -> None:
        environment = suite.test_environment(6, 32, Path("temporary"))

        self.assertEqual("0x180000000", environment["DOTNET_GCHeapHardLimit"])
        self.assertEqual("en", environment["DOTNET_CLI_UI_LANGUAGE"])

    def test_a_test_project_collects_on_its_share_of_the_cores_whichever_they_are(self) -> None:
        environment = suite.test_environment(6, 32, Path("temporary"))

        # The runtime reads the count as hexadecimal.
        self.assertEqual(("1", "20", "1"), (environment["DOTNET_gcServer"], environment["DOTNET_GCHeapCount"], environment["DOTNET_GCNoAffinitize"]))

    def test_dotnet_and_what_it_starts_build_without_reusable_msbuild_nodes(self) -> None:
        with mock.patch.dict(os.environ):
            os.environ.pop("MSBUILDDISABLENODEREUSE", None)

            self.assertEqual("1", suite.dotnet_environment()["MSBUILDDISABLENODEREUSE"])


class ResultTests(unittest.TestCase):
    TRX = """<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testId="1" testName="A.Passes" outcome="Passed" duration="00:00:01.5000000" endTime="2026-12-11T10:00:30.0000000+01:00" />
    <UnitTestResult testId="2" testName="A.Fails" outcome="Failed" duration="00:01:02.0000000" endTime="2026-12-11T10:01:02.0000000+01:00">
      <Output><ErrorInfo><Message>Assert.Equal() Failure: Strings differ
           ↓ (pos 3)
Expected: "abcdef"
Actual:   "abcxef"
           ↑ (pos 3)</Message><StackTrace>   at Xunit.Assert.Equal(String expected, String actual)
   at Xunit.Assert.Equal(String expected, String actual) in /_/src/xunit.assert/Asserts/StringAsserts.cs:line 300
   at A.Tests.ATests.Fails() in {root}/src/A.Tests/ATests.cs:line 12
   at System.RuntimeMethodHandle.InvokeMethod(Object target, Void** arguments)</StackTrace></ErrorInfo></Output>
    </UnitTestResult>
    <UnitTestResult testId="3" testName="A.Skipped" outcome="NotExecuted" duration="00:00:00" endTime="2026-12-11T10:00:00.0000000+01:00" />
    <UnitTestResult testId="4" testName="B.Alone" outcome="Passed" duration="00:01:03.0000000" endTime="2026-12-11T10:01:03.0000000+01:00" />
  </Results>
  <TestDefinitions>
    <UnitTest name="A.Passes" id="1"><TestMethod className="A.Tests.ATests" name="Passes" /></UnitTest>
    <UnitTest name="A.Fails" id="2"><TestMethod className="A.Tests.ATests" name="Fails" /></UnitTest>
    <UnitTest name="A.Skipped" id="3"><TestMethod className="A.Tests.ATests" name="Skipped" /></UnitTest>
    <UnitTest name="B.Alone" id="4"><TestMethod className="A.Tests.BTests" name="Alone" /></UnitTest>
  </TestDefinitions>
</TestRun>
"""

    def read(self, trx: str) -> suite.ProjectResult:
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        (directory / "run.trx").write_text(trx.replace("{root}", str(directory)), encoding="utf-8")
        result = suite.ProjectResult("A.Tests", "passed", 0.0)
        suite.read_trx(directory, result, directory)
        return result

    def test_trx_counts_failures_and_durations(self) -> None:
        result = self.read(self.TRX)

        self.assertEqual((2, 1, 1), (result.passed, result.failed, result.skipped))
        self.assertEqual((63.0, "B.Alone"), max(result.slowest))

    def test_the_summary_lists_the_classes_by_their_span_in_the_run(self) -> None:
        # A [LongRunning] class runs its tests beside each other: ATests' 1.5 s test runs within its 62 s one, so the
        # class takes 62 s of the run, not their sum, and ends before BTests' single 63 s test.
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            suite.print_summary([self.read(self.TRX)], 1.0, 10)

        lines = output.getvalue().splitlines()
        self.assertEqual(["    1m03s  A.Tests.BTests", "    1m02s  A.Tests.ATests"], lines[lines.index(suite.SLOWEST_CLASSES_TITLE) + 1:][:2])

    def test_a_failed_gates_end_fits_the_tail_a_wait_prints(self) -> None:
        # The most a project's block and the summary print: more failures than are shown, each message longer than is
        # shown, more tests and classes than are listed, and projects not run.
        message = "\n".join(f"line {index}" for index in range(2 * suite.MESSAGE_LINES))
        failed = suite.ProjectResult("A.Tests", "failed", 300.0, failed=20, log=Path("/x/log"))
        failed.failures = [suite.TestFailure(f"A.T{index}", suite.bounded_message(message), "at A.T in src/A.cs:line 1") for index in range(20)]
        failed.slowest = [(float(index), f"A.T{index}") for index in range(20)]
        failed.classes = {f"A.C{index}": float(index) for index in range(20)}

        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            print(suite.format_result(failed))
            suite.print_summary([failed], 300.0, suite.argument_parser().get_default("slowest"), not_run=["B.Tests"])

        lines = output.getvalue().splitlines()
        self.assertLessEqual(len(lines), suite.issue.LOG_TAIL_LINES, "the tail of a failed gate's log no longer starts at the failed project's line")
        self.assertEqual(suite.SLOWEST_CLASSES, len([line for line in lines if "  A.C" in line]))

    def test_a_failure_carries_the_values_its_message_gives_and_the_frame_of_the_checkouts_sources_that_threw(self) -> None:
        result = self.read(self.TRX)

        message = 'Assert.Equal() Failure: Strings differ\n           ↓ (pos 3)\nExpected: "abcdef"\nActual:   "abcxef"\n           ↑ (pos 3)'
        self.assertEqual([suite.TestFailure("A.Fails", message, "at A.Tests.ATests.Fails in src/A.Tests/ATests.cs:line 12")], result.failures)

    def test_a_long_message_keeps_its_first_lines_and_characters_and_says_how_much_it_drops(self) -> None:
        self.assertEqual("x" * 1000 + "\n... 200 more characters", suite.bounded_message("x" * 1200))
        self.assertEqual("1\n2\n3\n4\n5\n6\n... 3 more characters", suite.bounded_message("\n".join("123456789") + "\n\n"))

    def test_a_project_shows_its_first_failures_whole_and_a_bounded_number_of_others_on_one_line(self) -> None:
        failures = [suite.TestFailure(f"A.Fails{number}", "Assert.Equal() Failure\nExpected: 1\nActual:   2", "at A.Fails in src/A.cs:line 3") for number in range(25)]

        lines = suite.format_result(suite.ProjectResult("A.Tests", "failed", 1.0, failed=25, failures=failures)).splitlines()

        whole = ["    A.Fails{}: Assert.Equal() Failure", "        Expected: 1", "        Actual:   2", "        at A.Fails in src/A.cs:line 3"]
        self.assertEqual(
            [line.format(number) for number in (0, 1) for line in whole]
            + [f"    A.Fails{number}: Assert.Equal() Failure" for number in range(2, 9)]
            + ["    ... and 16 more"],
            lines[1:-1],
        )

    def test_errors_and_timeouts_count_as_failures(self) -> None:
        result = self.read(self.TRX.replace('outcome="Failed"', 'outcome="Error"'))

        self.assertEqual(1, result.failed)

    def test_unfinished_tests_are_named(self) -> None:
        sequence = """<?xml version="1.0"?>
<TestSequence>
  <Test Name="A.Quick" Completed="True" />
  <Test Name="A.Hangs" Completed="False" />
</TestSequence>
"""
        with tempfile.TemporaryDirectory() as directory:
            Path(directory, "attachment").mkdir()
            Path(directory, "attachment", "Sequence_1.xml").write_text(sequence, encoding="utf-8")

            self.assertEqual(["A.Hangs"], suite.unfinished_tests(Path(directory)))

    def test_a_run_without_tests_fails(self) -> None:
        empty = suite.ProjectResult("A.Tests", "no tests", 1.0)
        passed = suite.ProjectResult("B.Tests", "passed", 1.0, passed=3)

        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(1, suite.print_summary([empty], 1.0, 0))
            self.assertEqual(0, suite.print_summary([empty, passed], 1.0, 0))
            self.assertEqual(1, suite.print_summary([passed, suite.ProjectResult(suite.PYTHON_RESULT, "failed", 1.0, passed=1, failed=1)], 1.0, 0))
            self.assertEqual(1, suite.print_summary([suite.ProjectResult("C.Tests", "empty", 1.0), passed], 1.0, 0))

        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = suite.print_summary([empty, passed], 1.0, 0, narrowed={"A.Tests"})

        self.assertEqual(1, code, "a filter that selected no test of the projects it narrows passed, because a whole project ran")
        self.assertIn("Check the --filter expression", output.getvalue())

    def test_the_guards_a_run_adds_to_the_filter_count_as_no_test_the_filter_ran(self) -> None:
        def result(*tests: str) -> suite.ProjectResult:
            return suite.ProjectResult("Cli.Tests", "passed", 1.0, passed=len(tests), slowest=[(1.0, f"RetroSharp.Cli.Tests.{test}") for test in tests])

        guards = {"Cli.Tests": ["GuideCommandTests"]}
        guide = result("GuideCommandTests.The_index_names_every_topic", "GuideCommandTests.Help_flags_print_the_index")
        for tests, filter, expected in (
            # A misspelt filter took nothing: only the guard ran.
            (guide, "BuildErrorOutptu", 1),
            (guide, "(BuildErrorOutptu|Camera)", 1),
            (result("GuideCommandTests.The_index_names_every_topic", "BuildErrorOutputTests.Prints"), "BuildErrorOutput", 0),
            # The filter's own value names tests the guard also takes.
            (guide, "FullyQualifiedName~topic", 0),
            (guide, "Guide", 0),
        ):
            with self.subTest(filter=filter, tests=[name for _, name in tests.slowest]):
                with contextlib.redirect_stdout(io.StringIO()):
                    code = suite.print_summary([tests], 1.0, 0, narrowed={"Cli.Tests"}, filter=filter, guards=guards)

                self.assertEqual(expected, code)

class JobsTests(unittest.TestCase):
    def jobs(self, meminfo: str | None) -> int:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory, "meminfo")
            if meminfo is not None:
                path.write_text(meminfo)
            return suite.default_jobs(path)

    def test_a_16_gb_machine_runs_one_project_at_a_time(self) -> None:
        self.assertEqual(1, self.jobs("MemTotal:       16303100 kB\n"))

    def test_a_64_gb_machine_runs_five_projects_at_a_time(self) -> None:
        self.assertEqual(5, self.jobs("MemTotal:       63157208 kB\nMemFree:        50000000 kB\n"))

    def test_an_unreadable_memory_runs_one_project_at_a_time(self) -> None:
        self.assertEqual(1, self.jobs(None))
        self.assertEqual(1, self.jobs("nothing here\n"))


# Holds the locks of a run until its standard input closes.
LOCK_HOLDER = """# suite.py lock holder
import sys
from pathlib import Path
from tools.test import suite
out, lock_file, kind = sys.argv[1:4]
with suite.test_locks(Path(out), kind == "gate", Path(lock_file)):
    print("held", flush=True)
    sys.stdin.readline()
"""


# Waits for the locks of a filtered run, then says whether a process is still running.
LOCK_WAITER = """# suite.py lock waiter
import sys
from pathlib import Path
from tools.test import suite
out, lock_file, pid = sys.argv[1:4]
with suite.test_locks(Path(out), False, Path(lock_file)):
    try:
        state = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[0]
    except FileNotFoundError:
        state = "Z"
    print("gone" if state == "Z" else "running", flush=True)
"""


# Records a project's seconds in the given record.
RECORD_WRITER = """# suite.py record writer
import sys
from pathlib import Path
from tools.test import suite
suite.DURATIONS_FILE = Path(sys.argv[1])
suite.record_duration(sys.argv[2], float(sys.argv[3]))
"""


class DurationRecordTests(unittest.TestCase):
    def test_a_writer_waits_for_the_lock_of_the_record_and_keeps_what_others_wrote(self) -> None:
        record = Path(self.enterContext(tempfile.TemporaryDirectory())) / "durations.json"
        record.write_text(json.dumps({"Old.Tests": 5}))
        with open(record.with_suffix(".lock"), "a") as held:
            fcntl.flock(held, fcntl.LOCK_EX)
            writer = subprocess.Popen([sys.executable, "-c", RECORD_WRITER, str(record), "New.Tests", "7"], cwd=ROOT)
            self.addCleanup(lambda: (writer.kill(), writer.wait()))
            self.assertFalse(waits.within(1, lambda: writer.poll() is not None), "the writer did not wait for the lock")
            self.assertEqual({"Old.Tests": 5}, json.loads(record.read_text()))

        self.assertEqual(0, writer.wait())
        self.assertEqual({"Old.Tests": 5, "New.Tests": 7}, json.loads(record.read_text()))


class LockTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name)
        self.lock_file = self.directory / "tests.lock"

    def hold(self, checkout: str, gate: bool) -> subprocess.Popen:
        """A run of the checkout that holds its locks."""
        out = self.directory / checkout
        out.mkdir(exist_ok=True)
        holder = subprocess.Popen(
            [sys.executable, "-c", LOCK_HOLDER, str(out), str(self.lock_file), "gate" if gate else "filtered"],
            cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
        )
        self.addCleanup(self.release, holder)
        return holder

    def release(self, holder: subprocess.Popen) -> None:
        """Ends the holder, which frees its locks even while it still waits for them."""
        holder.kill()
        holder.wait()
        holder.stdin.close()
        holder.stdout.close()

    # A holder says "held" once it holds its locks; before a lock it has to wait for, it says whom it waits for.
    HELD = "held\n"

    def test_gate_runs_take_turns_on_the_machine(self) -> None:
        first = self.hold("first", gate=True)
        self.assertEqual(self.HELD, first.stdout.readline())

        second = self.hold("second", gate=True)
        self.assertEqual("Waiting for the gate run of another checkout to finish...\n", second.stdout.readline(), "two gate runs ran at once")
        self.release(first)
        self.assertEqual(self.HELD, second.stdout.readline(), "the second gate run never started")

    def test_a_filtered_run_never_waits_for_another_checkout(self) -> None:
        self.assertEqual(self.HELD, self.hold("gate", gate=True).stdout.readline())

        self.assertEqual(self.HELD, self.hold("first", gate=False).stdout.readline(), "a filtered run waited for a gate run")
        self.assertEqual(self.HELD, self.hold("second", gate=False).stdout.readline(), "a filtered run waited for another filtered run")

    def test_runs_of_one_checkout_take_turns(self) -> None:
        first = self.hold("checkout", gate=False)
        self.assertEqual(self.HELD, first.stdout.readline())

        second = self.hold("checkout", gate=True)
        self.assertEqual("Waiting for the other test run of this checkout to finish...\n", second.stdout.readline(),
                         "two runs of one checkout ran at once")


class Taker(NamedTuple):
    """A taker of cores in a thread of its own, as CoreTests.take starts one."""
    taken: threading.Event
    done: threading.Event
    thread: threading.Thread
    held: list[int]

    def took(self, what: str = "the taker taking its cores") -> None:
        waits.until(self.taken.is_set, self.thread, what)


class CoreTests(unittest.TestCase):
    """The machine's cores that mutation runs share (suite.cores), in a budget of the test's own."""

    def setUp(self) -> None:
        self.enterContext(mock.patch.dict(os.environ, {suite.CORES_VARIABLE: self.enterContext(tempfile.TemporaryDirectory())}))
        self.enterContext(mock.patch.object(suite, "POLL_SECONDS", 0.05))
        self.every = len(os.sched_getaffinity(0))

    def take(self, count: int, give_up=lambda: False) -> Taker:
        """Takes up to `count` cores in a thread of its own until `done` is set, which also ends its
        wait; `taken` is set once it holds them, or once it has given up, and `held` then holds how many it holds."""
        taken, done, held = threading.Event(), threading.Event(), []

        def hold() -> None:
            with suite.cores(count, lambda: give_up() or done.is_set()) as count_held:
                held.append(count_held)
                taken.set()
                done.wait()

        taker = Taker(taken, done, threading.Thread(target=hold), held)
        taker.thread.start()
        self.addCleanup(taker.thread.join)
        self.addCleanup(taker.done.set)
        return taker

    def test_a_taker_waits_until_a_core_is_free_and_one_takes_at_most_every_core(self) -> None:
        output = self.enterContext(contextlib.redirect_stdout(io.StringIO()))
        first = self.take(self.every + 1)
        first.took("a taker of more than every core taking them")

        second = self.take(1)
        self.assertFalse(waits.within(0.5, second.taken.is_set), "a taker took a core while another held every one")
        self.assertIn("Waiting for a core that other runs hold...", output.getvalue())
        first.done.set()
        second.took("the taker taking the core freed for it")

    def test_a_taker_that_gives_up_holds_no_core(self) -> None:
        first = self.take(self.every)
        first.took()
        stopped = threading.Event()

        second = self.take(2, stopped.is_set)
        self.assertFalse(waits.within(0.5, second.taken.is_set))
        stopped.set()
        second.took("a taker that gave up ending its wait")
        self.assertEqual([0], second.held)

    def test_a_waiting_taker_is_not_passed_over_by_a_later_one(self) -> None:
        first = self.take(self.every)
        first.took()
        waiting, go = threading.Event(), threading.Event()
        calls = []

        def pause_once_waiting() -> bool:
            # The second call comes once the taker has waited: it pauses there until the test lets it go on.
            calls.append(None)
            if len(calls) == 2:
                waiting.set()
                go.wait()
            return False

        many = self.take(self.every, pause_once_waiting)
        # Cleanups run last first: this one lets the paused taker go on before its thread is joined, even after a
        # failed assertion.
        self.addCleanup(go.set)
        waits.until(waiting.is_set, many.thread, "the taker of every core waiting")
        first.done.set()
        few = self.take(1)
        self.assertFalse(waits.within(0.5, few.taken.is_set), "a later taker of one core took it before the taker of every core")
        go.set()
        many.took()
        self.assertFalse(waits.within(0.2, few.taken.is_set))

    def test_a_taker_starts_with_the_free_cores_up_to_its_count_says_how_many_and_never_exceeds_the_budget(self) -> None:
        output = self.enterContext(contextlib.redirect_stdout(io.StringIO()))
        first = self.take(self.every - 2)
        first.took()

        settling = self.take(self.every)
        settling.took("a taker taking the free cores")
        self.assertEqual([2], settling.held)
        self.assertEqual(self.every, first.held[0] + settling.held[0], "the takers hold more cores than the budget")

        waiting = self.take(self.every)
        self.assertFalse(waits.within(0.5, waiting.taken.is_set), "a taker took a core while none was free")
        self.assertIn("Waiting for a core that other runs hold...", output.getvalue())
        settling.done.set()
        waiting.took("the taker taking the cores freed for it")
        self.assertEqual([2], waiting.held)
        first.done.set()


# A test project that does not run dotnet: it notes when it starts and ends,
# notes the --filter its command got ("-" for none) and the threads xUnit may
# run its tests on, sleeps and writes a TRX
# with one test of the given outcome; with "None" it fails without running a
# test, with "Empty" it passes without one, and with "Hung" a second test hangs. With "orphan" it
# leaves a sleeping process behind, started with a cleared environment as some
# fixtures do; with "child" it waits for one; with "detached" it orphans one
# while it runs; with "server" it leaves one behind under the compiler server's
# name, started by a test, and with "build-server" one started as the run's build
# starts it, outside the run's temporary directory. In its temporary directory it
# leaves a directory of its name with a file, and notes both, and what a project
# named Stuck left there before.
FAKE_PROJECT = """# fake test project
import os, subprocess, sys, time
from pathlib import Path
name, results, events, seconds, outcome, extra, filter, threads = sys.argv[1:9]
def note(kind, value=None):
    with open(events, "a") as handle:
        handle.write(f"{kind} {name} {time.monotonic() if value is None else value}\\n")
note("heap", os.environ.get("DOTNET_GCHeapHardLimit", "none"))
note("heaps", os.environ.get("DOTNET_GCHeapCount", "none"))
note("threads", threads)
note("start")
note("filter", filter)
left = Path(os.environ["TMPDIR"], "retrosharp-left-by-" + name)
note("found", ",".join(sorted(path.name for path in left.parent.glob("*Stuck*"))) or "nothing")
left.mkdir()
(left / "file").touch()
note("temporary", left)
if extra in ("orphan", "child"):
    note(extra, subprocess.Popen([sys.executable, "-c", "import time; time.sleep(300)"], env={} if extra == "orphan" else None).pid)
if extra == "detached":
    # The starter outlives a poll of the run, which then knows its child belongs to this project.
    starter = "import subprocess, sys, time; print(subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(300)'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).pid); time.sleep(0.5)"
    note(extra, subprocess.run([sys.executable, "-c", starter], capture_output=True, text=True).stdout.strip())
if extra in ("server", "build-server"):
    server = Path(results, "VBCSCompiler")
    server.symlink_to("/bin/sleep")
    temporary = Path(os.environ["TMPDIR"])
    note(extra, subprocess.Popen([str(server), "300"], env={**os.environ, "TMPDIR": str(temporary if extra == "server" else temporary.parent)}).pid)
time.sleep(float(seconds))
if outcome in ("None", "Empty"):
    note("end")
    sys.exit(1 if outcome == "None" else 0)
if outcome == "Hung":
    Path(results, "fake.trx").write_text(
        '<?xml version="1.0"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
        f'<UnitTestResult testName="{name}.Quick" outcome="Passed" duration="00:00:01" /></Results></TestRun>')
    Path(results, "Sequence_1.xml").write_text(f'<?xml version="1.0"?><TestSequence><Test Name="{name}.Hangs" Completed="False" /></TestSequence>')
    print("The active test run was aborted. Reason: Test host process exceeded the inactivity time", flush=True)
    note("end")
    sys.exit(1)
message = "" if outcome == "Passed" else "<Output><ErrorInfo><Message>System.OutOfMemoryException: Insufficient memory to continue the execution of the program.</Message></ErrorInfo></Output>"
Path(results, "fake.trx").write_text(
    '<?xml version="1.0"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
    f'<UnitTestResult testName="{name}.Allocates" outcome="{outcome}" duration="00:00:01">{message}</UnitTestResult></Results></TestRun>')
note("end")
sys.exit(0 if outcome == "Passed" else 1)
"""

# A test run of fake projects, with its lock in a temporary directory.
FAKE_RUN = """# suite.py test run
import argparse, json, signal, sys
from pathlib import Path, PurePosixPath
from tools.test import suite
config = json.loads(sys.argv[1])
suite.POLL_SECONDS = 0.05
suite.DURATIONS_FILE = Path(config["durations"])
signal.signal(signal.SIGTERM, suite.interrupt)
test_command = suite.test_command
def command(project, results, args, share):
    spec = config["projects"][project.name]
    dotnet = test_command(project, results, args, share)
    threads = next(setting.partition("=")[2] for setting in dotnet[dotnet.index("--") + 1:] if setting.startswith("xUnit.MaxParallelThreads="))
    filter = dotnet[dotnet.index("--filter") + 1] if "--filter" in dotnet else "-"
    return [sys.executable, "-c", config["fake"], project.name, str(results), config["events"], str(spec.get("seconds", 1)), spec.get("outcome", "Passed"), spec.get("extra", ""), filter, threads]
suite.test_command = command
projects = {name: suite.Project(name, PurePosixPath(name)) for name in config["projects"]}
args = argparse.Namespace(mode="focus", project=[], private=False, filter=config.get("filter"), narrowed=set(config["narrowed"]), guards={}, gate=config["gate"], no_build=True, memory_gb=6, hang_minutes=10, slowest=0, jobs=config["jobs"], cores=config["cores"])
sys.exit(suite.execute(Path(config["checkout"]), projects, list(config["projects"]), config["python"], Path(config["out"]), args, Path(config["lock_file"])))
"""


class RunTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name)
        self.events = self.directory / "events"
        self.events.touch()
        self.durations = self.directory / "durations.json"
        self.temporary = self.directory / "tmp"
        self.temporary.mkdir()

    def start(
        self, projects: dict[str, dict], jobs: int = 2, filter: str | None = None, python: list[str] | None = None, gate: bool = False,
        narrowed: list[str] | None = None, cores: int = 12,
    ) -> subprocess.Popen:
        """Runs the fake projects; a filter narrows every one of them unless `narrowed` names those it narrows."""
        root = self.directory / "checkout"
        (root / "out").mkdir(parents=True, exist_ok=True)
        config = {
            "fake": FAKE_PROJECT, "events": str(self.events), "lock_file": str(self.directory / "tests.lock"), "checkout": str(root),
            "out": str(root / "out"), "projects": projects, "jobs": jobs, "cores": cores, "filter": filter, "durations": str(self.durations),
            "python": python or [], "gate": gate, "narrowed": list(projects) if narrowed is None and filter else narrowed or [],
        }
        process = subprocess.Popen(
            [sys.executable, "-c", FAKE_RUN, json.dumps(config)], cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, start_new_session=True,
            env={**os.environ, "TMPDIR": str(self.temporary)},
        )
        # A failed test must not leave the run's processes behind, and only its process group holds them all.
        self.addCleanup(self.end_group, process.pid)
        return process

    def end_group(self, pid: int) -> None:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(pid, signal.SIGKILL)

    # The waits below have no bound of their own, which a loaded machine overruns: the Python runner gives each test
    # PYTHON_TEST_SECONDS and reports one that waits longer as hung.
    def finish(self, process: subprocess.Popen) -> tuple[int, str]:
        output, _ = process.communicate()
        return process.returncode, output

    def recorded(self) -> dict[str, float]:
        return json.loads(self.durations.read_text()) if self.durations.exists() else {}

    def notes(self, kind: str) -> list[tuple[str, str]]:
        return [(name, value) for note, name, value in (line.split() for line in self.events.read_text().splitlines()) if note == kind]

    def most_at_once(self) -> int:
        intervals: dict[str, list[float]] = {}
        for kind in ("start", "end"):
            for name, moment in self.notes(kind):
                intervals.setdefault(name, [float("inf"), float("inf")])[0 if kind == "start" else 1] = float(moment)
        return max(sum(1 for other_start, other_end in intervals.values() if other_start <= start < other_end) for start, _ in intervals.values())

    def wait_for_note(self, kind: str, run: subprocess.Popen) -> int:
        return int(waits.until(lambda: self.notes(kind), run, f"the {kind} note")[0][1])

    def assertGone(self, pid: int, what: str) -> None:
        """Called once the run has exited or reported the project that left the process behind: the run waits on what
        it kills before either, so a process it stopped no longer exists, or is a zombie, by then."""
        try:
            state = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[0]
        except FileNotFoundError:
            return
        if state != "Z":
            os.kill(pid, signal.SIGKILL)
            self.fail(f"{what} outlived the run")

    def test_the_projects_at_once_share_the_cores_of_the_run_and_never_outnumber_them(self) -> None:
        for what, count, jobs, cores, at_once, share in (
            ("a project alone has every core", 1, 5, 12, 1, 12),
            ("one job has every core, whichever its project", 2, 1, 12, 1, 12),
            ("several jobs share them evenly, and the remainder stays idle", 6, 5, 32, 5, 6),
            ("a machine with few cores runs a project on each", 4, 5, 2, 2, 1),
            ("a machine with one core runs one project at a time", 2, 5, 1, 1, 1),
        ):
            with self.subTest(what):
                self.events.write_text("")
                code, output = self.finish(self.start({f"{index}.Tests": {"seconds": 1} for index in range(count)}, jobs=jobs, cores=cores))

                self.assertEqual(0, code, output)
                self.assertIn(f"Running {count} test project(s), {at_once} at a time on {share} core(s) each.", output)
                self.assertEqual(at_once, self.most_at_once(), "the run did not keep its projects at once running, or ran more")
                self.assertEqual({str(share)}, {threads for _, threads in self.notes("threads")}, "xUnit's threads are not the project's share")
                # The runtime reads the count as hexadecimal.
                self.assertEqual({format(share, "x")}, {heaps for _, heaps in self.notes("heaps")}, "the collector's heaps are not the project's share")

    def test_the_cheapest_projects_run_first_and_the_run_starts_none_after_the_first_failing_one(self) -> None:
        # Near is within CHEAP_SECONDS of its recorded end when Heap fails, so it runs to its end; Slow is far from
        # its end and Alpha and the Python tests have no record, so they are stopped; Beta never starts.
        self.durations.write_text(json.dumps({"Heap.Tests": 1, "Near.Tests": 2, "Slow.Tests": 1000}))
        projects = {
            "Alpha.Tests": {"seconds": waits.UNTIL_STOPPED}, "Beta.Tests": {"seconds": 0.2}, "Slow.Tests": {"seconds": waits.UNTIL_STOPPED},
            "Heap.Tests": {"seconds": 1, "outcome": "Failed"}, "Near.Tests": {"seconds": 2.5, "outcome": "Failed"},
        }
        python = self.write_python_tests(SAMPLE_TESTS + "    def test_waits(self): __import__('time').sleep(600)\n")

        code, output = self.finish(self.start(projects, jobs=4, python=python))

        self.assertEqual(1, code, output)
        started = {"Heap.Tests", "Near.Tests", "Slow.Tests", "Alpha.Tests"}
        self.assertEqual(started, {name for name, _ in self.notes("start")}, "the run did not start the cheapest projects first, or went on after the failure")
        self.assertEqual({"Heap.Tests", "Near.Tests"}, set(dict(self.notes("end"))), "a project far from its end ran on after the failure, or one near it was stopped")
        lines = output.splitlines()
        failed = next(index for index, line in enumerate(lines) if line.startswith("FAIL "))
        self.assertIn("Heap.Tests", lines[failed])
        self.assertEqual("    Heap.Tests.Allocates: System.OutOfMemoryException: Insufficient memory to continue the execution of the program.", lines[failed + 1])
        self.assertTrue(lines[failed + 2].startswith("    log: "), "the failing project's block was split")
        self.assertIn("    Near.Tests.Allocates: System.OutOfMemoryException: Insufficient memory to continue the execution of the program.", lines, "the failure of the project that ran to its end was not reported")
        self.assertFalse([line for line in lines[:-2] if "Python tests of tools/" in line], "the Python tests ran on after the failure")
        self.assertEqual("Not run after the first failure: Python tests of tools/, Slow.Tests, Alpha.Tests, Beta.Tests", lines[-2])
        self.assertTrue(lines[-1].startswith("FAILED") and lines[-1].endswith(": Heap.Tests, Near.Tests"), lines[-1])
        self.assertEqual(1000, self.recorded()["Slow.Tests"], "the stopped run was recorded")
        self.assertEqual({(name, hex(6 << 30)) for name in started}, set(self.notes("heap")), "a test process ran without the heap limit")
        summary = json.loads((self.directory / "checkout" / "out" / suite.SUMMARY_FILE).read_text())
        self.assertEqual([], summary["build_errors"])
        heap = next(project for project in summary["projects"] if project["project"] == "Heap.Tests")
        self.assertEqual("failed", heap["status"])
        self.assertEqual([{"name": "Heap.Tests.Allocates", "message": "System.OutOfMemoryException: Insufficient memory to continue the execution of the program.", "frame": ""}], heap["failures"])

    def write_python_tests(self, source: str) -> list[str]:
        """Writes a Python test module in the run's checkout, as the tool tests are in the real one, and returns it."""
        root = self.directory / "checkout"
        root.mkdir(exist_ok=True)
        (root / "sample_tests.py").write_text(source)
        return ["sample_tests"]

    def test_cheap_projects_start_shortest_first_then_the_slow_ones_longest_first(self) -> None:
        self.durations.write_text(json.dumps({"Cheap2.Tests": 2, "Cheap1.Tests": 1, "Slow100.Tests": 100, "Slow300.Tests": 300}))
        projects = {name: {"seconds": 0.1} for name in ("Cheap2.Tests", "Unrecorded.Tests", "Slow100.Tests", "Cheap1.Tests", "Slow300.Tests")}

        code, output = self.finish(self.start(projects, jobs=1))

        self.assertEqual(0, code, output)
        self.assertEqual(["Cheap1.Tests", "Cheap2.Tests", "Slow300.Tests", "Slow100.Tests", "Unrecorded.Tests"], [name for name, _ in self.notes("start")])

    def test_the_python_tests_start_with_the_run_beside_the_projects_without_taking_a_place(self) -> None:
        # The Python test passes only once A.Tests has started, so it ends while A.Tests still runs.
        beside = (
            "    def test_beside(self):\n"
            "        import pathlib, time\n"
            "        deadline = time.monotonic() + 10\n"
            f"        while 'start A.Tests' not in pathlib.Path({str(self.events)!r}).read_text():\n"
            "            self.assertLess(time.monotonic(), deadline, 'A.Tests did not start beside the Python tests')\n"
            "            time.sleep(0.05)\n"
        )
        python = self.write_python_tests(SAMPLE_TESTS + beside)

        code, output = self.finish(self.start({"A.Tests": {"seconds": 3}, "B.Tests": {"seconds": 0.1}}, jobs=1, python=python))

        self.assertEqual(0, code, output)
        self.assertIn("Running 2 test project(s), 1 at a time on 12 core(s) each, and the Python tests beside them.", output)
        self.assertEqual(1, self.most_at_once(), "the projects ran more than --jobs at a time")
        # A result line holds the job's name, then two spaces.
        reported = [line[11:].split("  ")[0] for line in output.splitlines() if line.startswith("PASS ")]
        self.assertEqual([suite.PYTHON_RESULT, "A.Tests", "B.Tests"], reported, "the Python tests waited for a place of the projects'")

    def test_python_tests_run_beside_the_projects_and_their_failure_stops_the_run(self) -> None:
        self.durations.write_text(json.dumps({"Slow.Tests": 1000}))
        python = self.write_python_tests(SAMPLE_TESTS + "    def test_gamma(self): self.fail('broken')\n")

        code, output = self.finish(self.start({"Slow.Tests": {"seconds": waits.UNTIL_STOPPED}}, jobs=2, python=python))

        self.assertEqual(1, code, output)
        self.assertEqual([], self.notes("end"), "a project far from its end ran on after the Python tests failed")
        lines = output.splitlines()
        self.assertTrue(lines[-1].endswith(": " + suite.PYTHON_RESULT), lines[-1])
        self.assertEqual("Not run after the first failure: Slow.Tests", lines[-2])
        self.assertIn("    sample_tests.Sample.test_gamma: AssertionError: broken", lines)

    def test_only_a_whole_run_that_completes_with_tests_records_its_seconds(self) -> None:
        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.3}, "B.Tests": {"seconds": 0.2, "outcome": "Failed"}}, jobs=1))

        self.assertEqual(1, code, output)
        self.assertEqual({"A.Tests", "B.Tests"}, set(self.recorded()), output)
        self.assertGreaterEqual(self.recorded()["A.Tests"], 0.3)
        for spec, filter, shown in (
            ({"seconds": 0.2}, "Name~C", "PASS "),
            ({"seconds": 0.2, "outcome": "None"}, None, "FAIL       C.Tests  0 passed, 0 failed"),
            ({"seconds": 0.2, "outcome": "Hung"}, None, "HUNG       C.Tests  1 passed, 0 failed"),
        ):
            with self.subTest(spec=spec, filter=filter):
                _, output = self.finish(self.start({"C.Tests": spec}, filter=filter))
                self.assertIn(shown, output, "the run no longer ends the way this case needs")
                self.assertNotIn("C.Tests", self.recorded())

    def test_a_filter_narrows_only_its_projects_and_the_others_run_whole_jobs_at_a_time(self) -> None:
        projects = {"Cheap.Tests": {"seconds": 0.5}, "Other.Tests": {"seconds": 0.5}, "Slow.Tests": {"seconds": 0.5}}
        # The Python tests run from the checkout, which lends them the repository's tools.
        (self.directory / "checkout").mkdir()
        (self.directory / "checkout" / "tools").symlink_to(ROOT / "tools")

        code, output = self.finish(self.start(projects, jobs=3, filter="Camera", narrowed=["Slow.Tests"], python=["tools.test.tests.test_require_suite"]))

        self.assertEqual(0, code, output)
        self.assertEqual({"Cheap.Tests": "-", "Other.Tests": "-", "Slow.Tests": "Camera"}, dict(self.notes("filter")))
        self.assertEqual(3, self.most_at_once(), "the projects did not run three at a time")
        self.assertEqual({"Cheap.Tests", "Other.Tests"}, set(self.recorded()), "a narrowed run was recorded, or a whole one was not")
        python = next(line for line in output.splitlines() if suite.PYTHON_RESULT in line)
        self.assertTrue(python.startswith("PASS ") and " 0 passed" not in python, "the Python tests ran under the filter: " + python)

        # A project that runs whole and finds no test is empty, though the filter narrows another.
        _, output = self.finish(self.start({"Bare.Tests": {"seconds": 0.2, "outcome": "Empty"}, "Slow.Tests": {"seconds": 0.2}}, jobs=1, filter="Camera", narrowed=["Slow.Tests"]))

        self.assertIn("EMPTY      Bare.Tests", output)

    def hold_the_gate_of_another_checkout(self) -> subprocess.Popen:
        out = self.directory / "other"
        out.mkdir()
        holder = subprocess.Popen(
            [sys.executable, "-c", LOCK_HOLDER, str(out), str(self.directory / "tests.lock"), "gate"],
            cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
        )
        self.addCleanup(lambda: (holder.kill(), holder.wait(), holder.stdin.close(), holder.stdout.close()))
        self.assertEqual("held\n", holder.stdout.readline())
        return holder

    def test_a_run_outside_the_gate_does_not_wait_for_the_gate_run_of_another_checkout(self) -> None:
        self.hold_the_gate_of_another_checkout()

        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.2}}))

        self.assertEqual(0, code, output)
        self.assertNotIn("Waiting", output)

    def test_a_gate_run_of_a_project_that_is_not_cheap_waits_for_the_gate_run_of_another_checkout(self) -> None:
        self.durations.write_text(json.dumps({"Cheap.Tests": 1}))
        holder = self.hold_the_gate_of_another_checkout()
        run = self.start({"Cheap.Tests": {"seconds": 0.2}, "A.Tests": {"seconds": 0.2}}, gate=True)

        self.assertEqual("Waiting for the gate run of another checkout to finish...\n", run.stdout.readline())
        self.assertEqual([], self.notes("start"), "the gate run started beside another one")
        holder.kill()
        code, output = self.finish(run)
        self.assertEqual(0, code, output)

    def test_a_gate_run_of_cheap_projects_does_not_wait_for_the_gate_run_of_another_checkout(self) -> None:
        self.durations.write_text(json.dumps({"A.Tests": 1}))
        self.hold_the_gate_of_another_checkout()

        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.2}}, gate=True))

        self.assertEqual(0, code, output)
        self.assertNotIn("Waiting", output)

    def test_a_process_a_project_leaves_behind_ends_with_its_project(self) -> None:
        run = self.start({"Leaky.Tests": {"seconds": 0.5, "extra": "orphan"}, "Slow.Tests": {"seconds": 3, "extra": "detached"}})
        detached = self.wait_for_note("detached", run)

        line = run.stdout.readline()
        while "Leaky.Tests" not in line:
            self.assertNotEqual("", line, "the run ended without reporting the leaky project")
            line = run.stdout.readline()
        self.assertGone(int(self.notes("orphan")[0][1]), "the process the finished project left behind")
        os.kill(detached, 0)  # raises when the cleanup also took what the running project left behind
        self.assertNotIn("Slow.Tests", dict(self.notes("end")), "the test no longer cleans up while another project runs")
        code, output = self.finish(run)
        self.assertEqual(0, code, output)
        self.assertGone(detached, "the process the slow project left behind")

    def test_the_compiler_server_a_build_starts_outlives_the_run(self) -> None:
        code, output = self.finish(self.start({"Build.Tests": {"seconds": 0.2, "extra": "build-server"}}))

        self.assertEqual(0, code, output)
        server = int(self.notes("build-server")[0][1])
        self.addCleanup(self.end, server)
        os.kill(server, 0)  # raises when the run killed it, which later builds would pay for

    def test_the_compiler_server_a_test_starts_ends_with_the_run(self) -> None:
        # It listens in the run's temporary directory, where no later build looks for it.
        code, output = self.finish(self.start({"Build.Tests": {"seconds": 0.2, "extra": "server"}}))

        self.assertEqual(0, code, output)
        self.assertGone(int(self.notes("server")[0][1]), "the compiler server a test started")

    def test_what_the_tests_leave_in_their_temporary_directory_ends_with_the_run(self) -> None:
        python = self.write_python_tests("import tempfile\n" + SAMPLE_TESTS + f"    def test_leaves(self): open({str(self.events)!r}, 'a').write('temporary Python ' + tempfile.mkdtemp() + '\\n')\n")

        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.2}, "B.Tests": {"seconds": 0.2, "outcome": "Failed"}}, python=python))

        self.assertEqual(1, code, output)
        left = [Path(path) for _, path in self.notes("temporary")]
        self.assertEqual(3, len(left), output)
        self.assertEqual(1, len({path.parent for path in left}), "the run's processes do not share its temporary directory")
        self.assertEqual([], list(self.temporary.iterdir()))

    def leave_with_a_killed_run(self) -> Path:
        """Kills a run of the checkout outright, and returns the directory its project left in its temporary directory."""
        killed = self.start({"Stuck.Tests": {"seconds": waits.UNTIL_STOPPED, "extra": "child"}})
        self.wait_for_note("child", killed)
        self.end_group(killed.pid)
        self.finish(killed)
        left = Path(dict(self.notes("temporary"))["Stuck.Tests"])
        self.assertTrue((left / "file").exists(), "the killed run left nothing to delete")
        return left

    def test_a_run_deletes_what_a_killed_run_of_its_checkout_left_and_its_tests_do_not_see_it(self) -> None:
        self.leave_with_a_killed_run()

        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.2}}))

        self.assertEqual(0, code, output)
        self.assertEqual("nothing", dict(self.notes("found"))["A.Tests"])
        self.assertNotIn("Could not delete", output)
        self.assertEqual([], list(self.temporary.iterdir()))

    def test_a_run_says_which_temporary_directory_it_could_not_delete_and_its_tests_do_not_see_it(self) -> None:
        left = self.leave_with_a_killed_run()
        left.chmod(0o500)
        self.addCleanup(left.chmod, 0o700)

        code, output = self.finish(self.start({"A.Tests": {"seconds": 0.2}}))

        self.assertEqual(0, code, output)
        self.assertEqual("nothing", dict(self.notes("found"))["A.Tests"])
        self.assertIn(f"Could not delete the temporary directory {left.parent}: ", output)
        self.assertEqual([left.parent], list(self.temporary.iterdir()), "the run left its own directory")

    def end(self, pid: int) -> None:
        with contextlib.suppress(ProcessLookupError):
            os.kill(pid, signal.SIGKILL)

    def test_a_terminated_run_stops_what_its_projects_started_before_it_releases_its_locks(self) -> None:
        run = self.start({"Stuck.Tests": {"seconds": waits.UNTIL_STOPPED, "extra": "child"}})
        child = self.wait_for_note("child", run)
        # A second run of the checkout waits for its lock, then says whether the child is still there.
        waiter = subprocess.Popen(
            [sys.executable, "-c", LOCK_WAITER, str(self.directory / "checkout" / "out"), str(self.directory / "tests.lock"), str(child)],
            cwd=ROOT, stdout=subprocess.PIPE, text=True,
        )
        self.addCleanup(lambda: (waiter.kill(), waiter.wait(), waiter.stdout.close()))
        self.assertEqual("Waiting for the other test run of this checkout to finish...\n", waiter.stdout.readline())

        run.send_signal(signal.SIGTERM)

        self.assertEqual("gone\n", waiter.stdout.readline(), "the run released its lock while a process of it still ran")
        self.finish(run)

    def test_a_terminated_run_stops_its_projects_and_what_they_started(self) -> None:
        run = self.start({"Stuck.Tests": {"seconds": waits.UNTIL_STOPPED, "extra": "child"}})
        child = self.wait_for_note("child", run)

        run.send_signal(signal.SIGTERM)
        code, output = self.finish(run)

        self.assertEqual(1, code, output)
        self.assertIn("Interrupted.", output)
        self.assertNotIn("Stuck.Tests", dict(self.notes("end")), "the project ran to its end")
        self.assertGone(child, "the process the project started")


if __name__ == "__main__":
    unittest.main()
