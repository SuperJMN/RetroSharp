# Portable2D `Input.Poll` v1

This fixture freezes the first-semantic qualification baseline for
`Input.Poll`. Game Boy and NES tests compile `src/main.rcs` after explicitly
passing a registry containing the local `RetroSharp.Portable2D` package.
After #768, `SdkLibraryRegistry.Default` is empty and the host explicitly
supplies this package; the tests therefore prove explicit consumer composition.
They do not prove #770's frozen-artifact replacement property.

The executable contract applies the same A-button sequence on both target CPU
harnesses: up, newly down, held for a second poll, up, then all buttons down.
It observes `IsDown`, `WasPressed`, `WasReleased`, and `HoldTicks`, plus the
target-owned current/previous masks and eight saturating hold counters. The
all-buttons poll supplies the current worst-case cost observation. During that
poll the tests also require zero VRAM/PPU, OAM/DMA, and audio-register effects;
only the target's controller port and its fixed input state may change.

`src/packed.rcs` adds a camera over the already versioned `full-stage1-v1`
scene. The NES-only test uses that existing fixture directory as its resource
base to activate the packed-camera input policy without copying assets. It
proves paired stable snapshots and causally forces the maximum two retries
before a stable third attempt.

The fixture composes the real external `RetroSharp.Portable2D` descriptor with
the Portable2D source package. `Input.Poll` is therefore descriptor-owned: its
immutable effect closes open frame-budget regions and its GB/NES hooks can use
only the typed input port. The query/value helpers remain target-owned runtime
helpers. This fixture is causal evidence for the external seam as well as the
physical polling contract; frozen-consumer coverage separately proves artifact
replacement without recompiling the compiler.
