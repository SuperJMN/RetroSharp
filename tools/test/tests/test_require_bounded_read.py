from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


HOOK = Path(__file__).resolve().parents[1] / "require_bounded_read.py"


class BoundedReadHookTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def file(self, name: str, lines: int) -> str:
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("line\n" * lines, encoding="utf-8")
        return str(path)

    def test_an_unbounded_read_of_a_large_file_is_blocked_and_explained(self) -> None:
        large = self.file("Large.cs", 801)
        result = run_hook(read(large))

        self.assertEqual(2, result.returncode)
        self.assertIn(f"Grep with a path and head_limit on {large}", result.stderr)
        self.assertIn(f"Read with offset and limit on {large}", result.stderr)
        self.assertNotIn("sed -n", result.stderr)

    def test_a_bounded_read_or_a_small_file_passes(self) -> None:
        large = self.file("Large.cs", 801)
        for call in [read(large, limit=80), read(large, offset=400, limit=80), read(self.file("Small.cs", 800))]:
            with self.subTest(call=call):
                self.assertEqual(0, run_hook(call).returncode)

    def test_a_saved_tool_output_needs_a_limit_even_when_small(self) -> None:
        saved = self.file("session/tool-results/abc.txt", 3)

        self.assertEqual(2, run_hook(read(saved)).returncode)
        self.assertEqual(2, run_hook(read(saved, offset=1)).returncode)
        self.assertEqual(0, run_hook(read(saved, limit=40)).returncode)

    def test_files_read_by_their_own_rules_other_tools_and_bad_input_pass(self) -> None:
        large = self.file("Large.cs", 2000)
        for call in [
            read(self.file("notes.pdf", 2000)),
            read(self.file("image.png", 2000)),
            read(self.file("session/tool-results/mcp-gameboy_debug-blob-1.png", 3)),
            read(str(self.root / "missing.cs")),
            read(str(self.root)),
            {"tool_name": "Bash", "tool_input": {"command": f"cat {large}"}},
        ]:
            with self.subTest(call=call):
                result = run_hook(call)
                self.assertEqual((0, ""), (result.returncode, result.stdout))
        self.assertEqual(0, run_hook("not json").returncode)

    def test_a_bash_output_over_the_char_bound_is_truncated_with_the_read_guidance(self) -> None:
        lines = [f"line {i:04d} " + "x" * 60 + "\n" for i in range(420)]
        call = bash_post("cat Large.cs", stdout="".join(lines))

        result = run_hook(call)

        self.assertEqual((0, ""), (result.returncode, result.stderr))
        payload = json.loads(result.stdout)
        hook_out = payload["hookSpecificOutput"]
        self.assertEqual("PostToolUse", hook_out["hookEventName"])
        updated = hook_out["updatedToolOutput"]
        self.assertFalse(updated["interrupted"])
        self.assertFalse(updated["isImage"])
        self.assertFalse(updated["noOutputExpected"])
        self.assertLessEqual(len(updated["stdout"]) + len(updated["stderr"]), 12_000)
        self.assertIn("line 0000", updated["stdout"])
        self.assertIn("line 0419", updated["stdout"])
        self.assertNotIn("line 0210", updated["stdout"])
        self.assertIn("Grep with a path and head_limit", updated["stdout"])
        self.assertIn("Read with offset and limit", updated["stdout"])
        self.assertNotIn("sed -n", updated["stdout"])

    def test_a_bash_output_over_the_line_bound_is_truncated_even_when_short_in_chars(self) -> None:
        call = bash_post("cat ShortLines.cs", stdout="".join(f"{i}\n" for i in range(801)))

        result = run_hook(call)

        self.assertEqual((0, ""), (result.returncode, result.stderr))
        updated = json.loads(result.stdout)["hookSpecificOutput"]["updatedToolOutput"]
        self.assertLessEqual(line_count(updated["stdout"]), 800)
        self.assertIn("0\n", updated["stdout"])
        self.assertIn("800", updated["stdout"])
        self.assertIn("offset and limit", updated["stdout"])

    def test_a_persisted_bash_output_emits_additional_context_with_guidance_and_size(self) -> None:
        saved = "/tmp/claude-session/tool-results/big.txt"
        with self.subTest("reports persistedOutputSize and saved path"):
            call = bash_post("cat Big.cs", stdout="x" * 30_000, persistedOutputPath=saved, persistedOutputSize=82_693)
            result = run_hook(call)
            self.assertEqual((0, ""), (result.returncode, result.stderr))
            hook_out = json.loads(result.stdout)["hookSpecificOutput"]
            self.assertEqual("PostToolUse", hook_out["hookEventName"])
            self.assertNotIn("updatedToolOutput", hook_out)
            ctx = hook_out["additionalContext"]
            self.assertIn("82693-character", ctx)
            self.assertIn(f"Grep with a path and head_limit on {saved}", ctx)
            self.assertIn(f"Read with offset and limit on {saved}", ctx)
            self.assertNotIn("sed -n", ctx)

        with self.subTest("falls back to stdout length when persistedOutputSize is absent"):
            call = bash_post("cat Big.cs", stdout="x" * 30_000, persistedOutputPath=saved)
            result = run_hook(call)
            ctx = json.loads(result.stdout)["hookSpecificOutput"]["additionalContext"]
            self.assertIn("30000-character", ctx)

    def test_a_bash_output_within_the_bounds_or_an_image_passes_unchanged(self) -> None:
        for call in [
            bash_post("sed -n 1,80p Small.cs", stdout="x" * 12_000),
            bash_post("cat Exact.cs", stdout="a\n" * 800),
            bash_post("cat img.png", stdout="x" * 30_000, isImage=True),
        ]:
            with self.subTest(call=call):
                result = run_hook(call)
                self.assertEqual((0, "", ""), (result.returncode, result.stdout, result.stderr))

    def test_bash_truncation_bounds_combined_stdout_and_stderr_and_preserves_small_stderr(self) -> None:
        huge = "".join(f"row {i:04d} " + "y" * 60 + "\n" for i in range(360))

        with self.subTest("huge stdout with small stderr keeps stderr intact"):
            res = run_hook(bash_post("cmd", stdout=huge, stderr="error: failed here\n"))
            updated = json.loads(res.stdout)["hookSpecificOutput"]["updatedToolOutput"]
            self.assertEqual("error: failed here\n", updated["stderr"])
            self.assertLessEqual(len(updated["stdout"]) + len(updated["stderr"]), 12_000)
            self.assertIn("offset and limit", updated["stdout"])

        with self.subTest("huge stderr alone is truncated with guidance"):
            res = run_hook(bash_post("cmd", stdout="", stderr=huge))
            updated = json.loads(res.stdout)["hookSpecificOutput"]["updatedToolOutput"]
            self.assertEqual("", updated["stdout"])
            self.assertLessEqual(len(updated["stderr"]), 12_000)
            self.assertIn("row 0000", updated["stderr"])
            self.assertIn("row 0359", updated["stderr"])
            self.assertIn("offset and limit", updated["stderr"])

        with self.subTest("huge stdout and huge stderr together fit the bound"):
            res = run_hook(bash_post("cmd", stdout=huge, stderr=huge))
            updated = json.loads(res.stdout)["hookSpecificOutput"]["updatedToolOutput"]
            self.assertLessEqual(len(updated["stdout"]) + len(updated["stderr"]), 12_000)
            self.assertIn("row 0000", updated["stdout"])
            self.assertIn("row 0359", updated["stderr"])
            self.assertEqual(1, (updated["stdout"] + updated["stderr"]).count("offset and limit"))

        with self.subTest("single line over the bound with no newlines is still bounded"):
            res = run_hook(bash_post("cmd", stdout="A" * 15_000 + "B" * 15_000))
            updated = json.loads(res.stdout)["hookSpecificOutput"]["updatedToolOutput"]
            self.assertLessEqual(len(updated["stdout"]), 12_000)
            self.assertTrue(updated["stdout"].startswith("A"))
            self.assertIn("B", updated["stdout"])

        with self.subTest("single huge stdout line with many short stderr lines keeps both bounded"):
            res = run_hook(bash_post("cmd", stdout="A" * 10_000 + "B" * 10_000, stderr="".join(f"e{i}\n" for i in range(900))))
            updated = json.loads(res.stdout)["hookSpecificOutput"]["updatedToolOutput"]
            self.assertLessEqual(len(updated["stdout"]) + len(updated["stderr"]), 12_000)
            self.assertLessEqual(line_count(updated["stdout"]) + line_count(updated["stderr"]), 800)
            self.assertTrue(updated["stdout"].startswith("A"))
            self.assertIn("B", updated["stdout"])
            self.assertIn("e0\n", updated["stderr"])
            self.assertIn("e899", updated["stderr"])

    def test_settings_registers_require_bounded_read_for_bash_post_tool_use(self) -> None:
        settings = json.loads((HOOK.parents[2] / ".claude" / "settings.json").read_text(encoding="utf-8"))
        entries = settings.get("hooks", {}).get("PostToolUse", [])
        bash_commands = [
            hook.get("command", "")
            for entry in entries
            if entry.get("matcher") == "Bash"
            for hook in entry.get("hooks", [])
        ]
        self.assertTrue(
            any("tools/test/require_bounded_read.py" in cmd for cmd in bash_commands),
            f"Expected Bash PostToolUse hook for require_bounded_read.py, got: {bash_commands}",
        )


def line_count(text: str) -> int:
    return 0 if not text else text.count("\n") + (0 if text.endswith("\n") else 1)


def read(path: str, **bounds: int) -> dict:
    return {"tool_name": "Read", "tool_input": {"file_path": path, **bounds}}


def bash_post(command: str, *, stdout: str = "", stderr: str = "", **extra: object) -> dict:
    response = {"stdout": stdout, "stderr": stderr, "interrupted": False, "isImage": False, "noOutputExpected": False, **extra}
    return {"hook_event_name": "PostToolUse", "tool_name": "Bash", "tool_input": {"command": command}, "tool_response": response}


def run_hook(call: dict | str) -> subprocess.CompletedProcess:
    text = call if isinstance(call, str) else json.dumps(call)
    return subprocess.run([sys.executable, str(HOOK)], input=text, capture_output=True, text=True)


if __name__ == "__main__":
    unittest.main()
