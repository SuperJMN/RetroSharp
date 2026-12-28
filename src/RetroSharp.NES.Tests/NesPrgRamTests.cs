extern alias targetNes;

namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.TestSupport;
using Xunit;
using NesBuildReportProjection = targetNes::RetroSharp.NES.NesBuildReportProjection;

/// <summary>
/// NES 8 KiB cartridge PRG-RAM (<c>$6000-$7FFF</c>, #4234): automatic promotion when user storage or kept
/// text cells overflow internal 2 KiB RAM, NES 2.0 header without battery bit for volatile-only builds,
/// boot zeroing of volatile storage, clean partitioning and <c>$A001</c> policy beside battery-backed
/// <c>Save</c>, build/capacity reports, runtime ABI, and <see cref="SdkPluginLinkedOutput.Regions"/>.
/// </summary>
public sealed class NesPrgRamTests
{
    [Fact]
    public void Overflow_user_storage_promotes_to_mmc3_volatile_prg_ram_zeroes_at_boot_and_reports_regions()
    {
        // Two pools + arrays exceed the 407 B internal user RAM ceiling (222 B zero page + 185 B page 1).
        const string source = """
            import RetroSharp.Portable2D;

            struct Unit : IActor
            {
                i16 x;
                i16 y;
                i16 vx;
                i16 vy;
                u8 hp;
                u8 tag;
                bool live;

                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }

            void Main()
            {
                u8 zeroCheckBefore = 0;
                ActorSlots<Unit, 22> alpha;
                ActorSlots<Unit, 20> beta;
                u8 extra[200];

                // Uninitialized PRG-RAM storage must start at zero after boot even with power-on garbage.
                if (extra[0] != 0 || extra[199] != 0 || alpha.slots[21].hp != 0 || beta.slots[19].tag != 0)
                {
                    zeroCheckBefore = 1;
                }

                for (u8 i in 0..22)
                {
                    alpha.slots[i].x = (i16)i * 13 + 5;
                    alpha.slots[i].hp = i + 10;
                    alpha.slots[i].live = true;
                }

                for (u8 i in 0..20)
                {
                    beta.slots[i].y = (i16)i * 17 + 3;
                    beta.slots[i].tag = i + 40;
                    beta.slots[i].live = true;
                }

                for (u8 i in 0..200)
                {
                    extra[i] = i ^ 0x5A;
                }

                u8 mismatches = 0;
                u16 checksum = 0;
                for (u8 i in 0..22)
                {
                    if (alpha.slots[i].x != (i16)i * 13 + 5 || alpha.slots[i].hp != i + 10 || !alpha.slots[i].live)
                    {
                        mismatches += 1;
                    }

                    checksum += alpha.slots[i].hp;
                }

                for (u8 i in 0..20)
                {
                    if (beta.slots[i].y != (i16)i * 17 + 3 || beta.slots[i].tag != i + 40 || !beta.slots[i].live)
                    {
                        mismatches += 1;
                    }

                    checksum += beta.slots[i].tag;
                }

                for (u8 i in 0..200)
                {
                    if (extra[i] != (u8)(i ^ 0x5A))
                    {
                        mismatches += 1;
                    }
                }

                u8 done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        // NES 2.0 header: mapper 4 + four-screen, NO battery bit ($48), NES 2.0 id ($08), 8 KiB volatile PRG-RAM ($07).
        Assert.Equal(0x48, build.Rom[6]);
        Assert.Equal(0x08, build.Rom[7]);
        Assert.Equal(0x07, build.Rom[10]);

        var varsByName = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        Assert.InRange(varsByName["alpha.slots[0].x"].Address, 0x6000, 0x7FFF);
        Assert.InRange(varsByName["beta.slots[0].y"].Address, 0x6000, 0x7FFF);
        Assert.InRange(varsByName["extra[0]"].Address, 0x6000, 0x7FFF);
        Assert.InRange(varsByName["extra[199]"].Address, 0x6000, 0x7FFF);
        // Hot scalars stay in zero page ($0000-$00F7).
        Assert.True(NesRuntimeMemoryLayout.UserLocals.Contains(varsByName["done"].Address));

        // Build report exposes prgRam section without batteryRam.
        using var reportJson = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        Assert.False(reportJson.RootElement.TryGetProperty("batteryRam", out _));
        var prgRam = reportJson.RootElement.GetProperty("prgRam");
        Assert.Equal("mmc3+prg-ram", prgRam.GetProperty("cartridge").GetString());
        Assert.Equal(8192, prgRam.GetProperty("bytes").GetInt32());
        Assert.False(prgRam.GetProperty("batteryBacked").GetBoolean());
        var reason = prgRam.GetProperty("reason").GetString()!;
        Assert.StartsWith("User storage overflows", reason, StringComparison.Ordinal);
        var userStorageRegion = Assert.Single(
            prgRam.GetProperty("regions").EnumerateArray(),
            r => r.GetProperty("name").GetString() == "user-storage");
        Assert.Equal(0x6000, userStorageRegion.GetProperty("start").GetInt32());
        Assert.Equal(8192, userStorageRegion.GetProperty("bytes").GetInt32());

        // Capacity report reflects the 8 KiB PRG-RAM user-storage region and includes the PRG-RAM note.
        var capacity = NesCapacityReportProjection.Create(build);
        Assert.Equal(8192, capacity.UserStorage!.CapacityBytes);
        Assert.True(capacity.UserStorage.UsedBytes > 600);
        Assert.Equal(8192 - capacity.UserStorage.UsedBytes, capacity.UserStorage.HeadroomBytes);
        Assert.Contains(reason, capacity.Notes);

        // Plugin regions expose both RAM ($0000, 2 KiB) and PRG-RAM ($6000, 8 KiB).
        Assert.Contains(
            build.Report.RuntimeRegions,
            region => region.Name == "PrgRam.UserStorage" && region.Start == 0x6000 && region.Length == 8192);

        // Execute with power-on garbage in RAM + PRG-RAM to verify boot zeroing and $A001 enable.
        var run = NesCodegenRun.Run(build, powerOnRam: 0xAA);
        Assert.Null(run.Machine.Battery);
        Assert.Equal([0x80], run.Machine.PrgRamProtectWrites.Select(w => (int)w.Value));
        // sum(10..31) + sum(40..59) = 451 + 990 = 1441
        run.AssertValues("zeroCheckBefore=0 mismatches=0 checksum=1441");
        Assert.Equal(1, run.Machine.ResetCount);
    }

    [Fact]
    public void Save_and_prg_ram_user_storage_coexist_partitioned_across_power_cycles()
    {
        // Both large user-storage (> 330 B, so Progress and pools live in $6800-$7FFF) AND Save.Store/Load!
        const string source = """
            import RetroSharp.Portable2D;

            struct Progress
            {
                u8 hearts;
                u16 gems;
                u8 flags[250];
                u8 tail[20];
            }

            void Main()
            {
                u8 volatileZeroed = 1;
                u8 workBuffer[250];
                u8 secondBuffer[200];
                Progress progress;

                if (workBuffer[0] != 0 || workBuffer[249] != 0 || secondBuffer[199] != 0)
                {
                    volatileZeroed = 0;
                }

                // Write volatile work RAM before Save.Load / Save.Store to verify they never collide.
                workBuffer[0] = 0x3C;
                workBuffer[249] = 0xC3;
                secondBuffer[199] = 0x77;

                progress.hearts = 1;
                bool loaded = Save.Load(ref progress);
                u8 loadedHearts = progress.hearts;
                u16 loadedGems = progress.gems;
                u8 loadedFlag = progress.flags[7];
                u8 loadedTail = progress.tail[15];

                if (!loaded)
                {
                    progress.hearts = 4;
                    progress.gems = 450;
                    progress.flags[7] = 9;
                    progress.tail[15] = 0x5B;
                    Save.Store(progress);
                }
                else if (progress.hearts == 4)
                {
                    progress.hearts = 8;
                    progress.gems = 1200;
                    progress.flags[7] = 21;
                    progress.tail[15] = 0xA4;
                    Save.Store(progress);
                }

                u8 workOk = workBuffer[0] == 0x3C && workBuffer[249] == 0xC3 && secondBuffer[199] == 0x77 ? 1 : 0;
                u8 done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        // NES 2.0 header: mapper 4 + four-screen + battery ($4A), NES 2.0 ($08), 8 KiB battery PRG-NVRAM ($70).
        Assert.Equal(0x4A, build.Rom[6]);
        Assert.Equal(0x08, build.Rom[7]);
        Assert.Equal(0x70, build.Rom[10]);

        var varsByName = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        // Volatile user-storage starts at $6800 (after the 2 KiB $6000-$67FF Save partition).
        Assert.InRange(varsByName["workBuffer[0]"].Address, 0x6800, 0x7FFF);
        Assert.InRange(varsByName["secondBuffer[199]"].Address, 0x6800, 0x7FFF);
        Assert.InRange(varsByName["progress.flags[0]"].Address, 0x6800, 0x7FFF);
        Assert.InRange(varsByName["progress.tail[15]"].Address, 0x6800, 0x7FFF);

        using var reportJson = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        var batteryRam = reportJson.RootElement.GetProperty("batteryRam");
        Assert.Equal(2048, batteryRam.GetProperty("bytes").GetInt32());
        var prgRam = reportJson.RootElement.GetProperty("prgRam");
        Assert.True(prgRam.GetProperty("batteryBacked").GetBoolean());
        var prgRegions = prgRam.GetProperty("regions").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => (r.GetProperty("start").GetInt32(), r.GetProperty("bytes").GetInt32()));
        Assert.Equal((0x6000, 2048), prgRegions["save"]);
        Assert.Equal((0x6800, 6144), prgRegions["user-storage"]);
        Assert.Contains(build.Report.RuntimeRegions, region => region.Name == "PrgRam.Save" && region.Start == 0x6000 && region.Length == 2048);
        Assert.Contains(build.Report.RuntimeRegions, region => region.Name == "PrgRam.UserStorage" && region.Start == 0x6800 && region.Length == 6144);

        var capacity = NesCapacityReportProjection.Create(build);
        Assert.Equal(6144, capacity.UserStorage!.CapacityBytes);

        // Run 1: fresh cartridge (no save). Volatile work RAM is zeroed at boot, Save.Store writes Copy 1 ($6000-$63FF, spanning > 1 page).
        var targetBuild = NesUnderTest.Of(build);
        var first = NesUnderTest.Instance.Run(targetBuild);
        var firstCpu = NesUnderTest.Cpu(first);
        firstCpu.FillRamAtPowerOn(0xAA);
        first.RunUntil("done", 1);
        first.AssertValues("volatileZeroed=1 workOk=1 loaded=0 loadedHearts=1 loadedGems=0 loadedFlag=0 loadedTail=0");
        // $A001 enabled ($80) at bootstrap and never disabled or write-protected.
        Assert.Equal([0x80], firstCpu.PrgRamProtectWrites.Select(w => (int)w.Value));

        // Run 2: power cycle keeping battery. Volatile work RAM ($6800-$7FFF) is zeroed at boot while Copy 1 survives;
        // Save.Store then writes Copy 2 ($6400-$67FF, spanning > 1 page).
        var second = NesUnderTest.Instance.Run(targetBuild, first.Battery!);
        second.RunUntil("done", 1);
        second.AssertValues("volatileZeroed=1 workOk=1 loaded=1 loadedHearts=4 loadedGems=450 loadedFlag=9 loadedTail=91");

        // Run 3: power cycle again — Copy 2 loads cleanly across the page boundary!
        var third = NesUnderTest.Instance.Run(targetBuild, second.Battery!);
        third.RunUntil("done", 1);
        third.AssertValues("volatileZeroed=1 workOk=1 loaded=1 loadedHearts=8 loadedGems=1200 loadedFlag=21 loadedTail=164");
        Assert.Equal(0, first.Resets + second.Resets + third.Resets);
    }

