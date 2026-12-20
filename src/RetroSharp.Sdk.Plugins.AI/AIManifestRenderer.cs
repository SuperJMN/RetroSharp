namespace RetroSharp.Sdk.Plugins.AI;

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RetroSharp.Sdk.Plugin;

internal sealed record AIExposedResourcePlan(
    string Name,
    SdkPluginFieldPath Path,
    SdkPluginTrackedStorage Tracked);

/// <summary>
/// Where the host reads one perceived actor's coordinates and room: tracked scalar paths named x, y and room; and, for a
/// player declared with it, his facing.
/// </summary>
internal sealed record AIPerceivedActorPlan(
    AIExposedResourcePlan X,
    AIExposedResourcePlan Y,
    AIExposedResourcePlan Room,
    AIPerceivedFacingPlan? Facing = null);

/// <summary>The player's facing, a tracked enum field naming Up, Down, Left and Right, and his body's size in pixels.</summary>
internal sealed record AIPerceivedFacingPlan(AIExposedResourcePlan Storage, int Width, int Height);

internal sealed record AIPerceptionPlan(AIPerceivedActorPlan Player, AIPerceivedActorPlan? Companion);

internal sealed record AIParameterPlan(
    string Name,
    string TypeName,
    string WireType,
    int Offset,
    int Size,
    bool IsEnum,
    string? EnumGlobalName,
    IReadOnlyDictionary<string, string>? EnumValues);

internal sealed record AIActionPlan(
    byte ActionId,
    string Name,
    bool IsStatic,
    string ActorGlobalName,
    SdkPluginTypeReference ContextType,
    int ArgsSize,
    IReadOnlyList<AIParameterPlan> Parameters);

internal sealed record AIActorPlan(
    string Name,
    string QualifiedName,
    string ContextType,
    IReadOnlyList<AIActionPlan> Tools);

/// <summary>A declared SceneAsset: its name, its map and the value a SceneAsset field holds when it names it.</summary>
internal sealed record AISceneAssetPlan(string Name, string Path, int Value, AISceneTilesPlan Tiles);

// What the host needs to place a scene's tile changes on its Tiled map (#4280), as Portable2D's importer reads the map:
// the tile layer the scene is drawn from, the map row the scene's rows count from, and the global id of each named tile.
internal sealed record AISceneTilesPlan(string Layer, int FirstRow, IReadOnlyDictionary<string, int> Named);

internal sealed record AIFontAssetPlan(string Name, string Path, string Characters, string PrintableCharacters);

internal sealed record AIPromptPlan(string Role, string Kind, string? Text, string? Path);

internal sealed record AIEnumMetadata(
    string WireType,
    int Size,
    IReadOnlyDictionary<string, string> Values);

internal sealed record AIDialogueProtocolCodes(
    int StateClosed,
    int StateWaitingAI,
    int StateShowingPage,
    int StateChoosingOption,
    int StateTyping,
    int RequestNone,
    int RequestTalk,
    int RequestSaid,
    int RequestViewSwap,
    int ViewSwapMenuArg,
    int ViewPage,
    int ViewMenu,
    int ProactiveNone,
    int ProactiveOpened,
    int ProactiveRejectedBusy,
    int ProactiveSuperseded);

internal sealed record AIDialogueManifestPlan(
    SdkPluginTrackedStorage Mailbox,
    int Cols,
    int Rows,
    int MaxOptions,
    int OptionChars,
    string FontName,
    string Characters,
    AIDialogueProtocolCodes Codes);

internal sealed record AIBarkManifestPlan(
    SdkPluginTrackedStorage Mailbox,
    int Cols,
    int MaxChars,
    int HudRow,
    string FontName,
    string Characters);

internal sealed record AIUiManifestPlan(
    AIDialogueManifestPlan? Dialogue,
    AIBarkManifestPlan? Bark);

internal sealed record AIManifestPlan(
    ushort BuildId,
    SdkPluginTrackedStorage Mailbox,
    IReadOnlyList<AIExposedResourcePlan> Resources,
    IReadOnlyList<AIActorPlan> Actors,
    IReadOnlyDictionary<string, string> Events,
    IReadOnlyList<string> NewGameEvents,
    IReadOnlyList<AISceneAssetPlan> Scenes,
    IReadOnlyList<AIFontAssetPlan> Fonts,
    IReadOnlyList<AIPromptPlan> Prompts,
    (int Width, int Height) Viewport,
    AIUiManifestPlan? Ui = null,
    AIPerceptionPlan? Perception = null,
    IReadOnlyList<AIPlacedActorPlan>? Placed = null);

/// <summary>
/// Deterministic schema hashing (<c>buildId</c>) and post-link JSON rendering of the game's manifest, its bundle's <c>game.ai.json</c>.
/// Resolves all RAM addresses, wire scalar types, and enum labels exclusively from
/// <see cref="SdkPluginLinkedOutput.Resolve"/> and target <c>Regions</c>.
/// </summary>
internal static class AIManifestRenderer
{
    // The name under which Portable2D publishes the active scene's tile changes (SdkPluginLinkedOutput.LibraryStorage):
    // its count and its changes, each a column, a row and a tile named by its enum members.
    private const string TileChangesStorage = "Scene.SetTile";

    // The name under which Portable2D publishes the active scene's byte (#4308), whose enum members name the scenes.
    private const string ActiveSceneStorage = "Scene.Activate";

    // The name under which Portable2D publishes the active scene's collectible bits (#4308): one field per collectible of
    // each scene, its scene, column, row, kind and collected tile, constants, its taken byte and the mask of its bit.
    private const string CollectiblesStorage = "Scene.Collect";

    // The name under which Portable2D publishes the scenes' memory (#4307): one field per byte, each the cell's scene,
    // column and row, constants, and its tile, the byte, whose enum members name the tile each value shows.
    private const string MemoryStorage = "Scene.Memory";

