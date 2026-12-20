namespace RetroSharp.MasterSystem.Tests;

using System.Text;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemBankingTests
{
    private const string Sample = "samples/executable-banking/executable-banking.rcs";

    // Locals in declaration order: counter.value, then the u16 mixer.
    private const ushort CounterAddress = 0xC000;
    private const ushort MixerAddress = 0xC001;

    // The Sega mapper's slot 2 register is mirrored in RAM at $DFFF.
    private const ushort Slot2BankMirror = 0xDFFF;
    private const ushort ProgramBankCurrent = MasterSystemRuntimeMemoryLayout.ProgramBank.Current;

    [Fact]
    public void Executable_banking_runs_its_whole_stream_across_switchable_banks()
    {
        var rom = CompileSample();
        var machine = new MasterSystemTestMachine(rom);

        machine.RunFrames(120);

        // The final state recorded in the sample header: the banked stream really executed.
        Assert.Equal(254, machine.Peek(CounterAddress));
        Assert.Equal(23579, machine.Peek(MixerAddress) | (machine.Peek((ushort)(MixerAddress + 1)) << 8));
        Assert.True(machine.Peek(Slot2BankMirror) >= 2, "Main should end in a switchable bank");
        Assert.Equal(0, machine.ResetCount);
        Assert.True(machine.DisplayEnabled);
    }

    [Fact]
    public void Banked_programs_upload_their_boot_image_and_record_the_flow_bank()
    {
        // The banking canary with a static drawing: boot uploads the drawn name table from its data
        // bank, and the program then runs in a switchable code bank.
        var source = "import RetroSharp.Portable2D;\n" + File.ReadAllText(TestRepository.Path(Sample)).Replace(
            "    Counter counter;",
            "    Video.Init();\n    Palette.Set(1, 11);\n    Tilemap.Set(3, 4, 1);\n    Video.Present();\n    Counter counter;",
            StringComparison.Ordinal);
        var rom = Compile(source);
        var machine = new MasterSystemTestMachine(rom);

        machine.RunFrames(120);

        Assert.True(rom.Length > 0x8000);
        Assert.Equal(254, machine.Peek(CounterAddress));
        Assert.Equal(11, machine.Cram(1, 1)[0]);
        Assert.Equal(1, machine.Vram(0x3800 + (((4 * 32) + 3) * 2), 1)[0]);
        // The recorded flow bank is the bank slot 2 maps.
        Assert.Equal(machine.Peek(Slot2BankMirror), machine.Peek(ProgramBankCurrent));
        Assert.Equal(0, machine.ResetCount);
    }

    // The glyphs of a setup print upload from the data bank they land in, as the drawn name table does (#3232): the
    // banked program's cell shows the glyph pattern an unbanked build of the same print uploads.
    [Fact]
    public void Banked_programs_upload_the_glyphs_of_their_prints()
    {
        var source = "import RetroSharp.Portable2D;\nFontAsset Ui = Font.Asset(\"assets/fonts/font.png\", \"ABCDEFGHIJKLMNOPQRSTUVWXYZ!?\");\n"
            + File.ReadAllText(TestRepository.Path(Sample)).Replace(
                "    Counter counter;",
                "    Video.Init();\n    Text.Print(Ui, 3, 4, \"Q\");\n    Counter counter;",
                StringComparison.Ordinal);
        var directory = Path.GetDirectoryName(TestRepository.Path("samples/text-print/text.rcs"));
        var banked = MasterSystemBankCrossing.Compile(source, directory);
        MasterSystemBankCrossing.AssertMainInCodeBank(banked);
        var unbanked = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Equal(GlyphOfCell(unbanked.Rom), GlyphOfCell(banked.Rom));

        // The pattern of the tile that cell 3,4 shows once the program runs.
        static byte[] GlyphOfCell(byte[] rom)
        {
            var machine = new MasterSystemTestMachine(rom);
            machine.RunFrames(120);
            var tile = machine.Vram(0x3800 + (((4 * 32) + 3) * 2), 1)[0];
            Assert.True(tile >= 6, $"cell 3,4 shows tile {tile}, not a glyph.");
            return machine.Vram(tile * 32, 32);
        }
    }

    [Fact]
    public void Banked_rom_states_its_size_and_checksums_everything_but_the_header()
    {
        var rom = CompileSample();

        Assert.Equal(0x10000, rom.Length);
        Assert.Equal("TMR SEGA", Encoding.ASCII.GetString(rom, 0x7FF0, 8));
        Assert.Equal(0x4E, rom[0x7FFF]); // export Master System, 64 KiB
        var checksum = rom.Where((_, index) => index is < 0x7FF0 or >= 0x8000).Sum(value => value) & 0xFFFF;
        Assert.Equal(checksum, rom[0x7FFA] | (rom[0x7FFB] << 8));
    }

    private static byte[] CompileSample() => Compile(File.ReadAllText(TestRepository.Path(Sample)));

    // The sample runs under the test capacity that puts its main program in a code bank, so these tests
    // cross banks whatever the size of the generated code.
    private static byte[] Compile(string source)
    {
        var result = MasterSystemBankCrossing.Compile(source, Path.GetDirectoryName(TestRepository.Path(Sample)));
        MasterSystemBankCrossing.AssertMainInCodeBank(result);
        return result.Rom;
    }
}

public sealed class MasterSystemBankedTextPrintTests : BankedTextPrintTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    internal override TargetBuild BuildInSmallBanks(string source, string directory, int banks)
    {
        var build = MasterSystemBankCrossing.Compile(source, directory, MasterSystemBankCrossing.SmallBanks);
        MasterSystemBankCrossing.AssertCodeBanks(build, banks);
        return MasterSystemUnderTest.MasterSystem.Of(build);
    }
}
