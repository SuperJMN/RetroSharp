namespace RetroSharp.MegaDrive.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MegaDrive;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

public sealed partial class SpriteTests : IDisposable
{
    private readonly DirectoryInfo folder = TestTemp.NewDirectory("mega-drive-sprites");
    public void Dispose() => folder.Delete(true);
    private string PathOf(string name) => Path.Combine(folder.FullName, name);

    private void Room(int columns, int rows, int tiles, int[] gids, string properties = "", string background = """backgroundcolor="#000000" """)
    {
        File.WriteAllText(PathOf("room.tmx"), $$"""
            <map {{background}} orientation="orthogonal" width="{{columns}}" height="{{rows}}" tilewidth="8" tileheight="8">
             <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
             <tileset firstgid="1" name="blocks" tilewidth="8" tileheight="8" tilecount="{{tiles}}" columns="{{tiles}}">
              <image source="blocks.png" width="{{tiles * 8}}" height="8"/>
              <tile id="0"><properties>{{properties}}</properties></tile>
             </tileset>
             <layer name="scene" width="{{columns}}" height="{{rows}}"><data encoding="csv">{{string.Join(',', gids)}}</data></layer>
            </map>
            """);
    }

    [Fact]
    public void A_door_replaces_the_whole_picture_and_returns_to_the_first_room()
    {
        Room(32, 28, 2, Enumerable.Repeat(1, 32 * 28).ToArray(),
            """<property name="retrosharpCollision" value="Solid"/>""");
        File.Move(PathOf("room.tmx"), PathOf("field.tmx"));
        Room(2, 2, 2, [0, 2, 2, 0], background: """backgroundcolor="#00FF00" """);
        TestPng.Write(PathOf("blocks.png"), 16, 8, (x, y) => x < 8 ? (255, 0, 0) : y < 4 ? (0, 0, 255) : null);
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("field.tmx");
            SceneAsset Room = Scene.Load("room.tmx");
            struct Walk : IGame
            {
                void Start() { Scene.Activate(Field); }
                void Draw() { }
                void Update()
                {
                    if (Scene.IsActive(Field) && Scene.AabbTiles(248, 216, 8, 8, CollisionFlag.Solid)
                        && Input.IsDown(Button.A)) { Scene.Activate(Room); }
                    else if (Scene.IsActive(Room) && !Scene.AabbTiles(0, 0, 8, 8, CollisionFlag.Solid)
                        && Input.IsDown(Button.B)) { Scene.Activate(Field); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        var field = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(field, 255, 223));
        screen.Frame("a");
        for (int i = 0; i < 20; i++) screen.Frame();
        var room = screen.Frame();
        Assert.Equal([0, 255, 0], Pixel(room, 0, 0));
        Assert.Equal([0, 255, 0], Pixel(room, 255, 223));
        Assert.Equal([0, 0, 255], Pixel(room, 128, 104));
        Assert.Equal([0, 255, 0], Pixel(room, 128, 108));
        Assert.Equal([0, 0, 255], Pixel(room, 120, 112));
        screen.Frame("b");
        for (int i = 0; i < 20; i++) screen.Frame();
        Assert.Equal(field, screen.Frame());
    }

    [Fact]
    public void A_fade_hides_the_entire_room_change_and_glow_until_fade_in()
    {
        Room(1, 1, 1, [0], background: """backgroundcolor="#FF0000" """);
        File.Move(PathOf("room.tmx"), PathOf("field.tmx"));
        Room(1, 1, 1, [0], background: """backgroundcolor="#0000FF" """);
        TestPng.Write(PathOf("blocks.png"), 8, 8, Ink);
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("field.tmx");
            SceneAsset Room = Scene.Load("room.tmx");
            SpriteAsset Art = Sprite.Asset("blocks.png");
            struct Walk : IGame
            {
                void Start() { Scene.Activate(Field); }
                void Draw() { Sprite.Draw(Art, 10, 0, 0, effect: Effect.Glow); }
                void Update()
                {
                    if (Input.WasPressed(Button.A)) { Screen.Play(Effect.FadeOut, 14); }
                    if (Input.WasPressed(Button.B)) { Scene.Activate(Room); }
                    if (Input.WasPressed(Button.Right)) { Screen.Play(Effect.FadeIn, 14); }
                    if (Input.WasPressed(Button.Left)) { Screen.Play(Effect.Flash, 6); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 0, 0));
        for (int i = 0; i < 5; i++) screen.Frame();
        screen.Frame("a");
        var fading = Enumerable.Range(0, 20).Select(_ => screen.Frame()).ToArray();
        Assert.InRange(Pixel(fading[8], 0, 0)[0], 1, 254);
        var black = new byte[256 * 224 * 3];
        Assert.Equal(black, fading[^1]);
        Assert.Equal(black, screen.Frame("b"));
        for (int i = 0; i < 24; i++) Assert.Equal(black, screen.Frame());
        screen.Frame("right");
        var entering = Enumerable.Range(0, 32).Select(_ => screen.Frame()).ToArray();
        Assert.InRange(Pixel(entering[8], 0, 0)[2], 1, 254);
        Assert.Equal([0, 0, 255], Pixel(entering[^1], 0, 0));
        Assert.Contains(entering[16..], frame => Pixel(frame, 11, 0)[0] > 0);
        screen.Frame("left");
        for (int i = 0; i < 3; i++) screen.Frame();
        Assert.Equal(WhiteScreen(), screen.Frame());
        for (int i = 0; i < 6; i++) screen.Frame();
        Assert.Equal([0, 0, 255], Pixel(screen.Frame(), 0, 0));
    }

    [Fact]
    public void A_palette_write_after_fade_in_lasts_until_the_next_screen_repaint()
    {
        var screen = new Screen(Build("""
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            struct Walk : IGame
            {
                void Start() { Screen.Play(Effect.FadeIn, 8); }
                void Draw() { }
                void Update()
                {
                    if (Input.WasPressed(Button.A)) { Color(0, 0); Color(1, 14); }
                    if (Input.WasPressed(Button.B)) { Screen.Play(Effect.None, 0); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        screen.FirstPicture();
        for (int i = 0; i < 16; i++) screen.Frame();
        Assert.Equal(WhiteScreen(), screen.Frame());
        screen.Frame("a");
        for (int i = 0; i < 4; i++) screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 0, 0));
        screen.Frame("b");
        for (int i = 0; i < 4; i++) screen.Frame();
        Assert.Equal(WhiteScreen(), screen.Frame());
    }

    [Fact]
    public void A_manual_activation_discards_sprites_drawn_for_the_old_room()
    {
        Coins(32, 28, [0, 1, 2]);
        File.Copy(PathOf("room.tmx"), PathOf("other.tmx"));
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("room.tmx");
            SceneAsset Another = Scene.Load("other.tmx");
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            enum TileKind { None, Coin, Sky }
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                if (Scene.AdvanceActivation()) { return; }
                Scene.BeginActivate(Another);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                if (Scene.Collect(0, 0, 1, 1, TileKind.Coin) != 1) { return; }
                Sprite.Draw(Dot, 0, 0, 0);
                Color(2, 14);
                Color(4, 14);
                Color(6, 14);
                Cell(0, 0, 0);
                Scene.BeginActivate(Field);
                if (Scene.Collect(16, 0, 1, 1, TileKind.Coin) != 0) { return; }
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Sprite.Draw(Dot, 8, 0, 0);
                Video.WaitVBlank();
            }
            """));
        for (int i = 0; i < 30; i++) screen.Frame();
        var picture = screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(picture, 0, 0));
        Assert.Equal([0, 255, 0], Pixel(picture, 8, 0));
        Assert.Equal([0, 0, 255], Pixel(picture, 24, 0));
    }

    [Fact]
    public void Activation_without_a_declaration_names_the_call()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("void Main() { bool ready = Scene.AdvanceActivation(); }"));
        Assert.Contains("Scene.AdvanceActivation", error.Message);
        Assert.Contains("SceneAsset", error.Message);
    }

    [Fact]
    public void Resident_sprites_keep_their_colours_when_only_one_room_separates_neighbouring_tones()
    {
        Room(2, 1, 2, [1, 2]);
        File.Move(PathOf("room.tmx"), PathOf("first.tmx"));
        Room(2, 1, 2, [1, 1]);
        TestPng.Write(PathOf("blocks.png"), 16, 8, (x, _) => x < 8 ? ((byte)97, (byte)97, (byte)97) : ((byte)122, (byte)122, (byte)122));
        TestPng.Write(PathOf("a.png"), 8, 8, (_, _) => (97, 97, 97));
        TestPng.Write(PathOf("b.png"), 8, 8, (_, _) => (122, 122, 122));
        TestPng.Write(PathOf("c.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = new Screen(Build("""
            SceneAsset Day = Scene.Load("first.tmx");
            SceneAsset Night = Scene.Load("room.tmx");
            SpriteAsset A = Sprite.Asset("a.png");
            SpriteAsset B = Sprite.Asset("b.png");
            SpriteAsset C = Sprite.Asset("c.png");
            struct Walk : IGame
            {
                void Start() { Scene.Activate(Day); }
                void Draw()
                {
                    Sprite.Draw(A, 0, 0, 0);
                    Sprite.Draw(B, 8, 0, 0);
                    Sprite.Draw(C, 16, 0, 0);
                }
                void Update() { if (Input.IsDown(Button.A)) { Scene.Activate(Night); } }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        for (int i = 0; i < 30; i++) screen.Frame();
        var before = screen.Frame("a");
        Assert.Equal([255, 0, 0], Pixel(before, 16, 0));
        for (int i = 0; i < 20; i++) screen.Frame();
        var after = screen.Frame();
        Assert.NotEqual(before, after);
        Assert.Equal(before[..72], after[..72]);
    }

    [Fact]
    public void An_empty_program_has_a_white_backdrop()
    {
        var screen = new Screen(Build("void Main() { Video.Init(); Video.WaitVBlank(); }"));
        Assert.Equal([255, 255, 255], Pixel(screen.Frame(), 0, 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("backgroundcolor=\"#FCE8B1\"")]
    public void The_backdrop_matches_the_tile_when_the_palette_separates_close_shades(string background)
    {
        Room(4, 1, 2, [1, 1, 2, 0], background: background);
        TestPng.Write(PathOf("blocks.png"), 16, 8, (x, _) =>
            x < 8 ? ((byte)252, (byte)232, (byte)177) : ((byte)240, (byte)215, (byte)160));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 255, 182], Pixel(image, 0, 0));
        Assert.NotEqual(Pixel(image, 0, 0), Pixel(image, 16, 0));
        Assert.Equal(Pixel(image, 0, 0), Pixel(image, 24, 0));
    }

    [Theory]
    [InlineData("", 0, 0, 255)]
    [InlineData("backgroundcolor=\"#00FF00\"", 0, 255, 0)]
    public void The_backdrop_fills_transparency_empty_cells_and_space_outside_the_map(string background, byte r, byte g, byte b)
    {
        Room(4, 1, 2, [1, 2, 2, 0], background: background);
        TestPng.Write(PathOf("blocks.png"), 16, 8, (x, _) => x == 8 ? null : x < 8 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 1, 0));
        Assert.Equal(new[] { r, g, b }, Pixel(image, 8, 0));
        Assert.Equal(new[] { r, g, b }, Pixel(image, 24, 0));
        Assert.Equal(new[] { r, g, b }, Pixel(image, 32, 0));
    }

    [Fact]
    public void The_room_scrolls_to_its_bottom_and_boxes_still_read_world_rows()
    {
        var gids = new int[32 * 30];
        gids[2 * 32 + 1] = gids[29 * 32] = 1;
        Room(32, 30, 1, gids, """<property name="retrosharpCollision" value="Solid"/><property name="kind" value="Ice"/>""");
        TestPng.Write(PathOf("blocks.md.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            enum TileKind { None, Ice }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Video.Init();
                Camera.Init(32, 0, 30);
                Camera.SetPosition(0, 16);
                Camera.Apply();
                i16 row = Camera.AabbHitTop(-1, 0, 10, 17, CollisionFlag.Solid);
                if (Camera.AabbOverlaps(7, 15, 2, 2, CollisionFlag.Solid)
                    && Camera.AabbHitTop(0, 16, 8, 8, CollisionFlag.Solid) == -1
                    && !Camera.AabbOverlaps(8, 16, 8, 8, CollisionFlag.Platform)
                    && Scene.TileKindAt(8, 16) == TileKind.Ice
                    && Scene.AabbTiles(0, 232, 8, 8, CollisionFlag.Solid))
                {
                    Sprite.Draw(Dot, Camera.ScreenX(24), Camera.ScreenY(row), 0);
                }
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 0, 223));
        Assert.Equal([255, 0, 0], Pixel(image, 8, 0));
        Assert.Equal([0, 255, 0], Pixel(image, 24, 0));
    }

    [Fact]
    public void Boxes_crossing_the_signed_pixel_limit_still_touch_the_last_tile()
    {
        var gids = new int[4096];
        gids[^1] = 1;
        Room(4096, 1, 1, gids, """<property name="retrosharpCollision" value="Solid"/>""");
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Video.Init();
                Camera.SetPosition(32518, 0);
                Camera.Apply();
                if (Camera.AabbOverlaps(240, 0, 16, 8, CollisionFlag.Solid)
                    && Scene.AabbTiles(32758, 0, 16, 8, CollisionFlag.Solid)
                    && !Camera.AabbOverlaps(250, 0, 6, 8, CollisionFlag.Solid))
                {
                    Sprite.Draw(Dot, 0, 0, 0);
                }
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 249, 0));
        Assert.Equal([0, 255, 0], Pixel(image, 0, 0));
    }

