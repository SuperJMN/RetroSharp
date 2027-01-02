namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;

internal sealed record Portable2DNesImage : NesBackgroundImage
{
    public override string PayloadName => "worldpack";

    private IReadOnlyList<NesCompiledSceneDescriptor>? compiled;
    internal IReadOnlyList<NesCompiledSceneDescriptor> Scenes => compiled ??=
        Runtime.ActivatedMaps is { } maps
            ? [.. maps.Worlds.Select(map => map.Describe(!maps.PacksWorlds))]
            : [];

    internal required NesRuntimeBackground Runtime { get; set; }
    internal NesScrollSchedule? Schedule { get; private set; }

    /// <summary>The bands of the scene with the most.</summary>
    internal int Bands => Maps.Max(map => (int?)map.Strips.Max(strip => strip.Mover)) ?? 0;

    private IEnumerable<NesRuntimeMap> Maps =>
        Runtime.ActivatedMaps?.Worlds.Select(world => world.PackedWorld) ?? (Runtime.PackedMap is { } map ? [map] : []);

    internal bool HoldsBootDisplay { get; init; }

    public override void PlaceWindows(IReadOnlyDictionary<string, int> pages) =>
        Runtime = Runtime with { ActivatedMaps = Runtime.ActivatedMaps?.WithSpriteChrPages(pages) };

    public override NesScrollSchedule? PrepareSchedule()
    {
        // A strip after a scene's first takes an event at most: one may lie past the screen's last line.
        var bands = Maps.Max(map => (int?)map.Strips.Count - 1) ?? 0;
        var split = Split is { } hud ? HudSplit(hud, this) : null;
        if (split is not null)
        {
            Runtime = Runtime with { ActivatedMaps = Runtime.ActivatedMaps?.UnderSplit(split) };
        }

        return Schedule = split is null && bands == 0 ? null : new NesScrollSchedule(split, bands)
        {
            HidesTop = split?.TopScrollRow is { } top && SceneStartRows(Runtime).Any(row => row < top),
        };
    }

    public override bool PreferInline => Runtime.RepeatsVertically;
    public override bool RequiresR6 => Runtime.ActivatedMaps?.PacksWorlds == true;
    public override byte[]? Payload => StagedWorld?.SerializedBytes;
    public override bool NeedsPayload(bool streams) =>
        Runtime.PackedMap?.Animations.IsEmpty == false ||
        streams && Runtime.PackedMap?.Height > NesTarget.Capabilities.MaxBackgroundTileWritesPerFrame ||
        RequiresR6;
    public override IReadOnlyList<(string Owner, byte[] Bytes)> AdditionalPayloads =>
        Runtime.ActivatedMaps is { PacksWorlds: true } maps
            ? [.. maps.Worlds.Skip(1).Select(map => ($"worldpack:{map.Handle.Name}", map.PackedWorld.SerializedBytes))]
            : [];

    public override int? GridLimit => ResidentCollisionGridMaxBytes;
    public override IReadOnlyList<byte[]>? ColumnAttributes => Runtime.MapColumnAttributes?.Rows.Select(row => row.BytesByColumnBlock).ToArray();
    public override IReadOnlyList<int> SpritePalettes(string key, int slot) => Runtime.SpritePalettes(key, slot);

    public override IEnumerable<(string Owner, int Length)> PinnedSections(bool includeRows)
    {
        if ((includeRows || UsesResidentGrid) && Runtime.MapSize is { } map)
            yield return ("pinned:world-flag-pointers", 2 * map.Height);
        if (includeRows && Runtime.MapColumnAttributes is { } attributes)
            for (var row = 0; row < attributes.Rows.Count; row++)
                yield return ($"pinned:world-column-attributes:{row}", attributes.Rows[row].BytesByColumnBlock.Length);
    }

    // One byte per hardware cell; a full NES screen is 32x30 = 960 bytes.
    public const int ResidentCollisionGridMaxBytes = 1_024;

    // A packed world small enough to keep its whole flag grid resident answers collision probes with
    // a direct row-pointer read instead of the WorldPack lookup. The pack still feeds the camera.
    public override bool UsesResidentGrid =>
        Runtime is { PackedMap: not null, ActivatedMaps: null, MapSize: { } map } &&
        map.Width * map.Height <= ResidentCollisionGridMaxBytes;

    /// <summary>Whether the program collects tiles with Scene.Collect (#1444).</summary>
    internal bool CollectsTiles => Runtime.CollectsTiles;

    /// <summary>Whether the program changes tiles with SetTile (#1502).</summary>
    internal bool SetsTiles => Runtime.SetsTiles;

    /// <summary>Whether the program changes world tiles at run time, by Scene.Collect or SetTile.</summary>
    internal bool ChangesTiles => CollectsTiles || SetsTiles;

    /// <summary>
    /// Whether SetTile writes a changed cell's palette (#3709): a scene it changes is drawn with more than one
    /// background palette.
    /// </summary>
    internal bool SetsCellPalettes => SetsTiles && Runtime.ChangedMaps.Any(world => world.Map.ChangesCellPalettes);

