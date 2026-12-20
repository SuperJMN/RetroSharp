namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

public sealed class AIManifestLoaderTests
{
    [Fact]
    public void LoadFromJson_parses_full_v1_manifest_including_optional_ui()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true));

        Assert.Equal("1.0", manifest.SchemaVersion);
        Assert.Equal("gb", manifest.Target);
        Assert.Equal("ember.gb", manifest.RomFileName);
        Assert.Equal("little", manifest.Endianness);
        Assert.Equal(16, manifest.AddressSpace.WidthBits);
        Assert.Equal(2, manifest.AddressSpace.Regions.Count);
        Assert.Equal((ushort)0xC000, manifest.GetRegion("WRAM").BusStart);
        Assert.Equal(8192, manifest.GetRegion("WRAM").Size);

        Assert.Equal((byte)0xA1, manifest.Protocol.Magic);
        Assert.Equal((byte)1, manifest.Protocol.ProtocolVersion);
        Assert.Equal(TestFixtures.BuildId, manifest.Protocol.BuildId);
        Assert.Equal(TestFixtures.MailboxAddress, manifest.Protocol.MailboxAddress);
        Assert.Equal(57, manifest.Protocol.MailboxSize);
        Assert.Equal(180, manifest.Protocol.HeartbeatTimeoutFrames);
        Assert.Equal(8, manifest.Protocol.Fields.EventCapacity);
        Assert.Equal(3, manifest.Protocol.Fields.EventStride);
        Assert.Equal(16, manifest.Protocol.Fields.CmdArgsCapacity);

        Assert.Equal(3, manifest.Resources.Count);
        Assert.Single(manifest.Actors);
        Assert.Equal(2, manifest.Actors[0].Tools.Count);
        Assert.Equal("HeroDied", manifest.Events[2]);
        Assert.Equal(new byte[] { 3 }, manifest.NewGameEvents);
        Assert.Equal(2, manifest.Assets.Scenes.Count);
        Assert.Single(manifest.Assets.Fonts);
        Assert.Equal(2, manifest.Prompts.Count);

        Assert.NotNull(manifest.Ui);
        Assert.NotNull(manifest.Ui.Dialogue);
        Assert.Equal(3, manifest.Ui.Dialogue.Rows);
        Assert.Equal(18, manifest.Ui.Dialogue.Cols);
        Assert.Equal(17, manifest.Ui.Dialogue.OptionChars);
        Assert.Equal((byte)255, manifest.Ui.Dialogue.RequestKinds.ViewSwapMenuArg);
        Assert.Equal((byte)3, manifest.Ui.Dialogue.RequestKinds.ViewSwap);
        Assert.Equal((byte)0, manifest.Ui.Dialogue.ViewKinds.Page);
        Assert.Equal((byte)1, manifest.Ui.Dialogue.ViewKinds.Menu);
        Assert.Equal((byte)3, manifest.Ui.Dialogue.ProactiveResultCodes.Superseded);
        Assert.Equal([TestFixtures.DlgRow0Address, TestFixtures.DlgRow1Address, TestFixtures.DlgRow2Address], manifest.Ui.Dialogue.Fields.Rows);
        Assert.NotNull(manifest.Ui.Bark);
        Assert.Equal(18, manifest.Ui.Bark.Cols);
        Assert.Equal(60, manifest.Ui.Bark.MaxChars);
        Assert.Equal(1, manifest.Ui.Bark.HudRow);
        Assert.Equal(TestFixtures.BarkDurationAddress, manifest.Ui.Bark.Fields.BarkDuration);
        Assert.Equal(TestFixtures.BarkFramesAddress, manifest.Ui.Bark.Fields.BarkFrames);
    }

    [Fact]
    public void LoadFromJson_accepts_manifest_without_optional_ui_section()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false));

        Assert.Null(manifest.Ui);
        Assert.Equal(3, manifest.Resources.Count);
    }

    [Fact]
    public void LoadFromFile_reads_and_parses_manifest_from_disk()
    {
        var dir = Directory.CreateTempSubdirectory("retrosharp-ai-host-manifest-");
        try
        {
            var manifestPath = Path.Combine(dir.FullName, AIGameBundle.ManifestFileName);
            File.WriteAllText(manifestPath, TestFixtures.FullManifestJson(includeUi: false));

            var manifest = AIManifestLoader.LoadFromFile(manifestPath);

            Assert.Equal("ember.gb", manifest.RomFileName);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("{ not valid json", "JSON")]
    [InlineData("[]", "object")]
    public void LoadFromJson_rejects_malformed_json(string raw, string expectedFragment)
    {
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(raw));
        Assert.Contains(expectedFragment, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_rejects_unsupported_schema_version()
    {
        var mutated = MutateManifest(root => root["schemaVersion"] = "2.0");
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("schemaVersion", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("\"300\"")]
    [InlineData("3")]
    public void LoadFromJson_rejects_a_new_game_event_that_is_not_a_byte_id_string(string id)
    {
        var mutated = MutateManifest(root => root["newGameEvents"] = JsonNode.Parse($"[{id}]"));
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("newGameEvents", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_reads_where_the_player_is_and_rejects_a_position_that_is_not_a_scalar()
    {
        var x = """{ "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49408, "size": 2 }""";
        var room = """{ "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49344, "size": 1 }""";
        var aggregate = """{ "kind": "struct", "type": "Pos", "region": "WRAM", "address": 49408, "size": 0, "fields": [] }""";
        var declared = MutateManifest(root => root["perception"] = JsonNode.Parse($$"""{ "player": { "x": {{x}}, "y": {{x}}, "room": {{room}} } }"""));
        var invalid = MutateManifest(root => root["perception"] = JsonNode.Parse($$"""{ "player": { "x": {{aggregate}}, "y": {{x}}, "room": {{room}} } }"""));

        var perception = AIManifestLoader.LoadFromJson(declared).Perception;
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(invalid));

        Assert.Equal((ushort)49344, perception!.Player.Room.Address);
        Assert.Null(perception.Companion);
        Assert.Contains("perception.player.x", ex.Message, StringComparison.Ordinal);
    }

    // The placed actors (#4463): each its resource, its name, the scalars of its position and of whether it is live, and
    // the union cases it lies in; leaves of one array have one length.
    [Fact]
    public void LoadFromJson_reads_the_placed_actors_and_rejects_leaves_it_cannot_read_slot_by_slot()
    {
        string Leaf(int address, string type, int? length)
        {
            var slots = length is null ? string.Empty : $", \"length\": {length}, \"stride\": 8";
            return $$"""{ "kind": "scalar", "type": "{{type}}", "wireType": "{{type}}", "region": "WRAM", "address": {{address}}, "size": {{(type == "i16" ? 2 : 1)}}{{slots}} }""";
        }

        string Placed(string y, string tag) => MutateManifest(root => root["placed"] = JsonNode.Parse($$"""
            [
              { "resource": "foes", "name": "Bat", "x": {{Leaf(54273, "i16", 3)}}, "y": {{y}}, "active": {{Leaf(54277, "bool", 3)}}, "when": [{ "tag": {{tag}}, "value": 1 }] },
              { "resource": "chief", "name": "Chief", "x": {{Leaf(54336, "i16", null)}}, "y": {{Leaf(54338, "i16", null)}}, "active": {{Leaf(54340, "bool", null)}} }
            ]
            """));
        var aggregate = """{ "kind": "struct", "type": "Pos", "region": "WRAM", "address": 54275, "size": 0, "fields": [] }""";

        var placed = AIManifestLoader.LoadFromJson(Placed(Leaf(54275, "i16", 3), Leaf(54272, "u8", 3))).Placed!;
        var notScalar = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(Placed(aggregate, Leaf(54272, "u8", 3))));
        var oneSlot = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(Placed(Leaf(54275, "i16", null), Leaf(54272, "u8", 3))));
        var shortTag = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(Placed(Leaf(54275, "i16", 3), Leaf(54272, "u8", 2))));

        Assert.Equal(["foes Bat", "chief Chief"], placed.Select(actor => $"{actor.Resource} {actor.Name}"));
        var (bat, chief) = (placed[0], placed[1]);
        Assert.Equal(((ushort)54273, (ushort)54275, (ushort)54277, 3, 8), (bat.X.Address!.Value, bat.Y.Address!.Value, bat.Active.Address!.Value, bat.X.Length!.Value, bat.Y.Stride!.Value));
        Assert.Equal(((ushort)54272, 1L), (Assert.Single(bat.When).Tag.Address!.Value, bat.When[0].Value));
        Assert.Equal((null, 0), (chief.X.Length, chief.When.Count));
        Assert.Null(AIManifestLoader.LoadFromJson(MutateManifest(_ => { })).Placed);
        Assert.Contains("'placed[0].y' must be a scalar, not a Pos", notScalar.Message, StringComparison.Ordinal);
        Assert.Equal("'placed[0]' (Bat of 'foes') must give its x, y, active and tags one length, the array's they lie in, not 3, none.", oneSlot.Message);
        Assert.Equal("'placed[0]' (Bat of 'foes') must give its x, y, active and tags one length, the array's they lie in, not 3, 2.", shortTag.Message);
    }

    [Fact]
    public void LoadFromJson_reads_the_players_facing_and_his_body_size()
    {
        var mutated = WithFacing("""{ "0": "Down", "1": "Up", "2": "Right", "3": "Left", "4": "None" }""", width: 16);

        var facing = AIManifestLoader.LoadFromJson(mutated).Perception!.Player.Facing!;

        Assert.Equal(((ushort?)49345, 16, 24), (facing.Storage.Address, facing.Width, facing.Height));
    }

    [Theory]
    [InlineData("""{ "0": "North", "1": "South", "2": "Left", "3": "Right" }""", 16, "without Up, Down")]
    [InlineData("""{ "0": "Down", "1": "Up", "2": "Right", "3": "Left" }""", 0, "perception.player.facing.width")]
    public void LoadFromJson_rejects_a_facing_the_host_cannot_read(string labels, int width, string error)
    {
        var mutated = WithFacing(labels, width);

        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));

        Assert.Contains(error, ex.Message, StringComparison.Ordinal);
    }

    private static string WithFacing(string labels, int width)
    {
        var x = """{ "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49408, "size": 2 }""";
        var room = """{ "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49344, "size": 1 }""";
        var facing = $$"""{ "storage": { "kind": "scalar", "type": "Facing", "wireType": "u8", "region": "WRAM", "address": 49345, "size": 1, "enumValues": {{labels}} }, "width": {{width}}, "height": 24 }""";
        return MutateManifest(root => root["perception"] = JsonNode.Parse($$"""{ "player": { "x": {{x}}, "y": {{x}}, "room": {{room}}, "facing": {{facing}} } }"""));
    }

    [Fact]
    public void LoadFromJson_reads_the_tile_changes_and_the_active_scene()
    {
        var mutated = MutateManifest(root => root["world"] = JsonNode.Parse(
            $$"""{ "tileChanges": {{TestFixtures.TileChangesJson(49920, ["grass"])}}, "activeScene": {{TestFixtures.ActiveSceneJson(49919, [("World", 1), ("Entry", 2)])}} }"""));

        var world = AIManifestLoader.LoadFromJson(mutated).World!;

        Assert.Equal((ushort)49920, world.TileChanges!.Address);
        Assert.Equal((ushort)49919, world.ActiveScene!.Address);
        Assert.Equal("Entry", world.ActiveScene.EnumValues[2]);
    }

    [Theory]
    [InlineData("""{ "kind": "scalar", "type": "SceneAsset", "wireType": "u8", "region": "WRAM", "address": 49919, "size": 1, "enumValues": { "1": "Cave" } }""", "'Cave'")]
    [InlineData("""{ "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49919, "size": 2 }""", "'world.activeScene' must be a byte")]
    public void LoadFromJson_rejects_an_active_scene_it_cannot_read(string storage, string refused)
    {
        var mutated = MutateManifest(root => root["world"] = new JsonObject { ["activeScene"] = JsonNode.Parse(storage) });

        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));

        Assert.Contains(refused, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.scene", """{ "kind": "constant", "type": "SceneAsset", "value": 3, "enumValues": { "3": "Cave" } }""", "'Cave'")]
    [InlineData("0.mask", """{ "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49930, "size": 1 }""", "'world.collectibles.0.mask' must be a constant")]
    [InlineData("0.taken", """{ "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49930, "size": 2 }""", "'world.collectibles.0.taken' must be a byte")]
    public void LoadFromJson_rejects_collectible_bits_it_cannot_read(string field, string storage, string refused)
    {
        var collectibles = JsonNode.Parse(TestFixtures.CollectiblesJson(49930, (("World", 0), 3, 4, "grass", 0)))!.AsObject();
        FieldOf(collectibles, field)["storage"] = JsonNode.Parse(storage);

        var mutated = MutateManifest(root => root["world"] = new JsonObject { ["collectibles"] = collectibles });

        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));

        Assert.Contains(refused, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("count", """{ "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49920, "size": 2 }""", "'world.tileChanges.count' must be a byte")]
    [InlineData("changes", """{ "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49921, "size": 1 }""", "'world.tileChanges.changes' must be an array of structs")]
    [InlineData("changes.row", """{ "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49922, "size": 2 }""", "'world.tileChanges.changes[].row' must be a byte")]
    public void LoadFromJson_rejects_tile_changes_it_cannot_read(string field, string storage, string refused)
    {
        var list = JsonNode.Parse(TestFixtures.TileChangesJson(49920, ["grass"]))!.AsObject();
        FieldOf(list, field)["storage"] = JsonNode.Parse(storage);

        var mutated = MutateManifest(root => root["world"] = new JsonObject { ["tileChanges"] = list });

        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));

        Assert.Contains(refused, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.scene", """{ "kind": "constant", "type": "SceneAsset", "value": 3, "enumValues": { "3": "Cave" } }""", "'Cave'")]
    [InlineData("0.column", """{ "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49930, "size": 1 }""", "'world.memory.0.column' must be a constant")]
    [InlineData("0.tile", """{ "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49930, "size": 2 }""", "'world.memory.0.tile' must be a byte")]
    public void LoadFromJson_rejects_a_memory_it_cannot_read(string field, string storage, string refused)
    {
        var memory = JsonNode.Parse(TestFixtures.MemoryJson(49930, ["grass"], ("World", 0, 3, 4)))!.AsObject();
        FieldOf(memory, field)["storage"] = JsonNode.Parse(storage);

        var mutated = MutateManifest(root => root["world"] = new JsonObject { ["memory"] = memory });

        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));

        Assert.Contains(refused, ex.Message, StringComparison.Ordinal);
    }

    // The field of a storage node a dotted path names, an array's field naming its element's.
    private static JsonNode FieldOf(JsonNode node, string path) =>
        path.Split('.').Aggregate(node, (parent, name) =>
            ((parent["fields"] ?? parent["storage"]!["fields"] ?? parent["storage"]!["element"]!["fields"])!.AsArray()).Single(field => (string?)field!["name"] == name)!);

    [Fact]
    public void LoadFromJson_rejects_non_little_endianness()
    {
        var mutated = MutateManifest(root => root["endianness"] = "big");
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("endianness", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_rejects_zero_build_id()
    {
        var mutated = MutateManifest(root => root["protocol"]!["buildId"] = 0);
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("buildId", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_rejects_unknown_protocol_region()
    {
        var mutated = MutateManifest(root => root["protocol"]!["region"] = "NONEXISTENT");
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("NONEXISTENT", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_protocol_field_outside_mailbox_bounds()
    {
        var mutated = MutateManifest(root => root["protocol"]!["fields"]!["eventHead"] = 0xC050);
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("eventHead", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_duplicate_resource_names()
    {
        var mutated = MutateManifest(root =>
        {
            var resources = root["resources"]!.AsArray();
            resources.Add(resources[0]!.DeepClone());
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("hero", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_scalar_wire_type_size_mismatch()
    {
        var mutated = MutateManifest(root =>
        {
            root["resources"]![2]!["storage"]!["size"] = 1; // u16 must be 2 bytes
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("u16", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_duplicate_tool_action_ids()
    {
        var mutated = MutateManifest(root =>
        {
            root["actors"]![0]!["tools"]![1]!["actionId"] = 1;
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("actionId", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_rejects_overlapping_tool_parameters()
    {
        var mutated = MutateManifest(root =>
        {
            root["actors"]![0]!["tools"]![1]!["parameters"]![1]!["offset"] = 1; // overlaps u16 at offset 0..1
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("overlap", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_rejects_event_id_outside_byte_range()
    {
        var mutated = MutateManifest(root =>
        {
            root["events"]!.AsObject()["300"] = "TooBig";
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("300", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_dialogue_ui_row_count_mismatch()
    {
        var mutated = MutateManifest(root =>
        {
            root["ui"]!["dialogue"]!["rows"] = 4; // only 3 row addresses provided
        });
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("rows", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_non_power_of_two_event_capacity()
    {
        var mutated = MutateManifest(root => root["protocol"]!["fields"]!["eventCapacity"] = 6);
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("eventCapacity", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromJson_rejects_ui_field_outside_mailbox_bounds()
    {
        var mutated = MutateManifest(root => root["ui"]!["bark"]!["fields"]!["barkText"] = 0xE000);
        var ex = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
        Assert.Contains("barkText", ex.Message, StringComparison.Ordinal);

        // Missing or invalid ui.bark.maxChars (or maxChars < cols, or barkText extending past mailboxSize) is rejected.
        var missingMaxChars = MutateManifest(root => root["ui"]!["bark"]!.AsObject().Remove("maxChars"));
        Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(missingMaxChars));

        var smallerMaxChars = MutateManifest(root => root["ui"]!["bark"]!["maxChars"] = 17);
        var smallEx = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(smallerMaxChars));
        Assert.Contains("maxChars", smallEx.Message, StringComparison.Ordinal);

        var shortMailbox = MutateManifest(root => root["ui"]!["bark"]!["mailboxSize"] = 23);
        var shortEx = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(shortMailbox));
        Assert.Contains("barkText", shortEx.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("font")]
    [InlineData("characters")]
    [InlineData("region")]
    [InlineData("optionChars")]
    [InlineData("maxOptions")]
    [InlineData("requestKinds")]
    [InlineData("viewKinds")]
    [InlineData("proactiveResultCodes")]
    public void LoadFromJson_rejects_missing_required_dialogue_ui_metadata_without_guessing(string property)
    {
        var mutated = MutateManifest(root => root["ui"]!["dialogue"]!.AsObject().Remove(property));
        Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(mutated));
    }

    private static string MutateManifest(Action<JsonObject> mutate)
    {
        var root = JsonNode.Parse(TestFixtures.FullManifestJson(includeUi: true))!.AsObject();
        mutate(root);
        return root.ToJsonString();
    }
}
