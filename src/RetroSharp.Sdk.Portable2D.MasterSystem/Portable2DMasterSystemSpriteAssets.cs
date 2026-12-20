namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>One hardware sprite of a metasprite frame: an 8x8 tile at an offset from the frame origin.</summary>
internal readonly record struct MasterSystemSpritePiece(int XOffset, int YOffset, int TileOffset);

internal sealed record MasterSystemSpriteFrame(IReadOnlyList<MasterSystemSpritePiece> Pieces);

/// <summary>
/// A sprite asset compiled to 4bpp tiles in the sprite pattern table and its frames. The VDP cannot
/// flip sprites, so an asset some draw may flip also carries its frames mirrored, cut from the
/// mirrored pixels into tiles of their own.
/// </summary>
internal sealed record MasterSystemSpriteAsset(
    string Symbol,
    string Name,
    string SourcePath,
    int LogicalWidth,
    int LogicalHeight,
    IReadOnlyList<MasterSystemSpriteFrame> Frames,
    IReadOnlyDictionary<SpriteTransform, IReadOnlyList<MasterSystemSpriteFrame>> Mirrored)
{
    /// <summary>The hardware sprites the widest frame takes, mirrored sets included.</summary>
    public int MaxPieceCount => Frames.Concat(Mirrored.Values.SelectMany(frames => frames)).Max(frame => frame.Pieces.Count);

    /// <summary>The frames as a flip shows them: the authored ones, or a mirrored set.</summary>
    internal IReadOnlyList<MasterSystemSpriteFrame> FramesFor(SpriteTransform flip) =>
        flip == SpriteTransform.None ? Frames : Mirrored[flip];
}

/// <summary>
/// A sprite sheet read from its PNG before palettes are planned: frames of opaque RGB pixels
/// (null where transparent), with the pixel count of every color for the palette plan.
/// </summary>
internal sealed record MasterSystemSpriteSource(
    string Symbol,
    string Name,
    string SourcePath,
    int FrameWidth,
    int FrameHeight,
    IReadOnlyList<PaletteRgb?[,]> Frames,
    IReadOnlyDictionary<PaletteRgb, int> ColorCounts)
{
    /// <summary>
    /// The box a draw places and flips: the frame itself, or, in the explicit layout form, a logical
    /// box whose origin sits at <see cref="OriginX"/>, <see cref="OriginY"/> inside the source frame.
    /// </summary>
    public MasterSystemSpriteLayout Layout { get; init; } = new(FrameWidth, FrameHeight, 0, 0);
}

/// <summary>A sprite's logical box and where its origin sits in each source frame.</summary>
internal readonly record struct MasterSystemSpriteLayout(int Width, int Height, int OriginX, int OriginY);

internal static class MasterSystemSpriteAssetCompiler
{
    private const int TileSize = 8;

    // 8x8 hardware sprites: the 8x16 mode is global on the VDP, so the target keeps the smaller
    // size that wastes no tile.
    private static readonly SpriteCellGrid CellGrid = new(
        "Master System",
        CellHeight: TileSize,
        MasterSystemTarget.Capabilities.SpriteCount);

    // The PNG alpha a pixel needs to count as opaque.
    private const byte OpaqueAlpha = 128;

