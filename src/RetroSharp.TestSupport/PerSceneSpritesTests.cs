namespace RetroSharp.TestSupport;

using System.Text.Json;
using Xunit;

/// <summary>
/// Cross-target emulator verification for per-scene sprite tile sets and per-scene sprite palettes (#4570):
/// a multi-scene program whose total sprite assets exceed whole-program tile limits (288 unique tiles: &gt;256 GB,
/// &gt;250 NES, &gt;192 SMS/GG) and whole-program palette limits (24 distinct RGB222 colors across 8 disjoint 3-color
/// palettes: &gt;15 SMS/GG, &gt;4x3 NES) compiles without streaming warnings and renders each scene's enemies and the
/// resident hero with exact hardware-mapped pixel colors after every <c>Scene.Activate</c>.
/// </summary>
public abstract class PerSceneSpritesTests
{
    internal abstract ITargetUnderTest Target { get; }

    protected readonly record struct ThreeColors(
        (byte R, byte G, byte B) C1,
        (byte R, byte G, byte B) C2,
        (byte R, byte G, byte B) C3);

    [Fact]
    public void Multi_scene_program_exceeding_whole_program_tile_and_palette_limits_renders_each_scenes_enemies_and_palettes()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-per-scene-sprites-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 24 distinct RGB222 colors (8 disjoint 3-color palettes):
            //   - Slot 0 assets (Hero + Foe*2) use 3 distinct DMG shades (0, 1, 2).
            //   - Slot 1 assets alternate DMG shades (0, 1, 2) in Rooms A/C and (1, 2, 3) in Rooms B/D so Game Boy OBP1
            //     also changes across every scene transition.
            // 288 unique 8x8 tiles total: Hero (16) + 7 scene enemies x 40 tiles (10 frames of 16x16) = 296 total (>256 GB, >250 NES, >192 SMS/GG),
            // while each scene's active peak is <= 16 + 80 = 96 tiles.
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var foeA1Colors = new ThreeColors((255, 255, 170), (255, 170, 85), (170, 0, 0));
            var foeA2Colors = new ThreeColors((170, 255, 255), (170, 170, 255), (170, 85, 0));
            var foeB1Colors = new ThreeColors((85, 170, 85), (0, 85, 0), (0, 0, 0));
            var foeB2Colors = new ThreeColors((255, 255, 0), (0, 170, 170), (85, 85, 170));
            var foeC1Colors = new ThreeColors((255, 255, 85), (255, 170, 0), (170, 0, 170));
            var foeC2Colors = new ThreeColors((170, 255, 170), (85, 170, 255), (0, 85, 170));
            var foeD1Colors = new ThreeColors((255, 170, 170), (85, 85, 0), (0, 0, 85));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteFrames(Path.Combine(directory, "hero.aseprite"), frames: 4, seed: 1, heroColors);
            WriteSpriteFrames(Path.Combine(directory, "foe_a1.aseprite"), frames: 10, seed: 100, foeA1Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_a2.aseprite"), frames: 10, seed: 200, foeA2Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_b1.aseprite"), frames: 10, seed: 300, foeB1Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_b2.aseprite"), frames: 10, seed: 400, foeB2Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_c1.aseprite"), frames: 10, seed: 500, foeC1Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_c2.aseprite"), frames: 10, seed: 600, foeC2Colors);
            WriteSpriteFrames(Path.Combine(directory, "foe_d1.aseprite"), frames: 10, seed: 700, foeD1Colors);

            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 20, 18, ("FoeA1", 48, 48), ("FoeA2", 80, 48)));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 20, 18, ("FoeB1", 48, 48), ("FoeB2", 80, 48)));
            File.WriteAllText(Path.Combine(directory, "room_c.tmj"), SingleLayerMapJson("tiles.png", 1, 20, 18, ("FoeC1", 48, 48), ("FoeC2", 80, 48)));
            File.WriteAllText(Path.Combine(directory, "room_d.tmj"), SingleLayerMapJson("tiles.png", 1, 20, 18, ("FoeD1", 48, 48)));

            var build = Target.Build(MultiSceneSource, directory);
            Assert.DoesNotContain(build.Warnings, warning => warning.Contains("streams the sprite tiles", StringComparison.Ordinal));

            var run = Target.Run(build);

            // Phase 1: RoomA active (FoeA1 at 48,48 and FoeA2 at 80,48).
            run.RunUntil("game.phase", 1);
            var heroA = AssertSpriteColorsAt(run, 16, 16, heroColors);
            var a1 = AssertSpriteColorsAt(run, 48, 48, foeA1Colors);
            AssertSpriteColorsAt(run, 80, 48, foeA2Colors);
            var roomAPalette = run.ShownSpritePalette.ToArray();

            // Phase 2: RoomB active (FoeB1 at 48,48 and FoeB2 at 80,48).
            run.RunUntil("game.phase", 2);
            Assert.Equal(heroA, AssertSpriteColorsAt(run, 16, 16, heroColors));
            var b1 = AssertSpriteColorsAt(run, 48, 48, foeB1Colors);
            AssertSpriteColorsAt(run, 80, 48, foeB2Colors);
            Assert.NotEqual(a1, b1);
            var roomBPalette = run.ShownSpritePalette.ToArray();
            Assert.NotEqual(roomAPalette, roomBPalette);

            // Phase 3: RoomC active (FoeC1 at 48,48 and FoeC2 at 80,48).
            run.RunUntil("game.phase", 3);
            Assert.Equal(heroA, AssertSpriteColorsAt(run, 16, 16, heroColors));
            var c1 = AssertSpriteColorsAt(run, 48, 48, foeC1Colors);
            AssertSpriteColorsAt(run, 80, 48, foeC2Colors);
            Assert.NotEqual(b1, c1);
            var roomCPalette = run.ShownSpritePalette.ToArray();
            Assert.NotEqual(roomBPalette, roomCPalette);

            // Phase 4: RoomD active (FoeD1 at 48,48).
            run.RunUntil("game.phase", 4);
            Assert.Equal(heroA, AssertSpriteColorsAt(run, 16, 16, heroColors));
            var d1 = AssertSpriteColorsAt(run, 48, 48, foeD1Colors);
            Assert.NotEqual(c1, d1);
            var roomDPalette = run.ShownSpritePalette.ToArray();
            Assert.NotEqual(roomCPalette, roomDPalette);

            // Phase 5: return to RoomA — original tiles and sprite palettes are restored identically.
            run.RunUntil("game.phase", 5);
            Assert.Equal(heroA, AssertSpriteColorsAt(run, 16, 16, heroColors));
            Assert.Equal(a1, AssertSpriteColorsAt(run, 48, 48, foeA1Colors));
            AssertSpriteColorsAt(run, 80, 48, foeA2Colors);
            Assert.Equal(roomAPalette, run.ShownSpritePalette.ToArray());

            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private protected byte[] AssertSpriteColorsAt(ProgramRun run, int x, int y, ThreeColors expected)
    {
        var cell = Assert.Single(run.ShownSprites, candidate => candidate.X == x && candidate.Y == y);
        Assert.Equal(Target.ExpectedSpriteColor(expected.C1.R, expected.C1.G, expected.C1.B), run.SpritePixelColor(cell, 0, 0));
        Assert.Equal(Target.ExpectedSpriteColor(expected.C2.R, expected.C2.G, expected.C2.B), run.SpritePixelColor(cell, 1, 0));
        Assert.Equal(Target.ExpectedSpriteColor(expected.C3.R, expected.C3.G, expected.C3.B), run.SpritePixelColor(cell, 0, 1));
        var pattern = run.SpritePatternBytes(cell.Tile);
        Assert.Contains(pattern, b => b != 0);
        return pattern;
    }

    protected static void WriteSpriteFrames(string path, int frames, int seed, ThreeColors colors)
    {
        // Encodes each 8x8 tile's unique id into asymmetric pixel bits so no two tiles match under exact or flip-aware dedup,
        // while keeping pixels (0,0)=C1, (1,0)=C2, (0,1)=C3 on every tile so tests verify exact rendered colors.
        TestSprite.Write(path, 16, 16, frames, (x, y) =>
        {
            var id = seed + ((x / 8) * 2) + (y / 8);
            var lx = x % 8;
            var ly = y % 8;
            if (lx == 0 && ly == 0) return colors.C1;
            if (lx == 1 && ly == 0) return colors.C2;
            if (lx == 0 && ly == 1) return colors.C3;
            if (lx == 7 && ly == 7) return colors.C2;
            if (ly < 2) return null;
            var bit = ((ly - 2) * 8) + lx;
            return bit < 16 ? (((id >> bit) & 1) != 0 ? colors.C1 : colors.C3) : null;
        });
    }

    protected static void WriteDistinctBackgroundTileset(string path, int tileCount)
    {
        TestPng.Write(path, tileCount * 8, 8, (x, y) =>
        {
            var id = (x / 8) + 1;
            var lx = x % 8;
            var bit = (y * 8) + lx;
            if (bit < 12 && ((id >> bit) & 1) != 0)
            {
                return ((byte)24, (byte)24, (byte)24);
            }

            return ((byte)240, (byte)240, (byte)240);
        });
    }

    protected static string SingleLayerMapJson(
        string tilesetImage,
        int tileCount,
        int width,
        int height,
        params (string Kind, int X, int Y)[] foes)
    {
        var tiles = Enumerable.Range(0, width * height).Select(i => (i % tileCount) + 1).ToArray();
        var objects = foes.Select((foe, index) => new
        {
            height = 16,
            id = index + 1,
            name = foe.Kind.ToLowerInvariant(),
            rotation = 0,
            type = foe.Kind,
            visible = true,
            width = 16,
            x = foe.X,
            y = foe.Y,
        }).ToArray();

        var map = new
        {
            compressionlevel = -1,
            height,
            infinite = false,
            layers = new object[]
            {
                new { data = tiles, height, id = 1, name = "scene", opacity = 1, type = "tilelayer", visible = true, width, x = 0, y = 0 },
                new { draworder = "topdown", id = 2, name = "foes", objects, opacity = 1, type = "objectgroup", visible = true, x = 0, y = 0 },
            },
            nextlayerid = 3,
            nextobjectid = objects.Length + 1,
            orientation = "orthogonal",
            properties = new object[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            renderorder = "right-down",
            tiledversion = "1.10.2",
            tileheight = 8,
            tilesets = new object[]
            {
                new { columns = tileCount, firstgid = 1, image = tilesetImage, imageheight = 8, imagewidth = tileCount * 8, margin = 0, name = "tiles", spacing = 0, tilecount = tileCount, tileheight = 8, tilewidth = 8 },
            },
            tilewidth = 8,
            type = "map",
            version = "1.10",
            width,
        };
        return JsonSerializer.Serialize(map);
    }

    private const string MultiSceneSource = """
        import RetroSharp.Portable2D;

        SceneAsset RoomA = Scene.Load("room_a.tmj");
        SceneAsset RoomB = Scene.Load("room_b.tmj");
        SceneAsset RoomC = Scene.Load("room_c.tmj");
        SceneAsset RoomD = Scene.Load("room_d.tmj");

        SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
        SpriteAsset FoeA1Art = Sprite.Asset("foe_a1.aseprite");
        SpriteAsset FoeA2Art = Sprite.Asset("foe_a2.aseprite");
        SpriteAsset FoeB1Art = Sprite.Asset("foe_b1.aseprite");
        SpriteAsset FoeB2Art = Sprite.Asset("foe_b2.aseprite");
        SpriteAsset FoeC1Art = Sprite.Asset("foe_c1.aseprite");
        SpriteAsset FoeC2Art = Sprite.Asset("foe_c2.aseprite");
        SpriteAsset FoeD1Art = Sprite.Asset("foe_d1.aseprite");

        struct FoeA1 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeA1Art, sx, sy, frame, paletteSlot: 1); }
        }
        struct FoeA2 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeA2Art, sx, sy, frame, paletteSlot: 0); }
        }
        struct FoeB1 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeB1Art, sx, sy, frame, paletteSlot: 1); }
        }
        struct FoeB2 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeB2Art, sx, sy, frame, paletteSlot: 0); }
        }
        struct FoeC1 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeC1Art, sx, sy, frame, paletteSlot: 1); }
        }
        struct FoeC2 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeC2Art, sx, sy, frame, paletteSlot: 0); }
        }
        struct FoeD1 : IActor
        {
            i16 x; i16 y; bool live; u8 frame;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; frame = 0; }
            void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeD1Art, sx, sy, frame, paletteSlot: 1); }
        }

        union Foe(FoeA1, FoeA2, FoeB1, FoeB2, FoeC1, FoeC2, FoeD1) : IActor;

        struct PerSceneGame : IGame
        {
            ActorSlots<Foe, 2> foes;
            u8 ticks;
            u8 phase;
            u8 heroFrame;

            void Start()
            {
                Scene.Activate(RoomA);
            }

            void Update()
            {
                foes.SpawnLayer(RoomA, "foes", 0, 0);
                foes.SpawnLayer(RoomB, "foes", 0, 0);
                foes.SpawnLayer(RoomC, "foes", 0, 0);
                foes.SpawnLayer(RoomD, "foes", 0, 0);

                ticks += 1;
                if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 4)
                {
                    phase = 1;
                    Scene.Activate(RoomB);
                    ticks = 0;
                }
                else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 4)
                {
                    phase = 2;
                    Scene.Activate(RoomC);
                    ticks = 0;
                }
                else if (phase == 2 && Scene.IsActive(RoomC) && ticks >= 4)
                {
                    phase = 3;
                    Scene.Activate(RoomD);
                    ticks = 0;
                }
                else if (phase == 3 && Scene.IsActive(RoomD) && ticks >= 4)
                {
                    phase = 4;
                    Scene.Activate(RoomA);
                    ticks = 0;
                }
                else if (phase == 4 && Scene.IsActive(RoomA) && ticks >= 4)
                {
                    phase = 5;
                }
            }

            void Draw()
            {
                Sprite.Draw(HeroArt, 16, 16, heroFrame, paletteSlot: 0);
                foes.Draw(0, 0);
            }
        }

        void Main()
        {
            PerSceneGame game;
            Game.Run(ref game);
        }
        """;
}
