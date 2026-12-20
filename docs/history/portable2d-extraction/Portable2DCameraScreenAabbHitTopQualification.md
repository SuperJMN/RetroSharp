# Portable2D camera screen-AABB hit-top PRODUCT migration (#869)

Status: **implemented PRODUCT migration**. The typed-port prerequisite is #865; #867/#868 qualified the bounded move.

## Decision

`Camera.ScreenAabbHitTop(screenX, screenY, width, height, flags)` is owned by the external Portable2D V1 descriptor: five authored operands, four ordered runtime operands, folded flags, `CompleteWord` result shape, capability and GB/NES typed-port hooks. Its source facade contains no world argument; the resolved-operation reader binds the hidden `WorldId="default"`. PRODUCT does not own worlds, target state or physical collision behavior.

The integrated result is deliberately unsigned-compatible: a miss is `0x00FF`, a hit top is `0..255`, and a later word operation retains `0x00FF + 1 == 0x0100`. The successor must not reinterpret miss as `0xFFFF`.

## Executable evidence

- `CameraScreenAabbHitTopQualificationTests` runs the real PRODUCT descriptor and public five-argument facade. Its GB and NES cartridge fixture reaches `SdkPluginCameraAabbTargetPort.EmitScreenAabbHitTop` and observes miss/hit/word-use values, camera-offset projection, zero unexpected reset, safe video/OAM writes, and per-query ceilings of 16,000 GB T-cycles and 500 NES CPU cycles.
- The focused suites retain host diagnostics: arity precedes operand validation, invalid flags are `0..7`, and width precedes height range diagnostics. The port rejects unavailable terminals and non-`0..3` operand shape before emission.
- Frozen compiler-only GB and NES consumers use `--no-default-libraries`, an external `--lib-path`, and an external `--sdk-plugin-path`. V1 and V2 change only copied PRODUCT source/DLL. Compiler inventory/hash and complete argv remain stable, V2 fails before a ROM exists, and omitting PRODUCT also fails. The fixture rejects repository/source-tree fallback and verifies the loaded plugin references only the authoring contract.

These witnesses distinguish missing PRODUCT, capability/port shape and a non-`CompleteWord` route before output. The V1/V2 delta is causal, not a central-catalog fallback disguised as a plugin.

## Ownership retained by the successor

The host keeps parsing, generic evaluation, hidden default-world binding, byte X/Y and folded Y-offset construction, `Sprite.Width` expansion, width/height/flags ranges, diagnostic precedence, result storage and frozen consumer isolation. GB/NES keep camera projection, active-world lookup, collision traversal, capabilities, ABI/result registers, instruction emission and all reset/VRAM/PPU/OAM/frame safety. PRODUCT owns only the public facade, descriptor, portable operand validation, capability and typed-hook selection.

## Exact migration removal map

| Removed by #869 | Retained |
| --- | --- |
| `TargetIntrinsicOperation.CameraScreenAabbHitTop`; `TargetIntrinsicCatalog.CameraScreenAabbHitTop`; GB/NES catalogue entries; direct `FunctionCall` reader and collector case; GB/NES direct runtime dispatch/fallback; central `camera.rcs` intrinsic spelling | `Sdk2DOperation.CameraScreenAabbHitTop`; resolved plugin reader and collector branch; shared validation and default-world semantics; `EmitCameraScreenAabbHitTop` in both targets behind `SdkPluginCameraAabbTargetPort`; collision lowerers, camera/map representation, ABI and scheduler |

## Implemented successor

**PRODUCT: `Camera.ScreenAabbHitTop` through the typed camera-AABB port.** #869 adds the real Portable2D descriptor/facade/capability/validator/hooks, removes precisely the central entries in the table, and preserves the physical fixture and frozen V1/V2 proof. Its acceptance is the observed complete word, negative PRODUCT/capability/port/result-shape failures before output, and both target safety/cost bounds. Non-goals are any change to `0x00FF`, `Camera.ScreenAabbTiles`, world-coordinate queries, camera lifecycle/world activation, lowerers, ABI/scheduling, gameplay or generic camera IR.
