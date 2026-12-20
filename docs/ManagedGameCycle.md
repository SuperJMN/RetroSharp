# Managed game cycle contract

Portable2D owns the optional `Game.Run(ref game)` lifecycle, SDK source
(`sdk/RetroSharp.Portable2D/src/game.rcs`): `static void Run<T>(ref T game)
where T : IGame`. The game is a value of any type that implements the SDK's
`IGame`, a class, a struct or a union of game states, held in a local, a field
or a static field (`Game.Run(ref holder.game)`), and named through an alias or
an explicit `<T>` as well: `void Start()`, `void Update()` and
`void Draw()` are all required; an empty body is valid. The language checks the
conformance and the `ref`. `Start` initializes that same storage once.
`Game.Run` is an unconditional, non-returning execution point: the program calls
it once, as a statement of `Main` (a plain block counts), not under an `if`, a
loop or a `switch` and not from another function; the build reports each other
call at that call. A Tiled pool's reset and `Camera.Follow` reach the game's
fields, so they need a class or struct game, not a union. A type of the game
named `Game` hides the SDK's class, as in C#: write
`RetroSharp.Portable2D.Game.Run` then. Importing Portable2D or implementing
`IGame` does not activate this policy.
Only the `Game.Run` route adds the portable palette preset: background slot 0
uses logical tones `(0,1,2,3)`, and Game Boy sprite slot 0 uses `(0,0,1,3)`.
On NES, sprite slot 0 remains available for colors derived from the PNG; an explicit
`Palette.Background` or `Palette.Sprite` declaration for that slot wins. In
every program, a second explicit declaration of one slot, a top-level declaration
or a setup call, is diagnosed at it. Its PNG sprite preset supports at most
three opaque colors on Game Boy and six on NES, where colors beyond the first
three use optional overlay sprites and a second palette slot by default. An
explicit one-slot NES asset retains its existing color-compaction behavior. A
larger palette is reported with the asset path and target before ROM emission. Existing manual
importers and their resource limits retain their separate behavior.

The reproducible consumers are in
[`validation/fixtures/portable2d-managed-game-v1`](../validation/fixtures/portable2d-managed-game-v1/README.md).
Managed game fields may contain fixed scalar or aggregate arrays. Their
capacity, indexing and `countof(game.field)` use the same fixed storage on both
targets. A callback may pass a writable aggregate field or array element by
`ref` to a helper without copying the game state. An `ActorSlots<T, N>` field
holds a pool of the game's own actors, which `Update` steps and `Draw` draws.
These forms use static storage and direct calls, with no heap or dynamic
dispatch.

The screen and world programs are the literal SDK UX source contracts. The
world program registers follow in `Start`, reads nested fixed player state from
both callbacks, queries word-coordinate tile collision and draws one world
sprite plus a stationary screen HUD marker. The production form lives in
[`samples/managed-world`](../samples/managed-world/README.md).

`Sprite.DrawWorld(asset, x, y, frame[, flipX[, paletteSlot]])` takes signed
world pixels and projects against the camera position actually published to
the display. `Sprite.Draw` remains screen-relative. The explicit
`Scene.AabbTiles(x, y, width, height, flags)` query takes a world-pixel box and
returns overlap; `Scene.AabbHitTop(...)` returns a signed world-pixel tile top
or `-1` for no contact. Both keep X/Y as full words, including values past 255
and negative offscreen positions. The current GB/NES collision lookup accepts
every scene the program can activate up to 256 tiles per axis for these new
queries; a larger scene is diagnosed before ROM emission, by its SceneAsset name
when the program activates scenes, rather than truncating coordinates. The 64×40 example's
solid wall stops a 16×16 player at X=336 and Y=272. Diagonal input uses the
same candidate box, so either axis moves only when the whole candidate fits.
`Camera.SetPosition` takes precedence over follow until `Camera.ResumeFollow`
reactivates the registered target. Existing manual camera/collision APIs retain
their contracts.

## Execution and presentation

| Stage | SDK and game work |
| --- | --- |
| Bootstrap | Start the screen and reachable audio services, then invoke `Start` once. Optional follow registration initializes the existing camera and settles its initial position. No input snapshot or `Update` runs during that settling. |
| Logical iteration | Advance the existing video/camera boundary; invoke `Draw` with the prepared state; service reachable audio once; capture input once; invoke `Update` to prepare the next state. |
| Additional physical frame | A target's existing publication/streaming scheduler or initial follow settling may require another physical boundary. Audio continues at additional managed follow boundaries; target-owned streaming retains its existing audio wait protocol. This does not invoke extra game callbacks or capture another input snapshot. |
| Following iteration | Draw the state prepared by the preceding `Update`, then capture a new snapshot and update again. There is no unbounded catch-up loop. |

