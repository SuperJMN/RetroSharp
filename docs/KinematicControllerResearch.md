# Portable kinematic controller research

Status: research decision for issue #993. The original canary remains a
research fixture. The follow-up [v1 source library](../sdk/RetroSharp.Kinematics/README.md)
and [executable consumer](../validation/fixtures/kinematic-controller-v1/README.md)
define the implemented contract; no template migration is included.

Follow-up correction: the reported NES negative high byte was sampled between
low/high stores during a Step, not a completed-state representation defect.
Completed-state snapshots and full-word arithmetic/edit tests pass on GB/NES.
The GB gap is owned by packed-camera visual preparation and VBlank admission;
v1 covers the same narrow tall scene with the existing bounded visual plane
and early admission path. Historical counts below describe the research build.

## Decision

Start with a separately versioned **source library** over the existing
Portable2D `Scene.AabbTiles` operation. The
[canary](../validation/fixtures/kinematic-controller-research-v1/README.md)
compiles through the normal CLI with `--lib-path` and runs on Game Boy and
NES. It needs no generated storage, new target operation, target lowering
hook, or game-specific scheduler. A plugin would add a boundary without an
observed capability need. This is a decision about the first implementation
seam, not authorization to publish the current prototype.

The package source, game source and assets were also copied to `/tmp` and
compiled for both targets through the checkout CLI with `--lib-path` pointing
only to that external copy. Thus the research package itself has no
checkout-relative source dependency. A later distribution issue still has to
wrap the source in a versioned package and prove a clean installed consumer;
this check does not claim that release gate.

The current collision operations require a compile-time constant flag mask.
The prototype therefore uses portable `Solid=1` for walls and ceilings and
`Solid|Platform=5` for downward landings and support. If a later game needs
runtime-selectable masks, that limitation must be reproduced with a concrete
scene before proposing a plugin or a change to the underlying scene contract.

## Proposed source contract

The canary makes the proposed shape concrete:

```csharp
KinematicBody body; // x/y, velocityX/Y, remainderX/Y, contacts
KinematicRules rules; // acceleration, braking, friction, walk/run caps,
                      // jump impulse, held/released gravity, terminal speed

void Update()
{
    i16 axis = 0;
    if (Input.IsDown(Button.Right)) { axis = 1; }
    if (Input.IsDown(Button.Left)) { axis = -1; }
    body.Step(rules, axis, Input.IsDown(Button.B),
        Input.WasPressed(Button.A), Input.IsDown(Button.A));
}
```

`Step` is one logical update on explicit fixed storage. The caller owns input
sampling, choice of controls, tuning, knockback and bounce edits, animation,
death/reset policy, camera, audio and presentation. `Step` owns fixed-point
integration, leading-edge tile probes, bounded contact refinement, and the
contact facts `grounded`, `hitCeiling`, `hitLeft`, `hitRight`. `KinematicBody`
implements `ICameraTarget` only as an optional position adapter; the step
does not read or advance the camera. Input facts are passed to the step and
never polled inside the library. The manual route may use the same Scene
primitives directly, including an entirely different movement policy.

The first publishable contract should fix the 16×16 body shape or make
dimensions compile-time parameters, define the legal range for each rule and
initial state, and clamp or reject out-of-range velocity/remainders before
arithmetic. It must take explicit world bounds or an equally safe existing
scene fact: outside-map collision queries return empty, so they alone do not
prevent negative or overflowed positions. The canary intentionally confines
its route to a valid authored area; it does not prove arbitrary coordinates
safe. Tests for wall/ceiling/platform corner contacts and edited/teleported
state should precede publication. The NES trace also observes negative
horizontal velocity as a signed low byte (`-12` appears as raw `0x00F4` in
the reported `i16` storage). The bounded canary still reverses in position,
but the representation and wider rule ranges need a separate check before a
public contract promises general signed `i16` state.

## Evidence and cost

- The fixture's GB/NES tests build the external source-library program and an
  inline copy of **that same controller**. This is a composition-cost control,
  not a comparison with the templates' manual physics. Both versions must
  independently accelerate in a free corridor, coast to rest on release,
  retain forward momentum briefly when direction reverses, then move back
  under the walking speed cap. The trace also reaches the wall at X=336,
  stopping the 16-pixel body by X=320. Raw pose and tick parity are recorded
  as diagnostics, not acceptance criteria.
- Both targets observe a short jump lower than a held jump, ceiling contact,
  and falling from the ledge beyond X=384. The scene uses full-word scene
  coordinates and a following camera.
