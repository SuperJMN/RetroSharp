# RetroSharp Project Overview

[Documentation home](README.md) · [Getting started](GettingStarted.md) ·
[Language reference](LanguageReference.md) ·
[Portable2D SDK reference](Portable2DSdk.md)

RetroSharp is a C#-inspired language, compiler, and zero-cost 2D framework for
small cartridge-style games on Game Boy, NES, Master System, Game Gear and Mega Drive.

The project has three parts that should stay distinct:

- The language: source syntax, types, storage, control flow, and zero-cost
  abstractions.
- The portable 2D SDK: game-facing APIs for frames, input, tile scenes, cameras,
  sprites, palettes, music, animation, and actor-style platformer structure.
- Target intrinsics and lowerers: the machine-specific work needed to turn SDK
  intent into Game Boy, NES, Master System, Game Gear or Mega Drive behavior.

RetroSharp checks hardware constraints and makes them visible to the developer.

## Language

The language is deliberately small and close to the hardware. It borrows a
C#-like shape where that improves readability, but every accepted feature has to
lower to predictable machine code.

Current language work focuses on:

- Fixed-width primitive types such as `u8`, `i8`, `u16`, `i16`, and `bool`.
- Plain structs, enums, constants, type aliases, fixed arrays, and field access.
- Structured control flow: `if`, `switch`, `while`, `do while`, `for`,
  half-open ranges, `break`, and `continue`.
- Zero-cost helpers: `inline`/`pure` source helpers, named/default arguments,
  expression-bodied helpers, receiver methods, restricted static classes, and
  SDK dot calls.
- Explicit compile-time facts such as `sizeof(type)`, `offsetof(type, field)`,
  and `countof(array)`.

The language layer must stay target-neutral. It must not learn what a camera,
sprite, tilemap, joypad, palette register, or scanline is. Those concepts belong
in the framework or in target intrinsics.

See [RetroSharp.Language.md](RetroSharp.Language.md) for the detailed preview
surface.

## Framework

The framework is the portable 2D SDK layer. It gives game code a vocabulary for
common tile-and-sprite machines without promising that every target behaves the
same internally.

The SDK currently covers:

- Frame and input calls such as `Video.WaitVBlank()` and `Input.Poll()`.
- Tick-based button helpers: down, just pressed, just released, and hold ticks.
- Tiled scene loading, tile flags, collision facts, and camera-relative AABB
  queries.
- Position-based camera movement through `Camera.SetPosition(x, y)` and
  `Camera.Apply()`.
- Logical sprites, frame animation, flip, logical palette slots, and
  target-specific art variants.
- Music declarations and per-frame audio update, with VGM/VGZ input on
  every target.
- Game-owned actors: `ActorSlots` pools of a game's own types, filled from
  Tiled spawns, with fixed storage, direct branches and existing SDK calls.

Portability is capability-based. A source program can be shared across targets
only when each target declares enough capability for the requested SDK calls,
sprite budgets, palette slots, scrolling modes, music format, and runtime tile
writes. Unsupported combinations should fail at compile time with explicit
diagnostics.

See [Portable2DSdk.md](Portable2DSdk.md) for the API reference and
[SdkArchitecture.md](SdkArchitecture.md) for frontend and SDK ownership. The
plan of the former V1 actor framework is in
[history/ActorFrameworkRoadmap.md](history/ActorFrameworkRoadmap.md). The measured code-generation scaling cliffs, target CPU-work
contract, and GB/NES cadence closeout plan live in
[GeneratedCodePerformanceRoadmap.md](history/GeneratedCodePerformanceRoadmap.md).

## Targets

RetroSharp builds cartridges for five machines.

- Game Boy: a direct ROM compiler that emits ROM-only or MBC1 cartridges,
  supports the runner sample, Tiled `Scene.Load(...)`, scrolling, sprites,
  logical palettes, input, and Game Boy music playback.
- NES: a direct iNES ROM compiler that shares the portable SDK operation path
  where possible, supports the runner source as target acceptance, and proves
  scrolling, sprites, Tiled scenes, VGM/VGZ BGM, and many framework contracts.
- Master System: a direct ROM compiler that shares its code generation with the
  Game Boy, emits 32 KiB or Sega mapper cartridges, and also builds the Game
  Gear.
- [Mega Drive](MegaDriveTarget.md) emits flat 68000 cartridges with sprites,
  input, Tiled scenes that scroll on both axes, a fixed window for the HUD,
  saves, FM or PSG music and PSG effects.

The retired Z80 compiler path and its external fork recovery points remain
documented in [LegacyZ80Compiler.md](history/LegacyZ80Compiler.md), but they are not part
of the active solution or CLI.

See [GameBoyTarget.md](GameBoyTarget.md), [NesTarget.md](NesTarget.md),
[MasterSystemTarget.md](MasterSystemTarget.md) and
[MegaDriveTarget.md](MegaDriveTarget.md) for the current supported subsets.

## Objectives

RetroSharp should grow in a narrow, testable direction:

- Keep the language compact, explicit, and independent from any one console.
- Make the framework pleasant enough to build small real games, especially
  scrolling platformers, without hiding hardware budgets.
- Move shared game concepts into capability-checked SDK APIs instead of leaking
  raw target details into portable samples.
- Keep hardware out of the language: no register, port or memory access in it,
  and a developer never sees hardware (ADR 0019 D2); each target offers its
  hardware work, named as hardware, to SDK libraries.
- Prefer zero-cost ergonomics over managed-runtime features. No heap, GC, RTTI,
  boxing, virtual dispatch, closures, delegates, or hidden object identity.
- Use the Game Boy and NES runners as practical acceptance tests while keeping
  sample classifications honest about what is portable and what is target-only.

In short: RetroSharp is a learning project, a compiler experiment, and a small
game framework. It should feel higher-level at the source level, but the emitted
program should still look like something an 8-bit machine can actually afford.
