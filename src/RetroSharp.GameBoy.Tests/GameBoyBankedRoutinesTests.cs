namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;
using Bank = RetroSharp.GameBoy.GameBoyRuntimeMemoryLayout.Banking;

/// <summary>
/// The runtime routines that leave bank 0 for a switchable bank (#3699), and the far call the rest of the program
/// enters them through.
/// </summary>
public sealed class GameBoyBankedRoutinesTests
{
    private const int BankSize = 0x4000;
    private const int HeaderSize = 0x150;           // GbBuilder offset 0 is ROM address $0150.
    private const int FixedPayload = BankSize - HeaderSize;
    private const ushort Stack = 0xD000;
    private const ushort EntrySnapshot = 0xC020;
    private const ushort ReturnSnapshot = 0xC028;
    private const ushort BanksInside = 0xC030;
    private const ushort BanksInNested = 0xC032;
    private const ushort BanksAfter = 0xC034;
    private const ushort Marker = 0xC036;

    // Code in bank 0 that runs for the program in bank 1 and has mapped bank 3, as a helper that reads banked data has,
    // far-calls a banked routine, in bank 2. The routine finds every register and the carry as the caller set them and
    // its own bank as both the visible and the flow bank; it calls a bank 0 helper that maps bank 3 and restores the
    // bank by the flow record, as the helpers that read data for the program do, and that far-calls a second banked
    // routine itself; and it answers in every register and the zero flag. Back in the caller the registers and the
    // flag are the routine's, bank 3 is mapped again and the flow bank is 1. The routine sits at $47xx, so a return
    // into the second byte of its address after the call, LD B,A, would show in B.
    [Fact]
    public void A_far_call_carries_every_register_and_flag_both_ways_and_restores_the_banks_it_was_called_with()
    {
        var builder = new GbBuilder();
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        builder.Emit(0x31, Stack & 0xFF, Stack >> 8); // LD SP,stack
        builder.LoadAImmediate(1);
        builder.StoreA(Bank.ProgramCurrentBank);
        builder.LoadAImmediate(3);
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.LoadBc(0x1122);
        builder.LoadDe(0x3344);
        builder.LoadHl(0x5566);
        builder.Emit(0x3E, 0x77);                   // LD A,$77
        builder.Emit(0x37);                         // SCF
        builder.CallBanked("routine");
        EmitSnapshot(builder, ReturnSnapshot);
        EmitStoreBanks(builder, BanksAfter);
        builder.Emit(0x3E, 0xAA);                   // LD A,$AA
        builder.StoreA(Marker);
        builder.Emit(0x18, 0xFE);                   // JR $

        builder.Label("helper");
        builder.LoadAImmediate(3);
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.CallBanked("nested");
        builder.LoadA(Bank.ProgramCurrentBank);
        GameBoyMbc1Banking.EmitSelectBankFromA(builder);
        builder.Emit(0xC9);                         // RET
        builder.Mbc1.EmitFarCallHelper();

        builder.BankedRoutine(() =>
        {
            builder.Label("nested");
            EmitStoreBanks(builder, BanksInNested);
            builder.Emit(0xC9);                     // RET
            builder.Emit(new byte[0x700]);
        });
        builder.BankedRoutine(() =>
        {
            builder.Label("routine");
            EmitSnapshot(builder, EntrySnapshot);
            EmitStoreBanks(builder, BanksInside);
            builder.JumpAbsolute(0xCD, "helper");   // CALL
            builder.LoadBc(0xA1A2);
            builder.LoadDe(0xA3A4);
            builder.LoadHl(0xA5A6);
            builder.Emit(0xAF);                     // XOR A: zero set, carry clear
            builder.Emit(0x3E, 0xA7);               // LD A,$A7
            builder.Emit(0xC9);                     // RET
        });
        builder.Mbc1.EmitContinuationHelper();
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Emit(new byte[BankSize - 6]);       // bank 1, so the routines start bank 2
        builder.Mbc1.EmitBankedRoutines();
        var rom = new byte[HeaderSize + FixedPayload + (BankSize * 3)];
        builder.Build().CopyTo(rom, HeaderSize);
        Assert.True(builder.TryLabelAddress("routine", out var routine) && routine >> 8 == 0x47, "The routine is no longer at $47xx.");
        rom[0x100] = 0xC3;                          // JP $0150
        rom[0x101] = 0x50;
        rom[0x102] = 0x01;
        rom[0x147] = 0x01;                          // MBC1
        rom[0x148] = 0x01;                          // 64 KiB, four banks

        var cpu = new GameBoyTestCpu(rom) { EnforceProgramBankCoherence = true };
        cpu.RunUntilWramEquals(Marker, 0xAA, maxInstructions: 10_000);

        // Each snapshot is L, H, E, D, C, B, F, A.
        Assert.Equal([0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x10, 0x77], Snapshot(cpu, EntrySnapshot));
        Assert.Equal([0xA6, 0xA5, 0xA4, 0xA3, 0xA2, 0xA1, 0x80, 0xA7], Snapshot(cpu, ReturnSnapshot));
        Assert.Equal((2, 2), (cpu.Wram(BanksInside), cpu.Wram(BanksInside + 1)));
        Assert.Equal((2, 2), (cpu.Wram(BanksInNested), cpu.Wram(BanksInNested + 1)));
        Assert.Equal((3, 1), (cpu.Wram(BanksAfter), cpu.Wram(BanksAfter + 1)));
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(Stack, cpu.StackPointer);
    }

