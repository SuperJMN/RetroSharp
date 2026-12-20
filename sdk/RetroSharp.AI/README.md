# RetroSharp.AI

Optional zero-hidden-cost AI SDK library (`sdk/RetroSharp.AI`) and compiler
plugin (`src/RetroSharp.Sdk.Plugins.AI`) for Game Boy, NES, Master System, and
Game Gear.

## API

- `AI.Expose<T>(string name, T storage)` — compile-time declaration exposing
  static aggregate storage (`struct`, `class`, `ActorSlots<T, N>`, fixed
  `union`, or a non-indexed aggregate field path rooted at a static field) as a
  read-only resource in the game's manifest, `game.ai.json` in the
  [game bundle](../../docs/AIMcpServer.md#game-bundles) the build writes beside the ROM, with zero runtime code and
  zero extra RAM. All nested scalars (`u8`, `i8`, `u16`, `i16`, `bool`),
  `enum`s, structs, fixed arrays, and fixed union cases inside the aggregate
  are walked recursively; bare top-level scalar/enum variables are exposed by
  wrapping them in a `struct` or `class`.
  Exposing actors also tells the host where they stand, with nothing more to
  write: for each class or struct in the storage that implements Portable2D's
  `IActor` (through another interface too, and each case of a union), the
  manifest's `placed` lists the fields its `X()`, `Y()` and `IsActive()`
  return, and the caption of `look` names each live one (`Turret`, the type's
  name) at the place the game draws it (docs/AIMcpServer.md). An actor is
  placed when each of the three methods is one `return` of a field of its own:
  a `u8`, `i8` or `i16` for `X()` and `Y()` (`=> x`, `=> body.x`), a `bool`
  for `IsActive()` (`=> live`). One that computes a value
  (`=> kind != ShotKind.None`) is still exposed, is not placed, and the build
  warns at its `AI.Expose`, naming the type and the method. The fields of an
  actor are not searched for more actors, and the positions are read as the
  room's the game shows: keep in exposed storage the actors of the room in
  play, as a pool cleared on each room change does.
- `AI.ExposePlayer(x, y, room)` and `AI.ExposeCompanion(x, y, room)` —
  compile-time declarations of where the player and the companion are: static
  fields (`u8`, `i8` or `i16` for `x` and `y`, and for `room` the `SceneAsset`
  the actor is in), pinned and listed in `game.ai.json`'s
  `perception` section with zero runtime code and zero extra RAM. Each is
  declared once, and `AI.ExposeCompanion` needs `AI.ExposePlayer`. The host
  samples them to notice how the player moves around the companion (standing
  still, pacing, circling, fleeing, chasing, facing her, turning away) and wakes
  `game_wait_event` with those observations (docs/AIMcpServer.md). Each
  `assets.scenes` entry carries the `value` a `SceneAsset` field holds when it
  names that scene, so the host knows the Tiled map of the player's room and
  attaches to an observation the terrain near the player: the Tiled classes
  (`type`) the map's tilesets give its tiles, such as `water` or `tree`. A
  tile its tileset marks with the bool Tiled property `notable`, such as a
  cave mouth or a signpost, is a thing the player comes upon: the host wakes
  `game_wait_event` with `player_finds`, naming its class, the first time in
  a game he comes within that terrain's reach of it. The build ignores the
  property; the host reads it from the bundle's tilesets, and a value that is
  not a bool is an error of the tileset. With no property at all, the host
  also wakes it with `player_sees_new`, a new sight, the first time in a game
  map tiles that were never that near him come within that reach. With the player declared, the host
  also offers the `look` tool: a picture of the player's screen, where the
  console gives its video memory or its frame, or else of his scene drawn from its map and
  the target's art, which the bundle carries, and of the companion's room
  around her when she is off the screen, with a caption of where the player
  and the companion stand in it and the terrain it shows, and a player's talk
  wakes the companion with that picture around the player as the talk opened
  (docs/AIMcpServer.md).
- `AI.ExposePlayerFacing(facing, width, height)` — compile-time declaration,
  beside `AI.ExposePlayer`, which it needs, of which way the player faces: a
  static field of the game's own enum, whose members `Up`, `Down`, `Left` and
  `Right` name the directions (another member, such as a `None`, faces no
  way), and the player's body's size in pixels, constants (the position is
  its top-left corner). Declared once, with zero runtime code and zero extra
  RAM; the build fails on an enum that lacks a direction or a size that is not
  a constant 1..255. The host then takes the player's facing from it instead
  of his last step, so turning in place is seen, and an observation carries
  `ahead`, the terrain of the map cell in front of his body's centre, apart
  from `terrain`, the rest of what lies around that centre. A game whose hero
  faces no way leaves it out and keeps the last-step heading.
- `interface IAIActor` — marker interface for stateless actor types whose
  `void` methods accept `ref Context` plus scalar/enum parameters (up to 16
  packed bytes per action, little-endian).
- `AI.Poll(ref context, busy: false)` — advances `tick`, publishes whether the
  game is not in play (`busy || Scene.IsCovered()`) in `AIMailbox.busy`,
  maintains the 180-frame host heartbeat watchdog (`AI.IsConnected()`), and
  dispatches one pending command when connected (reporting `RejectedBusy` when
  not in play; the host holds commands, answers barks `held`, and pauses
  perception while `AIMailbox.busy` is set, resending held commands once it
  clears). `Scene.IsCovered()` is included automatically; pass `busy: true`
  only for non-play states that do not use `Scene.Cover`.
- `AI.Emit(eventId, arg0 = 0, arg1 = 0)` — appends events to an 8-entry SPSC
  ring buffer with a monotonic `eventHead` write counter (no host-written
  tail). `game.ai.json` names each event id by the members of the
  game's event enum: the one enum, whatever its name (`enum AIEvent` in
  `samples/emberwick-ai`), whose values reach `eventId`, directly or through a
  helper's parameter; values of a second enum are an error, and a plain number
  is emitted without a name.