`Draw` submits sprite and other SDK drawing work. Hardware publication still
belongs to the target's existing frame protocol: submitting a sprite and seeing
it on the display are separate events. The first submitted image uses the state
initialized by `Start`; it never uses an uninitialized game or an early update.
Repeated input queries during a callback observe the same snapshot. Queries do
not consume press/release edges, and hold duration advances on snapshots rather
than on physical waits. A button held during startup becomes pressed on the
first snapshot that sees it. Input arriving after a snapshot is seen by the next
one, and the resulting state must then be drawn and published.

The screen canary's SameBoy observation sees the first changed OAM state after
three frame samples and the first changed captured image after four; release
stabilizes after that presentation pipeline drains. This is an observed latency
for this canary and observer, not a universal exact-frame acceptance gate or a
promise of same-frame input response.

The NES screen/manual comparison exposed a periodic physical hold with the old
PPUSTATUS polling boundary. Reusing the existing NMI signal for non-packed
frame loops removes it: AprNes observes continuous unit movement after initial
presentation latency in both forms. The deterministic CPU did not reproduce
that race; its tests remain safety/regression evidence, not a reason to dismiss
the physical report. The target-owned correction is described in
[`NesTarget.md`](NesTarget.md).

No callback must be pure. Draw-side capture and drawing effects stay before the
corresponding input snapshot and `Update`. The source expansion does not move
these effects across the boundary or synthesize new lifetime scopes.

The normal screen scene should complete one useful iteration per display frame
within the target's available CPU budget. User work and streaming can exceed
that budget; the contract does not promise 60 logical ticks under arbitrary
load. The whole physical-frame ceilings are 29,780 CPU cycles on NES NTSC and
70,224 T-cycles on DMG; target frame plans reserve mandatory/video-safe work
within those ceilings, so they are not available in full to user callbacks.
The screen regression requires at least 38 useful steps during 40 sustained
physical frames, allowing observation-boundary latency rather than catch-up.
Physical work remains bounded by existing target policies, with no extra
input polling or simulation catch-up. CPU tests use upper-bound budgets and
check resets and unsafe writes independently of visual cadence.

## Ownership and manual control

In managed mode Portable2D exclusively advances video, input and future managed
services. Direct or transitively reachable authored calls to `Video.Init`,
`Video.WaitVBlank`, `Video.Present`, `Input.Poll`, `Audio.Init`, `Audio.Update`,
`Camera.Apply` and `Scene.AdvanceActivation` are rejected before ROM emission.
The check follows resolved calls after library composition, including nested
receivers, static interfaces and expression helpers, and into library code the
author calls, through the services it calls: a library function that waits for
a frame is rejected at the author's call of it. Only the frames Game.Run's loop
runs, and those `Camera.Follow`'s registration waits to settle the camera, are
the library's own. Uncalled methods with the same name remain irrelevant. Diagnostics identify the original source file or
unit, line and user call path. Game.Run's services are extension points of
the Portable2D library (`[extension]`), whose defaults the managed-game policy
replaces with the ordinary intrinsics a program needs; only the library's own
files call them, and a call of one from the author's source or another library,
by any spelling, is RS1900 at the call. A function of their name declared there
is that source's own. Registering follow in `Start` does not exempt other
statements in that callback. Manual camera
position, stop and resume remain decisions of the game. In a followed managed
game they operate on the same fixed state used by the frame boundary.

Audio initialization and service are selected from reachable Play/Stop operations,
including imported helpers. Mere imports, asset declarations and unreachable
helpers do not enable periodic service. Initialization precedes `Start`; normal
service is after `Draw` and before the input snapshot. Follow's bootstrap and
extra settling waits service audio after their physical boundary, without extra
Draw/Update/input calls. Game Boy's packed wait protocol retains its native
already-ticked guard, including target-internal waits. Two explicit `Sfx.Play`
calls remain two replacement commands; edge queries never consume a press.
Stopping/restarting music leaves video, input and game state intact. A Play in
`Start` before `Camera.Follow` continues during initial settling.

