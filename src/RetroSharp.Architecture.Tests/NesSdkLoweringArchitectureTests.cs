namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

public sealed class NesSdkLoweringArchitectureTests
{
    private static readonly PhysicalFileContract[] PhysicalModules =
    [
        new("src/RetroSharp.NES/NesCartridgeLayout.cs", "Cartridge layout and placement have a dedicated physical navigation root.", [typeof(NesCartridgeLayout)]),
        new("src/RetroSharp.NES/NesPhysicalFrameScheduler.cs", "Physical frame scheduling has one executable target-private authority.", [typeof(NesPhysicalFrameScheduler)]),
        new("src/RetroSharp.NES/NesFramePlan.cs", "Validated frame policy remains private to the executable scheduler.", [typeof(NesFramePlan)]),
        new("src/RetroSharp.NES/NesOamPublicationSchedule.cs", "Sequential retained OAM bytes and cost have one scheduler-owned module.", [typeof(NesOamPublicationSchedule)]),
        new("src/RetroSharp.NES/NesRuntimeCompiler.cs", "Runtime compilation has a dedicated physical navigation root.", [typeof(NesRuntimeCompiler)]),
        new("src/RetroSharp.NES/NesSdkOperationLowerer.cs", "Portable SDK emission has a dedicated physical navigation root.", [typeof(NesSdkOperationLowerer)]),
        new("src/RetroSharp.NES/PrgBuilder.cs", "NES PRG byte building has a dedicated physical navigation root.", [typeof(PrgBuilder)]),
    ];

    [Fact]
    public void Nes_cartridge_runtime_stream_and_prg_modules_are_physically_separate()
    {
        ArchitecturePhysicalAssertions.AssertModuleOwnership(
            "src/RetroSharp.NES/NesRomBuilder.cs",
            PhysicalModules);
    }

    [Fact]
    public void Nes_production_consumes_frame_policy_only_through_the_scheduler()
    {
        const BindingFlags declaredMembers =
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.Instance |
            BindingFlags.Static |
            BindingFlags.DeclaredOnly;
        var calls = ArchitectureSymbolAssertions.CalledMethods(typeof(NesRomBuilder));
        var lowererCalls = ArchitectureSymbolAssertions.CalledMethods(typeof(NesSdkOperationLowerer));
        var nonOwners = typeof(NesFramePlan).Assembly
            .GetTypes()
            .Where(type => !ArchitectureSymbolAssertions.IsOwnedBy(type, typeof(NesFramePlan)) &&
                           !ArchitectureSymbolAssertions.IsOwnedBy(type, typeof(NesPhysicalFrameScheduler)))
            .ToArray();

        Assert.Contains(calls, method => method.DeclaringType == typeof(NesPhysicalFrameScheduler));
        Assert.Contains(lowererCalls, method => method.DeclaringType == typeof(NesPhysicalFrameScheduler));
        Assert.DoesNotContain(nonOwners, type =>
            ArchitectureSymbolAssertions.CalledMethods(type)
                .Any(method => method.DeclaringType == typeof(NesFramePlan)));
        Assert.DoesNotContain(nonOwners, type =>
            type.GetFields(declaredMembers).Any(field => field.FieldType == typeof(NesFramePlan)));
        Assert.DoesNotContain(nonOwners, type =>
            type.GetMethods(declaredMembers).Any(method =>
                method.ReturnType == typeof(NesFramePlan) ||
                method.GetParameters().Any(parameter => parameter.ParameterType == typeof(NesFramePlan))));
        Assert.DoesNotContain(calls, method => method.DeclaringType == typeof(SdkCpuWorkReportFactory));
    }

    [Fact]
    public void Nes_frame_scheduler_is_the_executable_frame_policy_authority()
    {
        var schedulerCalls = ArchitectureSymbolAssertions.CalledMethods(typeof(NesPhysicalFrameScheduler));

        Assert.Contains(schedulerCalls, method => method.DeclaringType == typeof(NesFramePlan));
    }

    [Fact]
    public void Nes_production_consumes_oam_publication_schedule_only_through_the_scheduler()
    {
        const BindingFlags declaredMembers =
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.Instance |
            BindingFlags.Static |
            BindingFlags.DeclaredOnly;
        var consumers = typeof(NesOamPublicationSchedule).Assembly
            .GetTypes()
            .Where(type => type != typeof(NesOamPublicationSchedule) &&
                           type != typeof(NesPhysicalFrameScheduler))
            .Where(type =>
                ArchitectureSymbolAssertions.CalledMethods(type)
                    .Any(method => method.DeclaringType == typeof(NesOamPublicationSchedule)) ||
                type.GetFields(declaredMembers)
                    .Any(field => field.FieldType == typeof(NesOamPublicationSchedule)) ||
                type.GetMethods(declaredMembers)
                    .Any(method =>
                        method.ReturnType == typeof(NesOamPublicationSchedule) ||
                        method.GetParameters().Any(parameter =>
                            parameter.ParameterType == typeof(NesOamPublicationSchedule))))
            .ToArray();

        Assert.Contains(
            ArchitectureSymbolAssertions.CalledMethods(typeof(NesPhysicalFrameScheduler)),
            method => method.DeclaringType == typeof(NesOamPublicationSchedule));
        Assert.Empty(consumers);
    }

