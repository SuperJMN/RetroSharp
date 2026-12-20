# Cross-target scene activation v1

This is the stable same-source/same-assets qualification fixture for #815.
It declares two same-shape scenes and activates Stage1 -> Stage2 -> Stage1 in a
game's own loop, with `Scene.BeginActivate` and `Scene.AdvanceActivation`.
Stage1 and Stage2 differ in visual tile and collision data.

It fills no `ActorSlots` pool: a game's own loop that activates a scene cannot
fill one from Tiled, since only `Game.Run` empties those pools when a scene
activates. Whether an activation shows an old world's sprite is checked from
`WorldActivationOldSpriteProgram` on each target.

`CrossTargetWorldActivationBaselineTests` prepares this exact input for both
targets and freezes the same ordered Begin/Advance operations.
