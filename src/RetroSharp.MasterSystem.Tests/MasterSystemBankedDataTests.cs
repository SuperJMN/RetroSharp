namespace RetroSharp.MasterSystem.Tests;

using System.Text;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

public sealed class MasterSystemBankedDataTests
{
    private const int MusicFrames = 3900;
    private const int EffectFrames = 20;
    private const int BootFrames = 12;

    // The program's code fits the fixed region; with the main program in a code bank, the frame
    // loop runs in a switchable code bank, which every data read must map back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_world_music_and_effect_too_large_for_32_kib_play_from_data_banks(bool mainInCodeBank)
    {
        const int width = 300;
        const int height = 48;
        var directory = NewTempDirectory();
        File.WriteAllBytes(Path.Combine(directory, "long.sms.vgm"), MusicVgm());
        File.WriteAllBytes(Path.Combine(directory, "ping.sms.vgm"), EffectVgm());
        var source = ScrollingProgram(width, height, withAudio: true);
        MasterSystemCompileResult compiled;
        if (mainInCodeBank)
        {
            compiled = MasterSystemBankCrossing.Compile(source, directory);
            MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
        }
        else
        {
            compiled = Compile(source, directory);
        }

        var rom = compiled.Rom;

        Assert.True(rom.Length > 0x8000, $"ROM of {rom.Length} bytes is not banked");
        Assert.False(ContainsSequence(rom.AsSpan(0, 0x8000), WorldColumns(width, height)), "the scene stayed in the fixed region");

        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(BootFrames);
        var codeBank = machine.Peek(Layout.ProgramBank.Current);
        Assert.True(codeBank >= 2 && codeBank * 0x4000 < rom.Length, $"the program flow runs in bank {codeBank}, not a code bank of the ROM");

        // Boot silenced every channel.
        var psg = new[] { 0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F };
        var toneChanges = 0;
        var previousTone = -1;
        var effectEnds = 0;
        var effectAudible = false;
        var rows = new HashSet<int>();
        for (var frame = 0; frame < 700; frame++)
        {
            machine.RunFrame();
            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (column, row) => TileAt(column % width, row % height), $"frame {frame}");
            rows.Add(camera.Y >> 3);

            // Slot 2 holds the program's code bank again once each frame's work is done.
            Assert.Equal(codeBank, machine.Peek(Layout.Banking.Slot2Bank));

            Apply(psg, machine.LastFramePsgWrites);
            if (psg[0] != previousTone)
            {
                toneChanges++;
                previousTone = psg[0];
            }

            // Channel 1 sounds while the effect plays and goes silent when it ends.
            var audible = psg[3] != 0x0F;
            if (effectAudible && !audible)
            {
                effectEnds++;
            }

            effectAudible = audible;
        }

        Assert.True(MasterSystemCameraTests.ShownCamera(machine, compiled).X > 2 * 256, "the camera did not scroll across the scene");
        Assert.True(rows.Count > 20, $"the camera crossed only {rows.Count} scene rows");
        Assert.True(toneChanges > 600, $"the music changed tone {toneChanges} times in 700 frames");
        Assert.True(effectEnds >= 8, $"the effect played to its end {effectEnds} times in 700 frames");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_world_larger_than_one_bank_splits_across_data_banks_beside_audio()
    {
        // 600 columns of 28 rows and their table take more than 16 KiB, so the columns split across
        // two banks, which the music and the effect streams share.
        const int width = 600;
        const int height = 28;
        var directory = NewTempDirectory();
        File.WriteAllBytes(Path.Combine(directory, "long.sms.vgm"), MusicVgm());
        File.WriteAllBytes(Path.Combine(directory, "ping.sms.vgm"), EffectVgm());
        var compiled = Compile(ScrollingProgram(width, height, withAudio: true), directory);
        var rom = compiled.Rom;

        Assert.True(rom.Length > 0x8000, $"ROM of {rom.Length} bytes is not banked");
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(BootFrames);
        var codeBank = machine.Peek(Layout.ProgramBank.Current);
        var toneChanges = 0;
        var previousTone = -1;
        var psg = new[] { 0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F };
        for (var frame = 0; frame < 120; frame++)
        {
            machine.RunFrame();
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (column, row) => TileAt(column % width, row % height), $"frame {frame}");
            Assert.Equal(codeBank, machine.Peek(Layout.Banking.Slot2Bank));
            Apply(psg, machine.LastFramePsgWrites);
            if (psg[0] != previousTone)
            {
                toneChanges++;
                previousTone = psg[0];
            }
        }

        Assert.True(toneChanges > 100, $"the music changed tone {toneChanges} times in 120 frames");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Split_tables_take_consecutive_banks_first_and_other_data_fills_them()
    {
        var table = new MasterSystemLineTable("columns", "columns_end", 600, 28, _ => new byte[28]);
        var placement = MasterSystemDataPlacement.InBanks(
        [
            MasterSystemDataBlob.Of("big", new byte[9000]),
            .. table.Blobs(),
            MasterSystemDataBlob.Of("small", new byte[400]),
        ]);

        // 520 columns fill the first bank after the 1800-byte table; the other 80 leave room.
        Assert.True(table.IsSplit);
        Assert.Equal(2, placement.BankOf("columns"));
        Assert.Equal(3, placement.BankOf("columns_bank1"));
        Assert.Equal(3, placement.BankOf("small"));
        Assert.Equal(3, placement.BankOf("big"));
        Assert.Equal(4, placement.FirstCodeBank);
    }

