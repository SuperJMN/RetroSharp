namespace RetroSharp.Sdk.Portable2D;

/// <summary>Field offsets inside one serialized v1 chunk directory entry.</summary>
public static class WorldPackDirectoryLayout
{
    public const int EntryBytes = WorldPackDescriptor.V1DirectoryEntryBytes;
    public const int VisualOffsetField = 0;
    public const int VisualStoredBytesField = 4;
    public const int VisualDecodedBytesField = 6;
    public const int CollisionOffsetField = 8;
    public const int CollisionStoredBytesField = 12;
    public const int CollisionDecodedBytesField = 14;
    public const int ValidWidthField = 16;
    public const int ValidHeightField = 17;
    public const int VisualCodecField = 18;
    public const int CollisionCodecField = 19;
}

public enum WorldPackPlaneKind
{
    Visual,
    Collision,
}

/// <summary>One chunk plane as a runtime reader sees it: where its stored bytes are and how they decode.</summary>
public sealed record WorldPackRuntimePlane(
    WorldPackPlaneKind Kind,
    uint Offset,
    ushort StoredBytes,
    ushort DecodedBytes,
    int IdBytes,
    int IdCount,
    WorldPackCodec Codec)
{
    public int DecodedElements => DecodedBytes / IdBytes;
}

/// <summary>One chunk's two planes, in the order the directory and the chunk data store them.</summary>
public sealed record WorldPackRuntimeChunk(WorldPackRuntimePlane Visual, WorldPackRuntimePlane Collision);

/// <summary>
/// Target-neutral geometry a runtime reader of a v1 WorldPack needs: metatile and chunk extents,
/// the clipped size of the last chunk column and row, section lengths, and the chunk planes.
/// Targets add only their own envelope checks and physical layout.
/// </summary>
public sealed class WorldPackRuntimeGeometry
{
    private WorldPackRuntimeGeometry(WorldPack pack)
    {
        var descriptor = pack.Descriptor;
        Descriptor = descriptor;
        ChunkCount = pack.Chunks.Count;
        MetatileCells = MetatileCellsOf(descriptor);
        SourceWidth = SourceWidthOf(descriptor);
        SourceHeight = SourceHeightOf(descriptor);
        LastChunkWidth = LastChunkWidthOf(descriptor);
        LastChunkHeight = LastChunkHeightOf(descriptor);
        CollisionProfileLength = checked(descriptor.CollisionProfileCount * MetatileCells);
        TargetExpansionLength = checked(descriptor.VisualMetatileCount * MetatileCells * descriptor.TargetCellStride);
        DirectoryLength = checked(ChunkCount * WorldPackDirectoryLayout.EntryBytes);
        Chunks = pack.Chunks
            .Select(chunk => new WorldPackRuntimeChunk(
                new WorldPackRuntimePlane(
                    WorldPackPlaneKind.Visual,
                    chunk.Directory.VisualOffset,
                    chunk.Directory.VisualStoredBytes,
                    chunk.Directory.VisualDecodedBytes,
                    descriptor.VisualIdBytes,
                    descriptor.VisualMetatileCount,
                    chunk.Directory.VisualCodec),
                new WorldPackRuntimePlane(
                    WorldPackPlaneKind.Collision,
                    chunk.Directory.CollisionOffset,
                    chunk.Directory.CollisionStoredBytes,
                    chunk.Directory.CollisionDecodedBytes,
                    descriptor.CollisionIdBytes,
                    descriptor.CollisionProfileCount,
                    chunk.Directory.CollisionCodec)))
            .ToArray();
        Planes = Chunks.SelectMany(chunk => new[] { chunk.Visual, chunk.Collision }).ToArray();
    }

    public WorldPackDescriptor Descriptor { get; }

    public int ChunkCount { get; }

    public int MetatileCells { get; }

    /// <summary>World width in metatiles.</summary>
    public int SourceWidth { get; }

    /// <summary>World height in metatiles.</summary>
    public int SourceHeight { get; }

    /// <summary>Valid metatile columns in the last chunk column; earlier chunks are full width.</summary>
    public int LastChunkWidth { get; }

    /// <summary>Valid metatile rows in the last chunk row; earlier chunks are full height.</summary>
    public int LastChunkHeight { get; }

    public int CollisionProfileLength { get; }

    public int TargetExpansionLength { get; }

    public int DirectoryLength { get; }

    /// <summary>Chunks in directory order.</summary>
    public IReadOnlyList<WorldPackRuntimeChunk> Chunks { get; }

    /// <summary>Chunk planes in directory order: each chunk's visual plane, then its collision plane.</summary>
    public IReadOnlyList<WorldPackRuntimePlane> Planes { get; }

    public static int MetatileCellsOf(WorldPackDescriptor descriptor) => checked(descriptor.MetatileWidth * descriptor.MetatileHeight);

    public static int SourceWidthOf(WorldPackDescriptor descriptor) => descriptor.HardwareWidth / descriptor.MetatileWidth;

    public static int SourceHeightOf(WorldPackDescriptor descriptor) => descriptor.HardwareHeight / descriptor.MetatileHeight;

    public static int LastChunkWidthOf(WorldPackDescriptor descriptor) =>
        SourceWidthOf(descriptor) - ((descriptor.ChunkColumns - 1) * descriptor.ChunkWidth);

    public static int LastChunkHeightOf(WorldPackDescriptor descriptor) =>
        SourceHeightOf(descriptor) - ((descriptor.ChunkRows - 1) * descriptor.ChunkHeight);

    /// <summary>The index of a cell's first target expansion byte for a visual metatile and subcell.</summary>
    public static int ExpansionIndexOf(WorldPackDescriptor descriptor, int visualId, int subcellIndex) =>
        checked(((visualId * MetatileCellsOf(descriptor)) + subcellIndex) * descriptor.TargetCellStride);

    /// <summary>
    /// Whether metatiles are 2x2 cells with one-byte collision IDs, the shape the targets' reduced
    /// coordinate lookups build on before adding their own size limits.
    /// </summary>
    public static bool HasTwoByTwoMetatilesWithByteCollisionIds(WorldPackDescriptor descriptor) =>
        descriptor.MetatileWidth == 2 && descriptor.MetatileHeight == 2 && descriptor.CollisionIdBytes == 1;

    public static WorldPackRuntimeGeometry Create(WorldPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        return new WorldPackRuntimeGeometry(pack);
    }

    public byte[] Header(ReadOnlySpan<byte> serialized) => serialized[..WorldPackDescriptor.V1HeaderBytes].ToArray();

    public byte[] CollisionProfiles(ReadOnlySpan<byte> serialized) =>
        serialized.Slice(checked((int)Descriptor.CollisionProfilesOffset), CollisionProfileLength).ToArray();

    public byte[] TargetExpansions(ReadOnlySpan<byte> serialized) =>
        serialized.Slice(checked((int)Descriptor.TargetExpansionsOffset), TargetExpansionLength).ToArray();

    public byte[] Directory(ReadOnlySpan<byte> serialized) =>
        serialized.Slice(checked((int)Descriptor.DirectoryOffset), DirectoryLength).ToArray();
}
