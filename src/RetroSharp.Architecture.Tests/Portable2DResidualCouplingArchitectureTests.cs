namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using RetroSharp.GameBoy;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

public sealed class Portable2DResidualCouplingArchitectureTests
{
    private static readonly Dictionary<TargetIntrinsicOperation, string> DocumentedTargetIntrinsicRoles = new()
    {
        [TargetIntrinsicOperation.WaitVBlank] = "Hardware work: wait for a fresh vertical blank and drain queued transfers",
        [TargetIntrinsicOperation.QueueCellWrite] = "Hardware work: a background cell's tile, written in the next vertical blank",
        [TargetIntrinsicOperation.ReadCellWriteRoom] = "Hardware work: the cell writes the next vertical blank still takes",
        [TargetIntrinsicOperation.FlushCellWrites] = "Hardware work: the queued cell writes, written now while the display is held off",
        [TargetIntrinsicOperation.ReadPad] = "Hardware work: the buttons held now, in the portable bit order",
        [TargetIntrinsicOperation.WriteBatteryRam] = "Hardware work: a storage's bytes, written to the battery-backed RAM",
        [TargetIntrinsicOperation.ReadBatteryRam] = "Hardware work: a storage's bytes, read from the battery-backed RAM",
        [TargetIntrinsicOperation.ReadBatteryRamByte] = "Hardware work: one byte of the battery-backed RAM, read",
        [TargetIntrinsicOperation.WriteBatteryRamByte] = "Hardware work: one byte of the battery-backed RAM, written",
        [TargetIntrinsicOperation.ReadBatteryRamBytes] = "Hardware work: the byte capacity of the battery-backed RAM partition",
        [TargetIntrinsicOperation.SetSpriteEntry] = "Hardware work: one entry of the shadow sprite table, published at the next frame boundary",
        [TargetIntrinsicOperation.UploadTiles] = "Hardware work: schedule background pattern transfers during VBlank",
        [TargetIntrinsicOperation.HoldTileUploads] = "Hardware work: suspend or resume pending background pattern transfers",
        [TargetIntrinsicOperation.SetScroll] = "Hardware work: background scroll published at the next frame boundary",
        [TargetIntrinsicOperation.WritePalette] = "Hardware work: one byte of the palette memory, shown from the next frame boundary",
        [TargetIntrinsicOperation.ReadPalette] = "Hardware work: the byte of the palette memory shown from the next frame boundary",
        [TargetIntrinsicOperation.ReadBankByte] = "Hardware work: one byte of a named read-only ROM data table at a 16-bit offset, restoring the flow bank",
    };

    private static readonly string[] ObsoleteTransitionalOperationNames =
    [
        "PollInput",
        "InputPoll",
        "ButtonDown",
        "InputIsDown",
        "ButtonJustPressed",
        "InputWasPressed",
        "ButtonJustReleased",
        "InputWasReleased",
        "ButtonHoldTicks",
        "InputHoldTicks",
        "CameraAabbTiles",
        "CameraAabbHitTop",
        "CameraVerticalScrollMax",
        "AnimationFrame",
        "AnimationAdvance",
        "SetBackgroundAnimationEnabled",
        "BackgroundAnimationControl",
        "PaletteSet",
        "RawPalette",
        "PaletteBackground",
        "PaletteSprite",
        "TilemapSet",
        "TilemapFill",
        "SfxStop",
        "SfxPlay",
        "BeginWorldActivation",
        "AdvanceWorldActivation",
        "IsWorldActive",
        "IsWorldActivating",
        "ShowHeldWorld",
        "PlaceHeldWorldCamera",
        "HoldWorldDisplay",
        "HasDisplayFrames",
        "InitializeCamera",
        "SetCameraPosition",
        "ReadCameraX",
        "ReadCameraY",
        "ApplyCamera",
        "ReadWorldTileFlags",
        "ScanWorldTileKinds",
        "CollectWorldTiles",
        "SetWorldTile",
        "ReadWorldTileChange",
    ];