    internal static MasterSystemSpriteSource Read(string symbol, string name, string path, int? frameWidth, int? frameHeight)
    {
        if (!File.Exists(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"Master System sprite asset file '{path}' does not exist.");
        }

        var image = PngImage.Read(path);
        var width = frameWidth ?? image.Width;
        var height = frameHeight ?? image.Height;
        if (width <= 0 || height <= 0 || image.Width % width != 0 || image.Height % height != 0)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"Master System sprite asset '{name}' frames of {width}x{height} do not tile its {image.Width}x{image.Height} image.");
        }

        var frames = new List<PaletteRgb?[,]>();
        var counts = new Dictionary<PaletteRgb, int>();
        for (var top = 0; top < image.Height; top += height)
        {
            for (var left = 0; left < image.Width; left += width)
            {
                var pixels = new PaletteRgb?[height, width];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var offset = image.PixelOffset(left + x, top + y);
                        if (image.RgbaPixels[offset + 3] < OpaqueAlpha)
                        {
                            continue;
                        }

                        var color = new PaletteRgb(image.RgbaPixels[offset], image.RgbaPixels[offset + 1], image.RgbaPixels[offset + 2]);
                        pixels[y, x] = color;
                        counts[color] = counts.GetValueOrDefault(color) + 1;
                    }
                }

                frames.Add(pixels);
            }
        }

        return new MasterSystemSpriteSource(symbol, name, path, width, height, frames, counts);
    }

    internal sealed record RawCompiledSprite(
        MasterSystemSpriteSource Source,
        byte[] TileData,
        IReadOnlyList<MasterSystemSpriteFrame> Frames,
        IReadOnlyDictionary<SpriteTransform, IReadOnlyList<MasterSystemSpriteFrame>> Mirrored)
    {
        /// <summary>
        /// Builds the ordered per-(orientation, frame) raw tile slices in <see cref="TileData"/> for
        /// <see cref="SpriteTilePlan"/> paging (#4587).
        /// </summary>
        internal (IReadOnlyList<SpriteTransform> Orientations, IReadOnlyList<SpriteTileFrameSlice> Slices) BuildFrameSlices()
        {
            var orientations = new List<SpriteTransform>(1 + Mirrored.Count) { SpriteTransform.None };
            orientations.AddRange(Mirrored.Keys.OrderBy(flip => flip));
            var slices = new List<SpriteTileFrameSlice>(orientations.Count * Frames.Count);
            foreach (var orientation in orientations)
            {
                var list = orientation == SpriteTransform.None ? Frames : Mirrored[orientation];
                foreach (var frame in list)
                {
                    if (frame.Pieces.Count == 0)
                    {
                        slices.Add(new SpriteTileFrameSlice(0, 0));
                        continue;
                    }

                    var first = frame.Pieces[0].TileOffset;
                    for (var i = 1; i < frame.Pieces.Count; i++)
                    {
                        if (frame.Pieces[i].TileOffset != first + i)
                        {
                            throw new InternalCompilerError(
                                $"Master System sprite '{Source.Name}' frame tiles are not contiguous for paging.");
                        }
                    }

                    slices.Add(new SpriteTileFrameSlice(first, frame.Pieces.Count));
                }
            }

            return (orientations, slices);
        }
    }

    /// <summary>
    /// Cuts every frame into 8x8 pieces and drops the empty ones; <see cref="SpriteTilePlan"/>
    /// (<see cref="SpriteTileDeduplication.Exact"/>) then deduplicates and places every distinct 4bpp
    /// planar tile across frames, mirrored copies, and assets. Each requested flip cuts the frames
    /// mirrored inside the logical box so a flipped sprite keeps its bounds.
    /// </summary>
    internal static RawCompiledSprite CutRaw(
        MasterSystemSpriteSource source,
        Func<PaletteRgb, int> entryOf,
        IReadOnlyList<SpriteTransform> flips,
        IReadOnlyDictionary<(string SpriteId, SpriteTransform Flip), IReadOnlySet<int>?>? flippedFrames = null)
    {
        var tiles = new List<byte[]>();
        var layout = source.Layout;
        var frames = source.Frames.Select(pixels => Cut(pixels, source, layout.OriginX, layout.OriginY, entryOf, tiles)).ToArray();

        // A mirrored frame keeps the logical box: a pixel at logical x shows at width - 1 - x, which in
        // the mirrored source frame puts the origin at FrameWidth - width - OriginX.
        var mirrored = flips.ToDictionary(
            flip => flip,
            flip =>
            {
                var allowed = flippedFrames is not null && flippedFrames.TryGetValue((source.Symbol, flip), out var set)
                    ? set
                    : null;
                return (IReadOnlyList<MasterSystemSpriteFrame>)source.Frames
                    .Select((pixels, frameIndex) => allowed is not null && !allowed.Contains(frameIndex)
                        ? new MasterSystemSpriteFrame([])
                        : Cut(
                            Mirror(pixels, flip),
                            source,
                            flip.HasFlag(SpriteTransform.FlipX) ? source.FrameWidth - layout.Width - layout.OriginX : layout.OriginX,
                            flip.HasFlag(SpriteTransform.FlipY) ? source.FrameHeight - layout.Height - layout.OriginY : layout.OriginY,
                            entryOf,
                            tiles))
                    .ToArray();
            });

        return new RawCompiledSprite(
            source,
            tiles.SelectMany(tile => tile).ToArray(),
            frames,
            mirrored);
    }

    internal static MasterSystemSpriteAsset Materialize(
        RawCompiledSprite raw,
        PlannedSpriteTileAsset placed,
        PlannedPagedSpriteAsset? paged = null)
    {
        var tileBase = paged?.BufferFirstTile ?? 0;
        MasterSystemSpriteFrame Remap(MasterSystemSpriteFrame frame) => new(
            frame.Pieces
                .Select(piece => piece with { TileOffset = placed.Tiles[piece.TileOffset].TileIndex - tileBase })
                .ToArray());

        var frames = raw.Frames.Select(Remap).ToArray();
        var mirrored = raw.Mirrored.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<MasterSystemSpriteFrame>)pair.Value.Select(Remap).ToArray());

        return new MasterSystemSpriteAsset(
            raw.Source.Symbol,
            raw.Source.Name,
            raw.Source.SourcePath,
            raw.Source.Layout.Width,
            raw.Source.Layout.Height,
            frames,
            mirrored);
    }

    // Frame by frame, every cell of the source frame row by row, empty ones included: the numbering
    // a program uses when it draws sprite tiles as background on NES, whose sprite tiles take every
    // cell of the frame padded to 8 pixels.
    /// <summary>The tiles a sprite's copy in the background's numbering takes: every cell of each source frame.</summary>
    internal static int BackgroundTileCount(MasterSystemSpriteSource source) =>
        source.Frames.Count * CellGrid.Cells(source.FrameWidth, source.FrameHeight).Count();

    internal static byte[] BackgroundTiles(MasterSystemSpriteSource source, Func<PaletteRgb, int> entryOf)
    {
        var cells = CellGrid.Cells(source.FrameWidth, source.FrameHeight);
        return source.Frames
            .SelectMany(pixels => cells.Select(cell => Tile(pixels, cell.X, cell.Y, source, entryOf) ?? new byte[MasterSystemVram.TileBytes]))
            .SelectMany(tile => tile)
            .ToArray();
    }

    // Each piece's offset is from the logical origin, at (originX, originY) in the source frame.
    private static MasterSystemSpriteFrame Cut(
        PaletteRgb?[,] pixels,
        MasterSystemSpriteSource source,
        int originX,
        int originY,
        Func<PaletteRgb, int> entryOf,
        List<byte[]> tiles)
    {
        var pieces = new List<MasterSystemSpritePiece>();
        foreach (var cell in CellGrid.Cells(source.FrameWidth, source.FrameHeight))
        {
            var tile = Tile(pixels, cell.X, cell.Y, source, entryOf);
            if (tile is null)
            {
                continue;
            }

            var index = tiles.Count;
            tiles.Add(tile);

            pieces.Add(new MasterSystemSpritePiece(cell.X - originX, cell.Y - originY, index));
        }

        return new MasterSystemSpriteFrame(pieces);
    }

    private static PaletteRgb?[,] Mirror(PaletteRgb?[,] pixels, SpriteTransform flip)
    {
        var height = pixels.GetLength(0);
        var width = pixels.GetLength(1);
        var mirrored = new PaletteRgb?[height, width];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                mirrored[y, x] = pixels[
                    flip.HasFlag(SpriteTransform.FlipY) ? height - 1 - y : y,
                    flip.HasFlag(SpriteTransform.FlipX) ? width - 1 - x : x];
            }
        }

        return mirrored;
    }

    // A 4bpp tile: four bytes per row, one per bit plane, leftmost pixel in bit 7. Null when the
    // 8x8 cell has no opaque pixel; pixels past the frame edge are transparent.
    private static byte[]? Tile(PaletteRgb?[,] pixels, int left, int top, MasterSystemSpriteSource source, Func<PaletteRgb, int> entryOf)
    {
        var tile = new byte[MasterSystemVram.TileBytes];
        var opaque = false;
        for (var y = 0; y < TileSize; y++)
        {
            for (var x = 0; x < TileSize; x++)
            {
                if (top + y >= source.FrameHeight || left + x >= source.FrameWidth || pixels[top + y, left + x] is not { } color)
                {
                    continue;
                }

                opaque = true;
                MasterSystemPixels.SetPixel(tile, 0, x, y, entryOf(color));
            }
        }

        return opaque ? tile : null;
    }
}

