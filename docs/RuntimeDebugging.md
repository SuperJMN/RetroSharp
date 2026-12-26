# Playing and debugging a ROM with retrodebug

Use `retrodebug` from the directory where you build the game. It runs the
emulator itself. You can play a ROM, read variables and capture the screen
from a terminal or a script without registering a server or restarting your
coding agent.

## Find the debugger

Run `retrodebug --help`. If it is missing, put the standalone executable on
`PATH` or install the `Zafiro.RetroDebug` .NET tool. With the .NET 10 SDK
and a local package, point `--source` at the directory containing the
`.nupkg` file. For example, if the package is in `artifacts`, run the following commands.

```sh
dotnet tool install --global Zafiro.RetroDebug --source ./artifacts
retrodebug --help
```

Discover operations with `retrodebug capabilities --system gb`. The system IDs
are `gb` (Game Boy), `nes` (NES), `sms` (Master System), `gg` (Game Gear) and
`md` (Mega Drive). Use `--json` for machine-readable output. A command's
`--help` works before you open a game.

## Play a game

Build one target with symbols so the debugger knows the names from the
source. In a project with a Game Boy target, try the following commands
from the project directory.

```sh
retrosharp --target gb --out game.gb --symbols-out game.sym game.retrosharp.json
retrodebug open game.gb --symbols game.sym
retrodebug run 30
retrodebug screenshot before.png
retrodebug press right --frames 60
retrodebug screenshot after.png
retrodebug sprites
retrodebug close
```

For a single source file, pass its name in place of the project. Build the
ROM and symbols together after every edit. If you have only a ROM, omit
`--symbols`. The extension selects the machine. Pass `--system md`, for
example, to identify a cartridge with a custom extension.

Commands in one working directory share a paused emulator until you close
it. To compare two builds, give every command for each build its own
`--session` name, such as `retrodebug --session left open left.gb`.
Close each session when finished. Use fresh paths for screenshots.

## Repeat a sequence

Save the following as `walk.rdbg` next to the files you just built and run
`retrodebug script walk.rdbg --json`. A script starts in a fresh session,
stops on the first error and releases the emulator on exit. Paths are
relative to the directory you run it from.

```text
open game.gb --symbols game.sym
run 30
press right --frames 60
screenshot walk.png
sprites
close
```

Each successful command emits one JSON value with `--json`. Check the
reported stop reason and actual frame count. A breakpoint can end a run
early. For a sprite whose horizontal position is named `x`, use `find x`
and `read x` in the script, then check a known position with
`assert x == 100`. A failed assertion or an unmet frame deadline returns
exit code 2. Other errors return 1.

To inspect every frame, run
`retrodebug screenshot --every 1 --frames 60 --out captures` in an open
session. Use `retrodebug hold right` before the capture and
`retrodebug release` afterwards to keep the direction pressed throughout.

## Stop where a function runs

Open the ROM with symbols and set a breakpoint before advancing the game.

```sh
retrodebug break 'Main()'
retrodebug continue
retrodebug registers
retrodebug disassemble --count 8
```

Use `retrodebug find Name` to see the exact labels and addresses emitted for
a function. Mega Drive uses the cartridge's code labels. On the four 8-bit
targets the first copy is `Name()`, followed by `Name()~2`, `Name()~3` and so on.
A copy that emits no bytes has no label. A switchable bank appears as
`BB:AAAA Name()`. On Master System and Game Gear a banked breakpoint
checks slot 2. On Game Boy and NES the CPU address can refer to several
banks. Check the code at the stop. On NES, inspect `banking.Mmc3R6Shadow`
for $8000–$9FFF or `banking.Mmc3R7Shadow` for $A000–$BFFF.

Clear the breakpoint with `retrodebug clear-break bp-1`, using the ID
returned by `break`. If your game has a variable named `x`, use
`retrodebug watchpoint x --access write` and `retrodebug continue` to
stop at its next write. For a hardware-specific operation,
inspect its arguments with a command such as
`retrodebug call trace_writes --system md --help`.

## Attach the AI host (Game Boy)

For a game built with `RetroSharp.AI`, open the Game Boy ROM with a
loopback command port. The operating system chooses a free UDP port.

```sh
retrodebug open game.gb --symbols game.sym --command-port 0
retrodebug endpoint
retrodebug start-realtime
```

Give the port printed by `endpoint` to the companion host. For example,
run `retrosharp-ai-mcp --catalog game.gb.ai-catalog --port <port> --addressing bus`
with the catalog built beside the ROM. The host can read or write RAM at
a breakpoint. The game processes its mailbox when it runs again.
Use `retrodebug stop-realtime` before stepping exact frames and
`retrodebug close` when done.