    [Fact]
    public void Save_beside_prg_ram_allows_1018_bytes_per_copy_and_refuses_1019_explaining_the_partition()
    {
        static string SaveProgram(int tailBytes) => $$"""
            import RetroSharp.Portable2D;

            struct SizedSave
            {
                u8 p1[250];
                u8 p2[250];
                u8 p3[250];
                u8 p4[250];
                u8 tail[{{tailBytes}}];
            }

            void Main()
            {
                SizedSave save;
                Save.Store(save);
                while (true) { }
            }
            """;

        // 1,018 bytes + 6-byte Save header = 1,024 bytes per copy (exact fit in 2,048 B shared Save partition).
        var fits = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(SaveProgram(18));
        Assert.Equal(2048, fits.Report.BatteryRam!.Cartridge.Bytes);

        // 1,019 bytes + 6-byte Save header = 1,025 bytes: fails RS3302 explaining the 8,192 B PRG-RAM partition.
        var error = DiagnosticAssert.ThrowsCode(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(SaveProgram(19)),
            DiagnosticCodes.ResourceLimitExceeded);
        Assert.Contains("8192 bytes of PRG-RAM", error.Message, StringComparison.Ordinal);
        Assert.Contains("keeps 2048 bytes for the save", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Kept_text_cells_overflowing_the_work_ram_spill_to_prg_ram_and_render()
    {
        // Five scene rows of text, the copy Scene.Cover keeps of them, a 1-row HUD and its page-HUD copy keep more cells
        // than the 616-byte text-cells limit leaves past the page's column slot, so they spill to PRG-RAM.
        var directory = TestRepository.Directory("samples/pause-screen");
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 frame = 0;
                Video.Init();
                Hud.Print(Ui, 0, 0, "HP 3");
                while (true)
                {
                    frame += 1;
                    if (frame == 5)
                    {
                        Text.Print(Ui, 2, 2, "SCENE TEXT ROW ONE FILLS IT");
                        Text.Print(Ui, 2, 3, "SCENE TEXT ROW TWO FILLS IT");
                        Text.Print(Ui, 2, 4, "SCENE TEXT ROW THREE FILLS");
                        Text.Print(Ui, 2, 5, "SCENE TEXT ROW FOUR FILLS");
                        Text.Print(Ui, 2, 6, "SCENE TEXT ROW FIVE FILLS");
                    }
                    if (frame == 30)
                    {
                        Scene.Cover(6, hud: true);
                        Text.Print(Ui, 2, 24, "DIALOGUE LINE ONE");
                        Text.Print(Ui, 2, 25, "DIALOGUE LINE TWO");
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);

        Assert.Equal(0x48, build.Rom[6]);
        Assert.Equal(0x08, build.Rom[7]);
        Assert.Equal(0x07, build.Rom[10]);

        using var reportJson = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        var prgRam = reportJson.RootElement.GetProperty("prgRam");
        Assert.StartsWith("RAM block RetroSharp.Portable2D.text_cells overflows", prgRam.GetProperty("reason").GetString()!, StringComparison.Ordinal);
        var prgRegions = prgRam.GetProperty("regions").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => (r.GetProperty("start").GetInt32(), r.GetProperty("bytes").GetInt32()));
        var cells = Assert.Single(build.Report.Libraries.Ram, block => block.Name == "text_cells");
        Assert.Equal(("RetroSharp.Portable2D", "PRG-RAM", 0x6000), (cells.Library, cells.MemoryClass, (int)cells.Address));
        Assert.Equal((0x6000, cells.Bytes), prgRegions["text_cells"]);
        Assert.Equal((cells.EndExclusive, 0x8000 - cells.EndExclusive), prgRegions["user-storage"]);
        Assert.Contains(build.Report.RuntimeRegions, region => region.Name == "PrgRam.RetroSharp.Portable2D.text_cells" && region.Start == 0x6000);

        // Run the ROM and verify the dialogue text actually renders into nametable 0 and stays video-safe.
        var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
        var cpu = NesUnderTest.Cpu(run);
        cpu.FillRamAtPowerOn(0xAA);
        run.RunFrames(90);
        Assert.Equal(0, run.Resets);
        Assert.Null(cpu.Battery);
        Assert.Equal([0x80], cpu.PrgRamProtectWrites.Select(w => (int)w.Value));
        run.AssertVideoSafe();

        var font = Assert.Single(build.Report.Fonts);
        byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
        const string lineOne = "DIALOGUE LINE ONE";
        const string lineTwo = "DIALOGUE LINE TWO";
        Assert.Equal(
            lineOne.Select(Glyph).ToArray(),
            Enumerable.Range(0, lineOne.Length).Select(col => cpu.PpuVram((ushort)(0x2000 + (24 * 32) + 2 + col))).ToArray());
        Assert.Equal(
            lineTwo.Select(Glyph).ToArray(),
            Enumerable.Range(0, lineTwo.Length).Select(col => cpu.PpuVram((ushort)(0x2000 + (25 * 32) + 2 + col))).ToArray());
    }

    [Fact]
    public void Save_overflow_user_storage_and_spilled_text_cells_partition_prg_ram_cleanly()
    {
        var directory = TestRepository.Directory("samples/pause-screen");
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            struct Slot
            {
                u8 stage;
                u16 score;
            }

            void Main()
            {
                u8 work[250];
                u8 work2[200];
                Slot slot;
                work[0] = 1;
                work2[0] = 2;
                Save.Load(ref slot);
                slot.stage += 1;
                Save.Store(slot);
                u8 frame = 0;
                Video.Init();
                Hud.Print(Ui, 0, 0, "HP 3");
                while (true)
                {
                    frame += 1;
                    if (frame == 10)
                    {
                        Scene.Cover(6, hud: true);
                        Text.Print(Ui, 2, 24, "SAVED AND SPILLED");
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);

        Assert.Equal(0x4A, build.Rom[6]);
        Assert.Equal(0x08, build.Rom[7]);
        Assert.Equal(0x70, build.Rom[10]);

        using var reportJson = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        var prgRam = reportJson.RootElement.GetProperty("prgRam");
        Assert.True(prgRam.GetProperty("batteryBacked").GetBoolean());
        Assert.StartsWith("RAM block RetroSharp.Portable2D.text_cells overflows", prgRam.GetProperty("reason").GetString()!, StringComparison.Ordinal);
        var prgRegions = prgRam.GetProperty("regions").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => (r.GetProperty("start").GetInt32(), r.GetProperty("bytes").GetInt32()));
        Assert.Equal((0x6000, 2048), prgRegions["save"]);
        Assert.Equal(0x6800, prgRegions["text_cells"].Item1);
        Assert.Equal(prgRegions["text_cells"].Item1 + prgRegions["text_cells"].Item2, prgRegions["user-storage"].Item1);
        Assert.Equal(0x8000, prgRegions["user-storage"].Item1 + prgRegions["user-storage"].Item2);
        Assert.Equal(8192, prgRegions.Values.Sum(r => r.Item2));
    }

    [Fact]
    public void Scene_cover_copy_overflowing_the_work_ram_spills_to_prg_ram_and_restores_prints()
    {
        // Seven scene rows of text fit the 616-byte text-cells limit past the page's column slot alone, but not with the
        // copy Scene.Cover keeps of them: spilling to PRG-RAM keeps the copy and restores the scene's prints on Scene.Uncover.
        var directory = TestRepository.Directory("samples/pause-screen");
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 frame = 0;
                Video.Init();
                while (true)
                {
                    frame += 1;
                    if (frame == 5)
                    {
                        Text.Print(Ui, 2, 2, "SCENE ROW ONE TEXT!!");
                        Text.Print(Ui, 2, 3, "SCENE ROW TWO TEXT!!");
                        Text.Print(Ui, 2, 4, "SCENE ROW THREE TEXT");
                        Text.Print(Ui, 2, 5, "SCENE ROW FOUR TEXT FILLS IT");
                        Text.Print(Ui, 2, 6, "SCENE ROW FIVE TEXT FILLS IT");
                        Text.Print(Ui, 2, 7, "SCENE ROW SIX TEXT FILLS IT");
                        Text.Print(Ui, 2, 8, "SCENE ROW SEVEN TEXT FILLS");
                    }
                    if (frame == 25)
                    {
                        Scene.Cover();
                        Text.Print(Ui, 2, 2, "COVERED PAGE TEXT!!!");
                    }
                    if (frame == 50)
                    {
                        Scene.Uncover();
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);

        Assert.NotNull(build.Report.PrgRam);
        Assert.Equal(0x48, build.Rom[6]);
        Assert.Equal(0x08, build.Rom[7]);
        Assert.Equal(0x07, build.Rom[10]);

        var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
        var cpu = NesUnderTest.Cpu(run);
        cpu.FillRamAtPowerOn(0xAA);
        run.RunFrames(90);
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();

        var font = Assert.Single(build.Report.Fonts);
        byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
        const string expectedRow = "SCENE ROW ONE TEXT!!";
        Assert.Equal(
            expectedRow.Select(Glyph).ToArray(),
            Enumerable.Range(0, expectedRow.Length).Select(col => cpu.PpuVram((ushort)(0x2000 + (2 * 32) + 2 + col))).ToArray());
    }

    [Fact]
    public void Extended_fallback_into_zero_page_then_temporary_overflow_promotes_to_prg_ram()
    {
        // big[200] exceeds page-1 user-storage (185 B) and falls back into zero page; Work()'s 100 B temporary then
        // overflows 222 B zero page. Promoting to PRG-RAM moves big[200] to $6000 so Work()'s temporary fits zero page.
        const string source = """
            u8 Work(u8 seed)
            {
                u8 t[100];
                t[0] = seed;
                t[99] = seed + 3;
                return t[0] + t[99];
            }

            void Main()
            {
                u8 big[200];
                big[0] = 5;
                big[199] = Work(big[0]);
                u8 result = big[199];
                u8 done = 1;
                while (true) { }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);

        Assert.NotNull(build.Report.PrgRam);
        Assert.InRange(build.Report.UserVariables.Single(v => v.Name == "big[0]").Address, 0x6000, 0x7FFF);
        NesCodegenRun.Run(build, powerOnRam: 0xAA).AssertValues("result=13");
    }

    [Fact]
    public void Plugin_sidecar_resolves_tracked_storage_in_prg_ram_with_ram_and_prg_ram_regions()
    {
        const string source = """
            struct Mailbox
            {
                u8 magic;
                u16 tick;
                u8 payload[250];
            }

            static class GameState
            {
                static u8 zeroPageFlag;
                static Mailbox mailbox;
                static u8 extra[200];
            }

            void Main()
            {
                GameState.zeroPageFlag = 7;
                GameState.mailbox.magic = 0xA5;
                GameState.mailbox.tick = 1234;
                GameState.mailbox.payload[0] = 42;
                GameState.extra[0] = 1;
                u8 done = 1;
                while (true) { }
            }
            """;

        IReadOnlyList<SdkPluginMemoryRegion>? seenRegions = null;
        SdkPluginLinkedStorage? seenMailbox = null;
        SdkPluginLinkedStorage? seenFlag = null;

        var plugin = new SdkPluginDescriptor(
            Id: "Tests.NesPrgRam",
            Version: "1.0.0",
            RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
            SourcePackage: new SdkPluginSourcePackageDescriptor("Tests.NesPrgRam", ""),
            ResourceDeclarations: [],
            Operations: [],
            Capabilities: [],
            Validators: [],
            TargetLoweringHooks: [],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers:
            [
                new SdkPluginProgramAnalyzer("Tests.NesPrgRam.Emit", analysis =>
                {
                    var gameState = analysis.View.Find("GameState").Single();
                    var mailbox = analysis.TrackStorage(new SdkPluginFieldPath(gameState.Members.Single(m => m.Name == "mailbox"), [], false));
                    var flag = analysis.TrackStorage(new SdkPluginFieldPath(gameState.Members.Single(m => m.Name == "zeroPageFlag"), [], false));
                    analysis.DeclareSidecar(".probe.json", linked =>
                    {
                        seenRegions = linked.Regions;
                        seenMailbox = linked.Resolve(mailbox);
                        seenFlag = linked.Resolve(flag);
                        return SdkPluginSidecar.OfText("{}");
                    });
                }),
            ]);

        var build = NesUnderTest.Instance.Build(source, plugins: new SdkPluginRegistry([plugin]));

        Assert.Equal(
            [
                new SdkPluginMemoryRegion("RAM", 0x0000, 0x0800),
                new SdkPluginMemoryRegion("PRG-RAM", 0x6000, 0x2000),
            ],
            seenRegions);
        Assert.Equal("RAM", seenFlag!.Region!.Name);
        Assert.InRange(seenFlag.Address!.Value, 0x0000, 0x00F7);
        Assert.Equal("PRG-RAM", seenMailbox!.Field("payload")!.Region!.Name);
        Assert.InRange(seenMailbox.Field("payload")!.Address!.Value, 0x6000, 0x7FFF);

        var run = NesUnderTest.Instance.Run(build);
        run.RunUntil("done", 1);
        Assert.Equal(0xA5, run.ByteAt(seenMailbox.Field("magic")!.Address!.Value));
        Assert.Equal(42, run.ByteAt(seenMailbox.Field("payload")!.Address!.Value));
        Assert.Equal(7, run.ByteAt(seenFlag.Address!.Value));

        // Save-only builds that fit internal RAM keep iNES 1.0 ($4A/$00/$00), omit prgRam, and expose only RAM in Regions.
        IReadOnlyList<SdkPluginMemoryRegion>? saveOnlyRegions = null;
        var saveOnlyPlugin = new SdkPluginDescriptor(
            Id: "Tests.NesSaveOnly",
            Version: "1.0.0",
            RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
            SourcePackage: new SdkPluginSourcePackageDescriptor("Tests.NesSaveOnly", ""),
            ResourceDeclarations: [],
            Operations: [],
            Capabilities: [],
            Validators: [],
            TargetLoweringHooks: [],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers:
            [
                new SdkPluginProgramAnalyzer("Tests.NesSaveOnly.Emit", analysis =>
                {
                    analysis.DeclareSidecar(".save.json", linked =>
                    {
                        saveOnlyRegions = linked.Regions;
                        return SdkPluginSidecar.OfText("{}");
                    });
                }),
            ]);
        const string saveOnlySource = """
            import RetroSharp.Portable2D;
            struct SmallSave { u8 level; }
            void Main()
            {
                SmallSave s;
                s.level = 1;
                Save.Store(s);
                while (true) { }
            }
            """;
        var saveOnly = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(saveOnlySource, sdkPluginRegistry: new SdkPluginRegistry([saveOnlyPlugin]));
        _ = NesUnderTest.Of(saveOnly);
        Assert.Equal(0x4A, saveOnly.Rom[6]);
        Assert.Equal(0x00, saveOnly.Rom[7]);
        Assert.Equal(0x00, saveOnly.Rom[10]);
        Assert.Null(saveOnly.Report.PrgRam);
        Assert.Equal([new SdkPluginMemoryRegion("RAM", 0x0000, 0x0800)], saveOnlyRegions);
    }

    [Fact]
    public void Temporary_overflow_in_user_locals_does_not_promote_to_prg_ram()
    {
        var source = $$"""
            void OverflowLocals()
            {
                u8 temp[{{NesRuntimeMemoryLayout.UserLocals.Length + 1}}];
                temp[0] = 1;
            }

            void Main()
            {
                u8 buf[16];
                buf[0] = 1;
                OverflowLocals();
                u8 done = buf[0];
            }
            """;

        var error = Assert.Throws<CapacityExceededException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source));

        Assert.Equal(CapacityResources.UserLocalsName, error.Resource);
        Assert.Equal(NesRuntimeMemoryLayout.UserLocals.Length, error.Capacity);
        Assert.True(error.Requested > NesRuntimeMemoryLayout.UserLocals.Length);
        // Free bytes in the breakdown reflect the internal 117 B user-storage (not 8 KiB PRG-RAM).
        Assert.True(error.UserStorage!.FreeBytes <= NesRuntimeMemoryLayout.UserStorage.Length);
    }

    [Fact]
    public void Kept_text_cells_past_256_spill_to_prg_ram_and_cover_dynamic_crossing_drop_and_saved_prints()
    {
        // Packed scrolling scene (zone.tmj 80x56, 408 B staging) + 1-row MMC3-split HUD (64 cells)
        // + Scene.Cover(hud: true) (64 PageHud cells) + playfield rows 0..6 (224 cells), row 7 cols 0..27 (28 cells),
        // row 8 cols 0..31 (32 cells) => 412 kept cells (> 256) and 348 PageTextCells/SavedCount (> 256).
        // Exercises 16-bit slot indexing across:
        // - a single dynamic Text.Print run crossing slot 255 -> 256 (row 8 cols 0..7 = slots 252..259),
        // - Tilemap.Set dropping a kept cell at slot >= 256 (slots 256..257),
        // - Scene.Cover(rows, hud: true) and whole-page Scene.Cover(hud: true) saving and restoring scene prints at slot >= 256,
        // - runtime Text.Print on HUD row 28 (nes_text_at_page 16-bit HudFirst compare & PageHudCells subtract),
        // - Hud.Print updating HUD row 0 (slot >= 348) while covered and restoring it into the MMC3 split on Scene.Uncover().
        var directory = TestRepository.Directory("samples/pause-screen");
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
            FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            enum TileKind { None, Chest, Bush, Heart, Gem }

            void Main()
            {
                u8 frame = 0;
                i16 x = 0;
                Video.Init();
                Scene.BeginActivate(Zone);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Hud.Print(Ui, 1, 0, "HP 9");
                while (true)
                {
                    frame += 1;
                    if (frame == 10)
                    {
                        // Rows 0..6: 7 * 32 = 224 cells (slots 0..223).
                        Text.Print(Ui, x, 0, "A");
                        Text.Print(Ui, x, 1, "A");
                        Text.Print(Ui, x, 2, "A");
                        Text.Print(Ui, x, 3, "A");
                        Text.Print(Ui, x, 4, "A");
                        Text.Print(Ui, x, 5, "A");
                        Text.Print(Ui, x, 6, "A");
                        // Row 7 cols 0..27: 28 cells (slots 224..251).
                        Text.Print(Ui, 0, 7, "A");
                        Text.Print(Ui, 27, 7, "B");
                        // Row 8 starts at slot 252: "CROSSING" spans slots 252..259, crossing 255 -> 256 in one run.
                        i16 c8 = 0;
                        Text.Print(Ui, c8, 8, "CROSSING");
                        // Tilemap.Set(2, 4, 250) on the 16x16 scene writes blank tile 0 to (4,8) and (5,8) = slots 256 and 257, dropping them.
                        Tilemap.Set(2, 4, 250);
                    }

                    if (frame == 40)
                    {
                        Scene.Cover(rows: 4, hud: true);
                        i16 c28 = 2;
                        Text.Print(Ui, c28, 28, "OVER HUD ROW");
                        Hud.Print(Ui, 1, 0, "HP 8");
                    }

                    if (frame == 110)
                    {
                        Scene.Cover(hud: true);
                    }

                    if (frame == 135)
                    {
                        Scene.Uncover();
                    }

                    Camera.SetPosition(x, x);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        Assert.NotNull(build.Report.PrgRam);
        var textSlot = Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
        Assert.InRange(textSlot.Address, 0x6000, 0x7FFF);
        Assert.StartsWith("the 412 cells ", textSlot.Reason, StringComparison.Ordinal);
        // Header (4 B: Changed + 2-byte Cursor + HudPage) + 412 kept cells + 348 saved scene cells, 2 B each = 1,524 B.
        Assert.Equal(4 + ((412 + 348) * 2), textSlot.Bytes);

        var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
        var cpu = NesUnderTest.Cpu(run);
        cpu.FillRamAtPowerOn(0xAA);
        var font = Assert.Single(build.Report.Fonts);
        byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
        byte[] RowTiles(int row, int col, int length, ushort nametable = 0x2000) =>
            Enumerable.Range(0, length).Select(i => cpu.PpuVram((ushort)(nametable + (row * 32) + col + i))).ToArray();

        // Capture the scene's original tiles at (4, 8)..(5, 8) once activation finishes and before frame 10 prints.
        var bootFrame = 0;
        while (!run.DisplayOn && bootFrame < 200)
        {
            bootFrame++;
            run.RunFrames(bootFrame);
        }
        Assert.True(run.DisplayOn);
        var sceneTiles = RowTiles(8, 4, 2);
        Assert.NotEqual(new byte[] { 0, 0 }, sceneTiles);

        // After initial prints drain: "CROS" (slots 252..255) and "NG" (slots 258..259) show across the 255->256
        // boundary, while slots 256..257 show blank tile 0 from Tilemap.Set(2, 4, 250) (not 'S'/'I').
        run.RunFrames(bootFrame + 38);
        byte[] expectedAfterDrop = [.."CROS".Select(Glyph), 0, 0, .."NG".Select(Glyph)];
        Assert.Equal(expectedAfterDrop, RowTiles(8, 0, 8));

        // While covered by the box: nametable 0 row 28 shows "OVER HUD ROW" (not "HP 8").
        run.RunFrames(bootFrame + 100);
        Assert.Equal("OVER HUD ROW".Select(Glyph).ToArray(), RowTiles(28, 2, 12));

        // While covered by the whole page: row 8 is blanked.
        run.RunFrames(bootFrame + 130);
        Assert.All(RowTiles(8, 0, 8), tile => Assert.Equal(0, tile));

        // After uncover: scene print crossing 255->256 (with dropped slots 256..257 still forgotten) AND
        // updated HUD row in the MMC3 split (zone.tmj is 56 rows -> split starts at ring row 58 = $2800 row 28)
        // are both restored via SavedTiles/SavedFlags, EmitPatchScenePrints, and nes_page_write_hud.
        run.RunFrames(bootFrame + 210);
        byte[] expectedAfterUncover = [.."CROS".Select(Glyph), ..sceneTiles, .."NG".Select(Glyph)];
        Assert.Equal(expectedAfterUncover, RowTiles(8, 0, 8));
        Assert.Equal("HP 8".Select(Glyph).ToArray(), RowTiles(28, 1, 4, nametable: 0x2800));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Hud_taller_than_256_cells_compiles_and_restores_across_cover_on_nes()
    {
        // 9-row HUD (rows 20..28 + overscan row 29 = 320 HUD cells > 256) with Scene.Cover(hud: true) => 640 kept cells.
        var directory = TestRepository.Directory("samples/shared/emberwick/assets/fonts");
        const string source = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void Main()
            {
                u8 frame = 0;
                Video.Init();
                Video.Present();
                Hud.Print(Ui, 1, 0, "HUD TOP");
                Hud.Print(Ui, 1, 8, "HUD BOT");
                while (true)
                {
                    frame += 1;
                    if (frame == 70)
                    {
                        Scene.Cover(hud: true);
                        Text.Print(Ui, 1, 28, "PAGE BOT");
                    }
                    else if (frame == 110)
                    {
                        // Turning from hud: true to hud: false calls nes_page_write_hud across >256 HUD bytes.
                        Scene.Cover(hud: false);
                    }
                    else if (frame == 140)
                    {
                        Scene.Uncover();
                    }

                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        Assert.NotNull(build.Report.PrgRam);
        var textSlot = Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
        Assert.InRange(textSlot.Address, 0x6000, 0x7FFF);
        Assert.StartsWith("the 640 cells ", textSlot.Reason, StringComparison.Ordinal);
        Assert.Equal(4 + (640 * 2), textSlot.Bytes);

        var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
        var cpu = NesUnderTest.Cpu(run);
        var font = Assert.Single(build.Report.Fonts);
        byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
        byte[] RowTiles(int row, int col, int length) =>
            Enumerable.Range(0, length).Select(i => cpu.PpuVram((ushort)(0x2000 + (row * 32) + col + i))).ToArray();

        run.RunFrames(65);
        Assert.Equal("HUD TOP".Select(Glyph).ToArray(), RowTiles(20, 1, 7));
        Assert.Equal("HUD BOT".Select(Glyph).ToArray(), RowTiles(28, 1, 7));

        run.RunFrames(105);
        Assert.Equal("PAGE BOT".Select(Glyph).ToArray(), RowTiles(28, 1, 8));

        // After switching to hud: false (still covered): nes_page_write_hud restored both HUD chunk 0 (row 20) and chunk 1 (row 28).
        run.RunFrames(135);
        Assert.Equal("HUD TOP".Select(Glyph).ToArray(), RowTiles(20, 1, 7));
        Assert.Equal("HUD BOT".Select(Glyph).ToArray(), RowTiles(28, 1, 7));

        run.RunFrames(175);
        Assert.Equal("HUD TOP".Select(Glyph).ToArray(), RowTiles(20, 1, 7));
        Assert.Equal("HUD BOT".Select(Glyph).ToArray(), RowTiles(28, 1, 7));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Continuous_print_past_slot_256_rotates_cursor_high_without_starving()
    {
        // Printing a 16-cell string at slot >= 256 on every frame (> 8 writes/frame) relies on saving CursorHigh
        // when the tilemap queue fills so the next frame resumes at slot 264 instead of re-draining slots 256..263.
        var directory = TestRepository.Directory("samples/shared/emberwick/assets/fonts");
        const string source = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void Main()
            {
                i16 x = 0;
                Video.Init();
                Video.Present();
                while (true)
                {
                    if (x < 0)
                    {
                        Text.Print(Ui, x, 0, "A");
                        Text.Print(Ui, x, 1, "A");
                        Text.Print(Ui, x, 2, "A");
                        Text.Print(Ui, x, 3, "A");
                        Text.Print(Ui, x, 4, "A");
                        Text.Print(Ui, x, 5, "A");
                        Text.Print(Ui, x, 6, "A");
                        Text.Print(Ui, x, 7, "A");
                    }

                    Text.Print(Ui, 0, 8, "ABCDEFGHIJKLMNOP");
                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var textSlot = Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
        Assert.True(
            textSlot.Reason.StartsWith("the 272 cells ", StringComparison.Ordinal),
            $"Setup broken: expected 272 kept cells so row 8 sits at slots 256..271 on the wide path, got '{textSlot.Reason}'.");
        var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
        var cpu = NesUnderTest.Cpu(run);
        var font = Assert.Single(build.Report.Fonts);
        byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
        byte[] RowTiles(int row, int col, int length) =>
            Enumerable.Range(0, length).Select(i => cpu.PpuVram((ushort)(0x2000 + (row * 32) + col + i))).ToArray();

        run.RunFrames(20);
        Assert.Equal("ABCDEFGHIJKLMNOP".Select(Glyph).ToArray(), RowTiles(8, 0, 16));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // Wide kept text cells (> 256) compute cell places from the row tables and split HUD runs (no per-cell address
    // tables in fixed PRG, #4531): covers a 2-run split HUD crossing $2000 into $2800, page-HUD copy cells, playfield
    // rows, and SavesScenePrints patching when a dialogue box closes over an uncovered scene print.
    [Fact]
    public void Wide_kept_text_cells_compute_places_across_two_run_split_HUD_and_patch_scene_prints_on_band_cover()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-wide-places-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            NesSceneRowsTests.CropMap(Path.Combine(directory, "field.tmj"), columns: 40, rows: 8);
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Field = Scene.Load("field.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    i16 col = 2;
                    Camera.Init(80, 0, 16);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2)
                        {
                            Hud.Print(Ui, 0, 0, "HUDTOP");
                            Hud.Print(Ui, 0, 2, "HUDBOT");
                            Text.Print(Ui, col, 22, "KEEPME");
                            Text.Print(Ui, 5, 23, "CONSTC");
                        }
                        if (frame == 40)
                        {
                            Scene.Cover(rows: 4, hud: true);
                            Text.Print(Ui, 2, 22, "BOXTOP");
                            Text.Print(Ui, 2, 28, "BOXHUD");
                        }
                        if (frame == 110) { Scene.Uncover(); }
                        Camera.SetPosition(0, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var textSlot = Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
            Assert.True(
                textSlot.Reason.StartsWith("the 294 cells ", StringComparison.Ordinal),
                $"Setup broken: expected 294 kept cells (> 256 wide path with 2-run split HUD), got '{textSlot.Reason}'.");
            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(build));
            var cpu = NesUnderTest.Cpu(run);
            var font = Assert.Single(build.Report.Fonts);
            byte Glyph(char c) => c == ' ' ? (byte)0 : (byte)(font.FirstTile + font.Glyphs.IndexOf(c));
            byte[] ScreenRowTiles(int screenRow, int startCol, int length)
            {
                cpu.RunUntilScanline(240);
                var (x, y) = cpu.ShownScroll(screenRow * 8);
                return Enumerable.Range(0, length).Select(i =>
                {
                    var ringCol = ((x / 8) + startCol + i) % 64;
                    var ringRow = y / 8;
                    var table = (ringRow / 30 * 2) + (ringCol / 32);
                    return cpu.PpuVram((ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringCol % 32)));
                }).ToArray();
            }

            // Before cover: uncovered scene prints at row 22 (runtime col) and row 23 (constant non-zero col 5),
            // and 2-run split HUD across $2000 (row 26) and $2800 (row 28).
            run.RunUntil("frame", 35);
            Assert.Equal("HUDTOP".Select(Glyph).ToArray(), ScreenRowTiles(26, 0, 6));
            Assert.Equal("HUDBOT".Select(Glyph).ToArray(), ScreenRowTiles(28, 0, 6));
            Assert.Equal("KEEPME".Select(Glyph).ToArray(), ScreenRowTiles(22, 2, 6));
            Assert.Equal("CONSTC".Select(Glyph).ToArray(), ScreenRowTiles(23, 5, 6));

            // While covered: box text shows on row 22 and on the covered HUD row 28.
            run.RunUntil("frame", 105);
            Assert.Equal("BOXTOP".Select(Glyph).ToArray(), ScreenRowTiles(22, 2, 6));
            Assert.Equal("BOXHUD".Select(Glyph).ToArray(), ScreenRowTiles(28, 2, 6));

            // After uncover: EmitPatchScenePrints restores KEEPME on row 22, CONSTC on row 23, and both split HUD runs return intact.
            run.RunUntil("frame", 180);
            Assert.Equal("KEEPME".Select(Glyph).ToArray(), ScreenRowTiles(22, 2, 6));
            Assert.Equal("CONSTC".Select(Glyph).ToArray(), ScreenRowTiles(23, 5, 6));
            Assert.Equal("HUDTOP".Select(Glyph).ToArray(), ScreenRowTiles(26, 0, 6));
            Assert.Equal("HUDBOT".Select(Glyph).ToArray(), ScreenRowTiles(28, 0, 6));
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Battery_ram_bytes_intrinsic_resolves_to_active_partition_and_shared_bodies_match_resolved_code()
    {
        const string sizeOnlySource = """
            import RetroSharp.Portable2D;

            [intrinsic("battery_ram_bytes")]
            pure extern i16 ram_bytes();

            void Main()
            {
                i16 bytes = ram_bytes();
                u8 done = 1;
                while (true) { }
            }
            """;

        var sizeOnlyBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(sizeOnlySource);
        // Calling battery_ram_bytes alone does not force a battery-backed cartridge.
        Assert.Equal(0, sizeOnlyBuild.Rom[6] & 0x02);
        NesCodegenRun.Run(sizeOnlyBuild).AssertValues("bytes=8192 done=1");

        const string saveOnlySource = """
            import RetroSharp.Portable2D;

            struct Slot
            {
                u8 a;
                u16 b;
            }

            void Main()
            {
                Slot s;
                s.a = 1;
                s.b = 2;
                bool ok = Save.Load(ref s);
                Save.Store(s);
                u8 done = 1;
                while (true) { }
            }
            """;

        const string partitionedSource = """
            import RetroSharp.Portable2D;

            [intrinsic("battery_ram_bytes")]
            pure extern i16 ram_bytes();

            struct Slot
            {
                u8 a;
                u16 b;
            }

            void Main()
            {
                u8 workA[200];
                u8 workB[200];
                workA[0] = 1;
                workB[0] = 2;
                i16 bytes = ram_bytes();
                Slot s;
                s.a = workA[0];
                s.b = workB[0];
                bool ok = Save.Load(ref s);
                Save.Store(s);
                u8 done = 1;
                while (true) { }
            }
            """;

        var saveOnlyBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(saveOnlySource);
        var partitionedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(partitionedSource);

        NesCodegenRun.Run(partitionedBuild).AssertValues("bytes=2048 done=1");
        // Small MMC3 Save builds must stay fixed-program rather than promoting to banked R6.
        Assert.Null(saveOnlyBuild.Report.BankPlacement);
        Assert.Null(partitionedBuild.Report.BankPlacement);
        // Shared-body pricing reflects resolved battery_ram_bytes literals on both partitions (not symbolic calls).
        var saveOnlyFind = Assert.Single(saveOnlyBuild.Report.SharedBodies, item => item.Function == "Save.Find");
        var partitionedFind = Assert.Single(partitionedBuild.Report.SharedBodies, item => item.Function == "Save.Find");
        Assert.Equal(549, saveOnlyFind.Bytes);
        Assert.Equal(549, partitionedFind.Bytes);
    }

    [Fact]
    public void Automatic_mmc3_board_escalation_matches_uncached_forced_banked_build_byte_for_byte()
    {
        // A repeated void helper (so Fixed -> BankedR6 replans shared bodies from 12 to 94 cycles) plus lowered
        // FixedPrgProgramBytes / R6BankProgramBytes capacities so automatic selection overflows Mapper 0 and
        // 8-bank Fixed/BankedR6, escalates to 16-bank MMC3, and reuses cached emissions across board sizes.
        var body = string.Join("\n    ", Enumerable.Range(0, 100).Select(i => $"acc += {(i & 7) + 1}; acc ^= {((i * 37) & 0xFF) + 1};"));
        var source = $$"""
            import RetroSharp.Portable2D;

            static class State
            {
                static u16 total;

                static void Accumulate(u16 step)
                {
                    total += step;
                    total ^= 0x1357;
                    total += step + 3;
                    total ^= 0x2468;
                    total += step + 5;
                    total ^= 0x3579;
                    total += step + 7;
                    total ^= 0x468A;
                    total += step + 9;
                    total ^= 0x579B;
                }
            }

            void Main()
            {
                u16 acc = 0;
                State.Accumulate(1);
                State.Accumulate(2);
                State.Accumulate(3);
                {{body}}
                u16 finalAcc = acc;
                u16 finalTotal = State.total;
                u8 done = 1;
                while (true) { }
            }
            """;

        var packedWorld = NesWorldPackPlacementTests.CreateSyntheticWorldPack(chunkColumns: 1);
        var capacity = new targetNes::RetroSharp.NES.NesProgramCapacity
        {
            FixedPrgProgramBytes = 128,
            R6BankProgramBytes = 512,
        };

        var automatic = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            packedWorldOverride: packedWorld,
            programCapacity: capacity);

        var forced = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(
            source,
            packedWorldOverride: packedWorld,
            mmc3PrgBankCount: 16,
            programCapacity: capacity);

        // 16 x 8 KiB PRG banks = 8 x 16 KiB iNES units.
        Assert.Equal(8, automatic.Rom[4]);
        Assert.Equal(forced.Rom, automatic.Rom);
        Assert.Equal(forced.Report.SharedBodies, automatic.Report.SharedBodies);
        NesCodegenRun.Run(automatic).AssertValues("done=1");
    }
}
