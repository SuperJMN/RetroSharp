extern alias targetGameBoy;

namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyFramePlanTests
{
    [Fact]
    public void A_physical_wait_without_extensions_publishes_each_scroll_in_its_own_blank_and_reports_only_machine_work()
    {
        const string source = """
            [intrinsic("sprite_entry_set")] extern void Set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);
            [intrinsic("vblank_scroll_set")] extern void Scroll(u8 x, u8 y);
            [intrinsic("vblank_wait")] extern void Wait();
            void Main()
            {
                Set(0, 40, 22, 2, 0);
                Scroll(9, 0);
                Wait();
                Scroll(17, 0);
                Wait();
                while (true) { }
            }
            """;
        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, source, machineExtensions: MachineExtensionSet<GameBoyMachineExtension>.Empty);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunFrames(8);

        Assert.Equal(2, cpu.OamDmaTransfers.Count);
        var first = Assert.Single(cpu.IoWrites, write => write.Register == 0xFF43 && write.Value == 9);
        var second = Assert.Single(cpu.IoWrites, write => write.Register == 0xFF43 && write.Value == 17);
        Assert.InRange(first.Ly, 144, 153);
        Assert.InRange(second.Ly, 144, 153);
        Assert.InRange(second.Cycles - first.Cycles, 70_224 - 456, 70_224 + 456);
        var report = build.Report.CpuWork;
        var safe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Contains(safe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.FrameBoundaryActive);
        Assert.DoesNotContain(report.Unknowns, unknown => Portable2DCpuWork.Unknowns.Contains(unknown));
        var transfer = Assert.Single(safe.Contributors);
        Assert.Equal(SdkCpuWorkContributorIds.SpritePublishTransfer, transfer.Id);
        Assert.Equal(640, transfer.UnitLower);
        Assert.Equal(640, transfer.UnitUpper);
        Assert.Equal("GameBoyTestCpu.SpriteDma/v1", transfer.Calibration);
    }

    [Fact]
    public void Cpu_work_projection_uses_the_selected_plan_windows()
    {
        var build = RetainedSpritesBuild();
        var report = build.Report.CpuWork;

        Assert.Equal(build.Report.SelectedProfile, report.Profile);
        Assert.Equal([SdkCpuWorkWindowIds.Frame, SdkCpuWorkWindowIds.VideoSafe], report.Windows.Select(window => window.Id));
        var videoSafe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Equal(4_560, videoSafe.Capacity);
        Assert.Contains(videoSafe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.FrameBoundaryActive);
        Assert.Contains(videoSafe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.DoesNotContain(videoSafe.Unknowns, unknown => unknown.Id == SdkCpuWorkContributorIds.UserDynamicLoop);
        Assert.Subset(report.Unknowns.ToHashSet(), Portable2DCpuWork.Unknowns.ToHashSet());
        Assert.DoesNotContain(videoSafe.Unknowns, unknown => unknown.Id == Portable2DCpuWork.WorldCommit);
    }

    [Fact]
    public void Writing_shadow_entries_without_a_wait_does_not_charge_a_transfer()
    {
        const string source = """
            [intrinsic("sprite_entry_set")] extern void Set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);
            void Main()
            {
                Set(0, 40, 22, 2, 0);
                while (true) { }
            }
            """;
        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, source, machineExtensions: MachineExtensionSet<GameBoyMachineExtension>.Empty);
        Assert.DoesNotContain(build.Report.CpuWork.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublishTransfer);
    }

    private static readonly Lazy<GameBoyRomBuildResult> Pan = new(() =>
    {
        var directory = GameBoyTestSupport.WriteSpritePngAsset(
            VBlankScrollTests.HeroFile,
            Enumerable.Repeat(new string('3', VBlankScrollTests.HeroSize), VBlankScrollTests.HeroSize).ToArray());
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(VBlankScrollTests.PanSource, directory);
    });

    internal static GameBoyRomBuildResult RetainedSpritesBuild() => Pan.Value;
}