- `AI.EmitNewGame(eventId, arg0 = 0, arg1 = 0)` — emits an event that starts a
  new playthrough, at the cost of an `AI.Emit` call. `game.ai.json`
  lists the ids that reach it in `newGameEvents`, and the host archives
  episodic memory and clears the runner's conversation when one arrives,
  whatever the event's name. A new game emitted before the host attaches or
  resyncs, such as at power on with no save, still counts: on a connect or a
  resync the host reports the new games the event ring holds since power on.
  A state of the same playthrough reloaded, or a host attached again with
  the same memory, keeps the memory: the host marks the playthrough in the
  mailbox (`hostGame`, `hostGameEvent`) with the memory's game and the last
  event it recorded, a savestate keeps that mark and a reset clears it, and
  a connect or a resync that finds the game being played reports only the
  new games after that event. A state saved before any host marked the
  playthrough, or in the frames between a new game and the host's next
  poll, archives the memory when it is loaded, and so can a state loaded
  while the host writes its mark. The id must be known when the game
  compiles (a member of the event enum, directly or through a helper's
  parameter), and an id it emits must not also reach a plain `AI.Emit`;
  both are errors.
- `AI.Describe(role, prompt)` & `AI.DescribeFile(role, path)` — compile-time
  prompt metadata attached to `game.ai.json`. `DescribeFile`'s
  file, by its path from the project's directory, must exist: the build copies
  it into the game's bundle, `<rom-file-name>.ai-catalog`
  ([Game bundles](../../docs/AIMcpServer.md#game-bundles)).
- `AIDialogue` — optional paginated 6-row dialogue box, menu of phrases and
  on-screen keyboard built on `Scene.Cover` and `Text.Print` with six shared
  `u8[Cols]` rows (18 columns on Game Boy and Game Gear, 29 on Master System,
  30 on NES; 187 B total RAM on GB/GG, 286 B on SMS, 295 B on NES;
  single-writer-per-byte SPSC mailbox correlating replies via
  `respSeq == reqSeq`, host-assisted `ViewSwap` paging, `Scene.IsCovered()`
  guard, disconnect-safe `B` cancel, monotonic proactive-payload superseding,
  and `AIDialogueEvent` return values for optional `Sfx.Play`). Dead-stripped
  to 0 B when unused. The box takes the HUD's rows: it is 6 rows on every
  target, the bottom `Hud.Rows` of them the HUD's (`Scene.Cover(rows: 6 -
  Hud.Rows, hud: true)`), so the host pages every reply at 6 rows; the HUD
  shows again when the box closes, with what `Hud.Print` (an `AIBark` included)
  last wrote on it meanwhile. Every row of
  the box is text, with no footer: while `A`
  leads to another page or to the choice menu, a `>` blinks in the box's last
  cell. Pages only go forward: `A` shows the next page, then the menu; `B`
  closes the dialogue at any page, in the menu and while waiting. A reply that
  suggests phrases ends in the menu; on the last page of one that suggests none,
  `A` closes the box, and a talk the host answers with no text opens straight
  on the menu, so talking again reaches `ESCRIBIR...`. The menu holds
  the host's 0..3 suggested phrases, each of up to `AIDialogue.OptionChars`
  (`Cols * 2`: 36 on GB/GG, 58 on SMS, 60 on NES) characters, and, always last,
  `ESCRIBIR...`. A row shows `AIDialogue.OptionCols` (`Cols - 1`: 17 on GB/GG,
  28 on SMS, 29 on NES) characters of a phrase and, in the box's right
  margin, a `>` while it goes on; only the phrase under the cursor scrolls, one
  character every 8 frames, after 8 frames a character of its first window on
  its start (`OptionCols * 8`: 136 on GB/GG, 224 on SMS, 232 on NES), so the
  window is read at the pace of the characters that scroll in after it, and
  with 60 frames on its end before its start shows again, and a phrase the
  cursor leaves shows its start again. The host stages phrase *i* in
  mailbox row *i* and the rest of it in row *i* + 3. `ESCRIBIR...` turns the
  box into a keyboard over the whole screen
  (two text rows of `Cols` characters, a grid of `A-Z . , ! ? '` and space —
  compact on 18-column screens and spaced and centred on wide 256-pixel
  screens — and under it a row with one key, `ENVIAR`): the D-pad moves, wrapping, `A` types,
  `B` deletes the last character or, with no text, closes the dialogue, and `A`
  on `ENVIAR` sends, as `Start` does from any key. A picked phrase or the typed text
  reaches the host as a `Said` request, the words in the ROM-written rows
  `said0` and `said1`, their length in `reqArg` and the picked phrase in `saidOption` (0..2, or 255 for typed text), so the host can show the answer it holds for that phrase. `AIDialogue.IsTyping()` is true while the keyboard
  covers the screen: the game skips its world draws then, as for a pause page. The box is covered when it opens and uncovered when it
  closes; between, each view prints over the one before, so it never shows
  blank: a page turn keeps the old page until the host's next page or menu
  replaces it, and `THINKING...` shows only while an AI reply is awaited.
  `AIDialogue.OpenProactive(font, busy: false)` opens the payload the host
  preloaded, the box that opens on its own: it takes no `A` for its first
  `AIDialogue.QuietFrames` (30) frames, so presses meant for the game, such as
  a mashed attack, do not page it unread. With `busy` true, as with a cover
  already shown, it refuses the payload and reports `RejectedBusy` to the host,
  so a game keeps the box shut while, say, the hero fights.
