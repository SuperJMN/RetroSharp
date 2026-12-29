namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Language.Frontend;

/// <summary>
/// The program's 32-byte palette RAM image and the decisions that fill it: raw and logical
/// palette declarations, the background palettes a world derives, and the placement of the object
/// palettes the object patterns ask for (<see cref="Portable2DNesSpritePatterns.PaletteRequests"/>). Explicit declarations win
/// over derived palettes.
/// </summary>
internal sealed class NesPalettes
{
    private readonly HashSet<int> rawIndexes = [];
    private readonly HashSet<int> explicitBackgroundSlots = [];
    private readonly HashSet<int> explicitSpriteSlots = [];
    private readonly Dictionary<(string SpriteId, int RequestedBaseSlot), (int BaseSlot, int Span)> spritePhysicalSlots = [];
    private readonly Dictionary<string, IReadOnlyDictionary<int, SharedPaletteSlot>> sceneSpritePalettes = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the 16-byte sprite palette ($3F10..$3F1F) active in <paramref name="sceneSymbol"/>, with each slot's
    /// entry 0 mirroring <paramref name="backdropColor"/> so the 32-byte commit upload keeps $3F10 aligned with $3F00.
    /// </summary>
    internal byte[] SpritePaletteFor(string sceneSymbol, byte backdropColor)
    {
        var result = Bytes.Skip(16).Take(16).ToArray();
        if (sceneSpritePalettes.TryGetValue(sceneSymbol, out var placed))
        {
            foreach (var (slot, palette) in placed)
            {
                var baseIndex = slot * 4;
                for (var i = 1; i < palette.Entries.Count; i++)
                {
                    result[baseIndex + i] = (byte)palette.Entries[i];
                }
            }
        }

        for (var slot = 0; slot < 4; slot++)
        {
            if (!rawIndexes.Contains(16 + (slot * 4)))
            {
                result[slot * 4] = backdropColor;
            }
        }

        return result;
    }

    /// <summary>The opaque palette entries each scene with its own sprite palettes uses (#4570), by its symbol.</summary>
    internal IReadOnlyDictionary<string, int> MapOpaqueSpriteEntries() =>
        sceneSpritePalettes.ToDictionary(
            scene => scene.Key,
            scene => Enumerable.Range(0, NesTarget.Capabilities.SpritePaletteSlots).Sum(slot =>
                scene.Value.TryGetValue(slot, out var palette) ? int.PopCount(palette.UsedEntryMask & 0b1110)
                : SpriteSlotHasOverrides(slot) ? 3
                : 0),
            StringComparer.Ordinal);

    /// <summary>
    /// The palette RAM image the boot code uploads: four background palettes, then four sprite palettes, from
    /// <see cref="NesBackgroundImage.DefaultPaletteRam"/>.
    /// </summary>
    public byte[] Bytes { get; } = [.. NesBackgroundImage.DefaultPaletteRam];

    /// <summary>
    /// The physical sprite palettes each placed use of a sprite shows in, by its sprite and the slot it asks for: the
    /// first slot and how many follow it (#2404).
    /// </summary>
    internal IReadOnlyDictionary<(string SpriteId, int RequestedBaseSlot), (int BaseSlot, int Span)> SpritePaletteSlots() =>
        new Dictionary<(string SpriteId, int RequestedBaseSlot), (int BaseSlot, int Span)>(spritePhysicalSlots);

    internal void SetRaw(int index, byte color)
    {
        Bytes[index] = color;
        rawIndexes.Add(index);
        if (index == 0 && !rawIndexes.Contains(16))
        {
            // $3F10 mirrors the backdrop $3F00, and the boot upload writes it last.
            Bytes[16] = color;
        }
    }

    /// <summary>
    /// Plans the glyphs' color indexes against background palette 0 as the setup leaves it (#3253): entry 0 and the
    /// entries a declaration or a raw write set keep their colors, and the glyphs' colors take the others. In a program
    /// whose scenes color palette 0 with their own art (<paramref name="besideScenes"/>, #3292) every entry keeps its
    /// color, which the glyphs share: taking one would recolor the scenes' own tiles. In a program whose run-time prints
    /// show over the scenes it activates (<paramref name="shown"/>, #3324), each font's glyphs are painted for the palette
    /// most of those scenes show under its prints' cells (SdkGlyphTiles.Paint), and judged against each.
    /// </summary>
    internal void PaintGlyphs(SdkGlyphTiles glyphs, bool besideScenes, SdkGlyphScenes shown)
    {
        var palette = new SdkGlyphPalette(
            [.. Bytes.Take(4).Select(NesPalette.Rgb)],
            Enumerable.Range(0, 4).Where(entry => besideScenes || explicitBackgroundSlots.Contains(0) || rawIndexes.Contains(entry)).ToHashSet(),
            NesPalette.HardwarePalette,
            NesTiledWorldImporter.EncodeNesTile,
            NesTarget.Intrinsics.TargetId) { Shown = shown };
        foreach (var (entry, color) in glyphs.Paint(palette))
        {
            Bytes[entry] = checked((byte)color.Id);
        }
    }

