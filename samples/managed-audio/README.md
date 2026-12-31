# Managed audio

Sample Layer: `portable-sdk`

Start plays an original looping four-note pulse melody. A triggers a short pulse effect; B stops it. Start stops music; Select restarts it. Holding A produces one effect, and another press produces another. The sprite remains at (72,64).

The game declares resources and Play/Stop commands. Portable2D initializes used audio before Start and services it after Draw, before input and Update. Explicit manual Init/Update are incompatible with Game.Run; `validation/fixtures/portable2d-managed-game-v1/audio/manual.rcs` shows the same game with explicit control. Unused audio does not activate a service.

Assets live in samples/shared/managed-audio with supported GB/NES VGZ variants. Existing channel ownership and SFX restoration apply; no new mixing policy. See docs/ManagedGameCycle.md for physical waits and source diagnostics.

On the Master System the music and effects are transcoded to the PSG (ADR 0006), Start is Pause, and the pad has no Select: Select reads as never held (ADR 0008), so stopped music stays stopped there, and the compiler warns about it.

On Mega Drive the PSG plays both streams. The pad has no Select button, so restart the game to hear stopped music again.

Build its ROMs into `out/roms/samples/`: `python3 tools/roms/build_all.py managed-audio`.
