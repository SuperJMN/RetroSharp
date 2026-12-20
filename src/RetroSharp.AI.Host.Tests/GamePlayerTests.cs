namespace RetroSharp.AI.Host.Tests;

using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Xunit;

public sealed class GamePlayerTests
{
    [Fact]
    public void GamePlayer_places_the_hero_and_reads_the_hero_companion_and_room_by_the_manifests_perception_fields()
    {
        var manifest = TestFixtures.LoadEmberManifest(includePerception: true, includeFacing: true, includeMemory: true);
        var ram = new byte[65536];
        var player = new GamePlayer(manifest, address => ram[address], (address, value) => ram[address] = value);

        player.PlaceHero(320, -12, "Right");
        BinaryPrimitives.WriteInt16LittleEndian(ram.AsSpan(TestFixtures.CompanionXAddress), 256);
        BinaryPrimitives.WriteInt16LittleEndian(ram.AsSpan(TestFixtures.CompanionYAddress), 272);
        ram[TestFixtures.PlayerRoomAddress] = 1;

        Assert.Equal((320, -12), player.Hero);
        Assert.Equal(2, ram[TestFixtures.PlayerFacingAddress]);
        Assert.Equal((256, 272), player.Companion);
        Assert.Equal("Mill", player.Room);

        ram[TestFixtures.PlayerRoomAddress] = 99;
        Assert.Equal("99", player.Room);

        Assert.Throws<InvalidDataException>(() => player.PlaceHero(0, 0, "North"));
    }

    [Fact]
    public void GamePlayer_decodes_and_writes_signed_and_unsigned_scalar_wire_types()
    {
        var root = JsonNode.Parse(TestFixtures.FullManifestJson(includeUi: false))!.AsObject();
        root["perception"] = JsonNode.Parse($$"""
        {
          "player": {
            "x": { "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": {{TestFixtures.HeroScoreAddress}}, "size": 2 },
            "y": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "WRAM", "address": {{TestFixtures.HeroDeltaAddress}}, "size": 1 },
            "room": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{TestFixtures.HeroFacingAddress}}, "size": 1 }
          },
          "companion": {
            "x": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{TestFixtures.HeroHpAddress}}, "size": 1 },
            "y": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{TestFixtures.HeroXAddress}}, "size": 2 },
            "room": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{TestFixtures.HeroFacingAddress}}, "size": 1 }
          }
        }
        """);

        var manifest = AIManifestLoader.LoadFromJson(root.ToJsonString());
        var ram = new byte[65536];
        var player = new GamePlayer(manifest, address => ram[address], (address, value) => ram[address] = value);

        player.Set(["hero", "score"], 50000);
        player.Set(["hero", "delta"], -42);
        player.Set(["hero", "hp"], 200);
        player.Set(["hero", "pos", "x"], -320);

        Assert.Equal((50000, -42), player.Hero);
        Assert.Equal((200, -320), player.Companion);
    }

    [Fact]
    public void GamePlayer_reads_and_writes_placed_actors_with_explicit_and_omitted_stride()
    {
        var root = JsonNode.Parse(TestFixtures.FullManifestJson(includeUi: false))!.AsObject();
        root["placed"] = JsonNode.Parse("""
        [
          {
            "resource": "foes",
            "name": "Slime",
            "x": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49921, "size": 2, "length": 2, "stride": 8 },
            "y": { "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 49923, "size": 2, "length": 2, "stride": 8 },
            "active": { "kind": "scalar", "type": "bool", "wireType": "bool", "region": "WRAM", "address": 49925, "size": 1, "length": 2, "stride": 8 },
            "when": [
              { "tag": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 49920, "size": 1, "length": 2, "stride": 8 }, "value": 2 }
            ]
          },
          {
            "resource": "bats",
            "name": "Bat",
            "x": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 49984, "size": 2, "length": 2 },
            "y": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "WRAM", "address": 49988, "size": 1, "length": 2 },
            "active": { "kind": "scalar", "type": "bool", "wireType": "bool", "region": "WRAM", "address": 49990, "size": 1, "length": 2 }
          },
          {
            "resource": "chief",
            "name": "Chief",
            "x": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 50016, "size": 2 },
            "y": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": 50018, "size": 2 },
            "active": { "kind": "scalar", "type": "bool", "wireType": "bool", "region": "WRAM", "address": 50020, "size": 1 }
          }
        ]
        """);

        var manifest = AIManifestLoader.LoadFromJson(root.ToJsonString());
        var (aosActor, packedActor, chiefActor) = (manifest.Placed![0], manifest.Placed[1], manifest.Placed[2]);
        var ram = new byte[65536];
        var player = new GamePlayer(manifest, address => ram[address], (address, value) => ram[address] = value);

        // Slot 0 of aosActor has wrong tag (1); slot 1 has matching tag (2) and non-zero active (5).
        ram[49920] = 1;
        ram[49925] = 1;
        ram[49928] = 2;
        ram[49933] = 5;
        player.Put(aosActor, slot: 1, x: -24, y: 40000);

        // Slot 0 of packedActor is inactive; slot 1 is active (omitted stride defaults to Size).
        ram[49990] = 0;
        ram[49991] = 1;
        player.Put(packedActor, slot: 1, x: 310, y: -18);

        // Standalone chief is active.
        ram[50020] = 1;
        player.Put(chiefActor, slot: 0, x: 500, y: -64);

        Assert.Equal([(aosActor, 1), (packedActor, 1), (chiefActor, 0)], player.LiveActors().ToList());
        Assert.Equal((-24, 40000), player.At(aosActor, 1));
        Assert.Equal((310, -18), player.At(packedActor, 1));
        Assert.Equal((500, -64), player.At(chiefActor, 0));
    }

    [Fact]
    public void GamePlayer_rejects_non_scalar_writes_and_array_address_overflow()
    {
        var root = JsonNode.Parse(TestFixtures.FullManifestJson(includeUi: false))!.AsObject();
        root["placed"] = JsonNode.Parse("""
        [
          {
            "resource": "edge",
            "name": "Edge",
            "x": { "kind": "scalar", "type": "u16", "wireType": "u16", "region": "WRAM", "address": 65534, "size": 2, "length": 2, "stride": 4 },
            "y": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": 50176, "size": 1, "length": 2, "stride": 1 },
            "active": { "kind": "scalar", "type": "bool", "wireType": "bool", "region": "WRAM", "address": 50178, "size": 1, "length": 2, "stride": 1 }
          }
        ]
        """);

        var manifest = AIManifestLoader.LoadFromJson(root.ToJsonString());
        var overflowActor = manifest.Placed![0];
        var ram = new byte[65536];
        var player = new GamePlayer(manifest, address => ram[address], (address, value) => ram[address] = value);

        Assert.Throws<AIManifestException>(() => player.Set(["hero"], 1));
        Assert.Throws<AIManifestException>(() => _ = player.At(overflowActor, slot: 1));
        Assert.Throws<AIManifestException>(() => player.Put(overflowActor, slot: 1, x: 1, y: 1));
    }
}