/// <summary>Raw per-(orientation, frame) tile data of one <see cref="SpriteResidency.Paged"/> Master System sprite asset (#4587).</summary>
internal sealed record MasterSystemPagedSpriteData(
    string Symbol,
    string Name,
    PlannedPagedSpriteAsset Plan,
    IReadOnlyList<SpriteTransform> Orientations,
    int FrameCount,
    byte[] RawTileData,
    IReadOnlyList<SpriteTileFrameSlice> FrameSlices);

/// <summary>Result of planning Master System / Game Gear sprite palettes and tiles across resident, scene, and paged sets (#4570, #4587).</summary>
internal sealed record MasterSystemSpritePlanResult(
    ushort[] BootCram,
    IReadOnlyList<MasterSystemSpriteAsset> Assets,
    SpriteTilePlan TilePlan,
    IReadOnlyList<MasterSystemPagedSpriteData> PagedSprites,
    byte[] BackgroundTileData,
    IReadOnlyList<string> BackgroundExplicitLayoutAssets,
    IReadOnlySet<int> ResidentTaken,
    IReadOnlyDictionary<string, IReadOnlyList<int>> PaletteEntriesByAsset,
    IReadOnlyDictionary<string, ushort[]> SceneSpritePalettes,
    IReadOnlyDictionary<string, IReadOnlySet<int>> SceneEntriesTaken,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>> ScenePaletteEntriesByAsset)
{
    /// <summary>Where the sprites drawn with Flash or Glow show them (#4637).</summary>
    public MasterSystemSpriteEffectColors SpriteEffects { get; init; } = MasterSystemSpriteEffectColors.None;
}

/// <summary>
/// The colors the Master System and the Game Gear show Flash and Glow in (#4637). Their sprites share one palette, so
/// each sprite a draw may show with one has a copy of its tiles (<see cref="Copies"/>) whose pixels show in sprite
/// palette entries no other sprite, HUD glyph, palette declaration or scene tile shows (<see cref="Entries"/>, from
/// CRAM 17), which start with the sprite's colors (<see cref="Colors"/>): the effects change those entries alone, so
/// every other draw, of that sprite too, keeps its colors. With no room for them, <see cref="BlinksBecause"/> says why.
/// </summary>
internal sealed record MasterSystemSpriteEffectColors(
    IReadOnlyList<int> Entries,
    IReadOnlyList<ushort> Colors,
    IReadOnlyDictionary<string, string> Copies,
    string? BlinksBecause)
{
    /// <summary>A program whose draws never ask for Flash or Glow.</summary>
    internal static MasterSystemSpriteEffectColors None { get; } = new([], [], new Dictionary<string, string>(), null);

    /// <summary>The symbol of the copy of a sprite's tiles in the effects' colors.</summary>
    internal static string CopyOf(string symbol) => symbol + "~effect";
}

/// <summary>
/// Plans the sprite palette of every sprite asset with the neutral palette plan (ADR 0005). The
/// Master System draws sprites from its second palette (CRAM 16-31), whose entry 0 is transparent.
/// </summary>
internal static class MasterSystemSpritePalette
{
    // The paged sprite instances the paged sprites' upload queue holds, one entry each.
    private const int MaxPagedSlots = 64;

    internal static PalettePlanProfile PaletteProfile(MasterSystemProfile machine) => PalettePlanProfile.From(machine.Capabilities.Color);