    internal byte[] BackgroundSnapshot() => Bytes.Take(16).ToArray();

    internal void RestoreBackground(byte[] snapshot) => snapshot.CopyTo(Bytes, 0);

    internal void ApplyLogical(int slot, IReadOnlyList<int> logicalColors, PaletteKind kind)
    {
        var colors = logicalColors.Select(LogicalPaletteToneToNesGray).ToArray();
        if (kind == PaletteKind.Sprite) explicitSpriteSlots.Add(slot);
        else explicitBackgroundSlots.Add(slot);

        var baseIndex = kind == PaletteKind.Background
            ? slot * 4
            : 16 + (slot * 4);
        for (var i = 0; i < colors.Length; i++)
        {
            Bytes[baseIndex + i] = (byte)colors[i];
        }
    }

    /// <summary>The four background palettes a world derives, for every slot no declaration set.</summary>
    internal void ApplyDerivedBackground(IReadOnlyList<byte> colors)
    {
        if (colors.Count != 16)
        {
            throw new InternalCompilerError("NES generated background palette derivation must produce four background palettes.");
        }

        for (var slot = 0; slot < 4; slot++)
        {
            if (!explicitBackgroundSlots.Contains(slot) && !BackgroundSlotHasRawOverrides(slot))
            {
                ApplyBackgroundPalette(slot, colors.Skip(slot * 4).Take(4).ToArray());
            }
        }

        // Only $3F10 mirrors the backdrop $3F00 (the other sprite-side first
        // entries mirror unrendered background entries). The 32-byte boot upload
        // writes $3F10 last, so keep it synchronized with the derived Tiled
        // universal color; the other three are written too, which is harmless.
        for (var slot = 0; slot < 4; slot++)
        {
            Bytes[16 + slot * 4] = Bytes[0];
        }
    }

