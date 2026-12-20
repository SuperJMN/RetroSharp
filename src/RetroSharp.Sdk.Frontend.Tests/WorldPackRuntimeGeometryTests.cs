namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

public sealed class WorldPackRuntimeGeometryTests
{
    [Fact]
    public void Geometry_clips_the_last_chunk_column_and_row()
    {
        var compiled = Compile(sourceWidth: 10, sourceHeight: 11);

        var geometry = WorldPackRuntimeGeometry.Create(compiled.Pack);

        Assert.Equal((10, 11), (geometry.SourceWidth, geometry.SourceHeight));
        Assert.Equal((2, 3), (geometry.LastChunkWidth, geometry.LastChunkHeight));
        Assert.Equal(4, geometry.ChunkCount);
        var lastChunk = compiled.Pack.Chunks[^1].Directory;
        Assert.Equal((lastChunk.ValidWidth, lastChunk.ValidHeight), ((byte)geometry.LastChunkWidth, (byte)geometry.LastChunkHeight));
        Assert.Equal(geometry.LastChunkWidth, WorldPackRuntimeGeometry.LastChunkWidthOf(compiled.Pack.Descriptor));
        Assert.Equal(geometry.LastChunkHeight, WorldPackRuntimeGeometry.LastChunkHeightOf(compiled.Pack.Descriptor));
    }

    [Fact]
    public void Planes_follow_directory_order_with_their_id_widths()
    {
        var compiled = Compile(sourceWidth: 10, sourceHeight: 2);
        var descriptor = compiled.Pack.Descriptor;

        var geometry = WorldPackRuntimeGeometry.Create(compiled.Pack);

        Assert.Equal(compiled.Pack.Chunks.Count * 2, geometry.Planes.Count);
        for (var index = 0; index < compiled.Pack.Chunks.Count; index++)
        {
            var directory = compiled.Pack.Chunks[index].Directory;
            var (visual, collision) = (geometry.Chunks[index].Visual, geometry.Chunks[index].Collision);
            Assert.Equal(new[] { visual, collision }, geometry.Planes.Skip(2 * index).Take(2));
            Assert.Equal(
                (WorldPackPlaneKind.Visual, directory.VisualOffset, directory.VisualStoredBytes, directory.VisualDecodedBytes, descriptor.VisualIdBytes, descriptor.VisualMetatileCount, directory.VisualCodec),
                (visual.Kind, visual.Offset, visual.StoredBytes, visual.DecodedBytes, visual.IdBytes, visual.IdCount, visual.Codec));
            Assert.Equal(
                (WorldPackPlaneKind.Collision, directory.CollisionOffset, directory.CollisionStoredBytes, directory.CollisionDecodedBytes, descriptor.CollisionIdBytes, descriptor.CollisionProfileCount, directory.CollisionCodec),
                (collision.Kind, collision.Offset, collision.StoredBytes, collision.DecodedBytes, collision.IdBytes, collision.IdCount, collision.Codec));
            Assert.Equal(visual.DecodedBytes / visual.IdBytes, visual.DecodedElements);
        }
    }

    [Fact]
    public void Sections_slice_the_serialized_pack_where_the_descriptor_places_them()
    {
        var compiled = Compile(sourceWidth: 10, sourceHeight: 11);
        var bytes = compiled.SerializedBytes;
        var descriptor = compiled.Pack.Descriptor;

        var geometry = WorldPackRuntimeGeometry.Create(compiled.Pack);

        Assert.Equal(bytes[..WorldPackDescriptor.V1HeaderBytes], geometry.Header(bytes));
        Assert.Equal(descriptor.CollisionProfileCount * geometry.MetatileCells, geometry.CollisionProfiles(bytes).Length);
        Assert.Equal(
            compiled.Pack.CollisionProfiles.SelectMany(profile => profile.Flags).Select(flags => (byte)flags),
            geometry.CollisionProfiles(bytes));
        Assert.Equal(compiled.Pack.TargetExpansions.ToArray(), geometry.TargetExpansions(bytes));
        Assert.Equal(geometry.ChunkCount * WorldPackDirectoryLayout.EntryBytes, geometry.Directory(bytes).Length);
    }

    [Fact]
    public void Directory_layout_reads_back_every_entry_field_the_serializer_writes()
    {
        var compiled = Compile(sourceWidth: 10, sourceHeight: 11);
        var bytes = compiled.SerializedBytes;
        var directory = WorldPackRuntimeGeometry.Create(compiled.Pack).Directory(bytes);

        for (var index = 0; index < compiled.Pack.Chunks.Count; index++)
        {
            var entry = directory.AsSpan(index * WorldPackDirectoryLayout.EntryBytes, WorldPackDirectoryLayout.EntryBytes);
            var expected = compiled.Pack.Chunks[index].Directory;
            Assert.Equal(expected.VisualOffset, BitConverter.ToUInt32(entry[WorldPackDirectoryLayout.VisualOffsetField..]));
            Assert.Equal(expected.VisualStoredBytes, BitConverter.ToUInt16(entry[WorldPackDirectoryLayout.VisualStoredBytesField..]));
            Assert.Equal(expected.VisualDecodedBytes, BitConverter.ToUInt16(entry[WorldPackDirectoryLayout.VisualDecodedBytesField..]));
            Assert.Equal(expected.CollisionOffset, BitConverter.ToUInt32(entry[WorldPackDirectoryLayout.CollisionOffsetField..]));
            Assert.Equal(expected.CollisionStoredBytes, BitConverter.ToUInt16(entry[WorldPackDirectoryLayout.CollisionStoredBytesField..]));
            Assert.Equal(expected.CollisionDecodedBytes, BitConverter.ToUInt16(entry[WorldPackDirectoryLayout.CollisionDecodedBytesField..]));
            Assert.Equal(expected.ValidWidth, entry[WorldPackDirectoryLayout.ValidWidthField]);
            Assert.Equal(expected.ValidHeight, entry[WorldPackDirectoryLayout.ValidHeightField]);
            Assert.Equal((byte)expected.VisualCodec, entry[WorldPackDirectoryLayout.VisualCodecField]);
            Assert.Equal((byte)expected.CollisionCodec, entry[WorldPackDirectoryLayout.CollisionCodecField]);
        }
    }

    // A one-tile-per-metatile world of the given size in metatiles, with one visual change so
    // planes do not all share a codec.
    private static SerializedWorldPack Compile(int sourceWidth, int sourceHeight)
    {
        var mapGeometry = new LogicalTiledMapGeometry(
            sourceWidth,
            sourceHeight,
            tileScaleX: 1,
            tileScaleY: 1,
            worldY: 0,
            worldHeight: sourceHeight,
            streamY: 0,
            width: sourceWidth,
            height: sourceHeight,
            expandedWorldY: 0,
            backgroundWidth: sourceWidth,
            backgroundHeight: sourceHeight,
            backgroundOffsetY: 0);
        var tilesets = new[]
        {
            new LogicalTileset(1, "tiles", 8, 8, 2, 2, null, new Dictionary<int, WorldTileFlags>()),
        };
        var world = Enumerable.Range(0, sourceWidth * sourceHeight).Select(cell => cell % sourceWidth == 8 ? 2u : 1u).ToArray();
        var flags = Enumerable.Repeat(WorldTileFlags.Solid, sourceWidth * sourceHeight).ToArray();
        var plan = TiledWorldPackPlan.Create(new LogicalTiledMap(tilesets, null, world, flags, mapGeometry));
        return plan.Build(new byte[] { 9, 10 }, targetCellStride: 1);
    }
}
