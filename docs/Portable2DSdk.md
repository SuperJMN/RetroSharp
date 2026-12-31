# Portable 2D SDK Reference

[Getting started](GettingStarted.md) ·
[Language reference](LanguageReference.md) · [Examples](GuideExamples.md)

This is the current public contract for game-facing concepts shared by the Game
Boy, NES, Master System, Game Gear and Mega Drive targets. Portability is
capability-based: a call is accepted only when the selected target can support
its mode, budget, and asset shape. Mega Drive is the newest target and lacks a
few of the calls below: [What Mega Drive does not support](Portable2DLimits.md#what-mega-drive-does-not-support)
lists them.

A game keeps its enemies, shots and effects in `ActorSlots` pools of its own
types ([Game-owned actors](Portable2DActors.md#game-owned-actors-actorslots)).

## Topics

This page holds what every game needs. Each topic has a page of its own:

- [Scenes and tiles](Portable2DScenes.md): loading a scene, drawing static tiles, asking what a pixel or a box
  touches, collecting and changing tiles, and scenes that repeat.
- [Camera, palettes and background color](Portable2DCamera.md): moving the camera, following a player, and the
  colors of the background.
- [Sprites, animation and effects](Portable2DSprites.md): declaring and drawing sprites, animating them, and
  the effects of a sprite or of the whole screen.
- [Actors, shots and Tiled objects](Portable2DActors.md): pools of enemies, shots and effects, spawning them
  from Tiled, contact between them, triggers such as doors and signs, and the optional kinematic library.
- [Text, HUD and covering the scene](Portable2DText.md): printing text, numbers and icons, the HUD, pause
  pages and dialogue boxes.
- [Input, audio, random numbers and saved progress](Portable2DInput.md): reading the pad, playing music and
  sound effects, random numbers, and progress kept in the cartridge.
- [Limits per target](Portable2DLimits.md): what each console supports, its limits, and what makes a build
  fail.

## Operation index

| Area | Common operations |
| --- | --- |
| [Frame and input](Portable2DInput.md#frame-and-input) | `Video.Init`, `Video.WaitVBlank`, `Input.Poll`, `Input.IsDown`, `Input.WasPressed`, `Input.WasReleased`, `Input.HoldTicks` |
| [Static tile setup](Portable2DScenes.md#static-tile-setup) | `Tilemap.Set`, `Tilemap.Fill`, `Tilemap.SetScroll`, `Video.Present` |
| [Audio](Portable2DInput.md#audio) | `Audio.Init`, `Audio.Update`, `Music.Asset`, `Music.Play`, `Music.Stop`, `Sfx.Asset`, `Sfx.Play`, `Sfx.Stop` |
| [Scenes and collision](Portable2DScenes.md#scene-data-and-collision) | `Scene.Load`, `Scene.RepeatVertically`, `Scene.RepeatHorizontally`, `Scene.Activate`, `ISceneLoaded.OnSceneLoaded`, `Scene.IsActivating`, `Scene.IsActive`, `Scene.Cover`, `Scene.Uncover`, `Scene.IsCovered`, `Scene.Width`, `Scene.Height`, `Scene.BeginActivate`, `Scene.AdvanceActivation`, `Scene.TileFlagsAt`, `Scene.TileKindAt`, `Scene.TouchTiles`, `Scene.Collect`, `Scene.SetTile`, `Scene.Forget`, `Scene.AabbTiles`, `Scene.AabbHitTop`, `Camera.AabbOverlaps`, `Camera.AabbHitTop` |
| [Camera](Portable2DCamera.md#palettes-and-camera) | `Camera.Follow`, `Camera.SetLookahead`, `Camera.SetFollowProfile`, `Camera.SetFollowWindow`, `Camera.SetFollowWindowX`, `Camera.SetFollowWindowY`, `Camera.SetFollowBottomLock`, `Camera.ScreenX`, `Camera.ScreenY`, `Camera.SetPosition`, `Camera.SetX`, `Camera.SetY`, `Camera.Apply`, `Camera.X`, `Camera.Y` |
| [Sprites and animation](Portable2DSprites.md#logical-sprites-and-animation) | `Sprite.Asset`, `Sprite.Width`, `Sprite.Draw`, `Sprite.DrawTransformed`, `Sprite.Point`, `Animation.Clip`, `Animation.Frame`, `Animation.Over`, `Sprite.Variant`, `Animation.Pose`, `Animation.Advance` |
| [Actors, shots and effects](Portable2DActors.md#game-owned-actors-actorslots) | game-owned `ActorSlots` with `pool.FreeSlot`, `pool.InWindow`, `pool.Retire`, `pool.Draw`, `pool.SpawnLayer`/`pool.SpawnWindow` from Tiled, `pool.Defeat`, `Contact.SlotTouchesBox`, `Contact.SlotsTouch`, `Contact.BoxesOverlap` |
| [Tiled triggers](Portable2DActors.md#triggers-from-tiled) | game-defined `ITrigger` types with `OnEnter`, `OnExit` and `OnInteract`, run by `Triggers.Update` |
| [HUD](Portable2DText.md#hud) | `Hud.Print`; see [HUD](Portable2DText.md#hud) |
| [Text, numbers, icons and background color](Portable2DText.md#text-and-numbers-on-screen) | `Font.Asset`, `Icon.Asset`, `Text.Print`; see [Text and numbers on screen](Portable2DText.md#text-and-numbers-on-screen) and [Background color](Portable2DCamera.md#background-color) |
| [Screen effects](Portable2DSprites.md#screen-effects) | `Screen.Play` with an `Effect` (`FadeOut`, `FadeIn`, `Flash`, `None`), `Screen.IsPlaying` |
| [Sprite effects](Portable2DSprites.md#sprite-effects) | `Effect.Blink`, `Flash` and `Glow` in the `effect` argument of `Sprite.Draw`, `DrawWorld` and `DrawTransformed` |
| [Random numbers](Portable2DInput.md#random-numbers) | `Random`, `rng.Seed`, `rng.Mix`, `rng.Advance`, `rng.NextByte`, `rng.NextWord`, `rng.Next` |
| [Saved progress](Portable2DInput.md#saved-progress) | `Save.Load`, `Save.Store`, `Save.Erase`; see [Saved progress](Portable2DInput.md#saved-progress) |

## First frame loop

A game normally implements `IGame` and calls `Game.Run(ref game)` from `Main`,
as the templates do: the SDK then owns the loop below
([Getting started](GettingStarted.md#understand-the-managed-game-cycle)). Write
the loop yourself only when the game needs its own order of work.

Initialize systems once. In the loop, wait for the frame boundary, submit
visible/audio work, poll input once, and then query that snapshot while updating
game-owned state:

```csharp
void Main()
{
    Video.Init();
    Audio.Init();

    while (true)
    {
        Video.WaitVBlank();
        Sprite.Draw(PlayerSprite, playerX, playerY, frame);
        Audio.Update();

        Input.Poll();
        if (Input.WasPressed(Button.A))
        {
            Sfx.Play(JumpSfx);
        }
    }
}
```

Resources such as `PlayerSprite` and `JumpSfx` are compile-time declarations,
not runtime objects. The minimal template, created with
`retrosharp templates create minimal --name MyGame --output MyGame` (see
[Getting started](GettingStarted.md#create-and-build-a-game)), shows a complete
cross-target loop with a scene, sprite, and input.

## Loading The SDK

Generated and published projects declare an exact `RetroSharp.Portable2D`
version in `sdkDependencies`; the CLI restores and activates its paired source
and plugin package. Projects using the CLI's bundled checkout copy can instead
select `RetroSharp.Portable2D` in the manifest `libraries` list. Standalone
files may use `import RetroSharp.Portable2D;`.

The normal CLI composes its bundled Portable2D package by default, so the local
source and `libraries` forms continue to work. `--no-default-libraries`
disables both that bundle and its matching descriptor; replacement Portable2D
must then be supplied as an explicit SDK dependency or through the SDK authoring
workflow. Unknown imports and calls to an unloaded package fail before target
lowering.

The SDK is a source-only package, `RetroSharp.Portable2D`. It does not
provide a binary runtime or add semantics merely by being imported. External
source packages and compiler plugins are separate extension levels.

## SDK surface

A game type of the same name as an SDK type hides it, as in C#, in plain and physical-namespace
games alike. Where the SDK needs its own type for a trigger field (`TriggerTarget`), the build
stops at the game's declaration and asks for another name. A game interface named `IGame` makes
`Game.Run` refuse the game at the call, naming `RetroSharp.Portable2D.IGame`, and a game type
named `Game` hides `Game.Run`: write `RetroSharp.Portable2D.Game.Run`.

## Expression arguments

Every argument may be any expression, such as `Sprite.Draw(Hero, player.x - 80, y, 0)`.
Some operations read an operand where it is stored: the position, frame, flip
and effect of the `Sprite` draws, the position of `Camera.SetPosition`, the box
position of the collision queries, the pixel of `Scene.TileFlagsAt` and the flag
of `BackgroundAnimation.SetEnabled`. They read in place a constant, a variable,
a field path or an element with a constant index, or a cast of one. The vertical
coordinate of a box, and both of a scene box, may also add or subtract a
constant, such as `y + 8`. Anything else is
evaluated once into a local the compiler declares before the statement, which
costs one store.

The build reports, at the argument, the few forms it cannot store that way, such as an
expression whose type `let` cannot infer passed to a helper's byte parameter
without a cast, one that writes a variable, such as `x = x + 30`, and one computed inside an
expression-bodied helper (`=> expr`). Cast it, make the write a statement of its
own, or compute the value before the call and pass it on. An `i8` variable keeps
its sign: `Sprite.Draw(Hero, 40, y, 0)` with an `i8` `y` of `-12` draws the
sprite 12 px above the top edge.

## Target constants

| Name | Semantics |
| --- | --- |
| `Viewport.Width` | Compile-time visible width: `160` on Game Boy and Game Gear, `256` on NES, Master System and Mega Drive. |
| `Viewport.Height` | Compile-time height of the playfield, the screen less the [HUD](Portable2DText.md#hud)'s rows: `144` on Game Boy and Game Gear, `240` on NES, `224` on Mega Drive, `192` on Master System, 8 less for each HUD row, and on NES 8 less again under a HUD, for the row below it. |
| `Viewport.Left` | Compile-time first visible pixel while the camera scrolls: `8` on Master System, which blanks its leftmost column to stream into it, `0` elsewhere. |
| `Hud.UsesSprites` | Compile-time `bool`: whether the [HUD](Portable2DText.md#hud) is drawn with sprites, `true` on Master System and Game Gear under a camera that scrolls the map, `false` elsewhere. |
| `Hud.Rows` | Compile-time `u8`: the [HUD](Portable2DText.md#hud)'s rows, the highest row a `Hud.Print` names plus one, `0` without a HUD. |

These names fold to literals and reserve no runtime storage. `Viewport` is the
target's: a type of the program named `Viewport` is an error that asks to rename
it.

## Managed game cycle

`Game.Run(ref game)` runs a game that implements `IGame`: it calls `Start`
once and then `Draw` and `Update` every frame, and owns video, input, audio
and scene activation.
[Getting started](GettingStarted.md#understand-the-managed-game-cycle)
describes it.

## Setup calls

Setup calls (`Tilemap.Fill`, the `Palette` calls,
`Scene.RepeatVertically` and the other calls the program draws
once when it starts) belong to the setup: the top level of Main or Start,
reached through blocks, scopes and helper calls. An if whose condition is a
compile-time constant, a helper's argument included, is no if here: the arm it
takes is setup, drawn as if written in its place, and the arm it excludes
never runs, so it draws nothing (#2391). Inside any other if or a loop, in
Update or Draw, or in a helper called from there, they fail the build naming
the call, since they would never run there; only `Tilemap.Set` also writes at
run time. A palette call's error points at `Screen.Play`, which changes the
colors the screen shows while the game runs ([Screen effects](Portable2DSprites.md#screen-effects)),
and at `Sprite.Draw(..., effect: Effect.Blink)` for one sprite ([Sprite effects](Portable2DSprites.md#sprite-effects)).
