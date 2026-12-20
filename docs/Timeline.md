# Checking an interaction scenario's timeline

`RetroSharp.Timeline` (`src/RetroSharp.Timeline`, run from this repository) plays a scenario on a
ROM and prints, frame by frame, what changed: the buttons, the game's typed fields, the dialogue
box, what the AI host and its client did, the ROM's events and the host's observations, and every
unsafe video write and reset. It answers the
questions of an interaction scenario (how long a talk takes, when the box opens and closes, which
button turns its page, when a follow starts) in order and at the frame, without screenshots.

The ROM runs headless from power-on on the machine its target's tests use, picked by the target
of its game bundle's manifest: the Game Boy on `GameBoyTestCpu` (LY driven by cycles, VRAM writes only where the
hardware takes them), the Master System and the Game Gear on `MasterSystemTestMachine`. Timeline does
not emulate the NES. `RetroSharp.AI.Host` is attached to the ROM's
RAM, so the game is connected as it is under `retrosharp-ai-mcp`.

The tool steps frames itself, in process: the host's time is the ROM's frames, so a run gives the
same lines every time and a test can assert on them. That is what to use it for, checking a
scenario's frames and timing. To look into a live run (the screen, memory, breakpoints) use the
debugging MCP servers (`docs/RuntimeDebugging.md`), whose own emulator runs apart from the
host.

## Run it

