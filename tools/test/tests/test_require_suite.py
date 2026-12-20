from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys
import unittest

HOOK = Path(__file__).resolve().parents[1] / "require_suite.py"


def run_hook(command: str, tool_name: str = "Bash") -> subprocess.CompletedProcess:
    call = {"tool_name": tool_name, "tool_input": {"command": command}}
    return subprocess.run([sys.executable, str(HOOK)], input=json.dumps(call), capture_output=True, text=True)


class RequireSuiteHookTests(unittest.TestCase):
    def test_direct_dotnet_test_is_blocked(self) -> None:
        for command in [
            "dotnet test RetroSharp.sln",
            "cd src && dotnet test RetroSharp.Core.Tests",
            "timeout 600 dotnet test src/RetroSharp.GameBoy.Tests --filter X",
            "timeout -s KILL 600 dotnet test x",
            "DOTNET_CLI_UI_LANGUAGE=en dotnet test x.csproj",
            "env A=1 dotnet  test x.csproj",
            "env -i dotnet test x",
            "sudo -n dotnet test x",
            "time -p dotnet test x",
            "command -p dotnet test x",
            "dotnet build x && dotnet test x --no-build",
            "(dotnet test x) | tail",
            "for p in a b; do dotnet test $p; done",
            "ls src | xargs -n1 dotnet test",
            "nohup dotnet test x &",
            "setsid -- dotnet test x",
            "if dotnet test x; then echo ok; fi",
            "bash -c \"cd src && dotnet test x\"",
            "bash -c -- 'dotnet test x'",
            "sh -c 'dotnet test x'",
            "~/.dotnet/dotnet test x",
            "dotnet \\\n  test x",
            "bash -lc \"dotnet test x\"",
            "out=\"$(dotnet test x 2>&1)\"",
            "x=`dotnet test x`",
            "cd src # go there\ndotnet test x",
            "echo a;\ndotnet test x",
            "echo a &&\ndotnet test x",
            "true&&(dotnet test x)",
            "cd src;(dotnet test x)",
            "cat <<EOF | dotnet test x\nhi\nEOF",
            "2>/dev/null dotnet test x",
            ">log dotnet test x",
            "python3 $TMP/issue.py start tests -- dotnet test x",
            "python3 -I /tmp/t/issue.py start tests -- timeout 600 dotnet test x",
        ]:
            with self.subTest(command=command):
                result = run_hook(command)
                self.assertEqual(2, result.returncode, result.stderr)
                self.assertIn("tools/test/suite.py", result.stderr)

    def test_pgrep_and_pkill_full_cmdline_matching_is_blocked(self) -> None:
        for command in [
            "pgrep -f tools/roms/diff_roms.py",
            "pgrep -af dotnet",
            "pgrep -fl dotnet",
            "pgrep --full dotnet",
            "pgrep -u example -f dotnet",
            "pgrep dotnet -f",
            "pkill -f diff_roms",
            "pkill -9 -f diff_roms",
            "/usr/bin/pkill -f x",
            "sudo pkill --full x",
            "timeout 60 pgrep -f x",
            "until ! pgrep -f \"tools/roms/diff_roms.py\" >/dev/null; do sleep 5; done; python3 mutate.py",
            "bash -c \"pgrep -f x && echo running\"",
            "n=$(pgrep -f x)",
            "git status;\npgrep -f x",
            "pgrep \\\n  -f x",
            "pgrep foo 2>&1 -f",
            "> log pgrep -f x",
        ]:
            with self.subTest(command=command):
                result = run_hook(command)
                self.assertEqual(2, result.returncode, result.stderr)
                self.assertIn("pgrep -f", result.stderr)

    def test_suite_runs_including_gate_safe_pgrep_and_mentions_are_allowed(self) -> None:
        for command in [
            "python3 tools/test/suite.py focus",
            "python3 tools/test/suite.py focus --project GameBoy",
            "python3 tools/test/suite.py focus --gate",
            "python3 $TMP/issue.py start gate -- python3 tools/test/suite.py focus --gate",
            "dotnet build RetroSharp.sln -c Release",
            "dotnet tests",
            "grep -rn 'dotnet test' docs",
            "grep -n '$(dotnet test x)' docs",
            "grep -n '`dotnet test x`' docs",
            "rg \"foo|dotnet test\" docs",
            "git commit -m \"Stop running dotnet test by hand\"",
            "gh pr create --body-file - <<'EOF'\nNever run `dotnet test`.\ndotnet test x\nEOF",
            "cat > notes.md <<EOF\ndotnet test x\nEOF\necho done",
            "pgrep dotnet",
            "pgrep -x dotnet",
            "pgrep -a dotnet",
            "pkill -F pids.txt",
            "pkill -9 dotnet",
            "pgrep foo 2>&1 & ls -f",
            "pgrep foo &>/dev/null && ls -f",
            "pgrep dotnet\ngrep -f patterns.txt notes",
            "pgrep dotnet | grep -f patterns.txt",
            "grep -rn 'pgrep -f' docs",
            "echo pgrep -f x",
            "git commit -m \"Reject pgrep -f and pkill -f\"",
            "gh issue comment 1 --body-file - <<'EOF'\npgrep -f x\nEOF",
            "# dotnet test x\necho ok",
            "echo ok #; dotnet test x",
            "# $(dotnet test x)\necho ok",
        ]:
            with self.subTest(command=command):
                result = run_hook(command)
                self.assertEqual((0, ""), (result.returncode, result.stderr))

    def test_non_bash_tools_are_ignored(self) -> None:
        result = run_hook("dotnet test RetroSharp.sln", tool_name="Read")
        self.assertEqual((0, ""), (result.returncode, result.stderr))


if __name__ == "__main__":
    unittest.main()
