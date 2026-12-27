from __future__ import annotations

import contextlib
import dataclasses
import io
import json
import os
import subprocess
from pathlib import Path
import sys
import tempfile
import textwrap
import threading
import unittest
from unittest import mock

from tools.agent import probe
from tools.roms.tests import test_roms
from tools.test import waits

# The targets the tests' CLIs list, of the build_all module probe imports by its own path.
TARGETS = {name: probe.build_all.Target(*dataclasses.astuple(target)) for name, target in test_roms.TARGETS.items()}

# A stand-in for `retrosharp check --json [--target t] <program>` and `retrosharp --target t --out <rom> [<sidecars>]
# [--inputs-out <record>] <program>`, the process boundary of the tool. Each probe program carries, as JSON, what each
# side's compiler reports for it: {"<side>": {"<target>": <outcome>}}, where an outcome is a list of diagnostics,
# "crash", or {"error": <message>} for a failure before any target compiled. A project manifest also lists its declared
# "targets". The side is the name of the directory the script sits in, and "@sdk" in a diagnostic's path stands for
# that directory, as a path inside a compiler's bundled SDK would. A program's "imports" resolve only from the
# libraries given by --lib-path, each a directory whose retrosharp-library.json names its import, as the CLI's do;
# "@lib" in a diagnostic's path stands for the directory of the library imported first. In build mode (--out), targets
# named in "fail" (or "fail": true) exit 1, naming a file of the bundled SDK, and write nothing; otherwise the stand-in writes the ROM, "<program name>
# <target>" unless "rom" gives the side's bytes for the target, and each sidecar asked: symbols, a runtime ABI, and a
# build report whose code owners are those "owners" gives the side for the target. With --inputs-out it records the
# program itself, any existing relative "paths" and per-target "targetPaths", any absolute "outside" paths, its own
# bundled SDK file under `here`, and each resolved --lib-path's retrosharp-library.json, relative to cwd when under cwd
# and absolute otherwise (as BuildInputsRecord.cs does).
FAKE_CLI = textwrap.dedent("""
    import json, pathlib, sys
    here = pathlib.Path(__file__).resolve().parent
    arguments = sys.argv[1:]
    program = pathlib.Path(arguments[-1])
    target = arguments[arguments.index("--target") + 1] if "--target" in arguments else None
    libraries = {}
    for i, argument in enumerate(arguments):
        if argument == "--lib-path":
            path = arguments[i + 1]
            try:
                manifest = json.loads((pathlib.Path(path) / "retrosharp-library.json").read_text())
                if not isinstance(manifest.get("targets", []), list):
                    raise ValueError()
            except ValueError:
                print(json.dumps({"targets": [], "error": "Invalid library manifest."}))
                sys.exit(1)
            libraries[manifest["import"]] = path
    data = json.loads(program.read_text())
    imports = data.get("imports", [])
    unknown = [f"Unknown import '{name}'." for name in imports if name not in libraries]
    for name, path in libraries.items():
        supported = json.loads((pathlib.Path(path) / "retrosharp-library.json").read_text()).get("targets")
        if supported and any(t not in supported for t in ([target] if target else data["targets"])):
            unknown.append(f"Unsupported library '{name}'.")
    def option(name):
        return pathlib.Path(arguments[arguments.index(name) + 1]) if name in arguments else None
    if "--out" in arguments:
        fail = data.get("fail")
        if unknown:
            print(unknown[0], file=sys.stderr)
            sys.exit(1)
        if fail is True or (isinstance(fail, list) and target in fail):
            print(f"build failed on {target} in {here}/sdk/Portable2D/input.rcs", file=sys.stderr)
            sys.exit(1)
        option("--out").write_text(data.get("rom", {}).get(here.name, {}).get(target, f"{program.name} {target}"))
        for name, text in (("--symbols-out", "00:0150 Main"), ("--runtime-abi-out", "{}")):
            if option(name):
                option(name).write_text(text)
        if option("--build-report-out"):
            owners = data.get("owners", {}).get(here.name, {}).get(target, [])
            option("--build-report-out").write_text(json.dumps({"version": 3, "segments": [], "codeOwners": owners}))
        record = option("--inputs-out")
        if record is None:
            sys.exit(0)
        cwd = pathlib.Path.cwd().resolve()
        def named(path):
            resolved = path.resolve()
            try:
                return resolved.relative_to(cwd).as_posix()
            except ValueError:
                return resolved.as_posix()
        raw = [program, here / "sdk/Portable2D/retrosharp-library.json"]
        for name in imports:
            raw.append(pathlib.Path(libraries[name]) / "retrosharp-library.json")
        for rel in [*data.get("paths", []), *data.get("targetPaths", {}).get(target, [])]:
            candidate = program.parent / rel
            if candidate.is_file():
                raw.append(candidate)
        for outside in data.get("outside", []):
            raw.append(pathlib.Path(outside))
        record.write_text(json.dumps({"version": 1, "inputs": sorted({named(path) for path in raw})}))
        sys.exit(0)
    assert arguments[:2] == ["check", "--json"], arguments
    outcomes = data.get(here.name, {})
    targets = [target] if target else data["targets"]
    if any(outcomes.get(t) == "crash" for t in targets):
        print("Unhandled exception. System.InvalidCastException: boom", file=sys.stderr)
        print("   at RetroSharp.Somewhere()", file=sys.stderr)
        sys.exit(134)
    failure = next((outcomes[t] for t in targets if isinstance(outcomes.get(t), dict)), None)
    def placed(d):
        path = d["path"].replace("@sdk", str(here))
        if imports and not unknown:
            path = path.replace("@lib", libraries[imports[0]])
        return {**d, "path": path, "notes": d.get("notes", [])}
    report = ({"targets": [], "error": failure["error"], "diagnostics": []} if failure else
              {"targets": [{"target": t, "errors": unknown, "diagnostics": [] if unknown else [placed(d) for d in outcomes.get(t, [])]}
                           for t in targets],
               "error": None, "diagnostics": []})
    print(json.dumps(report))
    sys.exit(1 if failure or unknown or any(d["severity"] == 1 for t in report["targets"] for d in t["diagnostics"]) else 0)
""")


