namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>Per-build camera setup inputs handed to <see cref="Portable2DGameBoyCamera"/>.</summary>
internal sealed class GameBoyCameraSetupContext
{
    internal GameBoyCameraSetupContext(
        GameBoyMultiMapDescriptor? multiMap,
        bool usesPackedWorldRuntime,
        IReadOnlyList<ushort> packedEdgeSlotStarts,
        bool repeatsWorldVertically,
        bool showsSceneOnce,
        bool holdsDisplay,
        bool holdsBootDisplay,
        bool publishesScroll,
        bool waitsForFrames,
        long publicationCycles,
        long videoSafeCyclesAfterPublication,
        int hudRows,
        int playfieldRows,
        int mapColumnHeight,
        int mapRowPadding,
        int mapDataStride,
        int? singleWorldWidth,
        int? singleWorldHeight,
        int cameraWorldHeight,
        GameBoyBankedLocation? mapDataPlacement,
        bool isTileMapBanked,
        IZ80FamilyRamAllocator ram)
    {
        MultiMap = multiMap;
        UsesPackedWorldRuntime = usesPackedWorldRuntime;
        PackedEdgeSlotStarts = packedEdgeSlotStarts;
        RepeatsWorldVertically = repeatsWorldVertically;
        ShowsSceneOnce = showsSceneOnce;
        HoldsDisplay = holdsDisplay;
        HoldsBootDisplay = holdsBootDisplay;
        PublishesScroll = publishesScroll;
        WaitsForFrames = waitsForFrames;
        PublicationCycles = publicationCycles;
        VideoSafeCyclesAfterPublication = videoSafeCyclesAfterPublication;
        HudRows = hudRows;
        PlayfieldRows = playfieldRows;
        MapColumnHeight = mapColumnHeight;
        MapRowPadding = mapRowPadding;
        MapDataStride = mapDataStride;
        SingleWorldWidth = singleWorldWidth;
        SingleWorldHeight = singleWorldHeight;
        CameraWorldHeight = cameraWorldHeight;
        MapDataPlacement = mapDataPlacement;
        IsTileMapBanked = isTileMapBanked;
        Ram = ram;
    }

    public GameBoyMultiMapDescriptor? MultiMap { get; }

    public bool UsesPackedWorldRuntime { get; }

    public IReadOnlyList<ushort> PackedEdgeSlotStarts { get; }

    public bool RepeatsWorldVertically { get; }

    public bool ShowsSceneOnce { get; }

    public bool HoldsDisplay { get; }

    public bool HoldsBootDisplay { get; }

    public bool PublishesScroll { get; }

    public bool WaitsForFrames { get; }

    public long PublicationCycles { get; }

    public long VideoSafeCyclesAfterPublication { get; }

    public int HudRows { get; }

    public int PlayfieldRows { get; }

    public int MapColumnHeight { get; }

    public int MapRowPadding { get; }

    public int MapDataStride { get; }

    public int? SingleWorldWidth { get; }

    public int? SingleWorldHeight { get; }

    public int CameraWorldHeight { get; }

    public GameBoyBankedLocation? MapDataPlacement { get; }

    public bool IsTileMapBanked { get; }

    public IZ80FamilyRamAllocator Ram { get; }
}

/// <summary>Compiled multi-map set exposed to lowering extensions.</summary>
internal sealed record GameBoyMultiMapDescriptor(
    IReadOnlyList<Portable2DGameBoyMapImage> Maps,
    byte StartupId,
    int CompositeWidth,
    int CompositeHeight);

internal sealed record GameBoyTileChangeSetup(IReadOnlyList<Portable2DGameBoyMapImage> Maps, IZ80FamilyRamAllocator Ram);

/// <summary>Inputs handed to <see cref="Portable2DGameBoyCollision"/> during Game Boy compilation.</summary>
internal sealed class GameBoyFlagQuerySetup
{
    internal GameBoyFlagQuerySetup(
        IGameBoyObjectPatterns objectPatterns,
        int screenWidth,
        bool repeatsVertically,
        bool startsWithoutActive,
        bool usesPackedMap,
        bool hasMultiMap,
        int mapFlagColumnCount,
        GameBoyBankedLocation? mapFlagDataPlacement,
        GameBoyBankedLocation? compiledFlagPlanePlacement,
        string? packedFlagLookupLabel,
        string? compiledFlagAddressLabel,
        IZ80FamilyRamAllocator ram)
    {
        ObjectPatterns = objectPatterns;
        ScreenWidth = screenWidth;
        RepeatsVertically = repeatsVertically;
        StartsWithoutActive = startsWithoutActive;
        UsesPackedMap = usesPackedMap;
        HasMultiMap = hasMultiMap;
        MapFlagColumnCount = mapFlagColumnCount;
        MapFlagDataPlacement = mapFlagDataPlacement;
        CompiledFlagPlanePlacement = compiledFlagPlanePlacement;
        PackedFlagLookupLabel = packedFlagLookupLabel;
        CompiledFlagAddressLabel = compiledFlagAddressLabel;
        Ram = ram;
    }

    /// <summary>The tenant of the object patterns, which knows the width of each sprite.</summary>
    public IGameBoyObjectPatterns ObjectPatterns { get; }

    public int ScreenWidth { get; }

    public bool RepeatsVertically { get; }

    public bool StartsWithoutActive { get; }

    public bool UsesPackedMap { get; }

    public bool HasMultiMap { get; }

    public int MapFlagColumnCount { get; }

    public GameBoyBankedLocation? MapFlagDataPlacement { get; }

    public GameBoyBankedLocation? CompiledFlagPlanePlacement { get; }

    public string? PackedFlagLookupLabel { get; }

    public string? CompiledFlagAddressLabel { get; }

    public IZ80FamilyRamAllocator Ram { get; }
}