    internal static SpriteTileTarget CreateTileTarget(
        MasterSystemProfile machine,
        string? overflowNote = null,
        int maxTiles = MasterSystemObjectPatternWindow.Tiles,
        int sceneGapTiles = 0,
        string? windowDescription = null) => new(
        Name: $"Target '{machine.Id}'",
        TileBytes: MasterSystemVram.TileBytes,
        FirstTile: 0,
        MaxTiles: maxTiles,
        Deduplication: SpriteTileDeduplication.Exact,
        TileAlignment: 1,
        WindowDescription: windowDescription ?? $"the {MasterSystemObjectPatternWindow.Tiles}-tile sprite pattern table",
        OverflowNote: overflowNote,
        SceneGapTiles: sceneGapTiles,
        PagingMode: SpritePagingMode.DoubleBufferedSlot,
        MaxPagedAssets: int.MaxValue,
        MaxInstancesPerPagedAsset: int.MaxValue,
        MaxPagedSlots: MaxPagedSlots);

    /// <summary>
    /// Plans sprite palettes (CRAM 16-31) and sprite tile placement for one program (#4568, #4570, #4587).
    /// When the program has scene-scoped sprite assets and <paramref name="allowSceneSets"/> holds, plans resident +
    /// HUD colors once and each scene's sprite colors and overlapping tile set independently; overflowing large-sheet
    /// actors promote automatically to <see cref="SpriteResidency.Paged"/> double-buffered VBlank slots.
    /// </summary>
    internal static MasterSystemSpritePlanResult PlanProgram(
        MasterSystemProfile machine,
        IReadOnlyList<MasterSystemSpriteSource> drawnSources,
        IReadOnlyDictionary<string, SpriteResidency> drawnResidency,
        IReadOnlyDictionary<string, IReadOnlyList<SpriteTransform>> flips,
        IReadOnlySet<int>? declaredFixedEntries = null,
        ushort[]? initialSpriteCram = null,
        IReadOnlyList<MasterSystemSpriteSource>? backgroundSources = null,
        IReadOnlyList<string>? declaredScenes = null,
        IReadOnlyDictionary<string, string>? sceneNames = null,
        IReadOnlyDictionary<string, SpriteAssetResidency>? assetResidency = null,
        int hudGlyphCount = 0,
        Func<ushort[], IReadOnlySet<int>, MasterSystemObjectGlyphs>? reserveHudGlyphColors = null,
        IReadOnlyDictionary<(string SpriteId, SpriteTransform Flip), IReadOnlySet<int>?>? flippedFrames = null,
        bool allowSceneSets = true,
        IReadOnlySet<string>? effectSprites = null,
        IReadOnlySet<int>? writtenEntries = null)
    {
        var profile = PaletteProfile(machine);
        var fixedEntries = declaredFixedEntries ?? new HashSet<int>();
        var bgSources = backgroundSources ?? [];
        var scenes = declaredScenes ?? [];
        var names = sceneNames ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var residency = assetResidency ?? new Dictionary<string, SpriteAssetResidency>(StringComparer.Ordinal);
        var hasMultipleScenes = scenes.Count > 1;
        var useSceneSets = allowSceneSets
            && hasMultipleScenes
            && drawnSources.Any(source => IsSceneAsset(residency, source.Symbol));

        if (drawnSources.Count == 0 && bgSources.Count == 0 && reserveHudGlyphColors is null)
        {
            return new MasterSystemSpritePlanResult(
                new ushort[profile.ColorsPerPalette],
                [],
                SpriteTilePlan.Empty(CreateTileTarget(machine)),
                [],
                [],
                [],
                new HashSet<int>(),
                new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal),
                new Dictionary<string, ushort[]>(StringComparer.Ordinal),
                new Dictionary<string, IReadOnlySet<int>>(StringComparer.Ordinal),
                new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>(StringComparer.Ordinal));
        }

        var residentSources = useSceneSets
            ? drawnSources.Where(source => !IsSceneAsset(residency, source.Symbol)).ToArray()
            : drawnSources.ToArray();
        var sceneSources = useSceneSets
            ? drawnSources.Where(source => IsSceneAsset(residency, source.Symbol)).ToArray()
            : [];

        // Step 1: plan resident (or whole-program) sprite palette + any legacy ADR 0012 background sources.
        var residentPaletteSources = bgSources.Count > 0
            ? residentSources.Concat(bgSources).DistinctBy(source => source.Symbol, StringComparer.Ordinal).ToArray()
            : residentSources;
        var residentCram = initialSpriteCram is not null ? initialSpriteCram.ToArray() : new ushort[profile.ColorsPerPalette];
        var residentTaken = new HashSet<int>();
        var residentEntryMaps = new Dictionary<string, Func<PaletteRgb, int>>(StringComparer.Ordinal);
        if (residentPaletteSources.Length != 0)
        {
            var freeEntries = Enumerable.Range(0, profile.ColorsPerPalette)
                .Where(entry => entry == profile.TransparentIndex || !fixedEntries.Contains(entry))
                .ToArray();
            var residentPlan = PalettePlan.Create(
                profile with { ColorsPerPalette = freeEntries.Length },
                residentPaletteSources.Select(source => new PaletteColorSet(source.Symbol, PaletteKind.Sprite, source.ColorCounts)).ToArray());
            ThrowIfPalettePlanOverflow(machine, residentPlan, residentPaletteSources, freeEntries.Length, profile.ColorsPerPalette, sceneName: null);
            foreach (var source in residentPaletteSources)
            {
                var assignment = residentPlan.AssignmentFor(source.Symbol);
                var palette = assignment.Palettes.Single();
                foreach (var (entry, color) in residentPlan.Palettes[palette].HardwareColors!.Select((color, entry) => (entry, color)))
                {
                    if (color is { } hw)
                    {
                        residentCram[freeEntries[entry]] = machine.CramFromIdentity(hw.Id);
                        residentTaken.Add(freeEntries[entry]);
                    }
                }

                residentEntryMaps[source.Symbol] = color => freeEntries[assignment.EntryFor(color).Entry];
            }
        }

