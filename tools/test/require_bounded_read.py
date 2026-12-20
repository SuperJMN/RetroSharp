#!/usr/bin/env python3
"""Claude Code hook: bound Read (PreToolUse) and Bash (PostToolUse) context size."""

from __future__ import annotations

import json
from pathlib import Path
import sys

MAX_LINES, MAX_BASH_CHARS, OMITTED = 800, 12_000, "\n... [output truncated] ...\n"
READ_BY_OWN_RULES = {".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".pdf", ".ipynb"}

MESSAGE = """Do not bring {what} into the context: what a tool returns is read again
on every later turn. Find the lines you need, then read only those:
  - Grep with a path and head_limit on {path}
  - Read with offset and limit on {path}"""


def line_count(text: str) -> int:
    return 0 if not text else text.count("\n") + (0 if text.endswith("\n") else 1)


def split_budget(first: int, second: int, budget: int) -> tuple[int, int]:
    if first <= 0 or second <= 0:
        return (0, budget) if first <= 0 else (budget, 0)
    half = budget // 2
    if first <= half and second <= half:
        slack = budget - first - second
        return first + slack // 2, second + slack - slack // 2
    return (first, budget - first) if first <= half else (budget - second, second) if second <= half else (half, budget - half)


def slice_end(text: str, max_chars: int, max_lines: int, tail: bool) -> str:
    if max_chars <= 0 or max_lines <= 0 or not text:
        return ""
    part = text[-max_chars:] if tail else text[:max_chars]
    if line_count(part) > max_lines:
        lines = part.splitlines(keepends=True)
        return "".join(lines[-max_lines:] if tail else lines[:max_lines])
    if len(part) < len(text):
        cut = part.find("\n") if tail else part.rfind("\n")
        if (0 <= cut <= len(part) // 2) if tail else (cut >= len(part) // 2):
            return part[cut + 1 :] if tail else part[: cut + 1]
    return part


def truncate_stream(text: str, max_chars: int, max_lines: int) -> str:
    if len(text) <= max_chars and line_count(text) <= max_lines:
        return text
    keep_chars, keep_lines = max(0, max_chars - len(OMITTED)), max(0, max_lines - OMITTED.count("\n"))
    head_chars, head_lines = keep_chars * 3 // 5, keep_lines * 3 // 5
    return slice_end(text, head_chars, head_lines, False) + OMITTED + slice_end(text, keep_chars - head_chars, keep_lines - head_lines, True)


def unbounded_reason(call: dict) -> str | None:
    arguments = call.get("tool_input") or {}
    if call.get("tool_name") != "Read" or arguments.get("limit") or not arguments.get("file_path"):
        return None
    path = Path(arguments["file_path"])
    if path.suffix.lower() in READ_BY_OWN_RULES:
        return None
    if "tool-results" in path.parts:
        return "a saved tool output"
    try:
        lines = 0
        with open(path, "rb") as handle:
            while chunk := handle.read(1 << 16):
                if (lines := lines + chunk.count(b"\n")) > MAX_LINES:
                    return f"a file of more than {MAX_LINES} lines"
    except OSError:
        pass
    return None


def bounded_bash_output(call: dict) -> dict | None:
    response = call.get("tool_response")
    if call.get("tool_name") != "Bash" or not isinstance(response, dict) or response.get("isImage"):
        return None
    stdout = response["stdout"] if isinstance(response.get("stdout"), str) else ""
    stderr = response["stderr"] if isinstance(response.get("stderr"), str) else ""
    total_chars, total_lines = len(stdout) + len(stderr), line_count(stdout) + line_count(stderr)
    persisted = response.get("persistedOutputPath")
    if isinstance(persisted, str) and persisted:
        raw_size = response.get("persistedOutputSize")
        size = raw_size if isinstance(raw_size, int) and raw_size > 0 else total_chars
        return {"hookEventName": "PostToolUse", "additionalContext": MESSAGE.format(what=f"a {size}-character Bash output", path=persisted)}
    if total_chars <= MAX_BASH_CHARS and total_lines <= MAX_LINES:
        return None
    notice = "\n" + MESSAGE.format(what=f"a {total_chars}-character ({total_lines}-line) Bash output", path="<file>")
    out_chars, err_chars = split_budget(len(stdout), len(stderr), max(0, MAX_BASH_CHARS - len(notice)))
    floor = OMITTED.count("\n") + 2
    out_lines, err_lines = split_budget(
        max(line_count(stdout), floor if len(stdout) > out_chars else 0),
        max(line_count(stderr), floor if len(stderr) > err_chars else 0),
        max(0, MAX_LINES - line_count(notice) - 1),
    )
    new_out, new_err = truncate_stream(stdout, out_chars, out_lines), truncate_stream(stderr, err_chars, err_lines)
    if new_out != stdout or new_err == stderr:
        new_out += notice
    else:
        new_err += notice
    updated = {**response, **({"stdout": new_out} if "stdout" in response or new_out != stdout else {}), **({"stderr": new_err} if "stderr" in response or new_err != stderr else {})}
    return {"hookEventName": "PostToolUse", "updatedToolOutput": updated}


def main() -> int:
    try:
        call = json.load(sys.stdin)
    except ValueError:
        return 0
    if not isinstance(call, dict):
        return 0
    if (hook_out := bounded_bash_output(call)) is not None:
        print(json.dumps({"hookSpecificOutput": hook_out}))
        return 0
    if (what := unbounded_reason(call)) is None:
        return 0
    print(MESSAGE.format(what=what, path=call["tool_input"]["file_path"]), file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
