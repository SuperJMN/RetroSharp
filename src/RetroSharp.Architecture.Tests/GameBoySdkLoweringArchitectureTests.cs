namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

public sealed class GameBoySdkLoweringArchitectureTests
{
    private static readonly PhysicalFileContract[] PhysicalModules =
    [
        new("src/RetroSharp.GameBoy/GameBoyRomLayout.cs", "Cartridge layout and placement have a dedicated physical navigation root.", [typeof(GameBoyRomLayout)]),
        new("src/RetroSharp.GameBoy/GameBoyFramePlan.cs", "Physical frame scheduling has one target-private authority.", [typeof(GameBoyFramePlan)]),
        new("src/RetroSharp.GameBoy/GameBoyRuntimeCompiler.cs", "Runtime compilation has a dedicated physical navigation root.", [typeof(GameBoyRuntimeCompiler)]),
        new("src/RetroSharp.GameBoy/GameBoySdkOperationLowerer.cs", "Portable SDK emission has a dedicated physical navigation root.", [typeof(GameBoySdkOperationLowerer)]),
        new("src/RetroSharp.GameBoy/GbBuilder.cs", "Game Boy byte building has a dedicated physical navigation root.", [typeof(GbBuilder)]),
    ];

    [Fact]
    public void Game_boy_sdk_lowerer_owns_emission_without_delegating_to_runtime_compiler()
    {
        // The Game Boy lowerer takes no operation (#5009): the runtime compiler calls its emitters, never the reverse.
        Assert.DoesNotContain(
            ArchitectureSymbolAssertions.CalledMethods(typeof(GameBoySdkOperationLowerer)),
            method => method.DeclaringType == typeof(GameBoyRuntimeCompiler));
        Assert.Contains(
            ArchitectureSymbolAssertions.CalledMethods(typeof(GameBoyRuntimeCompiler)),
            method => method.DeclaringType == typeof(GameBoySdkOperationLowerer));
    }

    [Fact]
    public void Game_boy_cartridge_runtime_stream_and_byte_modules_are_physically_separate()
    {
        ArchitecturePhysicalAssertions.AssertModuleOwnership(
            "src/RetroSharp.GameBoy/GameBoyRomBuilder.cs",
            PhysicalModules);
    }

    [Fact]
    public void Game_boy_rom_builder_consumes_frame_planning_without_owning_cpu_window_policy()
    {
        var calls = ArchitectureSymbolAssertions.CalledMethods(typeof(GameBoyRomBuilder));
        var lowererCalls = ArchitectureSymbolAssertions.CalledMethods(typeof(GameBoySdkOperationLowerer));

        Assert.Contains(calls, method => method.DeclaringType == typeof(GameBoyFramePlan));
        Assert.Contains(lowererCalls, method => method.DeclaringType == typeof(GameBoyFramePlan));
        Assert.DoesNotContain(calls, method => method.DeclaringType == typeof(SdkCpuWorkReportFactory));
    }

    [Fact]
    public void Game_boy_and_z80_family_targets_keep_camera_streaming_edges_and_worldpack_emitters_in_portable2d()
    {
        var gbTypes = typeof(GameBoyRomBuilder).Assembly.GetTypes();
        var z80Types = typeof(Z80FamilyBuilder).Assembly.GetTypes();

        // No WorldPack runtime/emitter types or camera commit/streaming/start/shown-once types remain in RetroSharp.GameBoy
        // (only the target-neutral lowering seam types in RetroSharp.GameBoy.Lowering).
        var forbiddenGbTypeNames = new[]
        {
            "WorldPackRuntime",
            "WorldPackDecoder",
            "WorldPackCollisionLookup",
            "WorldPackVisualLookup",
            "WorldPackSm83",
            "WorldPackInspector",
            "PackedCamera",
            "CameraStart",
            "SceneShownOnce",
        };
        var gbTypeViolations = gbTypes
            .Where(type => type.Namespace != "RetroSharp.GameBoy.Lowering" && type.DeclaringType != typeof(GameBoyRuntimeMemoryLayout))
            .Where(type => forbiddenGbTypeNames.Any(token => type.Name.Contains(token, StringComparison.Ordinal)))
            .Select(type => type.FullName!)
            .ToArray();
        Assert.Empty(gbTypeViolations);

        // GameBoySdkOperationLowerer no longer declares camera commit/streaming/edge methods.
        var lowererMethods = typeof(GameBoySdkOperationLowerer)
            .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToArray();
        var forbiddenLowererTokens = new[]
        {
            "ApplyCamera",
            "CameraCommit",
            "PackedCamera",
            "CameraEdge",
            "StreamColumn",
            "StreamRow",
        };
        var lowererViolations = lowererMethods
            .Where(name => forbiddenLowererTokens.Any(token => name.Contains(token, StringComparison.Ordinal)))
            .ToArray();
        Assert.Empty(lowererViolations);

        // No camera-edge types remain in RetroSharp.Z80Family.
        var z80TypeViolations = z80Types
            .Where(type => type.Name.Contains("Camera", StringComparison.Ordinal))
            .Select(type => type.FullName!)
            .ToArray();
        Assert.Empty(z80TypeViolations);

        // Non-vacuous check: the moved runtimes live in Portable2D's target libraries.
        var root = TestRepository.Root();
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.GameBoy", "Portable2DGameBoyCamera.cs")));
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.GameBoy", "GameBoyWorldPackRuntime.cs")));
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.Z80Family", "Portable2DZ80FamilyCameraEdges.cs")));
    }
}
