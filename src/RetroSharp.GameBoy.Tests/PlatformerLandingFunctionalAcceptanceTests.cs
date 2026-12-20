namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class PlatformerLandingFunctionalAcceptanceTests
{
    private const int PositionTolerance = 8;

    [Fact]
    public void Exact_production_rom_exposes_deterministic_platformer_mechanics_evidence()
    {
        var sourcePath = TestRepository.File("samples/platformer-landing/src/main.rcs");
        var sampleDirectory = TestRepository.Path("samples/platformer-landing");
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            File.ReadAllText(sourcePath),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        Assert.Equal("gb-rom-only-current", build.Report.SelectedProfile);
        var packedWorld = WorldPackSerializer.Deserialize(Assert.IsType<GameBoyPackedMap>(program.BackgroundImage.PackedMap).Bytes);
        Assert.Equal(4, packedWorld.Descriptor.ChunkColumns);
        Assert.Equal(3, packedWorld.Descriptor.ChunkRows);
        Assert.Equal(12, packedWorld.Chunks.Count);

        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        AssertVariable(variables, "player.x", "i16", 2);
        AssertVariable(variables, "player.y", "i16", 2);
        AssertVariable(variables, "player.grounded", "bool", 1);
        AssertVariable(variables, "player.jumpCount", "u8", 1);
        AssertVariable(variables, "player.landingCount", "u8", 1);
        AssertVariable(variables, "player.gameplayResetCount", "u8", 1);
        AssertVariable(variables, "player.supportProbeCount", "u8", 1);
        AssertVariable(variables, "player.wallContactCount", "u8", 1);
        AssertVariable(variables, "view.x", "i16", 2);
    }

    [Fact]
    public void Right_wall_path_crosses_the_word_and_chunk_boundaries_without_penetration_or_reset()
    {
        var sourcePath = TestRepository.File("samples/platformer-landing/src/main.rcs");
        var sampleDirectory = TestRepository.Path("samples/platformer-landing");
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            File.ReadAllText(sourcePath),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        var initialResetCount = cpu.ResetCount;
        var cameraTrajectory = new List<int>();
        var playerTrajectory = new List<int>();

        cpu.Held.Add("right");
        for (var frame = 1; frame <= 420; frame++)
        {
            cpu.RunFrames(frame);
            cameraTrajectory.Add(Word(cpu, variables["view.x"]));
            playerTrajectory.Add(Word(cpu, variables["player.x"]));
        }

        Assert.Contains(255, cameraTrajectory);
        Assert.Contains(256, cameraTrajectory);
        Assert.True(cameraTrajectory.Max() >= 256);
        Assert.InRange(playerTrajectory.Max(), 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.InRange(playerTrajectory[^1], 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.True(cpu.Wram(variables["player.wallContactCount"].Address) > 0);
        Assert.True(cpu.Wram(variables["player.supportProbeCount"].Address) > 0);
        Assert.InRange(Word(cpu, variables["player.y"]), 273 - PositionTolerance, 273 + PositionTolerance);
        Assert.Equal(1, cpu.Wram(variables["player.grounded"].Address));
        Assert.Equal(0, cpu.Wram(variables["player.gameplayResetCount"].Address));
        Assert.Equal(initialResetCount, cpu.ResetCount);
    }

    // #1287: without it, every collision query decoded the pack, and this 32 KB cartridge lost about
    // one gameplay step in eight while it scrolled.
    [Fact]
    public void A_32_kb_build_keeps_its_collision_plane_at_the_top_of_the_rom()
    {
        var sampleDirectory = TestRepository.Path("samples/platformer-landing");
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            File.ReadAllText(TestRepository.File("samples/platformer-landing/src/main.rcs")),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);

        Assert.Equal(32 * 1024, build.Rom.Length);
        Assert.Equal(0x00, build.Rom[0x147]); // ROM only
        var plane = Assert.Single(build.Report.Segments, segment => segment.Owner == "worldpack-collision-plane:default");
        Assert.Equal(build.Rom.Length, plane.PhysicalStart + plane.Length);
        Assert.Contains(build.Report.FixedSymbols.Keys, label => label == GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel);
    }

    [Fact]
    public void Authored_timeline_returns_jumps_lands_then_resets_once_after_the_real_fall()
    {
        var sourcePath = TestRepository.File("samples/platformer-landing/src/main.rcs");
        var sampleDirectory = TestRepository.Path("samples/platformer-landing");
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            File.ReadAllText(sourcePath),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        var snapshots = new Dictionary<int, Snapshot>();

        for (var frame = 1; frame <= 1240; frame++)
        {
            cpu.Held.Clear();
            if (frame is >= 161 and <= 560) cpu.Held.Add("right");
            if (frame is >= 561 and <= 826) cpu.Held.Add("left");
            if (frame is >= 847 and <= 886) cpu.Held.Add("a");
            if (frame is >= 997 and <= 1155) cpu.Held.Add("left");
            cpu.RunFrames(frame);
            snapshots[frame] = new(
                Word(cpu, variables["player.x"]),
                Word(cpu, variables["player.y"]),
                Word(cpu, variables["view.x"]),
                Byte(cpu, variables["player.grounded"]),
                Byte(cpu, variables["player.jumpCount"]),
                Byte(cpu, variables["player.landingCount"]),
                Byte(cpu, variables["player.gameplayResetCount"]),
                Byte(cpu, variables["player.supportProbeCount"]),
                Byte(cpu, variables["player.wallContactCount"]));
        }

        Assert.InRange(snapshots[160].PlayerX, 72 - PositionTolerance, 72 + PositionTolerance);
        Assert.InRange(snapshots[160].PlayerY, 273 - PositionTolerance, 273 + PositionTolerance);
        Assert.Equal(0, snapshots[160].CameraX);
        Assert.Equal(1, snapshots[160].Grounded);
        Assert.Equal(0, snapshots[160].JumpCount);
        Assert.Equal(0, snapshots[160].LandingCount);
        Assert.Equal(0, snapshots[160].GameplayResetCount);
        Assert.Equal(0, snapshots[160].WallContactCount);
        Assert.InRange(snapshots[560].PlayerX, 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.InRange(snapshots.Values.Max(snapshot => snapshot.PlayerX), 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.InRange(snapshots[560].CameraX, 270 - PositionTolerance, 270 + PositionTolerance);
        Assert.True(snapshots[560].WallContactCount > 0);
        Assert.Equal(0, snapshots[560].GameplayResetCount);
        Assert.InRange(snapshots[826].PlayerX, 100 - PositionTolerance, 100 + PositionTolerance);
        Assert.InRange(snapshots[826].CameraX, 36 - PositionTolerance, 36 + PositionTolerance);
        Assert.Equal(0, snapshots[826].GameplayResetCount);
        Assert.InRange(snapshots[876].PlayerY, 202 - PositionTolerance, 202 + PositionTolerance);
        Assert.Equal(0, snapshots[876].Grounded);
        Assert.InRange(snapshots.Where(item => item.Key is >= 847 and <= 996).Min(item => item.Value.PlayerY), 202 - PositionTolerance, 202 + PositionTolerance);
        Assert.InRange(snapshots[996].PlayerY, 273 - PositionTolerance, 273 + PositionTolerance);
        Assert.Equal(1, snapshots[996].Grounded);
        Assert.Equal(1, snapshots[996].JumpCount);
        Assert.Equal(1, snapshots[996].LandingCount);
        Assert.All(snapshots.Where(item => item.Key < 997), item => Assert.Equal(0, item.Value.GameplayResetCount));
        Assert.Contains(snapshots.Where(item => item.Key >= 997), item => item.Value.PlayerY > 273);
        Assert.All(snapshots.Values, snapshot => Assert.InRange(snapshot.GameplayResetCount, 0, 1));
        Assert.Equal(1, snapshots[1240].GameplayResetCount);
        Assert.InRange(snapshots[1240].PlayerY, 273 - PositionTolerance, 273 + PositionTolerance);
        Assert.Equal(1, snapshots[1240].Grounded);
        Assert.Equal(1, snapshots[1240].JumpCount);
        Assert.Equal(1, snapshots[1240].LandingCount);
        Assert.True(snapshots[1240].SupportProbeCount > 0);
    }

    private static void AssertVariable(
        IReadOnlyDictionary<string, GameBoyRuntimeUserVariable> variables,
        string name,
        string type,
        int size)
    {
        var variable = Assert.Contains(name, variables);
        Assert.Equal(type, variable.Type);
        Assert.Equal(size, variable.Size);
    }

    private static int Word(GameBoyTestCpu cpu, GameBoyRuntimeUserVariable variable) =>
        cpu.Wram(variable.Address) | (cpu.Wram((ushort)(variable.Address + 1)) << 8);

    private static int Byte(GameBoyTestCpu cpu, GameBoyRuntimeUserVariable variable) => cpu.Wram(variable.Address);

    private sealed record Snapshot(
        int PlayerX,
        int PlayerY,
        int CameraX,
        int Grounded,
        int JumpCount,
        int LandingCount,
        int GameplayResetCount,
        int SupportProbeCount,
        int WallContactCount);
}