def error(code: str, path: str, line: int, column: int, message: str = "Something is wrong.", notes=()) -> dict:
    return {"code": code, "severity": 1, "message": message, "path": path,
            "range": {"start": {"line": line, "column": column}, "end": {"line": line, "column": column + 1}},
            "notes": list(notes)}


def warning(code: str, path: str, message: str = "Costly.") -> dict:
    return {**error(code, path, 0, 0, message), "severity": 2}


class ProbeTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.probes = self.root / "probes"
        self.probes.mkdir()
        # The checks take their workers from a budget of cores of the test's own.
        self.enterContext(mock.patch.dict(os.environ, {probe.suite.CORES_VARIABLE: str(self.root / "cores")}))
        self.enterContext(mock.patch.object(probe.suite, "POLL_SECONDS", 0.05))
        self.head = self.compiler("head")
        self.base = self.compiler("base")
        self.out = self.root / "out"
        self.maxDiff = None

    def compiler(self, side: str) -> probe.Compiler:
        directory = self.root / side
        directory.mkdir()
        (directory / "cli.py").write_text(FAKE_CLI)
        return probe.Compiler([sys.executable, str(directory / "cli.py")], directory, (), TARGETS)

    def program(self, relative: str, outcomes: dict, targets: list[str] | None = None) -> Path:
        path = self.probes / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({**outcomes, **({"targets": targets} if targets else {})}))
        return path

    def run_probe(self, targets=tuple(TARGETS), base: bool = False, changed: bool = False) -> str:
        return probe.report(probe.select([self.probes]), {name: TARGETS[name] for name in targets}, self.head,
                            self.base if base else None, changed, jobs=4, out=self.out)

    def built(self, side: str = "head") -> list[str]:
        """The files the run put in a side's directory, by their paths in it."""
        return sorted(path.relative_to(self.out / side).as_posix() for path in (self.out / side).rglob("*") if path.is_file())

    def test_every_program_of_a_directory_is_checked_on_each_target_and_equal_results_share_a_line(self) -> None:
        self.program("a.rcs", {})
        self.program("nested/b.rcs", {"head": {"nes": [error("RS3106", str(self.probes / "nested/b.rcs"), 0, 22, "Use of 'y'.")]}})
        self.program("game/game.retrosharp.json", {"head": {"gb": [warning("RS2006", str(self.probes / "game/src/main.rcs"))]}},
                     targets=["gb", "nes"])
        self.program("game/src/main.rcs", {})
        self.program("lib/retrosharp-library.json", {})
        self.program("lib/helper.rcs", {})
        # Copies of the repository, each holding its root solution: a clone, a worktree and an export with no .git.
        (self.probes / "review/clone/.git").mkdir(parents=True)
        self.program("review/clone/RetroSharp.sln", {})
        self.program("review/clone/samples/s.rcs", {})
        self.program("review/worktree/.git", {})
        self.program("review/worktree/RetroSharp.sln", {})
        self.program("review/worktree/w.rcs", {})
        self.program("scratch/RetroSharp.sln", {})
        self.program("scratch/samples/level/level.retrosharp.json", {})
        self.program("scratch/samples/level/main.rcs", {})
        self.program("scratch/tests/loose.rcs", {})

        text = self.run_probe()

        self.assertEqual(textwrap.dedent("""\
            probes/a.rcs
              gb nes sms gg md  ok
            probes/game/game.retrosharp.json
              gb   1 warning
                warning RS2006 src/main.rcs:1:1 Costly.
              nes  ok
            probes/nested/b.rcs
              gb sms gg md  ok
              nes           1 error
                error RS3106 b.rcs:1:23 Use of 'y'.
            3 programs, 12 program-target results.
            1 .rcs file under project directories is not checked on its own.
            ROMs, symbols and build reports: {head}.
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def with_package(self, compiler: probe.Compiler, name: str, library: str, **manifest) -> probe.Compiler:
        """`compiler` with a plugin package of its own, holding `library`, outside the compiler's directory as a plugin
        project stages it beside the CLI's build and as the base's cache entry keeps it beside the CLI."""
        package = self.root / f"{compiler.directory.name}-packages" / name
        (package / "retrosharp").mkdir(parents=True)
        (package / "retrosharp" / "retrosharp-library.json").write_text(json.dumps({"import": library, **manifest}))
        return dataclasses.replace(compiler, packages=(*compiler.packages, probe.Package(name, package)))

    def test_a_probe_that_imports_a_plugin_product_checks_with_the_package_of_each_compiler(self) -> None:
        self.head = self.with_package(self.head, "RetroSharp.Sdk.Plugins.AI", "RetroSharp.AI")
        self.base = self.with_package(self.base, "RetroSharp.Sdk.Plugins.AI", "RetroSharp.AI")
        inside = error("RS3106", "@lib/src/ai.rcs", 4, 2, "Inside the library, at the same place on both sides.")
        self.program("ai.rcs", {"imports": ["RetroSharp.AI"], "head": {"gb": [inside]}, "base": {"gb": [inside]}})

        text = self.run_probe(base=True, targets=("gb", "nes"))

        self.assertEqual(textwrap.dedent("""\
            probes/ai.rcs
              gb   same  1 error
                error RS3106 <RetroSharp.Sdk.Plugins.AI>/retrosharp/src/ai.rcs:5:3 Inside the library, at the same place on both sides.
              nes  same  ok
            1 program, 2 program-target results.
            0 of 2 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 unchanged
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_only_compatible_libraries_reach_each_project_target_and_loose_program(self) -> None:
        self.head = self.with_package(self.head, "Plugin", "Extra", targets=["gb"])
        self.program("game/retrosharp.json", {"imports": ["Extra"]}, targets=["gb"])
        self.program("multi/retrosharp.json", {}, targets=["gb", "nes"])
        self.program("plain.rcs", {})

        text = self.run_probe(targets=("gb", "nes"))

        self.assertIn("5 program-target results.", text)
        self.assertNotIn("error", text)
        self.assertIn("probes/multi/retrosharp.json.nes", self.built())
        self.assertIn("probes/game/retrosharp.json.gb", self.built())

    def test_bad_library_manifests_are_diagnosed_by_the_compiler(self) -> None:
        self.head = self.with_package(self.head, "Plugin", "Extra", targets="gb")
        self.program("plain.rcs", {})
        self.assertIn("Invalid library manifest.", self.run_probe(targets=("gb",)))
        (self.head.packages[0].directory / "retrosharp/retrosharp-library.json").write_text("{")
        self.assertIn("Invalid library manifest.", self.run_probe(targets=("gb",)))

    def test_a_probe_that_imports_nothing_extra_reports_the_same_with_the_packages_as_without(self) -> None:
        self.program("plain.rcs", {"head": {"nes": [error("RS1400", str(self.probes / "plain.rcs"), 0, 0)]},
                                   "base": {"gb": [warning("RS2006", "@sdk/sdk/Portable2D/input.rcs")]}})
        without = self.run_probe(base=True)
        self.head = self.with_package(self.head, "RetroSharp.Sdk.Plugins.AI", "RetroSharp.AI")
        self.base = self.with_package(self.base, "RetroSharp.Sdk.Plugins.AI", "RetroSharp.AI")

        self.assertEqual(without, self.run_probe(base=True))

    def test_a_target_selection_narrows_loose_programs_and_names_the_projects_it_leaves_empty(self) -> None:
        self.program("a.rcs", {})
        self.program("gb-only/gb-only.retrosharp.json", {}, targets=["gb"])

        text = self.run_probe(targets=("nes",))

        self.assertEqual(textwrap.dedent("""\
            probes/a.rcs
              nes  ok
            1 program, 1 program-target result.
            Projects with none of the selected targets: probes/gb-only/gb-only.retrosharp.json.
            ROMs, symbols and build reports: {head}.
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_with_the_base_each_result_says_whether_the_merge_base_reports_the_same(self) -> None:
        same = error("RS3106", "@sdk/sdk/Portable2D/input.rcs", 2, 4, "Same on both sides, inside each compiler's SDK.")
        moved_note = {"message": "declared here", "path": "x", "range": None}
        self.program("same.rcs", {"head": {"gb": [same]}, "base": {"gb": [same]}})
        self.program("changed.rcs", {"head": {"nes": [error("RS1302", str(self.probes / "changed.rcs"), 1, 4)]},
                                     "base": {"sms": "crash"}})
        self.program("note.rcs", {"head": {"gg": [error("RS1009", "x", 0, 0, notes=[moved_note])]},
                                  "base": {"gg": [error("RS1009", "x", 0, 0)]}})

        text = self.run_probe(base=True, targets=("gb", "nes", "sms", "gg"))

        self.assertEqual(textwrap.dedent("""\
            probes/changed.rcs
              gb gg  same     ok
              nes    CHANGED  1 error
                error RS1302 changed.rcs:2:5 Something is wrong.
                     base     ok
              sms    CHANGED  ok
                     base     crashed (exit 134): Unhandled exception. System.InvalidCastException: boom
            probes/note.rcs
              gb nes sms  same     ok
              gg          CHANGED  1 error
                error RS1009 x:1:1 Something is wrong.
                          base     1 error
                error RS1009 x:1:1 Something is wrong.
            probes/same.rcs
              gb          same  1 error
                error RS3106 <compiler>/sdk/Portable2D/input.rcs:3:5 Same on both sides, inside each compiler's SDK.
              nes sms gg  same  ok
            3 programs, 12 program-target results.
            3 of 12 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 added, 1 removed, 8 unchanged

            probes/changed.rcs.nes: removed (15 bytes)

            probes/changed.rcs.sms: added (15 bytes)
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_changed_prints_only_the_results_that_differ_from_the_base(self) -> None:
        self.program("same.rcs", {})
        self.program("changed.rcs", {"head": {"gb": {"error": "Bad manifest."}}})

        text = self.run_probe(base=True, changed=True, targets=("gb", "nes"))

        self.assertEqual(textwrap.dedent("""\
            probes/changed.rcs
              gb  CHANGED  1 error
                error Bad manifest.
                  base     ok
            2 programs, 4 program-target results.
            1 of 4 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 removed, 3 unchanged

            probes/changed.rcs.gb: removed (14 bytes)
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_with_the_base_a_result_whose_rom_differs_is_changed_and_the_rom_diff_says_how(self) -> None:
        self.program("same.rcs", {})
        self.program("rom.rcs", {"rom": {"base": {"gb": "rom.rcs GB"}},
                                 "owners": {"head": {"gb": [{"owner": "Main", "address": 0x150, "length": 12}]},
                                            "base": {"gb": [{"owner": "Main", "address": 0x150, "length": 10}]}}})

        text = self.run_probe(base=True, targets=("gb", "nes"))

        self.assertEqual(textwrap.dedent("""\
            probes/rom.rcs
              gb   CHANGED  ok
                   ROM      changed
              nes  same     ok
            probes/same.rcs
              gb nes  same  ok
            2 programs, 4 program-target results.
            1 of 4 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 changed, 3 unchanged

            probes/rom.rcs.gb: changed (10 bytes)
              bank 0: 2 byte(s) differ
              code Main: 10 -> 12 bytes (+2)
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_changed_prints_a_result_whose_rom_alone_differs(self) -> None:
        self.program("same.rcs", {})
        self.program("rom.rcs", {"rom": {"base": {"nes": "other"}}})

        text = self.run_probe(base=True, changed=True, targets=("nes",))

        self.assertEqual(["probes/rom.rcs", "  nes  CHANGED  ok", "       ROM      changed",
                          "2 programs, 2 program-target results.", "1 of 2 program-target results differ from the merge base."],
                         text.splitlines()[:5])

    def test_each_side_keeps_the_rom_and_sidecars_of_every_result_without_errors_in_place_of_an_earlier_runs(self) -> None:
        self.program("a.rcs", {"head": {"nes": [error("RS3106", str(self.probes / "a.rcs"), 0, 0)]}})
        self.program("game/game.retrosharp.json", {}, targets=["sms"])
        stale = self.out / "head" / "probes" / "gone.rcs.gb"
        stale.parent.mkdir(parents=True)
        stale.write_text("an earlier run's ROM")

        self.run_probe(base=True, targets=("gb", "nes", "sms"))

        def outputs(rom: str, sidecars: tuple[str, ...]) -> list[str]:
            return [rom, *(f"{rom}.{sidecar}" for sidecar in sidecars)]
        # A runtime ABI only on the Game Boy and the NES, as build_all.py writes it.
        gb, nes = (outputs(f"probes/a.rcs.{target}", ("build-report.json", "runtime-abi.json", "sym")) for target in ("gb", "nes"))
        sms, game = (outputs(rom, ("build-report.json", "sym")) for rom in ("probes/a.rcs.sms", "probes/game/game.retrosharp.json.sms"))
        self.assertEqual((sorted(gb + sms + game), sorted(gb + nes + sms + game)), (self.built("head"), self.built("base")))
        self.assertEqual("a.rcs gb", (self.out / "head" / "probes/a.rcs.gb").read_text())

    def test_programs_of_two_directories_of_the_same_name_print_and_build_apart(self) -> None:
        roots = [self.root / "one" / "probes", self.root / "two" / "probes"]
        for root, rom in zip(roots, ({}, {"rom": {"base": {"gb": "a.rcs gB"}}})):
            root.mkdir(parents=True)
            (root / "a.rcs").write_text(json.dumps(rom))

        text = probe.report(probe.select(roots), {"gb": TARGETS["gb"]}, self.head, self.base, False, jobs=4, out=self.out)

        self.assertEqual(textwrap.dedent("""\
            one/probes/a.rcs
              gb  same  ok
            two/probes/a.rcs
              gb  CHANGED  ok
                  ROM      changed
            2 programs, 2 program-target results.
            1 of 2 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 changed, 1 unchanged

            two/probes/a.rcs.gb: changed (8 bytes)
              bank 0: 1 byte(s) differ
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_a_file_given_alone_prints_and_builds_by_its_name(self) -> None:
        program = self.program("a.rcs", {})

        text = probe.report(probe.select([program]), {"gb": TARGETS["gb"]}, self.head, None, False, jobs=4, out=self.out)

        self.assertEqual("a.rcs", text.splitlines()[0])
        self.assertEqual(["a.rcs.gb", "a.rcs.gb.build-report.json", "a.rcs.gb.runtime-abi.json", "a.rcs.gb.sym"], self.built())

    def test_a_program_a_link_names_prints_and_builds_by_the_link(self) -> None:
        shared = self.root / "shared"
        (shared / "lib").mkdir(parents=True)
        (shared / "s.rcs").write_text("{}")
        (shared / "lib" / "s.rcs").write_text("{}")
        (self.probes / "linked.rcs").symlink_to(shared / "s.rcs")
        (self.probes / "lib").symlink_to(shared / "lib", target_is_directory=True)

        text = self.run_probe(targets=("gb",))

        self.assertEqual(["probes/lib/s.rcs", "  gb  ok", "probes/linked.rcs", "  gb  ok"], text.splitlines()[:4])
        self.assertEqual(["probes/lib/s.rcs.gb", "probes/linked.rcs.gb"], [path for path in self.built() if path.endswith(".gb")])

    def test_a_project_that_fails_before_any_target_compiles_builds_nothing_and_prints_its_result(self) -> None:
        self.program("bad/bad.retrosharp.json", {"head": {"gb": {"error": "Bad manifest."}}, "base": {"gb": {"error": "Bad manifest."}}},
                     targets=["gb"])
        # A failure before any target with warnings only, as the CLI reports a project's diagnostics, which names no target either.
        self.program("quiet/quiet.retrosharp.json", {"head": {"gb": {"error": None}}, "base": {"gb": {"error": None}}}, targets=["gb"])

        text = self.run_probe(base=True, targets=("gb",))

        self.assertEqual(textwrap.dedent("""\
            probes/bad/bad.retrosharp.json
              all  same  1 error
                error Bad manifest.
            probes/quiet/quiet.retrosharp.json
              all  same  ok
            2 programs, 2 program-target results.
            0 of 2 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: no ROMs
            """).format(head=self.out / "head", base=self.out / "base"), text)

    def test_a_build_that_fails_after_a_clean_check_is_an_error_of_its_result_that_compares_as_the_checks_do(self) -> None:
        self.program("late.rcs", {"fail": ["nes"]})

        text = self.run_probe(base=True, targets=("gb", "nes"))

        self.assertEqual(textwrap.dedent("""\
            probes/late.rcs
              gb   same  ok
              nes  same  1 error
                error build failed on nes in <compiler>/sdk/Portable2D/input.rcs
            1 program, 2 program-target results.
            0 of 2 program-target results differ from the merge base.
            ROMs, symbols and build reports: {head}; the merge base's: {base}.

            ROM diff: 1 unchanged
            """).format(head=self.out / "head", base=self.out / "base"), text)
        self.assertNotIn("probes/late.rcs.nes", self.built())

    def test_long_messages_and_many_diagnostics_are_bounded(self) -> None:
        path = str(self.probes / "many.rcs")
        self.program("many.rcs", {"head": {"gb": [error(f"RS{index}", path, index, 0, "x" * 500) for index in range(10)]}})

        text = self.run_probe(targets=("gb",))

        lines = text.splitlines()[:-1]
        self.assertEqual(probe.DIAGNOSTICS_SHOWN + 4, len(lines))
        self.assertTrue(all(len(line) < probe.MESSAGE_LIMIT + 40 for line in lines))
        self.assertEqual(f"    … and {10 - probe.DIAGNOSTICS_SHOWN} more", lines[-2])

    def test_a_missing_path_or_a_file_that_is_no_program_is_a_usage_error(self) -> None:
        readme = self.probes / "README.md"
        readme.write_text("notes")
        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            statuses = [probe.main([str(self.probes), str(self.root / "missing")]),
                        probe.main([str(readme)])]
            with self.assertRaises(SystemExit) as changed_alone:
                probe.main(["--changed", str(self.probes)])

        self.assertEqual([2, 2], statuses)
        self.assertEqual(2, changed_alone.exception.code)
        self.assertIn("No such file or directory", stderr.getvalue())
        self.assertIn("Not a .rcs file or a project manifest", stderr.getvalue())
        self.assertIn("--changed needs --base", stderr.getvalue())

    def test_inputs_digest_the_probes_scripts_and_take_no_program(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()) as digest:
            status = probe.main(["--inputs"])
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as with_a_path:
            probe.main(["--inputs", str(self.probes)])
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as without_paths:
            probe.main([])

        self.assertEqual((0, True, 2, 2), (status, bool(digest.getvalue().strip()), with_a_path.exception.code, without_paths.exception.code))

    def test_the_checks_wait_for_a_free_core_of_the_budget_the_mutation_runs_share(self) -> None:
        self.enterContext(contextlib.redirect_stdout(io.StringIO()))
        self.program("a.rcs", {})
        holding, release = threading.Event(), threading.Event()

        def hold_every_core() -> None:
            with probe.suite.cores(len(os.sched_getaffinity(0)), lambda: False):
                holding.set()
                release.wait()

        holder = threading.Thread(target=hold_every_core)
        holder.start()
        self.addCleanup(holder.join)
        self.addCleanup(release.set)
        waits.until(holding.is_set, holder, "a run holding every core of the budget")
        reports: list[str] = []
        checker = threading.Thread(target=lambda: reports.append(self.run_probe()))
        checker.start()
        self.addCleanup(checker.join)

        self.assertFalse(waits.within(0.5, lambda: reports), "the probe checked while every core of the budget was held")
        release.set()
        self.assertIn("a.rcs", waits.until(lambda: reports, checker, "the probe checking once a core freed")[0])

    def test_a_directory_that_holds_no_program_exits_3_so_a_caller_can_skip_it(self) -> None:
        (self.probes / "README.md").write_text("notes")
        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            status = probe.main([str(self.probes)])

        self.assertEqual(3, status)
        self.assertIn("No probe program selected", stderr.getvalue())


class BaseCompilerTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name) / "cache"
        self.builder = Path(directory.name) / "build_all.py"
        self.builder.write_text("one version of the builder")
        self.built: list[str] = []

    def compiler(self, commit: str) -> probe.Compiler | None:
        def build(out: Path) -> int:
            self.built.append(commit)
            (out / "cli").mkdir(parents=True)
            (out / "cli" / "RetroSharp.Cli.dll").write_text(commit)
            probe.store_targets(out, TARGETS)
            return 0

        return probe.base_compiler(self.root, commit, self.builder, build)

    def test_the_merge_base_compiler_is_built_once_per_commit_and_runs_from_its_cache_entry(self) -> None:
        first = self.compiler("one")
        again = self.compiler("one")
        other = self.compiler("two")

        self.assertEqual(["one", "two"], self.built)
        self.assertEqual(first, again)
        self.assertEqual("one", (first.directory / "RetroSharp.Cli.dll").read_text())
        self.assertEqual("two", (other.directory / "RetroSharp.Cli.dll").read_text())
        self.assertEqual(["dotnet", str(first.directory / "RetroSharp.Cli.dll")], first.command)
        self.assertEqual(TARGETS, first.targets)

    def test_a_merge_base_whose_compiler_does_not_build_gives_none(self) -> None:
        self.assertIsNone(probe.base_compiler(self.root, "one", self.builder, lambda out: 1))

    def test_the_merge_base_compiler_runs_with_the_packages_its_build_staged_in_the_cache_entry(self) -> None:
        def build(out: Path) -> int:
            (out / "cli").mkdir(parents=True)
            (out / "packages" / "RetroSharp.Sdk.Plugins.AI" / "retrosharp").mkdir(parents=True)
            probe.store_targets(out, TARGETS)
            return 0

        compiler = probe.base_compiler(self.root, "one", self.builder, build)

        self.assertEqual([probe.Package("RetroSharp.Sdk.Plugins.AI", compiler.directory.parent / "packages" / "RetroSharp.Sdk.Plugins.AI")],
                         list(compiler.packages))


class PackagesTests(unittest.TestCase):
    """The plugin packages a checkout's game and sample manifests declare, which every probe compiler runs with."""

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = Path(directory.name)
        (self.repo / "samples").mkdir()
        project = "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj"
        entries = [{"id": "ai", "path": "samples/ai/ai.retrosharp.json", "targets": ["gb", "sms"], "pluginProjects": [project]},
                   {"id": "ai-too", "path": "samples/ai-too/ai.retrosharp.json", "targets": ["gb"], "pluginProjects": [project]},
                   {"id": "plain", "path": "samples/plain/plain.retrosharp.json", "targets": ["nes"]}]
        (self.repo / "samples" / "manifest.json").write_text(json.dumps({"samples": entries}))

    def build(self, repo: Path, relative: str, assembly: str, what: str) -> list[str]:
        output = repo / Path(relative).parent / "bin" / "Release" / "net10.0"
        (output / "package").mkdir(parents=True, exist_ok=True)
        (output / "package" / "retrosharp-package.json").write_text("{}")
        return ["dotnet", str(output / f"{assembly}.dll")]

    def test_the_plugin_project_the_manifests_declare_gives_its_staged_package_named_after_the_project(self) -> None:
        with mock.patch.object(probe.build_all, "build_assembly", side_effect=self.build):
            packages = probe.packages(self.repo, TARGETS)

        self.assertEqual((probe.Package("RetroSharp.Sdk.Plugins.AI",
                                        self.repo / "src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package"),), packages)

    def test_a_plugin_project_that_does_not_build_gives_none(self) -> None:
        with mock.patch.object(probe.build_all, "build_assembly", return_value=None):
            self.assertIsNone(probe.packages(self.repo, TARGETS))

    def test_a_compiler_whose_packages_do_not_build_is_none_as_one_whose_cli_does_not_build_or_lists_no_targets(self) -> None:
        cli = ["dotnet", str(self.repo / "cli" / "RetroSharp.Cli.dll")]
        package = probe.Package("RetroSharp.Sdk.Plugins.AI", self.repo / "package")

        with mock.patch.object(probe.build_all, "list_targets", return_value=TARGETS):
            compilers = (probe.compiler_of(self.repo, cli, lambda targets: None),
                         probe.compiler_of(self.repo, None, lambda targets: (package,)),
                         probe.compiler_of(self.repo, cli, lambda targets: (package,)))
        with mock.patch.object(probe.build_all, "list_targets", return_value=None):
            unlisted = probe.compiler_of(self.repo, cli, lambda targets: (package,))

        self.assertEqual((None, None, probe.Compiler(cli, self.repo / "cli", (package,), TARGETS), None), (*compilers, unlisted))


# What the fake checkout's project names by relative path, as a sample names a tileset in samples/shared and a game
# names a library in sdk/, and the file each resolves to in the checkout.
NAMED_PATHS = {"../shared/art/tiles.tsx": "samples/shared/art/tiles.tsx",
               "../../sdk/Lib/retrosharp-library.json": "sdk/Lib/retrosharp-library.json",
               "../../games/shared/lib/retrosharp-library.json": "games/shared/lib/retrosharp-library.json"}


class CopyTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.checkout = self.root / "checkout"
        self.destination = self.root / "probe"
        self.enterContext(mock.patch.dict(os.environ, {probe.suite.CORES_VARIABLE: str(self.root / "cores")}))
        self.enterContext(mock.patch.object(probe.suite, "POLL_SECONDS", 0.05))
        # The fake compiler and its plugin package sit inside the checkout, as the real CLI and staged plugin packages
        # sit under src/.../bin/Release, so the tests verify copy excludes both.
        cli_dir = self.checkout / "src/cli"
        cli_dir.mkdir(parents=True)
        (cli_dir / "cli.py").write_text(FAKE_CLI)
        (cli_dir / "sdk/Portable2D").mkdir(parents=True)
        (cli_dir / "sdk/Portable2D/retrosharp-library.json").write_text("{}")
        pkg_dir = self.checkout / "src/pkg"
        (pkg_dir / "retrosharp").mkdir(parents=True)
        (pkg_dir / "retrosharp/retrosharp-library.json").write_text(json.dumps({"import": "RetroSharp.AI"}))
        self.compiler = probe.Compiler([sys.executable, str(cli_dir / "cli.py")], cli_dir,
                                       (probe.Package("RetroSharp.Sdk.Plugins.AI", pkg_dir),), TARGETS)
        self.compiler_calls = 0
        self.write("samples/level/level.retrosharp.json",
                   json.dumps({"targets": ["gb", "nes"], "imports": ["RetroSharp.AI"], "paths": list(NAMED_PATHS)}))
        self.write("samples/level/src/main.rcs", "Scene.Load(\"../shared/art/tiles.tsx\");")
        self.write("samples/level/bin/stale.gb", "a build output")
        self.write("samples/loose/loose.rcs", json.dumps({"paths": ["../shared/art/tiles.tsx"]}))
        self.write("samples/shared/art/tiles.tsx", "<tileset/>")
        self.write("samples/shared/art/unused.tsx", "<unused/>")
        self.write("sdk/Lib/retrosharp-library.json", "{}")

    def get_compiler(self) -> probe.Compiler:
        self.compiler_calls += 1
        return self.compiler

    def write(self, relative: str, text: str) -> None:
        path = self.checkout / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text)

    def git(self, *arguments: str) -> str:
        return subprocess.run(["git", "-c", "user.name=probe", "-c", "user.email=probe@example.invalid", *arguments],
                              cwd=self.checkout, check=True, capture_output=True, text=True).stdout.strip()

    def test_every_path_a_copied_project_names_resolves_to_the_file_it_resolves_to_in_the_checkout(self) -> None:
        self.write("games/shared/lib/retrosharp-library.json", "{}")

        printed = probe.copy(self.checkout, [self.checkout / "samples/level", self.checkout / "samples/loose"],
                             self.destination, self.get_compiler)

        project = self.destination / "samples/level"
        self.assertEqual({named: (self.checkout / original).read_text() for named, original in NAMED_PATHS.items()},
                         {named: (project / named).read_text() for named in NAMED_PATHS})
        self.assertEqual([project / "level.retrosharp.json", self.destination / "samples/loose"], printed)
        self.assertFalse((project / "bin").exists())
        self.assertFalse((self.destination / "samples/shared/art/unused.tsx").exists())
        self.assertFalse((self.destination / "src").exists())

    def test_a_ref_copies_the_files_of_that_commit_and_leaves_the_checkout_as_it_is(self) -> None:
        self.git("init", "-q")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "level")
        commit = self.git("rev-parse", "HEAD")
        self.write("samples/shared/art/tiles.tsx", "<tileset edited='after the commit'/>")
        self.write("games/shared/lib/retrosharp-library.json", "{}")

        probe.copy(self.checkout, [self.checkout / "samples/level"], self.destination, self.get_compiler, commit)

        self.assertEqual("<tileset/>", (self.destination / "samples/level/../shared/art/tiles.tsx").read_text())
        self.assertEqual("<tileset edited='after the commit'/>", (self.checkout / "samples/shared/art/tiles.tsx").read_text())
        self.assertFalse((self.destination / "games").exists())

    def test_a_project_reading_a_sibling_projects_files_copies_only_those_files_and_no_other_manifest(self) -> None:
        self.write("src/pkg/retrosharp/retrosharp-library.json", json.dumps({"import": "RetroSharp.AI", "targets": ["gb"]}))
        outside_file = self.root / "outside.png"
        outside_file.write_text("outside")
        self.write("samples/other/other.retrosharp.json", json.dumps({"targets": ["gb"], "paths": []}))
        self.write("samples/other/src/main.rcs", "// sibling source")
        self.write("samples/other/assets/rooms.tsj", "<rooms/>")
        self.write("samples/other/assets/tiles.png", "gb-tiles")
        self.write("samples/other/assets/tiles.nes.png", "nes-tiles")
        self.write("samples/other/assets/unused.png", "unused")
        self.write("samples/level/level.retrosharp.json", json.dumps({
            "targets": ["gb", "nes"],
            "paths": ["../other/assets/rooms.tsj", "../other/assets/tiles.png"],
            "targetPaths": {"nes": ["../other/assets/tiles.nes.png"]},
            "outside": [str(outside_file)],
        }))

        printed = probe.copy(self.checkout, [self.checkout / "samples/level"], self.destination, self.get_compiler)

        self.assertEqual([self.destination / "samples/level/level.retrosharp.json"], printed)
        self.assertEqual("<rooms/>", (self.destination / "samples/other/assets/rooms.tsj").read_text())
        self.assertEqual("gb-tiles", (self.destination / "samples/other/assets/tiles.png").read_text())
        self.assertEqual("nes-tiles", (self.destination / "samples/other/assets/tiles.nes.png").read_text())
        self.assertFalse((self.destination / "samples/other/other.retrosharp.json").exists())
        self.assertFalse((self.destination / "samples/other/src").exists())
        self.assertFalse((self.destination / "samples/other/assets/unused.png").exists())
        self.assertEqual([self.destination / "samples/level/level.retrosharp.json"],
                         [program.path for program in probe.select([self.destination]).programs])

    def test_a_program_succeeding_on_some_targets_copies_their_inputs_and_total_build_failure_refuses(self) -> None:
        self.write("samples/gb-only/only.rcs", json.dumps({"paths": ["../shared/art/tiles.tsx"], "fail": ["nes", "sms", "gg"]}))
        probe.copy(self.checkout, [self.checkout / "samples/gb-only"], self.root / "loose-ok", self.get_compiler)
        self.assertEqual("<tileset/>", (self.root / "loose-ok/samples/shared/art/tiles.tsx").read_text())

        self.write("samples/broken/broken.retrosharp.json", json.dumps({"targets": ["gb", "nes"], "fail": True}))
        broken_dest = self.root / "broken-out"
        error_text = self.refusal([self.checkout / "samples/broken"], broken_dest)
        self.assertIn("samples/broken/broken.retrosharp.json", error_text)
        self.assertIn("--ref", error_text)
        self.assertFalse(broken_dest.exists())

    def test_a_directory_that_is_no_project_directory_of_the_checkout_is_a_usage_error_that_names_it(self) -> None:
        outside = self.root / "elsewhere"
        outside.mkdir()
        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            status = probe.main(["copy", str(outside), str(self.destination)])
        shared = self.refusal([self.checkout / "samples/shared"], self.destination)
        nested = self.refusal([self.checkout / "samples/level/src"], self.destination)
        missing = self.refusal([self.checkout / "samples/missing"], self.destination)
        self.write(".claude/worktrees/other/samples/level/main.rcs", "// another checkout's sample")
        hidden = self.refusal([self.checkout / ".claude/worktrees/other/samples/level"], self.destination)
        self.write("templates/Lib/retrosharp-library.json", "{}")
        self.write("templates/Lib/src/lib.rcs", "// a library's source")
        library = self.refusal([self.checkout / "templates/Lib/src"], self.destination)

        self.assertEqual(2, status)
        self.assertEqual(0, self.compiler_calls)
        self.assertIn(str(outside), stderr.getvalue())
        self.assertIn("samples/shared", shared)
        self.assertIn("samples/level/src", nested)
        self.assertIn("samples/missing", missing)
        self.assertIn(".claude/worktrees/other/samples/level", hidden)
        self.assertIn("templates/Lib/src", library)
        self.assertFalse(self.destination.exists())

    def test_a_destination_inside_the_checkout_or_holding_the_copy_already_is_a_usage_error(self) -> None:
        probe.copy(self.checkout, [self.checkout / "samples/level"], self.destination, self.get_compiler)
        calls_before_same = self.compiler_calls

        inside = self.refusal([self.checkout / "samples/loose"], self.checkout / "probe")
        same_project = self.refusal([self.checkout / "samples/level"], self.destination)
        self.assertEqual(calls_before_same, self.compiler_calls)
        again = self.refusal([self.checkout / "samples/loose"], self.destination)

        self.assertIn(str(self.checkout / "probe"), inside)
        self.assertIn(str(self.destination / "samples/shared/art/tiles.tsx"), again)
        self.assertIn(str(self.destination / "samples/level"), same_project)
        self.assertFalse((self.destination / "samples/loose").exists())

    def test_copy_exits_1_when_the_compiler_does_not_build(self) -> None:
        self.git("init", "-q")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "level")
        sample = self.checkout / "samples/level"
        with mock.patch.object(probe, "repo_root", return_value=self.checkout), \
             mock.patch.object(probe, "head_compiler", return_value=None), contextlib.redirect_stderr(io.StringIO()):
            head_status = probe.main(["copy", str(sample), str(self.destination)])
        with mock.patch.object(probe, "repo_root", return_value=self.checkout), \
             mock.patch.object(probe, "head_compiler", side_effect=AssertionError("expected merge_base_compiler")), \
             mock.patch.object(probe, "merge_base_compiler", return_value=None), contextlib.redirect_stderr(io.StringIO()):
            base_status = probe.main(["copy", str(sample), str(self.destination), "--ref", "HEAD"])

        self.assertEqual((1, 1), (head_status, base_status))
        self.assertFalse(self.destination.exists())

    def refusal(self, directories: list[Path], destination: Path) -> str:
        with self.assertRaises(probe.CopyError) as refused:
            probe.copy(self.checkout, directories, destination, self.get_compiler)
        return str(refused.exception)


if __name__ == "__main__":
    unittest.main()
