namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using RetroSharp.Sdk.Portable2D.GameBoy;

public sealed class FullStage1BaselineTests
{
    [Fact]
    public void Full_stage1_fixture_pack_is_embedded_once_with_exact_offsets()
    {
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            FullStage1ValidationFixture.MapPath,
            GameBoyBackgroundImage.FirstTile);
        var first = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            FullStage1ValidationFixture.Source,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var second = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            FullStage1ValidationFixture.Source,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        // A pack that straddles the 16 KB boundary of a 32 KB ROM is reported as one segment per bank, back to back.
        var segments = first.Report.Segments.Where(item => item.Owner == "worldpack:default").ToArray();
        var segment = segments[0];
        var packLength = segments.Sum(item => item.Length);
        Assert.Equal(segment.PhysicalStart + packLength, segments[^1].PhysicalStart + segments[^1].Length);

        Assert.Equal(60, canonical.Pack.Chunks.Count);
        Assert.Equal(48u, canonical.Pack.Descriptor.CollisionProfilesOffset);
        Assert.Equal(60u, canonical.Pack.Descriptor.TargetExpansionsOffset);
        Assert.Equal(272u, canonical.Pack.Descriptor.DirectoryOffset);
        Assert.Equal(1_472u, canonical.Pack.Descriptor.ChunkDataOffset);
        Assert.Equal(canonical.SerializedBytes.Length, packLength);
        Assert.InRange(canonical.SerializedBytes.Length, checked((int)canonical.Pack.Descriptor.ChunkDataOffset), 7_712);
        Assert.Equal(canonical.SerializedBytes, first.Rom.AsSpan(segment.PhysicalStart, packLength).ToArray());
        Assert.DoesNotContain(first.Report.Segments, item => item.Owner.StartsWith("legacy-world-data", StringComparison.Ordinal));
        Assert.Equal(first.Rom, second.Rom);
        Assert.Equal(first.Report.Segments, second.Report.Segments);
    }

    [Fact]
    public void Full_stage1_fixture_world_pack_matches_the_raw_importer_and_is_deterministic()
    {
        var firstGeneratedTile = GameBoyBackgroundImage.FirstTile;
        var raw = GameBoyTiledMapImporter.Load(FullStage1ValidationFixture.MapPath, firstGeneratedTile);
        var first = GameBoyTiledMapImporter.CompileWorldPack(FullStage1ValidationFixture.MapPath, firstGeneratedTile);
        var second = GameBoyTiledMapImporter.CompileWorldPack(FullStage1ValidationFixture.MapPath, firstGeneratedTile);
        var decoded = WorldPackSerializer.Deserialize(first.SerializedBytes);

        Assert.Equal(53, first.Pack.Descriptor.VisualMetatileCount);
        Assert.Equal(3, first.Pack.Descriptor.CollisionProfileCount);
        Assert.Equal(60, first.Pack.Chunks.Count);
        Assert.True(first.SerializedBytes.Length <= 7_712, $"GB WorldPack used {first.SerializedBytes.Length} bytes.");
        Assert.Equal(first.SerializedBytes, second.SerializedBytes);
        Assert.Equal(raw.GeneratedTileData, first.GeneratedTileData);
        Assert.Equal(raw.WorldTileIds, Enumerable.Range(0, raw.WorldTileIds.Length)
            .Select(index => (int)decoded.TargetCellAt(index % raw.Width, index / raw.Width)[0]));
        Assert.Equal(raw.WorldFlags, Enumerable.Range(0, raw.WorldFlags.Length)
            .Select(index => decoded.CollisionAt(index % raw.Width, index / raw.Width)));
    }

    [Fact]
    public void External_tsj_background_world_map_round_trips_through_game_boy_world_pack()
    {
        var mapPath = TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj");
        var raw = GameBoyTiledMapImporter.Load(mapPath, GameBoyBackgroundImage.FirstTile);
        var compiled = GameBoyTiledMapImporter.CompileWorldPack(mapPath, GameBoyBackgroundImage.FirstTile);
        var decoded = WorldPackSerializer.Deserialize(compiled.SerializedBytes);

        Assert.Equal(raw.GeneratedTileData, compiled.GeneratedTileData);
        Assert.Equal(raw.WorldTileIds, Enumerable.Range(0, raw.WorldTileIds.Length)
            .Select(index => (int)decoded.TargetCellAt(index % raw.Width, index / raw.Width)[0]));
        Assert.Equal(raw.WorldFlags, Enumerable.Range(0, raw.WorldFlags.Length)
            .Select(index => decoded.CollisionAt(index % raw.Width, index / raw.Width)));
        Assert.All(compiled.Pack.Chunks, chunk =>
        {
            Assert.InRange(
                chunk.Directory.VisualOffset + chunk.Directory.VisualStoredBytes,
                0u,
                checked((uint)compiled.SerializedBytes.Length));
            Assert.InRange(
                chunk.Directory.CollisionOffset + chunk.Directory.CollisionStoredBytes,
                0u,
                checked((uint)compiled.SerializedBytes.Length));
        });
    }
}