    [Theory]
    [InlineData("SetPosition(0, -24)", -24, 0, 24)]
    [InlineData("SetY(40)", 40, 223, 199)]
    public void Manual_camera_shows_the_backdrop_outside_the_room(string request, int y, int outside, int inside)
    {
        Room(32, 30, 1, Enumerable.Repeat(1, 32 * 30).ToArray());
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                while (true)
                {
                    Camera.{{request}};
                    Camera.Apply();
                    if (Camera.Y() == {{y}}) { Sprite.Draw(Dot, 8, 8, 0); }
                    Video.WaitVBlank();
                }
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 255, 0], Pixel(image, 8, 8));
        Assert.Equal([0, 0, 0], Pixel(image, 0, outside));
        Assert.Equal([255, 0, 0], Pixel(image, 0, inside));
    }

    [Fact]
    public void Crossing_one_row_blanks_the_wrapped_bottom_and_restores_it_on_the_way_back()
    {
        Room(32, 30, 1, Enumerable.Repeat(1, 32 * 30).ToArray());
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Step(i16 y) { Camera.SetY(y); Camera.Apply(); Video.WaitVBlank(); }
            void Main()
            {
                Step(-1); Step(-9); Step(-17);
                Step(-9); Step(-1); Step(7); Step(9);
            }
            """));
        screen.FirstPicture();
        screen.Frame();
        var above = screen.Frame();
        Assert.Equal([0, 0, 0], Pixel(above, 0, 0));
        Assert.Equal([255, 0, 0], Pixel(above, 0, 17));
        screen.Frame();
        screen.Frame();
        screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 0, 223));
    }

    [Fact]
    public void A_short_room_starts_centred_and_setting_Y_to_zero_keeps_its_X_and_moves_it_to_the_top()
    {
        Room(2, 2, 1, [1, 0, 0, 0], """<property name="retrosharpCollision" value="Solid"/>""");
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Unused() { Scene.Strip("blocks.png", border: 8, fill: 8); }
            void Main()
            {
                Scene.Load("room.tmx");
                i16 start = Camera.Y();
                Camera.SetY(0);
                Camera.Apply();
                if (start == -104 && Camera.AabbOverlaps(120, 0, 1, 1, CollisionFlag.Solid))
                {
                    Sprite.Draw(Dot, Camera.ScreenX(8), Camera.ScreenY(8), 0);
                }
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 120, 0));
        Assert.Equal([0, 255, 0], Pixel(image, 128, 8));
    }

    [Fact]
    public void A_narrow_room_moves_from_its_centred_start_and_camera_boxes_use_screen_X()
    {
        Room(2, 2, 1, [1, 0, 0, 0], """<property name="retrosharpCollision" value="Solid"/>""");
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Scene.Load("room.tmx");
                Camera.SetPosition(0, 0);
                Camera.Apply();
                Video.WaitVBlank();
                Camera.SetX(-9);
                Camera.Apply();
                if (Camera.X() == -9 && Camera.Y() == 0 && Camera.AabbOverlaps(9, 0, 1, 1, CollisionFlag.Solid))
                {
                    Sprite.Draw(Dot, Camera.ScreenX(8), 0, 0);
                }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 0, 0));
        var moved = screen.FirstPicture();
        Assert.Equal([0, 0, 0], Pixel(moved, 8, 0));
        Assert.Equal([255, 0, 0], Pixel(moved, 9, 0));
        Assert.Equal([0, 255, 0], Pixel(moved, 17, 0));
    }

    private void Coins(int columns, int rows, int[] coins, int size = 8)
    {
        var gids = Enumerable.Repeat(2, columns * rows).ToArray();
        foreach (int i in coins) gids[i] = 1;
        File.WriteAllText(PathOf("room.tmx"), $$"""
            <map orientation="orthogonal" width="{{columns}}" height="{{rows}}" tilewidth="{{size}}" tileheight="{{size}}" backgroundcolor="#000000">
             <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
             <tileset firstgid="1" name="tiles" tilewidth="{{size}}" tileheight="{{size}}" tilecount="2" columns="2">
              <image source="tiles.png" width="{{size * 2}}" height="{{size}}"/>
              <tile id="0"><properties><property name="kind" value="Coin"/><property name="collected" value="sky"/></properties></tile>
              <tile id="1"><properties><property name="name" value="sky"/><property name="kind" value="Sky"/></properties></tile>
             </tileset>
             <layer name="scene" width="{{columns}}" height="{{rows}}"><data encoding="csv">{{string.Join(',', gids)}}</data></layer>
            </map>
            """);
        TestPng.Write(PathOf("tiles.png"), size * 2, size, (x, _) =>
            x < size ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
    }

    [Fact]
    public void The_return_door_restores_marked_coins_and_changes_until_forgotten()
    {
        Font();
        Coins(8, 4, [0, 1, 2, 3]);
        File.WriteAllText(PathOf("field.tmx"), File.ReadAllText(PathOf("room.tmx"))
            .Replace("tilecount=\"2\"", "tilecount=\"3\"")
            .Replace("columns=\"2\"", "columns=\"3\"")
            .Replace("width=\"16\"", "width=\"24\"")
            .Replace("</tileset>", """
                <tile id="2"><properties><property name="kind" value="Coin"/><property name="collected" value="sky"/>
                <property name="remembered" type="bool" value="true"/></properties></tile></tileset>
                """)
            .Replace(">1,1,1,1,", ">3,1,3,1,"));
        TestPng.Write(PathOf("tiles.png"), 24, 8, (x, _) => x is >= 8 and < 16 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)0, (byte)0));
        Room(2, 2, 1, [1, 1, 1, 1]);
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Field = Scene.Load("field.tmx");
            SceneAsset Inside = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            struct Walk : IGame
            {
                void Start() { Scene.Activate(Field); }
                void Draw() { }
                void Update()
                {
                    if (Scene.IsActive(Field))
                    {
                        if (Input.IsDown(Button.A) && Scene.Collect(0, 0, 16, 8, TileKind.Coin) == 2
                            && Scene.SetTile(16, 0, "sky") && Scene.SetTile(24, 0, "sky"))
                        { Text.Print(Ui, 1, 1, "A"); }
                        if (Input.IsDown(Button.B))
                        {
                            Scene.Activate(Inside);
                            Text.Print(Ui, 2, 2, "B");
                        }
                        if (Input.IsDown(Button.Start)) { Scene.Forget(); }
                    }
                    else if (Input.IsDown(Button.A)) { Scene.Activate(Field); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        byte[] Step(string button)
        {
            screen.Frame(button);
            for (int i = 0; i < 24; ++i) screen.Frame();
            return screen.Frame();
        }

        var field = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(field, 96, 96));
        var changed = Step("a");
        Assert.Equal([0, 0, 255], Pixel(changed, 96, 96));
        Assert.Equal([0, 0, 255], Pixel(changed, 120, 96));
        Assert.Equal([255, 0, 0], Pixel(changed, 10, 9));
        var inside = Step("b");
        Assert.Equal([0, 255, 0], Pixel(inside, 120, 104));
        Assert.Equal([255, 0, 0], Pixel(inside, 19, 17));
        var back = Step("a");
        Assert.Equal([0, 0, 255], Pixel(back, 96, 96));
        Assert.Equal([255, 0, 0], Pixel(back, 104, 96));
        Assert.Equal([0, 0, 255], Pixel(back, 112, 96));
        Assert.Equal([255, 0, 0], Pixel(back, 120, 96));
        Assert.Equal(back, Step("start"));
        Assert.Equal(inside, Step("b"));
        Assert.Equal(field, Step("a"));
    }

    [Fact]
    public void A_strip_moves_before_placing_a_dark_label_with_grey_shading()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        TestPng.Write(PathOf("font.png"), 8, 8, (x, y) => x switch
        {
            0 => (0, 0, 0),
            1 => (170, 170, 170),
            _ => null
        });
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                Video.Init();
                Scene.Strip("strip.png", border: 8, fill: 8);
                Video.WaitVBlank();
                Camera.SetY(8);
                Camera.Apply();
                Text.Print(Ui, 1, 0, "A");
                while (true) { Video.WaitVBlank(); }
            }
            """));
        screen.FirstPicture();
        var image = screen.Frame();
        Assert.Equal([0, 0, 0], Pixel(image, 8, 0));
        Assert.Equal([255, 255, 255], Pixel(image, 10, 0));
    }

    [Fact]
    public void Dark_dialogue_starts_in_the_visible_view_after_scrolling()
    {
        Coins(80, 60, []);
        TestPng.Write(PathOf("font.png"), 8, 8, (x, y) => x == y ? (48, 48, 48) : null);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Field = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                Camera.SetPosition(293, 237);
                Camera.Apply();
                Video.WaitVBlank();
                Text.Print(Ui, 0, 3, "AA");
                Video.WaitVBlank();
            }
            """));
        screen.FirstPicture();
        for (int i = 0; i < 10; i++) screen.Frame();
        var image = screen.Frame();
        Assert.Equal([0, 0, 0], Pixel(image, 4, 27));
        Assert.Equal([0, 0, 0], Pixel(image, 12, 27));
        Assert.NotEqual(Pixel(image, 4, 27), Pixel(image, 3, 27));
        Assert.Equal([0, 0, 255], Pixel(image, 19, 27));
    }

    [Fact]
    public void Dynamic_text_warns_about_the_cells_kept_outside_the_fixed_window()
    {
        Font();
        var program = Prepare("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                i16 column = 0;
                i16 row = 0;
                while (true)
                {
                    Text.Print(Ui, column, row, "A");
                    Hud.Print(Ui, column, 0, "B");
                    column += 1;
                    row += 1;
                    Video.WaitVBlank();
                }
            }
            """);
        var warning = Assert.Single(program.Warnings, warning => warning.Code == DiagnosticCodes.CostlyConstruct);
        Assert.Contains("864 cells", warning.Message);
        Assert.Contains("1728 bytes", warning.Message);
        Assert.Contains("constant column and row", warning.Message);
    }

    [Fact]
    public void A_dynamic_print_clips_the_column_and_row_and_shares_the_window_budget()
    {
        Font();
        Coins(32, 28, [0]);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Field = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                i16 row = 1;
                i16 col = 31;
                while (true)
                {
                    Scene.SetTile(0, 0, "sky");
                    Text.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    Text.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    Text.Print(Ui, col, row, "BA");
                    row = 28;
                    Text.Print(Ui, col, row, "A");
                    row = 1;
                    Video.WaitVBlank();
                }
            }
            """));
        var first = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(first, 15 * 8 + 2, 9));
        Assert.Equal([0, 0, 255], Pixel(first, 16 * 8 + 2, 9));
        for (int i = 0; i < 6; i++) screen.Frame();
        var last = screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(last, 31 * 8 + 3, 9));
        Assert.Equal([0, 0, 255], Pixel(last, 2, 17));
    }

    [Fact]
    public void Touch_reaches_later_rows_and_a_placed_coin_can_be_taken_once()
    {
        Coins(8, 12, [82]);
        File.WriteAllText(PathOf("room.tmx"), File.ReadAllText(PathOf("room.tmx"))
            .Replace("<property name=\"kind\" value=\"Coin\"/>", """<property name="kind" value="Coin"/><property name="name" value="coin"/>""")
            .Replace("<property name=\"kind\" value=\"Sky\"/>", ""));
        var screen = new Screen(Build("""
            enum TileKind { None, Coin }
            SceneAsset Field = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                TileTouch touch = Scene.TouchTiles(-8, -8, 40, 104);
                if (touch.Next() && touch.kind == TileKind.Coin && touch.contact.row == 10
                    && touch.contact.column == 2 && !touch.Next()
                    && Scene.SetTile(0, 0, "coin") && Scene.TileKindAt(0, 0) == TileKind.Coin
                    && Scene.Collect(0, 0, 8, 8, TileKind.Coin) == 1
                    && Scene.Collect(0, 0, 8, 8, TileKind.Coin) == 0
                    && Scene.TileKindAt(0, 0) == TileKind.None)
                {
                    Sprite.DrawWorld(Dot, 8, 8, 0);
                }
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 0, 255], Pixel(image, 96, 64));
        Assert.Equal([0, 255, 0], Pixel(image, 104, 72));
    }

    [Fact]
    public void Boxes_read_the_changed_cell_and_its_unchanged_neighbours_with_the_requested_mask()
    {
        Room(4, 2, 2, [1, 1, 2, 1, 2, 1, 2, 2],
            """<property name="retrosharpCollision" value="Solid"/><property name="name" value="wall"/>""");
        File.WriteAllText(PathOf("room.tmx"), File.ReadAllText(PathOf("room.tmx"))
            .Replace("</tileset>", """
                <tile id="1"><properties><property name="name" value="fire"/>
                <property name="retrosharpCollision" value="Hazard"/></properties></tile></tileset>
                """));
        TestPng.Write(PathOf("blocks.png"), 16, 8, (x, _) => x < 8 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                if (Scene.SetTile(8, 0, "fire")
                    && !Scene.AabbTiles(8, 0, 8, 8, CollisionFlag.Solid)
                    && Scene.AabbTiles(8, 0, 8, 8, CollisionFlag.Hazard)
                    && Scene.AabbHitTop(8, 0, 8, 16, CollisionFlag.Solid) == 8
                    && Scene.AabbHitTop(8, 0, 16, 16, CollisionFlag.Solid) == 8
                    && Scene.AabbHitTop(8, 0, 17, 16, CollisionFlag.Solid) == 0
                    && Scene.AabbHitTop(7, 0, 9, 16, CollisionFlag.Solid) == 0
                    && Scene.SetTile(0, 8, "wall")
                    && Scene.AabbTiles(0, 8, 8, 8, CollisionFlag.Solid)
                    && !Scene.AabbTiles(0, 8, 16, 8, CollisionFlag.Hazard))
                {
                    Sprite.Draw(Dot, 0, 0, 0);
                }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([0, 255, 0], Pixel(screen.FirstPicture(), 0, 0));
    }

    [Fact]
    public void Changes_and_collectibles_share_one_blank_and_the_latest_tile_wins()
    {
        Coins(32, 14, [0, 1, 2, 3, 4], 16);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Field = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                if (Scene.SetTile(1, 0, "sky")
                    && Scene.TileKindAt(15, 15) == TileKind.Sky
                    && Scene.Collect(0, 0, 32, 16, TileKind.Coin) == 1
                    && Scene.Collect(32, 0, 16, 16, TileKind.Coin) == 1
                    && Scene.SetTile(48, 0, "sky")
                    && !Scene.SetTile(64, 0, "sky")
                    && Scene.TileKindAt(64, 0) == TileKind.Coin)
                {
                    Sprite.Draw(Dot, 80, 0, 0);
                }
                Video.WaitVBlank();
                Scene.SetTile(64, 0, "sky");
                Camera.SetX(256); Camera.Apply(); Video.WaitVBlank();
                Camera.SetX(0); Camera.Apply(); Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 255, 0], Pixel(image, 80, 0));
        Assert.Equal([0, 0, 255], Pixel(image, 15, 15));
        Assert.Equal([0, 0, 255], Pixel(image, 63, 15));
        Assert.Equal([255, 0, 0], Pixel(image, 64, 0));
        for (int i = 0; i < 40; ++i) screen.Frame();
        Assert.Equal([0, 0, 255], Pixel(screen.Frame(), 79, 15));
    }

    [Fact]
    public void Collect_on_the_entering_column_survives_leaving_and_returning()
    {
        Coins(104, 40, [0, 1, 2, 3, 4, 5, 6, 32, 33, 96, 97, 32 * 104 + 32]);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky, Key }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Move(i16 x) { Camera.SetPosition(x, 0); Camera.Apply(); }
            void Main()
            {
                Move(7);
                Video.WaitVBlank();
                Move(9);
                // Both offscreen cells alias the still visible coin at x=256.
                if (Scene.Collect(768, 0, 1, 1, TileKind.Coin) == 1
                    && Scene.Collect(256, 256, 1, 1, TileKind.Coin) == 1
                    && Scene.Collect(264, 0, 8, 8, TileKind.Key) == 0
                    && Scene.TileKindAt(64, 0) == TileKind.Sky
                    && Scene.TileKindAt(264, 0) == TileKind.Coin
                    && Scene.Collect(264, 0, 8, 8, TileKind.Coin) == 1
                    && Scene.Collect(264, 0, 8, 8, TileKind.Coin) == 0
                    && Scene.TileKindAt(264, 0) == TileKind.Sky)
                {
                    Sprite.Draw(Dot, 0, 0, 0);
                }
                Video.WaitVBlank();
                Move(7);
                Video.WaitVBlank();
                Move(9);
                Video.WaitVBlank();
                Video.WaitVBlank();
                Move(521);
                Video.WaitVBlank();
                Video.WaitVBlank();
                Move(9);
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 255, 0));
        var entry = screen.Frame();
        Assert.Equal([0, 255, 0], Pixel(entry, 0, 0));
        Assert.Equal([255, 0, 0], Pixel(entry, 254, 0));
        Assert.Equal([0, 0, 255], Pixel(entry, 255, 0));
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 255, 0));
        Assert.Equal([0, 0, 255], Pixel(screen.Frame(), 255, 0));
        screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 255, 0));
        screen.Frame();
        Assert.Equal([0, 0, 255], Pixel(screen.FirstPicture(), 255, 0));
    }

    [Fact]
    public void Collect_reserves_whole_coins_and_leaves_the_excess_for_the_next_call()
    {
        Coins(16, 14, [0, 1, 16, 17, 18], 16);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Video.WaitVBlank();
                if (Scene.Collect(0, 0, 32, 32, TileKind.Coin) == 4
                    && Scene.Collect(32, 16, 1, 1, TileKind.Coin) == 0)
                {
                    Sprite.Draw(Dot, 64, 0, 0);
                }
                Video.WaitVBlank();
                if (Scene.Collect(47, 31, 1, 1, TileKind.Coin) == 1) { Sprite.Draw(Dot, 72, 0, 0); }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 0, 0));
        var four = screen.Frame();
        Assert.Equal([0, 255, 0], Pixel(four, 64, 0));
        Assert.Equal([0, 0, 255], Pixel(four, 31, 31));
        Assert.Equal([255, 0, 0], Pixel(four, 32, 16));
        var last = screen.Frame();
        Assert.Equal([0, 255, 0], Pixel(last, 72, 0));
        Assert.Equal([0, 0, 255], Pixel(last, 32, 16));
        Assert.Equal([0, 0, 255], Pixel(last, 47, 31));
    }

    [Fact]
    public void Collect_without_a_wait_publishes_and_empty_maps_return_zero()
    {
        Coins(32, 28, [0]);
        const string source = """
            enum TileKind { None, Coin, Sky }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                if (Scene.Collect(-1, -1, 2, 2, TileKind.Coin) == 0) { Sprite.Draw(Dot, 0, 0, 0); }
            }
            """;
        var screen = new Screen(Build(source));
        screen.FirstPicture();
        Assert.Equal([0, 0, 255], Pixel(screen.Frame(), 0, 0));
        Coins(32, 28, []);
        var empty = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                if (Scene.Collect(0, 0, 8, 8, TileKind.Coin) == 0) { Sprite.Draw(Dot, 0, 0, 0); }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([0, 255, 0], Pixel(empty.FirstPicture(), 0, 0));
    }

    [Fact]
    public void Collect_and_scroll_publish_together_and_the_window_finishes_next_frame()
    {
        Font();
        Coins(48, 40, [49, 50, 97, 98], 16);
        var screen = new Screen(Build("""
            enum TileKind { None, Coin, Sky }
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Video.WaitVBlank();
                Scene.Collect(16, 16, 32, 32, TileKind.Coin);
                Camera.SetPosition(9, 9);
                Camera.Apply();
                for (u8 i in 0..64) { Sprite.Draw(Dot, 80, i * 3, 0); }
                Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Video.WaitVBlank();
                Video.WaitVBlank();
            }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 16, 16));
        var entry = screen.Frame();
        Assert.Equal([0, 0, 255], Pixel(entry, 7, 7));
        Assert.Equal([0, 255, 0], Pixel(entry, 80, 0));
        Assert.Equal([255, 0, 0], Pixel(entry, 2, 209));
        Assert.Equal([0, 0, 0], Pixel(entry, 250, 217));
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 250, 217));
    }

    // With a layer that moves at half the speed, each fourth frame brings in a column and a row of both planes.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Diagonal_scroll_publishes_the_edges_of_every_plane_with_animation_a_full_SAT_and_64_window_changes(int planes)
    {
        Room(1, 1, 1, [1]);
        File.Move(PathOf("room.tmx"), PathOf("small.tmx"));
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (0, 0, 0));
        Font();
        TestPng.Write(PathOf("block.nes.png"), 8, 8, (_, _) => (255, 255, 255));
        TestPng.Write(PathOf("tiles.png"), 64, 16, (x, _) => (x / 16) switch
        {
            0 => ((byte)255, (byte)0, (byte)0),
            1 => ((byte)0, (byte)255, (byte)0),
            2 => ((byte)0, (byte)0, (byte)255),
            _ => ((byte)255, (byte)255, (byte)0),
        });
        var gids = Enumerable.Range(0, 48 * 48).Select(i => (i % 48 + i / 48 * 2) % 5 < 2 ? 1 : 3).ToArray();
        var far = LayeredMap.Mixed(48 * 48, 1, 3, 4);
        if (planes == 2)
            for (int i = 0; i < gids.Length; i += 3) gids[i] = 0;
        string behind = planes == 1 ? "" : $"""<layer name="far" parallaxx="0.5" parallaxy="0.5" width="48" height="48"><data encoding="csv">{string.Join(',', far)}</data></layer>""";
        File.WriteAllText(PathOf("room.tmx"), $$"""
            <map orientation="orthogonal" width="48" height="48" tilewidth="16" tileheight="16" parallaxoriginx="128" parallaxoriginy="112">
             <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
             <tileset firstgid="1" name="tiles" tilewidth="16" tileheight="16" tilecount="4" columns="4">
              <image source="tiles.png" width="64" height="16"/>
              <tile id="0"><animation><frame tileid="0" duration="17"/><frame tileid="1" duration="17"/></animation></tile>
             </tileset>
             {{behind}}
             <layer name="scene" width="48" height="48"><data encoding="csv">{{string.Join(',', gids)}}</data></layer>
            </map>
            """);
        string Program(string scenes, string start) => $$"""
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            {{scenes}}
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Block = Sprite.Asset("block.png");
            void Main()
            {
                Video.Init();
                {{start}}
                i16 pos = 0;
                i16 step = 4;
                while (true)
                {
                    Color(0, 0);
                    pos += step;
                    Camera.SetPosition(pos, pos);
                    Camera.Apply();
                    for (u8 i in 0..64) { Sprite.Draw(Block, 24, i * 3, 0); }
                    if ((pos & 4) != 0)
                    {
                        Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                        Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    }
                    else
                    {
                        Hud.Print(Ui, 0, 0, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");
                        Hud.Print(Ui, 0, 1, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");
                    }
                    Video.WaitVBlank();
                    if (pos == Scene.Width() - Viewport.Width) { step = -4; }
                }
            }
            """;
        // A late scene must still fit the same blank. Screen.Frame checks every VRAM write.
        string others = string.Join("\n", Enumerable.Range(0, 220).Select(i => $"SceneAsset Extra{i} = Scene.Load(\"small.tmx\");"));
        var many = new Screen(Build(Program(others, "Scene.BeginActivate(Stage); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")));
        for (int i = 0; i < 50; i++) many.Frame();
        Assert.True(many.WindowWrites >= 128 && many.PlaneWrites >= 62 * planes && many.UploadFrames >= 2,
            "The late room must animate under a scrolling map and a busy window.");
        var screen = new Screen(Build(Program("", "")));
        Assert.Equal(Expected(4), screen.FirstPicture());
        for (int position = 8; position <= 512; position += 4)
            Assert.Equal(Expected(position), screen.Frame());
        for (int position = 508; position >= 0; position -= 4)
            Assert.Equal(Expected(position), screen.Frame());
        Assert.Equal(62 * planes, screen.PeakPlaneWrites);

        byte[] Expected(int position)
        {
            var image = new byte[256 * 224 * 3];
            var odd = (position & 4) != 0;
            for (int y = 0; y < 208; y++)
            for (int x = 0; x < 256; x++)
            {
                int tile = gids[(position + y) / 16 * 48 + (position + x) / 16];
                if (tile == 0) tile = far[(position / 2 + y) / 16 * 48 + (position / 2 + x) / 16];
                byte[] color = tile switch { 3 => [0, 0, 255], 4 => [255, 255, 0], _ => odd ? [0, 255, 0] : [255, 0, 0] };
                color.CopyTo(image, (y * 256 + x) * 3);
            }
            for (int y = 0; y < 197; y++) Array.Fill(image, (byte)255, 3 * (y * 256 + 24), 24);
            var row = new string(odd ? 'A' : 'B', 32);
            return WithWindow(image, row, row);
        }
    }

    [Fact]
    public void Animated_tiles_take_turns_and_freezing_keeps_the_waiting_frame()
    {
        TestPng.Write(PathOf("tiles.png"), 64, 16, (x, _) => x < 32
            ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)255, (byte)0));
        File.WriteAllText(PathOf("room.tmx"), """
            <map orientation="orthogonal" width="2" height="1" tilewidth="16" tileheight="16">
             <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
             <tileset firstgid="1" name="tiles" tilewidth="16" tileheight="16" tilecount="4" columns="4">
              <image source="tiles.png" width="64" height="16"/>
              <tile id="0"><animation><frame tileid="0" duration="17"/><frame tileid="2" duration="100"/></animation></tile>
              <tile id="1"><animation><frame tileid="1" duration="17"/><frame tileid="3" duration="100"/></animation></tile>
             </tileset>
             <layer name="scene" width="2" height="1"><data encoding="csv">1,2</data></layer>
            </map>
            """);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.WaitVBlank();
                BackgroundAnimation.SetEnabled(false);
                Video.WaitVBlank();
                BackgroundAnimation.SetEnabled(true);
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 255, 0], Pixel(image, 112, 104));
        Assert.Equal([255, 0, 0], Pixel(image, 128, 104));
        Assert.Equal(image, screen.Frame());
        Assert.Equal([0, 255, 0], Pixel(screen.Frame(), 128, 104));
    }

    [Fact]
    public void A_fast_jump_rebuilds_the_far_corner_and_queues_raw_writes_safely()
    {
        Font();
        var gids = new int[320 * 128];
        gids[^1] = gids[^321] = 1;
        Room(320, 128, 1, gids, """<property name="retrosharpCollision" value="Solid"/>""");
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Camera.SetPosition(Scene.Width() - 256, Scene.Height() - 208);
                Camera.Apply();
                if (Camera.AabbOverlaps(248, 1016, 8, 8, CollisionFlag.Solid)
                    && Camera.AabbHitTop(248, 1016, 8, 8, CollisionFlag.Solid) == 1016)
                {
                    for (u8 i in 0..64) { Sprite.Draw(Dot, 24, i * 3, 0); }
                }
                Color(0, 0);
                for (u8 i in 0..64) { Cell(i, 30, 0); }
                Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 255, 207));
        Assert.Equal([0, 255, 0], Pixel(image, 24, 0));
        // The last two world rows occupy ring rows 30 and 31. The raw
        // batch erases the tile at column 63 of row 30 and leaves 31 intact.
        var settled = screen.Frame();
        Assert.Equal([0, 0, 0], Pixel(settled, 255, 199));
        Assert.Equal([255, 0, 0], Pixel(settled, 255, 207));
        Assert.Equal(64, screen.WindowWrites);
        Assert.Equal(64, screen.PlaneWrites);
    }

    [Fact]
    public void Follow_window_places_the_first_picture_at_the_requested_screen_coordinates()
    {
        var gids = new int[96 * 40];
        gids[12 * 96 + 64] = 1;
        Room(96, 40, 1, gids);
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            struct Player : ICameraTarget
            {
                pure i16 X() => 520;
                pure i16 Y() => 96;
            }
            struct Walk : IGame
            {
                Player player;
                void Start()
                {
                    Camera.SetFollowWindow(72, 80, 32, 48);
                    Camera.Follow(player);
                }
                void Draw() { Sprite.Draw(Dot, Camera.ScreenX(player.X()), Camera.ScreenY(player.Y()), 0); }
                void Update() { }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 72, 48));
        Assert.Equal([0, 255, 0], Pixel(image, 80, 48));
    }

    [Fact]
    public void A_resumed_follow_brings_the_camera_back_to_its_target()
    {
        var gids = new int[96 * 40];
        gids[12 * 96 + 64] = 1;
        Room(96, 40, 1, gids);
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            struct Player : ICameraTarget
            {
                pure i16 X() => 520;
                pure i16 Y() => 96;
            }
            struct Walk : IGame
            {
                Player player;
                u8 step;
                void Start()
                {
                    Camera.SetFollowWindow(80, 80, 48, 48);
                    Camera.Follow(player);
                }
                void Draw() { }
                void Update()
                {
                    if (step < 60) { step += 1; }
                    if (step == 1) { Camera.SetPosition(424, 48); }
                    if (step == 30) { Camera.ResumeFollow(); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 72, 48));
        for (var frame = 0; frame < 20; frame++) { screen.Frame(); }
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 88, 48));
        for (var frame = 0; frame < 40; frame++) { screen.Frame(); }
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 72, 48));
    }

    [Fact]
    public void The_first_room_picture_has_the_followed_sprite_and_the_camera_moves_with_it()
    {
        var gids = new int[32 * 30];
        gids[0] = gids[29 * 32] = 1;
        Room(32, 30, 1, gids);
        TestPng.Write(PathOf("blocks.png"), 8, 8, (_, _) => (255, 0, 0));
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (0, 255, 0));
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            struct Player : ICameraTarget
            {
                i16 y;
                pure i16 X() => 16;
                pure i16 Y() => y;
            }
            struct Walk : IGame
            {
                Player player;
                void Start()
                {
                    player.y = 224;
                    Camera.SetPosition(0, 16);
                    Camera.Follow(player);
                    Camera.SetFollowProfile(0, 0, 1, 1, true, true);
                }
                void Draw() { Sprite.Draw(Dot, 16, Camera.ScreenY(player.y), 0); }
                void Update() { if (Input.IsDown(Button.Up)) { player.y = 8; } }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        var bottom = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(bottom, 0, 223));
        Assert.Equal([0, 255, 0], Pixel(bottom, 16, 208));
        for (int i = 0; i < 30; i++) screen.Frame("up");
        var top = screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(top, 0, 0));
        Assert.Equal([0, 255, 0], Pixel(top, 16, 8));
    }

    [Fact]
    public void The_fifth_full_palette_reports_the_room_declaration()
    {
        Room(5, 1, 5, [1, 2, 3, 4, 5]);
        TestPng.Write(PathOf("blocks.png"), 40, 8, (x, y) =>
        {
            int color = (x % 8 + y * 8) % 15;
            return ((byte)(color % 8 * 36), (byte)(color / 8 * 255), (byte)(x / 8 * 36));
        });
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); Video.WaitVBlank(); }
            """));
        RoomLimit(error, "palette");
        Assert.Contains("blocks.png", error.Message);
    }

    [Fact]
    public void A_room_past_the_patterns_left_by_resident_sprites_reports_its_declaration()
    {
        Room(16, 1, 16, Enumerable.Range(1, 16).ToArray());
        TestPng.Write(PathOf("blocks.png"), 128, 8, (x, y) => (x % 8 + y * 8 == x / 8 ? (byte)255 : (byte)0, 0, 0));
        TestSprite.Write(PathOf("actor.aseprite"), 32, 32, 95, Ink);
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Actor = Sprite.Asset("actor.aseprite");
            void Main() { Sprite.Draw(Actor, 0, 0, 94); Video.WaitVBlank(); }
            """));
        RoomLimit(error, "1535");
    }

    private static void RoomLimit(CompilerDiagnosticException error, string limit)
    {
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, diagnostic.Code);
        Assert.Contains("room.tmx", diagnostic.Message);
        Assert.Contains(limit, diagnostic.Message);
        Assert.Equal(1, diagnostic.Location.Document!.PositionOf(diagnostic.Location.Start).Line);
    }

    [Fact]
    public void A_fixed_board_keeps_the_last_write_under_a_page()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Text.Print(Ui, 0, 0, "A");
                Tilemap.Set(0, 0, 3);
                u8 x = 1;
                Text.Print(Ui, x, 0, "A");
                Tilemap.Set(x, 0, 3);
                x = 2;
                Tilemap.Set(x, 0, 3);
                Text.Print(Ui, x, 0, "A");
                Video.WaitVBlank();
                Scene.Cover();
                Text.Print(Ui, x, 0, "B");
                Video.WaitVBlank();
                Scene.Uncover();
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 0, 0], Pixel(image, 2, 1));
        Assert.Equal([0, 0, 0], Pixel(image, 10, 1));
        Assert.Equal([255, 0, 0], Pixel(image, 18, 1));
        Assert.NotEqual(image, screen.Frame());
        Assert.Equal(image, screen.Frame());
    }

    [Fact]
    public void A_fixed_board_keeps_the_hud_and_orders_text_and_tiles_even_after_a_full_queue()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                Text.Print(Ui, 0, 0, "A");
                Tilemap.Set(0, 0, 3);
                Video.WaitVBlank();
                u8 x = 0;
                for (u8 i in 0..64) { Tilemap.Set(x, 0, 0); }
                Text.Print(Ui, x, 0, "A");
                u8 y = 27;
                Text.Print(Ui, 2, y, "A");
                y = 2;
                Text.Print(Ui, 4, y, "A");
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 0, 0], Pixel(image, 2, 1));
        Assert.Equal([255, 0, 0], Pixel(image, 2, 217));
        screen.Frame();
        var after = screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(after, 2, 1));
        Assert.Equal([255, 0, 0], Pixel(after, 18, 217));
        Assert.Equal([255, 0, 0], Pixel(after, 34, 17));
    }

    [Fact]
    public void A_fixed_board_queues_dynamic_text_without_reserving_a_screen_of_ram()
    {
        Font();
        var program = Prepare("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Tilemap.Set(0, 1, 3);
                u8 x = 1;
                u8 y = 2;
                Text.Print(Ui, x, y, "A");
                Video.WaitVBlank();
            }
            """);
        Assert.DoesNotContain(program.Warnings, warning => warning.Code == DiagnosticCodes.CostlyConstruct);
    }

    [Fact]
    public void A_fixed_board_publishes_the_backdrop_even_without_a_tile_or_wait()
    {
        var screen = new Screen(Build("""
            BackgroundPalette Ink = Palette.Background(0, 1, 1, 2, 3);
            void Main() { }
            """));
        screen.FirstPicture();
        Assert.InRange(Pixel(screen.Frame(), 0, 0)[0], 140, 200);
    }

    [Fact]
    public void A_fixed_board_draws_the_fill_and_the_undrawn_sheet_in_declaration_order()
    {
        Font();
        TestPng.Write(PathOf("cells.png"), 16, 16, (x, y) => (x / 8, y / 8) switch
        {
            (0, 0) => (255, 0, 0),
            (1, 0) => (0, 255, 0),
            _ => (0, 0, 255)
        });
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            BackgroundPalette Paper = Palette.Background(0, 3, 0, 1, 2);
            SpriteAsset Cells = Sprite.Asset("cells.png");
            void Main()
            {
                Tilemap.Fill(0, 0, 3, 2, 1);
                Tilemap.Set(1, 0, 6);
                Tilemap.Set(2, 0, 6 + (TileLayout.SpriteColumnsFirst != 0 ? 2 : 1));
                Text.Print(Ui, 5, 1, "A");
                Video.Present();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 42, 9));
        Assert.Equal([0, 0, 0], Pixel(image, 24, 0));
        Assert.Equal([255, 255, 255], Pixel(image, 23, 15));
        Assert.Equal([255, 0, 0], Pixel(image, 8, 0));
        Assert.Equal([0, 255, 0], Pixel(image, 16, 0));
    }

    [Fact]
    public void A_fixed_board_orders_text_and_tiles_in_the_same_cell()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Text.Print(Ui, 1, 0, "A");
                Tilemap.Set(1, 0, 0);
                Video.WaitVBlank();
                u8 x = 1;
                Tilemap.Set(x, 0, 0);
                Text.Print(Ui, x, 0, "A");
                Video.WaitVBlank();
                Text.Print(Ui, x, 0, "A");
                Tilemap.Set(x, 0, 0);
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(WhiteScreen(), screen.FirstPicture());
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 10, 1));
        Assert.Equal(WhiteScreen(), screen.Frame());
    }

    [Fact]
    public void A_fixed_board_shows_queued_tiles_and_both_scroll_axes_on_the_next_frame()
    {
        var screen = new Screen(Build("""
            BackgroundPalette Board = Palette.Background(0, 0, 3, 2, 1);
            void Main()
            {
                u8 x = 1;
                Tilemap.Set(x, 2, 1);
                Tilemap.Fill(1, 2, 2, 1, 0);
                Video.WaitVBlank();
                Tilemap.Set(x, 2, 1);
                Tilemap.SetScroll(7, 15);
                Video.WaitVBlank();
                Tilemap.SetScroll(0, 0);
                Video.WaitVBlank();
            }
            """));
        var first = screen.FirstPicture();
        Assert.Equal([255, 255, 255], Pixel(first, 8, 16));
        var moved = screen.Frame();
        Assert.Equal([255, 255, 255], Pixel(moved, 0, 1));
        Assert.Equal([255, 255, 255], Pixel(moved, 1, 0));
        Assert.Equal([0, 0, 0], Pixel(moved, 1, 1));
        Assert.Equal([0, 0, 0], Pixel(screen.Frame(), 8, 16));
    }

    [Fact]
    public void A_fixed_board_scroll_without_a_wait_publishes_the_view()
    {
        var screen = new Screen(Build("""
            void Main()
            {
                Tilemap.Set(1, 1, 3);
                Tilemap.SetScroll(8, 8);
            }
            """));
        screen.FirstPicture();
        screen.Frame();
        Assert.Equal([0, 0, 0], Pixel(screen.Frame(), 0, 0));
    }

    [Fact]
    public void A_logical_sprite_ramp_colors_the_hardware_sprite_without_changing_the_backdrop()
    {
        var screen = new Screen(Build("""
            [intrinsic("sprite_entry_set")] extern void Entry(u8 slot, u8 x, u8 y, u8 tile, u8 attrs);
            BackgroundPalette Paper = Palette.Background(0, 3, 0, 1, 2);
            SpritePalette Ink = Palette.Sprite(0, 0, 0, 3, 2);
            void Main()
            {
                Entry(0, 16, 8, 1, 32);
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([0, 0, 0], Pixel(image, 0, 0));
        Assert.Equal([255, 255, 255], Pixel(image, 16, 8));
    }

    // Its own file has twice the steps of the other consoles' and two more drawings to blink (#366).
    [Fact]
    public void The_named_animations_sample_plays_the_drawings_of_its_own_file_at_the_same_pace()
    {
        var screen = new Screen(BuildSample(NamedAnimationsScenario.Folder, "animations.rcs"));
        screen.FirstPicture();

        NamedAnimationsScenario.AssertPlays(
            right => Drawn(screen.Frame(right ? "right" : "")),
            walk: ([3, 3, 3, 3, 3, 3, 3, 3], 8),
            rest: ([54, 3, 6, 3], 3));
    }

    // Its own file has eight drawings for each walk, and the same parts, point and variants as the other consoles' (#446).
    [Fact]
    public void The_character_parts_sample_walks_blinks_and_changes_shield_with_the_drawings_of_its_own_file_in_parts()
    {
        var image = BuildSample(CharacterPartsScenario.Folder, "character-parts.rcs");
        Assert.Equal("in parts", Assert.Single(Forms(image)).Chosen.Form);
        var screen = new Screen(image);
        screen.FirstPicture();

        CharacterPartsScenario.AssertPlays(buttons => Drawn(screen.Frame(string.Join(' ', buttons))), side: 8, front: 8);
    }

    // The pixels that are not of the background, which shows at the corner.
    private static Dictionary<(int X, int Y), int> Drawn(byte[] picture)
    {
        int At(int x, int y) => BitConverter.ToInt32([.. Pixel(picture, x, y), 0]);
        return (from y in Enumerable.Range(0, 224) from x in Enumerable.Range(0, 256) where At(x, y) != At(0, 0) select (x, y))
            .ToDictionary(at => at, at => At(at.x, at.y));
    }

    private MegaDriveImage BuildSample(string directory, string name)
    {
        var source = File.ReadAllText(TestRepository.File($"{directory}/{name}"));
        return MegaDriveRomCompiler.Compile(Prepare(source[(source.IndexOf(';') + 1)..], TestRepository.Path(directory)), new Portable2DMegaDriveLowering());
    }

    [Theory]
    [InlineData("SpriteAsset Hero = Sprite.Asset(\"broken.png\");", "Hero", "broken.png")]
    [InlineData("MusicAsset Theme = Music.Asset(\"broken.vgm\");", "Theme", "broken.vgm")]
    public void A_damaged_resource_points_back_to_its_declaration(string declaration, string name, string file)
    {
        File.WriteAllText(PathOf(file), "bad");
        var error = DiagnosticAssert.ThrowsInFile(() => Build(declaration + "\nvoid Main() { Video.Init(); }"),
            DiagnosticCodes.ResourceFileInvalid, PathOf(file));
        var note = Assert.Single(error.Diagnostics[0].Notes);
        Assert.Equal($"resource '{name}' declared here", note.Message);
        Assert.Equal(declaration, note.Location.Document!.Text.Substring(note.Location.Start, note.Location.Length));
    }

    [Fact]
    public void A_pose_is_the_drawing_of_its_tag_at_a_constant_or_a_run_time_number()
    {
        AnimationPosesScenario.WriteArt(folder.FullName);
        var source = AnimationPosesScenario.Source;
        var picture = new Screen(Build(source[(source.IndexOf(';') + 1)..])).FirstPicture();

        AnimationPosesScenario.AssertShown((x, y) => !Pixel(picture, x, y).SequenceEqual(Pixel(picture, 0, 0)));
        DiagnosticAssert.ThrowsAt(() => Build(source[(source.IndexOf(';') + 1)..].Replace("1 + 1", "1 + 2")), DiagnosticCodes.SdkArgumentOutOfRange, "1 + 2");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("md")]
    public void A_point_of_the_art_is_where_the_frame_and_the_flips_of_a_draw_put_it(string? ownFile)
    {
        SpritePointsScenario.WriteArt(folder.FullName, ownFile);
        var source = SpritePointsScenario.Source;
        var picture = new Screen(Build(source[(source.IndexOf(';') + 1)..])).FirstPicture();

        SpritePointsScenario.AssertShown(ownFile is not null, (x, y) => !Pixel(picture, x, y).SequenceEqual(Pixel(picture, 0, 0)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("md")]
    public void An_animation_over_another_shows_the_parts_of_both_in_both_facings(string? ownFile)
    {
        AnimationsOverScenario.WriteArt(folder.FullName, ownFile);
        var source = AnimationsOverScenario.Source;
        var picture = new Screen(Build(source[(source.IndexOf(';') + 1)..])).FirstPicture();

        int At(int x, int y) => BitConverter.ToInt32([.. Pixel(picture, x, y), 0]);
        AnimationsOverScenario.AssertShown((x, y) => At(x, y) == At(0, 0) ? null : At(x, y));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("md")]
    public void A_variant_put_on_a_character_is_all_it_shows_of_its_part_in_every_frame(string? ownFile)
    {
        SpriteVariantsScenario.WriteArt(folder.FullName, ownFile);

        AssertPlays(SpriteVariantsScenario.Source, looks: 7, frames: 90);
    }

    [Fact]
    public void A_character_of_68_drawings_shows_each_of_two_swords_with_each_of_two_shields_in_all_of_them()
    {
        WideFramesScenario.WriteCombinations(folder.FullName);

        AssertPlays(WideFramesScenario.Combinations, WideFramesScenario.CombinationsShown, frames: 200);
    }

    [Fact]
    public void An_animation_of_the_last_frames_of_a_file_of_300_plays_alone_and_under_another()
    {
        WideFramesScenario.WriteAnimations(folder.FullName);

        AssertPlays(WideFramesScenario.Animations, WideFramesScenario.AnimationsShown, frames: 200);
    }

    private void AssertPlays(string source, int looks, int frames)
    {
        var screen = new Screen(Build(source[(source.IndexOf(';') + 1)..]));
        screen.FirstPicture();

        SpriteVariantsScenario.AssertPlays(() =>
        {
            var picture = screen.Frame();
            int At(int x, int y) => BitConverter.ToInt32([.. Pixel(picture, x, y), 0]);
            return (x, y) => At(x, y) == At(0, 0) ? null : At(x, y);
        }, looks, frames);
    }

    [Fact]
    public void The_report_gives_the_frames_and_the_tiles_that_each_variant_the_program_uses_adds()
    {
        SpriteVariantsScenario.WriteKnight(folder.FullName);
        var source = SpriteVariantsScenario.ReportSource;

        SpriteVariantsScenario.AssertReported(Build(source[(source.IndexOf(';') + 1)..]).Sections, tiles: 1);
    }

    [Fact]
    public void A_character_in_parts_says_so_in_the_report_with_what_each_form_takes()
    {
        AnimationsOverScenario.WriteArt(folder.FullName, null);
        var source = AnimationsOverScenario.Source;

        // Whole, the other sprite of the program, has no animation over another: it has one form and no entry.
        var hero = Assert.Single(Forms(Build(source[(source.IndexOf(';') + 1)..])));

        Assert.Equal(("Hero", "Mega Drive starts from a character in parts, and it fits"), (hero.Name, hero.DecidedBy));
        // A tile for the legs, wherever a frame puts them, two for the heads and one for the shield, with the lists of
        // the 11 frames, against 11 frames of 4 tiles.
        Assert.Equal(new BuildReportSpriteFormCost("in parts", 4, 4 * 32 + 11 * 2 + 322, 3, 2, 16), hero.Chosen);
        Assert.Equal(new BuildReportSpriteFormCost("whole", 44, 44 * 32, 1, 1, 16), hero.Other);
    }

    [Fact]
    public void Frames_of_a_character_in_parts_that_show_the_same_share_their_list()
    {
        WriteParts(16, 16, 2, [TestAseprite.Cel.Of(0, 15, 3, "3")]);

        var hero = Assert.Single(Forms(Build(PartsSource())));

        // A tile for the part and one for each head. Five frames, the two of the walk, the blink and it over each of
        // the walk, lead to three lists: two of two pieces, 12 bytes each, and one of one, each with its end.
        Assert.Equal(new BuildReportSpriteFormCost("in parts", 3, 3 * 32 + 5 * 2 + 26 + 14 + 26, 2, 2, 16), hero.Chosen);
    }

    [Fact]
    public void A_character_in_parts_shows_the_same_under_each_flip_as_one_stored_whole()
    {
        AnimationsOverScenario.WriteArt(folder.FullName, null);
        var screen = new Screen(Build("""
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            SpriteAsset Whole = Sprite.Asset("whole.aseprite");
            AnimationClip Walk = Animation.Clip(Hero, "walk");
            AnimationClip Blink = Animation.Clip(Hero, "blink");
            void Main() {
                Video.Init();
                while (true) {
                    // The closed eyes over the first drawing of the walk, kept and then drawn four times.
                    SpriteFrame frame = Animation.Over(Blink, 0, Walk, 0);
                    for (u8 at in 0..4) {
                        i16 y = 12 + at * 24;
                        Sprite.DrawTransformed(Hero, 16, y, frame, (at & 1) != 0, at >= 2);
                        Sprite.DrawTransformed(Whole, 48, y, 0, (at & 1) != 0, at >= 2);
                    }
                    Video.WaitVBlank();
                }
            }
            """));
        var picture = screen.FirstPicture();

        for (var at = 0; at < 4; at++)
        {
            int[] Shown(int x) => [.. from row in Enumerable.Range(8 + at * 24, 24) from column in Enumerable.Range(x, 24) select BitConverter.ToInt32([.. Pixel(picture, column, row), 0])];
            Assert.Equal(Shown(44), Shown(12));
            Assert.InRange(Shown(12).Distinct().Count(), 3, 4);
        }
    }

    [Fact]
    public void A_character_in_parts_past_an_edge_shows_what_one_stored_whole_shows_inside()
    {
        AnimationsOverScenario.WriteArt(folder.FullName, null);
        var screen = new Screen(Build("""
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            SpriteAsset Whole = Sprite.Asset("whole.aseprite");
            AnimationClip Walk = Animation.Clip(Hero, "walk");
            AnimationClip Blink = Animation.Clip(Hero, "blink");
            void Main() {
                Video.Init();
                while (true) {
                    SpriteFrame frame = Animation.Over(Blink, 0, Walk, 0);
                    Sprite.Draw(Hero, -5, -3, frame, false);
                    Sprite.Draw(Whole, 59, 61, 0, false);
                    Sprite.Draw(Hero, 249, 215, frame, true);
                    Sprite.Draw(Whole, 185, 151, 0, true);
                    // Far enough past the right and the bottom for the sprite table's coordinates to come round to (16, 100).
                    Sprite.Draw(Hero, 528, 100, frame, false);
                    Sprite.Draw(Hero, 16, 1124, frame, false);
                    Video.WaitVBlank();
                }
            }
            """));
        var picture = screen.FirstPicture();

        // Each corner of the screen against the same pixels 64 away, where the whole one shows them all.
        int[] Shown(int left, int top, int width, int height) =>
            [.. from row in Enumerable.Range(top, height) from column in Enumerable.Range(left, width) select BitConverter.ToInt32([.. Pixel(picture, column, row), 0])];
        Assert.Equal(Shown(64, 64, 16, 16), Shown(0, 0, 16, 16));
        Assert.Equal(Shown(176, 144, 16, 16), Shown(240, 208, 16, 16));
        Assert.InRange(Shown(0, 0, 16, 16).Distinct().Count(), 3, 4);
        Assert.InRange(Shown(240, 208, 16, 16).Distinct().Count(), 3, 4);
        Assert.Single(Shown(0, 90, 256, 40).Distinct());
    }

    [Fact]
    public void A_character_in_parts_glows_as_one_stored_whole_does()
    {
        AnimationsOverScenario.WriteArt(folder.FullName, null);
        var screen = new Screen(Build("""
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            SpriteAsset Whole = Sprite.Asset("whole.aseprite");
            AnimationClip Walk = Animation.Clip(Hero, "walk");
            AnimationClip Blink = Animation.Clip(Hero, "blink");
            void Main() {
                Video.Init();
                while (true) {
                    SpriteFrame frame = Animation.Over(Blink, 0, Walk, 0);
                    Sprite.Draw(Hero, 16, 16, frame, true, effect: Effect.Glow);
                    Sprite.Draw(Whole, 48, 16, 0, true, effect: Effect.Glow);
                    Sprite.Draw(Hero, 80, 16, frame, true);
                    Video.WaitVBlank();
                }
            }
            """));
        // The glow comes and goes: every picture of a while shows both alike, and some of them lighter than the plain one.
        var pictures = Enumerable.Range(0, 24).Select(at => at == 0 ? screen.FirstPicture() : screen.Frame()).ToArray();

        static int[] Shown(byte[] picture, int x) =>
            [.. from row in Enumerable.Range(12, 24) from column in Enumerable.Range(x, 24) select BitConverter.ToInt32([.. Pixel(picture, column, row), 0])];
        Assert.All(pictures, picture => Assert.Equal(Shown(picture, 44), Shown(picture, 12)));
        Assert.Contains(pictures, picture => !Shown(picture, 76).SequenceEqual(Shown(picture, 12)));
    }

    [Fact]
    public void A_character_whose_parts_pass_the_sprite_pixels_of_a_line_is_stored_whole()
    {
        // Five bars as wide as the frame, one under another: each takes two sprites of 32 pixels on the lines they share.
        WriteParts(64, 8, [.. Enumerable.Range(0, 5).Select(bar => TestAseprite.Cel.Of(bar, 0, bar, new string('3', 64)))]);

        var image = Build(PartsSource());

        var hero = Assert.Single(Forms(image));
        Assert.Equal(("whole", "in parts it takes 328 sprite pixels on a line, of 256"), (hero.Chosen.Form, hero.DecidedBy));
        Assert.Equal((2, 64), (hero.Chosen.Sprites, hero.Chosen.SpritePixelsOnALine));
        Assert.Equal(("in parts", 11, 328), (hero.Other!.Form, hero.Other.Sprites, hero.Other.SpritePixelsOnALine));
        AssertPartsShown(new Screen(image).FirstPicture(), 63, 4);
    }

    [Fact]
    public void A_character_with_more_parts_than_the_table_has_sprites_is_stored_whole()
    {
        WriteParts(16, 16, [.. Enumerable.Range(0, 64).Select(dot => TestAseprite.Cel.Of(dot, dot % 16, dot / 16, "3"))]);

        var image = Build(PartsSource());

        var hero = Assert.Single(Forms(image));
        Assert.Equal(("whole", "in parts it takes 65 hardware sprites, of 64"), (hero.Chosen.Form, hero.DecidedBy));
        Assert.Equal(1, hero.Chosen.Sprites);
        AssertPartsShown(new Screen(image).FirstPicture(), 15, 3);
    }

    [Fact]
    public void Characters_in_parts_whose_draws_pass_the_table_are_stored_whole()
    {
        WriteParts(16, 16, TestAseprite.Cel.Of(0, 0, 0, "3"), TestAseprite.Cel.Of(1, 15, 3, "3"));
        static string Draws(int count) => string.Concat(Enumerable.Range(0, count).Select(at => $"Sprite.Draw(Hero, 0, {at * 9}, frame, false);\n"));

        // Each draw takes three sprites: 21 of them fit the 64 of the table, and 22 do not.
        var fits = Assert.Single(Forms(Build(PartsSource(Draws(21)))));
        var image = Build(PartsSource(Draws(22)));

        Assert.Equal("in parts", fits.Chosen.Form);
        var hero = Assert.Single(Forms(image));
        Assert.Equal(("whole", "in parts the program's draws take 66 hardware sprites, of 64"), (hero.Chosen.Form, hero.DecidedBy));
        AssertPartsShown(new Screen(image).FirstPicture(), 15, 3);
    }

    [Fact]
    public void Characters_in_parts_whose_draws_pass_the_sprites_of_a_line_are_stored_whole()
    {
        WriteParts(16, 16, TestAseprite.Cel.Of(0, 15, 3, "3"));
        static string Draws(int count) => string.Concat(Enumerable.Range(0, count).Select(at => $"Sprite.Draw(Hero, {at * 20}, 0, frame, false);\n"));

        // Each draw puts the part and the head on the lines they share: 8 of them fit the 16 of a line, and 9 do not.
        var fits = Assert.Single(Forms(Build(PartsSource(Draws(8)))));
        var image = Build(PartsSource(Draws(9)));

        Assert.Equal("in parts", fits.Chosen.Form);
        var hero = Assert.Single(Forms(image));
        Assert.Equal(("whole", "in parts the program's draws take 18 hardware sprites on a line, of 16"), (hero.Chosen.Form, hero.DecidedBy));
        AssertPartsShown(new Screen(image).FirstPicture(), 15, 3);
    }

    [Fact]
    public void A_character_whose_lists_pass_what_a_frame_reaches_is_stored_whole()
    {
        // 60 dots under a head that is elsewhere in each of the 45 frames of the walk: 45 lists of 61 pieces, the one
        // of the blink and the one the blink over each frame of the walk shares.
        var art = Enumerable.Range(0, 60).Aggregate(new TestAseprite(16, 16), (art, part) => art.Layer($"part{part}")).Layer("head");
        Enumerable.Range(0, 45).Aggregate(art, (art, step) => art.Frame(50,
                [.. Enumerable.Range(0, 60).Select(dot => TestAseprite.Cel.Of(dot, dot % 16, dot / 16, "3")), TestAseprite.Cel.Of(60, step % 16, 8 + step / 16, "1")]))
            .Frame(100, TestAseprite.Cel.Of(60, 0, 6, "4"))
            .Tag("walk", 0, 44).Tag("blink", 45, 45)
            .Write(folder.FullName, "hero.aseprite");

        var image = Build(PartsSource());

        var hero = Assert.Single(Forms(image));
        Assert.Equal(("whole", $"in parts its lists of pieces take {91 * 2 + 46 * (61 * 12 + 2) + 14} bytes, of 32767"), (hero.Chosen.Form, hero.DecidedBy));
        AssertPartsShown(new Screen(image).FirstPicture(), 11, 3);
    }

    [Fact]
    public void A_character_with_a_translucent_part_over_another_is_stored_whole()
    {
        // The head, half seen, lies over the bar: one picture mixes the two colors, and two sprites cannot.
        static TestAseprite.Cel Dot(int layer, byte alpha) => new(layer, 0, 6, 1, 1, [layer == 0 ? (byte)0 : (byte)255, 0, 0, alpha]);
        new TestAseprite(16, 16, depth: 32).Layer("bar").Layer("head")
            .Frame(100, Dot(0, 255), Dot(1, 128)).Frame(100, Dot(1, 128))
            .Tag("walk", 0, 0).Tag("blink", 1, 1)
            .Write(folder.FullName, "hero.aseprite");

        var hero = Assert.Single(Forms(Build(PartsSource())));

        Assert.Equal(("whole", "translucent pixels of one part lie over another, and separate sprites cannot mix them"), (hero.Chosen.Form, hero.DecidedBy));
    }

    [Fact]
    public void A_character_is_stored_whole_in_a_program_that_shows_sprite_tiles_as_background()
    {
        WriteParts(16, 16, TestAseprite.Cel.Of(0, 15, 3, "3"));

        var hero = Assert.Single(Forms(Build(PartsSource().Replace("Video.Init();", "Video.Init(); Tilemap.Set(1, 0, 6);"))));

        Assert.Equal(("whole", "the program shows sprite tiles as background cells, which number the tiles of whole frames"), (hero.Chosen.Form, hero.DecidedBy));
    }

    [Fact]
    public void A_character_that_fits_neither_in_parts_nor_whole_is_refused_with_what_each_form_takes()
    {
        WriteParts(288, 8, [.. Enumerable.Range(0, 5).Select(bar => TestAseprite.Cel.Of(bar, 0, bar, new string('3', 288)))]);

        var error = DiagnosticAssert.ThrowsInFile(() => Build(PartsSource()), DiagnosticCodes.ResourceLimitExceeded, PathOf("hero.aseprite"));

        Assert.Equal("Mega Drive sprite 'Hero' fits in neither form: in parts it takes 46 hardware sprites on a line, of 16; whole it takes 288 sprite pixels on a line, of 256. "
            + "Give its frames fewer or narrower parts, or split it into several sprites.", error.Diagnostics[0].Message);
    }

    // A character of the given parts under a head, the last layer: its walk draws them all with a white head, and its
    // blink only a red head, both at the row 6 of the first column.
    private void WriteParts(int width, int height, params TestAseprite.Cel[] parts) => WriteParts(width, height, 1, parts);

    // The same with a walk of several frames, all alike.
    private void WriteParts(int width, int height, int walk, TestAseprite.Cel[] parts)
    {
        var head = parts.Max(part => part.Layer) + 1;
        var art = Enumerable.Range(0, head).Aggregate(new TestAseprite(width, height), (art, part) => art.Layer($"part{part}")).Layer("head");
        Enumerable.Range(0, walk).Aggregate(art, (art, _) => art.Frame(100, [.. parts, TestAseprite.Cel.Of(head, 0, 6, "1")]))
            .Frame(100, TestAseprite.Cel.Of(head, 0, 6, "4"))
            .Tag("walk", 0, walk - 1).Tag("blink", walk, walk)
            .Write(folder.FullName, "hero.aseprite");
    }

    // A program that draws the blink of WriteParts' character over its walk at the screen's corner, or as draws says.
    private static string PartsSource(string draws = "Sprite.Draw(Hero, 0, 0, frame, false);") =>
        $$"""
        SpriteAsset Hero = Sprite.Asset("hero.aseprite");
        AnimationClip Walk = Animation.Clip(Hero, "walk");
        AnimationClip Blink = Animation.Clip(Hero, "blink");
        void Main() {
            Video.Init();
            while (true) {
                SpriteFrame frame = Animation.Over(Blink, 0, Walk, 0);
                {{draws}}
                Video.WaitVBlank();
            }
        }
        """;

    // The red head of the blink and the black pixel of a part of the walk at the given place, of a draw at the corner.
    private static void AssertPartsShown(byte[] picture, int partX, int partY)
    {
        Assert.Equal([255, 0, 0], Pixel(picture, 0, 6));
        Assert.Equal([0, 0, 0], Pixel(picture, partX, partY));
    }

    private static BuildReportSpriteForm[] Forms(MegaDriveImage image) =>
        (BuildReportSpriteForm[])image.Sections.Single(section => section.Name == "spriteForms").Content;

    private MegaDriveImage Build(string source) => MegaDriveRomCompiler.Compile(Prepare(source), new Portable2DMegaDriveLowering());

    private IFrontendProgram Prepare(string source, string? directory = null, Portable2DFrontend? frontend = null, SdkPluginRegistry? plugins = null) => (frontend ?? Portable2DMegaDriveLowering.Frontend).Prepare(
        new("import RetroSharp.Portable2D;\n" + source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities)
        {
            BaseDirectory = directory ?? folder.FullName,
            BaseLibraryRegistry = Portable2DTestLibrary.Registry,
            PluginRegistry = Portable2DTestLibrary.WithPortable2D(plugins),
        });

    private static (byte R, byte G, byte B)? Ink(int x, int y) =>
        (x + 3 * y) % 7 == 0 ? null : x < y ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)255, (byte)0);

    [Fact]
    public void The_board_without_plugins_shows_four_cells_and_moves_its_sprite_with_the_pad()
    {
        var source = File.ReadAllText(TestRepository.File("samples/hardware-board/src/main.rcs"));
        var program = Portable2DFrontend.Instance.Prepare(new(source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities)
        {
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([TestRepository.Directory("samples/hardware-board/lib")]),
            LibraryImports = ["Tiny.Board"],
        });
        var screen = new Screen(MegaDriveRomCompiler.Compile(program));
        var first = screen.FirstPicture();
        Assert.Equal([0, 255, 0], Pixel(first, 80, 80));
        Assert.Equal([255, 0, 0], Pixel(first, 88, 80));
        Assert.Equal([255, 0, 0], Pixel(first, 80, 88));
        Assert.Equal([0, 255, 0], Pixel(first, 88, 88));
        Assert.Equal([255, 0, 0], Pixel(first, 32, 40));
        for (int i = 0; i < 5; i++) screen.Frame("right");
        var moved = screen.Frame("right");
        Assert.Equal([255, 255, 255], Pixel(moved, 32, 40));
        Assert.Equal([255, 0, 0], Pixel(moved, 48, 40));
        for (int i = 0; i < 5; i++) screen.Frame();
        Assert.Equal(first, screen.Frame());
    }

    private static byte[] Pixel(byte[] screen, int x, int y) => screen.AsSpan(3 * (256 * y + x), 3).ToArray();

    [Fact]
    public void Full_cell_batches_and_invalid_indices_preserve_the_sprite_and_palette()
    {
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            [intrinsic("sprite_entry_set")] extern void Entry(u8 slot, u8 x, u8 y, u8 tile, u8 attrs);
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            void Main()
            {
                Color(131, 224);
                Entry(63, 24, 40, 2, 0);
                Entry(64, 0, 0, 1, 0);
                for (u8 i in 0..64) { Cell(i, i >> 5, 1); }
                Cell(32, 2, 2);
                Cell(0, 32, 2);
                Video.WaitVBlank();
                Video.WaitVBlank();
            }
            """));
        for (int i = 0; i < 15; i++) screen.Frame();
        var picture = screen.Frame();
        Assert.Equal(65, screen.PlaneWrites);
        Assert.InRange(screen.PeakPlaneWrites, 1, MegaDriveRomCompiler.Capabilities.TilemapQueueCapacity);
        Assert.Equal([255, 255, 255], Pixel(picture, 128, 128));
        Assert.Equal([0, 255, 0], Pixel(picture, 0, 0));
        Assert.Equal([0, 255, 0], Pixel(picture, 248, 8));
        Assert.Equal([255, 0, 0], Pixel(picture, 0, 16));
        Assert.Equal([255, 0, 0], Pixel(picture, 24, 40));
    }

    [Fact]
    public void A_cell_without_a_frame_wait_reaches_the_plane_in_blank()
    {
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            void Main() { Cell(0, 0, 2); }
            """));
        Assert.Equal([255, 0, 0], Pixel(screen.FirstPicture(), 0, 0));
    }

    [Fact]
    public void Starting_the_audio_player_keeps_the_display_working()
    {
        TestPng.Write(PathOf("hero.png"), 8, 8, (_, _) => ((byte)255, (byte)0, (byte)0));
        var screen = new Screen(Build("""
            SpriteAsset Hero = Sprite.Asset("hero.png");
            void Main()
            {
                Video.Init();
                Audio.Init();
                Sprite.Draw(Hero, 124, 56, 0);
                Video.WaitVBlank();
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 124, 56));
        Assert.Equal([255, 255, 255], Pixel(image, 0, 0));
    }

    [Fact]
    public void A_full_cell_queue_leaves_the_pending_sprite_for_the_frame_wait()
    {
        TestPng.Write(PathOf("hero.png"), 8, 8, (_, _) => ((byte)255, (byte)0, (byte)0));
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            SpriteAsset Hero = Sprite.Asset("hero.png");
            void Main()
            {
                Sprite.Draw(Hero, 124, 56, 0);
                for (u8 i in 0..65) { Cell(i, i >> 5, 1); }
                Video.WaitVBlank();
            }
            """));
        for (int i = 0; i < 15; i++) screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 124, 56));
    }

    [Fact]
    public void One_plane_cell_per_step_keeps_full_speed_with_a_static_hud()
    {
        Font();
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                while (true)
                {
                    Video.WaitVBlank();
                    Cell(0, 0, 1);
                }
            }
            """));
        for (int i = 0; i < 15; i++) screen.Frame();
        Assert.Equal(1, screen.WindowWrites);
        int before = screen.PlaneWrites;
        for (int i = 0; i < 100; i++) screen.Frame();
        Assert.Equal(100, screen.PlaneWrites - before);
    }

    [Fact]
    public void Both_full_queues_reach_vram_in_blank_alongside_sprites_scroll_and_palette()
    {
        Font();
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        TestPng.Write(PathOf("block.png"), 8, 8, Ink);
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Block = Sprite.Asset("block.png");
            void Main()
            {
                Video.Init();
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.Init(32, 0, 10);
                Camera.SetY(-8);
                Camera.Apply();
                Color(1, 0);
                for (u8 i in 0..64) {
                    Sprite.Draw(Block, 24, i * 3, 0);
                    Cell(i, i >> 5, 1);
                }
                Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Video.WaitVBlank();
            }
            """));
        for (int i = 0; i < 20; i++) screen.Frame();
        Assert.Equal(64, screen.WindowWrites);
        Assert.Equal(32 + 64, screen.PlaneWrites);
    }

    [Fact]
    public void An_empty_cell_queue_leaves_the_window_updating_every_frame()
    {
        Font();
        var screen = new Screen(Build("""
            [intrinsic("vblank_cell_write")] extern void Cell(u8 x, u8 y, u8 tile);
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Cell(0, 0, 1);
                u8 n = 0;
                while (true)
                {
                    Hud.Print(Ui, 1, 0, $"{n}");
                    Video.WaitVBlank();
                    n++;
                }
            }
            """));
        for (int i = 0; i < 15; i++) screen.Frame();
        int before = screen.WindowWrites;
        for (int i = 0; i < 6; i++) screen.Frame();
        Assert.InRange(screen.WindowWrites - before, 6, 7);
    }

    [Fact]
    public void A_palette_write_without_a_frame_wait_reaches_the_backdrop_in_blank()
    {
        var screen = new Screen(Build("""
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            void Main() { Color(1, 224); }
            """));
        Assert.Equal([0, 255, 255], Pixel(screen.FirstPicture(), 0, 0));
    }

    private static byte[] WhiteScreen() => Enumerable.Repeat((byte)255, 256 * 224 * 3).ToArray();

    private static byte[] Picture(int left, int top, bool horizontal, bool vertical, int width = 24, int height = 24)
    {
        var rgb = WhiteScreen();
        for (int y = Math.Max(0, top); y < Math.Min(top + height, 224); y++)
        for (int x = Math.Max(0, left); x < Math.Min(left + width, 256); x++)
        {
            var color = Ink(horizontal ? width - 1 - (x - left) : x - left, vertical ? height - 1 - (y - top) : y - top);
            int i = (256 * y + x) * 3;
            if (color is { } ink) (rgb[i], rgb[i + 1], rgb[i + 2]) = ink;
        }
        return rgb;
    }

    private sealed class Screen
    {
        private readonly MegaDriveMachine machine;
        private readonly HashSet<long> uploadFrames = [];
        private int unsafeWrites;
        private readonly HashSet<uint> cleared = [];
        public int PeakPlaneWrites { get; private set; }
        public int PlaneWrites { get; private set; }
        public int WindowWrites { get; private set; }
        public int ScrollWrites { get; private set; }

        /// <summary>
        /// Whether the display was off as the last frame started or ended, always in a vertical blank. A console shows
        /// the first dark and the second whole, and the emulator draws both by the display's state at the end.
        /// </summary>
        public bool Dark { get; private set; }

        private bool DisplayOff => (machine.Core.Vdp.Registers[1] & 64) == 0;
        public int UploadFrames => uploadFrames.Count;

        public Screen(MegaDriveImage image)
        {
            machine = new(image.Rom, "ntsc");
            var vdp = machine.Core.Vdp;
            vdp.DebugWriteObserver += (space, address, value) =>
            {
                if (space == "vsram" && value == 0 && (vdp.Registers[1] & 64) == 0) cleared.Add(address);
                if ((vdp.Registers[1] & 64) == 0 || space == "vdp") return;
                if ((vdp.Status & 8) == 0) unsafeWrites++;
                if (space == "vram" && address is >= 0xC000 and < 0xD000 or >= 0xE000 and < 0xF000) PlaneWrites++;
                if (space == "vram" && address is >= 0xD000 and < 0xD800) WindowWrites++;
                if (space == "vram" && address is >= 0xFC00 and < 0xFF80) ScrollWrites++;
                if (space == "vram" && address is >= 32 and < 0xC000) uploadFrames.Add(machine.Frames);
            };
        }

        public byte[] Frame(string buttons = "")
        {
            machine.SetController(buttons);
            int before = PlaneWrites;
            Dark = DisplayOff;
            machine.RunWholeFrameFast();
            Dark |= DisplayOff;
            PeakPlaneWrites = Math.Max(PeakPlaneWrites, PlaneWrites - before);
            Assert.Equal(0, machine.PeekM68k(0xFF8000));
            Assert.Equal(0, unsafeWrites);
            // The core centers H32 on its 320-wide raster. CaptureScreen crops
            // from column zero and would lose the last 32 active columns.
            var raster = machine.Core.RenderFrameRgb();
            var active = new byte[256 * 224 * 3];
            for (int y = 0; y < 224; y++)
                Array.Copy(raster, (y * 320 + 32) * 3, active, y * 256 * 3, 256 * 3);
            return active;
        }

        public byte[] FirstPicture()
        {
            for (int i = 0; i < 40; i++)
            {
                var rgb = Frame();
                if (rgb.AsSpan().ContainsAnyExcept((byte)0))
                {
                    Assert.Equal(40, cleared.Count);
                    return rgb;
                }
            }
            throw new InvalidOperationException("The screen stayed blank.");
        }
    }

    private static (byte R, byte G, byte B) Stripe(int x, int y) =>
        (x < 8 ? (byte)255 : (byte)0, (x + y) % 7 == 0 ? (byte)255 : (byte)0, y % 13 < 6 ? (byte)255 : (byte)0);

    private static byte[] StripPicture(int top, bool sprites)
    {
        int block = 24 + (top & 7);
        var picture = new byte[256 * 224 * 3];
        for (int y = 0; y < 224; y++)
        for (int x = 0; x < 256; x++)
        {
            int col = x < 8 ? x : x >= 248 ? 255 - x : 8 + x % 8;
            var (r, g, b) = Stripe(col, (top + y + 800) % 80);
            if (sprites && x >= block && x < block + 8 && y < 197) (r, g, b) = (255, 255, 255);
            int i = 3 * (y * 256 + x);
            picture[i] = r;
            picture[i + 1] = g;
            picture[i + 2] = b;
        }
        return picture;
    }

    private const string Alphabet = "0123456789AB-";

    private void Font() => TestPng.Write(PathOf("font.png"), Alphabet.Length * 8, 8,
        (x, y) => Letter(x / 8, x % 8, y) ? ((byte)255, (byte)0, (byte)0) : null);

    private static bool Letter(int glyph, int x, int y) => glyph >= 0 && y == glyph / 8 && x == glyph % 8;

    private static byte[] WithWindow(byte[] picture, params string[] rows)
    {
        int top = 224 - rows.Length * 8;
        Array.Clear(picture, top * 256 * 3, rows.Length * 8 * 256 * 3);
        for (int y = 0; y < rows.Length * 8; y++)
        for (int x = 0; x < rows[y / 8].Length * 8; x++)
            if (Letter(Alphabet.IndexOf(rows[y / 8][x / 8]), x % 8, y % 8))
                picture[3 * ((top + y) * 256 + x)] = 255;
        return picture;
    }

    [Fact]
    public void A_dialogue_stays_above_the_hud_below_sprites_and_off_the_moving_map()
    {
        Font();
        Coins(80, 40, [81, 26 * 80 + 4, 26 * 80 + 5, 26 * 80 + 6, 26 * 80 + 7]);
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            enum TileKind { None, Coin, Sky }
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                if (!Scene.SetTile(32, 208, "sky") || Scene.Collect(40, 208, 8, 8, TileKind.Coin) != 1) { return; }
                Video.WaitVBlank();
                Scene.Cover(rows: 2);
                Text.Print(Ui, 1, 25, "AB");
                Hud.Print(Ui, 0, 0, "B");
                if (!Scene.IsCovered() || Scene.SetTile(48, 208, "sky")
                    || Scene.Collect(56, 208, 8, 8, TileKind.Coin) != 0) { return; }
                for (u8 i in 1..13)
                {
                    Camera.SetPosition(i, i);
                    Camera.Apply();
                    Sprite.Draw(Dot, 16, 200, 0);
                    Video.WaitVBlank();
                }
                Scene.Uncover();
                if (!Scene.IsCovered()) { Video.WaitVBlank(); }
                Scene.Cover();
                Video.WaitVBlank();
            }
            """));
        var before = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(before, 8, 8));
        Assert.Equal([255, 0, 0], Pixel(before, 2, 217));
        for (int i = 1; i <= 12; i++)
        {
            var box = screen.Frame();
            Assert.Equal([255, 0, 0], Pixel(box, 15 - i, 15 - i));
            Assert.Equal([0, 0, 255], Pixel(box, 16 - i, 15 - i));
            Assert.Equal([0, 0, 255], Pixel(box, 15 - i, 16 - i));
            Assert.Equal([255, 0, 0], Pixel(box, 10, 201));
            Assert.Equal([0, 255, 0], Pixel(box, 19, 201));
            Assert.Equal([0, 0, 0], Pixel(box, 44, 204));
            Assert.Equal([255, 0, 0], Pixel(box, 3, 217));
        }
        var restored = screen.Frame();
        Assert.Equal([0, 0, 255], Pixel(restored, 20, 202));
        Assert.Equal([0, 0, 255], Pixel(restored, 28, 202));
        Assert.Equal([255, 0, 0], Pixel(restored, 36, 202));
        Assert.Equal([255, 0, 0], Pixel(restored, 44, 202));
        Assert.Equal(WithWindow(new byte[256 * 224 * 3], "B"), screen.Frame());
    }

    [Fact]
    public void A_page_can_borrow_the_hud_rows_and_return_the_updated_hud()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                i16 row = 27;
                Text.Print(Ui, 1, row, "B");
                Video.WaitVBlank();
                Scene.Cover(hud: true);
                Hud.Print(Ui, 0, 0, "B");
                Text.Print(Ui, 1, 27, "A");
                u8 digit = 3;
                Text.Print(Ui, 2, row, $"{digit}");
                row = 2;
                Text.Print(Ui, 2, row, "B");
                Video.WaitVBlank();
                Scene.Uncover();
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(WithWindow(WhiteScreen(), "AB"), screen.FirstPicture());
        var page = screen.Frame();
        Assert.Equal([255, 255, 255], Pixel(page, 0, 216));
        Assert.Equal([255, 255, 255], Pixel(page, 9, 217));
        Assert.Equal([255, 255, 255], Pixel(page, 18, 216));
        Assert.Equal([255, 255, 255], Pixel(page, 18, 17));
        Assert.Equal([255, 0, 0], Pixel(page, 10, 217));
        Assert.Equal([255, 0, 0], Pixel(page, 19, 216));
        Assert.Equal([255, 0, 0], Pixel(page, 19, 17));
        Assert.Equal(WithWindow(WhiteScreen(), "BB"), screen.Frame());
    }

    [Fact]
    public void A_reopened_page_never_shows_text_left_over_from_a_longer_one()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                Video.WaitVBlank();
                Scene.Cover(rows: 3, hud: true);
                Text.Print(Ui, 0, 24, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Text.Print(Ui, 0, 25, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Text.Print(Ui, 0, 26, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Text.Print(Ui, 0, 27, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                for (u8 i in 0..6) { Video.WaitVBlank(); }
                Scene.Uncover();
                for (u8 i in 0..6) { Video.WaitVBlank(); }
                Scene.Cover(rows: 3, hud: true);
                Text.Print(Ui, 0, 24, "B");
                for (u8 i in 0..6) { Video.WaitVBlank(); }
                Scene.Uncover();
                for (u8 i in 0..6) { Video.WaitVBlank(); }
                Scene.Cover(rows: 3, hud: true);
                Video.WaitVBlank();
            }
            """));
        screen.FirstPicture();
        // Wait for each split, allowing the queue several blanks to drain.
        byte[] Until(int x, int y, byte[] color)
        {
            var frame = screen.Frame();
            for (int i = 0; i < 12 && !Pixel(frame, x, y).SequenceEqual(color); i++) frame = screen.Frame();
            Assert.Equal(color, Pixel(frame, x, y));
            return frame;
        }
        var first = Until(2, 193, [255, 0, 0]);
        Assert.Equal([255, 0, 0], Pixel(first, 250, 209));
        Assert.Equal([255, 0, 0], Pixel(first, 250, 217));
        Until(2, 193, [255, 255, 255]);
        var second = Until(3, 193, [255, 0, 0]);
        Assert.Equal([255, 0, 0], Pixel(second, 3, 193));
        Assert.Equal([255, 255, 255], Pixel(second, 250, 209));
        Assert.Equal([255, 255, 255], Pixel(second, 250, 217));
        Until(3, 193, [255, 255, 255]);
        Assert.Equal(WhiteScreen(), Until(0, 216, [255, 255, 255]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_long_page_turn_keeps_the_hud_policy_and_never_mixes_the_two_pages(bool borrow)
    {
        Font();
        var screen = new Screen(Build($$"""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Hud.Print(Ui, 0, 0, "A");
                Video.WaitVBlank();
                Scene.Cover(hud: {{borrow.ToString().ToLowerInvariant()}});
                Text.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Text.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                Text.Print(Ui, 0, 2, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                for (u8 i in 0..5) { Video.WaitVBlank(); }
                Scene.Uncover();
                Scene.Cover(hud: {{borrow.ToString().ToLowerInvariant()}});
                Text.Print(Ui, 0, 0, "B");
                Video.WaitVBlank();
            }
            """));
        screen.FirstPicture();
        int oldFrames = 0, newFrames = 0;
        for (int i = 0; i < 15; i++)
        {
            var frame = screen.Frame();
            bool oldPage = Pixel(frame, 2, 1).SequenceEqual(new byte[] { 255, 0, 0 });
            bool newPage = Pixel(frame, 3, 1).SequenceEqual(new byte[] { 255, 0, 0 });
            Assert.Equal(oldPage, Pixel(frame, 2, 17).SequenceEqual(new byte[] { 255, 0, 0 }));
            oldFrames += Convert.ToInt32(oldPage);
            newFrames += Convert.ToInt32(newPage);
            Assert.True(oldFrames == 0 || Pixel(frame, 0, 216)[0] == (borrow ? 255 : 0));
        }
        Assert.True(oldFrames > 0 && newFrames > 0);
    }

    [Fact]
    public void A_managed_page_returns_to_the_scene_printed_on_the_closing_step()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            struct Menu : IGame
            {
                void Start() { }
                void Draw() { }
                void Update()
                {
                    if (Input.WasPressed(Button.A))
                    {
                        Scene.Cover();
                        Text.Print(Ui, 0, 0, "A");
                    }
                    if (Input.WasPressed(Button.B))
                    {
                        Scene.Uncover();
                        Text.Print(Ui, 0, 0, "B");
                    }
                }
            }
            void Main() { Menu game; Game.Run(ref game); }
            """));
        screen.FirstPicture();
        for (int i = 0; i < 5; i++) screen.Frame("a");
        screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 2, 1));
        for (int i = 0; i < 5; i++) screen.Frame("b");
        screen.Frame();
        Assert.Equal([255, 0, 0], Pixel(screen.Frame(), 3, 1));
    }

    [Fact]
    public void A_blank_cover_needs_no_font_and_gives_the_map_back()
    {
        Coins(32, 28, [0]);
        var screen = new Screen(Build("""
            SceneAsset Field = Scene.Load("room.tmx");
            enum TileKind { None, Coin, Sky }
            void Main()
            {
                Video.WaitVBlank();
                Scene.Cover();
                Video.WaitVBlank();
                Scene.Uncover();
                Video.WaitVBlank();
            }
            """));
        var before = screen.FirstPicture();
        Assert.Equal(new byte[256 * 224 * 3], screen.Frame());
        Assert.Equal(before, screen.Frame());
    }

    [Fact]
    public void The_fixed_window_shows_labels_and_numeric_limits_above_a_descending_sprite_even_in_empty_cells()
    {
        Font();
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        TestPng.Write(PathOf("block.png"), 24, 8, (_, _) => ((byte)255, (byte)255, (byte)255));
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Block = Sprite.Asset("block.png");
            void Main()
            {
                Video.Init();
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.Init(32, 0, 10);
                i16 y = 0;
                u16 score = 0;
                i16 value = -32768;
                Hud.Print(Ui, 0, 0, "AB");
                while (true)
                {
                    y += 4;
                    Camera.SetY(y);
                    Camera.Apply();
                    Hud.Print(Ui, 3, 0, $"A{score,5:D4}B");
                    Hud.Print(Ui, 0, 1, $"{value,6}");
                    Sprite.Draw(Block, 0, Viewport.Height - 8 + y, 0);
                    Video.WaitVBlank();
                    Hud.Print(Ui, 0, 0, "B");
                    score = 65535;
                    value = 32767;
                }
            }
            """));
        var first = WithWindow(StripPicture(4, false), "AB A 0000B", "-32768");
        for (int y = 204; y < 208; y++) Array.Fill(first, (byte)255, 3 * y * 256, 24 * 3);
        Assert.Equal(first, screen.FirstPicture());
        for (int y = 8; y <= 280; y += 4)
            Assert.Equal(WithWindow(StripPicture(y, false), "BB A65535B", " 32767"), screen.Frame());
        // Initially 14 glyphs. Then the first letter, five score cells, the sign and the last digit.
        Assert.Equal(14 + 1 + 5 + 2, screen.WindowWrites);
    }

    [Fact]
    public void A_full_sprite_table_row_scroll_and_64_window_changes_fit_and_the_next_row_gets_its_turn()
    {
        Font();
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        TestPng.Write(PathOf("block.png"), 8, 8, (_, _) => ((byte)255, (byte)255, (byte)255));
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Block = Sprite.Asset("block.png");
            void Main()
            {
                Video.Init();
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.Init(32, 0, 10);
                i16 y = 0;
                Hud.Print(Ui, 0, 2, "B");
                while (true)
                {
                    y -= 4;
                    Camera.SetY(y);
                    Camera.Apply();
                    for (u8 i in 0..64) { Sprite.Draw(Block, 24 + (y & 7), i * 3, 0); }
                    Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    Video.WaitVBlank();
                }
            }
            """));
        var row = new string('A', 32);
        Assert.Equal(WithWindow(StripPicture(-4, true), row, row, ""), screen.FirstPicture());
        Assert.Equal(WithWindow(StripPicture(-8, true), row, row, "B"), screen.Frame());
        Assert.Equal(WithWindow(StripPicture(-12, true), row, row, "B"), screen.Frame());
        Assert.Equal(65, screen.WindowWrites);
    }

    [Fact]
    public void A_window_without_frame_waits_clips_a_variable_column_and_publishes_the_number()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                i16 x = -1;
                u8 n = 12;
                u8 text[3];
                text[0] = 65;
                text[1] = 255;
                text[2] = 66;
                Hud.Print(Ui, x, 0, $"AB{n:D2}{text}");
            }
            """));
        Assert.Equal(WithWindow(WhiteScreen(), "B12 A B"), screen.FirstPicture());
    }

    [Fact]
    public void A_window_that_leaves_no_playfield_reports_the_print()
    {
        Font();
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main() { Hud.Print(Ui, 0, 27, "A"); }
            """));
        Assert.Equal(DiagnosticCodes.SdkArgumentForm, Assert.Single(error.Diagnostics).Code);
        Assert.Contains("'Hud.Print' at row 27 makes a HUD of 28 rows", error.Message);
    }

    [Fact]
    public void The_strip_and_full_sprite_table_scroll_together_across_three_plane_turns_each_way()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        TestPng.Write(PathOf("block.png"), 8, 8, (_, _) => ((byte)255, (byte)255, (byte)255));
        var screen = new Screen(Build("""
            SpriteAsset Block = Sprite.Asset("block.png");
            void Main()
            {
                Video.Init();
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.Init(32, 0, 10);
                i16 y = 0;
                i16 speed = -4;
                while (true)
                {
                    y += speed;
                    if (y == -768) { speed = 4; }
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                    for (u8 i in 0..64) { Sprite.Draw(Block, 24 + (y & 7), i * 3, 0); }
                    Video.WaitVBlank();
                }
            }
            """));
        Assert.Equal(StripPicture(-4, true), screen.FirstPicture());
        for (int y = -8; y >= -768; y -= 4) Assert.Equal(StripPicture(y, true), screen.Frame());
        for (int y = -764; y <= 4; y += 4) Assert.Equal(StripPicture(y, true), screen.Frame());
    }

    [Fact]
    public void The_strip_can_step_without_sprites_or_a_frame_wait_and_restart_at_the_origin()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        var screen = new Screen(Build("""
            void Main()
            {
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.Init(32, 0, 10);
                Camera.SetPosition(0, 40);
                Camera.Apply();
                Camera.Apply();
                Camera.Apply();
                Camera.Apply();
                Camera.Apply();
                Camera.SetY(-40);
                Camera.Apply();
                Camera.SetPosition(0, 32);
                Camera.Apply();
                Camera.Init(32, 0, 10);
                Camera.Apply();
            }
            """));
        Assert.Equal(StripPicture(8, false), screen.FirstPicture());
        for (int y = 16; y <= 40; y += 8) Assert.Equal(StripPicture(y, false), screen.Frame());
        Assert.Equal(StripPicture(32, false), screen.Frame());
        // The display is off while the origin reloads. Check the settled raster.
        screen.Frame();
        screen.Frame();
        Assert.Equal(StripPicture(0, false), screen.Frame());
    }

    [Fact]
    public void The_strip_is_visible_without_a_loop()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        var screen = new Screen(Build("""
            void Main() { Scene.Strip("strip.png", border: 8, fill: 8); }
            """));
        screen.FirstPicture();
        Assert.Equal(StripPicture(0, false), screen.Frame());
    }

    [Fact]
    public void The_strip_camera_requires_a_scene()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            void Main() { Camera.Init(32, 0, 10); }
            """));
        Assert.Contains("Scene.Strip", error.Message);
    }

    [Fact]
    public void An_edit_without_a_scene_reports_the_call()
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            void Main()
            {
                Scene.SetTile(0, 0, "sky");
                Video.WaitVBlank();
            }
            """));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, diagnostic.Code);
        Assert.Contains("Scene.SetTile", diagnostic.Message);
        Assert.Equal(3, diagnostic.Location.Document!.PositionOf(diagnostic.Location.Start).Line);
    }

    [Fact]
    public void A_setup_label_and_a_later_print_share_the_same_picture()
    {
        Font();
        var screen = new Screen(Build("""
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Video.Init();
                Text.Print(Ui, 1, 1, "A");
                while (true)
                {
                    Text.Print(Ui, 1, 2, "B");
                    Video.WaitVBlank();
                }
            }
            """));
        var image = screen.FirstPicture();
        Assert.Equal([255, 0, 0], Pixel(image, 10, 9));
        Assert.Equal([255, 0, 0], Pixel(image, 11, 17));
    }

    [Fact]
    public void A_strip_cannot_answer_a_collision_query()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            void Main()
            {
                Scene.Strip("strip.png", border: 8, fill: 8);
                bool hit = Camera.AabbOverlaps(0, 0, 8, 8, 1);
            }
            """));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, diagnostic.Code);
        Assert.Contains("Scene.Load", diagnostic.Message);
        var at = diagnostic.Location;
        Assert.Equal("Camera.AabbOverlaps(0, 0, 8, 8, 1)", at.Document!.Text.Substring(at.Start, at.Length));
    }

    [Fact]
    public void A_strip_rejects_room_camera_reads_at_the_call()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            void Main()
            {
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.SetY(16);
                Camera.Apply();
                i16 y = Camera.ScreenY(20);
                Video.WaitVBlank();
            }
            """));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Contains("ScreenY", diagnostic.Message);
        Assert.Equal(6, diagnostic.Location.Document!.PositionOf(diagnostic.Location.Start).Line);
    }

    [Fact]
    public void The_strip_rejects_horizontal_scroll()
    {
        TestPng.Write(PathOf("strip.png"), 16, 80, (x, y) => Stripe(x, y));
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            void Main()
            {
                Scene.Strip("strip.png", border: 8, fill: 8);
                Camera.SetPosition(1, 0);
                Camera.Apply();
            }
            """));
        Assert.Contains("horizontal scrolling", error.Message);
    }

    [Fact]
    public void The_pad_moves_and_flips_the_whole_24_pixel_picture_through_all_four_edges()
    {
        TestPng.Write(PathOf("art.png"), 24, 24, Ink);
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Input.Poll();
                    i16 x = 70;
                    i16 y = 80;
                    if (Input.IsDown(Button.Left)) { x = -13; }
                    if (Input.IsDown(Button.Right)) { x = Viewport.Width - 9; }
                    if (Input.IsDown(Button.Up)) { y = -7; }
                    if (Input.IsDown(Button.Down)) { y = Viewport.Height - 12; }
                    if (!Input.IsDown(Button.Start))
                    {
                        Sprite.DrawTransformed(Art, x, y, 0, Input.IsDown(Button.A), Input.IsDown(Button.B));
                    }
                }
            }
            """));
        var center = Picture(70, 80, false, false);
        Assert.Equal(WhiteScreen(), screen.FirstPicture());
        Assert.Equal(center, screen.Frame());
        // The pad sampled after publication supplies the next SAT. The
        // emulator returns the completed raster before that SAT is scanned.
        Assert.Equal(center, screen.Frame("left A"));
        Assert.Equal(center, screen.Frame("right B"));
        Assert.Equal(Picture(-13, 80, true, false), screen.Frame("up A B"));
        Assert.Equal(Picture(247, 80, false, true), screen.Frame("down"));
        Assert.Equal(Picture(70, -7, true, true), screen.Frame("start"));
        Assert.Equal(Picture(70, 212, false, false), screen.Frame());
        Assert.Equal(WhiteScreen(), screen.Frame());
        Assert.Equal(center, screen.Frame());
    }

    [Fact]
    public void A_sheet_larger_than_blank_appears_whole_then_changes_frame_or_hides_without_stale_pieces()
    {
        TestSprite.Write(PathOf("art.aseprite"), 41, 19, 16, (x, y) => Ink(x % 41, y));
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.aseprite");
            void Main()
            {
                Video.Init();
                u8 frame = 15;
                while (true)
                {
                    Sprite.DrawTransformed(Art, 20, 10, frame, frame == 15, true);
                    Video.WaitVBlank();
                    frame++;
                    if (frame == 17) { frame = 0; }
                }
            }
            """));
        Assert.Equal(Picture(20, 10, true, true, 41, 19), screen.FirstPicture());
        Assert.True(screen.UploadFrames > 1);
        Assert.Equal(WhiteScreen(), screen.Frame());
        Assert.Equal(Picture(20, 10, false, true, 41, 19), screen.Frame());
    }

    [Fact]
    public void Byte_coordinates_and_frame_select_the_right_pixels()
    {
        TestSprite.Write(PathOf("art.aseprite"), 24, 24, 2, (x, y) => Ink(x < 24 ? 23 - x : x - 24, y));
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.aseprite");
            void Main()
            {
                Video.Init();
                i8 x = -6;
                u8 y = 212;
                u8 frame = 1;
                Sprite.Draw(Art, x, y, frame);
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(Picture(-6, 212, false, false), screen.FirstPicture());
    }

    [Fact]
    public void Four_full_banks_keep_their_colors_and_far_coordinates_do_not_wrap()
    {
        static byte Level(int n) => (byte)Math.Round(n * 255.0 / 7);
        static (byte R, byte G, byte B) Color(int bank, int x) => (Level(x % 8), Level(x / 8), Level(bank + 1));
        var expected = WhiteScreen();
        for (int bank = 0; bank < 4; bank++)
        {
            TestPng.Write(PathOf($"p{bank}.md.png"), 15, 8, (x, _) => Color(bank, x));
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 15; x++)
            {
                var (r, g, b) = Color(bank, x);
                int i = (256 * y + x + bank * 15) * 3;
                expected[i] = r;
                expected[i + 1] = g;
                expected[i + 2] = b;
            }
        }
        var screen = new Screen(Build("""
            SpriteAsset A = Sprite.Asset("p0.png");
            SpriteAsset B = Sprite.Asset("p1.png");
            SpriteAsset C = Sprite.Asset("p2.png");
            SpriteAsset D = Sprite.Asset("p3.png");
            void Main()
            {
                Sprite.Draw(A, 0, 0, 0);
                Sprite.Draw(B, Sprite.Width(A), 0, 0);
                Sprite.Draw(C, 30, 0, 0);
                Sprite.Draw(D, 45, 0, 0);
                Sprite.Draw(A, -512, 16, 0);
                Sprite.Draw(D, 70, 512, 0);
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(expected, screen.FirstPicture());
    }

    [Fact]
    public void A_seeded_actor_draws_when_its_box_touches_the_player()
    {
        TestPng.Write(PathOf("art.png"), 8, 8, Ink);
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            struct Dot : IActor
            {
                i16 x;
                pure bool IsActive() => x != 0;
                pure i16 X() => x;
                pure i16 Y() => 16;
                void Draw(i16 x, i16 y) { Sprite.Draw(Art, x, y, 0); }
            }
            void Main()
            {
                Random random;
                random.Seed(1);
                ActorSlots<Dot, 2> dots;
                dots.slots[1].x = random.NextByte();
                if (Contact.BoxesOverlap(dots.slots[1].X(), 16, 8, 8, 136, 16, 8, 8))
                {
                    dots.Draw(0, 0);
                }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(Picture(129, 16, false, false, 8, 8), screen.FirstPicture());
    }

    [Theory]
    [InlineData("u8 n = 0; while (n < 2)", "n++;", "Video.WaitVBlank();")]
    [InlineData("for (u8 n in 0..2)", "", "Video.WaitVBlank();")]
    [InlineData("u8 n = 0; while (n < 2)", "n++;", "break;")]
    [InlineData("u8 n = 0; while (n < 2)", "n++;", "return;")]
    public void Draws_on_either_side_of_a_loop_boundary_can_share_a_frame(string loop, string increment, string exit)
    {
        TestPng.Write(PathOf("wide.png"), 48, 16, Ink);
        TestPng.Write(PathOf("small.png"), 16, 16, Ink);
        var screen = new Screen(Build($$"""
            SpriteAsset Wide = Sprite.Asset("wide.png");
            SpriteAsset Small = Sprite.Asset("small.png");
            void Pose()
            {
                {{loop}}
                {
                    if (n == 0) { Video.WaitVBlank(); Sprite.Draw(Wide, 16, 20, 0); }
                    else { Sprite.Draw(Small, 180, 40, 0); {{exit}} }
                    {{increment}}
                }
            }
            void Main()
            {
                Video.Init();
                Pose();
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(WhiteScreen(), screen.FirstPicture());
        Assert.Equal(Picture(180, 40, false, false, 16, 16), screen.Frame());
    }

    [Theory]
    [InlineData("")]
    [InlineData("for (u8 i in 0..8) { Sprite.Draw(Small, -100, 64, 0); }")]
    public void Switching_arms_before_the_wait_replaces_every_piece_of_the_previous_pose(string extra)
    {
        TestPng.Write(PathOf("wide.png"), 48, 16, Ink);
        TestPng.Write(PathOf("small.png"), 16, 16, Ink);
        var screen = new Screen(Build($$"""
            SpriteAsset Wide = Sprite.Asset("wide.png");
            SpriteAsset Small = Sprite.Asset("small.png");
            void Main()
            {
                Video.Init();
                u8 n = 0;
                while (n < 2)
                {
                    if (n == 0) { Sprite.Draw(Wide, 16, 20, 0); }
                    else { Sprite.Draw(Small, 180, 40, 0); }
                    n++;
                }
                {{extra}}
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(Picture(180, 40, false, false, 16, 16), screen.FirstPicture());
    }

    [Fact]
    public void Input_only_loops_see_each_pad_sample_once_even_with_the_display_off()
    {
        var image = Build("""
            void Main()
            {
                Video.Init();
                u8 ticks = 0;
                u8 right = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Input.Poll();
                    ticks++;
                    if (Input.IsDown(Button.Right)) { right++; }
                }
            }
            """);
        var machine = new MegaDriveMachine(image.Rom, "ntsc");
        byte Read(string name) => machine.PeekM68k((uint)image.Variables.Single(v => v.Name == name).Address);
        machine.RunWholeFrameFast();
        machine.RunWholeFrameFast();
        int before = Read("ticks");
        machine.SetController("right");
        machine.RunWholeFrameFast();
        machine.RunWholeFrameFast();
        machine.SetController("");
        machine.RunWholeFrameFast();
        Assert.Equal(before + 3, Read("ticks"));
        Assert.Equal(2, Read("right"));
    }

    [Fact]
    public void A_sixteenth_opaque_color_reports_the_art_limit()
    {
        TestPng.Write(PathOf("art.png"), 16, 8, (x, _) => ((byte)(x % 8 * 36), (byte)(x / 8 * 255), (byte)0));
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main() { Sprite.Draw(Art, 0, 0, 0); Video.WaitVBlank(); }
            """));
        Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, Assert.Single(error.Diagnostics).Code);
        Assert.Contains("15 opaque colors", error.Message);
    }

    [Fact]
    public void Blink_shows_four_frames_and_hides_four_then_repeats()
    {
        TestPng.Write(PathOf("art.png"), 8, 8, Ink);
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Sprite.Draw(Art, 10, 0, 0, effect: Effect.Blink);
                    Video.WaitVBlank();
                }
            }
            """));
        var shown = Picture(10, 0, false, false, 8, 8);
        Assert.Equal(shown, screen.FirstPicture());
        for (int i = 0; i < 3; i++) Assert.Equal(shown, screen.Frame());
        for (int i = 0; i < 4; i++) Assert.Equal(WhiteScreen(), screen.Frame());
        Assert.Equal(shown, screen.Frame());
    }

    [Fact]
    public void Glow_lightens_only_the_asking_draw_and_flash_wins_the_frame()
    {
        TestPng.Write(PathOf("art.png"), 8, 8, Ink);
        var screen = new Screen(Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                Video.Init();
                u8 step = 0;
                while (true)
                {
                    Sprite.Draw(Art, 0, 0, 0);
                    Sprite.Draw(Art, 10, 0, 0, effect: Effect.Glow);
                    Sprite.DrawTransformed(Art, 20, 0, 0, false, true, effect: step == 12 ? Effect.Flash : Effect.None);
                    Video.WaitVBlank();
                    step += 1;
                }
            }
            """));
        Assert.Equal([0, 255, 0], Pixel(screen.FirstPicture(), 11, 0));
        var frames = Enumerable.Range(1, 16).Select(_ => screen.Frame()).ToArray();
        Assert.All(frames, frame => Assert.Equal([0, 255, 0], Pixel(frame, 1, 0)));
        Assert.InRange(Pixel(frames[3], 11, 0)[0], 1, 254);
        Assert.True(Pixel(frames[7], 11, 0)[0] > Pixel(frames[3], 11, 0)[0]);
        Assert.Equal([255, 255, 255], Pixel(frames[11], 11, 0));
        Assert.Equal([255, 255, 255], Pixel(frames[11], 21, 7));
        Assert.Equal([0, 255, 0], Pixel(frames[12], 21, 7));
        Assert.Equal(Pixel(frames[3], 11, 0), Pixel(frames[12], 11, 0));
        Assert.Equal([0, 255, 0], Pixel(frames[15], 11, 0));
    }

    [Fact]
    public void Glow_warns_when_the_extra_patterns_would_displace_the_map()
    {
        // 767 base patterns and 767 copies leave only one slot for the two map tiles.
        Room(2, 1, 2, [1, 2]);
        TestPng.Write(PathOf("blocks.png"), 16, 8, Ink);
        TestSprite.Write(PathOf("hero.aseprite"), 104, 8, 59, Ink);
        var lowering = new Portable2DMegaDriveLowering();
        MegaDriveRomCompiler.Compile(Prepare("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Sprite.Draw(Hero, 0, 0, 0, effect: Effect.Glow);
                Video.WaitVBlank();
            }
            """), lowering);
        Assert.Contains(lowering.Warnings, warning => warning.Message.Contains("Effect.Blink") && warning.Message.Contains("video memory"));
    }

    [Fact]
    public void Glow_warns_and_blinks_when_the_room_uses_the_last_palette()
    {
        Room(3, 1, 3, [1, 2, 3]);
        TestPng.Write(PathOf("blocks.png"), 24, 8, (x, y) =>
        {
            int color = (x % 8 + y * 8) % 15;
            return ((byte)(color % 8 * 36), (byte)(color / 8 * 255), (byte)(x / 8 * 36));
        });
        TestPng.Write(PathOf("art.png"), 8, 8, (x, y) =>
        {
            int color = (x + y * 8) % 15;
            return ((byte)(color % 8 * 36), (byte)(color / 8 * 255), (byte)255);
        });
        var lowering = new Portable2DMegaDriveLowering();
        var screen = new Screen(MegaDriveRomCompiler.Compile(Prepare("""
            SceneAsset Stage = Scene.Load("room.tmx");
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Sprite.Draw(Art, 0, 0, 0, effect: Effect.Glow);
                    Video.WaitVBlank();
                }
            }
            """), lowering));
        var warning = Assert.Single(lowering.Warnings, warning => warning.Message.Contains("Effect.Blink"));
        Assert.Contains("Screen.Play", warning.Message);
        var shown = screen.FirstPicture();
        Assert.Equal([0, 0, 255], Pixel(shown, 0, 0));
        for (int i = 0; i < 3; i++) Assert.Equal(shown, screen.Frame());
        for (int i = 0; i < 4; i++) Assert.NotEqual(shown, screen.Frame());
        Assert.Equal(shown, screen.Frame());
    }

    [Fact]
    public void A_known_seventeenth_sprite_reports_the_first_crowded_line()
    {
        TestPng.Write(PathOf("art.png"), 8, 24, Ink);
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                for (u8 i in 0..16) { Sprite.Draw(Art, i, 0, 0); }
                Sprite.Draw(Art, 40, 23, 0);
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, Assert.Single(error.Diagnostics).Code);
        Assert.Contains("17 are required on scanline 23", error.Message);
    }

    [Fact]
    public void Too_many_draws_report_the_table_limit()
    {
        TestPng.Write(PathOf("art.png"), 24, 24, Ink);
        var error = Assert.Throws<CompilerDiagnosticException>(() => Build("""
            SpriteAsset Art = Sprite.Asset("art.png");
            void Main()
            {
                for (u8 i in 0..65) { Sprite.Draw(Art, i, 0, 0); }
                Video.WaitVBlank();
            }
            """));
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, Assert.Single(error.Diagnostics).Code);
        Assert.Contains("65 Mega Drive hardware sprites", error.Message);
    }
}