    // Two named banked routine groups placed in different switchable banks (banks 2 and 3): a far call from bank 0
    // enters bank 2, which far-calls bank 3; every register, flag, bank record and stack pointer matches both ways
    // while program bank coherence is enforced.
    [Fact]
    public void A_far_call_reaches_banked_routine_groups_in_different_banks_and_restores_every_register_flag_and_bank()
    {
        var b = new GbBuilder();
        b.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        b.Emit(0x31, Stack & 0xFF, Stack >> 8);
        b.LoadAImmediate(1);
        b.StoreA(Bank.ProgramCurrentBank);
        b.LoadAImmediate(1);
        GameBoyMbc1Banking.EmitSelectBankFromA(b);
        b.LoadBc(0x1122);
        b.LoadDe(0x3344);
        b.LoadHl(0x5566);
        b.Emit(0x3E, 0x77);
        b.Emit(0x37);
        b.CallBanked("outer");
        EmitSnapshot(b, ReturnSnapshot);
        EmitStoreBanks(b, BanksAfter);
        b.Emit(0x3E, 0xAA);
        b.StoreA(Marker);
        b.Emit(0x18, 0xFE);
        b.Mbc1.EmitContinuationHelper();
        b.Mbc1.EmitFarCallHelper();
        b.BankedRoutine(() =>
        {
            b.Label("outer");
            EmitSnapshot(b, EntrySnapshot);
            EmitStoreBanks(b, BanksInside);
            b.CallBanked("inner");
            b.Emit(0xC9);
            b.Emit(new byte[0x2800]);         // > half a bank so the second group moves to bank 3
        }, group: "outer group");
        b.BankedRoutine(() =>
        {
            b.Label("inner");
            EmitStoreBanks(b, BanksInNested);
            b.LoadBc(0xA1A2);
            b.LoadDe(0xA3A4);
            b.LoadHl(0xA5A6);
            b.Emit(0xAF);                     // XOR A: zero set, carry clear
            b.Emit(0x3E, 0xA7);
            b.Emit(0xC9);
            b.Emit(new byte[0x2800]);
        }, group: "inner group");
        b.Emit(new byte[FixedPayload - b.Length]);
        b.Emit(new byte[BankSize - 6]);       // bank 1, so the groups start bank 2
        b.Mbc1.EmitBankedRoutines();
        var rom = new byte[HeaderSize + FixedPayload + (BankSize * 3)];
        b.Build().CopyTo(rom, HeaderSize);
        rom[0x100] = 0xC3;
        rom[0x101] = 0x50;
        rom[0x102] = 0x01;
        rom[0x147] = 0x01;
        rom[0x148] = 0x01;

        var cpu = new GameBoyTestCpu(rom) { EnforceProgramBankCoherence = true };
        cpu.RunUntilWramEquals(Marker, 0xAA, maxInstructions: 10_000);

        Assert.Equal([0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x10, 0x77], Snapshot(cpu, EntrySnapshot));
        Assert.Equal([0xA6, 0xA5, 0xA4, 0xA3, 0xA2, 0xA1, 0x80, 0xA7], Snapshot(cpu, ReturnSnapshot));
        Assert.Equal((2, 2), (cpu.Wram(BanksInside), cpu.Wram(BanksInside + 1)));
        Assert.Equal((3, 3), (cpu.Wram(BanksInNested), cpu.Wram(BanksInNested + 1)));
        Assert.Equal((1, 1), (cpu.Wram(BanksAfter), cpu.Wram(BanksAfter + 1)));
        Assert.Equal(1, cpu.CurrentRomBank);
        Assert.Equal(Stack, cpu.StackPointer);
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    // A banked routine that selected a ROM bank would map another bank over itself.
    [Fact]
    public void A_bank_selection_inside_a_banked_routine_fails_the_build()
    {
        var builder = new GbBuilder();
        builder.BankedRoutine(() => GameBoyMbc1Banking.EmitSelectBankFromA(builder));

        Assert.Throws<RetroSharp.Core.InternalCompilerError>(builder.Mbc1!.EmitBankedRoutines);
    }

    // The case of #3699 and #3720: samples/top-down-rooms with one HUD row, which did not fit bank 0. It builds with
    // room there (at least 6 KB of bank 0 free: a top-down game's runtime is not at the cliff), its collectible,
    // SetTile, and world-pack edge routines in switchable banks, and plays: the HUD row shows from the first picture,
    // the door of the hall leads to the field, the chest there opens when the hero touches it, and after going back to
    // the hall and into the field again it is still open, the HUD still there. The whole walk runs with the bank the
    // code executes in the one both bank records name.
    [Fact]
    public void A_top_down_game_with_a_hud_row_leaves_room_in_bank_0_and_plays_its_chest_and_doors()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-banked-routines-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var roomsSource = TestRepository.Path("samples/top-down-rooms");
        foreach (var file in Directory.GetFiles(roomsSource, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(directory, Path.GetRelativePath(roomsSource, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        File.Copy(TestRepository.Path("samples/hud/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        const string swordAsset = "SpriteAsset Sword = Sprite.Asset(\"assets/sprites/sword.png\", 16, 16);";
        const string activation = "Scene.Activate(Hall);";
        var sample = File.ReadAllText(TestRepository.Path("samples/top-down-rooms/src/main.rcs"));
        Assert.True(
            sample.Contains(swordAsset, StringComparison.Ordinal) && sample.Contains(activation, StringComparison.Ordinal),
            "samples/top-down-rooms no longer declares its sword or activates its hall as this test expects: it no longer adds its HUD row.");
        var source = sample
            .Replace(swordAsset, swordAsset + "\nFontAsset Ui = Font.Asset(\"font.png\", \"0123456789LINES\");", StringComparison.Ordinal)
            .Replace(activation, activation + " Hud.Print(Ui, 0, 0, \"LINES3\");", StringComparison.Ordinal);

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        var placement = build.Report.ProgramPlacement!;
        var free = GameBoyProgramPlacement.FixedBankCapacityBytes - placement.FixedResidentBytes!.Value;
        Assert.True(free >= 6144, $"Bank 0 has {free} bytes free of {GameBoyProgramPlacement.FixedBankCapacityBytes}; a top-down game with a HUD row keeps at least 6,144.");
        var banked = build.Report.CodeOwners.Where(owner => owner.Owner is "settile_set" or "collect_enqueue" or "worldpack_prepare_edge" or "worldpack_visual_edge_lookup").ToArray();
        Assert.True(
            banked.Length == 4 && banked.All(owner => owner.Bank >= 1),
            "The SetTile, enqueue, and world-pack edge routines are not all in a switchable bank: the test no longer plays routines that left bank 0.");

        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true, EnforceProgramBankCoherence = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        int Word(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);
        int World() => cpu.Wram(build.RamAddress("world activation.ActiveWorld"));
        void Frame()
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, "The game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), "A VRAM write reached the picture while it was drawn.");
        }

        // Holds the button until the condition holds, then lets the game settle with no button held.
        void Walk(string button, Func<bool> arrived, string what)
        {
            cpu.Held.Add(button);
            for (var frame = 0; !arrived(); frame++)
            {
                Assert.True(frame < 600, $"The hero did not reach {what} in 600 frames; x {Word("game.player.x")}, y {Word("game.player.y")}, world {World()}.");
                Frame();
            }

            cpu.Held.Clear();
            for (var frame = 0; frame < 30; frame++)
            {
                Frame();
            }
        }

        // The HUD row's pixels, the screen's last 8 rows.
        uint[] Hud() => [.. Enumerable.Range(0, 8 * 160).Select(pixel => cpu.BackgroundShade(pixel % 160, 136 + (pixel / 160)))];

        // The picture of the chest's cell, 16 pixels at world (320, 192), found from where the hero's sprites show him.
        uint[] Chest()
        {
            var sprites = GameBoyGameplayPerceptionTests.Sprites(cpu);
            var left = sprites.Min(sprite => sprite.X) + 320 - Word("game.player.x");
            var top = sprites.Min(sprite => sprite.Y) + 192 - Word("game.player.y");
            Assert.True(left is >= 0 and <= 144 && top is >= 0 and <= 120, $"The screen does not show the chest's cell whole, at {left}, {top}.");
            return [.. Enumerable.Range(0, 256).Select(pixel => cpu.BackgroundShade(left + (pixel % 16), top + (pixel / 16)))];
        }

        for (var frame = 0; frame < 60; frame++)
        {
            Frame();
        }

        var hall = World();
        var hud = Hud();
        Assert.True(hud.Distinct().Count() > 1, "The HUD row shows nothing.");

        Walk("right", () => World() != hall, "the hall's door");
        var field = World();
        Assert.Equal(hud, Hud());

        Walk("right", () => Word("game.player.x") >= 320, "the chest's column");
        Walk("up", () => Word("game.player.y") <= 224, "the row below the chest");
        var closed = Chest();
        Walk("up", () => Word("game.player.y") <= 206, "the chest");
        Walk("down", () => Word("game.player.y") >= 224, "the row below the chest");
        var open = Chest();
        Assert.NotEqual(closed, open);

        Walk("down", () => Word("game.player.y") >= 240, "the doors' row");
        // If RunPhysicalFrame ended right after Input.Poll latched "down", settling takes one more 2px step; nudge back.
        while (Word("game.player.y") > 240)
        {
            cpu.Held.Add("up");
            Frame();
            cpu.Held.Clear();
            Frame();
        }

        Walk("left", () => World() == hall, "the field's door to the hall");
        Walk("right", () => World() == field, "the hall's door again");
        Walk("right", () => Word("game.player.x") >= 320, "the chest's column");
        Walk("up", () => Word("game.player.y") <= 224, "the row below the chest");
        Assert.Equal(open, Chest());
        Assert.Equal(hud, Hud());
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    // A wide, short packed scene (320x14 hardware cells, 160x7 metatiles: packed camera, no column plane) compiled
    // with a banked program exercises the per-cell path across both banked world-pack groups (worldpack_prepare_edge
    // far-calling worldpack_visual_edge_lookup and worldpack_visual_edge_continue, which read expansion bytes through
    // bank 0). Every frame matches the authored scene with program-bank coherence and VBlank VRAM write enforcement
    // on, and every ROM bank write comes from bank 0.
    [Fact]
    public void A_banked_packed_scene_without_a_column_plane_scrolls_through_banked_worldpack_routines()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-banked-routines-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TopDownRoomsReference.CopyTo(directory);
        var fieldPath = Path.Combine(directory, "field.tmj");
        var shortWidePath = Path.Combine(directory, "short-wide.tmj");
        var map = JsonNode.Parse(File.ReadAllText(fieldPath))!;
        var sourceWidth = (int)map["width"]!;
        var cells = map["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        const int rows = 7; // 14 hardware rows (< 19 -> no compiled column plane)
        const int repeat = 4; // 80 * 4 = 320 hardware columns (> 255 -> packed camera)
        var tiled = Enumerable.Range(0, rows)
            .SelectMany(row => Enumerable.Range(0, sourceWidth * repeat).Select(col => cells[(row * sourceWidth) + (col % sourceWidth)]))
            .ToArray();
        map["width"] = sourceWidth * repeat;
        map["height"] = rows;
        map["layers"]![0]!["width"] = sourceWidth * repeat;
        map["layers"]![0]!["height"] = rows;
        map["layers"]![0]!["data"] = new JsonArray(tiled.Select(cell => (JsonNode)cell).ToArray());
        foreach (var layer in map["layers"]!.AsArray().Skip(1))
        {
            layer!["objects"] = new JsonArray();
        }

        File.WriteAllText(shortWidePath, map.ToJsonString());

        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                Video.Init();
                Scene.Load("short-wide.tmj");
                Camera.Init(320, 0, 14);
                i16 x = 0;
                u8 done = 0;
                while (true)
                {
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    if (x < 256)
                    {
                        x += 4;
                    }
                    else
                    {
                        done = 1;
                    }
                }
            }
            """;

        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: GameBoyBankCrossing.DataBanks);

        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        Assert.True(
            build.Report.Segments.All(segment => segment.Owner != "worldpack-column-plane:default"),
            "A compiled column plane was emitted; the test no longer exercises the per-cell banked world-pack path.");
        var banked = build.Report.CodeOwners.Where(owner => owner.Owner is "worldpack_prepare_edge" or "worldpack_visual_edge_lookup").ToArray();
        Assert.True(
            banked.Length == 2 && banked.All(owner => owner.Bank >= 1),
            "The world-pack edge preparation and visual lookup routines are not in switchable banks.");

        var image = program.LibraryImage;
        var columns = image.Columns.Map;
        var (mapWidth, mapHeight) = (image.FlagMapSize!.Value.Width, image.FlagMapSize.Value.Height);
        int TileAt(int x, int y)
        {
            var col = ((x % mapWidth) + mapWidth) % mapWidth;
            return y < 0 || y >= mapHeight ? 0 : columns[col][y];
        }

        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            LyReadsZeroWhileLcdOff = true,
            EnforceProgramBankCoherence = true,
        };
        cpu.SetIoRegister(0xFF40, 0x91);
        var doneAddress = build.Report.UserVariables.Single(variable => variable.Name == "done").Address;
        var pictures = 0;
        for (var frame = 0; cpu.Wram(doneAddress) == 0; frame++)
        {
            Assert.True(frame < 200, "The camera did not reach X = 256 in 200 frames.");
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, "The game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), "A VRAM write reached the picture while it was drawn.");
            if (GameBoyShownCamera.LcdOn(cpu))
            {
                GameBoyShownCamera.AssertScreenShowsScene(cpu, build, TileAt, $"short-wide frame {frame}");
                pictures++;
            }
        }

        Assert.True(pictures >= 60, $"Expected at least 60 displayed frames, observed {pictures}.");
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    // L, H, E, D, C, B, F and A as they are here, at the address on; only loads, a push and a pop, which change no flag.
    private static void EmitSnapshot(GbBuilder builder, ushort address)
    {
        builder.Emit(0xF5);                         // PUSH AF
        builder.StoreA((ushort)(address + 7));
        foreach (var (register, offset) in new[] { (0x7D, 0), (0x7C, 1), (0x7B, 2), (0x7A, 3), (0x79, 4), (0x78, 5) })
        {
            builder.Emit((byte)register);           // LD A,r
            builder.StoreA((ushort)(address + offset));
        }

        builder.Emit(0xE1);                         // POP HL: L = F
        builder.Emit(0x7D);                         // LD A,L
        builder.StoreA((ushort)(address + 6));
    }

    // The visible bank's record at the address, and the flow bank's after it.
    private static void EmitStoreBanks(GbBuilder builder, ushort address)
    {
        builder.LoadA(Bank.ActualVisibleBank);
        builder.StoreA(address);
        builder.LoadA(Bank.ProgramCurrentBank);
        builder.StoreA((ushort)(address + 1));
    }

    private static byte[] Snapshot(GameBoyTestCpu cpu, int address) =>
        [.. Enumerable.Range(address, 8).Select(at => cpu.Wram((ushort)at))];
}
