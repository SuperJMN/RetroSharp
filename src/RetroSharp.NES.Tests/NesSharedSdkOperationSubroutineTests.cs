extern alias targetNes;

namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;
using static NesSdkOperationBoundaryTests;

public sealed class NesSharedSdkOperationSubroutineTests
{
    [Fact]
    public void Repeated_one_piece_shape_stays_inline_when_a_call_would_not_save_code()
    {
        var baseDirectory = WriteSpriteAsset(
            "marker.nes.png",
            """
            {"platforms":{"nes":{"frames":[[
              "11111111", "11111111", "11111111", "11111111",
              "11111111", "11111111", "11111111", "11111111"
            ]]}}}
            """);
        const string source = """
                              SpriteAsset Marker = Sprite.Asset("marker.nes.png");
                              void Main() {
                                  Video.Init();
                                  u8 x = 24;
                                  u8 y = 32;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Marker, x, y, 0, false, 0);
                                      Sprite.Draw(Marker, x, 96, 0, false, 0);
                                  }
                              }
                              """;
        var shared = BuildSprites(source, baseDirectory, shareRepeatedSdkOperations: true);
        var unrolled = BuildSprites(source, baseDirectory, shareRepeatedSdkOperations: false);

        Assert.Empty(shared.Report.SharedSdkSubroutines);
        Assert.Equal(unrolled.Rom, shared.Rom);
    }