- `AIBark.Update<const HudRow>(FontAsset font)` — optional non-blocking 60 FPS
  HUD bark row (`HudRow` 1..255) over `Hud.Print` spanning `AIBark.Cols`
  visible columns (18 on GB/GG, 29 on SMS, 30 on NES) with a `4 + MaxChars`-byte
  SPSC mailbox (`AIBark.MaxChars` = 60, 64 B mailbox + `3 + Cols` ROM-owned
  bytes: 85 B total RAM on GB/GG, 96 B on SMS, 97 B on NES;
  `barkDuration` split from ROM-owned status `barkFrames`). Lines up to
  `AIBark.Cols` display statically for `barkDuration` frames and auto-clear when
  `barkFrames` hits 0; longer lines up to `AIBark.MaxChars` scroll horizontally
  with the same marquee cadence as `AIDialogue`'s focused menu option (8 frames
  a character of the first window at the start, `Cols * 8`: 144 on GB/GG, 232
  on SMS, 240 on NES, then 1 character every 8 frames, 60 frames at the end, then clear,
  keeping `barkFrames` non-zero until cleared; `barkDuration == 0` clears
  immediately). While `AIMailbox.busy` is set (`AI.Poll`'s `busy || Scene.IsCovered()`),
  the row waits: it takes no new bark and pauses a showing or scrolling one
  without losing its place, its countdown and its scroll included, so an
  `AIDialogue` box or any other cover over it leaves it the time it had and it
  finishes cleanly once the game is free,
  and the host reads the same `AIMailbox.busy` byte to answer a bark sent
  meanwhile as held. Call `AIBark.Update` after `AI.Poll` in the frame loop so
  it observes the current frame's `AIMailbox.busy`. Compiled out as a no-op with 0 B RAM and zero sprite
  flicker when `Hud.UsesSprites` is `true` (Master System / Game Gear scrolling
  cameras).
- `game.ai.json` gives the target's screen as `viewport` (`width`, `height`,
  in pixels, a HUD's rows included), and each `assets.scenes` entry carries
  `tiles`, as the build's importer read its map: the tile `layer` the scene
  is drawn from, the map row the scene's rows count from (`firstRow`) and the
  global id of each `named` tile. A host that gets no picture from the
  console draws the scene from that layer, a window of the
  screen's size around the hero. On the Game Boy, the Master System and the
  Game Gear, `screen` says where the screen stands in the scene (the camera,
  and when a dialogue box covers rows of it), as the target's build publishes
  it: what a host needs to rebuild the screen from video memory, or to place
  the frame the console gives.
- When `AIDialogue` and/or active `AIBark` are used, `game.ai.json`
  automatically includes `ui.dialogue` and/or `ui.bark` with resolved RAM
  addresses, dimensions, protocol codes, and the linked `FontAsset` charset.
- When the game calls `Scene.SetTile`, `game.ai.json` includes
  `world.tileChanges`: the storage tree of the active scene's tile changes,
  a struct of `count` (the changes in use), `changes` (entries of the changed
  cell's `column` and `row` in the scene and its `tile`, whose enum labels are
  the tiles' Tiled names), on every target, at no ROM or RAM cost: the SDK
  keeps that list anyway. The host lays the changes over the `tiles` layer
  of the active scene's map, so
  `game://world` and the terrain of its observations show the room as it is
  now (a cut bush, an opened chest), and every other room as Tiled drew it.
- When the game calls `Scene.Collect` in scenes that hold collectibles,
  `game.ai.json` includes `world.collectibles`, at no ROM or RAM
  cost: a struct of one field per collectible of each scene, each its `scene`
  (left out in a game that activates no scenes), `column`, `row`, `kind` and
  `collected` (constants; `collected` is labelled by the Tiled name of the
  tile a taken one shows), `taken`, the byte that holds its bit, and `mask`,
  that bit. The bits are the active scene's: the host shows each taken coin or
  gem of the active room as its `collected` tile, before the change list's
  changes.
- When the game activates scenes and keeps any of this world state,
  `world.activeScene` is the active scene's byte, whose enum labels are the
  scenes' names, from which the host knows which room the change list and the
  collectible bits belong to. A game with several scenes that activates none
  has no `activeScene`, and the host shows them on no scene.
- When the game's scenes remember cells (a tile the tileset marks
  `remembered`, which `Scene.SetTile` changes or `Scene.Collect` takes),
  `game.ai.json` includes `world.memory`, the scenes' memory, on
  every target, at no ROM or RAM cost: a struct of one field per byte of the
  memory, named by its index, each a `scene`, a `column` and a `row` of the
  scene (constants, `kind: "constant"` with a `value`, the scene's labelled by
  its name) and its `tile`, the byte, whose enum labels name the tile each
  value shows: a tile `Scene.SetTile` drew, or the tile a taken collectible is
  collected into. A value with no label (none yet, or one `Scene.Forget`
  marked) shows the cell as Tiled drew it. The memory holds what each scene
  showed when the game last left it, so the host shows every scene but the
  active one from it: `game://world` shows an opened chest of the overworld
  while the hero is in the cave.
