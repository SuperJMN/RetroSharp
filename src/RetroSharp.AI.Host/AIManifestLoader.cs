namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Text.Json;

/// <summary>Parses and validates game manifests, a bundle's <c>game.ai.json</c>.</summary>
public static class AIManifestLoader
{
    public const string SupportedSchemaVersion = "1.0";
    public const byte ExpectedMagic = 0xA1;
    public const byte SupportedProtocolVersion = 1;

    public static AIManifest LoadFromFile(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            throw new ArgumentException("Manifest path cannot be empty.", nameof(manifestPath));
        }

        string json;
        try
        {
            json = File.ReadAllText(manifestPath);
        }
        catch (IOException ex)
        {
            throw new AIManifestException($"Failed to read AI manifest '{manifestPath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AIManifestException($"Access denied reading AI manifest '{manifestPath}': {ex.Message}", ex);
        }

        return LoadFromJson(json);
    }

    public static AIManifest LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new AIManifestException("AI manifest JSON cannot be empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new AIManifestException($"Malformed AI manifest JSON: {ex.Message}", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("AI manifest root must be a JSON object.");
            }

            var schemaVersion = RequireNonEmptyString(root, "schemaVersion");
            if (!string.Equals(schemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
            {
                throw new AIManifestException($"Unsupported AI manifest schemaVersion '{schemaVersion}'; expected '{SupportedSchemaVersion}'.");
            }

            var target = RequireNonEmptyString(root, "target");
            var romFileName = RequireNonEmptyString(root, "romFileName");
            var endianness = RequireNonEmptyString(root, "endianness");
            if (!string.Equals(endianness, "little", StringComparison.Ordinal))
            {
                throw new AIManifestException($"Unsupported AI manifest endianness '{endianness}'; only 'little' is supported.");
            }

            var addressSpace = ParseAddressSpace(RequireObject(root, "addressSpace"));
            var regionsByName = addressSpace.Regions.ToDictionary(region => region.Name, StringComparer.Ordinal);
            var protocol = ParseProtocol(RequireObject(root, "protocol"), regionsByName);
            var resources = ParseResources(RequireArray(root, "resources"), regionsByName);
            var actors = ParseActors(RequireArray(root, "actors"), protocol.Fields.CmdArgsCapacity);
            var events = ParseEvents(RequireObject(root, "events"));
            var newGameEvents = ParseNewGameEvents(RequireArray(root, "newGameEvents"));
            var assets = ParseAssets(RequireObject(root, "assets"));
            var prompts = ParsePrompts(RequireArray(root, "prompts"));

            AIUiManifest? ui = null;
            if (root.TryGetProperty("ui", out var uiElement) && uiElement.ValueKind != JsonValueKind.Null)
            {
                if (uiElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AIManifestException("Manifest property 'ui' must be a JSON object when present.");
                }

                ui = ParseUi(uiElement, regionsByName, assets.Fonts);
            }

            AIPerceptionManifest? perception = null;
            if (root.TryGetProperty("perception", out var perceptionElement) && perceptionElement.ValueKind != JsonValueKind.Null)
            {
                if (perceptionElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AIManifestException("Manifest property 'perception' must be a JSON object when present.");
                }

                perception = ParsePerception(perceptionElement, regionsByName);
            }

            AIWorldManifest? world = null;
            if (root.TryGetProperty("world", out var worldElement) && worldElement.ValueKind != JsonValueKind.Null)
            {
                if (worldElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AIManifestException("Manifest property 'world' must be a JSON object when present.");
                }

                AIStorageNode? Part(string name, Func<JsonElement, AIStorageNode> parse) =>
                    worldElement.TryGetProperty(name, out var part) && part.ValueKind != JsonValueKind.Null ? parse(part) : null;
                world = new AIWorldManifest(
                    Part("tileChanges", element => ParseTileChanges(element, regionsByName)),
                    Part("memory", element => ParseCells(element, regionsByName, assets, "world.memory", sceneRequired: true, ["column", "row"], "tile")),
                    Part("collectibles", element => ParseCells(element, regionsByName, assets, "world.collectibles", sceneRequired: false, ["column", "row", "collected", "mask"], "taken")),
                    Part("activeScene", element => ParseActiveScene(element, regionsByName, assets)));
            }

            AIScreenManifest? screen = null;
            if (root.TryGetProperty("screen", out var screenElement) && screenElement.ValueKind != JsonValueKind.Null)
            {
                if (screenElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AIManifestException("Manifest property 'screen' must be a JSON object when present.");
                }

                screen = new AIScreenManifest(
                    ParseStorageNode(RequireObject(screenElement, "camera"), regionsByName, "screen.camera"),
                    screenElement.TryGetProperty("pageBand", out var band) && band.ValueKind != JsonValueKind.Null
                        ? ParseStorageNode(band, regionsByName, "screen.pageBand")
                        : null);
            }

            return new AIManifest(
                SchemaVersion: schemaVersion,
                Target: target,
                RomFileName: romFileName,
                Viewport: ParseViewport(RequireObject(root, "viewport")),
                Endianness: endianness,
                AddressSpace: addressSpace,
                Protocol: protocol,
                Resources: resources,
                Actors: actors,
                Events: events,
                NewGameEvents: newGameEvents,
                Assets: assets,
                Prompts: prompts,
                Ui: ui,
                Perception: perception,
                World: world,
                Screen: screen,
                Placed: root.TryGetProperty("placed", out var placedElement) && placedElement.ValueKind != JsonValueKind.Null
                    ? ParsePlaced(placedElement, regionsByName)
                    : null);
        }
    }

    // The target's screen, as many pixels wide and high as a picture of it.
    private static AIViewport ParseViewport(JsonElement element)
    {
        var (width, height) = (RequireInt(element, "width"), RequireInt(element, "height"));
        return width > 0 && height > 0
            ? new AIViewport(width, height)
            : throw new AIManifestException("Manifest property 'viewport' must give a 'width' and a 'height' above 0.");
    }

    private static AIAddressSpace ParseAddressSpace(JsonElement element)
    {
        var widthBits = RequireInt(element, "widthBits");
        if (widthBits != 16)
        {
            throw new AIManifestException($"Unsupported addressSpace.widthBits '{widthBits}'; expected 16.");
        }

        var regionsArray = RequireArray(element, "regions");
        var regions = new List<AIMemoryRegion>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in regionsArray.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("Each entry in addressSpace.regions must be a JSON object.");
            }