    [Fact]
    public void Repeated_sprite_shape_emits_one_shared_body_that_each_draw_calls()
    {
        var rows = string.Join(",", Enumerable.Repeat("\"1111111111111111\"", 16));
        var baseDirectory = WriteSpriteAsset(
            "hero.nes.png",
            "{\"platforms\":{\"nes\":{\"frames\":[[" + rows + "],[" + rows + "]]}}}");
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.nes.png");
                              void Main() {
                                  Video.Init();
                                  u8 x = 24;
                                  u8 y = 32;
                                  u8 frame = 0;
                                  bool flip = false;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, x, y, frame, flip, 0);
                                      Sprite.Draw(Hero, x, 96, frame, flip, 0);
                                      Sprite.Draw(Hero, x, 144, frame, flip, 0);
                                  }
                              }
                              """;
        var shared = BuildSprites(source, baseDirectory, shareRepeatedSdkOperations: true);
        var unrolled = BuildSprites(source, baseDirectory, shareRepeatedSdkOperations: false);

        var helper = Assert.Single(shared.Report.SharedSdkSubroutines);
        Assert.StartsWith("nes_sdk_shared_draw_logical_sprite_", helper.Label, StringComparison.Ordinal);
        Assert.Equal(3, helper.CallSites);
        Assert.Empty(unrolled.Report.SharedSdkSubroutines);
        var wide = BuildSprites(source.Replace("u8 x =", "i16 x ="), baseDirectory, shareRepeatedSdkOperations: true);
        var wideHelper = Assert.Single(wide.Report.SharedSdkSubroutines);
        Assert.True(
            shared.Report.CodeOwners.Single(range => range.Owner == helper.Label).Length <
            wide.Report.CodeOwners.Single(range => range.Owner == wideHelper.Label).Length);
        var banked = Assert.Single(ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(source, baseDirectory)
            .Report.SharedSdkSubroutines);
        // The callers run from the R6 window ($8000-$9FFF), which banks; the body lives above it.
        Assert.True(banked.CpuAddress >= 0xA000, $"{banked.Label} must stay outside its callers' banked R6 window, saw ${banked.CpuAddress:X4}.");
        Assert.True(
            CodeBytes(shared) < CodeBytes(unrolled),
            $"shared={CodeBytes(shared)}, unrolled={CodeBytes(unrolled)}");
    }

    // Collision canary on the unmodified `samples/platformer-landing` production build.
    //
    // The sample already probes the same AABB shapes from more than one call site, so the
    // repetition is authored, not manufactured for this test. Both builds come from the
    // same tree and differ only in `shareRepeatedSdkOperations`, which makes the control
    // the honest comparison point.
    [Fact]
    public void Platformer_landing_shares_repeated_collision_probes_and_keeps_its_frame_budget()
    {
        var shared = BuildPlatformerLanding(shareRepeatedSdkOperations: true);
        var control = BuildPlatformerLanding(shareRepeatedSdkOperations: false);

        Assert.Empty(control.Report.SharedSdkSubroutines);
        Assert.Equal(2, shared.Report.SharedSdkSubroutines.Count);
        Assert.All(shared.Report.SharedSdkSubroutines, subroutine =>
        {
            Assert.StartsWith("nes_sdk_shared_camera_aabb_", subroutine.Label, StringComparison.Ordinal);
            Assert.True(
                subroutine.CallSites >= 2,
                $"{subroutine.Label} must be reached from more than one site, saw {subroutine.CallSites}.");
            Assert.True(
                subroutine.CpuAddress >= 0x8000,
                $"{subroutine.Label} must live in fixed PRG, saw ${subroutine.CpuAddress:X4}.");
        });

        Assert.True(
            shared.Report.FixedPayloadBytes + 64 < control.Report.FixedPayloadBytes,
            $"shared={shared.Report.FixedPayloadBytes}, control={control.Report.FixedPayloadBytes}");

        var sharedSteady = ObserveSteadyState(shared);
        var controlSteady = ObserveSteadyState(control);

        Assert.Equal(SteadyStateFrames, sharedSteady.PhysicalFrames);
        Assert.Equal(SteadyStateFrames, sharedSteady.LogicalTicks);
        Assert.Equal(1, sharedSteady.ResetCount);
        Assert.Equal(0, sharedSteady.UnsafePpuWrites);
        Assert.Equal(0, sharedSteady.UnsafeOamWrites);

        // The call overhead is a real cost and is bounded rather than assumed away. One NTSC
        // frame is 29780 CPU cycles; sharing may not spend more than ~1% of it. A rolled
        // probe grid measured +423 here and fails this budget, so the bound discriminates.
        Assert.True(
            sharedSteady.PeakTickCycles <= controlSteady.PeakTickCycles + 256,
            $"shared peak={sharedSteady.PeakTickCycles}, control peak={controlSteady.PeakTickCycles}");
        Assert.True(
            sharedSteady.PeakTickCycles < NtscCyclesPerFrame,
            $"shared peak={sharedSteady.PeakTickCycles} must complete inside one physical frame.");
    }

    private const int SteadyStateFrames = 120;
    private const int NtscCyclesPerFrame = 29_780;

    private static targetNes::RetroSharp.NES.NesRomBuildResult BuildPlatformerLanding(bool shareRepeatedSdkOperations)
    {
        var sampleDirectory = TestRepository.Directory("samples/platformer-landing");
        return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(sampleDirectory, "src", "main.rcs")),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null,
            shareRepeatedSdkOperations: shareRepeatedSdkOperations);
    }

    private readonly record struct SteadyState(
        int PhysicalFrames,
        long LogicalTicks,
        int PeakTickCycles,
        int ResetCount,
        int UnsafePpuWrites,
        int UnsafeOamWrites);

    private static SteadyState ObserveSteadyState(targetNes::RetroSharp.NES.NesRomBuildResult build)
    {
        var scrollApplied = build.RamAddress("camera.ScrollApplied");
        var cpu = new NesTestCpu(build.Rom);
        cpu.Held.Add("right");
        cpu.TracedRamBytes.Add(scrollApplied);
        cpu.RunFrames(40);

        var startFrame = cpu.PhysicalFrames;
        var startTicks = cpu.VBlankWaitCompletions;
        var startNmi = cpu.NmiCompletionCycles.Count;
        var startWrite = cpu.RamByteWrites.Count;
        var startPpu = cpu.PpuWrites.Count;
        var startOam = cpu.OamWrites.Count;
        cpu.RunFrames(startFrame + SteadyStateFrames);

        var nmiCycles = cpu.NmiCompletionCycles.Skip(startNmi).ToArray();
        var publications = cpu.RamByteWrites
            .Skip(startWrite)
            .Where(write =>
                write.Address == scrollApplied &&
                write.Value == Portable2DNesCamera.CameraPublicationStateReady)
            .ToArray();
        var tickCycles = nmiCycles
            .Zip(nmiCycles.Skip(1), (start, end) => (Start: start, End: end))
            .Select(window => publications
                .Where(write => write.Cycle >= window.Start && write.Cycle < window.End)
                .Select(write => write.Cycle - window.Start)
                .DefaultIfEmpty()
                .Max())
            .Where(cycles => cycles > 0)
            .ToArray();

        return new SteadyState(
            cpu.PhysicalFrames - startFrame,
            cpu.VBlankWaitCompletions - startTicks,
            tickCycles.Length == 0 ? -1 : (int)tickCycles.Max(),
            cpu.ResetCount,
            cpu.PpuWrites.Skip(startPpu).Count(cpu.IsUnsafe),
            cpu.OamWrites.Skip(startOam).Count(cpu.IsUnsafe));
    }

    // Builds the program through the whole NES pipeline, Portable2D's lowering included, sharing repeated SDK
    // operations or not.
    private static targetNes::RetroSharp.NES.NesRomBuildResult BuildSprites(string source, string baseDirectory, bool shareRepeatedSdkOperations) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, baseDirectory, shareRepeatedSdkOperations: shareRepeatedSdkOperations);

    private static int CodeBytes(targetNes::RetroSharp.NES.NesRomBuildResult build) =>
        build.Report.FixedPayloadBytes + build.Report.ProgramR6Bytes;

}