    // The names under which a target publishes what a host needs to rebuild its screen from the console's memory
    // (#4459), each a struct the target documents: the camera's place in the scene, and the band of rows its page shows
    // over. Portable2D's ScreenPublication declares them for the targets; this plugin references only the plugin
    // contract, which names no library's concept (ADR 0019 D5), so it spells them as it spells the Scene names.
    private const string ScreenCameraStorage = "Screen.Camera";
    private const string ScreenPageBandStorage = "Screen.PageBand";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ushort ComputeBuildId(
        IReadOnlyList<AIExposedResourcePlan> resources,
        IReadOnlyList<AIActorPlan> actors,
        IReadOnlyDictionary<string, string> events,
        IReadOnlyList<string> newGameEvents,
        IReadOnlyList<AISceneAssetPlan> scenes,
        IReadOnlyList<AIFontAssetPlan> fonts,
        IReadOnlyList<AIPromptPlan> prompts,
        IReadOnlyDictionary<SdkPluginSymbol, AIEnumMetadata> enumsBySymbol,
        AIUiManifestPlan? ui = null,
        AIPerceptionPlan? perception = null,
        IReadOnlyList<AIPlacedActorPlan>? placed = null)
    {
        var signature = new StringBuilder();
        signature.Append(CultureInfo.InvariantCulture, $"schema={AIPlugin.SchemaVersion}|magic={AIPlugin.MailboxMagic}|proto={AIPlugin.ProtocolVersion}|args={AIPlugin.CmdArgsCapacity}|ev={AIPlugin.EventCapacity}x{AIPlugin.EventStride}\n");

        foreach (var resource in resources)
        {
            AppendTrackedPath(signature, "res", resource, enumsBySymbol);
        }

        foreach (var (role, actor) in new[] { ("player", perception?.Player), ("companion", perception?.Companion) })
        {
            if (actor is not null)
            {
                foreach (var leaf in new[] { actor.X, actor.Y, actor.Room })
                {
                    AppendTrackedPath(signature, $"perception.{role}", leaf, enumsBySymbol);
                }

                if (actor.Facing is { } facing)
                {
                    AppendTrackedPath(signature, $"perception.{role}", facing.Storage, enumsBySymbol);
                    signature.Append(CultureInfo.InvariantCulture, $"perception.{role}:size={facing.Width}x{facing.Height}\n");
                }
            }
        }

        foreach (var actor in placed ?? [])
        {
            var steps = string.Join("/", actor.Steps.Select(step => step.Kind switch
            {
                AIPlacedStepKind.Field => step.Name,
                AIPlacedStepKind.Element => "[]",
                _ => string.Create(CultureInfo.InvariantCulture, $"|{step.Case}"),
            }));
            signature.Append(CultureInfo.InvariantCulture, $"placed:{actor.Resource.Name}:{steps}:{actor.Name}:{string.Join('.', actor.X)}:{string.Join('.', actor.Y)}:{string.Join('.', actor.Active)}\n");
        }

        foreach (var enumEntry in enumsBySymbol.OrderBy(entry => entry.Key.QualifiedName, StringComparer.Ordinal))
        {
            signature.Append(CultureInfo.InvariantCulture, $"enumDef:{enumEntry.Key.QualifiedName}:{enumEntry.Value.WireType}\n");
            foreach (var member in enumEntry.Value.Values)
            {
                signature.Append(CultureInfo.InvariantCulture, $"  {member.Key}={member.Value}\n");
            }
        }

        foreach (var actor in actors)
        {
            signature.Append(CultureInfo.InvariantCulture, $"actor:{actor.QualifiedName}:{actor.ContextType}\n");
            foreach (var tool in actor.Tools)
            {
                signature.Append(CultureInfo.InvariantCulture, $"  tool:{tool.ActionId}:{tool.Name}:{tool.ArgsSize}\n");
                foreach (var param in tool.Parameters)
                {
                    signature.Append(CultureInfo.InvariantCulture, $"    param:{param.Name}:{param.TypeName}:{param.WireType}:{param.Offset}:{param.Size}\n");
                    if (param.EnumValues is not null)
                    {
                        foreach (var entry in param.EnumValues)
                        {
                            signature.Append(CultureInfo.InvariantCulture, $"      enum:{entry.Key}={entry.Value}\n");
                        }
                    }
                }
            }
        }

        foreach (var entry in events)
        {
            signature.Append(CultureInfo.InvariantCulture, $"event:{entry.Key}={entry.Value}\n");
        }

        foreach (var id in newGameEvents)
        {
            signature.Append(CultureInfo.InvariantCulture, $"newGame:{id}\n");
        }

        foreach (var scene in scenes)
        {
            signature.Append(CultureInfo.InvariantCulture, $"scene:{scene.Name}:{scene.Path}:{scene.Value}\n");
        }

        foreach (var font in fonts)
        {
            signature.Append(CultureInfo.InvariantCulture, $"font:{font.Name}:{font.Path}:{font.Characters}\n");
        }

        foreach (var prompt in prompts)
        {
            signature.Append(CultureInfo.InvariantCulture, $"prompt:{prompt.Role}:{prompt.Kind}:{prompt.Text ?? prompt.Path}\n");
        }

        if (ui?.Dialogue is { } dialogue)
        {
            signature.Append(CultureInfo.InvariantCulture, $"ui.dialogue:{dialogue.Cols}x{dialogue.Rows}:opt={dialogue.MaxOptions}x{dialogue.OptionChars}:font={dialogue.FontName}:{dialogue.Characters}\n");
        }

        if (ui?.Bark is { } bark)
        {
            signature.Append(CultureInfo.InvariantCulture, $"ui.bark:{bark.Cols}:{bark.MaxChars}:row={bark.HudRow}:font={bark.FontName}:{bark.Characters}\n");
        }

        // FNV-1a 32-bit folded to 16-bit, remapping 0 -> 1 so zero-initialized RAM never matches.
        var bytes = Encoding.UTF8.GetBytes(signature.ToString());
        uint hash = 2166136261u;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 16777619u;
        }