        // Step 2: reserve and paint sprite-HUD glyph colors once in fixed CRAM 17-31 entries for every program
        // whose HUD uses sprites (single-scene, per-scene, or streamed) so HUD colors are planned in one path.
        var hudReserved = new HashSet<int>();
        MasterSystemObjectGlyphs? paintedHudGlyphs = null;
        if (reserveHudGlyphColors is not null)
        {
            var reserved = reserveHudGlyphColors(residentCram, residentTaken);
            residentCram = reserved.Cram;
            hudReserved.UnionWith(reserved.Entries);
            paintedHudGlyphs = reserved;
        }

        // Step 3 (per-scene only): plan each declared scene's CRAM 17-31 palette using remaining free entries (reusing fixed colors for free).
        var sceneSpritePalettes = new Dictionary<string, ushort[]>(useSceneSets ? scenes.Count : 0, StringComparer.Ordinal);
        var sceneEntriesTaken = new Dictionary<string, IReadOnlySet<int>>(useSceneSets ? scenes.Count : 0, StringComparer.Ordinal);
        var sceneEntryMaps = new Dictionary<string, Dictionary<string, Func<PaletteRgb, int>>>(useSceneSets ? scenes.Count : 0, StringComparer.Ordinal);
        var scenePaletteEntriesByAsset = new Dictionary<string, Dictionary<string, IReadOnlyList<int>>>(useSceneSets ? scenes.Count : 0, StringComparer.Ordinal);

        if (useSceneSets)
        {
            var sharedFixedEntries = new HashSet<int>(fixedEntries);
            sharedFixedEntries.UnionWith(residentTaken);
            sharedFixedEntries.UnionWith(hudReserved);

            var hardwarePalette = machine.ColorPalette;
            var fixedColorIndexByIdentity = new Dictionary<int, int>();
            foreach (var entry in sharedFixedEntries.Order())
            {
                if (entry is > 0 and < MasterSystemObjectPatternWindow.CramBase)
                {
                    var id = hardwarePalette.Identity(machine.CramRgb(residentCram[entry]));
                    fixedColorIndexByIdentity.TryAdd(id, entry);
                }
            }

            var sceneFreeEntries = Enumerable.Range(0, profile.ColorsPerPalette)
                .Where(entry => entry == profile.TransparentIndex || !sharedFixedEntries.Contains(entry))
                .ToArray();

            foreach (var sceneSymbol in scenes)
            {
                var sceneDisplayName = names.GetValueOrDefault(sceneSymbol, sceneSymbol);
                var sourcesInScene = sceneSources
                    .Where(source => residency[source.Symbol].Scenes.Contains(sceneSymbol, StringComparer.Ordinal))
                    .ToArray();
                var sceneCram = residentCram.ToArray();
                var takenInScene = new HashSet<int>(residentTaken);
                var perAssetEntryOf = new Dictionary<string, Func<PaletteRgb, int>>(StringComparer.Ordinal);

                var unheldSets = new List<PaletteColorSet>();
                var unheldSources = new List<MasterSystemSpriteSource>();
                foreach (var source in sourcesInScene)
                {
                    var unheldCounts = source.ColorCounts
                        .Where(pair => !fixedColorIndexByIdentity.ContainsKey(hardwarePalette.Identity(pair.Key)))
                        .ToDictionary(pair => pair.Key, pair => pair.Value);
                    if (unheldCounts.Count != 0)
                    {
                        unheldSets.Add(new PaletteColorSet(source.Symbol, PaletteKind.Sprite, unheldCounts));
                        unheldSources.Add(source);
                    }
                }

                PalettePlan? scenePlan = null;
                if (unheldSets.Count != 0)
                {
                    if (sceneFreeEntries.Length <= 1)
                    {
                        ThrowPaletteOverflow(machine, unheldSources, sceneFreeEntries.Length, profile.ColorsPerPalette, sceneDisplayName);
                    }

                    scenePlan = PalettePlan.Create(
                        profile with { ColorsPerPalette = sceneFreeEntries.Length },
                        unheldSets);
                    ThrowIfPalettePlanOverflow(machine, scenePlan, unheldSources, sceneFreeEntries.Length, profile.ColorsPerPalette, sceneDisplayName);
                    foreach (var source in unheldSources)
                    {
                        var assignment = scenePlan.AssignmentFor(source.Symbol);
                        var palette = assignment.Palettes.Single();
                        foreach (var (entry, color) in scenePlan.Palettes[palette].HardwareColors!.Select((color, entry) => (entry, color)))
                        {
                            if (color is { } hw)
                            {
                                sceneCram[sceneFreeEntries[entry]] = machine.CramFromIdentity(hw.Id);
                                takenInScene.Add(sceneFreeEntries[entry]);
                            }
                        }
                    }
                }

                var perAssetEntries = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
                foreach (var source in sourcesInScene)
                {
                    var assignment = scenePlan is not null && unheldSources.Contains(source)
                        ? scenePlan.AssignmentFor(source.Symbol)
                        : null;
                    Func<PaletteRgb, int> entryOf = color =>
                        fixedColorIndexByIdentity.TryGetValue(hardwarePalette.Identity(color), out var fixedEntry)
                            ? fixedEntry
                            : sceneFreeEntries[assignment!.EntryFor(color).Entry];
                    perAssetEntryOf[source.Symbol] = entryOf;
                    var usedEntries = source.ColorCounts.Keys
                        .Select(entryOf)
                        .Where(entry => entry > 0)
                        .Distinct()
                        .Order()
                        .ToArray();
                    takenInScene.UnionWith(usedEntries);
                    perAssetEntries[source.Symbol] = usedEntries;
                }

                sceneSpritePalettes[sceneSymbol] = sceneCram;
                sceneEntriesTaken[sceneSymbol] = takenInScene;
                sceneEntryMaps[sceneSymbol] = perAssetEntryOf;
                scenePaletteEntriesByAsset[sceneSymbol] = perAssetEntries;
            }
        }

