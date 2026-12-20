# Emberwick v1 validation fixture

This fixture freezes an overworld and six-room dungeon with an armored boss,
pause bag, dialogue box, automatic saves and cross-target audio (#4566).

Tests that compile and play the full game (`EmberwickSaveTests`,
`ScenePauseSampleTests`, `MasterSystemScenePauseSampleTests`,
`NesScenePauseSampleTests`, `GameBoyMusicTests`, and
`MasterSystemAudioConversionTests`) run against this frozen copy so later edits
to the samples cannot break them.
