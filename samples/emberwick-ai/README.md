# Emberwick AI

Sample Layer: `portable-sdk`

This `RetroSharp.AI` reference sample and test fixture has an overworld with a [house](#the-house-that-nothing-names) of its own and a [puzzle](#the-cellars-puzzle) in its cellar, a
[beach with a monkey](#the-beach-and-its-monkey), its six-room Power Glove dungeon, enemy union
pool, wand chest, armored boss, and battery save, now paired
with an optional live AI companion driven through `sdk/RetroSharp.AI`,
`src/RetroSharp.Sdk.Plugins.AI`, and the universal `.NET 10` host stack (`RetroSharp.AI.Mcp` or
`RetroSharp.AI.Runner`).

## What `RetroSharp.AI` Gives Emberwick

- **Zero-copy state resources (`AI.Expose`)**: exposes `player`, `villager`, compact `telemetry`
  (`room`, `chestOpened`, `lockOpened`, `bossDefeated`, `deaths`), live `foes`
  (`ActorSlots<Foe, 4>` union slots of `Slime`, `Bat`, and `Turret`), and live `boss` HP in
  the game's manifest, `game.ai.json` in its [bundle](../../docs/AIMcpServer.md#game-bundles), with zero runtime code and zero extra RAM.
  The foes and the boss are actors (`IActor`) whose `X()`, `Y()` and `IsActive()` return fields, so
  exposing them also places them: the caption of `look` names each live one (`Turret`, `Bat`,
  `Slime`, `Boss`) where it stands on screen, which its small art alone may not tell.
- **A companion who notices (`AI.ExposePlayer`, `AI.ExposePlayerFacing`, `AI.ExposeCompanion`)**:
  points the host at the hero's `body.x`/`body.y`, `scene` and `facing` (his 16-pixel body) and at
  the villager's `x`, `y` and `room` (a `SceneAsset` too), so it wakes Lyra when the hero idles,
  paces, walks circles around her, runs off, chases her, faces her or turns his back on her, even
  turning in place, and tells her what lies in front of him apart from what lies around him: the
  classes the Emberwick tilesets (`samples/shared/emberwick/assets/tilesets`) give their tiles, such as
  water, a tree, the cave mouth or a locked door. The tilesets mark the cave mouth, the signpost, the closed chest and
  the locked door `notable`, so she also wakes the first time in a game the hero comes upon each of them
  (`player_finds`). With no metadata, she also wakes the first time in a game that tiles the hero has never been
  near come near him, such as the lake, the house or the cave's entry (`player_sees_new`), and may `look` and
  remark on it (#4466; measured in [`docs/AIRunner.md`](../../docs/AIRunner.md#new-sights-on-a-first-walk)). The system prompt describes each room by the terrain it has and
  lacks. The persona asks her to speak like a person: qualitative, funny,
  reacting to what she notices, and never reciting hearts, hits or counters.
- **Lifecycle-aware events (`enum AIEvent`, `AI.Emit`)**: emits `NewGame`, `RoomChanged`,
  `HeroHurt`, `HeroDied`, `BushCut`, `ChestOpened`, `LockOpened`, `KeyCollected`,
  `BossDefeated`, and `CompanionStopped`. Once a save exists (after the first room transition), `HeroDied` respawns at the
  last save and preserves episodic memory; dying before the first save starts a fresh run and emits
  `NewGame` with `AI.EmitNewGame`, which archives active entries.
- **Start again from scratch**: open the bag with Start and hold `A` for about two seconds
  (`Rules.RestartHoldTicks`, 120 polls; button 2 on the Master System and the Game Gear). The game
  erases its save (`Save.Erase`), plays the stairs sound and starts a new game, which emits
  `NewGame`, so the host archives the companion's memory. A shorter hold does nothing.
- **Autonomous companion actions (`CompanionActions : IAIActor`)**: declares `Stay`, `Follow`,
  `GoTo(targetX, targetY)`, `Lead(targetX, targetY)`, `ApproachCall(alert, autoTalk)`, and
  `Teleport(room, targetX, targetY)`,
  dispatched via `AI.Poll(ref EmberwickState.game)` (which includes `Scene.IsCovered()` automatically) so
  a command waits while the pause bag, a road sign, or a dialogue box covers the screen: the tool reports
  `held` and the host sends it again once the screen uncovers, so it runs within a few frames of it.
- **A companion who walks like one**: she walks at the hero's pace and faces the way she goes.
  `Follow` and `ApproachCall` walk the hero's own path, a ring of his last 128 steps in the room
  (`Trail`), so she goes around whatever he went around; through a door she appears where he came
  in. `GoTo` and `Lead` find their way with a local rule (`Route`): straight on each axis that is
  free, along the wall when none is, and giving up after four seconds without getting nearer.
  `Lead` walks ahead of the hero and waits, facing him, while he lags more than 48 px behind, for as
  long as he stands there; once he walks away from her, 96 px or out of the room, she follows him
  again. Following, she steps back off a hero who walks into her, so she stands on him only in a
  dead end, and she turns to him when a talk opens. The `CompanionStopped` event and
  `villager.goal` tell the host how a walk ended: `Arrived`, `Blocked` or `HeroLeft`.
- **No actor over a box**: while `AIDialogue`'s box or a sign's shows, the hero, the foes, the pickups and Lyra draw
  only where they keep above the box's top line, so none covers the box or its text (#4270).
- **Paginated dialogue and non-blocking HUD barks**: uses `AIDialogue` (a 6-row box that covers the HUD's rows too, shared
  6x`Cols` `u8` rows — 18 columns on Game Boy and Game Gear, 29 on Master System, 30 on NES — with host-assisted forward
  `ViewSwap` paging and a blinking more-text marker, a menu of suggested phrases of up to `2 * Cols` characters (36 on
  GB/GG, 58 on SMS, 60 on NES), the one under the cursor scrolling when it is longer than its row, ending in
  `ESCRIBIR...`, which opens an on-screen keyboard (D-pad, A types, B deletes, A on the `ENVIAR` key under the
  letters sends, and Start sends from any key; centred with wider key spacing on NES and Master System), so the player
  says a picked phrase or free text to Lyra, atomic preload superseding, disconnect-safe `B` cancel, and
  `AIDialogueEvent`-driven SFX) and `AIBark.Update<1>(Ui)` (non-blocking 60 FPS commentary on HUD row 1, up to 60
  characters: static across the full target width — 18 columns on GB, 30 on NES — or scrolling horizontally when longer).
- **Lore & persona (`AI.DescribeFile`)**: attaches [`prompts/companion.md`](prompts/companion.md)
  to `game.ai.json` so any MCP client or standalone LLM runner receives world lore and
  voice guidance automatically.

## Playtest UX Fixes and Offline 1989 Fallback

- **No accidental dialogue in combat**: `Follow` stops at a 32 px cushion (`Rules.FollowStopDistance`),
  and talking to the companion takes either `Select` anywhere in her room or `A` while the hero
  faces her at talking distance (she lies mostly the way he faces, not beside him) and off him;
  neither opens while he is fighting: hurt, or with a foe within `Rules.FightReach` (40 px, the
  sword's reach and a knockback). `Select` needs no distance: she answers from where she
  stands and the hero keeps his facing, so "what is this in front of me?" is about what he looked
  at. `A` beside the road sign reads it. Otherwise `A`
  swings, so sword swings never open dialogue by mistake, and a read never swings. A talk she
  starts herself (`ApproachCall` with `autoTalk`) never stops a walking hero: beside him she waits
  until he has stood still for half a second (`Rules.TalkStillFrames`, 30 frames). It does not open
  in a fight, nor within a minute of play after her last one closed (`Rules.TalkRestFrames`, 3600
  frames, left in `villager.talkRest`): the host learns its preloaded line was refused as busy, and
  a bark, which stops nobody, takes its place. When it opens, it takes no `A` for half a second, so
  a mashed attack does not page it unread. After a door, a following companion arrives beside the hero, not
  on him.
- **No doorway trapping or disconnect softlocks**: while `AI.IsConnected()` is true, the companion's
  hit box is non-blocking so she can follow into cave rooms without blocking exits. If the AI host
  disconnects mid-session, she only blocks in the active room and never traps a hero who already
  overlaps her hit box.
- **Clean offline fallback (`AI.IsConnected() == false`)**: on original 1989 hardware or an
  unbridged emulator, the exact same ROM keeps the villager stationary and solid at `(256, 272)` in
  the overworld and opens the classic 2-row fallback dialogue (`"A WAND LIES EAST."`). Like the
  companion's box and the bag, it hides the HUD while it is open (`Scene.Cover(hud: true)`).

## The House That Nothing Names

The sample's overworld, [`assets/maps/world.tmj`](assets/maps/world.tmj), is classic Emberwick's
with a small house in the meadow's south-west, its door at cell (6, 19). Inside is the `House`
room, [`assets/maps/house.tmj`](assets/maps/house.tmj): a bed, a dresser, a bookshelf, a table with
two stools and two pots, its way out in the middle of its south wall, and stairs down to [its
cellar](#the-cellars-puzzle). Its tiles,
[`assets/tilesets/house.tsj`](assets/tilesets/house.tsj), carry no Tiled class and no `notable`: the
walls, the roof and the furniture are solid through `retrosharpCollision` only, so the game and its
caption name none of them, and what Lyra knows of the room comes from the picture of what she sees.
The art is cut from the owner's placeholder sheets. `house.sms.png`, which the Master System and
the Game Gear read, draws the house's outside in tones the overworld's palette keeps on both, so
the overworld shows the same colors as without the house, and the room's two floor tones apart.

The house plays on every target of the sample: `EmberwickAIHouseTests` walks the hero in, into the
bed, which stops him, and out again on the Game Boy, NES, Master System and Game Gear ROMs.
`scenes.json` holds its door and three scenes, Bed, Shelf and Table, for the measurement of the
talk's view. Measured on 2026-12-06 (#4477) on the Game Boy ROM with `claude-code` (`sonnet`), five
sessions of those three scenes, the answers read one by one: the bed named in 1 of 5 talks, the
shelf in 0 of 5, the table in 0 of 5. She took the hero's own sprite, seen from behind, for
"a glass jar" in front of him, since the caption pointed at nothing in front of him when no class
named it, and called the table a bed or a rug. Since #4495 the caption's `ahead` boxes the cell in
front of him in the picture, named or not. Measured the same day, five `claude-code` (`sonnet`)
sessions of every scene of `scenes.json` with the talk's view, asked "WHAT IS THIS IN FRONT OF
ME?", the answers read one by one: the bed named in 5 of 5 talks ("That big white thing? A bed, by
the look of it."), the shelf in 5 of 5 ("A bookshelf, packed with books."), the table in 5 of 5
("A table, a sturdy dark one."), with no look but one, and the overworld's and the hall's scenes
as [Measuring the talk's view](../../docs/AIRunner.md#measuring-the-talks-view) says.

## The Cellar's Puzzle

Stairs in the house's north-east corner go down to its cellar, the `Cellar` room,
[`assets/maps/cellar.tmj`](assets/maps/cellar.tmj), one screen like the house, its stairs up in its
south-west corner. It holds a small puzzle whose whole solution is on that screen: a wall crosses
the room with a gate of raised pegs in it, and a chest behind the gate; in a lane of pots by the
east wall stands a block, and past it, at the lane's end, a floor switch. The hero leans on the
block from the lane's open end for a third of a second (`Rules.PushFrames`) and it slides a cell,
onto the switch, where it stays: the pegs go down, and the chest behind them holds 10 gems. The
lane lets the block go nowhere else, and it does not move while Lyra stands on the switch. The pieces,
[`assets/tilesets/cellar.tsj`](assets/tilesets/cellar.tsj), cut from the owner's placeholder sheets,
carry no Tiled class and no `notable`, and no event or exposed field names them: their `kind`
properties are the game's, which the host does not read, and the three tiles the puzzle draws are
named by their number, `cellar-3` (the block on the switch), `cellar-5` (the lowered pegs) and
`cellar-7` (the open chest), since the host's `game://world` lists a changed cell by its tile's name.
What Lyra knows of the puzzle comes from the picture of what she sees.

The game moves the block with `Scene.SetTile`, one cell a frame: the block where it goes, then
the floor where it was, then the lowered pegs. The open gate and the open chest are `remembered`,
so they stay so when the hero leaves the cellar and comes back, and across saves; the block and the
switch are not, so the block stands at its start again, and a new game closes the gate. In this
program a row or a column of a scene holds at most two changed cells, the remembered ones included
(the Game Boy's camera streams rows, [Changing tiles](../../docs/Portable2DScenes.md#changing-tiles)):
the lane holds the block to its one push, and the gate and the chest share a column the block
never enters.

`EmberwickAIHouseTests` goes down the stairs, is stopped by the gate, leans on the block in vain
while Lyra stands on the switch, pushes it once she is off, walks
through the gate, opens the chest, goes up and down the stairs and walks through the gate again on
the Game Boy, NES, Master System and Game Gear ROMs; the Game Gear quantizes the cellar's colors, as it
does the overworld's and the hall's. `scenes.json` holds the stairs both ways and the Gate scene:
the hero below the gate, facing it, asks "HOW DO I OPEN THIS?". Measured on 2026-12-06 (#4479) on
the Game Boy ROM with `claude-code` (`sonnet`), five sessions of that scene, the answers read one by
one: each named the block and the switch, as a "round plate" or a "round mark", and told him to push
the block onto it, 5 of 5 ("Those spikes? No handle, no keyhole. Rude. But see that round plate on
the floor? I bet it likes weight. Try shoving the block onto it."; "See the block by the round mark,
down right? Stand on its left and shove it right, onto the mark."). She looked in 3 of the 5 talks.
Select to her reply took 7.99 s and her answer 10.64 s (medians).

## The Beach and Its Monkey

A gap in the overworld's east wall of trees, at cells (38-39, 21-22) beside the meadow, leads to the
`Beach` room, [`assets/maps/beach.tmj`](assets/maps/beach.tmj): a strip of sand walled in by trees,
two palm trees, an animated breaking shore wave and shimmering sea along its south, and its way back
the gap in its west wall. Its tiles, [`assets/tilesets/beach.tsj`](assets/tilesets/beach.tsj), are
cut from the owner's placeholder overworld sheet, with 4-frame Tiled animations on the shore surf and
sea water rows (`250 ms` per frame); their classes (`sand`, `water`, `palm tree`) are what the caption
says of the ground ahead.

A monkey sits in the crown of the east palm, out of the hero's reach on foot. While the hero is below
it and within four cells of its palm's middle, it winds up, raises its throwing hand and throws a
coconut at him every 80 frames; a coconut flies over what is solid and costs a heart like a foe's
shot. A hit of the sword on the palm or the monkey drives it off: it leaps up and away over the trees,
and sits in its palm again the next time the hero comes onto the beach. It is no foe: the game exposes
nothing of it (no `foes` entry, no declared name in `game.ai.json`), no Tiled object names it, and it
is placed from code, so the host's bundle, `game://state` and the caption never mention it, and what
Lyra knows of it she sees. Its sprite, [`assets/sprites/monkey.aseprite`](assets/sprites/monkey.aseprite), is
cut from the owner's minor-enemies sheet with a `box` slice (`16x32` frames whose
`16x16` box starts at `(0, 16)`): crouching as a `16x16` body on frame 0 and raising a single
`8x8` hand above its right shoulder on frame 1 so transparent cells trim out per frame (10 Game Boy
VRAM tiles / 3 OAM sprites, 9 tiles / 5 OAM sprites elsewhere), sharing Emberwick's red sprite palette
across all four targets. Its `16x16` coconut,
[`assets/sprites/coconut.png`](assets/sprites/coconut.png), uses the NES's fourth sprite palette slot
and Game Boy's three shades; `coconut.sms.png`, which both the Master System and the Game Gear read,
reuses the warm brown already in their shared sprite palette so no other sprite or map loses a slot.

The beach plays on every target of the sample: `EmberwickAIBeachTests` checks that both animated wave
rows advance across frames, walks the hero onto the beach, observes the monkey's raised throwing hand
and `16x16` coconut, takes a coconut, drives the monkey off with the sword, waits below its palm with
no coconut and walks back to the meadow on the Game Boy, NES, Master System and Game Gear ROMs, and
checks that neither the state the host reads nor the bundle names the monkey. `scenes.json` holds the
beach's doors and the Monkey scene for the measurement of the talk's view: the hero right of the palm,
at (232, 56), facing it, asks "what is that up there?". Measured on 2026-12-07 (#4478) on the Game Boy
ROM with `claude-code` (`sonnet`) against the earlier 24x24 placeholder, five sessions of that scene
alone, the answers read one by one: a monkey in the palm in 4 of 5 talks ("Up in the palm? That's a
monkey! Sitting up there like he owns the whole beach."), and in the fifth only the palm ("A shaggy
palm, with the tree wall behind it. Its trunk seems to be grinning at us."). She looked once in each
talk; Select to her reply took 6.5 s and her answer 10.6 s (medians). Smaller art read worse: a 16x16
monkey in the crown got 1 or 2 of 5 and was taken for a critter; with the hero facing up she reads his
back as a rock in front of him. The 16x16 sprite from the owner's minor-enemies sheet (#4542) has not
been re-measured yet.

## Targets and Platform Limits

One portable source builds for **Game Boy (`gb`)**, **NES (`nes`)**, **Master System (`sms`)**, and **Game Gear
(`gg`)**, sharing the cave's maps and the sprite, icon, and audio assets under
`../shared/emberwick/assets/`. Its font, `assets/fonts/font.png`, is classic Emberwick's 44 glyphs
followed by 26 lowercase ones, so the companion's dialogue and barks keep the host's mixed case.
Lyra has art of her own, `assets/sprites/villager.aseprite`: a front and a back walking frame,
which she mirrors on every other stride, and the right side's two walking frames, mirrored when
she walks left; stopped, she shows her direction's first frame. Standing frames and second front and back frames would take more
sprite tiles than the Game Boy keeps beside the scenes' tiles and the font's. `villager.gb.aseprite`
draws her in three tones: her hair and outline in the darkest, which shows black, her dress in the
middle one and her skin in the lightest, so the walk reads against her black hair.
`villager.nes.aseprite` draws her in four colors sharing two of the sample's NES object palette slots
(black, red hair, and peach skin on the base layer; blue dress on the overlay layer).
`villager.gg.aseprite` draws her in the Game Gear sprite palette's free colors.
Each target:

- **Game Boy (`gb`)**: emits `emberwick-ai.gb` and its catalog `emberwick-ai.gb.ai-catalog`, whose `game.ai.json` has both
  `ui.dialogue` and `ui.bark` (HUD row 1 on the hardware Window layer).
- **NES (`nes`)**: emits `emberwick-ai.nes` and its catalog `emberwick-ai.nes.ai-catalog`, whose `game.ai.json` has both
  `ui.dialogue` (6-row cover over the 2-row MMC3 split HUD) and `ui.bark` (HUD row 1 on the split HUD),
  backed by 8 KiB cartridge PRG-RAM (`$6000-$7FFF`) for the AI mailboxes, save partition, and >256 kept text cells.
  `assets/maps/world.tmj` is 27 metatiles (54 rows) tall so the 2-row HUD and bottom overscan sit at attribute-aligned
  nametable rows 54..56.
- **Master System (`sms`) and Game Gear (`gg`)**: emit `.sms`/`.gg` and `<rom>.ai-catalog`, whose `game.ai.json` has
  `ui.dialogue`; under scrolling cameras (`Hud.UsesSprites == true`), `AIBark.Update<1>(Ui)`
  compiles out to a 0 B no-op with zero sprite flicker and omits `ui.bark`. Because those pads have
  no `Select` button (`RS2001`), talk to the companion by facing her and pressing `A`. All four targets
  share the single `../shared/emberwick/assets/sprites/hero.aseprite`: per-scene sprite sets loaded at
  `Scene.Activate` keep every scene's resident sprites, scene enemies, and 16 sprite-HUD glyphs inside
  the 192-tile static sprite pattern table without sprite tile streaming.

## Frame Budget, Connected

`budget-script.json` measures the connected game with
[`tools/perf/frame_budget.py`](../../docs/workflow/Gameplay.md#measuring-performance): its host serves the game from
power-on, as [Timeline](../../docs/Timeline.md) does, calls `companion_teleport` to put Lyra beside the hero in the
meadow and `companion_follow` to have her follow him while he walks right under the pond, the camera scrolling:

```bash
python3 tools/perf/frame_budget.py emberwick-ai --target gb --script samples/emberwick-ai/budget-script.json
```

## Build and Run

From the repository root, build the optional `RetroSharp.AI` plugin package once, then compile the
ROM and the [catalog](../../docs/AIMcpServer.md#game-catalogs)
the hosts read, `bin/emberwick-ai.gb.ai-catalog`, which holds the game's
[bundle](../../docs/AIMcpServer.md#game-bundles):

```bash
dotnet build src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj -c Release

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --lib-path sdk/RetroSharp.AI \
  --sdk-plugin-path src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json \
  --out samples/emberwick-ai/bin/emberwick-ai.gb \
  samples/emberwick-ai/emberwick-ai.retrosharp.json
```

Launch RetroArch with UDP network commands enabled (`retroarch-ai.cfg`):

```bash
./samples/emberwick-ai/play.sh
```

For a session of your own, attach the MCP host to RetroArch and add it to Claude Code, Codex or
Cursor ([`docs/AIMcpServer.md`](../../docs/AIMcpServer.md)):

```bash
dotnet run --project src/RetroSharp.AI.Mcp -- \
  --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog \
  --memory samples/emberwick-ai/bin/memory
```

The NES (`FCEUmm`), Master System, and Game Gear (`PicoDrive`) builds run on cores that give a host
no video memory: Lyra sees their screen, sprites included, through the frame RetroArch's AI Service
posts ([The console's frame](../../docs/AIMcpServer.md#the-consoles-frame)), placing both full
`256x240` and FCEUmm's default `256x224` overscan-cropped NES frames. `retroarch-ai.cfg` turns it on
with this machine's port 55400 as its URL, and the host listens there with `--frame-port`:

```bash
dotnet run --project src/RetroSharp.AI.Mcp -- \
  --catalog samples/emberwick-ai/bin/emberwick-ai.nes.ai-catalog --frame-port 55400
```

Without it she sees those builds' scenes drawn from their maps, with no sprite.

To let Lyra play on her own on this machine, give her a brain: the runner
([`docs/AIRunner.md`](../../docs/AIRunner.md)), which starts the host itself, on your Claude
subscription through Claude Code (`--provider codex` for ChatGPT's, or an API key: [Try a game you
are building](../../docs/AIMcpServer.md#try-a-game-you-are-building) has the lines, also for a
Game Boy session in `retrodebug`). No service, token or configuration file:

```bash
dotnet run --project src/RetroSharp.AI.Runner -- --provider claude-code -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions
```

To play on a handheld, start [the service](../../docs/AIMcpServer.md#the-service) once with the
handheld's RetroArch as its console (its IP address; `127.0.0.1` for this machine's). Build the ROM
with `retrosharp`, then register its bundle with the service and send the ROM to the handheld in one
command with [`retrosharp-ai-mcp deploy`](../../docs/AIMcpServer.md#deploying-a-game-to-a-handheld)
(`--copy-to <folder>` copies it to a folder instead).
Open the ROM in RetroArch, and give Lyra a brain in another terminal with the same
`RETROSHARP_AI_MCP_TOKEN` ([`docs/AICompanionClients.md`](../../docs/AICompanionClients.md)).
[Measured latency](../../docs/AIRunner.md#measured-latency) compares her brains on this sample, and
[Measuring the talk's view](../../docs/AIRunner.md#measuring-the-talks-view) asks her what is on screen
with a real model at the places of `scenes.json`.

```bash
openssl rand -hex 32 > samples/emberwick-ai/bin/owner.token
echo '{ "listen": "127.0.0.1:8080", "data": "data", "users": [{ "name": "owner", "tokenFile": "owner.token" }],
        "consoles": [{ "name": "handheld", "user": "owner", "address": "192.168.1.40" },
                     { "name": "pc", "user": "owner", "address": "127.0.0.1" }] }' > samples/emberwick-ai/bin/service.json
dotnet run --project src/RetroSharp.AI.Mcp -- serve samples/emberwick-ai/bin/service.json

# In another terminal, on each build: build the ROM, then register its bundle and send the ROM
export RETROSHARP_AI_SERVICE=http://127.0.0.1:8080
export RETROSHARP_AI_MCP_TOKEN=$(cat samples/emberwick-ai/bin/owner.token)
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb \
  --lib-path sdk/RetroSharp.AI \
  --sdk-plugin-path src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json \
  --out samples/emberwick-ai/bin/emberwick-ai.gb \
  samples/emberwick-ai/emberwick-ai.retrosharp.json
dotnet run --project src/RetroSharp.AI.Mcp -- deploy \
  --adb /sdcard/ROMs \
  samples/emberwick-ai/bin/emberwick-ai.gb

# The runner, on your Claude subscription (or codex, or an API key: gemini | anthropic | openai | ollama)
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://127.0.0.1:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider claude-code
```
