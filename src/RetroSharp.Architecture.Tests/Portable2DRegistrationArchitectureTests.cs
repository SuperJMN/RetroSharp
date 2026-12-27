namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// A portable SDK 2D operation is declared once in the plugin, registered once in the neutral model (its
/// <see cref="SpriteDraw"/> record, its catalog entry and its collector or contract entry) and emitted by
/// each target that implements it. These keep the registrations that once repeated per target or per operation from coming back.
/// </summary>
public sealed class Portable2DRegistrationArchitectureTests
{
    private static readonly string[] OperationIdOwners =
    [
        // Declares the compiler's copy of the ids.
        "src/RetroSharp.Sdk.Portable2D/OperationModel/Portable2DIds.cs",
        // The draw and width operations the library's operand readers ask about.
        "src/RetroSharp.Sdk.Portable2D/Portable2DAnalysis.PluginOperations.cs",
        // The audio collector's table, which classifies each audio operation as an SdkAudioCall.
        "src/RetroSharp.Sdk.Portable2D/SdkAudioOperationCollector.cs",
        // The contracts of the operations the library lowers.
        "src/RetroSharp.Sdk.Portable2D/Portable2DOperationContracts.cs",
        // The single classification table for Portable2D's scene-activation plugin operations.
        "src/RetroSharp.Sdk.Portable2D/SdkWorldActivationOperations.cs",
        // Classifies the operation behind Scene.Cover, for the program's tilemap sets and the targets' lowerings.
        "src/RetroSharp.Sdk.Portable2D/SdkScenePageOperation.cs",
        // The single classification table for Portable2D's camera plugin operations.
        "src/RetroSharp.Sdk.Portable2D/SdkCameraOperations.cs",
        // The single classification table for Portable2D's collision query plugin operations.
        "src/RetroSharp.Sdk.Portable2D/SdkCollisionOperations.cs",
        // The single classification table for Portable2D's tile-change and collectible plugin operations.
        "src/RetroSharp.Sdk.Portable2D/SdkTileChangeOperations.cs",
        // The one reader of Portable2D's sprite and animation calls, which hands each target their asset, clip and tick.
        "src/RetroSharp.Sdk.Portable2D/SdkSpriteOperations.cs",
        // The single classification table for Portable2D's sprite effect plugin operations.
        "src/RetroSharp.Sdk.Portable2D/SdkSpriteEffectOperations.cs",
    ];

    private static readonly Regex OperationIdReference = new(@"\bPortable2DIds\.\w+OperationIds?\b", RegexOptions.CultureInvariant);

    [Fact]
    public void Only_the_catalog_files_name_a_portable2d_operation_id()
    {
        var root = TestRepository.Root();
        var files = Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Select(project => Path.GetRelativePath(root, project).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(project => !project.EndsWith(".Tests", StringComparison.Ordinal))
            .Where(project => project is not ("src/RetroSharp.Sdk.Plugins.Portable2D" or "src/RetroSharp.Sdk.Plugin.Abstractions"))
            .SelectMany(project => SourceFiles(root, project))
            .ToArray();
        Assert.Contains("src/RetroSharp.GameBoy/GameBoyRuntimeCompiler.TargetLowering.cs", files);
        Assert.Contains("src/RetroSharp.Sdk.Frontend/PluginCallLowering.cs", files);
        Assert.All(OperationIdOwners, owner => Assert.Contains(owner, files));

        var lines = files
            .Where(file => !OperationIdOwners.Contains(file))
            .SelectMany(file => File.ReadLines(Path.Combine(root, file)).Select((line, index) => (file, line, index)))
            .ToArray();
        var named = lines
            .Where(entry => OperationIdReference.IsMatch(entry.line))
            .Select(entry => $"{entry.file}:{entry.index + 1}: {entry.line.Trim()}")
            .ToArray();
        Assert.True(
            named.Length == 0,
            "Choose by an operation's catalog, collector or contract entry instead of comparing its id:"
            + Environment.NewLine + string.Join(Environment.NewLine, named));
    }

    [Fact]
    public void Every_supported_portable2d_operation_lowers_through_one_hook()
    {
        var plugin = Portable2DPlugin.Create();
        var hooks = plugin.TargetLoweringHooks;
        var operations = hooks.GroupBy(hook => hook.OperationId, StringComparer.Ordinal).ToArray();
        Assert.Equal(plugin.Operations.Select(op => op.OperationId).Order(), operations.Select(group => group.Key).Order());

        Assert.All(operations, operation =>
        {
            Assert.Equal(RegisteredTargets.FullPortable2D, operation.Select(hook => hook.TargetId)
                .Where(id => id != "md").Order(StringComparer.Ordinal));
            var first = operation.First();
            Assert.All(operation, hook =>
            {
                Assert.True(
                    SameLowering(first, hook),
                    $"'{operation.Key}' lowers differently on '{hook.TargetId}' than on '{first.TargetId}'; a target "
                    + "specializes it in its own emitter, not in a hook of its own.");
                Assert.Equal(first.ProvidedCapabilities, hook.ProvidedCapabilities);
            });
        });
    }

    // A hook spelled for one target, such as SdkPluginTargetLoweringDescriptor.LibraryEmitter("gb", ...).
    private static readonly Regex PerTargetHook = new(
        @"SdkPluginTargetLoweringDescriptor(?:\.\w+)?\(\s*""\w+""",
        RegexOptions.CultureInvariant);

    [Fact]
    public void The_portable2d_plugin_declares_each_lowering_hook_once_for_all_targets()
    {
        var root = TestRepository.Root();
        var files = SourceFiles(root, "src/RetroSharp.Sdk.Plugins.Portable2D").ToArray();
        Assert.Contains("src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs", files);
        Assert.Contains(files, file => File.ReadAllText(Path.Combine(root, file)).Contains("SdkPluginTargetLoweringDescriptor.LibraryEmitter(target", StringComparison.Ordinal));

        var perTarget = files
            .SelectMany(file => File.ReadLines(Path.Combine(root, file)).Select((line, index) => (file, line, index)))
            .Where(entry => PerTargetHook.IsMatch(entry.line))
            .Select(entry => $"{entry.file}:{entry.index + 1}: {entry.line.Trim()}")
            .ToArray();
        Assert.True(
            perTarget.Length == 0,
            "Declare a lowering hook once inside Lowerings instead of once per target:"
            + Environment.NewLine + string.Join(Environment.NewLine, perTarget));
    }

    private static bool SameLowering(SdkPluginTargetLoweringDescriptor first, SdkPluginTargetLoweringDescriptor second) =>
        Equals(first.Lower, second.Lower)
        && Equals(first.LowerInteger, second.LowerInteger)
        && first.ByLibraryEmitter == second.ByLibraryEmitter;

    private static IEnumerable<string> SourceFiles(string root, string project) =>
        Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(file => !file.Split('/').Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal);
}
