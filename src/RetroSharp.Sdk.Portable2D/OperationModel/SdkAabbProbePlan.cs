using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// Target-neutral sampling plan for an axis-aligned box tile query. It names the
/// pixel offsets, relative to the box origin, whose tiles a target must test: one
/// sample per 8-pixel tile step on each axis plus the far edge, so every tile the
/// box overlaps is covered. Probes run row by row, top to bottom and left to right,
/// which makes a hit-top query report the highest overlapping solid row first.
/// The plan knows nothing about registers, memory, banking, or runtime addresses;
/// each target lowers the probes with its own instructions.
/// </summary>
public sealed class SdkAabbProbePlan
{
    public const int TileSize = 8;

    private SdkAabbProbePlan(int width, int height)
    {
        Width = width;
        Height = height;
        ColumnOffsets = SampleOffsets(width);
        RowOffsets = SampleOffsets(height);
        Probes = RowOffsets.SelectMany(y => ColumnOffsets.Select(x => new SdkAabbProbe(x, y))).ToArray();
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>X offsets sampled on every row, left to right.</summary>
    public IReadOnlyList<int> ColumnOffsets { get; }

    /// <summary>Y offsets sampled, top to bottom.</summary>
    public IReadOnlyList<int> RowOffsets { get; }

    public int ProbeCount => ColumnOffsets.Count * RowOffsets.Count;

    /// <summary>A degenerate box overlaps no tile and every query answers "no hit".</summary>
    public bool IsEmpty => ProbeCount == 0;

    /// <summary>Every probe in query order: row by row, left to right.</summary>
    public IReadOnlyList<SdkAabbProbe> Probes { get; }

    public static SdkAabbProbePlan Create(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        return new SdkAabbProbePlan(width, height);
    }

    /// <summary>
    /// Builds the plan for an extent whose width may come from a sprite; the target
    /// supplies the sprite width it compiled for that sprite.
    /// </summary>
    public static SdkAabbProbePlan Create(SdkAabbExtent width, int height, Func<string, int> spriteWidth) =>
        Create(ResolveWidth(width, spriteWidth), height);

    private static int ResolveWidth(SdkAabbExtent width, Func<string, int> spriteWidth) =>
        width switch
        {
            SdkAabbExtent.Constant constant => constant.Value,
            SdkAabbExtent.SpriteWidth sprite => spriteWidth(sprite.SpriteId),
            _ => throw new InternalCompilerError($"Unsupported AABB width '{width.GetType().Name}'."),
        };

    /// <summary>
    /// A box at a constant screen X, <paramref name="constantScreenX"/>, must fit inside the visible width; a runtime X
    /// is the program's responsibility.
    /// </summary>
    public bool FitsScreenSpan(int? constantScreenX, int screenWidth) =>
        constantScreenX is not { } screenX || screenX + Width <= screenWidth;

    private static int[] SampleOffsets(int size)
    {
        if (size == 0)
        {
            return [];
        }

        var offsets = new List<int>();
        for (var offset = 0; offset < size; offset += TileSize)
        {
            offsets.Add(offset);
        }

        var lastOffset = size - 1;
        if (offsets[^1] != lastOffset)
        {
            offsets.Add(lastOffset);
        }

        return offsets.ToArray();
    }
}

/// <summary>One sample point of an AABB query, in pixels from the box origin.</summary>
public readonly record struct SdkAabbProbe(int XOffset, int YOffset);
