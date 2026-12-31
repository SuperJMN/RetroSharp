# Input Response Sample

Sample Layer: `portable-sdk`

Build the same input source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out input.gb input.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out input.nes input.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out input.sms input.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out input.gg input.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out input.gen input.rcs
```

Once per frame the program waits for VBlank, calls `Input.Poll()`, and updates
byte counters with the portable input queries:

- `Input.IsDown(Button.Right)` counts the frames Right is held.
- `Input.WasPressed(Button.A)` and `Input.WasReleased(Button.A)` count the edges
  of A.
- `Input.HoldTicks(Button.A)` keeps how many polls A has been held.
- `Input.WasPressed(Button.B)` counts the presses of B.
- `Input.IsDown` on Left, Up and Down counts the frames any of them is held.

The functional scenarios `validation/scenarios/input-response.{gb,nes,sms}.json`
drive the same input timeline on those three targets and expect the same counters on
the same frames, so the pad answers identically. On the Master System, A is button 2 and B is button
1; Start is the Pause button, reported as held for one poll per press; the pad
has no Select.