The literal audio fixture lives under `validation/fixtures/portable2d-managed-game-v1/audio`,
and `samples/managed-audio` is its production form. A plays the short effect, B
stops it, Start stops music, Select restarts music. The original four-note pulse
melody and effect supply supported `.gb.vgz` and `.nes.vgz` variants. SFX retains
the existing target channel ownership/restoration policy; this adds no mixer or
new channel guarantee. `world/audio.rcs` combines collision, scrolling, HUD and
these controls, with music started before follow registration.

## Managed scene changes

In `Start` or `Update`, or in anything they call (a Tiled trigger handler, an
actor's method, a helper function), call `Scene.Activate(Room)` with a declared
`SceneAsset`, or a `SceneAsset` field, local or parameter, to request a change.
The call only records the request, with or without automatic camera follow.
`Game.Run` advances loading at bounded frame boundaries; the game does not call `Scene.AdvanceActivation` or add a loading loop. The
complete [A → B → A example](../validation/fixtures/portable2d-managed-game-v1/transitions/main.rcs)
and its [audio variant](../validation/fixtures/portable2d-managed-game-v1/transitions/audio.rcs)
run on both targets. `Scene.IsActivating()` reports pending work, while
`Scene.IsActive(Room)` describes the last committed scene. The old scene stays
active until the new one commits atomically; a new request replaces pending
work, including a request for the already active scene.

During loading, `Draw` and `Update` are suspended. The SDK continues frame
boundaries, bounded scene work, reachable audio service and one input snapshot
per frame. Input edges observed while callbacks are suspended are not queued
for replay: the game receives a fresh snapshot when callbacks resume. With
automatic follow, the frame tick at the top of the loop sees the pending
request before the loop loads the scene, wherever the request was made; after
the commit it resets the camera bounds to the new scene and centres the camera
on the follow target, at most two pixels per frame on each axis, before it
resumes callbacks against that scene. A callback that requests activation must return
or guard later scene-dependent drawing, collision and camera operations with
`!Scene.IsActivating()`; the bound call policy checks direct and helper paths.

A game that implements `ISceneLoaded` (`class MyGame : IGame, ISceneLoaded`,
or through an interface of its own that composes it) is told once each
`Scene.Activate` completes, the one `Start` makes included: `Game.Run` calls
its `void OnSceneLoaded()` after it empties the pools Tiled fills and before
the new scene's first picture. That is where the game places what the scene
starts with (the player at the door he came through, the enemies of the
scene); `Scene.IsActive(Room)` tells which scene it is. With automatic
follow it runs at the commit, before the camera settles, so the camera starts
on the target where `OnSceneLoaded` put it, and the display is still off then:
leave drawing to `Draw`. The followed camera is not over the new scene yet
there: place things by the scene's or the target's coordinates, not by
`Camera.X()` or `Camera.Y()`. A scene requested in `OnSceneLoaded` loads before any
`Draw`. The scene a game with one scene boots in is no activation, so its setup
stays in `Start`. A game that does not implement it gets no call and no code.

The manual `BeginActivate`/`AdvanceActivation` protocol remains available to
games that own their frame loop.

For complete manual control, retain the game and replace only `Main` with:

```csharp
void Main()
{
    MyGame game;
    Video.Init();
    game.Start();
    while (true)
    {
        Video.WaitVBlank();
        game.Draw();
        Input.Poll();
        game.Update();
    }
}
```

That form remains a tested screen consumer. Advanced manual camera/audio code
keeps the documented explicit protocols; this cut does not change those APIs.

## Static implementation decision

`Game.Run<T>(ref T) where T : IGame` is SDK source (`game.rcs`). Its loop calls
services, `[extension]` points that Portable2D's game analyzer implements in
generated documents for what the program uses, the camera follow among them
(#2617, #2629). The game type keeps an ordinary static interface conformance
proof.
Callbacks and follow helpers become direct calls and fixed scalar leaf storage;
there is no runtime interface dispatch, heap, hidden object identity or new
scheduler. The lifetime analyzer sees the ordinary final program.

Two independently reproducible general prerequisites were exposed by the scene
canary: calls through an aggregate field inside a receiver must qualify that
field with the current receiver while respecting local shadowing, and target
local declarations must allocate scalar leaves of nested fixed aggregates.
These are language/target storage rules with tests independent of `Game`.
Portable2D is not recognized by the parser. Ordinary nested locals use existing
full field-path storage identity; nested explicit-layout aggregates and nested
aggregate arrays are not added by this cut.
