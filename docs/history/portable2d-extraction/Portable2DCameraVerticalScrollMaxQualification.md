# Portable2D `Camera.VerticalScrollMax` qualification (#871)

Status: **integrated by #873.** The historical qualification baseline was `origin/master` `48486b1e6a3fb95bd58764554bf619e31e50d561` after #869/#870; the integrated PRODUCT cut was based on `origin/master` `19ae97b4934d515e50ed794da1c0c421848aa4ce`.

## Integrated state

`Camera.VerticalScrollMax()` is externally owned by the Portable2D PRODUCT descriptor `RetroSharp.Portable2D.CameraVerticalScrollMax`. It is a zero authored/runtime operand `i16` value with one finite `CameraVerticalScrollMax` capability and `SdkPluginI16ResultShape.ZeroExtendedByte`. Its GB and NES target hooks use only `SdkPluginCameraLimitTargetPort.EmitVerticalScrollMax()`; they do not reuse the camera-AABB port.

Generic preflight validates the descriptor, capability, actual camera-limit host and result shape before ROM construction. After that validation, the camera-limit terminal is granted only to the exact PRODUCT operation ID; every other I16 hook receives `null` for `CameraLimit`. The causal GB guard uses a foreign `RetroSharp.Portable2D.ForgedCameraLimit` descriptor with no camera capability and proves that attempting to invoke the terminal throws before any target byte is emitted.

The central `camera_vertical_scroll_max` facade intrinsic, operation, descriptor/catalog entries, direct runtime dispatch and collector case have been removed. The target lowerers, camera initialization/activation, target geometry/range diagnostics, runtime ABI, streaming and physical safety remain target-private. No AST, compiler builder, world memory, scheduler or raw emitter crosses the PRODUCT port.

## Historical qualification and preserved target behavior

Before #873, the public facade was a zero-argument central `i16` intrinsic. Both direct value bridges wrote the low byte and explicitly zero-extended the high byte (`HL` on GB and `A:X` on NES). The shared one-row fixture still observes `0x0000` on both targets with marker-bounded query work, no unexpected reset and no unsafe VRAM/PPU/OAM writes.

The qualified target differences are preserved:

- GB static `World.Map` accepts 49 rows as `0x00F8`; 50 retains the exact `would be 256px, which exceeds the 8-bit camera range` diagnostic.
- A committed GB active `WorldAsset` at 49 rows returns `0x00F8` without `Camera.Init`; its 50-row declared-asset diagnostic and active-plan precedence remain distinct.
- NES static four-screen configuration retains the 60-row stream clamp and `0x00F0` maximum. There is no new dynamic NES activation behavior.
- Static GB/NES paths before `Camera.Init` retain `camera_vertical_scroll_max requires camera_init to run before it.` The GB active-plan branch still reads committed `WorldActivation.HeightLow` first.

## Completed evidence

`portable2d-camera-vertical-scroll-max-v1` is the same authored source used by GB and NES. Its logical qualification traces both stored `i16` bytes, query markers, reset history and unsafe target writes; query budgets remain 1,000 GB T-cycles and 500 NES CPU cycles. The separate GB active-asset witness continues to cover its branch-specific safety assertions.

`FrozenSdkConsumerFixture` copies a compiler-only artifact and derives external Portable2D V1/V2 sources from PRODUCT. It freezes hashes for `Portable2DPlugin.cs`, `camera.rcs`, and the camera-limit contract source, as well as the compiler-only inventory/hashes. Each GB/NES invocation has the same ordered argv with `--no-default-libraries`, explicit `--lib-path` and explicit `--sdk-plugin-path`; loaded-plugin PE provenance and `Plugin.Abstractions`-only references are checked on every external build.

V1 uses `FirstMarker` and compiles the fixture. The external validator V2 changes only `ValidateCameraVerticalScrollMax` and rejects the unchanged source before ROM output. Missing PRODUCT entry point, missing capability, `CompleteWord` descriptor shape and a legacy `camera_vertical_scroll_max` SourcePackage fallback likewise reject before output with the same argv. These controls prove that neither a bundled/source-tree library nor the removed central catalog restores ownership.

Frozen consumer variants cover only externally authored descriptor, facade and entry-point changes while compiler hashes remain fixed. Missing actual camera-limit hosts and incompatible terminal hosts remain causal unit tests with zero emitted bytes: expressing either as a frozen variant would require altering the copied compiler's host construction or adding a test-only compiler switch, invalidating compiler-only provenance.
