namespace RetroSharp.Sdk.Frontend.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestSupport;
using Xunit;

public sealed class LogicalTiledMapImporterTests : IDisposable
{
    private readonly string directory = TestTemp.NewDirectory("logical-tiled").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void Load_resolves_geometry_world_references_and_collision_flags_without_pixels()
    {
        var path = Path.Combine(directory, "level.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 3,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 16, "columns": 4 } ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 3, "data": [0, 0, 5, 0, 0, 9] },
            { "type": "tilelayer", "name": "collision", "width": 2, "height": 3, "data": [0, 0, 1, 0, 0, 1] }
          ]
        }
        """);

        var map = LogicalTiledMapImporter.Load(path);

        Assert.Equal(2, map.Geometry.SourceWidth);
        Assert.Equal(3, map.Geometry.SourceHeight);
        Assert.Equal(1, map.Geometry.TileScaleX);
        Assert.Equal(1, map.Geometry.TileScaleY);
        Assert.Equal(2, map.Geometry.Width);
        Assert.Equal(2, map.Geometry.Height);
        Assert.Equal(0, map.Geometry.StreamY);
        Assert.Equal(1, map.Geometry.WorldY);
        Assert.Equal(2, map.Geometry.WorldHeight);

        // The neutral map keeps source-tile GID references, not lowered tile ids.
        Assert.Equal(new uint[] { 0, 0, 5, 0, 0, 9 }, map.WorldGids);
        // A layer says nothing of its place: it is shown, where the map is, and moves with the camera.
        var scene = Assert.Single(map.Layers);
        Assert.Same(map.Scene, scene);
        Assert.Equal((1, "scene", true, 0d, 0d, 1d, 1d), (scene.Id, scene.Name, scene.Visible, scene.OffsetX, scene.OffsetY, scene.ParallaxX, scene.ParallaxY));
        Assert.Equal((0d, 0d), map.ParallaxOrigin);
        Assert.False(map.HasOtherLayers);
        Assert.Null(map.BackgroundColor);

        // Collision flags are resolved for the expanded world slice (source rows 1 and 2).
        Assert.Equal(
            new[] { WorldTileFlags.Solid, WorldTileFlags.Empty, WorldTileFlags.Empty, WorldTileFlags.Solid },
            map.WorldFlags);
    }

    [Fact]
    public void Load_reads_actor_spawns_from_object_layers_without_target_lowering()
    {
        var path = Path.Combine(directory, "actors.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [0, 0, 0, 0] },
            {
              "type": "objectgroup",
              "name": "actors",
              "objects": [
                {
                  "id": 1,
                  "type": "Crawler",
                  "x": 24,
                  "y": 40,
                  "properties": [
                    { "name": "facing", "type": "int", "value": 1 },
                    { "name": "health", "type": "int", "value": 2 }
                  ]
                },
                {
                  "id": 2,
                  "x": 280,
                  "y": 32,
                  "properties": [
                    { "name": "kind", "type": "string", "value": "Bat" }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var map = LogicalTiledMapImporter.Load(path);

        var spawns = Assert.Contains("actors", map.ActorSpawnLayers);
        Assert.Collection(
            spawns,
            spawn =>
            {
                Assert.Equal("Crawler", spawn.Kind);
                Assert.Equal(24, spawn.X);
                Assert.Equal(40, spawn.Y);
                Assert.Equal("1", spawn.Properties["facing"]);
                Assert.Equal("2", spawn.Properties["health"]);
            },
            spawn =>
            {
                Assert.Equal("Bat", spawn.Kind);
                Assert.Equal(280, spawn.X);
                Assert.Equal(32, spawn.Y);
                Assert.Empty(spawn.Properties);
            });
    }

    [Theory]
    [InlineData("46bcfc", "must use #RRGGBB or #AARRGGBB")]
    [InlineData("#8046bcfc", "must be opaque")]
    public void Load_rejects_invalid_or_translucent_background_colors(string backgroundColor, string expectedMessage)
    {
        var path = Path.Combine(directory, "invalid-background.tmj");
        File.WriteAllText(path, $$"""
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 1,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "backgroundcolor": "{{backgroundColor}}",
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 1, "height": 1, "data": [0] }
          ]
        }
        """);

        var exception = DiagnosticAssert.Throws(
            () => LogicalTiledMapImporter.Load(path),
            DiagnosticCodes.ResourceContentInvalid,
            File.ReadAllText(path),
            $"\"{backgroundColor}\"");

        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_tmj_is_refused_at_the_line_where_the_parser_stopped()
    {
        var path = Path.Combine(directory, "broken.tmj");
        File.WriteAllText(path, "{\n  \"type\": oops\n}");

        var exception = DiagnosticAssert.ThrowsInDocument(
            () => LogicalTiledMapImporter.Load(path),
            DiagnosticCodes.ResourceFileInvalid,
            path);

        var at = exception.Diagnostics[0].Location;
        Assert.Equal(1, at.Document!.PositionOf(at.Start).Line);
    }

    [Fact]
    public void Explicit_collision_layer_overrides_tileset_metadata_in_the_world_pack_plan()
    {
        var path = Path.Combine(directory, "collision-override.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "inline",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 1,
              "columns": 1,
              "tiles": [
                { "id": 0, "objectgroup": { "objects": [ { "width": 8, "height": 8 } ] } }
              ]
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 1, "data": [1, 1] },
            { "type": "tilelayer", "name": "collision", "width": 2, "height": 1, "data": [0, 2] }
          ]
        }
        """);

        var logical = LogicalTiledMapImporter.Load(path);
        var plan = TiledWorldPackPlan.Create(logical);
        var compiled = plan.Build(new byte[] { 0 }, targetCellStride: 1);

        Assert.Equal(new[] { WorldTileFlags.Empty, WorldTileFlags.Hazard }, logical.WorldFlags);
        Assert.Equal(2, plan.CollisionProfiles.Count);
        Assert.Equal(new ushort[] { 0, 1 }, plan.CollisionProfileIds);
        Assert.Equal(WorldTileFlags.Empty, compiled.Pack.CollisionAt(0, 0));
        Assert.Equal(WorldTileFlags.Hazard, compiled.Pack.CollisionAt(1, 0));
    }

    [Fact]
    public void Load_rounds_fractional_actor_coordinates_to_the_nearest_pixel()
    {
        var path = Path.Combine(directory, "fractional-actors.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [0, 0, 0, 0] },
            {
              "type": "objectgroup",
              "name": "actors",
              "objects": [
                { "id": 1, "type": "Crawler", "x": 168.5, "y": 40.5 }
              ]
            }
          ]
        }
        """);

        var map = LogicalTiledMapImporter.Load(path);

        var spawn = Assert.Single(Assert.Contains("actors", map.ActorSpawnLayers));
        Assert.Equal("Crawler", spawn.Kind);
        Assert.Equal(169, spawn.X);
        Assert.Equal(41, spawn.Y);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_reads_each_objects_rounded_size_whether_it_is_a_tile_its_rotation_and_its_class(bool json)
    {
        // A Tiled trigger is a rectangle whose box the player enters (#1445); a point has no size, a tile
        // object's y is its bottom edge, and a rotated object is no box. Its type is its own datum (#3020):
        // a place with no type has none, though its kind falls back to its name.
        var path = Path.Combine(directory, json ? "sized.tmj" : "sized.tmx");
        File.WriteAllText(path, json
            ? """
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 2, "height": 2, "tilewidth": 8, "tileheight": 8,
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "layers": [
                  { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [0, 0, 0, 0] },
                  {
                    "type": "objectgroup",
                    "name": "triggers",
                    "objects": [
                      { "id": 1, "type": "Door", "x": 16, "y": 8, "width": 15.5, "height": 32 },
                      { "id": 2, "type": "Spot", "x": 4, "y": 4, "point": true },
                      { "id": 3, "type": "Sign", "gid": 1, "x": 0, "y": 16, "width": 8, "height": 8, "rotation": 90 },
                      { "id": 4, "name": "spot", "x": 4, "y": 4, "point": true }
                    ]
                  }
                ]
              }
              """
            : """
              <?xml version="1.0" encoding="UTF-8"?>
              <map version="1.10" orientation="orthogonal" width="2" height="2" tilewidth="8" tileheight="8" infinite="0">
                <properties>
                  <property name="retrosharpStreamY" type="int" value="0"/>
                </properties>
                <layer name="scene" width="2" height="2"><data encoding="csv">0,0,0,0</data></layer>
                <objectgroup name="triggers">
                  <object id="1" type="Door" x="16" y="8" width="15.5" height="32"/>
                  <object id="2" type="Spot" x="4" y="4"><point/></object>
                  <object id="3" type="Sign" gid="1" x="0" y="16" width="8" height="8" rotation="90"/>
                  <object id="4" name="spot" x="4" y="4"><point/></object>
                </objectgroup>
              </map>
              """);

        var objects = Assert.Contains("triggers", LogicalTiledMapImporter.Load(path).ActorSpawnLayers);

        Assert.Equal((16, 32), (objects[0].Width, objects[0].Height));
        Assert.Equal((0, 0), (objects[1].Width, objects[1].Height));
        Assert.Equal((false, 0.0), (objects[0].IsTile, objects[0].Rotation));
        Assert.Equal((true, 90.0, 16), (objects[2].IsTile, objects[2].Rotation, objects[2].Y));
        Assert.Equal(("Door", "Door"), (objects[0].Class, objects[0].Kind));
        Assert.Equal(("", "spot"), (objects[3].Class, objects[3].Kind));
    }

    [Fact]
    public void Load_rejects_two_object_layers_of_one_name()
    {
        // Objects are read by their layer's name, so a second layer of that name would hide the first's.
        var path = Path.Combine(directory, "twice.tmj");
        File.WriteAllText(path, """
            {
              "type": "map", "orientation": "orthogonal", "infinite": false,
              "width": 2, "height": 2, "tilewidth": 8, "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "layers": [
                { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [0, 0, 0, 0] },
                { "type": "objectgroup", "name": "doors", "objects": [ { "id": 1, "type": "Door", "x": 0, "y": 0, "width": 8, "height": 8 } ] },
                { "type": "objectgroup", "name": "doors", "objects": [ { "id": 2, "type": "Door", "x": 8, "y": 0, "width": 8, "height": 8 } ] }
              ]
            }
            """);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path));

        Assert.Contains("Tiled map 'twice.tmj' has two object layers named 'doors'; give each a name of its own.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_rejects_a_tile_gid_just_past_the_last_tileset()
    {
        // The tileset holds gids 1 to 4; gid 5 is the first no tileset holds.
        var path = Path.Combine(directory, "past.tmj");
        File.WriteAllText(path, """
            {
              "type": "map", "orientation": "orthogonal", "infinite": false,
              "width": 2, "height": 1, "tilewidth": 8, "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 4, "columns": 2 } ],
              "layers": [ { "type": "tilelayer", "name": "scene", "width": 2, "height": 1, "data": [4, 5] } ]
            }
            """);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path));

        Assert.Contains("past.tmj scene layer tile (1, 0) references tile gid 5, which is outside every tileset.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_rejects_maps_without_a_world_layer()
    {
        var path = Path.Combine(directory, "no-world.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 1,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
          "layers": []
        }
        """);

        var error = DiagnosticAssert.Throws(
            () => LogicalTiledMapImporter.Load(path),
            DiagnosticCodes.ResourceContentInvalid,
            File.ReadAllText(path),
            File.ReadAllText(path));
        Assert.Contains("requires a tile layer named 'scene'", error.Message);
    }

    [Fact]
    public void Load_produces_the_same_logical_map_from_tmj_and_csv_tmx()
    {
        File.WriteAllText(
            Path.Combine(directory, "terrain.tsx"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset version="1.10" tiledversion="1.12.2" name="terrain" tilewidth="16" tileheight="16" tilecount="2" columns="2">
              <tile id="0">
                <objectgroup><object id="1" x="0" y="0" width="16" height="16"/></objectgroup>
              </tile>
              <tile id="1">
                <properties><property name="retrosharpCollision" value="platform"/></properties>
              </tile>
            </tileset>
            """);

        var tmjPath = Path.Combine(directory, "level.tmj");
        File.WriteAllText(tmjPath, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 2,
          "tilewidth": 16,
          "tileheight": 16,
          "backgroundcolor": "#FF46bcfc",
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [ { "firstgid": 1, "source": "terrain.tsx" } ],
          "layers": [
            {
              "type": "group",
              "name": "gameplay",
              "layers": [
                { "type": "tilelayer", "name": "background", "width": 2, "height": 2, "data": [0, 1, 0, 2] },
                { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [1, 2, 0, 1] },
                {
                  "type": "objectgroup",
                  "name": "actors",
                  "objects": [
                    {
                      "id": 7,
                      "class": "Crawler",
                      "x": 16.5,
                      "y": 31.5,
                      "properties": [
                        { "name": "active", "type": "bool", "value": true },
                        { "name": "health", "type": "int", "value": 2 }
                      ]
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var tmxPath = Path.Combine(directory, "level.tmx");
        File.WriteAllText(tmxPath, """
        <?xml version="1.0" encoding="UTF-8"?>
        <map version="1.10" tiledversion="1.12.2" orientation="orthogonal" width="2" height="2" tilewidth="16" tileheight="16" infinite="0" backgroundcolor="#46bcfc">
          <properties>
            <property name="retrosharpStreamY" type="int" value="0"/>
            <property name="retrosharpSceneY" type="int" value="0"/>
            <property name="retrosharpSceneHeight" type="int" value="2"/>
          </properties>
          <tileset firstgid="1" source="terrain.tsx"/>
          <group name="gameplay">
            <layer name="background" width="2" height="2"><data encoding="csv">0,1,0,2</data></layer>
            <layer name="scene" width="2" height="2"><data encoding="csv">1,2,0,1</data></layer>
            <objectgroup name="actors">
              <object id="7" class="Crawler" x="16.5" y="31.5">
                <properties>
                  <property name="active" type="bool" value="true"/>
                  <property name="health" type="int" value="2"/>
                </properties>
              </object>
            </objectgroup>
          </group>
        </map>
        """);

        var fromJson = LogicalTiledMapImporter.Load(tmjPath);
        var fromXml = LogicalTiledMapImporter.Load(tmxPath);

        AssertEquivalent(fromJson, fromXml);
        Assert.Equal(new TiledMapColor(0x46, 0xBC, 0xFC), fromXml.BackgroundColor);
        Assert.Equal(
            new[]
            {
                WorldTileFlags.Solid, WorldTileFlags.Solid, WorldTileFlags.Platform, WorldTileFlags.Platform,
                WorldTileFlags.Solid, WorldTileFlags.Solid, WorldTileFlags.Platform, WorldTileFlags.Platform,
                WorldTileFlags.Empty, WorldTileFlags.Empty, WorldTileFlags.Solid, WorldTileFlags.Solid,
                WorldTileFlags.Empty, WorldTileFlags.Empty, WorldTileFlags.Solid, WorldTileFlags.Solid,
            },
            fromXml.WorldFlags);
    }

    [Fact]
    public void Load_preserves_the_same_native_tile_animations_from_tsj_and_tsx()
    {
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            """
            {
              "type": "tileset",
              "name": "animated",
              "tilewidth": 16,
              "tileheight": 16,
              "tilecount": 4,
              "columns": 4,
              "tiles": [
                {
                  "id": 0,
                  "objectgroup": { "objects": [ { "width": 16, "height": 16 } ] },
                  "animation": [
                    { "tileid": 0, "duration": 100 },
                    { "tileid": 2, "duration": 150 },
                    { "tileid": 3, "duration": 250 }
                  ]
                }
              ]
            }
            """);
        File.WriteAllText(
            Path.Combine(directory, "animated.tsx"),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset name="animated" tilewidth="16" tileheight="16" tilecount="4" columns="4">
              <tile id="0">
                <objectgroup><object width="16" height="16"/></objectgroup>
                <animation>
                  <frame tileid="0" duration="100"/>
                  <frame tileid="2" duration="150"/>
                  <frame tileid="3" duration="250"/>
                </animation>
              </tile>
            </tileset>
            """);

        var fromJson = LoadOneTileMap("animated.tsj", "animated.tmj", json: true);
        var fromXml = LoadOneTileMap("animated.tsx", "animated.tmx", json: false);

        var jsonTileset = Assert.Single(fromJson.Tilesets);
        var xmlTileset = Assert.Single(fromXml.Tilesets);
        var jsonAnimation = Assert.Contains(0, jsonTileset.TileAnimations);
        var xmlAnimation = Assert.Contains(0, xmlTileset.TileAnimations);
        Assert.Equal(jsonAnimation.RootLocalTileId, xmlAnimation.RootLocalTileId);
        Assert.Equal(jsonAnimation.Frames, xmlAnimation.Frames);
        Assert.Equal(
            new[]
            {
                new LogicalTileAnimationFrame(0, 100),
                new LogicalTileAnimationFrame(2, 150),
                new LogicalTileAnimationFrame(3, 250),
            },
            jsonAnimation.Frames);
        Assert.Equal(WorldTileFlags.Solid, fromJson.WorldFlags[0]);
        Assert.Equal(WorldTileFlags.Solid, fromXml.WorldFlags[0]);
    }

    [Fact]
    public void Background_animation_plan_uses_effective_visual_tiles_and_quantizes_to_sixty_hertz()
    {
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            """
            {
              "type": "tileset",
              "name": "animated",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 3,
              "columns": 3,
              "tiles": [
                { "id": 0, "animation": [
                  { "tileid": 1, "duration": 16 },
                  { "tileid": 2, "duration": 150 }
                ] }
              ]
            }
            """);
        var path = Path.Combine(directory, "effective.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 3,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
          "tilesets": [ { "firstgid": 1, "source": "animated.tsj" } ],
          "layers": [
            { "type": "tilelayer", "name": "background", "width": 3, "height": 1, "data": [1, 1, 0] },
            { "type": "tilelayer", "name": "scene", "width": 3, "height": 1, "data": [0, 2, 1] }
          ]
        }
        """);

        var logical = LogicalTiledMapImporter.Load(path);
        var animations = TiledBackgroundAnimationPlan.Create(logical);
        var definition = Assert.Single(animations.Definitions);

        Assert.Equal(new ushort[] { 1, 9 }, definition.Frames.Select(frame => frame.DurationTicks));
        Assert.Equal(
            new[]
            {
                new TiledAnimationPlacement(0, 0, 0, OfOtherLayer: true),
                new TiledAnimationPlacement(0, 2, 0, OfOtherLayer: false),
            },
            animations.Placements);
        var worldPlan = TiledWorldPackPlan.Create(logical);
        Assert.Equal(definition.Id, animations.AnimationIdFor(worldPlan.VisualMetatiles[worldPlan.VisualIds[0]]));
        Assert.Null(animations.AnimationIdFor(worldPlan.VisualMetatiles[worldPlan.VisualIds[1]]));
    }

    [Fact]
    public void Background_animation_plan_includes_background_metatiles_that_intersect_the_streamed_band()
    {
        File.WriteAllText(
            Path.Combine(directory, "animated-band.tsj"),
            """
            {
              "type": "tileset",
              "name": "animated-band",
              "tilewidth": 16,
              "tileheight": 16,
              "tilecount": 3,
              "columns": 3,
              "tiles": [
                { "id": 0, "animation": [
                  { "tileid": 1, "duration": 100 },
                  { "tileid": 2, "duration": 100 }
                ] }
              ]
            }
            """);
        var path = Path.Combine(directory, "animated-band.tmj");
        File.WriteAllText(path, """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 4,
          "tilewidth": 16,
          "tileheight": 16,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneY", "type": "int", "value": 2 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [ { "firstgid": 1, "source": "animated-band.tsj" } ],
          "layers": [
            {
              "type": "tilelayer",
              "name": "background",
              "width": 2,
              "height": 4,
              "data": [
                1, 0,
                1, 0,
                0, 0,
                1, 0
              ]
            },
            {
              "type": "tilelayer",
              "name": "scene",
              "width": 2,
              "height": 4,
              "data": [
                0, 0,
                0, 1,
                0, 0,
                0, 1
              ]
            }
          ]
        }
        """);

        var logical = LogicalTiledMapImporter.Load(path);
        var animations = TiledBackgroundAnimationPlan.Create(logical);

        Assert.Equal(
            new[] { new TiledAnimationPlacement(0, 0, -1, OfOtherLayer: true) },
            animations.Placements);
    }

    [Theory]
    [InlineData(-1, 100, "tileid")]
    [InlineData(4, 100, "tileid")]
    [InlineData(1, 0, "duration")]
    public void Load_rejects_invalid_native_tile_animation_frames(int frameTileId, int duration, string expected)
    {
        File.WriteAllText(
            Path.Combine(directory, "invalid.tsj"),
            $$"""
            {
              "type": "tileset",
              "name": "invalid",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 4,
              "columns": 4,
              "tiles": [
                { "id": 0, "animation": [ { "tileid": {{frameTileId}}, "duration": {{duration}} } ] }
              ]
            }
            """);

        var tileset = Path.Combine(directory, "invalid.tsj");
        var error = DiagnosticAssert.Throws(
            () => LoadOneTileMap("invalid.tsj", "invalid.tmj", json: true),
            DiagnosticCodes.ResourceContentInvalid,
            File.ReadAllText(tileset),
            $$"""[ { "tileid": {{frameTileId}}, "duration": {{duration}} } ]""");

        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_rejects_non_csv_tmx_tile_data()
    {
        var path = Path.Combine(directory, "base64.tmx");
        File.WriteAllText(path, """
        <?xml version="1.0" encoding="UTF-8"?>
        <map orientation="orthogonal" width="1" height="1" tilewidth="8" tileheight="8" infinite="0">
          <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
          <layer name="scene" width="1" height="1"><data encoding="base64">AAAAAA==</data></layer>
        </map>
        """);

        var error = DiagnosticAssert.Throws(
            () => LogicalTiledMapImporter.Load(path),
            DiagnosticCodes.ResourceContentInvalid,
            File.ReadAllText(path),
            """  <layer name="scene" width="1" height="1"><data encoding="base64">AAAAAA==</data></layer>""");

        Assert.Contains("must use CSV-encoded TMX tile data without compression", error.Message);
    }

    [Fact]
    public void Load_imports_the_versioned_full_stage_fixture()
    {
        var map = LogicalTiledMapImporter.Load(TestRepository.File("validation/fixtures/full-stage1-v1/assets/stage1.tmx"));

        Assert.Equal(156, map.Geometry.SourceWidth);
        Assert.Equal(20, map.Geometry.SourceHeight);
        Assert.Equal(312, map.Geometry.Width);
        Assert.Equal(40, map.Geometry.Height);
        Assert.Equal(3120, map.WorldGids.Length);
        Assert.NotEmpty(map.Tilesets);
    }

    [Fact]
    public void Full_stage_fixture_tileset_declares_the_versioned_collision_flags()
    {
        File.Copy(TestRepository.File("validation/fixtures/full-stage1-v1/assets/stage1.tsx"), Path.Combine(directory, "stage1.tsx"));
        var expectedFlags = new Dictionary<int, WorldTileFlags>
        {
            [6] = WorldTileFlags.Solid,
            [7] = WorldTileFlags.Solid,
            [9] = WorldTileFlags.Solid,
            [10] = WorldTileFlags.Solid,
            [11] = WorldTileFlags.Platform,
            [12] = WorldTileFlags.Platform,
            [13] = WorldTileFlags.Platform,
            [29] = WorldTileFlags.Platform,
            [30] = WorldTileFlags.Platform,
            [31] = WorldTileFlags.Platform,
            [38] = WorldTileFlags.Solid,
            [40] = WorldTileFlags.Solid,
            [41] = WorldTileFlags.Solid,
            [42] = WorldTileFlags.Solid,
            [44] = WorldTileFlags.Solid,
            [50] = WorldTileFlags.Platform,
            [51] = WorldTileFlags.Platform,
            [52] = WorldTileFlags.Platform,
            [83] = WorldTileFlags.Solid,
            [102] = WorldTileFlags.Solid,
            [103] = WorldTileFlags.Solid,
            [104] = WorldTileFlags.Solid,
            [109] = WorldTileFlags.Solid,
        };
        var path = Path.Combine(directory, "collision-contract.tmx");
        File.WriteAllText(path, $$"""
        <?xml version="1.0" encoding="UTF-8"?>
        <map orientation="orthogonal" width="{{expectedFlags.Count}}" height="1" tilewidth="16" tileheight="16" infinite="0">
          <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
          <tileset firstgid="1" source="stage1.tsx"/>
          <layer name="scene" width="{{expectedFlags.Count}}" height="1">
            <data encoding="csv">{{string.Join(',', expectedFlags.Keys.Select(id => id + 1))}}</data>
          </layer>
        </map>
        """);

        var map = LogicalTiledMapImporter.Load(path);

        foreach (var (entry, sourceX) in expectedFlags.Select((entry, index) => (entry, index)))
        {
            for (var hardwareY = 0; hardwareY < 2; hardwareY++)
            {
                for (var hardwareX = 0; hardwareX < 2; hardwareX++)
                {
                    Assert.Equal(entry.Value, map.WorldFlags[hardwareY * map.Geometry.Width + sourceX * 2 + hardwareX]);
                }
            }
        }
    }
    private static void AssertEquivalent(LogicalTiledMap expected, LogicalTiledMap actual)
    {
        Assert.Equal(expected.Geometry.SourceWidth, actual.Geometry.SourceWidth);
        Assert.Equal(expected.Geometry.SourceHeight, actual.Geometry.SourceHeight);
        Assert.Equal(expected.Geometry.TileScaleX, actual.Geometry.TileScaleX);
        Assert.Equal(expected.Geometry.TileScaleY, actual.Geometry.TileScaleY);
        Assert.Equal(expected.Geometry.WorldY, actual.Geometry.WorldY);
        Assert.Equal(expected.Geometry.WorldHeight, actual.Geometry.WorldHeight);
        Assert.Equal(expected.Geometry.StreamY, actual.Geometry.StreamY);
        Assert.Equal(expected.Geometry.Width, actual.Geometry.Width);
        Assert.Equal(expected.Geometry.Height, actual.Geometry.Height);
        Assert.Equal(expected.WorldGids, actual.WorldGids);
        Assert.Equal(expected.Layers.Select(layer => (layer.Id, layer.Name)), actual.Layers.Select(layer => (layer.Id, layer.Name)));
        Assert.All(expected.Layers.Zip(actual.Layers), pair => Assert.Equal(pair.First.Gids, pair.Second.Gids));
        Assert.Equal(expected.BackgroundColor, actual.BackgroundColor);
        Assert.Equal(expected.WorldFlags, actual.WorldFlags);

        var expectedTileset = Assert.Single(expected.Tilesets);
        var actualTileset = Assert.Single(actual.Tilesets);
        Assert.Equal(expectedTileset.FirstGid, actualTileset.FirstGid);
        Assert.Equal(expectedTileset.Name, actualTileset.Name);
        Assert.Equal(expectedTileset.TileWidth, actualTileset.TileWidth);
        Assert.Equal(expectedTileset.TileHeight, actualTileset.TileHeight);
        Assert.Equal(expectedTileset.TileCount, actualTileset.TileCount);
        Assert.Equal(expectedTileset.TileAnimations, actualTileset.TileAnimations);

        var expectedSpawn = Assert.Single(Assert.Contains("actors", expected.ActorSpawnLayers));
        var actualSpawn = Assert.Single(Assert.Contains("actors", actual.ActorSpawnLayers));
        Assert.Equal(expectedSpawn.Kind, actualSpawn.Kind);
        Assert.Equal(expectedSpawn.X, actualSpawn.X);
        Assert.Equal(expectedSpawn.Y, actualSpawn.Y);
        // A bool reads as True from JSON and true from XML; the stage that reads it ignores the case.
        Assert.Equal(
            expectedSpawn.Properties.ToDictionary(property => property.Key, property => property.Value.ToLowerInvariant()),
            actualSpawn.Properties.ToDictionary(property => property.Key, property => property.Value.ToLowerInvariant()));
    }

    private LogicalTiledMap LoadOneTileMap(string tileset, string map, bool json)
    {
        var path = Path.Combine(directory, map);
        File.WriteAllText(
            path,
            json
                ? $$"""
                  {
                    "type": "map",
                    "orientation": "orthogonal",
                    "infinite": false,
                    "width": 1,
                    "height": 1,
                    "tilewidth": 16,
                    "tileheight": 16,
                    "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                    "tilesets": [ { "firstgid": 1, "source": "{{tileset}}" } ],
                    "layers": [ { "type": "tilelayer", "name": "scene", "width": 1, "height": 1, "data": [1] } ]
                  }
                  """
                : $$"""
                  <map orientation="orthogonal" width="1" height="1" tilewidth="16" tileheight="16" infinite="0">
                    <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
                    <tileset firstgid="1" source="{{tileset}}"/>
                    <layer name="scene" width="1" height="1"><data encoding="csv">1</data></layer>
                  </map>
                  """);
        return LogicalTiledMapImporter.Load(path);
    }
}