    private static readonly string[] PluginOperationIds =
    [
        Portable2DPlugin.WorldRunOperationId,
        Portable2DPlugin.ChangeCountOperationId,
        Portable2DPlugin.ChangeCellOperationId,
        Portable2DPlugin.ChangeFlagsOperationId,
        Portable2DPlugin.ChangeRowOperationId,
        Portable2DPlugin.WorldAabbTilesOperationId,
        Portable2DPlugin.WorldAabbHitTopOperationId,
        Portable2DPlugin.WorldTileKindScanOperationId,
        Portable2DPlugin.WorldTileFlagsAtOperationId,
        Portable2DPlugin.WorldCollectOperationId,
        Portable2DPlugin.WorldSetTileOperationId,
        Portable2DPlugin.WorldTileChangeOperationId,
        Portable2DPlugin.CameraAabbTilesOperationId,
        Portable2DPlugin.CameraAabbHitTopOperationId,
        Portable2DPlugin.CameraVerticalScrollMaxOperationId,
        Portable2DPlugin.CameraFollowVerticalLimitOperationId,
        Portable2DPlugin.CameraInitOperationId,
        Portable2DPlugin.CameraSetPositionOperationId,
        Portable2DPlugin.CameraApplyOperationId,
        Portable2DPlugin.CameraXOperationId,
        Portable2DPlugin.CameraYOperationId,
        Portable2DPlugin.SpriteWidthOperationId,
        Portable2DPlugin.SpriteDrawOperationId,
        Portable2DPlugin.SpriteDrawTransformedOperationId,
        Portable2DPlugin.AnimationClipResourceId,
        Portable2DPlugin.AnimationFrameOperationId,
        Portable2DPlugin.AnimationAdvanceOperationId,
        Portable2DPlugin.AudioInitOperationId,
        Portable2DPlugin.AudioUpdateOperationId,
        Portable2DPlugin.MusicPlayOperationId,
        Portable2DPlugin.MusicStopOperationId,
        Portable2DPlugin.SfxStopOperationId,
        Portable2DPlugin.SfxPlayOperationId,
        Portable2DPlugin.WorldBeginActivateOperationId,
        Portable2DPlugin.WorldAdvanceActivationOperationId,
        Portable2DPlugin.WorldIsActiveOperationId,
        Portable2DPlugin.WorldIsActivatingOperationId,
        Portable2DPlugin.WorldActivatedColorsOperationId,
        Portable2DPlugin.WorldPreparedOperationId,
        Portable2DPlugin.WorldCommitOperationId,
        Portable2DPlugin.WorldShowOperationId,
        Portable2DPlugin.WorldPlaceOperationId,
        Portable2DPlugin.WorldHoldOperationId,
        Portable2DPlugin.WorldDisplayFramesOperationId,
        Portable2DPlugin.ScenePageOperationId,
        Portable2DPlugin.SpriteEffectPaletteOperationId,
        Portable2DPlugin.SpriteEffectAskedOperationId,
        Portable2DPlugin.SpriteEffectShowLevelOperationId,
        Portable2DPlugin.SpriteEffectEntryOperationId,
        Portable2DPlugin.SpriteEffectBaseEntryOperationId,
        Portable2DPlugin.SpriteEffectEntriesOperationId,
    ];

    [Fact]
    public void Every_target_intrinsic_operation_has_an_explicit_documented_role_per_census()
    {
        var allOperations = Enum.GetValues<TargetIntrinsicOperation>();
        Assert.Equal(DocumentedTargetIntrinsicRoles.Count, allOperations.Length);
        foreach (var operation in allOperations)
        {
            Assert.True(
                DocumentedTargetIntrinsicRoles.ContainsKey(operation),
                $"TargetIntrinsicOperation.{operation} lacks an explicit documented census role.");
        }
    }

    [Fact]
    public void Obsolete_transitional_compiler_intrinsic_operations_are_not_present()
    {
        var existingOperations = Enum.GetNames<TargetIntrinsicOperation>();

        foreach (var obsolete in ObsoleteTransitionalOperationNames)
        {
            Assert.DoesNotContain(obsolete, existingOperations);
        }
    }

