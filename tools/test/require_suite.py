#!/usr/bin/env python3
"""Claude Code PreToolUse hook: block direct `dotnet test` and self-matching `pgrep -f`/`pkill -f`."""

from __future__ import annotations

import itertools
import json
import re
import shlex
import sys

KEYWORDS = {"!", "{", "}", "if", "then", "else", "elif", "fi", "do", "done", "while", "until"}
WRAPPERS = {
    "timeout": ("-s -k --signal --kill-after", 1), "nice": ("-n --adjustment", 0), "exec": ("-a", 0),
    "env": ("-u -C -S --unset --chdir --split-string", 0), "stdbuf": ("-i -o -e", 0),
    "sudo": ("-u -g -C -D -h -p -r -t -U", 0), "xargs": ("-a -d -E -I -L -n -P -s", 0),
    **dict.fromkeys(("nohup", "time", "command", "setsid"), ("", 0)),
}
SEPS = set(";&|()\n")
HEREDOC = re.compile(r"<<-?\s*(['\"]?)(\w+)\1([^\n]*)\n(?:.*?\n)?\t*\2(?=\n|$)", re.DOTALL)
COMMENT = re.compile(r"('[^']*'|\"(?:\\.|[^\"\\])*\")|(?:^|(?<=[\s;&|()]))#[^\n]*")
REDIR = re.compile(r"(?:\d+)?(?:&>>?|>&|<&)[^\s)\"';&|]*")
SUBST = re.compile(r"'[^']*'|\$\(([^()]+)\)|`([^`]+)`")
DOTNET_MSG = "Run RetroSharp tests through tools/test/suite.py, not `dotnet test`. See docs/workflow/Validation.md."
PGREP_MSG = "Do not run `pgrep -f` or `pkill -f`: they match their own shell's command line. Use background notifications, `pgrep`/`pkill -x`, or `kill <pid>`."


def commands_of(text: str) -> list[list[str]]:
    body = HEREDOC.sub(r"\3", text).replace("\\\n", "")
    cleaned = REDIR.sub(" ", COMMENT.sub(lambda m: m.group(1) or "", body))
    lexer = shlex.shlex(cleaned, posix=True, punctuation_chars=";&|()\n")
    lexer.whitespace, lexer.whitespace_split, lexer.commenters = " \t\r", False, ""
    try:
        tokens = list(lexer)
    except ValueError:
        tokens = cleaned.split()
    cmds = [list(g) for sep, g in itertools.groupby(tokens, key=lambda t: bool(t) and set(t) <= SEPS) if not sep]
    for m in SUBST.finditer(cleaned):
        if inner := m.group(1) or m.group(2):
            cmds.extend(commands_of(inner))
    return cmds


def skip_opts(words: list[str], i: int, valued: set[str], flag: str = "") -> tuple[int, bool]:
    hit = False
    while i < len(words) and words[i].startswith("-"):
        opt = words[i]
        hit |= bool(flag) and not opt.startswith("--") and flag in opt
        i += 2 if opt in valued else 1
        if opt == "--":
            break
    return i, hit


def unwrap(words: list[str]) -> list[str]:
    i = 0
    while i < len(words):
        w, name = words[i], words[i].rsplit("/", 1)[-1]
        if w in KEYWORDS or re.match(r"[A-Za-z_]\w*\+?=", w):
            i += 1
        elif w in ("<", ">") or (w.isdigit() and words[i + 1:i + 2] in (["<"], [">"])):
            if w.isdigit():
                i += 1
            while i < len(words) and words[i] in ("<", ">"):
                i += 1
            i += 1
        elif re.fullmatch(r"python[\d.]*", name) and "--" in words[i:]:
            s = words.index("--", i)
            if s >= i + 3 and words[s - 3].rsplit("/", 1)[-1] == "issue.py" and words[s - 2] == "start":
                i = s + 1
            else:
                break
        elif name in WRAPPERS:
            valued, operands = WRAPPERS[name]
            i = skip_opts(words, i + 1, set(valued.split()))[0] + operands
        else:
            break
    return words[i:]


def check(command: str) -> str | None:
    for raw in commands_of(command):
        words = unwrap(raw)
        name = words[0].rsplit("/", 1)[-1] if words else ""
        if re.fullmatch(r"(?:ba|z|da)?sh", name):
            k, has_c = skip_opts(words, 1, {"-o", "-O"}, "c")
            if has_c and k < len(words) and (msg := check(words[k])):
                return msg
        if re.fullmatch(r"dotnet(?:\.exe)?", name) and words[1:2] == ["test"]:
            return DOTNET_MSG
        if name in ("pgrep", "pkill") and any(re.fullmatch(r"-[A-Za-z]*f.*|--full", w) for w in words[1:]):
            return PGREP_MSG
    return None


def main() -> int:
    try:
        call = json.load(sys.stdin)
    except ValueError:
        return 0
    if call.get("tool_name") == "Bash" and (msg := check((call.get("tool_input") or {}).get("command") or "")):
        print(msg, file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
