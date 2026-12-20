# Runner lift cadence fixture

This fixture freezes the lift and throw gameplay and NES assets used by two
cadence replays: 60 idle, 90 Right, then 35 Right+B+A physical frames; and
120 idle followed by 600 Right frames. The longer replay checks that visible
camera movement stays bounded and gameplay advances on each displayed frame.
Runtime changes can thus be tested without later edits to the playable game
changing the acceptance input. Since November 2026 the game runs under
`Game.Run(ref game)` (`RunnerLiftGame`: `Start` registers `Camera.Follow`,
`Draw` presents, `Update` holds the gameplay) instead of its own loop, in the
same frame order; the cadence tests measured the same figures on both, and
under `Game.Run` the follow's settling at boot also ticks the music. The
running jump also exercises start offsets of zero through three frames to cover
different phases of column preparation.

For issue #1018, AprNes also replayed 59 through 63 idle frames, 90 Right
frames, then 35 Right+B+A frames. Across those 175 observed jump frames,
hardware scroll advanced by one or two pixels and gameplay advanced once per
frame. Traces of `$2000`, `$2004`, `$2005`, and `$2007` contained no writes
during active rendering and were not truncated. The deterministic replay also
checks for unexpected resets and unsafe PPU/OAM writes.
