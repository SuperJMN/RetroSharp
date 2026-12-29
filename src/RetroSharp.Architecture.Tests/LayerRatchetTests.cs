namespace RetroSharp.Architecture.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;

public sealed class LayerRatchetTests
{
    // The targets' hardware work a library's source calls (ADR 0019): a new entry is a reviewed edit of this list.
    private static readonly string[] HardwareWork = ["vblank_wait", "vblank_cell_write", "vblank_cell_room", "vblank_cell_flush", "pad_read", "battery_ram_out", "battery_ram_in", "battery_ram_read", "battery_ram_write", "battery_ram_bytes", "sprite_entry_set", "vblank_scroll_set", "vblank_tile_upload", "vblank_tile_upload_hold", "vblank_palette_write", "bank_read"];

    [Fact]
    public void The_catalog_exposes_only_hardware_work()
    {
        var hardware = TargetIntrinsicCatalog.PortableIntrinsics
            .Concat(TargetIntrinsicCatalog.BatteryRam)
            .Concat(TargetIntrinsicCatalog.TileUploads)
            .ToArray();

        Assert.Equal(HardwareWork.Order(StringComparer.Ordinal), hardware.Select(item => item.IntrinsicId).Order(StringComparer.Ordinal));
        Assert.Empty(Enum.GetValues<TargetIntrinsicOperation>().Except(hardware.Select(item => item.Operation)));
    }

    [Fact]
    public void Mega_Drive_registers_only_its_implemented_library_operations()
    {
        var operations = Sdk.Plugins.Portable2D.Portable2DPlugin.Create().TargetLoweringHooks
            .Where(hook => hook.TargetId == "md").Select(hook => hook.OperationId);
        string[] expected = [Portable2DIds.CameraInitOperationId, Portable2DIds.CameraSetPositionOperationId,
            Portable2DIds.CameraApplyOperationId, Portable2DIds.CameraXOperationId, Portable2DIds.CameraYOperationId,
            Portable2DIds.CameraFollowVerticalLimitOperationId, Portable2DIds.CameraVerticalScrollMaxOperationId,
            Portable2DIds.CameraAabbTilesOperationId, Portable2DIds.CameraAabbHitTopOperationId,
            Portable2DIds.WorldAabbTilesOperationId, Portable2DIds.WorldAabbHitTopOperationId, Portable2DIds.WorldTileKindScanOperationId,
            Portable2DIds.WorldCollectOperationId,
            Portable2DIds.WorldSetTileOperationId, Portable2DIds.WorldTileChangeOperationId, Portable2DIds.WorldRunOperationId, Portable2DIds.ChangeCountOperationId, Portable2DIds.ChangeRowOperationId, Portable2DIds.ChangeCellOperationId, Portable2DIds.ChangeFlagsOperationId,
            Portable2DIds.WorldBeginActivateOperationId, Portable2DIds.WorldAdvanceActivationOperationId,
            Portable2DIds.WorldIsActiveOperationId, Portable2DIds.WorldIsActivatingOperationId,
            Portable2DIds.ScenePageOperationId,
            Portable2DIds.WorldHoldOperationId, Portable2DIds.WorldShowOperationId, Portable2DIds.WorldPlaceOperationId, Portable2DIds.WorldDisplayFramesOperationId,
            Portable2DIds.SpriteDrawOperationId, Portable2DIds.SpriteDrawWorldOperationId, Portable2DIds.SpriteDrawTransformedOperationId,
            Portable2DIds.ScreenLevelOperationId, Portable2DIds.SpriteEffectAskedOperationId, Portable2DIds.SpriteEffectPaletteOperationId, Portable2DIds.SpriteEffectShowLevelOperationId,
            Portable2DIds.SpriteWidthOperationId, Portable2DIds.AnimationFrameOperationId, Portable2DIds.AnimationAdvanceOperationId, Portable2DIds.AnimationPoseOperationId,
            Portable2DIds.AudioInitOperationId, Portable2DIds.AudioUpdateOperationId, Portable2DIds.MusicPlayOperationId,
            Portable2DIds.MusicStopOperationId, Portable2DIds.SfxPlayOperationId, Portable2DIds.SfxStopOperationId];
        Assert.Equal(expected.Order(), operations.Order());
    }

    [Fact]
    public void The_only_plugin_target_port_returns_an_integer()
    {
        var ports = new[] { typeof(SdkPluginIntegerResultTargetPort).Assembly, typeof(SpriteDraw).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type.Name.EndsWith("TargetPort", StringComparison.Ordinal));
        Assert.Equal(typeof(SdkPluginIntegerResultTargetPort), Assert.Single(ports));
    }

    [Theory]
    [InlineData(typeof(AddedCameraService), nameof(AddedCameraService))]
    [InlineData(typeof(AddedHardwareServiceWithConceptMember), nameof(AddedHardwareServiceWithConceptMember.ActiveScene))]
    [InlineData(typeof(AddedMemoryService.Camera), nameof(AddedMemoryService.Camera))]
    [InlineData(typeof(AddedParameters), "camera")]
    public void A_library_concept_is_reported_once(Type type, string name) =>
        Assert.EndsWith(name, Assert.Single(SdkHostVocabularyTests.ConceptNames([type])));

    [Fact]
    public void A_hardware_named_service_is_allowed() =>
        Assert.Empty(SdkHostVocabularyTests.ConceptNames([typeof(AddedHardwareService)]));

    private sealed class AddedParameters(int camera)
    {
        public int Value => camera;
    }

    private sealed class AddedCameraService
    {
        public int RamBlock { get; }
    }

    private sealed class AddedHardwareServiceWithConceptMember
    {
        public int ActiveScene { get; }
    }

    private interface IAddedCameraSeam
    {
        int VBlankSlot { get; }
    }

    private sealed class AddedHardwareService : IAddedCameraSeam
    {
        public int RamBlock { get; }

        int IAddedCameraSeam.VBlankSlot => 0;
    }

    private sealed class AddedMemoryService
    {
        public sealed class Camera
        {
            public sealed class Entry
            {
                public int Offset { get; }
            }
        }
    }
}