Save the JSON scenario below as `talk.json` in the repository root.
Build the ROM, which writes its game bundle beside it in the catalog `<rom>.ai-catalog`
([game bundles](AIMcpServer.md#game-bundles)), and, to watch variables the manifest does not expose, its symbols
(`--target sms` or `--target gg` for the others):

```sh
dotnet build src/RetroSharp.Sdk.Plugins.AI -c Release
dotnet run --project src/RetroSharp.Cli -c Release -- --target gb \
  --lib-path sdk/RetroSharp.AI \
  --sdk-plugin-path src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json \
  --out out/ember.gb --symbols-out out/ember.sym samples/emberwick-ai/emberwick-ai.retrosharp.json

dotnet run --project src/RetroSharp.Timeline -c Release -- \
  --rom out/ember.gb --timeline talk.json --frames 200 \
  --field dialogue --field villager.mode --field villager.x
```

| Option | Meaning |
| --- | --- |
| `--rom <rom>` | The ROM; the tool loads its game bundle, `<rom>.ai-catalog/<rom file name>/`, beside it. |
| `--timeline <file>` | The scenario: a JSON array of steps, run in order. |
| `--frames <n>` | How many frames the run lasts from power-on; after the last step no button is held. |
| `--symbols <file>`, `--watch <name>[:<bytes>]` | Prints a symbol's bytes (1 by default) in hex whenever they change, whatever `--field` says. |
| `--field <prefix>` | Prints only the manifest's and the dialogue's fields whose names start with a prefix; repeat it for several. |

Exit codes: 0 ran, 2 bad arguments, 3 a file or the scenario could not be run (a tool the host does
not offer, a symbol file line the debuggers would skip, a symbol the file does not name or that is
not RAM the run reads, such as a function's, no game bundle beside the ROM or one of a target the
tool does not run), or the
ROM stopped the machine, which the error names with its frame after the lines printed until then.
Only the Game Boy stops: an opcode the SM83 lacks, an OAM DMA started during another or run outside
high RAM, a bank its shadows do not name, a frame that never ends. The RAM the run reads is work
and high RAM on the Game Boy ($C000-$DFFF, $FF80-$FFFE) and work RAM on the Master System and the
Game Gear ($C000-$DFFF). Steps after the last frame do not run; a call made before it that waits
for the game may run past it.

A step holds buttons for some frames (`up`, `down`, `left`, `right`, `a`, `b`, `start`, `select`),
as the debugging servers' `run_input_timeline` steps do, or calls a host tool by the name the MCP
server gives it, as an MCP client or the runner's model would. `game_wait_event` is no step: the run
prints what it would return in every frame (`rom_event`, `synthetic_event`). A `look` reads the
screen as RetroArch with Gambatte gives it on the Game Boy, the whole CPU bus, and prints its caption,
not its picture; the Master System and the Game Gear give no video memory, as PicoDrive does, so
there its caption says why the picture is missing. On the Master System and the Game
Gear, `a` and `b` are the pad's buttons 2 and 1, `start` is Pause (Start on the Game Gear), and
`select`, which the pad lacks, holds nothing.

```json
[
  { "frames": 40 },
  { "frames": 16, "buttons": ["down"] },
  { "frames": 16, "buttons": ["left"] },
  { "frames": 10 },
  { "frames": 2, "buttons": ["a"] },
  { "frames": 12 },
  { "call": "dialogue_reply", "arguments": { "text": "Right behind you!" } },
  { "frames": 30 },
  { "frames": 2, "buttons": ["b"] },
  { "frames": 10 },
  { "call": "companion_follow" },
  { "frames": 20 },
  { "frames": 40, "buttons": ["right"] }
]
```

The host's time is the ROM's: a frame is a 60th of a second, so its timeouts and heartbeat run as
they would live. After each frame, and as soon as a call returns, the host serves the game, as the
MCP server's background loop does. A call that waits for the game (an actor command's result) runs frames while it waits, which
the timeline shows like the others. A step lasts the frames it gives, those the host runs while it
waits for the game included, unless one such wait outlasts it: the host's service after a step's
last frame runs as the next step starts, holding its buttons.

## Read it

One JSON object per line, in the order things happened. `frame` counts the frames since power-on;
`tick` is the mailbox's tick, which the ROM advances once a frame it polls:

| `event` | When | Other fields |
| --- | --- | --- |
| `input` | The held buttons change. | `buttons`. |
| `field` | A field differs from the last frame's; every field on the first frame. | `name`, `value`. |
| `call` | A `call` step returns. | `name`, `result` (the tool's answer, as an MCP client gets it, a look's picture left out; `error` and `kind` when it failed). |
| `rom_event` | The host polled an event the ROM emitted (`AI.Emit`), such as `CompanionStopped`: in the frame the ROM emitted it, or, while the host waited on the game, the next time it serves it: for a call, in the frame the call returned, after its `call` line. | As `game_wait_event` gives it: `sequence`, `eventId`, `name`, `arg0`, `arg1`, `game`. |
| `synthetic_event` | The host made one in the frame: an observation of the player (`player_idle`, `player_finds`...), at the frame of the sample that made it; a picked phrase it answered (`player_said`); a reloaded state (`state_reloaded`). | As `game_wait_event` gives it: `name`, `reason`, and `terrain`, `ahead`, `thing`, `holds` and `ageSeconds` when it has them. |
| `unsafe_write` | Game Boy: the frame wrote VRAM while the LCD drew (the hardware drops it) or OAM before line 144 with the LCD on. Master System and Game Gear: it wrote VRAM, a color or a VDP register on an active line with the display on, by the rule its tests and `RetroSharp.FrameBudget` use. | `memory` (`vram`, `oam`; `vram`, `cram`, `vdp`, whose address is the register), `address`, `line` (from the first line of the picture). |
| `reset` | The program jumped to its reset vector. | |

The fields are the manifest's resources, typed, with enums by their labels (`villager.mode`,
`foes.slots[2].value.body.hp`); the dialogue mailbox (`dialogue.state`, `dialogue.reqKind`,
`dialogue.viewKind`, `dialogue.page`, `dialogue.pageCount`, `dialogue.optionCount`) and its rows
as text (`dialogue.rows[0]`...); and each watched symbol. The host's own lines
([trace](AIMcpServer.md#trace): `request`, `reply`, `view`, `command`, `bark`, `resync`) come
between them as they happen, with `tick` and `wall` but no `frame`.

The scenario above, cut to the lines that tell it:

```text
{"frame":83,"tick":57,"event":"input","buttons":["a"]}
{"frame":83,"tick":57,"event":"field","name":"dialogue.state","value":"WaitingAI"}
{"tick":57,"wall":"…","event":"request","reqSeq":1,"kind":"Talk","arg":1}
{"tick":70,"wall":"…","event":"reply","reqSeq":1,"text":"Right behind you!","pages":1,"options":[]}
{"frame":96,"tick":70,"event":"call","name":"dialogue_reply","result":{"status":"replied",…}}
{"frame":97,"tick":71,"event":"field","name":"dialogue.state","value":"ShowingPage"}
{"frame":97,"tick":71,"event":"field","name":"dialogue.rows[0]","value":"Right behind you!"}
{"frame":127,"tick":99,"event":"input","buttons":["b"]}
{"frame":127,"tick":99,"event":"field","name":"dialogue.state","value":"Closed"}
{"tick":110,"wall":"…","event":"command","seq":1,"status":"sent","action":"CompanionActions.Follow"}
{"frame":139,"tick":111,"event":"field","name":"villager.mode","value":"Follow"}
{"tick":111,"wall":"…","event":"command","seq":1,"status":"applied"}
{"frame":160,"tick":132,"event":"input","buttons":["right"]}
{"frame":176,"tick":148,"event":"field","name":"villager.x","value":257}
```

The talk opens the box in the frame A is pressed, the hero facing Lyra, the reply shows in the frame after the
client answers, B closes the box in its frame, the game applies the follow in the frame after the
host sends it, and Lyra steps once the hero is 32 pixels away. No `unsafe_write` or `reset` line:
nothing a player must never see happened.