- The deterministic GB run records no unexpected reset or unsafe observed
  VRAM/OAM write. NES records no unexpected reset or unsafe PPU/OAM write.
  The final GB/NES ROMs also booted in SameBoy DMG and AprNes. From reset,
  after 150 activation frames, an 80-frame Right+B traversal changed the
  rendered image in 61 GB frames and 76 NES frames; the longest unchanged
  streak was five and four frames respectively. Both scrolled their scene.
  Two fully traced physical frames per target had zero unsafe video writes;
  the longer deterministic runs supply the safety evidence over gameplay.
- The step has at most three horizontal and four vertical pixel advances.
  A contact-heavy tick can issue at most ten scene queries: one proposed
  horizontal edge, three horizontal refinements, one vertical proposal, four
  ceiling or landing refinements, and one ground-support probe. There is no
  unbounded convergence or frame catch-up. A narrow `AabbHitTop` landing
  attempt was rejected: its GB canary crossed the authored floor after a
  short jump. The final downward probe and bounded refinement use
  `AabbTiles` on both targets and now prove stable landing.

For a 120-frame Right+B traversal after 150 activation frames, deterministic
RAM tick observations were:

| GB variant | Logical ticks |
| --- | ---: |
| Complete controller, follow and `DrawWorld` | 99 |
| Manual inline copy of that controller | 99 |
| Simple `x += 2`, same scene, follow and draw | 115 |
| Controller and scene, without follow or drawing | 120 |
| Controller, follow, without drawing | 116 |
| Controller, scene drawing, without follow | 120 |
| Controller, follow, manual screen projection and fully onscreen drawing | 116 |

NES completed 120/120 for the complete canary and each corresponding
diagnostic variant. The manual projection variant was only a diagnostic: its
fully onscreen clipping rule loses `DrawWorld`'s partial-edge behavior and
does not restore 1:1 GB cadence. These observations attribute the GB loss to
the combined world/camera/draw and controller work, while source-library
composition itself adds none. They do **not** accept the GB canary as fluid
enough for a library release or template adoption. The follow-up library
issue must produce one useful tick per displayed frame in this same scene,
or document a smaller bounded fidelity compromise backed by a named
physical playtest. It must retain safe writes, zero unexpected resets,
variable jump, contacts and full-word alignment. Moving the controller to a
plugin would not address the measured frame cost.

## Comparison with today's manual templates

The actual editable manual implementations are
[`basic/src/player.rcs`](../templates/RetroSharp.Templates/content/basic/src/player.rcs)
and
[`platformer/src/player.rcs`](../templates/RetroSharp.Templates/content/platformer/src/player.rcs).
Both run inside a managed `IGame` cycle; their player code reads input and
chooses sound, animation and reset behavior. None of these three player
implementations owns VBlank timing or hardware writes.

| Route | Motion and contact policy | Per-update collision work and limit |
| --- | --- | --- |
| `basic` manual | Direct one-pixel horizontal walk; whole-pixel vertical velocity with gravity every three ticks; landing via `AabbHitTop`. No horizontal inertia, wall/ceiling contact, or variable-height jump. | One `AabbHitTop` rectangle; it exposes the fewest moving parts but cannot express this canary's wall and momentum behavior without new game code. |
| `platformer` manual | Direct one-pixel horizontal walk; subpixel vertical motion with held/released gravity; `AabbHitTop` landing, foot-strip `AabbTiles` wall probe; game-owned bounce, animation and sound. No horizontal acceleration, friction, or run speed; no head-contact policy. | One `AabbHitTop`, plus one `AabbTiles` when a direction is held. Its one-pixel move bounds the probe without a refinement loop. |
| Source-library canary | Caller passes axis/run/jump facts and owns effects; `Step` integrates both axes, variable jump and directional contacts in a 16×16 tile body. | At most ten `AabbTiles` queries on a contact-heavy step; free motion usually needs the leading-edge probe and support check. Fixed maximum displacement is three X and four Y pixels per tick. |

The inline copy of the canary and its imported version measure the cost of
source composition under **identical behavior**. The template rows describe
different authored games, bodies, maps and policies, so their query counts
cannot be read as ROM-size or frame-cost comparisons. The library offers a
reusable richer controller but pays for its extra probes; the templates keep
their directly editable physics and game-specific behavior. A later migration
would need matching scenes and physical GB/NES playtests before claiming a
performance or usability improvement.

The current `basic` template should continue teaching editable manual
physics. `platformer` can adopt a library only after the follow-up version
meets the bounded rule/state validation and GB cadence gate while preserving
the template's visible tuning and game-specific bounce/animation rules. The
existing advanced manual example remains the full escape; no template,
sample, or runner migration is part of this research.
