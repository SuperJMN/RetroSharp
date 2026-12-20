namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

/// <summary>One banked plane or read-only data location (bank and CPU window address).</summary>
public readonly record struct GameBoyBankedLocation(byte Bank, ushort Address);

/// <summary>Banked ROM placement of a payload, its directory and optional planes.</summary>
public sealed class GameBoyPayloadLocation
{
    private readonly Func<int, GameBoyBankedLocation>? translateOffset;

    internal GameBoyPayloadLocation(
        bool usesBankedPayload,
        GameBoyBankedLocation? packBase,
        GameBoyBankedLocation? directory,
        Func<int, GameBoyBankedLocation>? translateOffset,
        GameBoyBankedLocation? columnPlane,
        GameBoyBankedLocation? flagPlane)
    {
        UsesBankedPayload = usesBankedPayload;
        PackBase = packBase;
        Directory = directory;
        this.translateOffset = translateOffset;
        ColumnPlane = columnPlane;
        FlagPlane = flagPlane;
    }

    public bool UsesBankedPayload { get; }

    public GameBoyBankedLocation? PackBase { get; }

    public GameBoyBankedLocation? Directory { get; }

    public GameBoyBankedLocation? ColumnPlane { get; }

    public GameBoyBankedLocation? FlagPlane { get; }

    public GameBoyBankedLocation TranslateOffset(int relativeOffset) =>
        translateOffset is not null
            ? translateOffset(relativeOffset)
            : throw new InternalCompilerError("Payload is not placed in banked ROM.");

    internal static GameBoyPayloadLocation FromLayout(GameBoyRomLayout layout) =>
        new(
            layout.UsesBankedPayload,
            layout.PayloadPlacement is { } wp ? new GameBoyBankedLocation(wp.BaseBank, wp.BaseAddress) : null,
            layout.PayloadPlacement is { } wpDir ? new GameBoyBankedLocation(wpDir.Directory.Bank, wpDir.Directory.Address) : null,
            layout.PayloadPlacement is { } wpTranslate
                ? offset =>
                {
                    var far = wpTranslate.TranslateOffset(offset);
                    return new GameBoyBankedLocation(far.Bank, far.Address);
                }
                : null,
            layout.ColumnPlacement is { } col ? new GameBoyBankedLocation(col.Bank, col.Address) : null,
            layout.FlagPlacement is { } flags ? new GameBoyBankedLocation(flags.Bank, flags.Address) : null);
}

/// <summary>ABI constant group supplied by a machine extension for <see cref="GameBoyRuntimeAbiProjection"/>.</summary>
public sealed record GameBoyAbiConstantGroup(string GroupName, Type ConstantsType, IReadOnlyList<Type> MemberTypes);

/// <summary>A segmented payload with a directory and optional single-window planes.</summary>
public sealed record GameBoyBankedData(
    byte[] RuntimeDirectoryBytes,
    byte[]? ColumnTiles,
    byte[]? FlagBytes,
    Action<IZ80FamilyCodeBuilder> EmitStartupValidation);

/// <summary>ROM placements, frame costs and RAM available to a video lowering.</summary>
public sealed record GameBoyVideoSetup(
    IGameBoyObjectPatterns Patterns,
    GameBoyFramePlan Frame,
    GameBoyBankedLocation? MapData,
    GameBoyBankedLocation? FlagData,
    GameBoyBankedLocation? FlagPlane,
    bool BankedTileMap,
    bool HasBankedData,
    IZ80FamilyRamAllocator Ram);

/// <summary>Initial scroll, transfer mode and fixed routines requested by a video extension.</summary>
public sealed record GameBoyVideoWork(
    int BootScrollX,
    int BootScrollY,
    bool StagesUnpackedColumns,
    bool HasFixedRoutines,
    Action EmitSetup,
    Action EmitRoutines,
    Action EmitRestart,
    Action<GameBoyLoweringContext, GameBoyPayloadLocation> EmitBankedRuntime)
{
    internal static readonly GameBoyVideoWork Empty = new(0, 0, false, false, () => { }, () => { }, () => { }, (_, _) => { });
}
