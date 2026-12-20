# Saved Progress Sample

Sample Layer: `portable-sdk`

Build it for the Game Boy, the Master System, the Game Gear or the NES, every target with battery-backed cartridge RAM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out save.gb save.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out save.sms save.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out save.gg save.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out save.nes save.rcs
```

The game counts coins: A adds one, and the HUD row shows the count. Start saves
the game's `Progress`, a struct of its own, with `Save.Store(progress)`. Switch
the console off and on again and `Save.Load(ref progress)` gives the count back;
on a cartridge never saved to, or whose save is damaged, it answers false and
the game starts from zero. B forgets the save with `Save.Erase()`.

The game names no cartridge and no address. Because it calls `Save`, the build
selects a cartridge with battery-backed RAM (on the Game Boy, MBC1 with RAM and
a battery; on the Master System and the Game Gear, the Sega mapper with its
cartridge RAM; on the NES, the MMC3 with battery-backed PRG-RAM, which with the
target's four-screen nametables is no stock Nintendo board, though emulators and
flash cartridges run it), and the build report says so, with the bytes the game keeps, in its
`batteryRam` section:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out save.gb --build-report-out save.report.json save.rcs
```

An emulator keeps the cartridge RAM in a `.sav` file beside the ROM.
