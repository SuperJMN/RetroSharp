# RetroSharp.Portable2D

`RetroSharp.Portable2D` is the bundled portable 2D SDK. The CLI pairs this
RetroSharp source library with the Portable2D plugin descriptor, which owns
portable policies and compile-time source transformations. Neither introduces
a managed runtime dependency into a cartridge.

## Quick Start

Generated projects pin the published source-plus-plugin SDK in their manifest:

```json
{
  "targets": [ "gb", "nes" ],
  "sources": [ "src/main.rcs" ],
  "packageSources": [ "https://api.nuget.org/v3/index.json" ],
  "sdkDependencies": { "RetroSharp.Portable2D": "0.1.0" }
}
```

Use the exact SDK version written by the installed template. Checkout-local
projects can select the CLI's bundled copy with
`"libraries": [ "RetroSharp.Portable2D" ]` instead.

Standalone source can use the transition import form:

```c
import RetroSharp.Portable2D;

void Main() {
    Video.WaitVBlank();
}
```

External source-only packages use the same resolver through `libraryPaths` in a
project manifest or repeated `--lib-path` CLI options.

## Package Shape

This package is declared by `retrosharp-library.json`. The manifest lists the
source files under `src/`, enables physical namespaces, and gates the package to
the target ids it supports.

The public facade source lives in files such as `src/runtime.rcs`,
`src/camera.rcs`, and `src/scene.rcs`. These files define ordinary
RetroSharp types and helpers over target intrinsics and compiler-known
portable operations.

## Contract

This package:

- Provides the public portable SDK facade used by game source.
- Uses fixed storage and statically specialized source after lowering.
- Can be loaded through `libraries`, source-level `import`, or package paths.
- Uses target intrinsics and resource metadata that the compiler already knows.

The paired plugin is a compile-time dependency. Native register writes,
streaming, memory layout, and instruction emission remain target-owned; see
[SDK architecture](../../docs/SdkArchitecture.md) and the
[SDK plugin boundary](../../docs/SdkPluginBoundary.md).

`Scene.BeginActivate(SceneAsset)` / `Scene.AdvanceActivation()` provide bounded
scene activation on supported native profiles; see
[Scene activation](../../docs/SceneActivation.md).

For automatic scrolling, implement `ICameraTarget` with pure `i16 X()` and
`i16 Y()` methods and register a stable game field once with
`Camera.Follow(target)` in the `Start` of the game `Game.Run` runs, which follows
it each frame. The SDK follows both axes, reads Tiled bounds, and supplies `Camera.ScreenX/Y` projection. Manual
`Camera.SetPosition` pauses following; `Camera.ResumeFollow()` resumes it.
The [public SDK reference](../../docs/Portable2DCamera.md) documents registration
and lifecycle restrictions.

See [SDK architecture](../../docs/SdkArchitecture.md) for the broader ownership
model.
