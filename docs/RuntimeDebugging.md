# Playing and debugging the game at runtime

A build only says the program compiles. To see what the game does while it
runs (how it answers the buttons, what is on the screen, how its state
changes) an agent needs a debugger that can play the ROM. Without one it has
no reasonable way to see the game or to debug its gameplay.

The debugging MCP servers do that headlessly, with no emulator to install. Each
loads a ROM, holds buttons for a number of frames, captures the screen as a PNG
and reads memory by the name of a game variable from a `.sym` symbol file:

| Target | Package | Name used below |
| --- | --- | --- |
| Game Boy | `Zafiro.GameBoy.Debug.Mcp` | `gameboy-debug` |
| NES | `Zafiro.Nes.Debug.Mcp` | `nes-debug` |
| Master System and Game Gear | `Zafiro.MasterSystem.Debug.Mcp` | `sms-debug` |

## Install them

An agent that does not have them asks the user once, before it writes code (for
example: "Shall I install the debugging tools so I can play and check the
game?") and, if the user agrees, runs:

```sh
retrosharp debug install
```

It needs no arguments: it detects the agent that runs it (Claude Code, Codex
or Cursor), registers the servers of the targets of `game.retrosharp.json` (all
of them when there is no project), leaves alone what is already registered and
says what it did. In Claude Code the servers are registered for the user, so
the next game has them too. `--agent claude|codex|cursor` forces the agent and
a path selects another manifest (`retrosharp.json` or `*.retrosharp.json`); a
target with no server is an error and nothing is registered. If the agent cannot
write its configuration (a sandbox), the error asks the user to approve
running the command. When everything was already registered it says so and no
new session is needed.

The servers run with `dnx`, which comes with the .NET 10 SDK. A pre-packaged
RetroSharp application, which carries its own .NET runtime, does not install
that SDK: the command fails without registering anything when `dnx --help`
fails, and the agent then asks the user to install the .NET 10 SDK first.

What the command runs, as reference. The Game Boy server takes
`--command-port 0` after `--`, so it can host the AI host ([Attach the AI
host](#attach-the-ai-host-game-boy)). On Windows the server command is
`cmd /c dnx <package> --yes ...` instead of `dnx <package> --yes ...`, because
`dnx` is a `.cmd` launcher and agents start servers without a shell. Claude
Code, one command per target:

```sh
claude mcp add --scope user gameboy-debug -- dnx Zafiro.GameBoy.Debug.Mcp --yes -- --command-port 0
claude mcp add --scope user nes-debug -- dnx Zafiro.Nes.Debug.Mcp --yes
claude mcp add --scope user sms-debug -- dnx Zafiro.MasterSystem.Debug.Mcp --yes
```

Other agents:

- Codex: `codex mcp add gameboy-debug -- dnx Zafiro.GameBoy.Debug.Mcp --yes -- --command-port 0`
  (and the same for the other packages, without `-- --command-port 0`).
- Cursor: in `.cursor/mcp.json`, under `mcpServers`, add
  `"gameboy-debug": { "command": "dnx", "args": ["Zafiro.GameBoy.Debug.Mcp", "--yes", "--", "--command-port", "0"] }`.
- Any other agent: a stdio MCP server started by the command above.

## Use them

Agents load MCP servers when a session starts, so right after registering them
they are not in the current session.

- If the session can be restarted, the agent asks the user to open a new session
  and continues there.
- Only if it cannot (for example a non-interactive run), and only after the
  servers are registered, the agent uses them right away: it starts the
  registered command itself and speaks MCP over stdio (JSON-RPC:
  `initialize`, then the `notifications/initialized` notification, then
  `tools/list` and `tools/call`). The server is an ordinary MCP server. At the
  end it still tells the user that a new session has the servers loaded.

## See the game

1. Build with the symbols of the variables: `retrosharp --target gb --out
   game.gb --symbols-out game.sym game.rcs` (or `--target nes`, `--target sms`,
   `--target gg`). A project builds the same way with one target:
   `retrosharp --target gb --symbols-out game.sym game.retrosharp.json`.
2. `load_rom` with the ROM `path`.
3. `load_symbols` with the symbol file `path`.
4. `run_input_timeline` plays the game. On Game Boy and NES it takes `steps`,
   each `{ "frames": 60, "buttons": ["right"], "capture": true }`, and returns
   the screen after a step that sets `capture`. On Master System and Game
   Gear it takes `segments`, each `{ "frames": 60, "buttons": "right" }`, and
   the screen comes from `capture_screen` afterwards.
5. `read_symbol` with the variable `name` reads its value; `length` reads more
   bytes. Compare it with what the screen showed (on Master System and Game
   Gear you can also inspect `dump_sprites` and `dump_oam`).

## Stop where a function runs

The symbol file also names where each function begins, so a breakpoint stops
there when the function runs: `Main()`, and each function as the build report
spells it with `()`, such as `TalkToCompanion()` or `AIDialogue.Update()`. A
function the compiler expands at each call has a copy at each: the first is
`Name()`, the next ones `Name()~2`, `Name()~3`... in the order they were
emitted, so search the symbol file for `Name()` to find them all. A copy that
emits no byte has no label. A function in a switchable bank is written
`BB:AAAA Name()`.

1. `resolve_symbol` with the `name`, for example `AIDialogue.Update()`, gives
   its address and, in a bank, its bank.
2. `set_breakpoint` at that `address`, then `continue_until_break` runs until
   the function runs.
3. `read_symbol` and `read_registers` show the state as the function begins.

On Master System and Game Gear, `set_breakpoint` also takes the `bank`, and
stops only while that bank is in slot 2. On Game Boy and NES it takes no bank
and stops at that address in any bank, so a stop at a banked function may be
other code of another bank at the same address. On NES a `condition` narrows
it: code at `$8000-$9FFF` runs from the bank `banking.Mmc3R6Shadow` holds, so
with that symbol's address, `[$0303] == $0F` stops only in bank `0F` (use
`banking.Mmc3R7Shadow` for code at `$A000-$BFFF`). On Game Boy the mapped bank
cannot be read, so check a stop at a banked function another way, such as by
stepping to the code it reaches.

`capture_screen` at any moment returns the current screen, and the other tools
of each server describe the rest (breakpoints, watchpoints, tile and sprite
dumps, state).

## Attach the AI host (Game Boy)

A game built with `RetroSharp.AI` talks to its AI host, `RetroSharp.AI.Mcp`,
through a mailbox in its RAM, which the host reads and writes over UDP with
RetroArch's network commands (`READ_CORE_RAM`, `WRITE_CORE_RAM`). The Game
Boy server answers those commands for its own emulator, so one emulator gives
both the debugger and a live companion, with no RetroArch: the host reads and
writes the game's RAM even while a breakpoint holds the game.

1. Build the ROM with its game bundle (in the catalog `<rom>.ai-catalog`) and its symbols, and
   `load_rom` it as above.
2. `get_command_endpoint` gives the UDP port: with `--command-port 0` the
   system chose a free one when the server started, so each session's server
   has its own, and a host started on it reaches that session's emulator only.
   `enabled: false` means the server was started without `--command-port`:
   remove its `gameboy-debug` registration (`claude mcp remove --scope user
   gameboy-debug`, `codex mcp remove gameboy-debug`, or its entry in
   `.cursor/mcp.json`) and run `retrosharp debug install` again.
3. Start the host on that port. `retrosharp-ai-mcp` is the `RetroSharp.AI.Mcp`
   .NET tool. It is not on NuGet yet: in a checkout of the RetroSharp
   repository, run its project with `dotnet run --project <project> --` in
   place of `retrosharp-ai-mcp`. The server's addresses are the CPU's bus addresses, so give
   `--addressing bus`:

   ```sh
   retrosharp-ai-mcp --catalog catalog --port <port> --addressing bus
   ```

   That is a stdio MCP server for one client. A companion of its own starts
   that host itself: the runner, with everything after its `--` (`retrosharp-ai-runner
   --provider claude-code -- retrosharp-ai-mcp --catalog catalog --port <port>
   --addressing bus --role <actor>`, on your Claude subscription; `codex` for
   ChatGPT's, or an API key). For several clients at once, run
   the host as a service
   (`retrosharp-ai-mcp serve <config.json>`; `retrosharp-ai-mcp --help`
   describes the file) with a console at `127.0.0.1` and that port, and
   attach each client to the console's HTTP endpoint with `?role=<actor>`.
4. The game reads the mailbox only while it runs: `run_frame` and
   `run_input_timeline` play it as fast as they can, and the host's
   heartbeat, perception and untaken-dialogue bound follow the game's
   frames (counted from `tick`), staying connected as long as the host
   serves the mailbox at least once every 180 frames (up to ~3600 fps at
   the default 50 ms poll). `start_realtime` runs it at the Game Boy's
   speed between tool calls for play, so the host's wall-clock waits and
   `running` match it and the companion lives while the agent looks on.

These servers look into a run. To check a scenario's frames and timing with the
AI host attached, as a test can assert them, the RetroSharp repository's
`RetroSharp.Timeline` tool steps the frames itself.
