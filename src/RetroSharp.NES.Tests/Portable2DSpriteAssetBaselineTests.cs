namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DSpriteAssetBaselineTests : Portable2DSpriteAssetDiagnosticsTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void Explicit_portable2d_sprite_asset_materializes_and_draws_safely_on_nes()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-sprite-asset-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, fixture);

        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);

        // Run until frameCount reaches 3
        for (var attempts = 0; cpu.Ram(variables["frameCount"].Address) < 3 && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(variables["frameCount"].Address) >= 3);
        Assert.Equal(8, cpu.Ram(variables["sampledWidth"].Address));
        Assert.True(cpu.OamDmaTransfers.Count >= 3);

        var lastTransfer = cpu.OamDmaTransfers[^1];
        var snapshot = lastTransfer.SourceSnapshot;

        // NES shadow OAM layout (4 bytes per sprite):
        // Byte 0: Y, Byte 1: Tile, Byte 2: Attributes, Byte 3: X
        // Marker drawn at (X=16, Y=24) -> hardware (X=16, Y=23)
        Assert.Equal(23, snapshot[0]); // Y: 24 - 1
        Assert.Equal(0, snapshot[2]);  // Attributes: palette 0
        Assert.Equal(16, snapshot[3]); // X: 16

        // NES shadow OAM address is $0200 -> high byte is 0x02
        Assert.Equal(0x02, lastTransfer.SourcePage);

        // Slots 1..63 are cleared (Y = 0xFF)
        for (var slot = 1; slot < 64; slot++)
        {
            Assert.Equal(0xFF, snapshot[slot * 4]);
        }

        // Safety: verify all direct PPU and OAM writes during rendering occurred strictly during VBlank
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);

        // Safety: full video safe observation across 120 frames verifies zero unsafe OAM and zero unsafe PPU writes
        var observation = NesVideoSafeObserver.Observe(build.Rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.True(observation.MinimumVBlankSlack > 1000,
            $"VBlank slack was {observation.MinimumVBlankSlack}, expected > 1000 cycles.");
        Assert.Equal(0, observation.NewResets);

        // Safety: power-on reset only, bounded cycle execution budget
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }
}
