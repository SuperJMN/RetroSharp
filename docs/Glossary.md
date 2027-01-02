# Domain Glossary

This glossary names the execution, frame-planning and 2D scene concepts used by
RetroSharp. It describes stable domain meaning, not a particular implementation.

## Scene

The space a game plays in: a grid of tiles in world coordinates, each with its
art and its collision flags, and optionally a scene background behind them. The
camera, its streaming, camera and scene queries, scene activation and
vertical repetition all act on the scene. A scene comes from authored columns
(`Scene.Column`, `Scene.Flags`, `Scene.Map`), a Tiled map (`Scene.Load`,
`SceneAsset`), an image composed for the screen (`Scene.Strip`), or another
scene source; however it is built, it is one concept. A strip is a scene, not a
background: it has collision flags, a camera and queries like any other.

## Scene background

The part of a scene that only shows: art behind its tiles that appears through
their empty cells, or in front of them, and carries no collision. A Tiled map
authors it as its tile layers other than `scene` and `collision`, those before
`scene` behind it and those after it in front (see
[Tiled layers](Portable2DScenes.md#tiled-layers)). It belongs to its scene,
moves with it under the camera, and is composed into the scene's art at compile
time; it is not a separate scene object.

## Background plane

The target's hardware tile layer behind the sprites, where the visible part of
the scene, its background included, is drawn. `Palette.Background` declares its
palettes. It is a target-level surface, not content: a scene is drawn into it,
and static setup such as `Tilemap.Set` writes to it directly. Do not confuse it
with a scene background.

## Backdrop

The color behind everything, shown where neither the background plane nor a
sprite draws an opaque pixel: the Tiled `backgroundcolor` and, on NES, the
universal background color. On Game Boy the background plane always covers the
screen, so the backdrop is its tone 0.

## Certification gate

An acceptance issue that evaluates a declared ladder of evidence. A
certification gate does not own corrective implementation: it stops at the
first failing rung and delegates that failure to one implementation slice.

## Implementation slice

One target, one owner seam, and one observable behavior that can normally be
completed and reviewed in one pull request and one bounded agent session.

## Physical frame plan

A target-owned, compile-time schedule of mandatory cartridge work and
explicitly staged work across hardware frame windows.

## Physical frame scheduler

The target-owned executable authority that applies a physical frame plan to
emission, accounting, and diagnostics. On NES, production code reaches frame
boundaries, NMI/VBlank work, retained OAM, and staged video transfers only
through `NesPhysicalFrameScheduler`; the validated plan is private policy data.

## Closed video-safe transfer

A target-private command carrying the complete mechanics needed for one NES
PPU-safe transfer without exposing phase selection. The scheduler chooses the
physical window and ordering; the lowerer emits the selected bytes.

## Physical frame window

A hardware interval in which a declared class of target work or writes is
legal and has a target-native capacity.

## Explicitly staged work

Bounded work intentionally split across a finite number of physical frames,
with a fixed target-owned phase state and completion deadline.

## Functional observation engine

A target adapter that executes an exact cartridge and projects target-native
events into normalized semantic frame observations.

## Active engineering time

Time spent diagnosing, editing, or running focused local verification. Waiting
for an external agent, CI service, or queued infrastructure is not active
engineering time.