        var folded = (ushort)((hash ^ (hash >> 16)) & 0xFFFFu);
        return folded == 0 ? (ushort)1 : folded;
    }

    private static void AppendTrackedPath(
        StringBuilder signature,
        string kind,
        AIExposedResourcePlan plan,
        IReadOnlyDictionary<SdkPluginSymbol, AIEnumMetadata> enumsBySymbol)
    {
        signature.Append(CultureInfo.InvariantCulture, $"{kind}:{plan.Name}:{plan.Path.Root.QualifiedName}");
        foreach (var field in plan.Path.Fields)
        {
            signature.Append('.');
            signature.Append(field.Name);
        }

        signature.Append('=');
        var (type, isArray, arrayLength) = PathType(plan.Path);
        AppendTypeShape(signature, type, isArray, arrayLength, enumsBySymbol, new HashSet<string>(StringComparer.Ordinal));
        signature.Append('\n');
    }

    /// <summary>The type a field path ends at, with the type arguments of the generic types along it substituted.</summary>
    internal static (SdkPluginTypeReference? Type, bool IsArray, int? ArrayLength) PathType(SdkPluginFieldPath path)
    {
        var currentType = path.Root.Type;
        var isArray = path.Root.IsArray;
        var arrayLength = path.Root.ArrayLength;

        foreach (var field in path.Fields)
        {
            if (currentType is not null)
            {
                var subst = BuildSubstitution(currentType);
                currentType = field.Type is { } declaredFieldType ? SubstituteType(declaredFieldType, subst) : null;
            }
            else
            {
                currentType = field.Type;
            }

            isArray = field.IsArray;
            arrayLength = field.ArrayLength;
        }

        return (currentType, isArray, arrayLength);
    }

    private static void AppendTypeShape(
        StringBuilder signature,
        SdkPluginTypeReference? type,
        bool isArray,
        int? arrayLength,
        IReadOnlyDictionary<SdkPluginSymbol, AIEnumMetadata> enumsBySymbol,
        HashSet<string> active)
    {
        if (isArray)
        {
            signature.Append(CultureInfo.InvariantCulture, $"arr[{(arrayLength.HasValue ? arrayLength.Value.ToString(CultureInfo.InvariantCulture) : "*")}]:");
        }

        if (type is null)
        {
            signature.Append('?');
            return;
        }

        var symbol = type.Symbol;
        signature.Append(symbol?.QualifiedName ?? type.Name);
        if (type.Arguments.Count > 0)
        {
            signature.Append('<');
            for (var index = 0; index < type.Arguments.Count; index++)
            {
                if (index > 0)
                {
                    signature.Append(',');
                }

                AppendTypeShape(signature, type.Arguments[index], isArray: false, arrayLength: null, enumsBySymbol, active);
            }

            signature.Append('>');
        }

        if (symbol is null)
        {
            return;
        }

        var key = type.GlobalName;
        if (!active.Add(key))
        {
            return;
        }

        try
        {
            switch (symbol.TypeKind)
            {
                case SdkPluginTypeKind.Enum:
                    if (enumsBySymbol.TryGetValue(symbol, out var enumMeta))
                    {
                        signature.Append(CultureInfo.InvariantCulture, $"=enum({enumMeta.WireType}{{");
                        foreach (var member in enumMeta.Values)
                        {
                            signature.Append(CultureInfo.InvariantCulture, $"{member.Key}={member.Value};");
                        }

                        signature.Append("})");
                    }

                    break;

                case SdkPluginTypeKind.Struct:
                case SdkPluginTypeKind.Class:
                    signature.Append('{');
                    foreach (var (member, fieldType) in FieldsOf(type))
                    {
                        signature.Append(member.Name);
                        signature.Append(':');
                        AppendTypeShape(signature, fieldType, member.IsArray, member.ArrayLength, enumsBySymbol, active);
                        signature.Append(';');
                    }

                    signature.Append('}');
                    break;

                case SdkPluginTypeKind.Union:
                    signature.Append("union(");
                    var cases = CasesOf(type);
                    for (var index = 0; index < cases.Count; index++)
                    {
                        if (index > 0)
                        {
                            signature.Append('|');
                        }

                        AppendTypeShape(signature, cases[index], isArray: false, arrayLength: null, enumsBySymbol, active);
                    }

                    signature.Append(')');
                    break;
            }
        }
        finally
        {
            active.Remove(key);
        }
    }

    /// <summary>
    /// What an instance of a class or struct holds: its instance fields, each with its type as this instance of the
    /// type gives it, its generic arguments substituted. Every walk of an exposed type takes its fields from here.
    /// </summary>
    internal static IReadOnlyList<(SdkPluginSymbol Field, SdkPluginTypeReference? Type)> FieldsOf(SdkPluginTypeReference type)
    {
        var subst = BuildSubstitution(type);
        return [.. type.Symbol!.Members
            .Where(member => member is { Kind: SdkPluginSymbolKind.Field, IsStatic: false })
            .Select(member => (member, member.Type is { } declared ? SubstituteType(declared, subst) : null))];
    }

    /// <summary>The cases of a union, in declaration order, as this instance of the union gives them.</summary>
    internal static IReadOnlyList<SdkPluginTypeReference> CasesOf(SdkPluginTypeReference type)
    {
        var subst = BuildSubstitution(type);
        return [.. type.Symbol!.CaseTypes.Select(caseType => SubstituteType(caseType, subst))];
    }

    private static IReadOnlyDictionary<SdkPluginSymbol, SdkPluginTypeReference> BuildSubstitution(SdkPluginTypeReference type)
    {
        if (type.Symbol is not { TypeParameters.Count: > 0 } symbol || type.Arguments.Count == 0)
        {
            return new Dictionary<SdkPluginSymbol, SdkPluginTypeReference>();
        }

        var count = Math.Min(symbol.TypeParameters.Count, type.Arguments.Count);
        var map = new Dictionary<SdkPluginSymbol, SdkPluginTypeReference>(count);
        for (var index = 0; index < count; index++)
        {
            map[symbol.TypeParameters[index]] = type.Arguments[index];
        }

        return map;
    }

    private static SdkPluginTypeReference SubstituteType(
        SdkPluginTypeReference type,
        IReadOnlyDictionary<SdkPluginSymbol, SdkPluginTypeReference> subst)
    {
        if (subst.Count == 0)
        {
            return type;
        }

        if (type.Symbol is { Kind: SdkPluginSymbolKind.TypeParameter } parameter && subst.TryGetValue(parameter, out var replacement))
        {
            return replacement;
        }

        if (type.Arguments.Count == 0)
        {
            return type;
        }

        return type with
        {
            Arguments = [.. type.Arguments.Select(argument => SubstituteType(argument, subst))],
        };
    }

    public static string Render(AIManifestPlan plan, SdkPluginLinkedOutput linked)
    {
        var mailbox = linked.Resolve(plan.Mailbox);
        if (mailbox.Address is not { } mailboxAddress || mailbox.Region is null)
        {
            throw new SdkPluginContractException("RetroSharp.AI mailbox struct must resolve to contiguous RAM inside a single target memory region.");
        }

        ushort RequireFieldAddress(string fieldName) =>
            mailbox.Field(fieldName)?.Address
            ?? throw new SdkPluginContractException($"RetroSharp.AI mailbox field '{fieldName}' did not resolve to a linked RAM address.");

        // The world state the SDK keeps: the change list (#4280) and the scenes' memory (#4307).
        var keepsWorld = new[] { TileChangesStorage, MemoryStorage, CollectiblesStorage }.Any(linked.LibraryStorage.ContainsKey);
        var document = new ManifestDocument(
            SchemaVersion: AIPlugin.SchemaVersion,
            Target: linked.TargetId,
            RomFileName: linked.RomFileName,
            Viewport: new ViewportDocument(plan.Viewport.Width, plan.Viewport.Height),
            Endianness: "little",
            AddressSpace: new AddressSpaceDocument(
                WidthBits: 16,
                Regions: linked.Regions.Select(region => new MemoryRegionDocument(
                    Name: region.Name,
                    BusStart: region.BusStart,
                    BusStartHex: $"0x{region.BusStart:X4}",
                    Size: region.Size)).ToArray()),
            Protocol: new ProtocolDocument(
                Magic: AIPlugin.MailboxMagic,
                ProtocolVersion: AIPlugin.ProtocolVersion,
                BuildId: plan.BuildId,
                MailboxAddress: mailboxAddress,
                MailboxSize: mailbox.Size,
                Region: mailbox.Region.Name,
                HeartbeatTimeoutFrames: AIPlugin.HeartbeatTimeoutFrames,
                CmdResultCodes: new CmdResultCodesDocument(None: 0, Applied: 1, RejectedBusy: 2, RejectedInvalid: 3),
                Fields: new ProtocolFieldsDocument(
                    Magic: RequireFieldAddress("magic"),
                    ProtocolVersion: RequireFieldAddress("protocolVersion"),
                    BuildId: RequireFieldAddress("buildId"),
                    Tick: RequireFieldAddress("tick"),
                    Connected: RequireFieldAddress("connected"),
                    Busy: RequireFieldAddress("busy"),
                    AppliedCmdSeq: RequireFieldAddress("appliedCmdSeq"),
                    CmdResult: RequireFieldAddress("cmdResult"),
                    HostHeartbeat: RequireFieldAddress("hostHeartbeat"),
                    CmdSeq: RequireFieldAddress("cmdSeq"),
                    CmdActionId: RequireFieldAddress("cmdActionId"),
                    CmdArgsBase: RequireFieldAddress("cmdArgs"),
                    CmdArgsCapacity: AIPlugin.CmdArgsCapacity,
                    EventHead: RequireFieldAddress("eventHead"),
                    EventCapacity: AIPlugin.EventCapacity,
                    EventStride: AIPlugin.EventStride,
                    EventBuffer: RequireFieldAddress("eventBuffer"),
                    HostGame: RequireFieldAddress("hostGame"),
                    HostGameEvent: RequireFieldAddress("hostGameEvent"))),
            Resources: plan.Resources.Select(resource => new ResourceDocument(
                Name: resource.Name,
                ReadOnly: true,
                Storage: ProjectStorage(linked.Resolve(resource.Tracked)))).ToArray(),
            Actors: plan.Actors.Select(actor => new ActorDocument(
                Name: actor.Name,
                QualifiedName: actor.QualifiedName,
                ContextType: actor.ContextType,
                Tools: actor.Tools.Select(tool => new ToolDocument(
                    ActionId: tool.ActionId,
                    Name: tool.Name,
                    ArgsSize: tool.ArgsSize,
                    Parameters: tool.Parameters.Select(param => new ToolParameterDocument(
                        Name: param.Name,
                        Type: param.TypeName,
                        WireType: param.WireType,
                        Offset: param.Offset,
                        Size: param.Size,
                        EnumValues: param.EnumValues)).ToArray())).ToArray())).ToArray(),
            Events: plan.Events,
            NewGameEvents: plan.NewGameEvents,
            Assets: new AssetsDocument(
                // A scene's tiles name the layer it is drawn from, which a host draws it from (#4464), and place the cells of
                // the change list, the memory and the collectibles on its map.
                Scenes: plan.Scenes.Select(scene => new SceneAssetDocument(
                    scene.Name,
                    scene.Path,
                    scene.Value,
                    new SceneTilesDocument(scene.Tiles.Layer, scene.Tiles.FirstRow, new SortedDictionary<string, int>(scene.Tiles.Named.ToDictionary(), StringComparer.Ordinal)))).ToArray(),
                Fonts: plan.Fonts.Select(font => new FontAssetDocument(font.Name, font.Path, font.Characters)).ToArray()),
            Prompts: plan.Prompts.Select(prompt => new PromptDocument(prompt.Role, prompt.Kind, prompt.Text, prompt.Path)).ToArray(),
            Ui: RenderUi(plan.Ui, linked),
            Perception: plan.Perception is { } perception
                ? new PerceptionDocument(RenderPerceivedActor(perception.Player, linked), perception.Companion is { } companion ? RenderPerceivedActor(companion, linked) : null)
                : null,
            World: keepsWorld
                ? new WorldDocument(
                    linked.LibraryStorage.TryGetValue(TileChangesStorage, out var changes) ? ProjectStorage(changes) : null,
                    linked.LibraryStorage.TryGetValue(MemoryStorage, out var memory) ? ProjectStorage(memory) : null,
                    linked.LibraryStorage.TryGetValue(CollectiblesStorage, out var collectibles) ? ProjectStorage(collectibles) : null,
                    linked.LibraryStorage.TryGetValue(ActiveSceneStorage, out var active) ? ProjectStorage(active) : null)
                : null,
            Screen: linked.LibraryStorage.TryGetValue(ScreenCameraStorage, out var camera)
                ? new ScreenDocument(
                    ProjectStorage(camera),
                    linked.LibraryStorage.TryGetValue(ScreenPageBandStorage, out var pageBand) ? ProjectStorage(pageBand) : null)
                : null,
            Placed: plan.Placed is { Count: > 0 } placed ? [.. placed.Select(actor => RenderPlaced(actor, linked))] : null);

        return JsonSerializer.Serialize(document, JsonOptions) + "\n";
    }

    private static UiDocument? RenderUi(AIUiManifestPlan? ui, SdkPluginLinkedOutput linked)
    {
        if (ui is null)
        {
            return null;
        }

        return new UiDocument(
            Dialogue: ui.Dialogue is null ? null : RenderDialogueUi(ui.Dialogue, linked),
            Bark: ui.Bark is null ? null : RenderBarkUi(ui.Bark, linked));
    }

    private static DialogueUiDocument RenderDialogueUi(AIDialogueManifestPlan plan, SdkPluginLinkedOutput linked)
    {
        var mailbox = linked.Resolve(plan.Mailbox);
        if (mailbox.Region is null)
        {
            throw new SdkPluginContractException("RetroSharp.AI dialogue mailbox struct must resolve inside a single target memory region.");
        }

        ushort RequireFieldAddress(string fieldName) =>
            mailbox.Field(fieldName)?.Address
            ?? throw new SdkPluginContractException($"RetroSharp.AI dialogue mailbox field '{fieldName}' did not resolve to a linked RAM address.");

        ushort RequireRowAddress(string rowFieldName)
        {
            var rowChars = mailbox.Field(rowFieldName)
                ?? throw new SdkPluginContractException($"RetroSharp.AI dialogue row '{rowFieldName}' did not resolve.");
            if (rowChars.Address is not { } addr || rowChars.Length != plan.Cols || rowChars.Stride != 1)
            {
                throw new SdkPluginContractException($"RetroSharp.AI dialogue row '{rowFieldName}' resolved with unexpected layout.");
            }

            return addr;
        }

        return new DialogueUiDocument(
            MailboxAddress: mailbox.Address,
            MailboxSize: mailbox.Size,
            Region: mailbox.Region.Name,
            Cols: plan.Cols,
            Rows: plan.Rows,
            MaxOptions: plan.MaxOptions,
            OptionChars: plan.OptionChars,
            Font: plan.FontName,
            Characters: plan.Characters,
            States: new DialogueStatesDocument(
                Closed: plan.Codes.StateClosed,
                WaitingAI: plan.Codes.StateWaitingAI,
                ShowingPage: plan.Codes.StateShowingPage,
                ChoosingOption: plan.Codes.StateChoosingOption,
                Typing: plan.Codes.StateTyping),
            RequestKinds: new DialogueRequestKindsDocument(
                None: plan.Codes.RequestNone,
                Talk: plan.Codes.RequestTalk,
                Said: plan.Codes.RequestSaid,
                ViewSwap: plan.Codes.RequestViewSwap,
                ViewSwapMenuArg: plan.Codes.ViewSwapMenuArg),
            ViewKinds: new DialogueViewKindsDocument(
                Page: plan.Codes.ViewPage,
                Menu: plan.Codes.ViewMenu),
            ProactiveResultCodes: new ProactiveResultCodesDocument(
                None: plan.Codes.ProactiveNone,
                Opened: plan.Codes.ProactiveOpened,
                RejectedBusy: plan.Codes.ProactiveRejectedBusy,
                Superseded: plan.Codes.ProactiveSuperseded),
            Fields: new DialogueFieldsDocument(
                State: RequireFieldAddress("state"),
                ReqSeq: RequireFieldAddress("reqSeq"),
                ReqKind: RequireFieldAddress("reqKind"),
                ReqArg: RequireFieldAddress("reqArg"),
                AckRespSeq: RequireFieldAddress("ackRespSeq"),
                AckProactiveSeq: RequireFieldAddress("ackProactiveSeq"),
                ProactiveResult: RequireFieldAddress("proactiveResult"),
                RespSeq: RequireFieldAddress("respSeq"),
                ProactiveSeq: RequireFieldAddress("proactiveSeq"),
                ViewKind: RequireFieldAddress("viewKind"),
                PageIndex: RequireFieldAddress("pageIndex"),
                PageCount: RequireFieldAddress("pageCount"),
                OptionCount: RequireFieldAddress("optionCount"),
                SaidOption: RequireFieldAddress("saidOption"),
                Rows: [.. Enumerable.Range(0, plan.Rows).Select(row => RequireRowAddress($"row{row}"))],
                Said: [RequireRowAddress("said0"), RequireRowAddress("said1")]));
    }

    private static BarkUiDocument RenderBarkUi(AIBarkManifestPlan plan, SdkPluginLinkedOutput linked)
    {
        var mailbox = linked.Resolve(plan.Mailbox);
        if (mailbox.Region is null)
        {
            throw new SdkPluginContractException("RetroSharp.AI bark mailbox struct must resolve inside a single target memory region.");
        }

        ushort RequireFieldAddress(string fieldName) =>
            mailbox.Field(fieldName)?.Address
            ?? throw new SdkPluginContractException($"RetroSharp.AI bark mailbox field '{fieldName}' did not resolve to a linked RAM address.");

        var barkChars = mailbox.Field("barkText")
            ?? throw new SdkPluginContractException("RetroSharp.AI bark buffer 'barkText' did not resolve.");
        if (barkChars.Address is not { } barkTextAddress || barkChars.Length != plan.MaxChars || barkChars.Stride != 1)
        {
            throw new SdkPluginContractException("RetroSharp.AI bark buffer 'barkText' resolved with unexpected layout.");
        }

        return new BarkUiDocument(
            MailboxAddress: mailbox.Address,
            MailboxSize: mailbox.Size,
            Region: mailbox.Region.Name,
            Cols: plan.Cols,
            MaxChars: plan.MaxChars,
            HudRow: plan.HudRow,
            Font: plan.FontName,
            Characters: plan.Characters,
            Fields: new BarkFieldsDocument(
                AppliedBarkSeq: RequireFieldAddress("appliedBarkSeq"),
                BarkFrames: RequireFieldAddress("barkFrames"),
                BarkSeq: RequireFieldAddress("barkSeq"),
                BarkDuration: RequireFieldAddress("barkDuration"),
                BarkText: barkTextAddress));
    }

    private static IReadOnlyDictionary<string, string>? EnumValues(SdkPluginLinkedStorage node) =>
        node.EnumMembers.Count == 0
            ? null
            : node.EnumMembers.ToDictionary(member => member.Value.ToString(CultureInfo.InvariantCulture), member => member.Name, StringComparer.Ordinal);

    private static StorageDocument ProjectStorage(SdkPluginLinkedStorage node) => node.Kind switch
    {
        SdkPluginLinkedStorageKind.Scalar => new StorageDocument(
            Kind: "scalar",
            Type: node.TypeName,
            WireType: node.WireType ?? throw new SdkPluginContractException($"Linked scalar storage '{node.TypeName}' did not carry a wire scalar type."),
            Region: node.Region?.Name,
            Address: node.Address,
            Size: node.Size,
            Length: node.Length,
            Stride: node.Stride,
            EnumValues: EnumValues(node)),

        SdkPluginLinkedStorageKind.Constant => new StorageDocument(
            Kind: "constant",
            Type: node.TypeName,
            Value: node.Value,
            EnumValues: EnumValues(node)),

        SdkPluginLinkedStorageKind.Array => new StorageDocument(
            Kind: "array",
            Type: node.TypeName,
            Region: node.Region?.Name,
            Address: node.Address,
            Size: node.Size,
            Length: node.Length,
            Stride: node.Stride,
            Element: node.Element is null ? null : ProjectStorage(node.Element)),

        SdkPluginLinkedStorageKind.Struct => new StorageDocument(
            Kind: "struct",
            Type: node.TypeName,
            Region: node.Region?.Name,
            Address: node.Address,
            Size: node.Size,
            Length: node.Length,
            Stride: node.Stride,
            Fields: node.Fields.Select(field => new StorageFieldDocument(
                Name: field.Name,
                Storage: ProjectStorage(field.Storage))).ToArray()),

        SdkPluginLinkedStorageKind.Union => new StorageDocument(
            Kind: "union",
            Type: node.TypeName,
            Region: node.Region?.Name,
            Address: node.Address,
            Size: node.Size,
            Length: node.Length,
            Stride: node.Stride,
            Tag: node.Tag is null ? null : ProjectStorage(node.Tag),
            Cases: node.Cases.Select(entry => new StorageUnionCaseDocument(
                Tag: entry.Tag,
                Type: entry.TypeName,
                Storage: ProjectStorage(entry.Storage))).ToArray()),

        _ => throw new SdkPluginContractException($"Unsupported linked storage kind '{node.Kind}'."),
    };

    private static PerceivedActorDocument RenderPerceivedActor(AIPerceivedActorPlan actor, SdkPluginLinkedOutput linked) =>
        new(
            X: ProjectStorage(linked.Resolve(actor.X.Tracked)),
            Y: ProjectStorage(linked.Resolve(actor.Y.Tracked)),
            Room: ProjectStorage(linked.Resolve(actor.Room.Tracked)),
            Facing: actor.Facing is { } facing
                ? new PerceivedFacingDocument(ProjectStorage(linked.Resolve(facing.Storage.Tracked)), facing.Width, facing.Height)
                : null);

    // A placed actor's leaves, reached through the resource's linked storage by the steps and the field paths the analysis
    // took from the program's types: the linked storage has the same fields, elements and cases, in the same order.
    private static PlacedDocument RenderPlaced(AIPlacedActorPlan actor, SdkPluginLinkedOutput linked)
    {
        SdkPluginContractException Lost(string what) =>
            new($"RetroSharp.AI: the linked storage of resource '{actor.Resource.Name}' has no {what} on the way to its {actor.Name}.");

        var node = linked.Resolve(actor.Resource.Tracked);
        var when = new List<PlacedCaseDocument>();
        foreach (var step in actor.Steps)
        {
            switch (step.Kind)
            {
                case AIPlacedStepKind.Field:
                    node = node.Field(step.Name) ?? throw Lost($"field '{step.Name}'");
                    break;

                case AIPlacedStepKind.Element:
                    node = node.Element ?? throw Lost("element");
                    break;

                default:
                    if (node.Tag is not { } tag || step.Case >= node.Cases.Count)
                    {
                        throw Lost($"case {step.Case} ({step.Name})");
                    }

                    when.Add(new PlacedCaseDocument(ProjectStorage(tag), node.Cases[step.Case].Tag));
                    node = node.Cases[step.Case].Storage;
                    break;
            }
        }

        StorageDocument Leaf(IReadOnlyList<string> path)
        {
            var leaf = node;
            foreach (var field in path)
            {
                leaf = leaf.Field(field) ?? throw Lost($"field '{string.Join('.', path)}'");
            }

            return leaf.Kind == SdkPluginLinkedStorageKind.Scalar ? ProjectStorage(leaf) : throw Lost($"scalar '{string.Join('.', path)}'");
        }

        return new PlacedDocument(actor.Resource.Name, actor.Name, Leaf(actor.X), Leaf(actor.Y), Leaf(actor.Active), when.Count == 0 ? null : when);
    }

    // An actor the host can place (#4463): the resource that holds it, its type's name, the scalars its X(), Y() and
    // IsActive() return, each element 0's inside an array with its length and stride, and the union cases it lies in,
    // each the union's tag and the value it has for that case.
    private sealed record PlacedDocument(
        [property: JsonPropertyName("resource")] string Resource,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("x")] StorageDocument X,
        [property: JsonPropertyName("y")] StorageDocument Y,
        [property: JsonPropertyName("active")] StorageDocument Active,
        [property: JsonPropertyName("when")] IReadOnlyList<PlacedCaseDocument>? When);

    private sealed record PlacedCaseDocument(
        [property: JsonPropertyName("tag")] StorageDocument Tag,
        [property: JsonPropertyName("value")] int Value);

    private sealed record PerceivedFacingDocument(
        [property: JsonPropertyName("storage")] StorageDocument Storage,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height);

    private sealed record PerceptionDocument(
        [property: JsonPropertyName("player")] PerceivedActorDocument Player,
        [property: JsonPropertyName("companion")] PerceivedActorDocument? Companion = null);

    private sealed record PerceivedActorDocument(
        [property: JsonPropertyName("x")] StorageDocument X,
        [property: JsonPropertyName("y")] StorageDocument Y,
        [property: JsonPropertyName("room")] StorageDocument Room,
        [property: JsonPropertyName("facing")] PerceivedFacingDocument? Facing = null);

    private sealed record ManifestDocument(
        [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
        [property: JsonPropertyName("target")] string Target,
        [property: JsonPropertyName("romFileName")] string RomFileName,
        [property: JsonPropertyName("viewport")] ViewportDocument Viewport,
        [property: JsonPropertyName("endianness")] string Endianness,
        [property: JsonPropertyName("addressSpace")] AddressSpaceDocument AddressSpace,
        [property: JsonPropertyName("protocol")] ProtocolDocument Protocol,
        [property: JsonPropertyName("resources")] IReadOnlyList<ResourceDocument> Resources,
        [property: JsonPropertyName("actors")] IReadOnlyList<ActorDocument> Actors,
        [property: JsonPropertyName("events")] IReadOnlyDictionary<string, string> Events,
        [property: JsonPropertyName("newGameEvents")] IReadOnlyList<string> NewGameEvents,
        [property: JsonPropertyName("assets")] AssetsDocument Assets,
        [property: JsonPropertyName("prompts")] IReadOnlyList<PromptDocument> Prompts,
        [property: JsonPropertyName("ui")] UiDocument? Ui = null,
        [property: JsonPropertyName("perception")] PerceptionDocument? Perception = null,
        [property: JsonPropertyName("world")] WorldDocument? World = null,
        [property: JsonPropertyName("screen")] ScreenDocument? Screen = null,
        [property: JsonPropertyName("placed")] IReadOnlyList<PlacedDocument>? Placed = null);

    // The size in pixels of the target's screen, its Viewport's before a HUD takes rows of it, which a host's view of the
    // player's screen drawn from a map takes (#4464).
    private sealed record ViewportDocument(
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height);

    // What the target publishes for a host that rebuilds the screen from the console's memory (#4459): the camera, and
    // the page's band in a program that shows one.
    private sealed record ScreenDocument(
        [property: JsonPropertyName("camera")] StorageDocument Camera,
        [property: JsonPropertyName("pageBand")] StorageDocument? PageBand);

    // The world state the SDK keeps: the change list Portable2D publishes for a program that calls Scene.SetTile (#4280),
    // the scenes' memory it publishes for a program whose scenes remember cells (#4307), the collectible bits it publishes
    // for a program that collects (#4308), and the active scene's byte of a program that activates scenes (#4308).
    private sealed record WorldDocument(
        [property: JsonPropertyName("tileChanges")] StorageDocument? TileChanges,
        [property: JsonPropertyName("memory")] StorageDocument? Memory,
        [property: JsonPropertyName("collectibles")] StorageDocument? Collectibles,
        [property: JsonPropertyName("activeScene")] StorageDocument? ActiveScene);

    private sealed record UiDocument(
        [property: JsonPropertyName("dialogue")] DialogueUiDocument? Dialogue = null,
        [property: JsonPropertyName("bark")] BarkUiDocument? Bark = null);

    private sealed record DialogueUiDocument(
        [property: JsonPropertyName("mailboxAddress")] ushort? MailboxAddress,
        [property: JsonPropertyName("mailboxSize")] int MailboxSize,
        [property: JsonPropertyName("region")] string Region,
        [property: JsonPropertyName("cols")] int Cols,
        [property: JsonPropertyName("rows")] int Rows,
        [property: JsonPropertyName("maxOptions")] int MaxOptions,
        [property: JsonPropertyName("optionChars")] int OptionChars,
        [property: JsonPropertyName("font")] string Font,
        [property: JsonPropertyName("characters")] string Characters,
        [property: JsonPropertyName("states")] DialogueStatesDocument States,
        [property: JsonPropertyName("requestKinds")] DialogueRequestKindsDocument RequestKinds,
        [property: JsonPropertyName("viewKinds")] DialogueViewKindsDocument ViewKinds,
        [property: JsonPropertyName("proactiveResultCodes")] ProactiveResultCodesDocument ProactiveResultCodes,
        [property: JsonPropertyName("fields")] DialogueFieldsDocument Fields);

    private sealed record DialogueStatesDocument(
        [property: JsonPropertyName("closed")] int Closed,
        [property: JsonPropertyName("waitingAI")] int WaitingAI,
        [property: JsonPropertyName("showingPage")] int ShowingPage,
        [property: JsonPropertyName("choosingOption")] int ChoosingOption,
        [property: JsonPropertyName("typing")] int Typing);

    private sealed record DialogueRequestKindsDocument(
        [property: JsonPropertyName("none")] int None,
        [property: JsonPropertyName("talk")] int Talk,
        [property: JsonPropertyName("said")] int Said,
        [property: JsonPropertyName("viewSwap")] int ViewSwap,
        [property: JsonPropertyName("viewSwapMenuArg")] int ViewSwapMenuArg);

    private sealed record DialogueViewKindsDocument(
        [property: JsonPropertyName("page")] int Page,
        [property: JsonPropertyName("menu")] int Menu);

    private sealed record ProactiveResultCodesDocument(
        [property: JsonPropertyName("none")] int None,
        [property: JsonPropertyName("opened")] int Opened,
        [property: JsonPropertyName("rejectedBusy")] int RejectedBusy,
        [property: JsonPropertyName("superseded")] int Superseded);

    private sealed record DialogueFieldsDocument(
        [property: JsonPropertyName("state")] ushort State,
        [property: JsonPropertyName("reqSeq")] ushort ReqSeq,
        [property: JsonPropertyName("reqKind")] ushort ReqKind,
        [property: JsonPropertyName("reqArg")] ushort ReqArg,
        [property: JsonPropertyName("ackRespSeq")] ushort AckRespSeq,
        [property: JsonPropertyName("ackProactiveSeq")] ushort AckProactiveSeq,
        [property: JsonPropertyName("proactiveResult")] ushort ProactiveResult,
        [property: JsonPropertyName("respSeq")] ushort RespSeq,
        [property: JsonPropertyName("proactiveSeq")] ushort ProactiveSeq,
        [property: JsonPropertyName("viewKind")] ushort ViewKind,
        [property: JsonPropertyName("pageIndex")] ushort PageIndex,
        [property: JsonPropertyName("pageCount")] ushort PageCount,
        [property: JsonPropertyName("optionCount")] ushort OptionCount,
        [property: JsonPropertyName("saidOption")] ushort SaidOption,
        [property: JsonPropertyName("rows")] IReadOnlyList<ushort> Rows,
        [property: JsonPropertyName("said")] IReadOnlyList<ushort> Said);

    private sealed record BarkUiDocument(
        [property: JsonPropertyName("mailboxAddress")] ushort? MailboxAddress,
        [property: JsonPropertyName("mailboxSize")] int MailboxSize,
        [property: JsonPropertyName("region")] string Region,
        [property: JsonPropertyName("cols")] int Cols,
        [property: JsonPropertyName("maxChars")] int MaxChars,
        [property: JsonPropertyName("hudRow")] int HudRow,
        [property: JsonPropertyName("font")] string Font,
        [property: JsonPropertyName("characters")] string Characters,
        [property: JsonPropertyName("fields")] BarkFieldsDocument Fields);

    private sealed record BarkFieldsDocument(
        [property: JsonPropertyName("appliedBarkSeq")] ushort AppliedBarkSeq,
        [property: JsonPropertyName("barkFrames")] ushort BarkFrames,
        [property: JsonPropertyName("barkSeq")] ushort BarkSeq,
        [property: JsonPropertyName("barkDuration")] ushort BarkDuration,
        [property: JsonPropertyName("barkText")] ushort BarkText);

    private sealed record AddressSpaceDocument(
        [property: JsonPropertyName("widthBits")] int WidthBits,
        [property: JsonPropertyName("regions")] IReadOnlyList<MemoryRegionDocument> Regions);

    private sealed record MemoryRegionDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("busStart")] ushort BusStart,
        [property: JsonPropertyName("busStartHex")] string BusStartHex,
        [property: JsonPropertyName("size")] int Size);

    private sealed record ProtocolDocument(
        [property: JsonPropertyName("magic")] byte Magic,
        [property: JsonPropertyName("protocolVersion")] byte ProtocolVersion,
        [property: JsonPropertyName("buildId")] ushort BuildId,
        [property: JsonPropertyName("mailboxAddress")] ushort MailboxAddress,
        [property: JsonPropertyName("mailboxSize")] int MailboxSize,
        [property: JsonPropertyName("region")] string Region,
        [property: JsonPropertyName("heartbeatTimeoutFrames")] int HeartbeatTimeoutFrames,
        [property: JsonPropertyName("cmdResultCodes")] CmdResultCodesDocument CmdResultCodes,
        [property: JsonPropertyName("fields")] ProtocolFieldsDocument Fields);

    private sealed record CmdResultCodesDocument(
        [property: JsonPropertyName("none")] int None,
        [property: JsonPropertyName("applied")] int Applied,
        [property: JsonPropertyName("rejectedBusy")] int RejectedBusy,
        [property: JsonPropertyName("rejectedInvalid")] int RejectedInvalid);

    private sealed record ProtocolFieldsDocument(
        [property: JsonPropertyName("magic")] ushort Magic,
        [property: JsonPropertyName("protocolVersion")] ushort ProtocolVersion,
        [property: JsonPropertyName("buildId")] ushort BuildId,
        [property: JsonPropertyName("tick")] ushort Tick,
        [property: JsonPropertyName("connected")] ushort Connected,
        [property: JsonPropertyName("busy")] ushort Busy,
        [property: JsonPropertyName("appliedCmdSeq")] ushort AppliedCmdSeq,
        [property: JsonPropertyName("cmdResult")] ushort CmdResult,
        [property: JsonPropertyName("hostHeartbeat")] ushort HostHeartbeat,
        [property: JsonPropertyName("cmdSeq")] ushort CmdSeq,
        [property: JsonPropertyName("cmdActionId")] ushort CmdActionId,
        [property: JsonPropertyName("cmdArgsBase")] ushort CmdArgsBase,
        [property: JsonPropertyName("cmdArgsCapacity")] int CmdArgsCapacity,
        [property: JsonPropertyName("eventHead")] ushort EventHead,
        [property: JsonPropertyName("eventCapacity")] int EventCapacity,
        [property: JsonPropertyName("eventStride")] int EventStride,
        [property: JsonPropertyName("eventBuffer")] ushort EventBuffer,
        [property: JsonPropertyName("hostGame")] ushort HostGame,
        [property: JsonPropertyName("hostGameEvent")] ushort HostGameEvent);

    private sealed record ResourceDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("readOnly")] bool ReadOnly,
        [property: JsonPropertyName("storage")] StorageDocument Storage);

    private sealed record StorageFieldDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("storage")] StorageDocument Storage);

    private sealed record StorageUnionCaseDocument(
        [property: JsonPropertyName("tag")] int Tag,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("storage")] StorageDocument Storage);

    private sealed record StorageDocument(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("wireType")] string? WireType = null,
        [property: JsonPropertyName("region")] string? Region = null,
        [property: JsonPropertyName("address")] ushort? Address = null,
        [property: JsonPropertyName("size")] int Size = 0,
        [property: JsonPropertyName("length")] int? Length = null,
        [property: JsonPropertyName("stride")] int? Stride = null,
        [property: JsonPropertyName("enumValues")] IReadOnlyDictionary<string, string>? EnumValues = null,
        [property: JsonPropertyName("element")] StorageDocument? Element = null,
        [property: JsonPropertyName("fields")] IReadOnlyList<StorageFieldDocument>? Fields = null,
        [property: JsonPropertyName("tag")] StorageDocument? Tag = null,
        [property: JsonPropertyName("cases")] IReadOnlyList<StorageUnionCaseDocument>? Cases = null,
        [property: JsonPropertyName("value")] int? Value = null);

    private sealed record ActorDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("qualifiedName")] string QualifiedName,
        [property: JsonPropertyName("contextType")] string ContextType,
        [property: JsonPropertyName("tools")] IReadOnlyList<ToolDocument> Tools);

    private sealed record ToolDocument(
        [property: JsonPropertyName("actionId")] byte ActionId,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("argsSize")] int ArgsSize,
        [property: JsonPropertyName("parameters")] IReadOnlyList<ToolParameterDocument> Parameters);

    private sealed record ToolParameterDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("wireType")] string WireType,
        [property: JsonPropertyName("offset")] int Offset,
        [property: JsonPropertyName("size")] int Size,
        [property: JsonPropertyName("enumValues")] IReadOnlyDictionary<string, string>? EnumValues = null);

    private sealed record AssetsDocument(
        [property: JsonPropertyName("scenes")] IReadOnlyList<SceneAssetDocument> Scenes,
        [property: JsonPropertyName("fonts")] IReadOnlyList<FontAssetDocument> Fonts);

    private sealed record SceneAssetDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("value")] int Value,
        [property: JsonPropertyName("tiles")] SceneTilesDocument? Tiles);

    private sealed record SceneTilesDocument(
        [property: JsonPropertyName("layer")] string Layer,
        [property: JsonPropertyName("firstRow")] int FirstRow,
        [property: JsonPropertyName("named")] IReadOnlyDictionary<string, int> Named);

    private sealed record FontAssetDocument(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("characters")] string Characters);

    private sealed record PromptDocument(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("text")] string? Text = null,
        [property: JsonPropertyName("path")] string? Path = null);
}
