namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DSpriteAssetBaselineTests : Portable2DSpriteAssetDiagnosticsTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Explicit_portable2d_sprite_asset_materializes_and_draws_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-sprite-asset-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, fixture);

        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilWramEquals(variables["frameCount"].Address, 3);

        Assert.Equal(8, cpu.Wram(variables["sampledWidth"].Address));
        Assert.True(cpu.OamDmaTransfers.Count >= 3);

        var lastTransfer = cpu.OamDmaTransfers[^1];
        Assert.Equal((byte)(GameBoyRuntimeMemoryLayout.SpriteOamShadow.Start >> 8), lastTransfer.SourcePage);

        var snapshot = lastTransfer.SourceSnapshot;

        // Slot 0 contains Marker drawn at (X=16, Y=24) -> hardware (X=24, Y=40)
        Assert.Equal(40, snapshot[0]); // Y: 24 + 16
        Assert.Equal(24, snapshot[1]); // X: 16 + 8
        Assert.Equal(0, snapshot[3]);  // Attributes: palette 0, no flip

        // Slots 1..39 are inactive
        for (var slot = 1; slot < 40; slot++)
        {
            Assert.Equal(0, snapshot[slot * 4]);
        }

        // Safety: verify all VRAM writes were applied and occurred safely (either during LCD off or during VBlank LY 144..153)
        Assert.NotEmpty(cpu.VramWrites);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);

        // Safety: verify no OAM writes occurred when LCD was enabled outside VBlank
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);

        // Safety: zero unexpected resets and an upper-bound budget including boot and frame waits
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }
}