        // Step 3b (#4637): the entries the sprites drawn with Flash or Glow show them in, the highest no sprite, HUD glyph
        // or palette write of any scene takes, one for each hardware color of those sprites, with that color in every
        // sprite palette the program loads.
        var effectSources = drawnSources.Where(source => effectSprites?.Contains(source.Symbol) == true).ToArray();
        var effectColorIds = effectSources
            .SelectMany(source => source.ColorCounts.Keys)
            .Select(machine.ColorPalette.Identity)
            .Distinct()
            .Order()
            .ToArray();
        var takenAnywhere = new HashSet<int>(fixedEntries);
        takenAnywhere.UnionWith(writtenEntries ?? new HashSet<int>());
        takenAnywhere.UnionWith(residentTaken);
        takenAnywhere.UnionWith(hudReserved);
        takenAnywhere.UnionWith(sceneEntriesTaken.Values.SelectMany(taken => taken));
        var spareEntries = Enumerable.Range(1, profile.ColorsPerPalette - 1).Where(entry => !takenAnywhere.Contains(entry)).ToArray();
        var effectEntries = effectColorIds.Length != 0 && spareEntries.Length >= effectColorIds.Length
            ? spareEntries[^effectColorIds.Length..]
            : [];
        string? effectBlinks = effectColorIds.Length != 0 && effectEntries.Length == 0
            ? $"Flash and Glow change sprite palette entries no other sprite shows, and the colors of {Named(effectSources)} need {effectColorIds.Length} of them, "
                + $"where the program leaves {spareEntries.Length}. Draw or declare fewer sprite colors to show them."
            : null;
        var effectEntryOf = effectColorIds.Zip(effectEntries).ToDictionary(pair => pair.First, pair => pair.Second);

        // Step 4: cut raw tiles (resident once; scene assets per active scene using that scene's CRAM indices).
        var rawCompiled = new List<MasterSystemSpriteAssetCompiler.RawCompiledSprite>(drawnSources.Count);
        var tileDataBySceneBySymbol = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>(StringComparer.Ordinal);
        foreach (var source in drawnSources)
        {
            var sourceFlips = flips.GetValueOrDefault(source.Symbol, []);
            MasterSystemSpriteAssetCompiler.RawCompiledSprite primaryRaw;
            if (useSceneSets && IsSceneAsset(residency, source.Symbol))
            {
                var activeScenes = residency[source.Symbol].Scenes;
                var byScene = new Dictionary<string, byte[]>(activeScenes.Count, StringComparer.Ordinal);
                primaryRaw = null!;
                foreach (var sceneSymbol in activeScenes)
                {
                    var cut = MasterSystemSpriteAssetCompiler.CutRaw(source, sceneEntryMaps[sceneSymbol][source.Symbol], sourceFlips, flippedFrames);
                    primaryRaw ??= cut;
                    byScene[sceneSymbol] = cut.TileData;
                }

                tileDataBySceneBySymbol[source.Symbol] = byScene;
            }
            else
            {
                primaryRaw = MasterSystemSpriteAssetCompiler.CutRaw(source, residentEntryMaps[source.Symbol], sourceFlips, flippedFrames);
            }

            ValidateHardwareSpritesPerFrame(machine, primaryRaw);
            rawCompiled.Add(primaryRaw);
        }

        var overflowNote = MirroredOverflowNote(rawCompiled);
        var slicesBySymbol = new Dictionary<string, (IReadOnlyList<SpriteTransform> Orientations, IReadOnlyList<SpriteTileFrameSlice> Slices)>(rawCompiled.Count, StringComparer.Ordinal);
        var rawBySymbol = new Dictionary<string, MasterSystemSpriteAssetCompiler.RawCompiledSprite>(rawCompiled.Count, StringComparer.Ordinal);
        var inputs = new SpriteTileAssetInput[rawCompiled.Count];
        for (var i = 0; i < rawCompiled.Count; i++)
        {
            var raw = rawCompiled[i];
            var symbol = raw.Source.Symbol;
            rawBySymbol[symbol] = raw;
            var frameInfo = raw.BuildFrameSlices();
            slicesBySymbol[symbol] = frameInfo;
            var info = residency.GetValueOrDefault(symbol);
            tileDataBySceneBySymbol.TryGetValue(symbol, out var byScene);
            inputs[i] = new SpriteTileAssetInput(
                symbol,
                raw.Source.Name,
                raw.Source.SourcePath,
                info?.Residency ?? drawnResidency[symbol],
                raw.TileData,
                info?.Scenes,
                info?.KeptResidentBy,
                byScene,
                FrameSlices: frameInfo.Slices,
                MaxConcurrentInstances: info?.MaxConcurrentInstances ?? 1,
                MultiInstanceDraws: info?.MultiInstanceDraws);
        }

