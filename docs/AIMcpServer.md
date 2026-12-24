# RetroSharp.AI Universal MCP Server (`retrosharp-ai-mcp`)

`RetroSharp.AI.Mcp` is the standalone .NET 10 Model Context Protocol (MCP)
server for any cartridge compiled with the optional `RetroSharp.AI` SDK: over
stdio for one console, and over HTTP as [the service](#the-service) of several. It
loads a [catalog](#game-catalogs) of [game bundles](#game-bundles) through `RetroSharp.AI.Host`,
serves the one whose game the console runs, drives the live emulator mailbox over RetroArch's
Network Command Interface UDP transport, and
dynamically exposes that cartridge's state, Tiled maps, prompts, episodic
memory, events, UI buffers, and declared `IAIActor` methods as standard MCP
Resources and Tools.
How fast the runner answers through it, on a subscription or an API key, and Claude Code as its
own client, is in [AIRunner.md](AIRunner.md#measured-latency).

## Try a game you are building

On your own machine, a game in development needs no service, token or configuration file: the
companion's client starts the stdio server itself, on the catalog of your build, as any MCP client
starts a local server. From a checkout, with Emberwick's Game Boy ROM with Lyra built, which writes its catalog beside it
([README](../samples/emberwick-ai/README.md#build-and-run), [Game bundles](#game-bundles)):

```sh
# The runner, on your Claude subscription through Claude Code (or --provider codex for ChatGPT), on
# RetroArch (UDP port 55355)
dotnet run --project src/RetroSharp.AI.Runner -- --provider claude-code -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions

# The same on the Game Boy debugging server: the port its get_command_endpoint reports, bus addresses
dotnet run --project src/RetroSharp.AI.Runner -- --provider claude-code -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions \
  --port <port> --addressing bus

# Or with an API key (gemini | anthropic | openai | ollama)
dotnet run --project src/RetroSharp.AI.Runner -- --provider anthropic -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions
```

- Everything after the runner's `--` is the server's command line, with the [options](#cli-options)
  of one console: `--role` in place of the endpoint's `?role=`, `--memory <dir>` to keep the
  companion's memory between runs.
- RetroArch needs its network commands on (`./samples/emberwick-ai/play.sh` starts it so). The
  debugging server answers them for its own emulator ([The Game Boy debugging
  server](#the-game-boy-debugging-server)); run its game in real time (`start_realtime`).
- A rebuild replaces the catalog beside its ROM, and its game is served from the next start of its client.
- How the runner signs in to Claude Code or Codex, and its other options, are in
  [AIRunner.md](AIRunner.md).

To play on a handheld, or with the PC and a handheld at once, run [the service](#the-service) and
[deploy](#deploying-a-game-to-a-handheld) each build to it.

## Installation

When developing inside the RetroSharp repository, run directly from source (or
pack locally with `dotnet pack src/RetroSharp.AI.Mcp/RetroSharp.AI.Mcp.csproj -c Release`):

```sh
dotnet run --project src/RetroSharp.AI.Mcp -- --catalog path/to/catalog
```

Once published to NuGet, run directly with .NET 10's `dnx` launcher (matching
`Zafiro.*.Debug.Mcp` in [`RuntimeDebugging.md`](RuntimeDebugging.md)) or
install as a global .NET tool:

```sh
dnx RetroSharp.AI.Mcp --yes -- --catalog path/to/catalog

dotnet tool install --global RetroSharp.AI.Mcp
retrosharp-ai-mcp --catalog path/to/catalog
```

The tool runs on the ASP.NET Core runtime, which the .NET SDK installs: its HTTP listener serves
[the service](#the-service).

## Game bundles

The host reads a game from its bundle: a directory holding the game's manifest as `game.ai.json`
and every file it names (`AI.DescribeFile` prompts, the scenes' Tiled maps with the external
tilesets they read and the images those tilesets draw from, fonts), so it needs no source checkout. The build of a game with
`RetroSharp.AI` writes it beside each ROM: the
directory `<rom-file-name>.ai-catalog` is a [catalog](#game-catalogs) of that one game, holding its
bundle `<rom-file-name>/`, such as `bin/emberwick-ai.gb.ai-catalog/emberwick-ai.gb/` for Emberwick
AI's Game Boy ROM ([README](../samples/emberwick-ai/README.md)).

- The files keep their layout under their deepest common directory, so a map's tilesets stay where
  it names them, and the bundle's `game.ai.json` names them by that layout: a game whose maps live
  outside its project, as Emberwick AI's do, carries them too.
- A tileset's image is the target's art: the file the target's build reads for it, its variant
  when it has one (`world.sms.png` for the Master System and the Game Gear), kept under the name the
  tileset gives it (`world.png`). The host draws the scenes with it ([The scene drawn from its
  map](#the-scene-drawn-from-its-map)).
- Each build replaces the catalog beside its ROM whole. Each ROM has a catalog of its own: the
  builds of one game for several targets share its `buildId`, and a catalog holds one build of a
  game.
- The build reads each file it copies as it reads its sources, so `--inputs-out` names it. An
  `AI.DescribeFile` whose file is not there, and a map that names a tileset by a rooted path, which a
  bundle's copy of the map would still name, are errors of the build, where the program names them.
- A host refuses a bundle whose `game.ai.json` names a file, or whose scenes' tilesets name an
  image, that is outside it or that it does not hold, naming the file.

## Game catalogs

The host serves the games of a catalog, `--catalog <dir>`: a directory whose subdirectories are
game bundles, such as the `<rom-file-name>.ai-catalog` a build writes. It is told no game: it reads the mailbox
header `{magic, protocolVersion, buildId}` that the console's ROM writes, at the mailbox each
bundle's manifest lays out, and serves the bundle whose header it reads there. A catalog of one
bundle serves that game alone. [The service](#the-service) takes no `--catalog`: each user's
catalog is the games it [registered](#registering-a-game).

- While the console runs no game of the catalog (RetroArch shows its menu, the ROM is booting or
  resetting, or it runs a game of no bundle), `game://state` says what the host read: for each
  bundle, the header it expects, where, and the header read there, or why it could not be read. No
  tool is listed then, and a call answers with the same text. A ROM that resets is served again,
  with its memory and events, once it writes its header again.
- Each time the game the host serves changes, to another game, to none or back, the host sends its
  clients `notifications/tools/list_changed` and `notifications/resources/list_changed`, as its
  `listChanged` capabilities say, so a client started before the ROM gets the game's tools when the
  ROM boots. When the player opens another game of the catalog, the host serves that one, with its
  tools, resources and memory, and a `game_wait_event` in flight ends with an
  `AIGameChangedException` error. The host reads the console's game again when the served game's
  header is not there, or when the console refuses a read of the served game's memory, as a core
  of another target does (a Game Boy game's address on PicoDrive). A console that does not answer,
  such as one switched off, keeps the game the host serves.
- The `buildId` tells the bundles apart. It is a 16-bit hash of the game's AI schema, which hashes
  no address or target, so one game's builds for several targets share it, and nothing a console
  reports tells them apart: RetroArch's `GET_STATUS` gives the core's system, not the content's
  (Genesis Plus GX reports one for Master System and Game Gear content), and the content's name
  without its extension. A catalog holds one build of a game: the host refuses at start two
  bundles with one `buildId`, naming both.
- Each game keeps its own episodic memory: `--memory <dir>` holds one file per game, named after
  its bundle (`<dir>/emberwick-ai.gb.json`).

## CLI Options

| Option | Default | Description |
| --- | --- | --- |
| `--catalog <dir>` | *(required)* | The [game catalog](#game-catalogs): the host serves the game of it the console runs, whose maps give `game://world` and whose prompts give `game://prompts`. |
| `--transport <name>` | `retroarch` | Emulator RAM transport (`retroarch`). |
| `--host <host>` | `127.0.0.1` | RetroArch UDP host (`network_cmd_enable = "true"` in `retroarch.cfg`). |
| `--port <port>` | `55355` | RetroArch UDP port. |
| `--addressing <mode>` | `auto` | RetroArch RAM addressing: `auto`, `bus`, `region`, or `core-memory`. |
| `--frame-port <port>` | none | Listen on this TCP port for the frames RetroArch's AI Service posts, so that a look shows the screen of a console that gives no video memory ([The console's frame](#the-consoles-frame)). |
| `--receive-timeout <ms>` | `800` | How long the host waits for each RetroArch answer before it takes the datagram as lost ([What each core lets a host read](#what-each-core-lets-a-host-read)); `auto` [addressing](#retroarch-ram-addressing) waits it on each unmatched recognition. `0` waits with no deadline, for an emulator paused in a debugger or stepped frame by frame by a test; then a command the console never answers, such as `READ_CORE_MEMORY` on the debugging server, waits for ever. |
| `--memory <dir>` | *(in-memory)* | Directory of persistent episodic memory: one JSON file per game, `<bundle>.json`, named after its bundle. |
| `--role <actor>` | *(all actors)* | Scope `IAIActor` tools to one declared actor (`Name` or `QualifiedName`). |
| `--fallback-text <text>` | `LET'S TALK LATER.` | Reply the host commits for a `Talk` or `Said` request no client takes within 10 s (see `dialogue_reply`). |
| `--trace <file>` | *(none)* | Write the host's [trace](#trace) of mailbox transactions to `<file>`, emptied first. |

These options serve one console to one stdio client. `retrosharp-ai-mcp serve <config.json>` runs
[the service](#the-service) instead, and `retrosharp-ai-mcp deploy [--adb <folder> | --copy-to <folder>] <rom>`
[deploys](#deploying-a-game-to-a-handheld) a built ROM to it; neither takes the stdio options above.

### RetroArch RAM addressing

RetroArch's `READ_CORE_RAM` and `WRITE_CORE_RAM` take an offset whose meaning depends on the core: some
cores count from the start of their system RAM (`region`), others use the CPU's bus address (`bus`),
and some only expose part of the machine's RAM there (for example, FCEUmm exposes only the NES's 2 KiB
of internal RAM through `READ_CORE_RAM` and refuses cartridge PRG-RAM at `$6000-$7FFF` with `-1`).
`READ_CORE_MEMORY` and `WRITE_CORE_MEMORY` (`core-memory`) take 16-bit CPU bus addresses through the
core's libretro memory map, reaching every mapped region at once — including both NES internal `RAM`
(`$0000-$07FF`) and cartridge `PRG-RAM` (`$6000-$7FFF`) on FCEUmm.

With `--addressing auto`, recognizing the console's game ([Game catalogs](#game-catalogs)) reads each
bundle's mailbox header first at the manifest region's 0-based offset (`region`), then at the bus
address through `READ_CORE_RAM` (`bus`), and then through `READ_CORE_MEMORY` (`core-memory`), serving
the game the way its header was found (when the mailbox's region starts at `0x0000`, `region` and `bus`
coincide, so `region` is skipped and `bus` is read first). When none holds the header, `game://state`
names each read attempted. On a console that never answers `READ_CORE_MEMORY` (such as the Game Boy
debugging server), `auto` waits the receive timeout on each unmatched recognition; pass
`--addressing bus` there. `region`, `bus` and `core-memory` read it one way.

Measured on RetroArch 1.22 with each target's manifest:

| Target | Core | Manifest region | Offset 0 of `READ_CORE_RAM` | `auto` resolves |
| --- | --- | --- | --- | --- |
| Game Boy | Gambatte | `WRAM` at `0xC000` | `0xC000` (bus addresses answer `-1`) | `region` |
| NES (internal RAM) | FCEUmm | `RAM` at `0x0000` | `0x0000` | `bus` (matched on first read) |
| NES (PRG-RAM) | FCEUmm | `PRG-RAM` at `0x6000` (plus `RAM` at `0x0000`) | `0x0000` (`$6000+` answers `-1`; `READ_CORE_MEMORY` / `WRITE_CORE_MEMORY` reach both `RAM` and `PRG-RAM`) | `core-memory` |
| Master System, Game Gear | PicoDrive | `RAM` at `0xC000` | `0xC000` (bus addresses answer `-1`; `READ_CORE_MEMORY` answers `-1 no memory map defined`) | `region` |

A core not listed works when it answers one of those three ways: `auto` finds it.

The host sends `WRITE_CORE_RAM` and `WRITE_CORE_MEMORY` without waiting for an answer: RetroArch 1.19
sends none, while newer builds answer `WRITE_CORE_RAM <offset> <count>` or
`WRITE_CORE_MEMORY <address> <count>` on a later frame. A command that awaits its answer skips the
answers to other commands, so a write's late answer never reaches a read or the `VERSION` ping.

### What each core lets a host read

The manifest's regions are RAM, read with `READ_CORE_RAM` or — when a core does not expose a region
there, as FCEUmm does for NES cartridge `PRG-RAM` — with `READ_CORE_MEMORY` / `WRITE_CORE_MEMORY`.
Outside them, the host reads the CPU bus with `READ_CORE_MEMORY`, by bus address, where the core maps
it: on the Game Boy, the video memory a look at the screen needs. Measured on RetroArch 1.22.2:

| Target | Core | `READ_CORE_RAM` | `READ_CORE_MEMORY` |
| --- | --- | --- | --- |
| Game Boy | Gambatte | WRAM | The whole CPU bus: VRAM `8000-9FFF`, OAM `FE00-FE9F`, the I/O registers `FF40-FF4B` |
| NES | FCEUmm | RAM | RAM and PRG-RAM only: no video memory |
| Master System, Game Gear | PicoDrive | The 8 KiB of RAM | Refused: `READ_CORE_MEMORY <address> -1 no memory map defined` |
| Game Boy, [debugging server](#the-game-boy-debugging-server) | — | The whole CPU bus | No answer (SuperJMN/Zafiro.GameBoy.Debug#42) |

The host reads a set of ranges as one burst: it cuts them into reads of at most 400 bytes, whose
answers (`READ_CORE_MEMORY ffff` and three characters a byte, 1,222 bytes at most) each fit one
datagram that no link fragments, sends them all before it awaits any answer, and matches each answer
to its read by the address it echoes. RetroArch answers every datagram waiting once a frame, so the
burst is one snapshot of the frame: a Game Boy look, 8,364 bytes in 23 datagrams, took a median of
16.4 ms and at most 21.4 ms over 60 looks on Gambatte at the game's frame rate (16.7 ms a frame),
where one read at a time took 163 to 565 ms and spanned several frames. The connection runs one
exchange at a time, so the mailbox's commands go before or after a burst, never inside it.

A core that cannot give a range answers `-1` and its reason, or fewer bytes than asked: that answer is
the console's refusal, which the game's host keeps and gives to every later read of that range
without asking again, until it resyncs (a reloaded state or a reset) or the console runs another
game. A refused read of the game's RAM, by `READ_CORE_RAM` or `READ_CORE_MEMORY` by the same rule,
makes the host read the console's game again ([Game catalogs](#game-catalogs)); when it reads the
same game, the read still fails. No answer within the receive timeout is a lost datagram, not a
refusal: the read fails, and the next one asks again. A console that never answers
`READ_CORE_MEMORY`, such as the debugging server today, fails each read so.

### The screen as a picture

A client sees the player's screen through the [`look` tool](#dynamic-mcp-tools):
`AIScreen.LookAsync(session)` gives an `AIScreenLook`, the view or the reason there is none. On the
Game Boy (`gb`) the host rebuilds it from the console's video memory, one burst of the bus
(`GameBoyScreen`): the background with its scroll, the window, and the sprites of 8x8 or 8x16 with
their flips, priorities and palettes, as the hardware composes them, in four greys. A console that
refuses the read (the table above) gives no view there. On the NES, the Master System and the Game Gear, whose
cores give no video memory, the view is [the console's frame](#the-consoles-frame). Without a view,
the reason says why, and a look draws [the scene from its map](#the-scene-drawn-from-its-map).

### The console's frame

No network command of RetroArch returns the frame, but `AI_SERVICE` makes a RetroArch whose AI
Service is on post its core's frame to the URL its settings name. With `--frame-port <port>` (a
console's `framePort` in [the service](#the-configuration-file)) the console's connection listens
there, and a look at a game of a target with no renderer asks for the frame
(`IEmulatorMemoryTransport.ReadFrameAsync`): the screen as the emulator draws it, sprites and HUD
included, at one pixel a pixel, before shaders and RetroArch's own messages.

On the device, besides the network commands: Settings > AI Service, or in `retroarch.cfg`:

```
ai_service_enable = "true"
ai_service_url = "http://<host>:<frame port>/"
ai_service_pause = "false"
```

The host listens on every address of its machine (`http://*:<frame port>/`), which on Windows needs
a URL reservation (`netsh http add urlacl`) or an elevated process. With `ai_service_pause` on, the
command would pause the game. The URL is the device's one AI Service:
the player's own use of it, a translation service, cannot share it. Each console posts to a port of
its own, which is how the host tells consoles apart: a post from another address than the console's
is refused (`403`), and one that no look waits for, as the player's AI Service hotkey sends, is
answered and dropped. Every post is answered `{"press":""}`, nothing to show and no button to press,
which RetroArch takes without a message, a pause or a line in its log.

Measured on RetroArch 1.22.2 (Linux) on the ROMs of `samples/emberwick-ai`, and the original
Emberwick NES ROM:

| Target | Core | The frame posted | From `AI_SERVICE` to the post, same machine |
| --- | --- | --- | --- |
| Master System | PicoDrive | 248 x 192: the screen without the left column the game blanks; a PNG of 2.7 KB | 25.4 to 43.1 ms, median 26.0 ms (20 calls) |
| Game Gear | PicoDrive | 160 x 144; 1.6 KB | 23.7 to 41.2 ms (5 calls) |
| NES | FCEUmm | 256 x 224: the screen without 8 lines of overscan above and below; 4.0 KB | 26.1 to 43.3 ms (5 calls) |

The game did not pause (`GET_STATUS` stayed `PLAYING`) and nothing showed on screen. A look through
the MCP server, its RAM reads included, took 212 to 267 ms. The view of the Master System and the
Game Gear ROMs, with a slime beside the hero and the game paused, equalled RetroArch's own screenshot
of the core's frame pixel for pixel. The Android build of RetroArch compiles the AI Service
(`HAVE_TRANSLATE` in its `Android.mk`); it was not run on a handheld.

- **Where the frame stands in the scene.** The manifest's `screen` section, which the NES and Master
  System targets write as storage in the game's RAM: `screen.camera` (`x`, `y`, the scene's pixel the
  screen's top-left pixel shows — with optional signed high bytes `xHigh`/`yHigh` where an unpacked
  16-bit NES axis lives in non-contiguous RAM, `startColumn` in 8-pixel cells when scenes without a
  horizontal camera vary in width, and `offsetY` when a moving vertical camera carries a bottom
  overscan inset; `hiddenLeft`, the 8 columns the Master System VDP blanks at the screen's left under
  a scrolling camera; and `overscanTop`/`overscanBottom`, the 8 NTSC overscan lines above and below on
  the NES), read right after the frame arrives. A frame of the manifest's `viewport` size is the
  screen (`256x240` on the NES); one narrower by exactly `hiddenLeft`, as PicoDrive gives (`248x192`),
  starts at column `hiddenLeft`; one shorter by `overscanTop + overscanBottom`, as FCEUmm gives by
  default (`256x224`), starts at row `overscanTop` (`worldY = camera.y + 8`). A frame of any other
  size, such as one a core crops by its own options, gives no view: nothing says which of the
  screen's pixels it holds.
- **The dialogue box.** The frame is the screen as the player sees it, and the name table holds the
  box's cells in place of the scene's. In a game that covers its scene, `screen.pageBand` says when
  (`shown`) and from which screen row of cells (`row`): while a page shows, the view is the frame's
  rows above `row * 8 - overscanTop`, and a page covering every visible row of the frame leaves no
  view. `pageBand: true` gives the frame whole.
- **What refuses a frame**, as data, so the look falls back to the map: no `--frame-port`; no post
  within the receive timeout (800 ms), whose reason names the three settings; a post that holds no
  PNG. None is remembered: the next look asks again.

### The scene drawn from its map

Where the console gives neither video memory nor a frame, and for the companion off the player's
screen, the host draws the scene instead (`AISceneView.Draw`): the scene's layer of its Tiled map (the layer the
build's importer draws the scene from), each cell the picture of its tile in its tileset's image,
the bundle's copy of the target's art, as the game shows it now: the tiles it changed, the
remembered cells of the scenes' memory and the collectibles it took, as `game://state` reads them.
A tile is brought to the map's tile size as the build brings it, each pixel the average of the
opaque image pixels it covers (alpha 128 or more); one that covers none shows the map's background
colour, black without one. Sprites are not drawn: the caption says where the hero, the companion
and the actors stand. The camera is not known there, so the player's screen is the window of the
manifest's `viewport`, the target's screen (160x144 on the Game Boy and the Game Gear, 256x192 on
the Master System, 256x240 on the NES; a HUD's rows included), around the hero, moved to lie in the
scene. A room of no scene, a scene whose tileset has no image, and a TMX map, which the host does
not read, have no picture, and the reason says why.

- **What a look reads.** The I/O registers `FF40-FF4B`, the sprite table and video memory, and the
  bytes the manifest's `screen` section names, all in the same burst, so the picture is of one
  instant. The Game Boy target writes that section, as storage the host reads by bus address:
  `screen.camera` (`x`, `y` and, in a game whose scenes do not all start the map, `originX`), and, in
  a game that shows a dialogue box over a band of rows (`Scene.Cover(rows)`), `screen.pageBand`. See
  [the Game Boy's band](GameBoyTarget.md#a-band-of-the-page).
- **The dialogue box.** A band is switched in and out by two interrupts within each frame, so the
  registers hold the scene's tile map and scroll above its line and the page's below it. While the
  band shows, the renderer draws from what `screen.pageBand` says, not from those registers. By
  default it leaves the band out and draws the scene under it; `pageBand: true` draws the screen as
  the player sees it.
- **The view** (`AIScreenView`) is the picture as palette indices, with the scene's pixel its
  top-left pixel shows. `Locate(x, y)` gives the pixel a position of the scene falls on,
  `Around(x, y, width, height)` the window of that size around a position, moved to stay inside the
  view, `Zoom(factor)` each pixel as a square, and `ToPng()` an indexed PNG. A window and a zoom are
  views too. While the camera moves, its position can lead the scroll on screen by one frame's step,
  so `Locate` is exact on a camera at rest.

### Trace

`--trace <file>` writes one JSON object per line for each mailbox transaction, as it happens, so a
debugger session's per-frame timeline and the host's side read as one sequence: player input, the
game, the host and its client, the screen. Each line has `tick`, the mailbox's `tick` that the ROM
advances once a frame (a debugger reads the same RAM; `null` before the host verified the mailbox),
`wall`, the host's UTC time, and `event`:

| `event` | Written when | Other fields |
| --- | --- | --- |
| `request` | The host first sees a dialogue request it has not answered. | `reqSeq`, `kind` (`Talk`, `Said`, `ViewSwap`), `arg`; for a `Said`, `said` and `option` (a picked phrase's index). |
| `reply` | A reply is committed: a client's, the fallback, or a picked phrase's prepared answer. | `reqSeq`, `text`, `pages`, `options`. |
| `preload` | A proactive talk is committed. | `proactiveSeq`, `text`, `pages`, `options`. |
| `view` | A page turn or the menu (`ViewSwap`) is served. | `reqSeq`, `view` (`page`, `menu`), `page`. |
| `command` | An actor command is sent, and the ROM answers it. | `seq`, `status` (`sent` with `action`, then the game's answer as the action tools name it: `applied`, `held`, `rejected_invalid`, `none`, `unknown` or `timeout`). |
| `bark` | A bark is shown, held, refused or cleared. | `status` (`shown`, `held` and `rejected_busy`, as `hud_bark` names them, or `cleared`), `text`, `frames`. |
| `resync` | A reloaded state or a reset is found. | `reason`. |
| `look` | A look at the screen (`look`), or a talk's view, reads the console; its `tick` is the host's last mailbox read's, since a look reads no mailbox. | `view` (`screen`, `around`, `closeup`); `missing`, why there is no picture, when there is none; `talk: true` for a talk's view. |

A command the game refuses as busy is `held` once; the host sends it again, with no `sent` line,
only once the game is free, so a move held while a box is open shows as `sent`, `held` and, as the
box closes, the game's answer to the resend (`applied`), with the resend's `seq`.

`RetroSharp.Timeline` (`docs/Timeline.md`) runs a scenario headless with the host attached and
prints these lines between the game's own changes, frame by frame.

### The Game Boy debugging server

The Game Boy debugging MCP server (`Zafiro.GameBoy.Debug.Mcp`, which `retrosharp debug install`
registers as `gameboy-debug`) answers the same UDP commands for its own emulator, at CPU bus
addresses, so one emulator serves the debugger and the host, with no RetroArch. It is registered with
`--command-port 0`: the system picks a free loopback port as the server starts, and the server's
`get_command_endpoint` tool reports it, so the host of each session reaches that session's emulator.

```sh
# 1. In the debugging session: load_rom the ROM, then get_command_endpoint -> { "port": <port> }
# 2. The host on that port (bus addresses: the header read one way)
retrosharp-ai-mcp --catalog catalog --port <port> --addressing bus
```

The runner or Claude Code starts that host itself as the companion's own ([Try a game you are
building](#try-a-game-you-are-building)). For several companion clients on one console, run
[the service](#the-service) with a console whose `address` is `127.0.0.1` and whose `port` is that
port.

The host reads and writes the game's RAM while a breakpoint holds the game; the game answers once it
runs again. Its heartbeat, perception and untaken-dialogue bound follow the game's frames (counted
from `tick`), so fast-forwarded runs stay connected as long as the host serves the mailbox at least
once every 180 frames (up to ~3600 fps at the default 50 ms poll). The debugger's `start_realtime`
(or `--realtime`) runs the game at the Game Boy's speed between tool calls for play and wall-clock
waits. [`RuntimeDebugging.md`](RuntimeDebugging.md#attach-the-ai-host-game-boy) ("Attach the AI
host") gives the debugger's side.

### Other emulators

The host reaches an emulator only through `IEmulatorMemoryTransport` (`RetroSharp.AI.Host`): ping,
read a run of bytes at a CPU bus address, write a run of bytes at one, and read ranges of the CPU bus
outside the game's RAM as one snapshot ([What each core lets a host read](#what-each-core-lets-a-host-read)).
A bridge for another emulator (an mGBA or Mesen Lua script over TCP, a debugger) implements those
four calls, mapping the bus addresses of the game's `game.ai.json` to its own memory; one with no bus
to give returns its refusal (`AIBusRead.Refused`) rather than throwing. It hands the transport to
`AIHostRuntime`; as an `IEmulatorConnection`, it gives a game that memory in each way it may address
it, through which an `AIConsole` recognizes the game of a catalog the emulator runs. Writes of one
call must reach the ROM in order; the host writes each commit byte (`cmdSeq`, `respSeq`,
`proactiveSeq`) last and alone.

## Configuring MCP Clients

These commands need the package on NuGet, where it is not yet. Until then, replace
`dnx RetroSharp.AI.Mcp --yes --` with `dotnet run --project /abs/path/to/RetroSharp/src/RetroSharp.AI.Mcp --`.

### Claude Code

```sh
claude mcp add retrosharp-ai -- \
  dnx RetroSharp.AI.Mcp --yes -- \
  --catalog /abs/path/to/catalog \
  --memory /abs/path/to/memory
```

On Windows, prefix `dnx` with `cmd /c` (see [`RuntimeDebugging.md`](RuntimeDebugging.md)).

To let Claude Code or Codex play a console's companion on your own subscription, run the
[runner](AIRunner.md) with `--provider claude-code` or `--provider codex`; to add a console of
[the service](#the-service) to your own session, see [Bring your own brain](AICompanionClients.md).

### Codex

```sh
codex mcp add retrosharp-ai -- \
  dnx RetroSharp.AI.Mcp --yes -- \
  --catalog /abs/path/to/catalog
```

### Cursor (`.cursor/mcp.json`)

```json
{
  "mcpServers": {
    "retrosharp-ai": {
      "command": "dnx",
      "args": [
        "RetroSharp.AI.Mcp",
        "--yes",
        "--",
        "--catalog", "/abs/path/to/catalog",
        "--memory", "/abs/path/to/memory"
      ]
    }
  }
}
```

## The service

`retrosharp-ai-mcp serve <config.json>` runs the host as a service: one process serves the games of
several consoles over HTTP, each console at its own MCP endpoint. Each console belongs to a user,
whose bearer token its clients carry, and plays the games that user
[registered](#registering-a-game) with the service: no file is copied into the service and it is
never restarted for a new game or a new build. A client needs nothing of RetroSharp: a URL and a
header.

```sh
retrosharp-ai-mcp serve service.json
```

It runs until Ctrl+C or SIGTERM, which is how a container stops it. To run it always on in a Kubernetes
cluster, with each console's companion, see [AIKubernetes.md](AIKubernetes.md).

### The configuration file

```json
{
  "listen": "0.0.0.0:8080",
  "data": "data",
  "users": [
    { "name": "owner", "tokenFile": "owner.token" }
  ],
  "consoles": [
    { "name": "handheld", "user": "owner", "address": "192.168.1.40" },
    { "name": "pc", "user": "owner", "address": "127.0.0.1", "port": 55356, "framePort": 55400 }
  ]
}
```

| Property | Meaning |
| --- | --- |
| `listen` | The IP address and port the service listens on: `0.0.0.0:8080` for every interface, `127.0.0.1:8080` for this machine alone. |
| `data` | The directory of the service's data: each user's games and its consoles' memory (see below). |
| `users` | The users: each a `name` (letters, digits, `-` and `_`; it names the user's data directory) and the `tokenFile` that holds the bearer token of its calls (see below). A second user is one more entry with a token of its own. |
| `consoles` | The consoles: each a `name` (letters, digits, `-` and `_`; it names the console's endpoint and its memory directory), the `user` whose games it plays, the IP `address` of its RetroArch, which the device keeps fixed (a host name is refused: one that does not resolve while its console is off would stop the service), and the `port` of its network commands (55355 when left out). A console may give a `framePort`, a TCP port of its own (not the service's, nor another console's) where the service listens for the frames its RetroArch's AI Service posts ([The console's frame](#the-consoles-frame)). |

Paths are relative to the configuration file. The file may hold `//` comments; a property that is
not in the table is an error.

Each user keeps its data under `<data>/<user>/`:

- `games/<game>/`, the bundle of each game it registered, which the service reads again when it
  starts;
- `memory/<console>/<game>.json`, the episodic memory of each game on each of its consoles. A
  rebuilt game keeps its name, and so its memory.

### Users and tokens

Every request carries its user's token, as `Authorization: Bearer <token>`: the token says which
user calls. A request with no user's token gets `401 Unauthorized` and reaches nothing. A user's
token is the content of the file its `tokenFile` names; the service does not start while that file
is missing or empty, or while two users share a token. No command line option or environment
variable takes a token, so it shows in no process list; a container mounts each token file from a
secret. Any long random string serves:

```sh
openssl rand -hex 32 > owner.token
```

A user reaches its own consoles and games alone: another user's console is not found (`404`), and
its games are neither listed for it nor served on its consoles.

The service speaks plain HTTP and RetroArch's network commands have no password: both are for a
trusted local network. Anyone on the network can reach a console's RetroArch directly; the token
keeps the companion's tools, the games and their memory to the clients that hold it.

### Registering a game

A user's games are at `http://<listen>/games`:

| Call | Answer |
| --- | --- |
| `PUT /games/<name>`, with the zip archive of a [game bundle](#game-bundles) as its body | `200` and the game (`name`, `romFileName`, `target`, `buildId`): the user's consoles serve it from their next request. A game already registered as `<name>` is replaced by this build. |
| `GET /games` | `200` and `{"games": [...], "unreadable": [{"name", "error"}]}`: the user's games its consoles serve, and apart the stored games the service cannot hold, each with the reason. |
| `DELETE /games/<name>` | `204`, or `404` when the user has no game of that name, an unreadable one included: its consoles stop serving it. |

`<name>` is letters, digits, `.`, `-` and `_`, starting with a letter or a digit: the ROM's file
name, such as `emberwick-ai.gb`, serves. The archive holds the bundle's files at its root
(`game.ai.json` among them). [`retrosharp-ai-mcp deploy`](#deploying-a-game-to-a-handheld) makes
this call for each built ROM.

- A refused registration answers `400` with `{"error": "<reason>"}` and leaves the user's games as
  they were, the older build of a rebuilt game included: a body that is not a zip archive, an entry
  that leaves the bundle, a `game.ai.json` that names a file outside the bundle or one it does not
  hold, a name that cannot name a game, and a `buildId` that another of the user's games has (one
  game's builds for several targets share it: the user's catalog holds one of them).
- A console running the game when a new build replaces it serves the new build from its next
  request, as it moves between games ([Game catalogs](#game-catalogs)): its clients get
  `notifications/tools/list_changed`, and a `game_wait_event` in flight ends with an
  `AIGameChangedException` error. A new build whose `buildId` changed is served once the console
  runs its ROM.
- A stored game the service cannot hold when it starts, such as one an older build registered whose
  `game.ai.json` this build refuses, does not stop it: the service starts on the user's other games,
  logs `Game '<name>' in <directory> is not served: <reason>`, and lists the game under
  `unreadable` until a `PUT /games/<name>` replaces it or a `DELETE /games/<name>` removes it. So
  does a stored game whose `buildId` a game before it by name has. A directory there whose name
  cannot name a game, such as `lost+found`, is listed too; only removing it from the folder ends
  that.
- A request body is at most 30 MB.

### Deploying a game to a handheld

After building the ROM with `retrosharp` (whose AI plugin writes `<rom>.ai-catalog` beside it),
`retrosharp-ai-mcp deploy` registers its bundle with the service as the game named after the ROM and
sends the ROM to the handheld in one command, so all that remains is opening the ROM in RetroArch:

```sh
export RETROSHARP_AI_SERVICE=http://192.168.1.10:8080
export RETROSHARP_AI_MCP_TOKEN=$(cat owner.token)
retrosharp --target gb game.retrosharp.json
retrosharp-ai-mcp deploy --adb /sdcard/ROMs bin/game.gb
```

- It takes the built `<rom>` and loads the game bundle the build wrote beside it
  (`<rom>.ai-catalog/<rom file name>/`).
- The service's URL is `RETROSHARP_AI_SERVICE` and the user's token `RETROSHARP_AI_MCP_TOKEN`, the
  variable the companion's clients read; no option takes either, so the token shows in no process
  list. Keep both in your shell's profile.
- `--adb <folder>` pushes the ROM with `adb` to that folder of the Android device adb sees
  (`ANDROID_SERIAL` picks one of several): the folder RetroArch opens content from, which you choose
  in RetroArch. `--copy-to <folder>` copies it into an existing folder of this machine, such as a
  mounted SD card. With neither, deploy registers the bundle only.
- It stops at the first step that fails, and says which and why: `deploy stopped at the
  registration` (a missing ROM or bundle, a variable not set, the service unreachable,
  `401 Unauthorized` for a token that is no user's, or the reason the service refused the game) or
  `at the device` (a folder that is not there or cannot be written, adb missing, or adb's own error,
  such as no device).

### The endpoints

Each console's game is at `http://<listen>/consoles/<name>/mcp`, over MCP's streamable HTTP
transport (2025-06-18). `?role=<actor>` scopes a client to one declared actor, as `--role` does for
stdio. In Claude Code:

```sh
claude mcp add --transport http lyra "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --header "Authorization: Bearer $(cat token)"
```

- A client opens a session with `initialize`; the response's `Mcp-Session-Id` header names it in
  every later request. A request that names no session gets `400`, and one whose session is not
  there gets `404`: the client initializes again. `DELETE` ends a session, and the service drops a
  session nothing used for an hour.
- Several clients share a console: each has its own session, role and event cursor, so no client
  takes another's events, and their commands take turns on the console's one mailbox. Never
  connect two hosts to one RetroArch: their mailbox writes would race.
- A request is answered on an event stream (`text/event-stream`) that holds its one response.
  `game_wait_event` keeps its request open until an event arrives or its `timeoutSeconds` pass
  (25 by default); behind a proxy, keep `timeoutSeconds` under the proxy's read timeout. A request
  is cancelled by closing its connection or with `notifications/cancelled`, and then has no response.
- `GET` with the session's header opens its stream of notifications:
  `notifications/tools/list_changed` and `notifications/resources/list_changed` when the console's
  game changes. A session has one such stream: a second `GET` while it is open gets `409`.

### Consoles that are off

Each console has its own connection, session and memory, and the service keeps reading every one.
While a console is off, or runs none of its user's games, its endpoint lists no tools and
`game://state` reads `"connected": false` with what the service read of it; the other consoles
answer as usual. When the console starts one of its user's games, or its user registers the game
it runs, its endpoint serves it, with no restart, and tells its connected clients that the tools
changed.

On Android, RetroArch serves network commands only in a build with both
`HAVE_NETWORK_CMD` and `HAVE_COMMAND`, such as the nightly
(`com.retroarch.aarch64`): RetroArch 1.19.1 from the Play Store has neither,
and the 1.22.2 stable APK shows "Network Commands" in its menu but neither
keeps the setting nor listens on the port.

## Dynamic MCP Resources

- `game://state` — `running` (as `game_wait_event` gives it), `tick`, `buildId`, decoded
  `AI.Expose` resources (with enum labels and active `union` cases), and
  `AIDialogue` state when `ui.dialogue` is declared. When the game declares
  its player (`AI.ExposePlayer`), `observations` lists the observations that
  still hold, as `game_wait_event` gives them. While
  the console runs no game of the catalog, `game://state` is the only resource:
  `connected: false` and `recognition`, what the host read
  ([Game catalogs](#game-catalogs)).
- `game://state/<resource>` — focused live value of one `AI.Expose` resource.
- `game://world` — parsed Tiled `.tmj` maps, dimensions, doors, triggers, and
  object properties, read from the bundle, each scene's `value` (what a
  `SceneAsset` field of the live state, such as a room, holds for it), and each map's `terrain`:
  the Tiled classes (`type`) its tilesets give the tiles it draws, with their
  tile counts, most first (a tile without a class, such as grass, is no
  terrain). When the manifest has `world.tileChanges` or
  `world.collectibles`, the active scene (`world.activeScene`, or a game's only
  scene) shows as the game left it: its `changes` list each authored
  collectible its `Scene.Collect` took, as the tile its Tiled `collected`
  property names, then each cell its `Scene.SetTile` changed (`column` and
  `row` in the map, `tile` and that tile's `terrain`; a cell's later change
  shows over a taken collectible),
  each cell keeping the terrain of the map's other tile layers, and its terrain
  counts them as they are now. When it has `world.memory`, every other scene
  shows, in the same way, the cells the tileset marks `remembered` as the game
  left them (an opened chest seen from the cave); the rest of each scene shows
  as designed.
- `game://prompts` — inline and file-backed `AI.Describe` / `AI.DescribeFile`
  lore and persona descriptions.
- `game://memory` — episodic memory: `game`, the number of the game being
  played; its memory: its notes, the details (`entries`, the last 50), its
  lasting memories (`lasting`, each with its `id`, at most `lastingLimit`, 20)
  and the opinion of the player (`opinion`, once one is given); and the
  archived games (`archives`), each with its memory, each note with the
  `game` it is about.

## Dynamic MCP Tools

Every tool that writes to the game (actor actions, `dialogue_reply`,
`dialogue_preload`, `hud_bark`) is a tool error of kind
`AIGameNotRunningException` while the game is not running (`running` false
in `game_wait_event`'s `state`); the memory tools still run.

**An action that answers a moment that is over changes nothing and returns
status `over`**, with the `reason`; it is not a tool error. The host decides
it, the same for every client, from the wake the client received last (its
last `game_wait_event` result):

- a `dialogue_reply` when no `Talk` or `Said` request waits for a reply;
- a `hud_bark`, a `dialogue_preload` or an actor action when the client's
  last wake had reason `observation` and none of that wake's observations
  holds any more (the player has moved on while the client thought).

A wake of any other reason is not judged, nor is a client that has not waited
yet, and the memory tools always run. A client therefore reads nothing before
it reacts: it sends the action and lets an `over` go.

- **Actor actions** (`<actor_snake>_<method_snake>`, e.g. `companion_move_to`,
  `boss_tactician_set_tactic`): generated from `manifest.actors` with JSON
  Schema integer bounds (`u8`/`i8`/`u16`/`i16`), booleans, and enum string
  labels. Returns structured status (`applied`, `held`,
  `rejected_invalid`, `timeout`, `aborted_by_resync`, or
  `pending_command_in_flight`). `held` means the game was not in play (`AI.Poll`'s
  `busy` or `Scene.IsCovered()`, which the ROM publishes in `AIMailbox.busy` each
  frame): the host holds the command and sends it again once the game is free, so it
  runs within a few frames of the game being free with no further call. A newer command for the same actor replaces it (unless
  an earlier command still awaits the game's answer after a `timeout`: then
  the newer one gets `pending_command_in_flight` and is not sent); a lost
  connection to the emulator or a `state_reloaded` resync drops it. A resync
  a tool call finds returns `aborted_by_resync` and also wakes
  `game_wait_event` with `state_reloaded`.
- **Dialogue UI** (only when `ui.dialogue` is declared):
  - `dialogue_reply(text?, pages?, options?, answers?)` — answers the player's pending
    `Talk` or `Said` request (its description, like `dialogue_preload`'s and `hud_bark`'s, gives
    the box's size and the characters its font has): normalizes, wraps, caches all pages for
    automatic background `ViewSwap`, clears stale preloads, and commits
    `respSeq`. With no request pending, as while the player reads a reply or
    turns its page, or after the player cancelled THINKING with `B`, it
    returns `over` and changes nothing, so the pages on screen stay
    those of the reply the player reads. Each of
    `pages` starts a page, and one longer than a page flows on to the next;
    a reply of more pages than the host keeps (16) is a tool error, never
    cut. `options` are up to 3 phrases the player could say
    next, each of at most `ui.dialogue.optionChars` characters (`2 * cols`: 36 on
    Game Boy and Game Gear, 58 on Master System, 60 on NES): a
    longer phrase, or a fourth, is a tool error naming the limit, never cut.
    A menu row shows `cols - 1` characters of a phrase (17 on GB/GG, 28 on SMS,
    29 on NES) and a `>` when it goes on; the
    phrase under the cursor scrolls through the rest, so its words that matter
    come first. The game always adds a last option of its own, `ESCRIBIR...`, which
    opens an on-screen keyboard, so a client never offers it. With `options`
    and no `text` or `pages`, the menu of phrases shows at once (answer a
    `Talk` that way to open straight on the suggested phrases); a reply with
    none of the three is a tool error. A reply with `options` ends in the menu; one without
    closes with `A` on its last page, and the player reaches `ESCRIBIR...` by
    talking again.
  - `answers` (on `dialogue_reply` and `dialogue_preload`) prepares the
    answer to each phrase of `options`, in their order: an object with the
    reply's own `text`, `pages` and `options` (whose phrases get no answers
    of their own) and an optional `move`, `{ "tool": "<actor tool>",
    "arguments": { ... } }`. The game tells the host which phrase the player
    picked (`saidOption`), and the host shows that phrase's answer at once,
    with no client turn, and sends its move, which comes back `held` while
    the box is open and starts as the player closes it. The client then wakes
    with reason `said` and a `player_said` synthetic event whose reason gives
    the player's words, the answer shown and the move's status; no request is
    pending, so a `dialogue_reply` returns `over`. A typed text, or
    a phrase with no answer, stays a `Said` request for the client. More
    answers than phrases, a move that names no actor tool of the client, or
    arguments that tool refuses are tool errors of the call that offers them.
    A new reply or preload replaces the answers, and a `state_reloaded`
    resync drops them.
  - **No client**: a `Talk` or `Said` request is a client's once
    `game_wait_event` returns it; one no client takes within 10 s of game time
    (600 frames, `AIHostRuntimeOptions.UntakenDialogueTimeout`, counted from the
    ROM's `tick`, so a paused or stopped emulator never expires it), as when no model
    client runs or the one connected is busy with an earlier turn, gets
    `--fallback-text` as its reply from the host, so the box leaves THINKING
    for a page the player closes with `A`. A late `dialogue_reply` to it
    returns `over`; the player's next talk is a new request. The
    host never answers a request a client took, however long the client
    takes.
  - `dialogue_preload(text?, pages?, options?, answers?)` — preloads a proactive message
    or returns `rejected_busy` without overwriting RAM if a dialogue modal is
    already open (the ROM's later outcome appears in `game://state` under
    `dialogue.proactiveResult`). As for a reply, `pages` flow on and a
    preload of more than 16 pages is a tool error, and with no `text` and no
    `pages` the menu of phrases shows at once.
- **HUD barks** (only when `ui.bark` is declared):
  - `hud_bark(text)` — shows non-blocking HUD commentary on one row, up to
    `ui.bark.maxChars` characters (`60` across every target): a bark up to
    `ui.bark.cols` (18 on Game Boy and Game Gear, 29 on Master System, 30 on
    NES) displays statically for 2 seconds; a longer bark scrolls horizontally
    across the row (its first window holds 8 frames a character of
    `ui.bark.cols`, 2.4 seconds on Game Boy and Game Gear, 3.9 on Master System
    and 4 on NES, then 1 character every 8 frames, 1 second on its end, then
    clears). A bark longer than `ui.bark.maxChars` is a tool
    error.
    One sent while the game is not in play (`AIMailbox.busy`: a dialogue box,
    the bag, a sign, any `Scene.Cover`, or explicit `busy: true` on `AI.Poll`)
    returns `held`: it waits, and shows once the game is free (a showing bark
    pauses while not in play and resumes when the game is free). One sent while
    the last has not shown yet or still shows returns `rejected_busy`. A new game
    (an event `newGameEvents` lists) or a `state_reloaded` resync blanks the row.
- **Looking at the screen** (only when the game declares its player with `AI.ExposePlayer`):
  - `look(view?, of?, x?, y?)` — returns a picture of the player's screen, the view the host
    rebuilds from the console's video memory or takes from the frame the console gives
    ([The screen as a picture](#the-screen-as-a-picture), her own dialogue box left out) or, where
    the console gives neither, the hero's scene drawn from its map ([The scene drawn from its map](#the-scene-drawn-from-its-map)), as MCP image content
    (`image/png`), and its caption, what the game declares about it, as the result's text and
    structured content. It writes nothing, so it also runs while the game is not running, and
    `tools/list` gives it the annotation `readOnlyHint: true`, by which the runner sends its result
    back to its model in the same turn (docs/AIRunner.md, [Pictures](AIRunner.md#pictures)). `view`
    chooses the detail:

    | `view` | Shows | Scale | Picture |
    | --- | --- | --- | --- |
    | `screen` (default) | the whole screen, 160x144 on the Game Boy | 2 | 320x288 |
    | `around` | 64x64 pixels of the hero's room around a point | 4 | 256x256 |
    | `closeup` | 32x32 pixels around a point | 8 | 256x256 |

    The point of `around` and `closeup` is the hero (`of: "hero"`, the default; the centre of his
    body when `AI.ExposePlayerFacing` gives its size), the companion (`of: "companion"`), or a
    position of the hero's room, `x` and `y`, in the coordinates the movement tools take. The window
    moves to stay on the screen. She sees the player's screen, and around herself when she is off
    it: a point of the hero's room off the screen is a tool error that says where the screen is, and
    the companion off it, in his room or another, is seen in her room drawn from its map, the window
    moved to stay in the room. A point on `screen`, `x` without `y`, and `of` with `x` and `y` are
    tool errors too. The caption, in Emberwick AI's Tree scene:

    ```json
    {"picture": "screen", "source": "screen", "room": "World",
     "area": {"x": 164, "y": 152, "width": 160, "height": 144}, "scale": 2,
     "hero": {"x": 216, "y": 192, "room": "World", "facing": "Up", "inPicture": {"x": 104, "y": 80}},
     "companion": {"x": 256, "y": 272, "room": "World", "inPicture": {"x": 184, "y": 240}},
     "ahead": {"classes": ["tree"], "inPicture": {"x": 120, "y": 48, "width": 32, "height": 32}},
     "terrain": [{"class": "tree", "inPicture": [{"x": 88, "y": 16, "width": 64, "height": 64}]}]}
    ```

    `source` is where the picture comes from: `screen`, the console's, or `map`, the room drawn from
    its map, which shows no sprite. `room` is the scene it shows, and `area` the part of it, in room
    pixels, and `scale` the picture's
    pixels per room pixel; `inPicture` is the picture pixel a position falls on, given when the picture
    shows it. `facing` is the label of the game's facing enum, as `game://state` shows it. `ahead` is
    the map cell in front of him, the one an observation's `ahead` reads (below): `classes`, the
    classes that name it, left out when none does, since an empty list would read as nothing in front
    of him, where a sprite, or a class one tile further, may stand; and `inPicture`, its box in the
    picture's pixels, clipped to the picture and given when the picture shows it, named or not, so
    that a question about what is in front of him is about those pixels and not about his own sprite
    (#4495). `ahead` is left out when he faces no way, his room has no map or the cell is off it, and
    when no class names the cell and the picture does not show it. `terrain` is each class of the tiles of the hero's map in the picture, tile changes
    included, with the box of each group of its cells that touch, by a side or a corner, in the
    picture's pixels: where a class lies, not what thing it is. The classes name the map's tiles only.
    A declared name wins over what the pixels suggest. A look that gets no picture, neither from the
    console nor from the map (a room of no scene), returns the caption with `missing`, why, and no
    `source`, `room`, `area`, `scale`, `terrain` or `inPicture`; it is no error.

    `actors` names the sprites the game names: the live actors of the resources it exposes with
    `AI.Expose`, each a type that implements Portable2D's `IActor` (the SDK's README says which are
    placed). In Emberwick AI's hall, with a bat and a turret on screen:

    ```json
    "actors": [{"name": "Bat", "resource": "foes", "slot": 0, "x": 310, "y": 108, "inPicture": {"x": 172, "y": 72}},
               {"name": "Turret", "resource": "foes", "slot": 1, "x": 336, "y": 192, "inPicture": {"x": 224, "y": 240}}]
    ```

    `name` is the actor's type, the case of a union its slot holds: the game's own name for it, which
    16x16 art in four tones may not show. `resource` and `slot` say where `game://state` holds it
    (`slot` is left out for an actor outside an array), `x` and `y` are where the game draws it, the
    top-left corner of its art in the coordinates of the hero's position, and `inPicture` is the
    picture pixel that falls on, given when the picture shows it and is of the hero's room. A slot with no live actor is not
    listed, and `actors` is left out when none is live: an empty list would read as no sprite on
    screen. A sprite the game does not expose as an actor (a pickup, a shot) is in the picture alone.
    The position is the game's after its last step, and the picture the frame drawn before it: a
    moving actor's `inPicture` leads its sprite by one step. The tool's description lists the names a
    game's `actors` can hold. The manifest carries the declaration as `placed`: for each actor type of
    each resource, its `resource`, its `name`, the scalars `x`, `y` and `active` (inside an array,
    element 0's with the array's `length` and `stride`), and `when`, the union cases it lies in, each
    a `tag` scalar and the `value` it has for that case.

    **Measured** (Claude Code 2.1.337, its default model Opus 5.5, attached over HTTP to a headless
    console running Emberwick AI's Game Boy ROM, one run per scene): asked "What is in front of the
    hero? Look at the game's screen with the lyra tools, then answer in one short sentence." on the
    seven scenes of roadmap #4457, it called `look` and answered right on all seven: the tree, the
    lake's water, the signpost, open grass with the chest up and to the right, the locked door past a
    strip of floor, the row of stone blocks, and the key. Each answer took 2.8 to 6.7 s. Before
    `ahead` was left out when empty, the locked door and the stone blocks, one tile past the cell
    `ahead` reads, were answered "nothing".
- **Lifecycle & memory**:
  - `game_wait_event(timeoutSeconds?, onlyDialogue?, latencySeconds?)` — drains buffered ROM
    events (values of the game's event enum), detects pending `Talk`/`Said` dialogue requests (a `Said`
    request carries the player's own words in `dialogue.said`: a phrase they picked or text they typed),
    a picked phrase the host answered with its prepared answer (reason `said`, a `player_said`
    synthetic event; it wakes `onlyDialogue` too) and `state_reloaded` save-state/reset resyncs, and returns a fresh decoded
    state snapshot. A ROM that reboots under a wait has no mailbox header until it writes it again: the wait goes on
    through it and wakes with `state_reloaded` once the header is back, and ends with the header's error only when it
    is still missing at the timeout. The snapshot's `running` is false while the game's `tick`, which `AI.Poll` advances
    once a frame, has not moved for a second, as in a crashed emulator or
    one a debugger paused: the host then refuses the tools that write to the game until
    the tick moves again. Because the heartbeat, perception and the untaken-dialogue bound
    run on the game clock (frames the ROM's `tick` advanced), they advance only as frames
    run and pause automatically while the game is stopped. Its `game` is the number of the game being played, from 1,
    and each event's `game` the game it happened in: an event that starts a
    new game belongs to the game it starts. When the game declares its player with `AI.ExposePlayer`
    (and its companion with `AI.ExposeCompanion`), it also wakes with reason
    `observation` on what a companion would notice of the player's movement,
    each a synthetic event with a name and a sentence: `player_idle`,
    `player_paces`, `player_circles_companion`, `player_flees_companion`,
    `player_chases_companion`, `player_faces_companion` and
    `player_turns_from_companion`, and on each notable thing the player comes
    upon for the first time in a game, `player_finds`, whose `thing` names it
    by its class: `{"name": "player_finds", "thing": "cave mouth", "reason":
    "The player came upon the cave mouth."}`. A thing is notable when its tile's
    tileset marks it with the bool Tiled property `notable`
    (`sdk/RetroSharp.AI/README.md`), and the notable cells of one class that
    touch, by a side or a corner, are one thing; the player comes upon it when
    one of its cells, in the map of his room as it is now (a chest the game
    opened with `Scene.SetTile` shows its open tile, which need not be
    notable), lies within the distance `terrain` uses, below. Each thing is
    found once a game: a room change, a jump and a reloaded state of the same
    playthrough do not find it again; a new game (`newGameEvents`) does, and so
    does a host started again. A find holds while the player stays near its
    thing. With no `notable` in Tiled, the player also has new sights,
    `player_sees_new`: `{"name": "player_sees_new", "reason": "The player came
    near something he has not seen before."}`. It wakes the first time in a game
    that tiles of his room's map (on any tile layer, classed or not, a tile the
    game drew with `Scene.SetTile` included) come within the distance `terrain`
    uses that had not been that near him at any sample of the game. A tile is a
    tile of a tileset: the same tile in another cell, or in another map of its
    tileset, is no new sight, and tiles are not grouped into things. What is
    near him at the first sample of a game is where it starts, no new sight. New
    tiles that come near while the last new sight holds join it; a new sight
    holds while one of its tiles stays near him, so walking along a lake is one
    sight. New tiles that come near in the sample of a `player_finds` are that
    find's, so a notable thing and the sight of it are one wake. Another new
    sight waits for the cooldown of the last, while its tiles stay unseen. Like
    the finds, the tiles seen are kept through a room change, a jump and a
    reloaded state, and seen anew in a new game. The wake holds no picture: the
    client calls `look` for one. The host samples the declared positions
    every 200 ms of game time (12 frames, `AIPerceptionOptions`), takes the player's heading from the
    facing the game declares with `AI.ExposePlayerFacing`, else from his last
    step, reports each observation once per occurrence with a cooldown,
    and pauses while the game is not in play (`AIMailbox.busy`: a dialogue,
    the bag, a sign, any `Scene.Cover`, or explicit `busy: true` on `AI.Poll`):
    the time spent not in play is not seen, so the samples after it follow those
    before it, and an observation whose state lasts through it (the hero idle,
    or facing her, where he stood) is not reported again. An observation also carries
    `terrain` when the map of the player's room (the scene whose `value` the
    room holds) has classed tiles within 32 pixels of the player
    (`AIPerceptionOptions.TerrainDistance`), each class once, nearest first:
    `["water", "tree"]`. With a declared facing, the distance is measured from
    the centre of the player's body, and `ahead` lists the classes of the map
    cell he faces (the cell one half-body and one half-tile from that centre
    along his facing), which `terrain` then leaves out: `"ahead": ["tree"],
    "terrain": ["rock"]`; a find's thing is always in one of them. Each observation also says whether it still `holds`
    and its `ageSeconds`, how long ago in game time it was made. An observation holds while
    what it says has held at every sample since: a state while it lasts (an
    idle hero until he walks), an act while what it left lasts (running off
    while he stays away from her, turning away while his back stays to her,
    circling her while he stays by the spot where he circled her); time spent
    not in play (a dialogue, bag, sign or explicit `busy`) does not end it. A room change, a jump or a reload ends every
    observation made before it. Once it no longer holds, the host
    withdraws it, so a later wait neither wakes on it nor returns it, and
    refuses as `over` the barks, talks and actor actions of a client whose
    last wake brought nothing else that holds (see the rule above). A wait
    that is cancelled (`notifications/cancelled`, or its HTTP request closed)
    takes nothing: its events and the player's request stay for the next
    wait. When the game declares its player (`AI.ExposePlayer`), a wait that
    reports a pending `Talk` or `Said` request also holds `view`, the talk's
    view: the caption `look` gives for `around` the hero (below), with its
    picture as MCP image content beside the JSON. The host reads it once, at
    its first poll that sees the dialogue open (a player's talk, or a
    proactive one the player answers with a `Said`), with the dialogue box
    left out, and keeps it until the dialogue closes or a state is reloaded,
    so a `Said` typed seconds later carries the view of when the talk
    opened, not the keyboard that covers the screen then. A sprite the game
    stops drawing as the box opens (Emberwick AI draws none below the box's
    top line) is not in the picture; the caption's `actors` still name it. On
    a console that gives no video memory, the picture is the hero's scene
    drawn from its map, as `look`'s; with neither, `view` is the caption with
    `missing`. A hero off the screen the console shows, which `look`
    refuses, leaves the talk without `view`. A read of the view that fails
    fails the wait, as any read of the console does, and the next wait
    reads it again. No other wake holds a view.

    Two rules keep a wake on what is not the player's for when its client can
    still act on it (#4738). While the game's bark row is taken (the ROM has
    not taken the last `hud_bark` yet or still shows it, the test that makes a
    bark `rejected_busy`), ROM events and observations do not wake the wait:
    they stay in the log, and the wait wakes with all of them once the row
    frees, or at its timeout, which still bounds it. With `latencySeconds`, how
    long the client takes from a wake to its calls, an observation wakes the
    wait only when observations of its name usually hold longer than its age
    and that latency together, so that what the client does lands while it
    holds; the host keeps how long the last five of each name held, in game
    time, from their report to the sample that saw them over, and "usually" is
    their median. A name none of whose observations has ended yet wakes it.
    The others stay in the log and come with the next wake that still finds
    them holding. Without `latencySeconds`, every observation that holds wakes
    it. Neither rule holds back a `Talk`, a `Said`, a picked phrase or a
    reloaded state.
  - `memory_add(note, game, tag?, lasting?, replaces?)`,
    `memory_opinion(opinion, game)` and `memory_clear(includeArchives?)` —
    manage episodic memory (an event the game emits with `AI.EmitNewGame`,
    listed in the manifest's `newGameEvents`, archives the game's memory and
    begins the next game with an empty one; every other event, such as
    `HeroDied`, and a state of the same playthrough reloaded preserve it, as
    `sdk/RetroSharp.AI/README.md` says under `AI.EmitNewGame`). A note is a
    detail, of which the game keeps the last 50, or, with `lasting`, a lasting
    memory, which the game keeps for good, with an `id`: a lasting note made
    while the game holds 20 is a tool error that names `replaces`, and nothing
    changes. `replaces` names the ids of the game's lasting memories the note
    takes the place of, which go as it joins: one drops a memory, several
    merge into the note; an id the game does not hold is a tool error, and
    nothing changes. Nothing else drops a lasting memory but `memory_clear`,
    which clears the game's details, lasting memories and opinion.
    `memory_opinion` rewrites the opinion of the player. A note and an
    opinion name the `game` they are about, the `game` of the event they
    follow: one about the game before a new game joins that game's archive,
    not the new game, and a game the memory no longer keeps (it keeps the
    last 10 games, a game with an empty memory only until the next ends) or
    one not begun yet is a tool error.