            var name = RequireNonEmptyString(entry, "name");
            if (!seenNames.Add(name))
            {
                throw new AIManifestException($"Duplicate memory region '{name}' in addressSpace.regions.");
            }

            var busStart = RequireUInt16(entry, "busStart");
            var busStartHex = OptionalString(entry, "busStartHex") ?? $"0x{busStart:X4}";
            var size = RequireInt(entry, "size");
            if (size <= 0 || busStart + size > 0x10000)
            {
                throw new AIManifestException($"Memory region '{name}' has invalid bounds (busStart=0x{busStart:X4}, size={size}).");
            }

            regions.Add(new AIMemoryRegion(name, busStart, busStartHex, size));
        }

        if (regions.Count == 0)
        {
            throw new AIManifestException("addressSpace.regions must declare at least one memory region.");
        }

        return new AIAddressSpace(widthBits, regions);
    }

    private static AIProtocolManifest ParseProtocol(JsonElement element, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        var magic = RequireByte(element, "magic");
        if (magic != ExpectedMagic)
        {
            throw new AIManifestException($"Unsupported protocol.magic 0x{magic:X2}; expected 0x{ExpectedMagic:X2}.");
        }

        var protocolVersion = RequireByte(element, "protocolVersion");
        if (protocolVersion != SupportedProtocolVersion)
        {
            throw new AIManifestException($"Unsupported protocol.protocolVersion {protocolVersion}; expected {SupportedProtocolVersion}.");
        }

        var buildId = RequireUInt16(element, "buildId");
        if (buildId == 0)
        {
            throw new AIManifestException("protocol.buildId must be non-zero.");
        }

        var mailboxAddress = RequireUInt16(element, "mailboxAddress");
        var mailboxSize = RequireInt(element, "mailboxSize");
        if (mailboxSize <= 0)
        {
            throw new AIManifestException($"protocol.mailboxSize must be positive, got {mailboxSize}.");
        }

        var regionName = RequireNonEmptyString(element, "region");
        if (!regions.TryGetValue(regionName, out var region))
        {
            throw new AIManifestException($"protocol.region '{regionName}' is not declared in addressSpace.regions.");
        }

        if (mailboxAddress < region.BusStart || mailboxAddress + mailboxSize > region.BusStart + region.Size)
        {
            throw new AIManifestException($"Mailbox [0x{mailboxAddress:X4}, +{mailboxSize}) lies outside region '{regionName}'.");
        }

        var heartbeatTimeout = RequireInt(element, "heartbeatTimeoutFrames");
        if (heartbeatTimeout <= 0)
        {
            throw new AIManifestException($"protocol.heartbeatTimeoutFrames must be positive, got {heartbeatTimeout}.");
        }

        var codesElement = RequireObject(element, "cmdResultCodes");
        var codes = new AICmdResultCodes(
            None: RequireByte(codesElement, "none"),
            Applied: RequireByte(codesElement, "applied"),
            RejectedBusy: RequireByte(codesElement, "rejectedBusy"),
            RejectedInvalid: RequireByte(codesElement, "rejectedInvalid"));

        var fieldsElement = RequireObject(element, "fields");
        var cmdArgsCapacity = RequireInt(fieldsElement, "cmdArgsCapacity");
        var eventCapacity = RequireInt(fieldsElement, "eventCapacity");
        var eventStride = RequireInt(fieldsElement, "eventStride");
        if (cmdArgsCapacity <= 0)
        {
            throw new AIManifestException($"protocol.fields.cmdArgsCapacity must be positive, got {cmdArgsCapacity}.");
        }

        if (eventCapacity <= 0 || eventCapacity > 128 || (eventCapacity & (eventCapacity - 1)) != 0)
        {
            throw new AIManifestException(
                $"protocol.fields.eventCapacity must be a power of two between 1 and 128 for u8 wrap-around, got {eventCapacity}.");
        }

        if (eventStride < 3)
        {
            throw new AIManifestException($"protocol.fields.eventStride must be at least 3, got {eventStride}.");
        }

        var fields = new AIProtocolFields(
            Magic: RequireUInt16(fieldsElement, "magic"),
            ProtocolVersion: RequireUInt16(fieldsElement, "protocolVersion"),
            BuildId: RequireUInt16(fieldsElement, "buildId"),
            Tick: RequireUInt16(fieldsElement, "tick"),
            Connected: RequireUInt16(fieldsElement, "connected"),
            Busy: RequireUInt16(fieldsElement, "busy"),
            AppliedCmdSeq: RequireUInt16(fieldsElement, "appliedCmdSeq"),
            CmdResult: RequireUInt16(fieldsElement, "cmdResult"),
            HostHeartbeat: RequireUInt16(fieldsElement, "hostHeartbeat"),
            CmdSeq: RequireUInt16(fieldsElement, "cmdSeq"),
            CmdActionId: RequireUInt16(fieldsElement, "cmdActionId"),
            CmdArgsBase: RequireUInt16(fieldsElement, "cmdArgsBase"),
            CmdArgsCapacity: cmdArgsCapacity,
            EventHead: RequireUInt16(fieldsElement, "eventHead"),
            EventCapacity: eventCapacity,
            EventStride: eventStride,
            EventBuffer: RequireUInt16(fieldsElement, "eventBuffer"),
            HostGame: RequireUInt16(fieldsElement, "hostGame"),
            HostGameEvent: RequireUInt16(fieldsElement, "hostGameEvent"));

        var mailboxEnd = mailboxAddress + mailboxSize;
        ValidateRange("magic", fields.Magic, 1, mailboxAddress, mailboxEnd);
        ValidateRange("protocolVersion", fields.ProtocolVersion, 1, mailboxAddress, mailboxEnd);
        ValidateRange("buildId", fields.BuildId, 2, mailboxAddress, mailboxEnd);
        ValidateRange("tick", fields.Tick, 2, mailboxAddress, mailboxEnd);
        ValidateRange("connected", fields.Connected, 1, mailboxAddress, mailboxEnd);
        ValidateRange("busy", fields.Busy, 1, mailboxAddress, mailboxEnd);
        ValidateRange("appliedCmdSeq", fields.AppliedCmdSeq, 1, mailboxAddress, mailboxEnd);
        ValidateRange("cmdResult", fields.CmdResult, 1, mailboxAddress, mailboxEnd);
        ValidateRange("hostHeartbeat", fields.HostHeartbeat, 1, mailboxAddress, mailboxEnd);
        ValidateRange("cmdSeq", fields.CmdSeq, 1, mailboxAddress, mailboxEnd);
        ValidateRange("cmdActionId", fields.CmdActionId, 1, mailboxAddress, mailboxEnd);
        ValidateRange("cmdArgsBase", fields.CmdArgsBase, cmdArgsCapacity, mailboxAddress, mailboxEnd);
        ValidateRange("eventHead", fields.EventHead, 1, mailboxAddress, mailboxEnd);
        ValidateRange("eventBuffer", fields.EventBuffer, eventCapacity * eventStride, mailboxAddress, mailboxEnd);
        ValidateRange("hostGame", fields.HostGame, 2, mailboxAddress, mailboxEnd);
        ValidateRange("hostGameEvent", fields.HostGameEvent, 1, mailboxAddress, mailboxEnd);

        return new AIProtocolManifest(
            Magic: magic,
            ProtocolVersion: protocolVersion,
            BuildId: buildId,
            MailboxAddress: mailboxAddress,
            MailboxSize: mailboxSize,
            Region: regionName,
            HeartbeatTimeoutFrames: heartbeatTimeout,
            CmdResultCodes: codes,
            Fields: fields);
    }

    private static void ValidateRange(string name, ushort address, int size, ushort boundsStart, int boundsEnd)
    {
        if (address < boundsStart || address + size > boundsEnd)
        {
            throw new AIManifestException(
                $"Field '{name}' [0x{address:X4}, +{size}) falls outside mailbox [0x{boundsStart:X4}, 0x{boundsEnd:X4}).");
        }
    }

    private static IReadOnlyList<AIResourceDefinition> ParseResources(JsonElement array, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        var result = new List<AIResourceDefinition>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("Each entry in 'resources' must be a JSON object.");
            }

            var name = RequireNonEmptyString(entry, "name");
            if (!seenNames.Add(name))
            {
                throw new AIManifestException($"Duplicate AI resource name '{name}'.");
            }

            var readOnly = OptionalBool(entry, "readOnly") ?? true;
            var storage = ParseStorageNode(RequireObject(entry, "storage"), regions, $"resources.{name}");
            result.Add(new AIResourceDefinition(name, readOnly, storage));
        }

        return result;
    }

    private static AIPerceptionManifest ParsePerception(JsonElement element, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        var playerElement = RequireObject(element, "player");
        var player = ParsePerceivedActor(playerElement, regions, "perception.player");
        if (playerElement.TryGetProperty("facing", out var facingElement) && facingElement.ValueKind != JsonValueKind.Null)
        {
            player = player with { Facing = ParseFacing(facingElement, regions) };
        }

        AIPerceivedActorStorage? companion = null;
        if (element.TryGetProperty("companion", out var companionElement) && companionElement.ValueKind != JsonValueKind.Null)
        {
            if (companionElement.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("Manifest property 'perception.companion' must be a JSON object when present.");
            }

            companion = ParsePerceivedActor(companionElement, regions, "perception.companion");
        }

        return new AIPerceptionManifest(player, companion);
    }

    // The change list as AIWorldManifest describes it: its count and its changes, each a column, a row and a tile named
    // by enum labels.
    private static AIStorageNode ParseTileChanges(JsonElement element, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        const string path = "world.tileChanges";
        var list = ParseStorageNode(element, regions, path);
        RequireStorageByte(WorldField(list, "count", path), $"{path}.count");
        var changes = WorldField(list, "changes", path);
        if (changes.Kind != AIStorageKind.Array || changes.Element is not { Kind: AIStorageKind.Struct } entry)
        {
            throw new AIManifestException($"'{path}.changes' must be an array of structs.");
        }

        foreach (var name in new[] { "column", "row", "tile" })
        {
            RequireStorageByte(WorldField(entry, name, $"{path}.changes[]"), $"{path}.changes[].{name}");
        }

        return list;
    }

    // The active scene as AIWorldManifest describes it: a byte each of whose labels is a scene of assets.scenes.
    private static AIStorageNode ParseActiveScene(JsonElement element, IReadOnlyDictionary<string, AIMemoryRegion> regions, AIAssetsManifest assets)
    {
        const string path = "world.activeScene";
        var scene = ParseStorageNode(element, regions, path);
        RequireStorageByte(scene, path);
        if (scene.EnumValues.Values.FirstOrDefault(name => assets.Scenes.All(asset => !string.Equals(asset.Name, name, StringComparison.Ordinal))) is { } unknown)
        {
            throw new AIManifestException($"'{path}' names '{unknown}', which assets.scenes does not list.");
        }

        return scene;
    }

    // Cells as AIWorldManifest describes the scenes' memory and the collectible bits: a struct of cells, each a scene of
    // assets.scenes (which only a game that activates no scenes may leave out of its collectibles), the other constants
    // the part names and its byte.
    private static AIStorageNode ParseCells(
        JsonElement element,
        IReadOnlyDictionary<string, AIMemoryRegion> regions,
        AIAssetsManifest assets,
        string path,
        bool sceneRequired,
        string[] constants,
        string valueByte)
    {
        var cells = ParseStorageNode(element, regions, path);
        if (cells.Kind != AIStorageKind.Struct)
        {
            throw new AIManifestException($"'{path}' must be a struct of cells, not a {cells.Type}.");
        }

        foreach (var cell in cells.Fields)
        {
            var at = $"{path}.{cell.Name}";
            foreach (var name in constants)
            {
                if (WorldField(cell.Storage, name, at).Kind != AIStorageKind.Constant)
                {
                    throw new AIManifestException($"'{at}.{name}' must be a constant, not a {WorldField(cell.Storage, name, at).Type}.");
                }
            }

            if (cell.Storage.Fields.FirstOrDefault(field => string.Equals(field.Name, "scene", StringComparison.Ordinal))?.Storage is { } scene || sceneRequired)
            {
                scene = WorldField(cell.Storage, "scene", at);
                if (scene.Kind != AIStorageKind.Constant
                    || scene.EnumValues.Values.SingleOrDefault() is not { } name
                    || assets.Scenes.All(asset => !string.Equals(asset.Name, name, StringComparison.Ordinal)))
                {
                    throw new AIManifestException($"'{at}.scene' names '{string.Join(", ", scene.EnumValues.Values)}', not one scene assets.scenes lists.");
                }
            }

            RequireStorageByte(WorldField(cell.Storage, valueByte, at), $"{at}.{valueByte}");
        }

        return cells;
    }

    private static AIStorageNode WorldField(AIStorageNode parent, string name, string at) =>
        parent.Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal))?.Storage
        ?? throw new AIManifestException($"'{at}' has no field '{name}'.");

    private static void RequireStorageByte(AIStorageNode node, string at)
    {
        if (node.Kind != AIStorageKind.Scalar || node.Size != 1)
        {
            throw new AIManifestException($"'{at}' must be a byte, not a {node.Type}.");
        }
    }

    // The placed actors as AIPlacedActor describes them: scalars that all have one length, the array's, or none.
    private static IReadOnlyList<AIPlacedActor> ParsePlaced(JsonElement array, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        if (array.ValueKind != JsonValueKind.Array)
        {
            throw new AIManifestException("Manifest property 'placed' must be a JSON array when present.");
        }

        var placed = new List<AIPlacedActor>();
        foreach (var entry in array.EnumerateArray())
        {
            var path = $"placed[{placed.Count}]";
            AIStorageNode Scalar(JsonElement parent, string name)
            {
                var node = ParseStorageNode(RequireObject(parent, name), regions, $"{path}.{name}");
                return node.Kind == AIStorageKind.Scalar ? node : throw new AIManifestException($"'{path}.{name}' must be a scalar, not a {node.Type}.");
            }

            var actor = new AIPlacedActor(
                RequireNonEmptyString(entry, "resource"),
                RequireNonEmptyString(entry, "name"),
                Scalar(entry, "x"),
                Scalar(entry, "y"),
                Scalar(entry, "active"),
                entry.TryGetProperty("when", out var when) && when.ValueKind != JsonValueKind.Null
                    ? [.. RequireArray(entry, "when").EnumerateArray().Select(each => new AIPlacedCase(Scalar(each, "tag"), RequireInt(each, "value")))]
                    : []);
            var lengths = new[] { actor.X, actor.Y, actor.Active }.Concat(actor.When.Select(each => each.Tag)).Select(node => node.Length).Distinct().ToList();
            if (lengths.Count != 1)
            {
                throw new AIManifestException($"'{path}' ({actor.Name} of '{actor.Resource}') must give its x, y, active and tags one length, the array's they lie in, not {string.Join(", ", lengths.Select(length => length?.ToString(CultureInfo.InvariantCulture) ?? "none"))}.");
            }

            placed.Add(actor);
        }

        return placed;
    }

    private static AIPerceivedActorStorage ParsePerceivedActor(
        JsonElement element,
        IReadOnlyDictionary<string, AIMemoryRegion> regions,
        string path)
    {
        AIStorageNode Scalar(string name)
        {
            var node = ParseStorageNode(RequireObject(element, name), regions, $"{path}.{name}");
            if (node.Kind != AIStorageKind.Scalar)
            {
                throw new AIManifestException($"'{path}.{name}' must be a scalar, not a {node.Type}.");
            }

            return node;
        }

        return new AIPerceivedActorStorage(Scalar("x"), Scalar("y"), Scalar("room"));
    }

    // The player's facing as AIPerceivedFacing describes it: an enum scalar naming the four directions and the body's size.
    private static AIPerceivedFacing ParseFacing(JsonElement element, IReadOnlyDictionary<string, AIMemoryRegion> regions)
    {
        const string path = "perception.player.facing";
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new AIManifestException($"Manifest property '{path}' must be a JSON object when present.");
        }

        var storage = ParseStorageNode(RequireObject(element, "storage"), regions, $"{path}.storage");
        var lacks = AIPerceivedFacing.Directions.Keys.Where(direction => !storage.EnumValues.Values.Contains(direction, StringComparer.Ordinal)).ToList();
        if (storage.Kind != AIStorageKind.Scalar || lacks.Count > 0)
        {
            throw new AIManifestException($"'{path}.storage' must be an enum scalar naming Up, Down, Left and Right, not a {storage.Type}{(lacks.Count > 0 ? $" without {string.Join(", ", lacks)}" : string.Empty)}.");
        }

        int Size(string name)
        {
            var size = RequireInt(element, name);
            return size is >= 1 and <= 255 ? size : throw new AIManifestException($"'{path}.{name}' must be 1..255, not {size}.");
        }

        return new AIPerceivedFacing(storage, Size("width"), Size("height"));
    }

    private static AIStorageNode ParseStorageNode(
        JsonElement element,
        IReadOnlyDictionary<string, AIMemoryRegion> regions,
        string path)
    {
        var kindText = RequireNonEmptyString(element, "kind");
        var kind = kindText switch
        {
            "scalar" => AIStorageKind.Scalar,
            "array" => AIStorageKind.Array,
            "struct" => AIStorageKind.Struct,
            "union" => AIStorageKind.Union,
            "constant" => AIStorageKind.Constant,
            _ => throw new AIManifestException($"Unknown storage kind '{kindText}' at '{path}'."),
        };

        var typeName = RequireNonEmptyString(element, "type");
        var region = OptionalString(element, "region");
        if (region is not null && !regions.ContainsKey(region))
        {
            throw new AIManifestException($"Storage node at '{path}' references undeclared region '{region}'.");
        }

        var address = OptionalUInt16(element, "address");
        var size = OptionalInt(element, "size") ?? 0;
        if (size < 0)
        {
            throw new AIManifestException($"Storage node at '{path}' cannot have negative size {size}.");
        }

        var length = OptionalInt(element, "length");
        var stride = OptionalInt(element, "stride");
        if (length is < 0)
        {
            throw new AIManifestException($"Storage node at '{path}' cannot have negative length {length}.");
        }

        if (stride is < 0)
        {
            throw new AIManifestException($"Storage node at '{path}' cannot have negative stride {stride}.");
        }

        string? wireType = null;
        IReadOnlyDictionary<long, string> enumValues = new Dictionary<long, string>();
        AIStorageNode? elementNode = null;
        var fields = new List<AIStorageField>();
        AIStorageNode? tagNode = null;
        var cases = new List<AIUnionCase>();
        long? value = null;

        switch (kind)
        {
            case AIStorageKind.Constant:
                value = RequireInt(element, "value");
                if (element.TryGetProperty("enumValues", out var constantEnumEl) && constantEnumEl.ValueKind != JsonValueKind.Null)
                {
                    enumValues = ParseEnumValues(constantEnumEl, path);
                }

                break;

            case AIStorageKind.Scalar:
                wireType = RequireNonEmptyString(element, "wireType");
                var expectedSize = WireTypeByteSize(wireType, path);
                if (size != expectedSize)
                {
                    throw new AIManifestException(
                        $"Scalar storage at '{path}' has wireType '{wireType}' (expected size {expectedSize}), got size {size}.");
                }

                if (address is null)
                {
                    throw new AIManifestException($"Scalar storage at '{path}' must declare a RAM address.");
                }

                if (element.TryGetProperty("enumValues", out var enumEl) && enumEl.ValueKind != JsonValueKind.Null)
                {
                    enumValues = ParseEnumValues(enumEl, path);
                }

                break;

            case AIStorageKind.Array:
                if (length is null)
                {
                    throw new AIManifestException($"Array storage at '{path}' must declare 'length'.");
                }

                elementNode = ParseStorageNode(RequireObject(element, "element"), regions, $"{path}[]");
                break;

            case AIStorageKind.Struct:
                if (element.TryGetProperty("fields", out var fieldsEl) && fieldsEl.ValueKind != JsonValueKind.Null)
                {
                    if (fieldsEl.ValueKind != JsonValueKind.Array)
                    {
                        throw new AIManifestException($"Struct 'fields' at '{path}' must be a JSON array.");
                    }

                    foreach (var fieldEl in fieldsEl.EnumerateArray())
                    {
                        var fieldName = RequireNonEmptyString(fieldEl, "name");
                        var fieldStorage = ParseStorageNode(RequireObject(fieldEl, "storage"), regions, $"{path}.{fieldName}");
                        fields.Add(new AIStorageField(fieldName, fieldStorage));
                    }
                }

                break;

            case AIStorageKind.Union:
                tagNode = ParseStorageNode(RequireObject(element, "tag"), regions, $"{path}.$tag");
                if (tagNode.Kind != AIStorageKind.Scalar)
                {
                    throw new AIManifestException($"Union tag at '{path}' must be scalar storage.");
                }

                var casesEl = RequireArray(element, "cases");
                var seenTags = new HashSet<byte>();
                foreach (var caseEl in casesEl.EnumerateArray())
                {
                    var caseTag = RequireByte(caseEl, "tag");
                    if (!seenTags.Add(caseTag))
                    {
                        throw new AIManifestException($"Duplicate union case tag {caseTag} at '{path}'.");
                    }

                    var caseType = RequireNonEmptyString(caseEl, "type");
                    var caseStorage = ParseStorageNode(RequireObject(caseEl, "storage"), regions, $"{path}|{caseType}");
                    cases.Add(new AIUnionCase(caseTag, caseType, caseStorage));
                }

                break;
        }

        return new AIStorageNode(
            Kind: kind,
            Type: typeName,
            WireType: wireType,
            Region: region,
            Address: address,
            Size: size,
            Length: length,
            Stride: stride,
            EnumValues: enumValues,
            Element: elementNode,
            Fields: fields,
            Tag: tagNode,
            Cases: cases,
            Value: value);
    }

    private static IReadOnlyList<AIActorDefinition> ParseActors(JsonElement array, int cmdArgsCapacity)
    {
        var actors = new List<AIActorDefinition>();
        var seenActionIds = new HashSet<byte>();

        foreach (var actorEl in array.EnumerateArray())
        {
            if (actorEl.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("Each entry in 'actors' must be a JSON object.");
            }

            var name = RequireNonEmptyString(actorEl, "name");
            var qualifiedName = OptionalString(actorEl, "qualifiedName") ?? name;
            var contextType = OptionalString(actorEl, "contextType") ?? string.Empty;
            var toolsArray = RequireArray(actorEl, "tools");
            var tools = new List<AIToolDefinition>();

            foreach (var toolEl in toolsArray.EnumerateArray())
            {
                var actionId = RequireByte(toolEl, "actionId");
                if (actionId == 0)
                {
                    throw new AIManifestException($"Actor '{name}' tool cannot use reserved actionId 0.");
                }

                if (!seenActionIds.Add(actionId))
                {
                    throw new AIManifestException($"Duplicate actionId {actionId} declared across actors.");
                }

                var toolName = RequireNonEmptyString(toolEl, "name");
                var argsSize = RequireInt(toolEl, "argsSize");
                if (argsSize < 0 || argsSize > cmdArgsCapacity)
                {
                    throw new AIManifestException(
                        $"Tool '{name}.{toolName}' argsSize {argsSize} exceeds mailbox cmdArgsCapacity {cmdArgsCapacity}.");
                }

                var paramsArray = RequireArray(toolEl, "parameters");
                var parameters = new List<AIToolParameter>();
                var seenParams = new HashSet<string>(StringComparer.Ordinal);
                var usedBytes = new bool[argsSize];

                foreach (var paramEl in paramsArray.EnumerateArray())
                {
                    var paramName = RequireNonEmptyString(paramEl, "name");
                    if (!seenParams.Add(paramName))
                    {
                        throw new AIManifestException($"Duplicate parameter '{paramName}' on tool '{name}.{toolName}'.");
                    }

                    var paramType = RequireNonEmptyString(paramEl, "type");
                    var wireType = RequireNonEmptyString(paramEl, "wireType");
                    var expectedSize = WireTypeByteSize(wireType, $"{name}.{toolName}.{paramName}");
                    var offset = RequireInt(paramEl, "offset");
                    var size = RequireInt(paramEl, "size");

                    if (size != expectedSize)
                    {
                        throw new AIManifestException(
                            $"Parameter '{name}.{toolName}.{paramName}' has wireType '{wireType}' (expected size {expectedSize}), got {size}.");
                    }

                    if (offset < 0 || offset + size > argsSize)
                    {
                        throw new AIManifestException(
                            $"Parameter '{name}.{toolName}.{paramName}' [{offset}, +{size}) falls outside argsSize {argsSize}.");
                    }

                    for (var b = offset; b < offset + size; b++)
                    {
                        if (usedBytes[b])
                        {
                            throw new AIManifestException(
                                $"Parameter '{name}.{toolName}.{paramName}' bytes overlap another parameter at offset {b}.");
                        }

                        usedBytes[b] = true;
                    }

                    IReadOnlyDictionary<long, string> enumValues = new Dictionary<long, string>();
                    if (paramEl.TryGetProperty("enumValues", out var enumEl) && enumEl.ValueKind != JsonValueKind.Null)
                    {
                        enumValues = ParseEnumValues(enumEl, $"{name}.{toolName}.{paramName}");
                    }

                    parameters.Add(new AIToolParameter(paramName, paramType, wireType, offset, size, enumValues));
                }

                tools.Add(new AIToolDefinition(actionId, toolName, argsSize, parameters));
            }

            actors.Add(new AIActorDefinition(name, qualifiedName, contextType, tools));
        }

        return actors;
    }

    private static IReadOnlyDictionary<byte, string> ParseEvents(JsonElement element) =>
        ParseByteEnumMap(element, "events");

    // The ids of the events that start a new playthrough, as strings like the keys of 'events'.
    private static IReadOnlySet<byte> ParseNewGameEvents(JsonElement array)
    {
        var result = new HashSet<byte>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String
                || !byte.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                throw new AIManifestException($"Entry '{element.GetRawText()}' in 'newGameEvents' must be a string holding an integer between 0 and 255.");
            }

            result.Add(id);
        }

        return result;
    }

    private static AISceneTiles ParseSceneTiles(JsonElement element)
    {
        var named = RequireObject(element, "named");
        return new AISceneTiles(
            RequireNonEmptyString(element, "layer"),
            RequireInt(element, "firstRow"),
            named.EnumerateObject().ToDictionary(tile => tile.Name, tile => RequireInt(named, tile.Name), StringComparer.Ordinal));
    }

    private static AIAssetsManifest ParseAssets(JsonElement element)
    {
        var scenes = new List<AISceneAsset>();
        if (element.TryGetProperty("scenes", out var scenesEl) && scenesEl.ValueKind != JsonValueKind.Null)
        {
            if (scenesEl.ValueKind != JsonValueKind.Array)
            {
                throw new AIManifestException("assets.scenes must be a JSON array.");
            }

            foreach (var sceneEl in scenesEl.EnumerateArray())
            {
                scenes.Add(new AISceneAsset(
                    RequireNonEmptyString(sceneEl, "name"),
                    RequireNonEmptyString(sceneEl, "path"),
                    RequireInt(sceneEl, "value"),
                    sceneEl.TryGetProperty("tiles", out var tilesEl) && tilesEl.ValueKind != JsonValueKind.Null ? ParseSceneTiles(tilesEl) : null));
            }
        }

        var fonts = new List<AIFontAsset>();
        if (element.TryGetProperty("fonts", out var fontsEl) && fontsEl.ValueKind != JsonValueKind.Null)
        {
            if (fontsEl.ValueKind != JsonValueKind.Array)
            {
                throw new AIManifestException("assets.fonts must be a JSON array.");
            }

            foreach (var fontEl in fontsEl.EnumerateArray())
            {
                fonts.Add(new AIFontAsset(
                    RequireNonEmptyString(fontEl, "name"),
                    RequireNonEmptyString(fontEl, "path"),
                    RequireStringAllowWhitespace(fontEl, "characters")));
            }
        }

        return new AIAssetsManifest(scenes, fonts);
    }

    private static IReadOnlyList<AIPromptDefinition> ParsePrompts(JsonElement array)
    {
        var prompts = new List<AIPromptDefinition>();
        foreach (var promptEl in array.EnumerateArray())
        {
            var role = RequireNonEmptyString(promptEl, "role");
            var kind = RequireNonEmptyString(promptEl, "kind");
            if (string.Equals(kind, "inline", StringComparison.Ordinal))
            {
                var text = RequireNonEmptyString(promptEl, "text");
                prompts.Add(new AIPromptDefinition(role, kind, text, null));
            }
            else if (string.Equals(kind, "file", StringComparison.Ordinal))
            {
                var path = RequireNonEmptyString(promptEl, "path");
                prompts.Add(new AIPromptDefinition(role, kind, null, path));
            }
            else
            {
                throw new AIManifestException($"Prompt for role '{role}' has unsupported kind '{kind}'; expected 'inline' or 'file'.");
            }
        }

        return prompts;
    }

    private static AIUiManifest ParseUi(
        JsonElement uiElement,
        IReadOnlyDictionary<string, AIMemoryRegion> regions,
        IReadOnlyList<AIFontAsset> fonts)
    {
        AIDialogueUiManifest? dialogue = null;
        if (uiElement.TryGetProperty("dialogue", out var dlgEl) && dlgEl.ValueKind != JsonValueKind.Null)
        {
            if (dlgEl.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("ui.dialogue must be a JSON object.");
            }

            var mailboxAddress = OptionalUInt16(dlgEl, "mailboxAddress");
            var mailboxSize = RequireInt(dlgEl, "mailboxSize");
            if (mailboxSize <= 0)
            {
                throw new AIManifestException($"ui.dialogue.mailboxSize must be positive, got {mailboxSize}.");
            }

            var regionName = RequireNonEmptyString(dlgEl, "region");
            if (!regions.TryGetValue(regionName, out var dlgRegion))
            {
                throw new AIManifestException($"ui.dialogue.region '{regionName}' is not declared in addressSpace.regions.");
            }

            if (mailboxAddress is { } dlgMailboxStart
                && (dlgMailboxStart < dlgRegion.BusStart || dlgMailboxStart + mailboxSize > dlgRegion.BusStart + dlgRegion.Size))
            {
                throw new AIManifestException(
                    $"ui.dialogue mailbox [0x{dlgMailboxStart:X4}, +{mailboxSize}) falls outside region '{regionName}'.");
            }

            var fontName = RequireNonEmptyString(dlgEl, "font");
            if (!fonts.Any(f => string.Equals(f.Name, fontName, StringComparison.Ordinal)))
            {
                throw new AIManifestException($"ui.dialogue.font '{fontName}' is not declared in assets.fonts.");
            }

            var characters = RequireStringAllowWhitespace(dlgEl, "characters");
            if (string.IsNullOrEmpty(characters))
            {
                throw new AIManifestException($"ui.dialogue.characters for font '{fontName}' cannot be empty.");
            }

            var rows = RequireInt(dlgEl, "rows");
            var cols = RequireInt(dlgEl, "cols");
            var optionChars = RequireInt(dlgEl, "optionChars");
            var maxOptions = RequireInt(dlgEl, "maxOptions");
            if (rows <= 0 || cols <= 0 || optionChars <= 0 || maxOptions < 0)
            {
                throw new AIManifestException("ui.dialogue dimensions (rows, cols, optionChars) must be positive and maxOptions >= 0.");
            }

            var statesEl = RequireObject(dlgEl, "states");
            var states = new AIDialogueStateCodes(
                Closed: RequireByte(statesEl, "closed"),
                WaitingAI: RequireByte(statesEl, "waitingAI"),
                ShowingPage: RequireByte(statesEl, "showingPage"),
                ChoosingOption: RequireByte(statesEl, "choosingOption"),
                Typing: RequireByte(statesEl, "typing"));

            var requestKindsEl = RequireObject(dlgEl, "requestKinds");
            var requestKinds = new AIDialogueRequestKindCodes(
                None: RequireByte(requestKindsEl, "none"),
                Talk: RequireByte(requestKindsEl, "talk"),
                Said: RequireByte(requestKindsEl, "said"),
                ViewSwap: RequireByte(requestKindsEl, "viewSwap"),
                ViewSwapMenuArg: RequireByte(requestKindsEl, "viewSwapMenuArg"));

            var viewKindsEl = RequireObject(dlgEl, "viewKinds");
            var viewKinds = new AIDialogueViewKindCodes(
                Page: RequireByte(viewKindsEl, "page"),
                Menu: RequireByte(viewKindsEl, "menu"));

            var proactiveResultsEl = RequireObject(dlgEl, "proactiveResultCodes");
            var proactiveResults = new AIProactiveResultCodes(
                None: RequireByte(proactiveResultsEl, "none"),
                Opened: RequireByte(proactiveResultsEl, "opened"),
                RejectedBusy: RequireByte(proactiveResultsEl, "rejectedBusy"),
                Superseded: RequireByte(proactiveResultsEl, "superseded"));

            var fieldsEl = RequireObject(dlgEl, "fields");
            List<ushort> RowAddresses(string name)
            {
                var addresses = new List<ushort>();
                foreach (var addrEl in RequireArray(fieldsEl, name).EnumerateArray())
                {
                    if (addrEl.ValueKind != JsonValueKind.Number || !addrEl.TryGetUInt16(out var addr))
                    {
                        throw new AIManifestException($"ui.dialogue.fields.{name} entries must be 16-bit unsigned addresses.");
                    }

                    addresses.Add(addr);
                }

                return addresses;
            }

            var rowAddresses = RowAddresses("rows");
            var saidAddresses = RowAddresses("said");

            if (rowAddresses.Count != rows)
            {
                throw new AIManifestException(
                    $"ui.dialogue.fields.rows count ({rowAddresses.Count}) must match ui.dialogue.rows ({rows}).");
            }

            var dlgFields = new AIDialogueUiFields(
                State: RequireUInt16(fieldsEl, "state"),
                ReqSeq: RequireUInt16(fieldsEl, "reqSeq"),
                ReqKind: RequireUInt16(fieldsEl, "reqKind"),
                ReqArg: RequireUInt16(fieldsEl, "reqArg"),
                AckRespSeq: RequireUInt16(fieldsEl, "ackRespSeq"),
                AckProactiveSeq: RequireUInt16(fieldsEl, "ackProactiveSeq"),
                ProactiveResult: RequireUInt16(fieldsEl, "proactiveResult"),
                RespSeq: RequireUInt16(fieldsEl, "respSeq"),
                ProactiveSeq: RequireUInt16(fieldsEl, "proactiveSeq"),
                ViewKind: RequireUInt16(fieldsEl, "viewKind"),
                PageIndex: RequireUInt16(fieldsEl, "pageIndex"),
                PageCount: RequireUInt16(fieldsEl, "pageCount"),
                OptionCount: RequireUInt16(fieldsEl, "optionCount"),
                SaidOption: RequireUInt16(fieldsEl, "saidOption"),
                Rows: rowAddresses,
                Said: saidAddresses);

            var boundsStart = mailboxAddress ?? dlgRegion.BusStart;
            var boundsEnd = mailboxAddress is { } s ? s + mailboxSize : dlgRegion.BusStart + dlgRegion.Size;
            ValidateRange("ui.dialogue.fields.state", dlgFields.State, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.reqSeq", dlgFields.ReqSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.reqKind", dlgFields.ReqKind, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.reqArg", dlgFields.ReqArg, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.ackRespSeq", dlgFields.AckRespSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.ackProactiveSeq", dlgFields.AckProactiveSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.proactiveResult", dlgFields.ProactiveResult, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.respSeq", dlgFields.RespSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.proactiveSeq", dlgFields.ProactiveSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.viewKind", dlgFields.ViewKind, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.pageIndex", dlgFields.PageIndex, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.pageCount", dlgFields.PageCount, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.optionCount", dlgFields.OptionCount, 1, boundsStart, boundsEnd);
            ValidateRange("ui.dialogue.fields.saidOption", dlgFields.SaidOption, 1, boundsStart, boundsEnd);
            for (var r = 0; r < rowAddresses.Count; r++)
            {
                ValidateRange($"ui.dialogue.fields.rows[{r}]", rowAddresses[r], cols, boundsStart, boundsEnd);
            }

            for (var r = 0; r < saidAddresses.Count; r++)
            {
                ValidateRange($"ui.dialogue.fields.said[{r}]", saidAddresses[r], cols, boundsStart, boundsEnd);
            }

            dialogue = new AIDialogueUiManifest(
                MailboxAddress: mailboxAddress,
                MailboxSize: mailboxSize,
                Region: regionName,
                Font: fontName,
                Characters: characters,
                Rows: rows,
                Cols: cols,
                OptionChars: optionChars,
                MaxOptions: maxOptions,
                States: states,
                RequestKinds: requestKinds,
                ViewKinds: viewKinds,
                ProactiveResultCodes: proactiveResults,
                Fields: dlgFields);
        }

        AIBarkUiManifest? bark = null;
        if (uiElement.TryGetProperty("bark", out var barkEl) && barkEl.ValueKind != JsonValueKind.Null)
        {
            if (barkEl.ValueKind != JsonValueKind.Object)
            {
                throw new AIManifestException("ui.bark must be a JSON object.");
            }

            var mailboxAddress = OptionalUInt16(barkEl, "mailboxAddress");
            var mailboxSize = RequireInt(barkEl, "mailboxSize");
            if (mailboxSize <= 0)
            {
                throw new AIManifestException($"ui.bark.mailboxSize must be positive, got {mailboxSize}.");
            }

            var regionName = RequireNonEmptyString(barkEl, "region");
            if (!regions.TryGetValue(regionName, out var barkRegion))
            {
                throw new AIManifestException($"ui.bark.region '{regionName}' is not declared in addressSpace.regions.");
            }

            if (mailboxAddress is { } barkMailboxStart
                && (barkMailboxStart < barkRegion.BusStart || barkMailboxStart + mailboxSize > barkRegion.BusStart + barkRegion.Size))
            {
                throw new AIManifestException(
                    $"ui.bark mailbox [0x{barkMailboxStart:X4}, +{mailboxSize}) falls outside region '{regionName}'.");
            }

            var fontName = RequireNonEmptyString(barkEl, "font");
            if (!fonts.Any(f => string.Equals(f.Name, fontName, StringComparison.Ordinal)))
            {
                throw new AIManifestException($"ui.bark.font '{fontName}' is not declared in assets.fonts.");
            }

            var characters = RequireStringAllowWhitespace(barkEl, "characters");
            if (string.IsNullOrEmpty(characters))
            {
                throw new AIManifestException($"ui.bark.characters for font '{fontName}' cannot be empty.");
            }

            var cols = RequireInt(barkEl, "cols");
            if (cols <= 0)
            {
                throw new AIManifestException($"ui.bark.cols must be positive, got {cols}.");
            }

            var maxChars = RequireInt(barkEl, "maxChars");
            if (maxChars < cols)
            {
                throw new AIManifestException($"ui.bark.maxChars ({maxChars}) must be at least ui.bark.cols ({cols}).");
            }

            var hudRow = RequireInt(barkEl, "hudRow");
            if (hudRow < 0)
            {
                throw new AIManifestException($"ui.bark.hudRow cannot be negative, got {hudRow}.");
            }

            var fieldsEl = RequireObject(barkEl, "fields");
            var barkFields = new AIBarkUiFields(
                AppliedBarkSeq: RequireUInt16(fieldsEl, "appliedBarkSeq"),
                BarkFrames: RequireUInt16(fieldsEl, "barkFrames"),
                BarkSeq: RequireUInt16(fieldsEl, "barkSeq"),
                BarkDuration: RequireUInt16(fieldsEl, "barkDuration"),
                BarkText: RequireUInt16(fieldsEl, "barkText"));

            var boundsStart = mailboxAddress ?? barkRegion.BusStart;
            var boundsEnd = mailboxAddress is { } s ? s + mailboxSize : barkRegion.BusStart + barkRegion.Size;
            ValidateRange("ui.bark.fields.appliedBarkSeq", barkFields.AppliedBarkSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.bark.fields.barkFrames", barkFields.BarkFrames, 1, boundsStart, boundsEnd);
            ValidateRange("ui.bark.fields.barkSeq", barkFields.BarkSeq, 1, boundsStart, boundsEnd);
            ValidateRange("ui.bark.fields.barkDuration", barkFields.BarkDuration, 1, boundsStart, boundsEnd);
            ValidateRange("ui.bark.fields.barkText", barkFields.BarkText, maxChars, boundsStart, boundsEnd);

            bark = new AIBarkUiManifest(
                MailboxAddress: mailboxAddress,
                MailboxSize: mailboxSize,
                Region: regionName,
                Font: fontName,
                Characters: characters,
                Cols: cols,
                MaxChars: maxChars,
                HudRow: hudRow,
                Fields: barkFields);
        }

        return new AIUiManifest(dialogue, bark);
    }

    private static IReadOnlyDictionary<byte, string> ParseByteEnumMap(JsonElement element, string section)
    {
        var result = new Dictionary<byte, string>();
        foreach (var prop in element.EnumerateObject())
        {
            if (!byte.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key))
            {
                throw new AIManifestException($"Key '{prop.Name}' in '{section}' must be an integer between 0 and 255.");
            }

            var name = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new AIManifestException($"Entry '{prop.Name}' in '{section}' must map to a non-empty string name.");
            }

            result[key] = name;
        }

        return result;
    }

    private static IReadOnlyDictionary<long, string> ParseEnumValues(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new AIManifestException($"enumValues at '{path}' must be a JSON object.");
        }

        var map = new Dictionary<long, string>();
        foreach (var prop in element.EnumerateObject())
        {
            if (!long.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
            {
                throw new AIManifestException($"Enum key '{prop.Name}' at '{path}' is not a valid integer.");
            }

            var memberName = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
            if (string.IsNullOrWhiteSpace(memberName))
            {
                throw new AIManifestException($"Enum value for key '{prop.Name}' at '{path}' must be a non-empty string.");
            }

            map[numeric] = memberName;
        }

        return map;
    }

    private static int WireTypeByteSize(string wireType, string path) => wireType switch
    {
        "u8" or "i8" or "bool" => 1,
        "u16" or "i16" => 2,
        _ => throw new AIManifestException($"Unsupported wireType '{wireType}' at '{path}'."),
    };

    private static JsonElement RequireObject(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Object)
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a JSON object.");
        }

        return child;
    }

    private static JsonElement RequireArray(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Array)
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a JSON array.");
        }

        return child;
    }

    private static string RequireNonEmptyString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.String)
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a string.");
        }

        var value = child.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' cannot be empty.");
        }

        return value;
    }

    private static string RequireStringAllowWhitespace(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.String)
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a string.");
        }

        return child.GetString() ?? string.Empty;
    }

    private static string? OptionalString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (child.ValueKind != JsonValueKind.String)
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a string when present.");
        }

        return child.GetString();
    }

    private static int RequireInt(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Number || !child.TryGetInt32(out var value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a 32-bit integer.");
        }

        return value;
    }

    private static int? OptionalInt(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (child.ValueKind != JsonValueKind.Number || !child.TryGetInt32(out var value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a 32-bit integer when present.");
        }

        return value;
    }

    private static ushort RequireUInt16(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Number || !child.TryGetUInt16(out var value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a 16-bit unsigned integer.");
        }

        return value;
    }

    private static ushort? OptionalUInt16(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (child.ValueKind != JsonValueKind.Number || !child.TryGetUInt16(out var value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a 16-bit unsigned integer when present.");
        }

        return value;
    }

    private static byte RequireByte(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind != JsonValueKind.Number || !child.TryGetByte(out var value))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be an unsigned byte (0..255).");
        }

        return value;
    }

    private static bool? OptionalBool(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var child) || child.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (child.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new AIManifestException($"Manifest property '{propertyName}' must be a boolean when present.");
        }

        return child.GetBoolean();
    }
}