        var tileTarget = CreateTileTarget(
            machine,
            overflowNote,
            maxTiles: MasterSystemObjectPatternWindow.Tiles,
            sceneGapTiles: hudGlyphCount);
        var tilePlan = SpriteTilePlan.TryCreate(
            tileTarget,
            inputs,
            hasMultipleScenes: hasMultipleScenes,
            declaredScenes: useSceneSets ? scenes : null,
            sceneDisplayNames: names,
            allowSceneSets: useSceneSets);
        if (tilePlan is null)
        {
            if (paintedHudGlyphs is not null && hudGlyphCount > 0)
            {
                var withoutHud = SpriteTilePlan.TryCreate(
                    tileTarget with { SceneGapTiles = 0 },
                    inputs,
                    hasMultipleScenes: hasMultipleScenes,
                    declaredScenes: useSceneSets ? scenes : null,
                    sceneDisplayNames: names,
                    allowSceneSets: useSceneSets);
                if (withoutHud is not null)
                {
                    // The sprite assets fit on their own; adding the sprite-HUD glyphs overflows the 192-tile pattern
                    // table. Report the font overflow from PeakTileCount instead of emitting a gapless layout whose
                    // scene window or paged double buffers would overlap the HUD glyphs.
                    paintedHudGlyphs.PlaceFrom(withoutHud.PeakTileCount);
                }
            }

            tilePlan = SpriteTilePlan.Create(
                tileTarget,
                inputs,
                hasMultipleScenes: hasMultipleScenes,
                declaredScenes: useSceneSets ? scenes : null,
                sceneDisplayNames: names,
                allowSceneSets: useSceneSets);
        }

        // The copies of the sprites drawn with Flash or Glow join the plan, with their sprite's residency, when it keeps
        // room for them without paging any sprite it would not page without them; otherwise the sprites blink.
        var effectCopies = new Dictionary<string, string>(StringComparer.Ordinal);
        if (effectEntryOf.Count != 0)
        {
            var copies = effectSources
                .Select(source =>
                {
                    var cut = MasterSystemSpriteAssetCompiler.CutRaw(
                        source, color => effectEntryOf[machine.ColorPalette.Identity(color)], flips.GetValueOrDefault(source.Symbol, []), flippedFrames);
                    var copy = cut with { Source = source with { Symbol = MasterSystemSpriteEffectColors.CopyOf(source.Symbol), Name = $"{source.Name} (Flash and Glow)" } };
                    var original = inputs.Single(input => input.Symbol == source.Symbol);
                    return (Raw: copy, Input: original with
                    {
                        Symbol = copy.Source.Symbol,
                        Name = copy.Source.Name,
                        TileData = copy.TileData,
                        TileDataByScene = original.TileDataByScene?.ToDictionary(pair => pair.Key, _ => copy.TileData, StringComparer.Ordinal),
                        FrameSlices = copy.BuildFrameSlices().Slices,
                    });
                })
                .ToArray();
            var withCopies = SpriteTilePlan.TryCreate(
                tileTarget,
                [.. inputs, .. copies.Select(copy => copy.Input)],
                hasMultipleScenes: hasMultipleScenes,
                declaredScenes: useSceneSets ? scenes : null,
                sceneDisplayNames: names,
                allowSceneSets: useSceneSets);
            var pagedWithout = tilePlan.PagedAssets.Select(paged => paged.Symbol).ToHashSet(StringComparer.Ordinal);
            if (withCopies is not null && withCopies.PagedAssets.Select(paged => paged.Symbol).ToHashSet(StringComparer.Ordinal).SetEquals(pagedWithout)
                && !effectSources.Any(source => pagedWithout.Contains(source.Symbol)))
            {
                tilePlan = withCopies;
                rawCompiled.AddRange(copies.Select(copy => copy.Raw));
                foreach (var source in effectSources)
                {
                    effectCopies[source.Symbol] = MasterSystemSpriteEffectColors.CopyOf(source.Symbol);
                }
            }
            else
            {
                // The SDK shows Flash and Glow in their own colors for every draw of the program or for none, so a sprite
                // that has no copy makes the others blink too, and the warning at their draws names it.
                effectBlinks = effectSources.Where(source => pagedWithout.Contains(source.Symbol)).ToArray() is { Length: > 0 } paged
                    ? $"Flash and Glow show in a copy of the tiles of every sprite drawn with them, and {Named(paged)} "
                        + (paged.Length == 1 ? "streams its tiles into the sprite pattern table (paged), which leaves no room for a copy of it. Draw it" : "stream their tiles into the sprite pattern table (paged), which leaves no room for copies of them. Draw them")
                        + " without Flash and Glow to show them on the others."
                    : $"the sprite pattern table has no room for a copy of the tiles of {Named(effectSources)} in colors of their own. Draw fewer sprite tiles to show them.";
            }
        }

        if (effectCopies.Count != 0)
        {
            foreach (var (entry, id) in effectEntries.Zip(effectColorIds))
            {
                residentCram[entry] = machine.CramFromIdentity(id);
                foreach (var sceneCram in sceneSpritePalettes.Values)
                {
                    sceneCram[entry] = machine.CramFromIdentity(id);
                }
            }
        }

        var pagedSprites = tilePlan.PagedAssets
            .Select(paged =>
            {
                var raw = rawBySymbol[paged.Symbol];
                var (orientations, slices) = slicesBySymbol[paged.Symbol];
                return new MasterSystemPagedSpriteData(
                    paged.Symbol,
                    paged.Name,
                    paged,
                    orientations,
                    raw.Frames.Count,
                    raw.TileData,
                    slices);
            })
            .ToArray();

