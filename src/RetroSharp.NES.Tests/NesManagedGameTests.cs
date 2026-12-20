namespace RetroSharp.NES.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Managed games on the NES: the cases every target shares come from <see cref="ManagedGameTests"/>;
/// these are how the NES shows palettes.
/// </summary>
public sealed class NesManagedGameTests : ManagedGameTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Theory]
    [InlineData("main.rcs")]
    [InlineData("alternate.rcs")]
    [InlineData("override.rcs")]
    public void Managed_palette_preset_accepts_compatible_assets_and_explicit_slot_zero(string file)
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, file));
        if (file == "override.rcs")
            source = source.Replace("Palette.Sprite(0, 0, 0, 1, 3)", "Palette.Sprite(0, 0, 3, 2, 1)", StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(12);
        var palette = Enumerable.Range(1, 3).Select(index => (int)cpu.PpuVram((ushort)(0x3F10 + index))).ToArray();
        if (file == "override.rcs")
            Assert.Equal(new[] { 0x0F, 0x00, 0x10 }, palette);
        else
            Assert.NotEqual(new[] { 0x30, 0x10, 0x0F }, palette); // NES derives the PNG palette instead of injecting gray slot 0.
        Assert.Equal(1, cpu.ResetCount);
    }

    // Game.Run is SDK source whose loop expands where Main calls it, also in a plain block; the phase plan
    // places that loop as the hot frame phase, as it does a loop written in Main, so the loop stays whole in a bank and
    // the program around it is cold.
    [Theory]
    [InlineData("MyGame game;\n    Game.Run(ref game);")]
    [InlineData("{ MyGame game; Game.Run(ref game); }")]
    public void Managed_game_loop_is_the_hot_frame_phase(string run)
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, "main.rcs"))
            .Replace("MyGame game;\n    Game.Run(ref game);", run, StringComparison.Ordinal);
        Assert.Contains(run, source);

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);

        Assert.Contains(build.Report.PlacementUnits, unit => unit.Name == NesRomBuilder.MainFramePlacementUnitName && unit.Phase == NesPrgPlacementPhase.Hot);
    }

    [Fact]
    public void Managed_game_preserves_nes_overlay_for_six_color_sprite()
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, "too-many-colors.rcs"));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        Assert.Contains(build.Report.AssetWarnings, warning =>
            warning.Message.Contains("Hero", StringComparison.Ordinal) && warning.Message.Contains("extra OAM", StringComparison.Ordinal));
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(12);

        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;
        Assert.Contains(Enumerable.Range(0, 64), slot => oam[slot * 4] < 240 && (oam[slot * 4 + 2] & 3) == 1);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Manual_program_keeps_its_explicit_png_sprite_palette()
    {
        var directory = ManagedGameFixture.DirectoryPath("screen");
        var source = File.ReadAllText(Path.Combine(directory, "manual.rcs"))
            .Replace("Palette.Sprite(0, 0, 0, 1, 3)", "Palette.Sprite(0, 0, 3, 2, 1)", StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(12);
        Assert.Equal(new[] { 0x0F, 0x00, 0x10 },
            Enumerable.Range(1, 3).Select(index => (int)cpu.PpuVram((ushort)(0x3F10 + index))));
    }
}