    [Fact]
    public void Base_target_catalogs_do_not_register_high_level_portable2d_plugin_operations()
    {
        foreach (var operationId in PluginOperationIds)
        {
            Assert.False(
                GameBoyTarget.Intrinsics.TryResolve(operationId, out _),
                $"GameBoy base catalog unexpectedly resolves Portable2D operation '{operationId}'.");
            Assert.False(
                NesTarget.Intrinsics.TryResolve(operationId, out _),
                $"NES base catalog unexpectedly resolves Portable2D operation '{operationId}'.");
        }
    }

    [Fact]
    public void Compiler_assemblies_have_no_production_reference_to_concrete_portable2d_plugin()
    {
        Assembly[] compilerAssemblies =
        [
            typeof(RetroSharp.Sdk.CompilerModel.TargetIntrinsicCatalog).Assembly,
            typeof(RetroSharp.Parser.RetroSharpParser).Assembly,
            typeof(RetroSharp.Language.Frontend.LanguageFrontend).Assembly,
            typeof(RetroSharp.Sdk.SdkLibraryRegistry).Assembly,
            typeof(RetroSharp.GameBoy.GameBoyTarget).Assembly,
            typeof(RetroSharp.NES.NesTarget).Assembly,
            typeof(RetroSharp.Cli.CliRunner).Assembly,
        ];

        const string forbiddenReference = "RetroSharp.Sdk.Plugins.Portable2D";

        foreach (var assembly in compilerAssemblies)
        {
            var referencedAssemblies = assembly.GetReferencedAssemblies().Select(reference => reference.Name);
            Assert.DoesNotContain(forbiddenReference, referencedAssemblies);
        }
    }

    [Fact]
    public void Portable2D_plugin_descriptor_registers_the_migrated_family_entry_points()
    {
        var plugin = Portable2DPlugin.Create();

        Assert.Equal("RetroSharp.Portable2D", plugin.Id);
        Assert.Equal("RetroSharp.Portable2D", plugin.SourcePackage.ImportPath);

        // 1. Sprite family
        Assert.Contains(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.SpriteAssetResourceId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SpriteWidthOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SpriteDrawOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SpriteDrawTransformedOperationId);

        // 2. Animation family
        Assert.Contains(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.AnimationClipResourceId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.AnimationFrameOperationId);

        // 3. Palettes & Tilemaps
        Assert.Contains(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.RawPaletteResourceId);

        // 4. World family
        Assert.Contains(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.WorldAssetResourceId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldBeginActivateOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldAdvanceActivationOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldIsActiveOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldIsActivatingOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldActivatedColorsOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldPreparedOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldCommitOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldShowOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldPlaceOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldHoldOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldDisplayFramesOperationId);

        // 5. Audio / SFX / Music
        Assert.Contains(plugin.ResourceDeclarations, resource => resource.ResourceId == Portable2DPlugin.MusicAssetResourceId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.AudioInitOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.AudioUpdateOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.MusicPlayOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.MusicStopOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SfxPlayOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.SfxStopOperationId);

        // 6. World collision queries and camera set-up, step, queries and limits
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldAabbTilesOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldAabbHitTopOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldTileKindScanOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldTileFlagsAtOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldCollectOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldSetTileOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.WorldTileChangeOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraAabbTilesOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraAabbHitTopOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraVerticalScrollMaxOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraFollowVerticalLimitOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraInitOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraSetPositionOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraApplyOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraXOperationId);
        Assert.Contains(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.CameraYOperationId);

        // 7. Every operation lowers on every supported target
        Assert.All(plugin.Operations, operation => RegisteredTargets.AssertEveryTargetHas(
            plugin.TargetLoweringHooks.Where(hook => hook.OperationId == operation.OperationId).Select(hook => hook.TargetId),
            $"The {operation.OperationId} target lowering hook"));
    }
}