    /// <summary>
    /// Whether Scene.Collect writes a collected cell's palette (#4002): a scene it collects in draws a replacement with
    /// another background palette than its collectible.
    /// </summary>
    internal bool CollectsCellPalettes => CollectsTiles && Runtime.ChangedMaps.Any(world => world.Map.CollectsCellPalettes);

    /// <summary>Whether a cell SetTile changes or Scene.Collect collects writes its palette, which the redraw queue carries.</summary>
    public override bool WritesCellPalettes => SetsCellPalettes || CollectsCellPalettes;

    internal bool StagesPlainCellPalettes => WritesCellPalettes && StreamsColumns && Runtime.MapColumnAttributes is not null;
    // Whether a camera over a scene kept whole in ROM builds each column it streams in RAM before the vertical blank,
    // where the column takes its collected and changed cells (#4717): in a program whose tiles change and whose camera
    // moves horizontally. The packed camera has slots of its own.
    public override bool StagesPlainColumns => ChangesTiles && StreamsColumns;
    private static IEnumerable<int> SceneStartRows(NesRuntimeBackground scenes) =>
        scenes.ActivatedMaps is { } plan ? plan.Worlds.Select(world => world.StartScrollRow)
        : scenes.MapSize is not null ? [scenes.MapStartScrollRow]
        : [];

    // The split of the HUD beside the scenes' cells, or the build's error at the Hud.Print that names its last row when they
    // leave it none.
    private static NesScrollSplit HudSplit((int Top, int Rows, SourceSpan At) hud, NesBackgroundImage scenes)
    {
        var line = hud.Top * 8;
        return NesScrollSplit.Beside(line, scenes.RowsTaken, scenes.ColumnsTaken) ?? throw Diagnostics.Error(
            hud.At,
            DiagnosticCodes.ResourceLimitExceeded,
            $"'Hud.Print' at row {hud.Rows - 1} ends the HUD, which the NES shows under a camera that scrolls the map "
            + "from name-table cells its scenes leave: the right name tables when the scenes take only the first 32 columns, as they do under a camera that "
            + "never moves horizontally when none is wider and none has a background layer, or else rows from the start of a block of 4; "
            + $"its scenes take rows 0 to {scenes.RowsTaken - 1} and columns 0 to {scenes.ColumnsTaken - 1} of the 60 rows and 64 columns the name tables hold, which leaves too few. "
            + $"Make the scenes at most {NesScrollSplit.MostRowsTakenBeside(line)} rows tall, keep the camera's X at 0 over scenes at most 32 columns wide without a background layer, "
            + "print in fewer HUD rows, or write the text with Text.Print.");
    }

    /// <summary>
    /// The WorldPack the ROM may stage its columns from: the program's packed scene, or the first of its packed activated
    /// scenes, which the packed runtimes are linked for; none without a packed scene.
    /// </summary>
    internal NesRuntimeMap? StagedWorld =>
        Runtime.PackedMap ?? (Runtime.ActivatedMaps is { PacksWorlds: true } plan ? plan.Worlds[0].PackedWorld : null);

}

internal static class NesVideoExtensions
{
    extension(NesVideoServices services)
    {
        private Portable2DNesImage ImagePlan => (Portable2DNesImage)services.Image;
        internal IReadOnlyList<NesCompiledSceneDescriptor> Scenes => services.ImagePlan.Scenes;
        internal bool HasCompiledWorlds => services.ImagePlan.Runtime.ActivatedMaps is not null;
        internal bool HoldsBootDisplay => services.ImagePlan.HoldsBootDisplay;
        internal bool BootHoldsRendering => services.ImagePlan.BootHoldsRendering;
        internal bool HasStartupWorld => services.ImagePlan.Runtime.ActivatedMaps?.HasStartupWorld ?? false;
        internal bool HoldsDisplay => services.ImagePlan.Runtime.ActivatedMaps?.HoldsDisplay ?? false;
        internal bool PacksWorlds => services.ImagePlan.Runtime.ActivatedMaps?.PacksWorlds ?? false;
        internal bool HasAnimations => services.ImagePlan.Runtime.ActivatedMaps?.HasAnimations ?? false;
        internal bool UsesBankedSpriteChr => services.ImagePlan.Runtime.ActivatedMaps?.UsesBankedSpriteChr ?? false;
        internal bool KeepsActiveShape => services.ImagePlan.Runtime.ActivatedMaps?.KeepsActiveShape ?? false;
        internal bool VariableWidth => services.ImagePlan.Runtime.ActivatedMaps?.VariableWidth ?? false;
        internal bool ShowsOnceVaries => services.ImagePlan.Runtime.ActivatedMaps?.ShowsOnceVaries ?? false;
        internal bool SmallestStillRingXVaries => services.ImagePlan.Runtime.ActivatedMaps?.SmallestStillRingXVaries ?? false;
        internal bool StartVaries => services.ImagePlan.Runtime.ActivatedMaps?.StartVaries ?? false;
        internal bool StartRowVaries => services.ImagePlan.Runtime.ActivatedMaps?.StartRowVaries ?? false;
        internal bool TopVaries => services.ImagePlan.Runtime.ActivatedMaps?.TopVaries ?? false;
        internal bool NeedsVisibleTileColumnHigh => services.ImagePlan.Runtime.NeedsVisibleTileColumnHigh;
    }
}