    [Fact]
    public void Nes_camera_staging_policy_does_not_leak_phase_constants_to_the_lowerer()
    {
        var schedulerMethods = typeof(NesPhysicalFrameScheduler)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.Contains(schedulerMethods, method =>
            method.ReturnType == typeof(void) &&
            method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(
                [typeof(NesPackedColumnCommit), typeof(string)]));
        Assert.Contains(schedulerMethods, method =>
            method.ReturnType == typeof(void) &&
            method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(
                [typeof(long), typeof(int), typeof(int), typeof(string)]));
        Assert.DoesNotContain(schedulerMethods, method =>
            method.ReturnType.IsGenericType &&
            method.ReturnType.GetGenericTypeDefinition() == typeof(ValueTuple<,>));
    }

    [Fact]
    public void Nes_scheduler_uses_closed_transfer_commands_and_leaves_camera_work_to_extensions()
    {
        var schedulerCalls = ArchitectureSymbolAssertions.CalledMethods(typeof(NesPhysicalFrameScheduler));
        var schedulerLowererCalls = schedulerCalls
            .Where(method => method.DeclaringType == typeof(NesSdkOperationLowerer))
            .ToArray();
        Assert.NotEmpty(schedulerLowererCalls);
        Assert.All(schedulerLowererCalls, method => Assert.Contains(
            method.GetParameters(),
            parameter => parameter.ParameterType == typeof(NesVideoSafeTransfer)));

        Assert.DoesNotContain(schedulerCalls, method => method.DeclaringType == typeof(INesScrollEmitter));
        Assert.Contains(schedulerCalls, method => method.DeclaringType == typeof(NesVideoSafeTransfer.ExtensionWork));
    }

    [Fact]
    public void Nes_target_keeps_camera_streaming_scene_rows_and_worldpack_emitters_in_portable2d()
    {
        var nesTypes = typeof(NesRomBuilder).Assembly.GetTypes();

        // No WorldPack runtime/emitter types or camera commit/streaming/raw-column types remain in RetroSharp.NES
        // (only the target-neutral lowering seam types in RetroSharp.NES.Lowering).
        var forbiddenNesTypeNames = new[]
        {
            "WorldPackRuntime",
            "WorldPackDecoder",
            "WorldPackCollisionLookup",
            "WorldPackVisualLookup",
            "WorldPackCoordinate",
            "WorldPackPrg",
            "WorldPackInspector",
            "UniformWorldPacks",
            "WorldMapDataEmitter",
            "PackedCamera",
            "PackedWholeColumn",
            "RawColumnCommit",
            "NesCellRows",
        };
        var nesTypeViolations = nesTypes
            .Where(type => type.Namespace != "RetroSharp.NES.Lowering" && type.DeclaringType != typeof(NesRuntimeMemoryLayout))
            .Where(type => forbiddenNesTypeNames.Any(token => type.Name.Contains(token, StringComparison.Ordinal)))
            .Select(type => type.FullName!)
            .ToArray();
        Assert.Empty(nesTypeViolations);

        // NesSdkOperationLowerer no longer declares camera commit/streaming/scene-rows methods.
        var lowererMethods = typeof(NesSdkOperationLowerer)
            .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToArray();
        var forbiddenLowererTokens = new[]
        {
            "ApplyCamera",
            "PackedCamera",
            "RawPendingCamera",
            "StaticColumn",
            "StreamMapColumn",
            "StreamMapRow",
            "EmitSceneRows",
            "ConfigureSceneRows",
        };
        var lowererViolations = lowererMethods
            .Where(name => name == "KeepsColumnLead" || forbiddenLowererTokens.Any(token => name.Contains(token, StringComparison.Ordinal)))
            .ToArray();
        Assert.Empty(lowererViolations);

        // NesMachineExtension no longer performs library-side R6 bank placement or reflection-based NMI overrides.
        var extensionMembers = typeof(NesMachineExtension)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(member => member.Name)
            .ToArray();
        Assert.DoesNotContain("PlaceR6Segments", extensionMembers);
        Assert.DoesNotContain("OverridesNmiVBlankWork", extensionMembers);

        // Non-vacuous check: the moved runtimes live in Portable2D's NES library.
        var root = TestRepository.Root();
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.NES", "Portable2DNesCamera.cs")));
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.NES", "NesWorldPackRuntime.cs")));
        Assert.True(File.Exists(Path.Combine(root, "src", "RetroSharp.Sdk.Portable2D.NES", "NesPackedCameraRuntime.cs")));
    }
}
