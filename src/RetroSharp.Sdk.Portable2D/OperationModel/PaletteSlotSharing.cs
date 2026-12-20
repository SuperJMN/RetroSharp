namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// One palette a resource needs at a fixed offset from its base slot. Only the entries flagged in
/// <see cref="UsedEntryMask"/> (bit <c>n</c> for entry <c>n</c>) carry meaning; the others are free
/// for another resource sharing the slot.
/// </summary>
public sealed record PaletteSlotLayer(IReadOnlyList<int> Entries, int UsedEntryMask);

/// <summary>
/// A resource that needs <see cref="SlotSpan"/> contiguous physical palette slots. Layer <c>n</c> lands
/// on slot <c>base + n</c>; a <see langword="null"/> layer leaves that slot untouched.
/// <see cref="PreferredBaseSlot"/> is the slot the source asked for. Requests with the same
/// <see cref="Source"/> draw the same pixels, so each of their layers takes one entry map.
/// </summary>
public sealed record PaletteSlotRequest(
    int PreferredBaseSlot,
    int SlotSpan,
    IReadOnlyList<PaletteSlotLayer?> Layers,
    string? Source = null);

/// <summary>
/// Per-scene palette slot request (#4570): resident requests occupy every scene with one shared entry map;
/// scene-scoped requests occupy only <see cref="ActiveScenes"/> with one shared physical base slot and
/// per-scene entry maps.
/// </summary>
public sealed record PerScenePaletteSlotRequest(
    int PreferredBaseSlot,
    int SlotSpan,
    IReadOnlyList<PaletteSlotLayer?> Layers,
    bool IsResident,
    IReadOnlyList<string> ActiveScenes,
    string? Source = null);

/// <summary>
/// The palette written to one physical slot: the layers placed there merged entry by entry.
/// <see cref="UsedEntryMask"/> is the union of their used entries.
/// </summary>
public sealed record SharedPaletteSlot(IReadOnlyList<int> Entries, int UsedEntryMask);

/// <summary>
/// The base slot chosen for each request, in request order; for each request and layer, the entry each
/// of the layer's entries moved to (<see langword="null"/> for a null layer), which the resource's pixels
/// must take; and the merged palette of every slot they share, by ascending slot.
/// </summary>
public sealed record PaletteSlotPlacement(
    IReadOnlyList<int> BaseSlots,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<int>?>> EntryMaps,
    IReadOnlyDictionary<int, SharedPaletteSlot> Palettes);

/// <summary>
/// Result of <see cref="PaletteSlotSharing.PlacePerScene"/> (#4570): one physical base slot per request,
/// per-scene entry maps for each request's active scenes, and the merged palettes of each scene by ascending slot.
/// </summary>
public sealed record PerScenePaletteSlotPlacement(
    IReadOnlyList<int> BaseSlots,
    IReadOnlyList<IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>?>>> EntryMapsByScene,
    IReadOnlyDictionary<string, IReadOnlyDictionary<int, SharedPaletteSlot>> PalettesByScene);

/// <summary>
/// Shares a target's physical palette slots between resources whose palettes are compatible. A layer
/// fits a slot when its colors fit there under an entry map: each color it uses takes the entry where
/// the slot already holds that color (its own entry first), and each color the slot lacks keeps its own
/// entry when that one is free, otherwise takes the lowest free one; the transparent entry never moves.
/// A layer in a slot nobody uses yet keeps its entries. Pinned slots belong to the program (explicit
/// palettes); a request may only cover them at its preferred base slot, a request that asks for them
/// takes them, a layer there keeps its entries, and no request writes them.
/// </summary>
public static class PaletteSlotSharing
{
    /// <summary>
    /// The indexes of <paramref name="requests"/> in placement order: widest first, then the one whose
    /// layers use most entries, otherwise as given. Supersets are placed before the subsets that join them.
    /// </summary>
    public static IReadOnlyList<int> PlacementOrder(IReadOnlyList<PaletteSlotRequest> requests) =>
        Enumerable.Range(0, requests.Count)
            .OrderByDescending(index => requests[index].SlotSpan)
            .ThenByDescending(index => requests[index].Layers.Sum(layer => layer is null ? 0 : int.PopCount(layer.UsedEntryMask)))
            .ToArray();

