namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using System.Buffers.Binary;
using System.IO.Compression;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;
using RetroSharp.Sdk.Portable2D.NES;

// Acceptance: a Tiled map imported through the shared target-neutral
// LogicalTiledMap lands on NES via Scene.Load, generating NES background CHR and
// the nametable from the same source a Game Boy Scene.Load would consume.
[LongRunning]
public sealed class NesWorldLoadTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-worldload-" + Guid.NewGuid().ToString("N"));

    public NesWorldLoadTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void World_load_imports_a_tiled_map_into_nes_background_chr_and_nametable()
    {
        // Two 8x8 source tiles: gid 1 contains two colors, gid 2 is unused.
        WriteTwoToneTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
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
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 3, "data": [0, 0, 1, 0, 0, 1] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        var worldMap = Assert.IsType<WorldMap2D>(NesLibraryStaticSetup.Of(program).Scenes.Map);
        var worldTileGrid = Assert.IsType<WorldTileGrid>(NesLibraryStaticSetup.Of(program).Scenes.MapTiles);
        Assert.Equal(2, worldMap.Width);
        Assert.Equal(2, worldMap.Height);
        // The colored source tile (gid 1) generates a NES background tile; blank stays 0.
        var generatedTileId = worldTileGrid.TileIdAt(0, 0);
        Assert.NotEqual(0, generatedTileId);
        Assert.Equal(0, worldTileGrid.TileIdAt(1, 0));
        Assert.Equal(0, worldTileGrid.TileIdAt(0, 1));
        Assert.Equal(generatedTileId, worldTileGrid.TileIdAt(1, 1));

        var background = Assert.Single(program.BackgroundImage.PatternSets);
        Assert.Equal(generatedTileId, background.FirstTile);
        Assert.Contains(background.Patterns, value => value != 0);

        // The nametable references the generated background tile at the world origin, which a scene of 2 columns and 2
        // rows without a camera shows centred, at name-table column 14 (#3611) and row 14 (#3666).
        Assert.Equal(generatedTileId, program.BackgroundImage.NameTables[(14 * 32) + 14]);

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);
        Assert.Equal(40976, rom.Length);
        Assert.Equal((byte)'N', rom[0]);
    }

    [Fact]
    public void World_pack_matches_raw_nes_import_for_a_shifted_composed_slice()
    {
        WriteTilesheetPng(Path.Combine(directory, "tiles.png"), blackThenWhite: false);
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="2" columns="2">
         <image source="tiles.png" width="16" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 3,
          "height": 3,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "background", "width": 3, "height": 3, "data": [2, 2, 2, 1, 1, 1, 1, 1, 1] },
            { "type": "tilelayer", "name": "scene", "width": 3, "height": 3, "data": [0, 0, 0, 2, 0, 2, 0, 2, 0] },
            { "type": "tilelayer", "name": "collision", "width": 3, "height": 3, "data": [0, 0, 0, 1, 0, 2, 4, 0, 1] }
          ]
        }
        """);
        var path = Path.Combine(directory, "level.tmj");
        var firstGeneratedTile = NesVideoProgram.FirstSpriteTile;
        var raw = NesTiledWorldImporter.Load(path, firstGeneratedTile);

        var compiled = NesTiledWorldImporter.CompileWorldPack(path, firstGeneratedTile);
        var decoded = WorldPackSerializer.Deserialize(compiled.SerializedBytes);

        Assert.Equal(3, decoded.Descriptor.HardwareWidth);
        Assert.Equal(2, decoded.Descriptor.HardwareHeight);
        Assert.NotEqual(raw.WorldTileIds[0], raw.WorldTileIds[1]);
        Assert.Equal(new byte[] { 1, 0, 1, 0, 1, 0 }, raw.WorldSourceTiles);
        Assert.Equal(raw.GeneratedTileData, compiled.GeneratedTileData);
        Assert.Equal(raw.BackgroundPalette, compiled.BackgroundPalette);
        for (var index = 0; index < raw.WorldTileIds.Length; index++)
        {
            var x = index % raw.Width;
            var y = index / raw.Width;
            var targetCell = decoded.TargetCellAt(x, y);
            Assert.Equal(raw.WorldTileIds[index], targetCell[0]);
            Assert.Equal(
                (byte)(raw.WorldPaletteSlots[index] | (raw.WorldSourceTiles[index] << 2)),
                targetCell[1]);
            Assert.Equal(raw.WorldFlags[index], decoded.CollisionAt(x, y));
        }
    }

    [Fact]
    public void World_load_uses_nes_tileset_png_variant_when_present()
    {
        WriteTilesheetPng(Path.Combine(directory, "tiles.png"), blackThenWhite: true);
        WriteTilesheetPng(Path.Combine(directory, "tiles.nes.png"), blackThenWhite: false);
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="2" columns="2">
         <image source="tiles.png" width="16" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 1,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 1, "height": 1, "data": [1] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);
        var worldMap = Assert.IsType<WorldMap2D>(NesLibraryStaticSetup.Of(program).Scenes.Map);
        var worldTileGrid = Assert.IsType<WorldTileGrid>(NesLibraryStaticSetup.Of(program).Scenes.MapTiles);
        var packed = NesTiledWorldImporter.CompileWorldPack(
            Path.Combine(directory, "level.tmj"),
            NesVideoProgram.FirstSpriteTile);
        var packedPack = WorldPackSerializer.Deserialize(packed.SerializedBytes);

        Assert.Equal(0, worldTileGrid.TileIdAt(0, 0));
        Assert.Equal(0, packedPack.TargetCellAt(0, 0)[0]);
        Assert.Empty(packed.GeneratedTileData);
        Assert.All(program.BackgroundImage.PatternSets, set => Assert.Empty(set.Patterns));
        Assert.Equal(0, program.BackgroundImage.NameTables[0]);
    }

    [Fact]
    public void World_load_derives_nes_background_palette_from_tileset_png_variant()
    {
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00));
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.nes.png"),
            (0xAB, 0xE7, 0xFF),
            (0x83, 0xD3, 0x13),
            (0xC8, 0x4C, 0x0C),
            (0xAB, 0x00, 0x13));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="4" columns="4">
         <image source="tiles.png" width="32" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 4,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 4, "height": 1, "data": [1, 2, 3, 4] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        var backgroundPalette = program.BackgroundImage.PaletteRam.Take(16).ToArray();
        Assert.Equal(0x31, backgroundPalette[0]);
        Assert.Contains((byte)0x29, backgroundPalette);
        Assert.Contains((byte)0x17, backgroundPalette);
        Assert.Contains((byte)0x05, backgroundPalette);
    }

    [Fact]
    public void World_load_keeps_native_color_identity_when_near_identical_shades_share_one_nes_color()
    {
        Assert.Equal(NesColor(0, 0, 0), NesColor(0x08, 0x08, 0x08));
        Assert.NotEqual(NesColor(0, 0, 0), NesColor(0x40, 0x40, 0x40));

        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0xFF, 0xFF, 0xFF),
            (0x00, 0x00, 0x00),
            (0x08, 0x08, 0x08),
            (0x40, 0x40, 0x40));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 4,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "backgroundcolor": "#ffffff",
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 4,
              "columns": 4,
              "image": "tiles.png",
              "imagewidth": 32,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 4, "height": 1, "data": [1, 2, 3, 4] }
          ]
        }
        """);

        const string source = "void Main() { Video.Init(); Scene.Load(\"level.tmj\"); }";
        var program = BuildProgram(source);
        var tiles = Assert.IsType<WorldTileGrid>(NesLibraryStaticSetup.Of(program).Scenes.MapTiles);

        Assert.Equal(tiles.TileIdAt(1, 0), tiles.TileIdAt(2, 0));
        Assert.NotEqual(tiles.TileIdAt(2, 0), tiles.TileIdAt(3, 0));
    }

    [Fact]
    public void World_load_uses_explicit_tiled_background_color_as_the_universal_nes_color()
    {
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0xFC, 0x74, 0x60),
            (0x4F, 0xDF, 0x4B));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="2" columns="2">
         <image source="tiles.png" width="16" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 4,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "backgroundcolor": "#46bcfc",
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 4, "height": 1, "data": [1, 1, 1, 2] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);
        var expected = NesColor(0x46, 0xBC, 0xFC);

        Assert.Equal(0x21, expected);
        Assert.All(new[] { 0, 4, 8, 12 }, offset => Assert.Equal(expected, program.BackgroundImage.PaletteRam[offset]));
    }

    [Fact]
    public void World_load_maps_nes_equivalent_background_pixels_to_zero_chr()
    {
        // This source blue is not the authored RGB value, but both colors quantize
        // to the same NES palette entry ($21) and therefore represent the same backdrop.
        WriteSolidTilesheetPng(Path.Combine(directory, "tiles.png"), (0x3F, 0xBF, 0xFF));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="1" columns="1">
         <image source="tiles.png" width="8" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <map version="1.10" tiledversion="1.12.2" orientation="orthogonal" width="1" height="1" tilewidth="8" tileheight="8" infinite="0" backgroundcolor="#46bcfc">
          <properties>
            <property name="retrosharpStreamY" type="int" value="0"/>
          </properties>
          <tileset firstgid="1" source="level.tsx"/>
          <layer name="scene" width="1" height="1"><data encoding="csv">1</data></layer>
        </map>
        """);

        var expected = NesColor(0x46, 0xBC, 0xFC);
        Assert.Equal(expected, NesColor(0x3F, 0xBF, 0xFF));

        var packed = NesTiledWorldImporter.CompileWorldPack(
            Path.Combine(directory, "level.tmx"),
            NesVideoProgram.FirstSpriteTile);

        Assert.Empty(packed.GeneratedTileData);
        Assert.All(packed.LoweredWorld.WorldTileIds, tileId => Assert.Equal(0, tileId));
        Assert.All(new[] { 0, 4, 8, 12 }, offset => Assert.Equal(expected, packed.BackgroundPalette[offset]));
    }

    [Fact]
    public void World_load_derives_nes_background_palette_from_referenced_tiles_only()
    {
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75), (0x75, 0x75, 0x75), (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00), (0x00, 0x00, 0x00), (0x00, 0x00, 0x00),
            (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00));
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.nes.png"),
            (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75), (0x75, 0x75, 0x75), (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00), (0x00, 0x00, 0x00), (0x00, 0x00, 0x00),
            (0xAB, 0xE7, 0xFF),
            (0x83, 0xD3, 0x13),
            (0xC8, 0x4C, 0x0C),
            (0xAB, 0x00, 0x13));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="16" columns="16">
         <image source="tiles.png" width="128" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 4,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 4, "height": 1, "data": [13, 14, 15, 16] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        var backgroundPalette = program.BackgroundImage.PaletteRam.Take(16).ToArray();
        Assert.Equal(0x31, backgroundPalette[0]);
        Assert.Contains((byte)0x29, backgroundPalette);
        Assert.Contains((byte)0x17, backgroundPalette);
        Assert.Contains((byte)0x05, backgroundPalette);
    }

    [Fact]
    public void World_load_derives_nes_background_palette_from_imported_world_slice()
    {
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75), (0x75, 0x75, 0x75), (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00), (0x00, 0x00, 0x00), (0x00, 0x00, 0x00),
            (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00));
        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.nes.png"),
            (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
            (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC), (0xBC, 0xBC, 0xBC),
            (0x75, 0x75, 0x75), (0x75, 0x75, 0x75), (0x75, 0x75, 0x75),
            (0x00, 0x00, 0x00), (0x00, 0x00, 0x00), (0x00, 0x00, 0x00),
            (0xAB, 0xE7, 0xFF),
            (0x83, 0xD3, 0x13),
            (0xC8, 0x4C, 0x0C),
            (0xAB, 0x00, 0x13));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="8" tileheight="8" tilecount="16" columns="16">
         <image source="tiles.png" width="128" height="8"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 16,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            {
              "type": "tilelayer",
              "name": "scene",
              "width": 16,
              "height": 2,
              "data": [
                1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0, 0, 0, 0,
                13, 14, 15, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
              ]
            }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        var backgroundPalette = program.BackgroundImage.PaletteRam.Take(16).ToArray();
        Assert.Equal(0x31, backgroundPalette[0]);
        Assert.Contains((byte)0x29, backgroundPalette);
        Assert.Contains((byte)0x17, backgroundPalette);
        Assert.Contains((byte)0x05, backgroundPalette);
    }

    [Fact]
    public void World_load_writes_nes_background_attribute_slots_for_distinct_tile_palettes()
    {
        WriteTwoPaletteTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tsx"), """
        <?xml version="1.0" encoding="UTF-8"?>
        <tileset version="1.10" tiledversion="1.12.2" name="Level" tilewidth="16" tileheight="16" tilecount="2" columns="2">
         <image source="tiles.png" width="32" height="16"/>
        </tileset>
        """);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 2,
          "height": 1,
          "tilewidth": 16,
          "tileheight": 16,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            { "firstgid": 1, "source": "level.tsx" }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 1, "data": [1, 2] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        // The scene of 4 columns and 2 rows shows centred, from name-table column 14 (#3611) and row 14 (#3666): its two
        // cells take the lower right quadrant of attribute byte 3 of attribute row 3 and the lower left one of byte 4.
        var program = BuildProgram(source);
        var leftQuadrantSlot = (program.BackgroundImage.NameTables[960 + (3 * 8) + 3] >> 6) & 0x03;
        var rightQuadrantSlot = (program.BackgroundImage.NameTables[960 + (3 * 8) + 4] >> 4) & 0x03;

        Assert.NotEqual(leftQuadrantSlot, rightQuadrantSlot);
    }

    [Fact]
    public void World_load_precomputes_streamed_column_attributes_for_wide_maps()
    {
        // A map wider than the 64-column buffer streams columns at runtime. The compiler must precompute
        // the attribute bytes for those streamed columns so a background tile beyond the initial surface
        // keeps the palette slot its colors derive, instead of inheriting a stale slot when it scrolls in.
        WriteSkyCloudGroundTilesheetPng(Path.Combine(directory, "tiles.png"));
        const int width = 68;
        const int height = 8;
        var data = new int[width * height];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = 1; // sky (universal background color)
        }

        for (var y = height - 2; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                data[y * width + x] = 3; // ground palette, dense enough to take slot 0
            }
        }

        // Cloud tiles fill the top-left quadrant of attribute block 16 (source columns 64-65, rows 0-1),
        // which only exists beyond the initial 64-column buffer and therefore streams in at runtime.
        foreach (var (cx, cy) in new[] { (64, 0), (65, 0), (64, 1), (65, 1) })
        {
            data[cy * width + cx] = 2;
        }

        var dataJson = string.Join(",", data);
        File.WriteAllText(Path.Combine(directory, "level.tmj"), $$"""
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": {{width}},
          "height": {{height}},
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": {{height}} }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 3,
              "columns": 3,
              "image": "tiles.png",
              "imagewidth": 24,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{dataJson}}] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        Assert.NotNull(program.RuntimeBackground.MapColumnAttributes);
        var cloudBlockByte = program.RuntimeBackground.MapColumnAttributes!.Rows[0].BytesByColumnBlock[64 / 4];
        var cloudSlot = cloudBlockByte & 0x03; // top-left quadrant covers the streamed cloud tiles
        var cloudSlotPalette = program.BackgroundImage.PaletteRam.Skip(cloudSlot * 4).Take(4).ToArray();

        Assert.Contains(NesColor(0xFF, 0xFF, 0xFF), cloudSlotPalette);
    }

    [Fact]
    public void World_load_seeds_background_rows_above_the_streamed_world_band()
    {
        WriteTwoToneTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 1,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "background", "width": 1, "height": 2, "data": [1, 0] },
            { "type": "tilelayer", "name": "scene", "width": 1, "height": 2, "data": [0, 0] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);

        Assert.NotEqual(0, program.BackgroundImage.NameTables[0]);
    }

    [Fact]
    public void Emberwick_cave_floor_shows_its_two_shades_in_two_colors()
    {
        // The floor's shades, #A89820 and #807000, are both nearest to $18, the backdrop the floor's light shade gives the
        // cave, and every palette is full, so the floor showed one flat color (#4105).
        const int TileBytes = 16;
        var first = NesVideoProgram.FirstSpriteTile;
        var packed = NesTiledWorldImporter.CompileWorldPack(Path.Combine(TestRepository.Directory("samples/shared/emberwick"), "assets", "maps", "entry.tmj"), first);
        var world = packed.LoweredWorld;
        // The top-left 8x8 cell of the map's floor tile at column 4, row 4; a cell of only the backdrop shows tile 0, which
        // the world does not generate.
        var cell = (8 * world.Width) + 8;
        var id = world.WorldTileIds[cell];
        var tile = id == 0 ? new byte[TileBytes] : packed.GeneratedTileData.AsSpan((id - first) * TileBytes, TileBytes).ToArray();
        var shown = Enumerable.Range(0, 64)
            .Select(pixel => ((tile[pixel / 8] >> (7 - (pixel % 8))) & 1) | (((tile[8 + (pixel / 8)] >> (7 - (pixel % 8))) & 1) << 1))
            .Select(entry => packed.BackgroundPalette[entry == 0 ? 0 : (world.WorldPaletteSlots[cell] * 4) + entry])
            .Distinct();

        Assert.Equal(2, shown.Count());
    }

    [Fact]
    public void World_load_separates_colliding_ramp_tones_when_background_palette_has_room()
    {
        // Both #605048 and #A89070 (Emberwick cave rock tones) naturally map to NES $00 (#757575),
        // so without ramp preservation they would merge into one flat shade even though the 4-color
        // subpalette has a free entry.
        Assert.Equal(NesColor(0x60, 0x50, 0x48), NesColor(0xA8, 0x90, 0x70));

        WriteSolidTilesheetPng(
            Path.Combine(directory, "tiles.png"),
            (0x10, 0x10, 0x18),
            (0x60, 0x50, 0x48),
            (0xA8, 0x90, 0x70),
            (0xE8, 0xE0, 0xC8));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 4,
          "height": 1,
          "tilewidth": 8,
          "tileheight": 8,
          "backgroundcolor": "#101018",
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 4,
              "columns": 4,
              "image": "tiles.png",
              "imagewidth": 32,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 4, "height": 1, "data": [1, 2, 3, 4] }
          ]
        }
        """);

        var program = BuildProgram("void Main() { Video.Init(); Scene.Load(\"level.tmj\"); }");
        var tiles = Assert.IsType<WorldTileGrid>(NesLibraryStaticSetup.Of(program).Scenes.MapTiles);
        var slot0 = program.BackgroundImage.PaletteRam.Take(4).ToArray();

        Assert.NotEqual(tiles.TileIdAt(1, 0), tiles.TileIdAt(2, 0));
        Assert.Equal(4, slot0.Distinct().Count());
    }

    [Fact]
    public void Same_source_color_maps_to_one_nes_hardware_color_in_background_and_sprites()
    {
        // #46BCFC previously split between $2C (cyan hack) in backgrounds and $21 (RGB distance) in sprites.
        WriteSolidTilesheetPng(Path.Combine(directory, "tiles.png"), (0x46, 0xBC, 0xFC), (0x10, 0x10, 0x18));
        NesTestAssets.WriteSpritePngFile(directory, "dot.png", 8, 8,
            [(0, 0, 0, 0), (0x46, 0xBC, 0xFC, 0xFF)],
            Enumerable.Repeat("11111111", 8).ToArray());
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map", "orientation": "orthogonal", "infinite": false,
          "width": 2, "height": 1, "tilewidth": 8, "tileheight": 8,
          "backgroundcolor": "#46bcfc",
          "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
          "tilesets": [{ "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2, "image": "tiles.png", "imagewidth": 16, "imageheight": 8 }],
          "layers": [{ "type": "tilelayer", "name": "scene", "width": 2, "height": 1, "data": [1, 2] }]
        }
        """);

        var program = BuildProgram("""
            SpriteAsset Dot = Sprite.Asset("dot.png", 8, 8);
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Dot, 16, 16, 0);
                }
            }
            """);

        var bgColor = program.BackgroundImage.PaletteRam[0];
        var spritePalette = program.BackgroundImage.PaletteRam.Skip(16).Take(4).ToArray();
        Assert.Equal(0x21, bgColor);
        Assert.Contains(bgColor, spritePalette);
    }

    // The frozen copy of emberwick, without its .nes.png variants: its world draws lush greens in more colors than four
    // NES palettes hold, beside a HUD font (#1856).
    private string FrozenEmberwickWithoutNesVariants()
    {
        var source = TestRepository.Directory("benchmarks/emberwick");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".nes.png", StringComparison.Ordinal)))
        {
            var copy = Path.Combine(directory, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        return directory;
    }

    [Fact]
    public void Portable_unsuffixed_tileset_exceeding_four_nes_palettes_quantizes_with_a_warning()
    {
        var packed = NesTiledWorldImporter.CompileWorldPack(
            Path.Combine(FrozenEmberwickWithoutNesVariants(), "world.tmj"),
            NesVideoProgram.FirstSpriteTile);

        Assert.NotNull(packed.LoweredWorld.PaletteWarning);
        Assert.Contains("more than four compatible background palette slots; colors are quantized", packed.LoweredWorld.PaletteWarning, StringComparison.Ordinal);
        // Lush greens ($1C, $2A) are preserved in the derived background palette instead of collapsing to gray ($00).
        Assert.Contains((byte)0x2A, packed.BackgroundPalette);
    }

    [Fact]
    public void Emberwick_nes_keeps_hud_font_and_icon_colors_intact_over_world_scene()
    {
        var projectDir = FrozenEmberwickWithoutNesVariants();
        var mainPath = Path.Combine(projectDir, "src", "main.rcs");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(File.ReadAllText(mainPath), projectDir);

        Assert.DoesNotContain(
            build.Report.AssetWarnings,
            warning => warning.Message.Contains("in other colors at run time over scene", StringComparison.Ordinal));
    }

    [Fact]
    public void Animated_tile_frames_with_different_hues_share_one_nes_palette_slot_with_a_warning()
    {
        // Tile 0 (3 shades of red) and Tile 1 (3 shades of yellow) exceed one 4-color NES subpalette together.
        // Animating between them quantizes their combined color set into one shared palette slot instead of erroring.
        TestPng.Write(Path.Combine(directory, "anim.png"), 16, 8, (x, y) =>
        {
            var shade = (byte)(80 + (((x + y) % 3) * 80));
            return x < 8 ? (shade, (byte)0, (byte)0) : (shade, shade, (byte)0);
        });
        File.WriteAllText(Path.Combine(directory, "anim.tmj"), """
        {
          "type": "map", "orientation": "orthogonal", "infinite": false,
          "width": 4, "height": 2, "tilewidth": 8, "tileheight": 8,
          "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
          "tilesets": [{
            "firstgid": 1, "name": "anim", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
            "image": "anim.png", "imagewidth": 16, "imageheight": 8,
            "tiles": [{ "id": 1, "animation": [{ "tileid": 1, "duration": 200 }, { "tileid": 0, "duration": 200 }] }]
          }],
          "layers": [{ "type": "tilelayer", "name": "scene", "width": 4, "height": 2, "data": [1, 2, 1, 1, 1, 1, 1, 1] }]
        }
        """);

        var packed = NesTiledWorldImporter.CompileWorldPack(Path.Combine(directory, "anim.tmj"), NesVideoProgram.FirstSpriteTile);

        Assert.Single(packed.Animations.Definitions);
        Assert.NotNull(packed.LoweredWorld.PaletteWarning);
        Assert.Contains("animation(s) 0 whose frames together exceed four colors", packed.LoweredWorld.PaletteWarning, StringComparison.Ordinal);
    }

    private static byte NesColor(byte r, byte g, byte b) =>
        (byte)NesPalette.HardwarePalette.Identity(new(r, g, b));

    [Fact]
    public void World_load_attribute_palette_ties_prefer_lower_row_terrain()
    {
        WriteSkyAndGrassTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 8,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneY", "type": "int", "value": 1 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            {
              "type": "tilelayer",
              "name": "background",
              "width": 8,
              "height": 2,
              "data": [
                1, 1, 1, 1, 1, 1, 1, 1,
                0, 0, 0, 0, 0, 0, 0, 0
              ]
            },
            {
              "type": "tilelayer",
              "name": "scene",
              "width": 8,
              "height": 2,
              "data": [
                0, 0, 0, 0, 0, 0, 0, 0,
                2, 2, 0, 0, 0, 0, 0, 0
              ]
            }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        var program = BuildProgram(source);
        var slot = program.BackgroundImage.NameTables[960] & 0x03;
        var slotPalette = program.BackgroundImage.PaletteRam.Skip(slot * 4).Take(4).ToArray();

        Assert.Contains(NesColor(0x0F, 0x98, 0x22), slotPalette);
    }

    [Fact]
    public void World_load_attribute_palette_ties_keep_upper_world_object_over_ground()
    {
        WritePipeAndTerrainTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 8,
          "height": 2,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 2 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 3,
              "columns": 3,
              "image": "tiles.png",
              "imagewidth": 24,
              "imageheight": 8
            }
          ],
          "layers": [
            {
              "type": "tilelayer",
              "name": "background",
              "width": 8,
              "height": 2,
              "data": [
                1, 1, 1, 1, 1, 1, 1, 1,
                1, 1, 1, 1, 1, 1, 1, 1
              ]
            },
            {
              "type": "tilelayer",
              "name": "scene",
              "width": 8,
              "height": 2,
              "data": [
                2, 2, 0, 0, 0, 0, 0, 0,
                3, 3, 0, 0, 0, 0, 0, 0
              ]
            }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """;

        // The scene of 8 columns and 2 rows shows centred, from name-table column 12 (#3611) and row 14 (#3666): its
        // top-left cell is the lower left quadrant of attribute byte 3 of attribute row 3.
        var program = BuildProgram(source);
        var slot = (program.BackgroundImage.NameTables[960 + (3 * 8) + 3] >> 4) & 0x03;
        var slotPalette = program.BackgroundImage.PaletteRam.Skip(slot * 4).Take(4).ToArray();

        Assert.Contains(NesColor(0x10, 0xFF, 0x31), slotPalette);

        // The background layer moves down with the scene: the cells right of the scene's, at name-table columns 16 and
        // 17, show its tile, the sky's, in the sky's palette, the lower left quadrant of attribute byte 4.
        var skySlot = (program.BackgroundImage.NameTables[960 + (3 * 8) + 4] >> 4) & 0x03;
        Assert.NotEqual(0, program.BackgroundImage.NameTables[(14 * 32) + 16]);
        Assert.Contains(NesColor(0x56, 0xED, 0xFF), program.BackgroundImage.PaletteRam.Skip(skySlot * 4).Take(4));
        Assert.DoesNotContain(NesColor(0x56, 0xED, 0xFF), slotPalette);
    }

    // A background layer of two palettes, the sky's two rows over the pipe's two, moves down with its scene, 4 rows that
    // show centred from name-table row 12 (#3666): the attributes give the cells of rows 12 and 13 the sky's palette and
    // those of rows 14 and 15 the pipe's, in the scene's own columns (the upper and lower left quadrants of attribute
    // byte 4 of attribute row 3) and in those beside it, where the layer repeats (byte 0). The same scene placed by a
    // stream row of 2 has no start above it, and its layer stays where a stream row leaves it, from the name tables'
    // first row: rows 0 and 1 the sky's and rows 2 and 3 the pipe's, the quadrants of attribute row 0.
    [Theory]
    [InlineData(0, 12)]
    [InlineData(2, 0)]
    public void World_load_moves_the_background_layers_palettes_down_with_a_centred_scene(int streamRow, int row)
    {
        WritePipeAndTerrainTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), $$"""
        {
          "type": "map", "orientation": "orthogonal", "infinite": false,
          "width": 8, "height": 4, "tilewidth": 8, "tileheight": 8,
          "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": {{streamRow}} }],
          "tilesets": [{ "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 3, "columns": 3, "image": "tiles.png", "imagewidth": 24, "imageheight": 8 }],
          "layers": [
            { "type": "tilelayer", "name": "background", "width": 8, "height": 4,
              "data": [{{string.Join(",", Enumerable.Repeat(1, 16).Concat(Enumerable.Repeat(2, 16)))}}] },
            { "type": "tilelayer", "name": "scene", "width": 8, "height": 4, "data": [{{string.Join(",", Enumerable.Repeat(0, 32))}}] }
          ]
        }
        """);

        var program = BuildProgram("""
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
            }
            """);

        byte[] Palette(int slot) => [.. program.BackgroundImage.PaletteRam.Skip(slot * 4).Take(4)];
        // The palette the attributes give the 16-pixel cell of a name-table row and attribute column's first columns.
        byte[] PaletteAt(int tableRow, int column) =>
            Palette((program.BackgroundImage.NameTables[960 + (tableRow / 4 * 8) + column] >> (tableRow % 4 / 2 * 4)) & 0x03);
        Assert.All(new[] { 0, 4 }, column =>
        {
            Assert.NotEqual(0, program.BackgroundImage.NameTables[(row * 32) + (column * 4)]);
            // The sky's blue is in the sky's palette alone, and the pipe's dark rim in the pipe's alone.
            var (sky, pipe) = (PaletteAt(row, column), PaletteAt(row + 2, column));
            var (blue, rim) = (NesColor(0x56, 0xED, 0xFF), NesColor(0x00, 0x97, 0x00));
            Assert.Equal((true, false, false, true), (sky.Contains(blue), sky.Contains(rim), pipe.Contains(blue), pipe.Contains(rim)));
        });
    }

    [Fact]
    public void World_load_tall_tiled_map_packs_the_world_whose_row_streaming_camera_fails_the_build()
    {
        WriteTwoToneTilesheetPng(Path.Combine(directory, "tiles.png"));
        var rows = string.Join(", ", Enumerable.Range(0, 61).Select(row => row % 2 + 1));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), $$"""
        {
          "type": "map",
          "orientation": "orthogonal",
          "infinite": false,
          "width": 1,
          "height": 61,
          "tilewidth": 8,
          "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 61 }
          ],
          "tilesets": [
            {
              "firstgid": 1,
              "name": "tiles",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 16,
              "imageheight": 8
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 1, "height": 61, "data": [{{rows}}] }
          ]
        }
        """);

        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("level.tmj");
                Camera.Init(1, 0, 60);
                u8 y = 8;
                Camera.SetPosition(0, y);
                Camera.Apply();
            }
            """;

        // The tall map lowers to a WorldPack, whose packed camera on four-screen nametables would stream its rows,
        // which the build refuses (#1601).
        var world = BuildProgram(source).LibraryMap()?.LoweredWorld;
        Assert.True(world is { Width: 1, Height: 61 }, "The 61-row map no longer lowers to a WorldPack of its size.");
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.TargetConstructUnsupported, diagnostic.Code);
        var at = diagnostic.Location;
        Assert.Equal("Camera.SetPosition(0, y)", at.Document!.Text.Substring(at.Start, at.Length));
        Assert.Contains(diagnostic.Notes, note => note.Location.Document?.Path == Path.Combine(directory, "level.tmj"));
        Assert.Contains("a camera on four-screen nametables that would stream rows", error.Message, StringComparison.Ordinal);
    }

    // Without four-screen nametables a world that repeats vertically still shows its rows again below it (#1773): the
    // PPU's nametable holds the row y % height at every row of the screen, whichever of Scene.Map, Scene.Load and
    // Scene.RepeatVertically comes first.
    [Theory]
    [InlineData("Scene.Column(0, 1, 2, 3, 4); Scene.Column(1, 1, 2, 3, 4); Scene.Map(2, 0, 4); Scene.RepeatVertically();")]
    [InlineData("Scene.Column(0, 1, 2, 3, 4); Scene.Column(1, 1, 2, 3, 4); Scene.RepeatVertically(); Scene.Map(2, 0, 4);")]
    [InlineData("Scene.Load(\"level.tmj\"); Scene.RepeatVertically();")]
    public void A_repeating_world_shows_its_rows_again_below_it_without_four_screen_nametables(string declarations)
    {
        WriteTwoToneTilesheetPng(Path.Combine(directory, "tiles.png"));
        File.WriteAllText(Path.Combine(directory, "level.tmj"), """
        {
          "type": "map", "orientation": "orthogonal", "infinite": false,
          "width": 2, "height": 4, "tilewidth": 8, "tileheight": 8,
          "properties": [
            { "name": "retrosharpStreamY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneY", "type": "int", "value": 0 },
            { "name": "retrosharpSceneHeight", "type": "int", "value": 4 }
          ],
          "tilesets": [
            { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
              "image": "tiles.png", "imagewidth": 16, "imageheight": 8 }
          ],
          "layers": [
            { "type": "tilelayer", "name": "scene", "width": 2, "height": 4, "data": [1, 0, 0, 0, 1, 0, 1, 0] }
          ]
        }
        """);
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource($$"""
            void Main() {
                Video.Init();
                {{declarations}}
                while (true) { Video.WaitVBlank(); }
            }
            """, directory);
        Assert.Equal(0, rom[6] & 0x08);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(10);

        // The 2-column world shows centred, from name-table column 14 (#3611).
        int Tile(int row) => cpu.PpuVram((ushort)(0x2000 + row * 32 + 14));

        Assert.NotEqual(Tile(0), Tile(1));
        for (var row = 4; row < 30; row++)
        {
            Assert.Equal(Tile(row % 4), Tile(row));
        }
    }

    private NesVideoProgram BuildProgram(string source) =>
        ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null).VideoProgram;

    private static void WriteTilesheetPng(string path, bool blackThenWhite)
    {
        const int width = 16;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var black = (x < 8) == blackThenWhite;
                var value = (byte)(black ? 0x00 : 0xFF);
                var offset = (y * width + x) * 4;
                rgba[offset] = value;
                rgba[offset + 1] = value;
                rgba[offset + 2] = value;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WriteTwoToneTilesheetPng(string path)
    {
        const int width = 16;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = (byte)(x < 4 ? 0x00 : 0xFF);
                var offset = (y * width + x) * 4;
                rgba[offset] = value;
                rgba[offset + 1] = value;
                rgba[offset + 2] = value;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WriteTwoPaletteTilesheetPng(string path)
    {
        const int width = 32;
        const int height = 16;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                (byte R, byte G, byte B) color;
                if (x < 16)
                {
                    color = x is >= 4 and < 12 && y is >= 4 and < 12
                        ? ((byte)0xFF, (byte)0xFF, (byte)0xFF)
                        : ((byte)0x56, (byte)0xED, (byte)0xFF);
                }
                else
                {
                    color = y < 4
                        ? ((byte)0x10, (byte)0xFF, (byte)0x31)
                        : ((byte)0xF0, (byte)0xC7, (byte)0x27);
                    if (x is 16 or 31 || y == 15)
                    {
                        color = (0x00, 0x00, 0x00);
                    }
                }

                var offset = (y * width + x) * 4;
                rgba[offset] = color.R;
                rgba[offset + 1] = color.G;
                rgba[offset + 2] = color.B;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WriteSkyCloudGroundTilesheetPng(string path)
    {
        // Three 8x8 tiles: sky (universal cyan), cloud (white + blue detail on cyan), ground (orange +
        // black). Sky dominates so cyan becomes the universal color; ground and cloud derive two distinct
        // background palettes.
        const int width = 24;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                (byte R, byte G, byte B) color;
                if (x < 8)
                {
                    color = (0x56, 0xED, 0xFF); // sky
                }
                else if (x < 16)
                {
                    color = (0x56, 0xED, 0xFF);
                    if (x is >= 10 and < 14 && y is >= 2 and < 6)
                    {
                        color = (0xFF, 0xFF, 0xFF); // cloud body
                    }

                    if (x == 12 && y == 4)
                    {
                        color = (0x00, 0x00, 0xFF); // cloud detail
                    }
                }
                else
                {
                    color = (0xF0, 0x80, 0x00); // ground
                    if (y is 0 or 7 || x is 16 or 23)
                    {
                        color = (0x00, 0x00, 0x00); // ground edges
                    }
                }

                var offset = (y * width + x) * 4;
                rgba[offset] = color.R;
                rgba[offset + 1] = color.G;
                rgba[offset + 2] = color.B;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WriteSkyAndGrassTilesheetPng(string path)
    {
        const int width = 16;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                (byte R, byte G, byte B) color;
                if (x < 8)
                {
                    color = x < 4
                        ? ((byte)0x56, (byte)0xED, (byte)0xFF)
                        : ((byte)0xFF, (byte)0xFF, (byte)0xFF);
                }
                else
                {
                    color = y < 2
                        ? ((byte)0x0F, (byte)0x98, (byte)0x22)
                        : ((byte)0xF0, (byte)0xC7, (byte)0x27);
                    if (y == 0 && x % 2 == 0)
                    {
                        color = (0x00, 0x00, 0x00);
                    }
                }

                var offset = (y * width + x) * 4;
                rgba[offset] = color.R;
                rgba[offset + 1] = color.G;
                rgba[offset + 2] = color.B;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WritePipeAndTerrainTilesheetPng(string path)
    {
        const int width = 24;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                (byte R, byte G, byte B) color;
                if (x < 8)
                {
                    color = x < 4
                        ? ((byte)0x56, (byte)0xED, (byte)0xFF)
                        : ((byte)0xFF, (byte)0xFF, (byte)0xFF);
                }
                else if (x < 16)
                {
                    color = ((byte)0x10, (byte)0xFF, (byte)0x31);
                    if (x is 8 or 15 || y is 0 or 7)
                    {
                        color = (0x00, 0x97, 0x00);
                    }
                    if ((x is 9 or 14) && (y is 1 or 6))
                    {
                        color = (0x00, 0x00, 0x00);
                    }
                }
                else
                {
                    color = y < 2
                        ? ((byte)0x0F, (byte)0x98, (byte)0x22)
                        : ((byte)0xF0, (byte)0xC7, (byte)0x27);
                    if (y >= 4 && (x + y) % 3 == 0)
                    {
                        color = (0xFF, 0x9B, 0x3B);
                    }
                    if (y == 0 && x % 2 == 0)
                    {
                        color = (0x00, 0x00, 0x00);
                    }
                }

                var offset = (y * width + x) * 4;
                rgba[offset] = color.R;
                rgba[offset + 1] = color.G;
                rgba[offset + 2] = color.B;
                rgba[offset + 3] = 0xFF;
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }

    private static void WriteSolidTilesheetPng(string path, params (int R, int G, int B)[] tileColors)
    {
        var width = tileColors.Length * 8;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var tile = 0; tile < tileColors.Length; tile++)
        {
            var color = tileColors[tile];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var offset = (y * width + tile * 8 + x) * 4;
                    rgba[offset] = (byte)color.R;
                    rgba[offset + 1] = (byte)color.G;
                    rgba[offset + 2] = (byte)color.B;
                    rgba[offset + 3] = 0xFF;
                }
            }
        }

        File.WriteAllBytes(path, TestPng.EncodeRgba(width, height, rgba));
    }
}
