# Fixed union state

Sample Layer: `portable-sdk`

This shared Game Boy/NES sample expresses a small heterogeneous state collection
as `RoundState states[2]`. `RoundState` projects static update and score
capabilities from the `Update` and `Score` methods of the two structs, so the
frame loop can call both operations through a runtime index. The only explicit case switch owns the
transition that replaces a playing value with a complete value.

Each array element still costs one tag byte plus the larger case payload.
Projected calls become direct tag branches over that fixed storage; there is no
allocation, interface value, or runtime type metadata.
