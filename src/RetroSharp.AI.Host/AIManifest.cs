namespace RetroSharp.AI.Host;

/// <summary>Parsed and validated game manifest, a bundle's <c>game.ai.json</c> (schema v1.0).</summary>
public sealed record AIManifest(
    string SchemaVersion,
    string Target,
    string RomFileName,
    AIViewport Viewport,
    string Endianness,
    AIAddressSpace AddressSpace,
    AIProtocolManifest Protocol,
    IReadOnlyList<AIResourceDefinition> Resources,
    IReadOnlyList<AIActorDefinition> Actors,
    IReadOnlyDictionary<byte, string> Events,
    IReadOnlySet<byte> NewGameEvents,
    AIAssetsManifest Assets,
    IReadOnlyList<AIPromptDefinition> Prompts,
    AIUiManifest? Ui = null,
    AIPerceptionManifest? Perception = null,
    AIWorldManifest? World = null,
    AIScreenManifest? Screen = null,
    IReadOnlyList<AIPlacedActor>? Placed = null)
{
    public AIMemoryRegion GetRegion(string name)
    {
        foreach (var region in AddressSpace.Regions)
        {
            if (string.Equals(region.Name, name, StringComparison.Ordinal))
            {
                return region;
            }
        }

        throw new AIManifestException($"Memory region '{name}' is not declared in addressSpace.regions.");
    }

    public AIMemoryRegion? FindRegionContaining(ushort busAddress, int length)
    {
        if (length < 0)
        {
            return null;
        }

        var end = busAddress + length;
        foreach (var region in AddressSpace.Regions)
        {
            if (busAddress >= region.BusStart && end <= region.BusStart + region.Size)
            {
                return region;
            }
        }

        return null;
    }

    public AIResourceDefinition? FindResource(string name)
    {
        foreach (var resource in Resources)
        {
            if (string.Equals(resource.Name, name, StringComparison.Ordinal))
            {
                return resource;
            }
        }

        return null;
    }

    public (AIActorDefinition Actor, AIToolDefinition Tool)? FindTool(string actorName, string toolName)
    {
        foreach (var actor in Actors)
        {
            if (!string.Equals(actor.Name, actorName, StringComparison.Ordinal)
                && !string.Equals(actor.QualifiedName, actorName, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var tool in actor.Tools)
            {
                if (string.Equals(tool.Name, toolName, StringComparison.Ordinal))
                {
                    return (actor, tool);
                }
            }
        }

        return null;
    }

    public (AIActorDefinition Actor, AIToolDefinition Tool)? FindToolByActionId(byte actionId)
    {
        foreach (var actor in Actors)
        {
            foreach (var tool in actor.Tools)
            {
                if (tool.ActionId == actionId)
                {
                    return (actor, tool);
                }
            }
        }

        return null;
    }
}

public sealed record AIAddressSpace(int WidthBits, IReadOnlyList<AIMemoryRegion> Regions);

public sealed record AIMemoryRegion(string Name, ushort BusStart, string BusStartHex, int Size);

public sealed record AIProtocolManifest(
    byte Magic,
    byte ProtocolVersion,
    ushort BuildId,
    ushort MailboxAddress,
    int MailboxSize,
    string Region,
    int HeartbeatTimeoutFrames,
    AICmdResultCodes CmdResultCodes,
    AIProtocolFields Fields);

public sealed record AICmdResultCodes(byte None, byte Applied, byte RejectedBusy, byte RejectedInvalid);

public sealed record AIProtocolFields(
    ushort Magic,
    ushort ProtocolVersion,
    ushort BuildId,
    ushort Tick,
    ushort Connected,
    ushort Busy,
    ushort AppliedCmdSeq,
    ushort CmdResult,
    ushort HostHeartbeat,
    ushort CmdSeq,
    ushort CmdActionId,
    ushort CmdArgsBase,
    int CmdArgsCapacity,
    ushort EventHead,
    int EventCapacity,
    int EventStride,
    ushort EventBuffer,
    ushort HostGame,
    ushort HostGameEvent);

public sealed record AIResourceDefinition(string Name, bool ReadOnly, AIStorageNode Storage);

public enum AIStorageKind
{
    Scalar,
    Array,
    Struct,
    Union,

    /// <summary>A value the build fixes, in no RAM (<see cref="AIStorageNode.Value"/>), with enum labels that name it.</summary>
    Constant,
}

public sealed record AIStorageField(string Name, AIStorageNode Storage);

public sealed record AIUnionCase(byte Tag, string Type, AIStorageNode Storage);

public sealed record AIStorageNode(
    AIStorageKind Kind,
    string Type,
    string? WireType,
    string? Region,
    ushort? Address,
    int Size,
    int? Length,
    int? Stride,
    IReadOnlyDictionary<long, string> EnumValues,
    AIStorageNode? Element,
    IReadOnlyList<AIStorageField> Fields,
    AIStorageNode? Tag,
    IReadOnlyList<AIUnionCase> Cases,
    long? Value = null);

public sealed record AIActorDefinition(
    string Name,
    string QualifiedName,
    string ContextType,
    IReadOnlyList<AIToolDefinition> Tools);

public sealed record AIToolDefinition(
    byte ActionId,
    string Name,
    int ArgsSize,
    IReadOnlyList<AIToolParameter> Parameters);

public sealed record AIToolParameter(
    string Name,
    string Type,
    string WireType,
    int Offset,
    int Size,
    IReadOnlyDictionary<long, string> EnumValues);

public sealed record AIAssetsManifest(IReadOnlyList<AISceneAsset> Scenes, IReadOnlyList<AIFontAsset> Fonts);

/// <summary>A declared <c>SceneAsset</c>: its name, its Tiled map, and the value a <c>SceneAsset</c> field holds when it names it.</summary>
public sealed record AISceneAsset(string Name, string Path, int Value, AISceneTiles? Tiles = null);

/// <summary>
/// Where a scene's tile changes (#4280) fall on its Tiled map, as the build's importer read the map: <see cref="Layer"/>,
/// the tile layer the scene is drawn from, which a change replaces while the map's other layers stay; <see cref="FirstRow"/>,
/// the map row the scene's rows count from; and <see cref="Named"/>, the global id of each tile the map's tilesets name.
/// </summary>
public sealed record AISceneTiles(string Layer, int FirstRow, IReadOnlyDictionary<string, int> Named);

public sealed record AIFontAsset(string Name, string Path, string Characters);

public sealed record AIPromptDefinition(string Role, string Kind, string? Text, string? Path);

/// <summary>
/// Where the game keeps its player's and its companion's positions and rooms (<c>AI.ExposePlayer</c>,
/// <c>AI.ExposeCompanion</c>), which <see cref="AIPerception"/> samples. A game may declare a player alone. A room is a
/// <c>SceneAsset</c> field, whose value names the scene of <see cref="AIAssetsManifest.Scenes"/> with that
/// <see cref="AISceneAsset.Value"/>.
/// </summary>
public sealed record AIPerceptionManifest(AIPerceivedActorStorage Player, AIPerceivedActorStorage? Companion);

/// <summary>
/// The scalar storage of one perceived actor's coordinates and room, and, for the player when the game declares it
/// (<c>AI.ExposePlayerFacing</c>), which way he faces.
/// </summary>
public sealed record AIPerceivedActorStorage(AIStorageNode X, AIStorageNode Y, AIStorageNode Room, AIPerceivedFacing? Facing = null);

/// <summary>
/// Which way the player faces: <see cref="Storage"/>, a field of the game's enum, whose labels <c>Up</c>, <c>Down</c>,
/// <c>Left</c> and <c>Right</c> name the directions (another label faces none), and the size of his body in pixels,
/// whose top-left corner the position is, so the host measures what lies in front of him from its centre.
/// </summary>
public sealed record AIPerceivedFacing(AIStorageNode Storage, int Width, int Height)
{
    /// <summary>The four labels a facing's enum names, each with the step it points to on the map.</summary>
    public static IReadOnlyDictionary<string, (int X, int Y)> Directions { get; } = new Dictionary<string, (int X, int Y)>(StringComparer.Ordinal)
    {
        ["Up"] = (0, -1),
        ["Down"] = (0, 1),
        ["Left"] = (-1, 0),
        ["Right"] = (1, 0),
    };
}

/// <summary>
/// An actor of an exposed resource that the game places (#4463): a type that implements Portable2D's <c>IActor</c>
/// whose <c>X()</c>, <c>Y()</c> and <c>IsActive()</c> each return a field. <see cref="Resource"/> is the
/// <c>AI.Expose</c> name that holds it and <see cref="Name"/> its type's, the game's name for it (<c>Turret</c>);
/// <see cref="X"/>, <see cref="Y"/> and <see cref="Active"/> are those fields, scalars that inside an array are element
/// 0's with the array's length and stride, one actor per element; and <see cref="When"/> the union cases it lies in:
/// an element holds this actor while each tag has its value.
/// </summary>
public sealed record AIPlacedActor(string Resource, string Name, AIStorageNode X, AIStorageNode Y, AIStorageNode Active, IReadOnlyList<AIPlacedCase> When);

/// <summary>A union's tag and the value it has while the union holds one of its cases.</summary>
public sealed record AIPlacedCase(AIStorageNode Tag, long Value);

public sealed record AIUiManifest(AIDialogueUiManifest? Dialogue, AIBarkUiManifest? Bark);

/// <summary>
/// The world state the game's SDK keeps in RAM, each part null when the game keeps none of it.
/// <see cref="TileChanges"/> (#4280): the tiles the game's <c>Scene.SetTile</c> calls changed in the active scene, a
/// struct of <c>count</c>, the changes in use, and <c>changes</c>, entries of a <c>column</c> and a <c>row</c> of the
/// scene (<see cref="AISceneTiles"/> places them on its map) and a <c>tile</c> whose enum labels are the tiles' Tiled
/// names. <see cref="Memory"/> (#4307): the scenes' memory, what each scene showed, in its cells the tileset marks
/// <c>remembered</c>, when the game last left it, a struct of one field per byte, each a <c>scene</c>, a <c>column</c>
/// and a <c>row</c>, constants, and a <c>tile</c>, the byte, whose enum labels name the tile each value shows; a value
/// with no label shows the cell as Tiled drew it. <see cref="Collectibles"/> (#4308): the authored collectibles
/// <c>Scene.Collect</c> takes, a struct of one field per collectible of each scene, each its <c>scene</c> (left out in a
/// game that activates no scenes), <c>column</c>, <c>row</c>, <c>kind</c>, <c>collected</c>, whose enum label names
/// the tile a taken one shows, and <c>mask</c>, constants, and <c>taken</c>, the byte whose <c>mask</c> bit is set once
/// it is taken while its scene is active. <see cref="ActiveScene"/> (#4308): in a game that activates scenes, the byte
/// whose enum labels name the active scene; the change list and the collectible bits are that scene's. Without it, they
/// are the one scene's of <see cref="AIAssetsManifest.Scenes"/>, or no scene's in a manifest that lists several.
/// </summary>
public sealed record AIWorldManifest(AIStorageNode? TileChanges, AIStorageNode? Memory = null, AIStorageNode? Collectibles = null, AIStorageNode? ActiveScene = null);

/// <summary>
/// The size in pixels of the target's screen, as the build gives it (its Viewport before a HUD takes rows of it): the
/// window of the hero's scene a view of the player's screen drawn from its map shows (#4464), the camera not being known.
/// </summary>
public sealed record AIViewport(int Width, int Height);

/// <summary>
/// What the target's runtime keeps that a renderer of its screen needs beyond the hardware's registers (#4459), each a
/// struct whose fields the target names, their storage a byte or a word at its address on the CPU bus, in no region, or
/// a constant: <see cref="Camera"/>, where the screen stands in the scene, and <see cref="PageBand"/>, in a game that
/// shows its page over a band of rows, a dialogue box, when the band shows, from which line and with which tile map and
/// scroll above it and in it. A target with no renderer writes none (<see cref="AIScreen"/>).
/// </summary>
public sealed record AIScreenManifest(AIStorageNode Camera, AIStorageNode? PageBand);

/// <summary>One changed cell: its column and row in the scene's Tiled map and the name of the tile it shows.</summary>
public sealed record AITileChange(int Column, int Row, string Tile);

/// <summary>
/// The world state the game's SDK keeps (<see cref="AIGameSession.ReadWorldStateAsync"/>): the active scene, null when
/// the manifest cannot tell; the tiles the game has changed in it; and the remembered cells of the scenes' memory, each
/// with its scene.
/// </summary>
public sealed record AIWorldState(string? ActiveScene, IReadOnlyList<AITileChange> Changes, IReadOnlyList<(string Scene, AITileChange Cell)> Remembered);

/// <summary>
/// Dialogue UI section aligned to #4214's SPSC <c>AIDialogueMailbox</c> contract, carrying protocol code records
/// (matching <see cref="AICmdResultCodes"/>), font characters, and resolved <c>u8[N]</c> row addresses.
/// </summary>
public sealed record AIDialogueUiManifest(
    ushort? MailboxAddress,
    int MailboxSize,
    string Region,
    string Font,
    string Characters,
    int Rows,
    int Cols,
    int OptionChars,
    int MaxOptions,
    AIDialogueStateCodes States,
    AIDialogueRequestKindCodes RequestKinds,
    AIDialogueViewKindCodes ViewKinds,
    AIProactiveResultCodes ProactiveResultCodes,
    AIDialogueUiFields Fields);

public sealed record AIDialogueStateCodes(byte Closed, byte WaitingAI, byte ShowingPage, byte ChoosingOption, byte Typing);

public sealed record AIDialogueRequestKindCodes(
    byte None,
    byte Talk,
    byte Said,
    byte ViewSwap,
    byte ViewSwapMenuArg);

public sealed record AIDialogueViewKindCodes(byte Page, byte Menu);

public sealed record AIProactiveResultCodes(byte None, byte Opened, byte RejectedBusy, byte Superseded);

public sealed record AIDialogueUiFields(
    ushort State,
    ushort ReqSeq,
    ushort ReqKind,
    ushort ReqArg,
    ushort AckRespSeq,
    ushort AckProactiveSeq,
    ushort ProactiveResult,
    ushort RespSeq,
    ushort ProactiveSeq,
    ushort ViewKind,
    ushort PageIndex,
    ushort PageCount,
    ushort OptionCount,
    ushort SaidOption,
    IReadOnlyList<ushort> Rows,
    IReadOnlyList<ushort> Said);

/// <summary>HUD bark UI section aligned to #4214's SPSC <c>AIBarkMailbox</c> contract.</summary>
public sealed record AIBarkUiManifest(
    ushort? MailboxAddress,
    int MailboxSize,
    string Region,
    string Font,
    string Characters,
    int Cols,
    int MaxChars,
    int HudRow,
    AIBarkUiFields Fields);

public sealed record AIBarkUiFields(
    ushort AppliedBarkSeq,
    ushort BarkFrames,
    ushort BarkSeq,
    ushort BarkDuration,
    ushort BarkText);
