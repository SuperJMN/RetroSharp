# ADR 0008: On the Master System, Select reads as never held and warns

- Status: Accepted
- Date: 2026-10-02

## Context

The portable input port has six face buttons: A, B, Start and Select, plus the
D-pad. The Master System pad has two buttons, and the console's Pause button
raises an NMI instead of being readable; `sms` maps A and B to buttons 2 and 1
and Start to Pause (#1036). Select had no counterpart, so any read of it failed
with the capability diagnostic "Target 'sms' has no Select button".

`managed-audio` and `tiled-animation` read Select, and so do `runner` and
`runner-lift`, the games the roadmap brings to `sms`. In all of them Select
triggers something optional: the samples restart the music or toggle background
animations, and the games toggle background animations. A, B and Start carry
their play.

The options were:

- **Change the sources:** a per-target button, or another button everywhere.
  This changes the public source of `runner` and `runner-lift`, and their Game
  Boy and NES ROMs and scenarios.
- **A chord, such as 1+2:** every program that reads A or B also sees them. In
  `runner` A jumps, and in `runner-lift` A jumps and B throws, so toggling
  animations would also jump or throw.
- **Pause:** Start already is Pause, so a program reading both would see them
  together. In `managed-audio`, Start stops the music and Select restarts it.
- **Never held:** the program builds unchanged and plays the same; what Select
  triggers cannot happen on the Master System.

## Decision

On `sms`, `Button.Select` reads as never held: the target's `pad_read` never
sets its bit, so `Input.IsDown`, `Input.WasPressed` and `Input.WasReleased`
answer 0, and `Input.HoldTicks` answers 0. A constant Select that reaches a
read gets a compile warning at the call that passes it (#2531): the read
itself, or the call of a helper whose parameter carries it to a read, inline or
not, also as a value of a conditional. Portable2D's analyzer gives it from the
target constant `__rs_pad_buttons` (#3347): "The target's pad has no
Select button: Button.Select reads as never held, so what Input.IsDown
triggers cannot happen on this target."

## Consequences

- Reading Select no longer stops `managed-audio`, `tiled-animation`, `runner`
  or `runner-lift` from building for `sms` from the same source, and their Game
  Boy and NES ROMs do not change. `managed-audio` builds for `sms` now; the
  others still need the features their own issues bring.
- What Select triggers is unreachable on the Master System, and the warning
  says so. A program that needs that action there gives it another button.
- A future target-specific input binding could map Select to something else
  without changing sources; this decision does not rule it out.
