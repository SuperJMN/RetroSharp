namespace RetroSharp.AI.Host.Tests;

using Xunit;

public sealed class AIStateReaderTests
{
    [Fact]
    public async Task ReadStateAsync_decodes_scalars_enums_nested_structs_soa_arrays_and_active_union_cases()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);

        // Hero struct: pos=(-320, 480), hp=12, delta=-42, score=50000, alive=true, facing=West(3), mood=Angry(-1)
        ram.WriteUInt16(TestFixtures.HeroXAddress, unchecked((ushort)(short)-320));
        ram.WriteUInt16(TestFixtures.HeroYAddress, 480);
        ram.WriteByte(TestFixtures.HeroHpAddress, 12);
        ram.WriteByte(TestFixtures.HeroDeltaAddress, unchecked((byte)(sbyte)-42));
        ram.WriteUInt16(TestFixtures.HeroScoreAddress, 50000);
        ram.WriteByte(TestFixtures.HeroAliveAddress, 1);
        ram.WriteByte(TestFixtures.HeroFacingAddress, 3);
        ram.WriteUInt16(TestFixtures.HeroMoodAddress, unchecked((ushort)(short)-1));

        // Foes ActorSlots<Foe, 3> (SoA layout):
        // slot 0: EmptyFoe (tag 0) — garbage in inactive Slime/Bat fields must be ignored!
        ram.WriteByte(TestFixtures.FoesTagBase, 0);
        ram.WriteByte(TestFixtures.FoesSlimeHpBase, 99);
        // slot 1: Slime (tag 1, x=-16, hp=4)
        ram.WriteByte((ushort)(TestFixtures.FoesTagBase + 1), 1);
        ram.WriteUInt16((ushort)(TestFixtures.FoesSlimeXBase + 2), unchecked((ushort)(short)-16));
        ram.WriteByte((ushort)(TestFixtures.FoesSlimeHpBase + 1), 4);
        // slot 2: Bat (tag 2, speed=7)
        ram.WriteByte((ushort)(TestFixtures.FoesTagBase + 2), 2);
        ram.WriteByte((ushort)(TestFixtures.FoesBatSpeedBase + 2), 7);

        // Secondary region (SRAM) scalar
        ram.WriteUInt16(TestFixtures.SecondaryRegionCounterAddress, 0x1234);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var state = await session.ReadStateAsync();

        var hero = Assert.IsType<AIStructValue>(state.Resources["hero"]);
        var pos = Assert.IsType<AIStructValue>(hero.Fields["pos"]);
        Assert.Equal(-320L, Assert.IsType<AIScalarValue>(pos.Fields["x"]).RawValue);
        Assert.Equal(480L, Assert.IsType<AIScalarValue>(pos.Fields["y"]).RawValue);
        Assert.Equal(12L, Assert.IsType<AIScalarValue>(hero.Fields["hp"]).RawValue);
        Assert.Equal(-42L, Assert.IsType<AIScalarValue>(hero.Fields["delta"]).RawValue);
        Assert.Equal(50000L, Assert.IsType<AIScalarValue>(hero.Fields["score"]).RawValue);
        Assert.True(Assert.IsType<AIScalarValue>(hero.Fields["alive"]).BoolValue);

        var facing = Assert.IsType<AIScalarValue>(hero.Fields["facing"]);
        Assert.Equal(3L, facing.RawValue);
        Assert.Equal("West", facing.EnumName);

        var mood = Assert.IsType<AIScalarValue>(hero.Fields["mood"]);
        Assert.Equal(-1L, mood.RawValue);
        Assert.Equal("Angry", mood.EnumName);

        var foes = Assert.IsType<AIStructValue>(state.Resources["foes"]);
        var slots = Assert.IsType<AIArrayValue>(foes.Fields["slots"]);
        Assert.Equal(3, slots.Elements.Count);

        var slot0 = Assert.IsType<AIUnionValue>(slots.Elements[0]);
        Assert.Equal((byte)0, slot0.Tag);
        Assert.Equal("EmptyFoe", slot0.ActiveCaseType);
        Assert.Empty(Assert.IsType<AIStructValue>(slot0.Payload).Fields);

        var slot1 = Assert.IsType<AIUnionValue>(slots.Elements[1]);
        Assert.Equal((byte)1, slot1.Tag);
        Assert.Equal("Slime", slot1.ActiveCaseType);
        var slime1 = Assert.IsType<AIStructValue>(slot1.Payload);
        Assert.Equal(-16L, Assert.IsType<AIScalarValue>(slime1.Fields["x"]).RawValue);
        Assert.Equal(4L, Assert.IsType<AIScalarValue>(slime1.Fields["hp"]).RawValue);
        Assert.False(slime1.Fields.ContainsKey("speed"));

        var slot2 = Assert.IsType<AIUnionValue>(slots.Elements[2]);
        Assert.Equal((byte)2, slot2.Tag);
        Assert.Equal("Bat", slot2.ActiveCaseType);
        var bat2 = Assert.IsType<AIStructValue>(slot2.Payload);
        Assert.Equal(7L, Assert.IsType<AIScalarValue>(bat2.Fields["speed"]).RawValue);
        Assert.False(bat2.Fields.ContainsKey("hp"));

        var counter = Assert.IsType<AIScalarValue>(state.Resources["sramCounter"]);
        Assert.Equal(0x1234L, counter.RawValue);

        // JSON projection surfaces enum names, booleans, signed ints, and active union cases cleanly
        var json = state.ToJsonNode();
        Assert.Equal("West", json["hero"]!["facing"]!.GetValue<string>());
        Assert.Equal("Angry", json["hero"]!["mood"]!.GetValue<string>());
        Assert.Equal(-320, json["hero"]!["pos"]!["x"]!.GetValue<int>());
        Assert.Equal("Slime", json["foes"]!["slots"]![1]!["case"]!.GetValue<string>());
        Assert.Equal(4, json["foes"]!["slots"]![1]!["value"]!["hp"]!.GetValue<int>());
    }

    [Fact]
    public async Task ReadStateAsync_batches_contiguous_reads_within_each_region_and_never_crosses_regions()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());

        // Reading "hero" alone (8 scalar leaves spanning 12 contiguous bytes in WRAM) must batch into 1 read
        await session.ReadResourceAsync("hero");
        Assert.Equal(1, ram.ReadCallCount);

        // Reading all resources spans WRAM (0xC100..0xC12F) and SRAM (0xA000..0xA001):
        // WRAM has gap 0xC10C..0xC120 (20 bytes > default 16-byte coalesce gap -> 2 WRAM reads + 1 SRAM read = 3 reads total, never merging SRAM and WRAM)
        ram.ResetReadCount();
        await session.ReadStateAsync();
        Assert.Equal(3, ram.ReadCallCount);
    }

    [Fact]
    public async Task ReadResourceAsync_handles_unknown_enum_and_unknown_union_tag_without_throwing()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();

        ram.WriteByte(TestFixtures.HeroFacingAddress, 99);
        ram.WriteByte(TestFixtures.FoesTagBase, 77);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var hero = Assert.IsType<AIStructValue>(await session.ReadResourceAsync("hero"));
        var facing = Assert.IsType<AIScalarValue>(hero.Fields["facing"]);
        Assert.Equal(99L, facing.RawValue);
        Assert.Null(facing.EnumName);

        var foes = Assert.IsType<AIStructValue>(await session.ReadResourceAsync("foes"));
        var slot0 = Assert.IsType<AIUnionValue>(Assert.IsType<AIArrayValue>(foes.Fields["slots"]).Elements[0]);
        Assert.Equal((byte)77, slot0.Tag);
        Assert.Null(slot0.ActiveCaseType);
        Assert.Null(slot0.Payload);
    }

    [Fact]
    public async Task ReadResourceAsync_decodes_aos_struct_array_using_per_leaf_stride()
    {
        var json = TestFixtures.FullManifestJson(includeUi: false);
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        root["resources"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("""
        {
          "name": "waypoints",
          "readOnly": true,
          "storage": {
            "kind": "array",
            "type": "Pos[2]",
            "region": "WRAM",
            "address": 49664,
            "size": 8,
            "length": 2,
            "stride": 4,
            "element": {
              "kind": "struct",
              "type": "Pos",
              "region": "WRAM",
              "address": 49664,
              "size": 4,
              "length": 2,
              "stride": 4,
              "fields": [
                { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49664, "size": 2, "length": 2, "stride": 4 } },
                { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49666, "size": 2, "length": 2, "stride": 4 } }
              ]
            }
          }
        }
        """));

        var manifest = AIManifestLoader.LoadFromJson(root.ToJsonString());
        await using var ram = new InMemoryEmulatorTransport();
        ram.WriteUInt16(0xC200, 100);
        ram.WriteUInt16(0xC202, 200);
        ram.WriteUInt16(0xC204, unchecked((ushort)(short)-50));
        ram.WriteUInt16(0xC206, 300);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var arr = Assert.IsType<AIArrayValue>(await session.ReadResourceAsync("waypoints"));
        Assert.Equal(2, arr.Elements.Count);
        Assert.Equal(100L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(arr.Elements[0]).Fields["x"]).RawValue);
        Assert.Equal(200L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(arr.Elements[0]).Fields["y"]).RawValue);
        Assert.Equal(-50L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(arr.Elements[1]).Fields["x"]).RawValue);
        Assert.Equal(300L, Assert.IsType<AIScalarValue>(Assert.IsType<AIStructValue>(arr.Elements[1]).Fields["y"]).RawValue);
    }
}