        var assets = rawCompiled
            .Select(raw => MasterSystemSpriteAssetCompiler.Materialize(
                raw,
                tilePlan.Asset(raw.Source.Symbol),
                tilePlan.TryGetPagedAsset(raw.Source.Symbol, out var paged) ? paged : null))
            .ToArray();
        var residentPaletteEntriesByAsset = residentSources.ToDictionary(
            source => source.Symbol,
            source => (IReadOnlyList<int>)source.ColorCounts.Keys
                .Select(residentEntryMaps[source.Symbol])
                .Where(entry => entry > 0)
                .Distinct()
                .Order()
                .ToArray(),
            StringComparer.Ordinal);
        foreach (var (symbol, copy) in effectCopies)
        {
            residentPaletteEntriesByAsset[copy] = effectEntries;
            foreach (var perAsset in scenePaletteEntriesByAsset.Values.Where(perAsset => perAsset.ContainsKey(symbol)))
            {
                perAsset[copy] = effectEntries;
            }
        }

        var backgroundTiles = bgSources.Count > 0
            ? bgSources.SelectMany(source => MasterSystemSpriteAssetCompiler.BackgroundTiles(source, residentEntryMaps[source.Symbol])).ToArray()
            : [];
        var backgroundExplicit = bgSources.Count > 0
            ? bgSources
                .Where(source => source.Layout != new MasterSystemSpriteLayout(source.FrameWidth, source.FrameHeight, 0, 0))
                .Select(source => source.Name)
                .ToArray()
            : [];

        return new MasterSystemSpritePlanResult(
            residentCram,
            assets,
            tilePlan,
            pagedSprites,
            backgroundTiles,
            backgroundExplicit,
            residentTaken,
            residentPaletteEntriesByAsset,
            sceneSpritePalettes,
            sceneEntriesTaken,
            scenePaletteEntriesByAsset.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, IReadOnlyList<int>>)pair.Value, StringComparer.Ordinal))
        {
            SpriteEffects = effectCopies.Count != 0
                ? new MasterSystemSpriteEffectColors(effectEntries, [.. effectColorIds.Select(machine.CramFromIdentity)], effectCopies, null)
                : effectSources.Length == 0 ? MasterSystemSpriteEffectColors.None : MasterSystemSpriteEffectColors.None with { BlinksBecause = effectBlinks },
        };
    }

    // The sprites a sentence names: 'A', 'A' and 'B', or 'A', 'B' and 'C'.
    private static string Named(IReadOnlyList<MasterSystemSpriteSource> sources)
    {
        var names = sources.Select(source => $"'{source.Name}'").ToArray();
        return names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";
    }

    private static bool IsSceneAsset(IReadOnlyDictionary<string, SpriteAssetResidency> assetResidency, string symbol) =>
        assetResidency.TryGetValue(symbol, out var info)
        && info.Residency == SpriteResidency.Scene
        && info.Scenes.Count > 0;

    private static void ValidateHardwareSpritesPerFrame(MasterSystemProfile machine, MasterSystemSpriteAssetCompiler.RawCompiledSprite raw)
    {
        var maxPieces = raw.Frames.Concat(raw.Mirrored.Values.SelectMany(frames => frames)).Max(frame => frame.Pieces.Count);
        if (maxPieces > machine.Capabilities.SpriteCount)
        {
            throw ResourceFiles.Error(
                raw.Source.SourcePath,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Target '{machine.Id}' sprite asset '{raw.Source.Name}' needs {maxPieces} hardware sprites in one frame, but the VDP has {machine.Capabilities.SpriteCount}.");
        }
    }

    private static string? MirroredOverflowNote(IReadOnlyList<MasterSystemSpriteAssetCompiler.RawCompiledSprite> rawCompiled)
    {
        var flipped = rawCompiled.Where(raw => raw.Mirrored.Count != 0).Select(raw => $"'{raw.Source.Name}'").ToArray();
        return flipped.Length == 0
            ? null
            : $", counting the mirrored copies of {string.Join(", ", flipped)} that flipped draws need";
    }

    private static void ThrowIfPalettePlanOverflow(
        MasterSystemProfile machine,
        PalettePlan plan,
        IReadOnlyList<MasterSystemSpriteSource> sources,
        int freeEntryCount,
        int colorsPerPalette,
        string? sceneName)
    {
        if (plan.Diagnostics.Count == 0)
        {
            return;
        }

        var named = plan.Diagnostics
            .Select(diagnostic => diagnostic.SetId)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Select(symbol => sources.Single(source => source.Symbol == symbol))
            .ToArray();
        ThrowPaletteOverflow(machine, named.Length != 0 ? named : sources, freeEntryCount, colorsPerPalette, sceneName);
    }

    private static void ThrowPaletteOverflow(
        MasterSystemProfile machine,
        IReadOnlyList<MasterSystemSpriteSource> culprits,
        int freeEntryCount,
        int colorsPerPalette,
        string? sceneName)
    {
        var sceneClause = sceneName is null ? string.Empty : $" in scene '{sceneName}'";
        var available = Math.Max(0, freeEntryCount - 1);
        var fixedBy = sceneName is null
            ? "palette declarations"
            : "resident art, HUD glyphs, or palette declarations";
        var room = freeEntryCount == colorsPerPalette
            ? $"the {colorsPerPalette - 1} opaque entries of the sprite palette"
            : $"the {available} opaque entries the sprite palette has free ({colorsPerPalette - freeEntryCount} are fixed by {fixedBy})";
        throw ResourceFiles.Error(
            culprits[0].SourcePath,
            DiagnosticCodes.ResourceLimitExceeded,
            $"Target '{machine.Id}' sprite assets {string.Join(", ", culprits.Select(source => $"'{source.Name}'"))}{sceneClause} use more colors than {room}.");
    }
}