    [Fact]
    public void Single_bank_line_tables_with_split_entries_pack_into_shared_banks()
    {
        // A multi-bank table takes consecutive bank-aligned banks, while a single-bank table with forced 3-byte
        // entries (a smaller scene in a mixed-size program) packs into the leftover space of the shared bank.
        var split = new MasterSystemLineTable("huge", "huge_end", 600, 28, _ => new byte[28]);
        var compact = new MasterSystemLineTable("compact", "compact_end", 40, 24, _ => new byte[24], split: true);
        var compactBlob = Assert.Single(compact.Blobs());
        Assert.False(compactBlob.BankAligned);

        var placement = MasterSystemDataPlacement.InBanks([.. split.Blobs(), compactBlob]);
        Assert.Equal(2, placement.BankOf("huge"));
        Assert.Equal(3, placement.BankOf("huge_bank1"));
        Assert.Equal(3, placement.BankOf("compact"));
        Assert.Equal(4, placement.FirstCodeBank);

        var oversized = new MasterSystemLineTable("too_wide", "too_wide_end", 6_000, 16, _ => new byte[16]);
        var error = RetroSharp.TestSupport.DiagnosticAssert.ThrowsProgram(
            () => oversized.Blobs().ToArray(),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Contains("cannot hold its table and one line", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Boot_uploads_the_drawn_name_table_and_sprite_tiles_from_data_banks()
    {
        var directory = NewTempDirectory();
        File.Copy(TestRepository.Path("samples/sprite-draw/assets/sprites/hero.aseprite"), Path.Combine(directory, "hero.aseprite"));
        var flat = BootImage(Compile(SpriteProgram(), directory).Rom);
        var bankedBuild = MasterSystemBankCrossing.Compile(SpriteProgram(), directory);
        MasterSystemBankCrossing.AssertMainInCodeBank(bankedBuild);
        var bankedRom = bankedBuild.Rom;
        var banked = BootImage(bankedRom);

        Assert.True(bankedRom.Length > 0x8000, $"ROM of {bankedRom.Length} bytes is not banked");
        Assert.Equal(flat.SpriteTiles, banked.SpriteTiles);
        Assert.Equal(flat.NameTable, banked.NameTable);
        Assert.Contains(banked.SpriteTiles, value => value != 0);
        Assert.Equal(1, banked.NameTable[((4 * 32) + 3) * 2]);
    }

    [Fact]
    public void Data_larger_than_one_bank_stays_in_the_fixed_region()
    {
        var placement = MasterSystemDataPlacement.InBanks(
        [
            MasterSystemDataBlob.Of("huge", new byte[0x4001]),
            MasterSystemDataBlob.Of("small", new byte[100]),
        ]);

        Assert.Null(placement.BankOf("huge"));
        Assert.Equal(2, placement.BankOf("small"));
        Assert.Equal(3, placement.FirstCodeBank);
    }

    [Fact]
    public void Data_banks_pack_blobs_largest_first_and_code_follows_them()
    {
        var placement = MasterSystemDataPlacement.InBanks(
        [
            MasterSystemDataBlob.Of("a", new byte[9000]),
            MasterSystemDataBlob.Of("b", new byte[9000]),
            MasterSystemDataBlob.Of("c", new byte[6000]),
        ]);

        Assert.Equal(4, placement.FirstCodeBank);
        Assert.Equal(placement.BankOf("a"), placement.BankOf("c"));
        Assert.NotEqual(placement.BankOf("a"), placement.BankOf("b"));
    }

    // The world: column x holds tile (x + y) % 5 + 1 at row y, so every visible tile is checkable.
    private static int TileAt(int column, int row) => ((column + row) % 5) + 1;

    private static byte[] WorldColumns(int width, int height) =>
        Enumerable.Range(0, width * height).Select(index => (byte)TileAt(index / height, index % height)).ToArray();

    // The camera scrolls right across the world while it sweeps down and up its rows, playing the
    // music and an effect every 64 frames.
    private static string ScrollingProgram(int width, int height, bool withAudio)
    {
        var bottom = ((height - 24) * 8) - 2;
        var source = new StringBuilder();
        source.AppendLine("import RetroSharp.Portable2D;");
        if (withAudio)
        {
            source.AppendLine("MusicAsset Long = Music.Asset(\"long.vgm\");");
            source.AppendLine("SfxAsset Ping = Sfx.Asset(\"ping.vgm\");");
        }

        source.AppendLine("void Main()");
        source.AppendLine("{");
        source.AppendLine("    Video.Init();");
        if (withAudio)
        {
            source.AppendLine("    Audio.Init();");
        }

        for (var column = 0; column < width; column++)
        {
            source.Append($"    Scene.Column({column}");
            for (var row = 0; row < height; row++)
            {
                source.Append($", {TileAt(column, row)}");
            }

            source.AppendLine(");");
        }

        source.AppendLine($"    Scene.Map({width}, 0, {height});");
        source.AppendLine($"    Camera.Init({width}, 0, {height});");
        if (withAudio)
        {
            source.AppendLine("    Music.Play(Long);");
        }

        source.AppendLine("    i16 cameraX = 0;");
        source.AppendLine("    u8 cameraY = 0;");
        source.AppendLine("    u8 down = 1;");
        source.AppendLine("    u8 ticks = 0;");
        source.AppendLine("    while (true)");
        source.AppendLine("    {");
        source.AppendLine("        Camera.SetPosition(cameraX, cameraY);");
        source.AppendLine("        Video.WaitVBlank();");
        source.AppendLine("        Camera.Apply();");
        if (withAudio)
        {
            source.AppendLine("        ticks += 1;");
            source.AppendLine("        if (ticks == 64) { Sfx.Play(Ping); ticks = 0; }");
            source.AppendLine("        Audio.Update();");
        }

        source.AppendLine("        if (cameraX < 2100) { cameraX += 3; }");
        if (bottom > 0)
        {
            source.AppendLine($"        if (down == 1) {{ cameraY += 2; if (cameraY >= {bottom}) {{ down = 0; }} }}");
            source.AppendLine("        else { cameraY -= 2; if (cameraY == 0) { down = 1; } }");
        }

        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }

    private static string SpriteProgram()
    {
        var source = new StringBuilder();
        source.AppendLine("import RetroSharp.Portable2D;");
        source.AppendLine("SpriteAsset Hero = Sprite.Asset(\"hero.aseprite\");");
        source.AppendLine("void Main()");
        source.AppendLine("{");
        source.AppendLine("    Video.Init();");
        source.AppendLine("    Tilemap.Set(3, 4, 1);");
        source.AppendLine("    Tilemap.Set(20, 9, 2);");
        source.AppendLine("    Video.Present();");
        source.AppendLine("    while (true)");
        source.AppendLine("    {");
        source.AppendLine("        Video.WaitVBlank();");
        source.AppendLine("        Sprite.Draw(Hero, 40, 40, 0);");
        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }

    private static (byte[] NameTable, byte[] SpriteTiles) BootImage(byte[] rom)
    {
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(BootFrames);
        Assert.Equal(machine.Peek(Layout.ProgramBank.Current), machine.Peek(Layout.Banking.Slot2Bank));
        Assert.Equal(0, machine.ResetCount);
        return (machine.Vram(MasterSystemVram.NameTable, 32 * 28 * 2), machine.Vram(MasterSystemVram.SpritePatterns, 4 * 32));
    }

    // A tone on channel 0 that changes every frame: about 5 event bytes per frame.
    internal static byte[] MusicVgm()
    {
        var commands = new List<byte> { 0x50, 0x90 };
        for (var frame = 0; frame < MusicFrames; frame++)
        {
            var tone = 0x100 + (frame % 0x200);
            commands.AddRange([0x50, (byte)(0x80 | (tone & 0x0F)), 0x50, (byte)(tone >> 4), 0x62]);
        }

        return Vgm(commands, MusicFrames);
    }

    // A falling tone on channel 1, loud, that ends after a third of a second.
    private static byte[] EffectVgm()
    {
        var commands = new List<byte> { 0x50, 0xB0 };
        for (var frame = 0; frame < EffectFrames; frame++)
        {
            var tone = 0x80 + (frame * 8);
            commands.AddRange([0x50, (byte)(0xA0 | (tone & 0x0F)), 0x50, (byte)(tone >> 4), 0x62]);
        }

        return Vgm(commands, EffectFrames);
    }

    private static byte[] Vgm(List<byte> commands, int frames)
    {
        commands.Add(0x66);
        var bytes = new byte[0x40 + commands.Count];
        "Vgm "u8.CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x08, 4), 0x150u);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x0C, 4), 3_579_545u);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x18, 4), (uint)(frames * 735));
        BitConverter.TryWriteBytes(bytes.AsSpan(0x34, 4), 0x0Cu);
        commands.CopyTo(bytes, 0x40);
        return bytes;
    }

    private static void Apply(int[] registers, IEnumerable<byte> bytes)
    {
        var latched = 0;
        foreach (var value in bytes)
        {
            if ((value & 0x80) != 0)
            {
                latched = (value >> 4) & 7;
                registers[latched] = latched is 0 or 2 or 4 ? (registers[latched] & 0x3F0) | (value & 0x0F) : value & 0x0F;
            }
            else
            {
                registers[latched] = (registers[latched] & 0x0F) | ((value & 0x3F) << 4);
            }
        }
    }

    private static MasterSystemCompileResult Compile(string source, string directory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-banked-data-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