    /// <summary>
    /// Places the object palettes <paramref name="patterns"/> ask for in the physical sprite slots no declaration
    /// pinned, sharing a slot between uses whose colors fit in one palette, and tells the patterns the entries their
    /// colors took there (#3711). When some patterns show in some maps only (#4570), each map places its own palettes.
    /// </summary>
    internal void PlaceObjectPalettes(Portable2DNesSpritePatterns patterns)
    {
        sceneSpritePalettes.Clear();
        var requests = patterns.PaletteRequests;
        foreach (var request in requests)
        {
            ValidateSpritePaletteSlots(request);
        }

        var slotCount = NesTarget.Capabilities.SpritePaletteSlots;
        var transparentEntry = NesTarget.Capabilities.Color.SpriteTransparentIndex;
        var pinnedSlots = Enumerable.Range(0, slotCount).Where(SpriteSlotHasOverrides).ToHashSet();
        var perMap = patterns.PaletteMaps.Count != 0;
        IReadOnlyList<string> maps = perMap ? patterns.PaletteMaps : [string.Empty];
        var placed = requests
            .Select(request => new PerScenePaletteSlotRequest(
                request.Colours.PreferredBaseSlot,
                request.Colours.SlotSpan,
                request.Colours.Layers,
                IsResident: request.Maps is null,
                request.Maps ?? maps,
                request.Colours.Source))
            .ToArray();

        var placement = PaletteSlotSharing.PlacePerScene(slotCount, pinnedSlots, transparentEntry, maps, placed)
            ?? throw SpritePaletteOverflow(patterns, placed, maps, perMap, slotCount, pinnedSlots, transparentEntry);
        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];
            spritePhysicalSlots[(request.Art, request.Colours.PreferredBaseSlot)] =
                (placement.BaseSlots[index], request.Colours.SlotSpan);
            if (request.Maps is null)
            {
                // Every map gives a resident use the same entries, so its patterns are recolored once.
                patterns.Recolor(index, placement.EntryMapsByScene[index][maps[0]], map: null);
            }
            else
            {
                foreach (var map in request.Maps)
                {
                    patterns.Recolor(index, placement.EntryMapsByScene[index][map], map);
                }
            }
        }

        if (perMap)
        {
            foreach (var (map, palettes) in placement.PalettesByScene)
            {
                sceneSpritePalettes[map] = palettes;
            }
        }

        if (placement.PalettesByScene.TryGetValue(maps[0], out var bootPalettes))
        {
            foreach (var (slot, palette) in bootPalettes)
            {
                ApplySpritePalette(slot, palette.Entries.Select(color => (byte)color).ToArray());
            }
        }
    }

    private static CompilerDiagnosticException SpritePaletteOverflow(
        Portable2DNesSpritePatterns patterns,
        PerScenePaletteSlotRequest[] placed,
        IReadOnlyList<string> maps,
        bool perMap,
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        int transparentEntry)
    {
        var requests = patterns.PaletteRequests;
        foreach (var map in maps)
        {
            var mapIndices = Enumerable.Range(0, requests.Count)
                .Where(index => !perMap || placed[index].IsResident || placed[index].ActiveScenes.Contains(map, StringComparer.Ordinal))
                .ToArray();
            var mapRequests = mapIndices
                .Select(index => requests[index].Colours)
                .ToArray();
            if (PaletteSlotSharing.Place(slotCount, pinnedSlots, transparentEntry, mapRequests) is not null)
            {
                continue;
            }

            var order = PaletteSlotSharing.PlacementOrder(mapRequests);
            var names = order
                .Select(i => $"'{requests[mapIndices[i]].Name}'")
                .Distinct(StringComparer.Ordinal);
            var overflowing = 0;
            while (PaletteSlotSharing.Place(slotCount, pinnedSlots, transparentEntry, order.Take(overflowing + 1).Select(i => mapRequests[i]).ToArray()) is not null)
            {
                overflowing++;
            }

            var culprit = requests[mapIndices[order[overflowing]]];
            var message = perMap
                ? $"NES sprite assets {string.Join(", ", names)} in scene '{patterns.MapName(map)}' need incompatible derived PNG palettes, exceeding the {slotCount} physical object palette slots. Reduce colors in that scene, move scene-only art out of resident sprites, use a target PNG variant, or deliberately override a palette."
                : $"NES sprite assets {string.Join(", ", names)} need incompatible derived PNG palettes, exceeding the {slotCount} physical object palette slots. Reduce resident colors, use a target PNG variant, or deliberately override a palette.";
            return ResourceFiles.Error(culprit.SourcePath, DiagnosticCodes.ResourceLimitExceeded, message);
        }

        var allNames = requests
            .Select(request => $"'{request.Name}'")
            .Distinct(StringComparer.Ordinal);
        return ResourceFiles.Error(
            requests[^1].SourcePath,
            DiagnosticCodes.ResourceLimitExceeded,
            $"NES sprite assets {string.Join(", ", allNames)} need incompatible cross-scene derived PNG palettes across shared sprite slots, exceeding the {slotCount} physical object palette slots. Reduce colors or give the shared sprites a common palette.");
    }

    // An automatic PNG overlay takes the slots after the requested one, which the NES's four must hold.
    private static void ValidateSpritePaletteSlots(NesPaletteRequest request)
    {
        var basePaletteSlot = request.Colours.PreferredBaseSlot;
        if (request.Colours.SlotSpan == 1 || basePaletteSlot >= NesTarget.Capabilities.SpritePaletteSlots)
        {
            return;
        }

        var requiredSlot = basePaletteSlot + request.Colours.SlotSpan - 1;
        if (requiredSlot >= NesTarget.Capabilities.SpritePaletteSlots)
        {
            throw Diagnostics.Error(
                request.DrawAt,
                DiagnosticCodes.SdkOperationTarget,
                $"NES sprite asset '{request.Name}' needs sprite palette slot {requiredSlot} for an automatic PNG overlay, but target 'nes' supports slots 0..{NesTarget.Capabilities.SpritePaletteSlots - 1}. Choose a lower base slot or reduce the sprite to three opaque colors.");
        }
    }

    private bool SpriteSlotHasRawOverrides(int slot)
    {
        var baseIndex = 16 + (slot * 4);
        return Enumerable.Range(baseIndex, 4).Any(rawIndexes.Contains);
    }

    private bool SpriteSlotHasOverrides(int slot) =>
        explicitSpriteSlots.Contains(slot) || SpriteSlotHasRawOverrides(slot);

    private void ApplySpritePalette(int slot, IReadOnlyList<byte> colors)
    {
        var baseIndex = 16 + (slot * 4);
        Bytes[baseIndex] = Bytes[0];
        for (var i = 1; i < colors.Count; i++)
        {
            Bytes[baseIndex + i] = colors[i];
        }
    }

    private bool BackgroundSlotHasRawOverrides(int slot)
    {
        var baseIndex = slot * 4;
        return Enumerable.Range(baseIndex, 4).Any(rawIndexes.Contains);
    }

    private void ApplyBackgroundPalette(int slot, IReadOnlyList<byte> colors)
    {
        var baseIndex = slot * 4;
        for (var i = 0; i < colors.Count; i++)
        {
            Bytes[baseIndex + i] = colors[i];
        }
    }

    private static int LogicalPaletteToneToNesGray(int tone)
    {
        return tone switch
        {
            0 => 0x30,
            1 => 0x10,
            2 => 0x00,
            3 => 0x0F,
            _ => throw new InternalCompilerError($"NES logical palette tone {tone} reached the NES palette writer; the declaration check keeps tones between 0 and 3."),
        };
    }
}