    /// <summary>
    /// Places every request in <see cref="PlacementOrder"/>, trying the preferred base slot before
    /// the others in ascending order and backtracking on conflicts. Returns <see langword="null"/>
    /// when the requests cannot share the available slots.
    /// </summary>
    public static PaletteSlotPlacement? Place(
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        int transparentEntry,
        IReadOnlyList<PaletteSlotRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        const string singleScene = "";
        string[] scenes = [singleScene];
        var perSceneRequests = requests
            .Select(request => new PerScenePaletteSlotRequest(
                request.PreferredBaseSlot,
                request.SlotSpan,
                request.Layers,
                IsResident: false,
                scenes,
                request.Source))
            .ToArray();
        var placement = PlacePerScene(slotCount, pinnedSlots, transparentEntry, scenes, perSceneRequests);
        return placement is null
            ? null
            : new PaletteSlotPlacement(
                placement.BaseSlots,
                placement.EntryMapsByScene.Select(map => map[singleScene]).ToArray(),
                placement.PalettesByScene[singleScene]);
    }

    /// <summary>
    /// Places per-scene sprite palette requests across <paramref name="scenes"/> (#4570).
    /// Resident requests take one physical slot and one entry map across every scene; multi-scene scene-scoped
    /// requests take one physical slot across their active scenes with per-scene entry maps; single-scene requests
    /// are solved independently per scene starting from the shared slots, backtracking shared choices when needed.
    /// </summary>
    public static PerScenePaletteSlotPlacement? PlacePerScene(
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        int transparentEntry,
        IReadOnlyList<string> scenes,
        IReadOnlyList<PerScenePaletteSlotRequest> requests)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slotCount);
        ArgumentNullException.ThrowIfNull(pinnedSlots);
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(requests);

        var plain = requests
            .Select(request => new PaletteSlotRequest(request.PreferredBaseSlot, request.SlotSpan, request.Layers, request.Source))
            .ToArray();
        Validate(plain);

        if (scenes.Count == 0)
        {
            return new PerScenePaletteSlotPlacement(
                new int[requests.Count],
                Enumerable.Range(0, requests.Count).Select(_ => (IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>?>>)new Dictionary<string, IReadOnlyList<IReadOnlyList<int>?>>(StringComparer.Ordinal)).ToArray(),
                new Dictionary<string, IReadOnlyDictionary<int, SharedPaletteSlot>>(StringComparer.Ordinal));
        }

        var sharedOrder = Enumerable.Range(0, requests.Count)
            .Where(index => requests[index].IsResident || requests[index].ActiveScenes.Count > 1)
            .OrderByDescending(index => requests[index].IsResident ? 1 : 0)
            .ThenByDescending(index => requests[index].ActiveScenes.Count)
            .ThenByDescending(index => requests[index].SlotSpan)
            .ThenByDescending(index => requests[index].Layers.Sum(layer => layer is null ? 0 : int.PopCount(layer.UsedEntryMask)))
            .ThenBy(index => index)
            .ToArray();

        var sceneOnlyByScene = scenes.ToDictionary(
            scene => scene,
            scene => Enumerable.Range(0, requests.Count)
                .Where(index => !requests[index].IsResident
                    && requests[index].ActiveScenes.Count == 1
                    && string.Equals(requests[index].ActiveScenes[0], scene, StringComparison.Ordinal))
                .OrderByDescending(index => requests[index].SlotSpan)
                .ThenByDescending(index => requests[index].Layers.Sum(layer => layer is null ? 0 : int.PopCount(layer.UsedEntryMask)))
                .ThenBy(index => index)
                .ToArray(),
            StringComparer.Ordinal);

        var baseSlots = new int[requests.Count];
        var entryMapsByScene = Enumerable.Range(0, requests.Count)
            .Select(_ => new Dictionary<string, IReadOnlyList<IReadOnlyList<int>?>>(StringComparer.Ordinal))
            .ToArray();

        var initialApplied = scenes.ToDictionary(
            scene => scene,
            _ => new Dictionary<int, SharedPaletteSlot>(),
            StringComparer.Ordinal);
        var initialSourceMaps = scenes.ToDictionary(
            scene => scene,
            _ => new Dictionary<(string Source, int Layer), int[]>(),
            StringComparer.Ordinal);

        var finalPalettes = PlaceShared(0, initialApplied, initialSourceMaps);
        if (finalPalettes is null)
        {
            return null;
        }

        return new PerScenePaletteSlotPlacement(
            baseSlots,
            entryMapsByScene.Select(map => (IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>?>>)map).ToArray(),
            finalPalettes);

        Dictionary<string, IReadOnlyDictionary<int, SharedPaletteSlot>>? PlaceShared(
            int position,
            Dictionary<string, Dictionary<int, SharedPaletteSlot>> appliedByScene,
            Dictionary<string, Dictionary<(string Source, int Layer), int[]>> sourceMapsByScene)
        {
            if (position == sharedOrder.Length)
            {
                var solvedPalettes = new Dictionary<string, IReadOnlyDictionary<int, SharedPaletteSlot>>(scenes.Count, StringComparer.Ordinal);
                foreach (var scene in scenes)
                {
                    var localIndices = sceneOnlyByScene[scene];
                    if (localIndices.Length == 0)
                    {
                        solvedPalettes[scene] = new SortedDictionary<int, SharedPaletteSlot>(appliedByScene[scene]);
                        continue;
                    }

                    var localRequests = localIndices.Select(index => plain[index]).ToArray();
                    var localOrder = Enumerable.Range(0, localIndices.Length).ToArray();
                    var localBaseSlots = new int[localIndices.Length];
                    var localEntryMaps = new IReadOnlyList<IReadOnlyList<int>?>[localIndices.Length];
                    var solved = PlaceRemaining(
                        slotCount,
                        pinnedSlots,
                        transparentEntry,
                        localRequests,
                        localOrder,
                        localBaseSlots,
                        localEntryMaps,
                        appliedByScene[scene],
                        sourceMapsByScene[scene]);
                    if (solved is null)
                    {
                        return null;
                    }

                    for (var i = 0; i < localIndices.Length; i++)
                    {
                        var globalIndex = localIndices[i];
                        baseSlots[globalIndex] = localBaseSlots[i];
                        entryMapsByScene[globalIndex][scene] = localEntryMaps[i];
                    }

                    solvedPalettes[scene] = new SortedDictionary<int, SharedPaletteSlot>(solved);
                }

                return solvedPalettes;
            }

            var index = sharedOrder[position];
            var request = requests[index];
            var plainRequest = plain[index];
            foreach (var slot in CandidateSlots(slotCount, pinnedSlots, plainRequest))
            {
                if (request.IsResident)
                {
                    // All resident requests precede scene-scoped requests, so appliedByScene is identical across scenes.
                    var referenceScene = scenes[0];
                    if (Maps(slotCount, pinnedSlots, transparentEntry, plainRequest, slot, appliedByScene[referenceScene], sourceMapsByScene[referenceScene], allowPinned: slot == request.PreferredBaseSlot) is not { } maps)
                    {
                        continue;
                    }

                    baseSlots[index] = slot;
                    var nextApplied = new Dictionary<string, Dictionary<int, SharedPaletteSlot>>(scenes.Count, StringComparer.Ordinal);
                    var nextSourceMaps = new Dictionary<string, Dictionary<(string, int), int[]>>(scenes.Count, StringComparer.Ordinal);
                    foreach (var scene in scenes)
                    {
                        entryMapsByScene[index][scene] = maps;
                        nextApplied[scene] = Merge(pinnedSlots, plainRequest, slot, maps, appliedByScene[scene]);
                        nextSourceMaps[scene] = RecordSourceMaps(plainRequest.Source, maps, sourceMapsByScene[scene]);
                    }

                    if (PlaceShared(position + 1, nextApplied, nextSourceMaps) is { } placed)
                    {
                        return placed;
                    }
                }
                else
                {
                    var mapsForActive = new Dictionary<string, int[]?[]>(request.ActiveScenes.Count, StringComparer.Ordinal);
                    var fitsAll = true;
                    foreach (var scene in request.ActiveScenes)
                    {
                        if (Maps(slotCount, pinnedSlots, transparentEntry, plainRequest, slot, appliedByScene[scene], sourceMapsByScene[scene], allowPinned: slot == request.PreferredBaseSlot) is not { } maps)
                        {
                            fitsAll = false;
                            break;
                        }

                        mapsForActive[scene] = maps;
                    }

                    if (!fitsAll)
                    {
                        continue;
                    }

                    baseSlots[index] = slot;
                    var nextApplied = new Dictionary<string, Dictionary<int, SharedPaletteSlot>>(appliedByScene, StringComparer.Ordinal);
                    var nextSourceMaps = new Dictionary<string, Dictionary<(string, int), int[]>>(sourceMapsByScene, StringComparer.Ordinal);
                    foreach (var scene in request.ActiveScenes)
                    {
                        var maps = mapsForActive[scene];
                        entryMapsByScene[index][scene] = maps;
                        nextApplied[scene] = Merge(pinnedSlots, plainRequest, slot, maps, appliedByScene[scene]);
                        nextSourceMaps[scene] = RecordSourceMaps(plainRequest.Source, maps, sourceMapsByScene[scene]);
                    }

                    if (PlaceShared(position + 1, nextApplied, nextSourceMaps) is { } placed)
                    {
                        return placed;
                    }
                }
            }

            return null;
        }
    }

    private static Dictionary<int, SharedPaletteSlot>? PlaceRemaining(
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        int transparentEntry,
        IReadOnlyList<PaletteSlotRequest> requests,
        IReadOnlyList<int> order,
        int[] baseSlots,
        IReadOnlyList<IReadOnlyList<int>?>[] entryMaps,
        Dictionary<int, SharedPaletteSlot> initialApplied,
        Dictionary<(string Source, int Layer), int[]> initialSourceMaps)
    {
        return Place(0, initialApplied, initialSourceMaps);

        Dictionary<int, SharedPaletteSlot>? Place(
            int position,
            Dictionary<int, SharedPaletteSlot> applied,
            Dictionary<(string Source, int Layer), int[]> sourceMaps)
        {
            if (position == order.Count)
            {
                return applied;
            }

            var index = order[position];
            var request = requests[index];
            foreach (var slot in CandidateSlots(slotCount, pinnedSlots, request))
            {
                if (Maps(slotCount, pinnedSlots, transparentEntry, request, slot, applied, sourceMaps, allowPinned: slot == request.PreferredBaseSlot) is not { } maps)
                {
                    continue;
                }

                baseSlots[index] = slot;
                entryMaps[index] = maps;
                var nextSourceMaps = RecordSourceMaps(request.Source, maps, sourceMaps);

                if (Place(position + 1, Merge(pinnedSlots, request, slot, maps, applied), nextSourceMaps) is { } placed)
                {
                    return placed;
                }
            }

            return null;
        }
    }

    private static IEnumerable<int> CandidateSlots(
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        PaletteSlotRequest request)
    {
        // A request that asks for slots the program pinned shows in them, as the program asked.
        var asksForPinned = request.PreferredBaseSlot >= 0
            && request.PreferredBaseSlot + request.SlotSpan <= slotCount
            && Enumerable.Range(request.PreferredBaseSlot, request.SlotSpan).Any(pinnedSlots.Contains);
        return asksForPinned
            ? [request.PreferredBaseSlot]
            : Enumerable.Range(0, slotCount)
                .OrderBy(slot => slot == request.PreferredBaseSlot ? 0 : 1)
                .ThenBy(slot => slot);
    }

    private static Dictionary<(string Source, int Layer), int[]> RecordSourceMaps(
        string? source,
        int[]?[] maps,
        Dictionary<(string Source, int Layer), int[]> sourceMaps)
    {
        if (source is null)
        {
            return sourceMaps;
        }

        var next = new Dictionary<(string, int), int[]>(sourceMaps);
        for (var layer = 0; layer < maps.Length; layer++)
        {
            if (maps[layer] is { } map)
            {
                next[(source, layer)] = map;
            }
        }

        return next;
    }

    // The entry map of each layer at this base slot, or null when a layer does not fit there.
    private static int[]?[]? Maps(
        int slotCount,
        IReadOnlySet<int> pinnedSlots,
        int transparentEntry,
        PaletteSlotRequest request,
        int baseSlot,
        Dictionary<int, SharedPaletteSlot> applied,
        Dictionary<(string Source, int Layer), int[]> sourceMaps,
        bool allowPinned)
    {
        if (baseSlot < 0 || baseSlot + request.SlotSpan > slotCount)
        {
            return null;
        }

        var maps = new int[]?[request.Layers.Count];
        for (var offset = 0; offset < request.Layers.Count; offset++)
        {
            if (request.Layers[offset] is not { } layer)
            {
                continue;
            }

            var slot = baseSlot + offset;
            var pinned = pinnedSlots.Contains(slot);
            if (pinned && !allowPinned)
            {
                return null;
            }

            var sourceMap = request.Source is { } source && sourceMaps.TryGetValue((source, offset), out var recorded)
                ? recorded
                : null;
            if (pinned)
            {
                // A pinned slot holds the program's colors at the resource's own entries, so its pixels must stay there.
                if (sourceMap is not null && !IsIdentity(sourceMap))
                {
                    return null;
                }

                maps[offset] = Identity(layer.Entries.Count);
                continue;
            }

            var existing = applied.GetValueOrDefault(slot);
            if (sourceMap is not null)
            {
                if (existing is not null && !Compatible(existing, Moved(layer, sourceMap)))
                {
                    return null;
                }

                maps[offset] = sourceMap;
            }
            else if (EntryMap(existing, layer, transparentEntry) is { } map)
            {
                maps[offset] = map;
            }
            else
            {
                return null;
            }
        }

        return maps;
    }

    private static Dictionary<int, SharedPaletteSlot> Merge(
        IReadOnlySet<int> pinnedSlots,
        PaletteSlotRequest request,
        int baseSlot,
        int[]?[] maps,
        Dictionary<int, SharedPaletteSlot> applied)
    {
        var next = new Dictionary<int, SharedPaletteSlot>(applied);
        for (var offset = 0; offset < request.Layers.Count; offset++)
        {
            var slot = baseSlot + offset;
            if (request.Layers[offset] is not { } original || pinnedSlots.Contains(slot))
            {
                continue;
            }

            var layer = Moved(original, maps[offset]!);
            // A slot nobody uses yet starts from the layer's own palette, so its unused entries
            // keep the colors the resource suggested.
            var previous = next.TryGetValue(slot, out var existing) ? existing : new SharedPaletteSlot(layer.Entries, 0);
            var entries = previous.Entries.ToArray();
            for (var entry = 0; entry < entries.Length; entry++)
            {
                if ((layer.UsedEntryMask & (1 << entry)) != 0)
                {
                    entries[entry] = layer.Entries[entry];
                }
            }

            next[slot] = new SharedPaletteSlot(entries, previous.UsedEntryMask | layer.UsedEntryMask);
        }

        return next;
    }

    // Where each entry of the layer goes in the slot, or null when the slot has no room for its colors.
    private static int[]? EntryMap(SharedPaletteSlot? existing, PaletteSlotLayer layer, int transparentEntry)
    {
        var map = Identity(layer.Entries.Count);
        if (existing is null)
        {
            return map;
        }

        var unplaced = new List<int>();
        foreach (var entry in Used(layer.UsedEntryMask, layer.Entries.Count))
        {
            if (entry == transparentEntry)
            {
                // The transparent entry stays where it is, so the slot must not hold another color there.
                if (Uses(existing.UsedEntryMask, entry) && existing.Entries[entry] != layer.Entries[entry]) return null;
                continue;
            }

            var held = Used(existing.UsedEntryMask, existing.Entries.Count)
                .Where(slotEntry => slotEntry != transparentEntry && existing.Entries[slotEntry] == layer.Entries[entry])
                .OrderBy(slotEntry => slotEntry == entry ? 0 : 1)
                .ThenBy(slotEntry => slotEntry)
                .DefaultIfEmpty(-1)
                .First();
            if (held >= 0) map[entry] = held;
            else unplaced.Add(entry);
        }

        var taken = existing.UsedEntryMask | (1 << transparentEntry);
        var keeping = unplaced.Where(entry => !Uses(taken, entry)).ToArray();
        foreach (var entry in keeping)
        {
            taken |= 1 << entry;
        }

        foreach (var entry in unplaced.Except(keeping))
        {
            var free = Enumerable.Range(0, layer.Entries.Count).FirstOrDefault(slotEntry => !Uses(taken, slotEntry), -1);
            if (free < 0)
            {
                return null;
            }

            map[entry] = free;
            taken |= 1 << free;
        }

        return map;
    }

    // The layer with each used entry's color at the entry the map sends it to.
    private static PaletteSlotLayer Moved(PaletteSlotLayer layer, IReadOnlyList<int> map)
    {
        var entries = layer.Entries.ToArray();
        var mask = 0;
        foreach (var entry in Used(layer.UsedEntryMask, layer.Entries.Count))
        {
            entries[map[entry]] = layer.Entries[entry];
            mask |= 1 << map[entry];
        }

        return new PaletteSlotLayer(entries, mask);
    }

    private static int[] Identity(int entryCount) => Enumerable.Range(0, entryCount).ToArray();

    private static bool IsIdentity(IReadOnlyList<int> map) => map.Select((entry, index) => entry == index).All(same => same);

    private static bool Uses(int mask, int entry) => (mask & (1 << entry)) != 0;

    private static IEnumerable<int> Used(int mask, int entryCount) =>
        Enumerable.Range(0, entryCount).Where(entry => Uses(mask, entry));

    private static void Validate(IReadOnlyList<PaletteSlotRequest> requests)
    {
        int? entryCount = null;
        foreach (var request in requests)
        {
            if (request.SlotSpan < 1 || request.Layers.Count > request.SlotSpan)
            {
                throw new ArgumentException(
                    $"A palette slot request spans {request.SlotSpan} slots but has {request.Layers.Count} layers.",
                    nameof(requests));
            }

            foreach (var layer in request.Layers.OfType<PaletteSlotLayer>())
            {
                entryCount ??= layer.Entries.Count;
                if (layer.Entries.Count != entryCount)
                {
                    throw new ArgumentException("Every palette slot layer must have the same number of entries.", nameof(requests));
                }
            }
        }
    }

    private static bool Compatible(SharedPaletteSlot existing, PaletteSlotLayer candidate)
    {
        var shared = existing.UsedEntryMask & candidate.UsedEntryMask;
        for (var entry = 0; entry < candidate.Entries.Count; entry++)
        {
            if (Uses(shared, entry) && existing.Entries[entry] != candidate.Entries[entry])
            {
                return false;
            }
        }

        return true;
    }
}
