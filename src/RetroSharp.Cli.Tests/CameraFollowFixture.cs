namespace RetroSharp.TestFixtures;

using RetroSharp.TestSupport;

/// <summary>
/// Follow programs under <c>Game.Run</c>, as <see cref="ScriptedGame"/> scripts: the camera follows <c>game.enemy</c>,
/// registered in <c>Start</c>, and the tests read what the script records as <c>game.name</c>.
/// </summary>
internal sealed class CameraFollowFixture : IDisposable
{
    public static string StaircaseDirectory => TestRepository.Directory("validation/fixtures/portable2d-camera-follow-v1");

    private const string Enemy = """
        struct Enemy : ICameraTarget
        {
            i16 x;
            i16 y;
            inline pure i16 X() => x;
            inline pure i16 Y() => y;
        }
        """;

    private static string Declarations(string map, string declarations = "") =>
        $"SceneAsset Large = Scene.Load(\"{map}\");\n{declarations}\n{Enemy}";

    /// <summary>
    /// The camera follows the enemy over <c>large.tmj</c>, then the game sets its X and its Y in one frame, then its Y and
    /// its X, resumes following, and stops it and sets its X: it records the camera once each placement has been reached
    /// (<c>firstX</c>/<c>firstY</c>, <c>secondX</c>/<c>secondY</c>, <c>stoppedX</c>/<c>stoppedY</c>) and where following
    /// left it (<c>heldY</c>) (#3609).
    /// </summary>
    public static string OneAxisSource => ScriptedGame.Source(
        Declarations("large.tmj"),
        "Enemy enemy; i16 firstX; i16 firstY; i16 secondX; i16 secondY; i16 heldY; i16 stoppedX; i16 stoppedY; u8 stage; u8 done;",
        "enemy.x = 300; enemy.y = 240; Camera.Follow(enemy);",
        [
            "Camera.SetX(40); Camera.SetY(30); stage = 1;",
            ScriptedGame.Wait(110),
            "firstX = Camera.X(); firstY = Camera.Y(); Camera.SetY(20); Camera.SetX(24); stage = 2;",
            ScriptedGame.Wait(110),
            "secondX = Camera.X(); secondY = Camera.Y(); Camera.ResumeFollow(); stage = 3;",
            ScriptedGame.Wait(110),
            "Camera.StopFollow(); heldY = Camera.Y(); Camera.SetX(8); stage = 4;",
            ScriptedGame.Wait(110),
            "stoppedX = Camera.X(); stoppedY = Camera.Y(); done = 1;",
        ]);

    /// <summary>
    /// The camera follows the enemy over <c>large.tmj</c>, then the game places it with <paramref name="placement"/>, its
    /// one placement: it records the camera once the follow has settled (<c>followedX</c>, <c>followedY</c>) and once the
    /// placement has been reached (<c>placedX</c>, <c>placedY</c>) (#3609).
    /// </summary>
    public static string OnePlacementSource(string placement) => ScriptedGame.Source(
        Declarations("large.tmj"),
        "Enemy enemy; i16 followedX; i16 followedY; i16 placedX; i16 placedY; u8 stage; u8 done;",
        "enemy.x = 300; enemy.y = 240; Camera.Follow(enemy);",
        [
            $"followedX = Camera.X(); followedY = Camera.Y(); {placement} stage = 1;",
            ScriptedGame.Wait(110),
            "placedX = Camera.X(); placedY = Camera.Y(); done = 1;",
        ]);

    // Declares Main before the game's struct, which the game analyzer reaches all the same.
    public static string VerticalRegression(bool follow) => ScriptedGame.MainFirst(ScriptedGame.Source(
        Declarations("large.tmj"),
        "Enemy enemy; i16 initialY; bool invisible; i16 finalY; u8 done;",
        $"enemy.x = 100; enemy.y = 240; Camera.Follow(enemy); {(follow ? "" : "Camera.StopFollow();")} initialY = Camera.Y();",
        ScriptedGame.EachFrame(180, "enemy.y -= 1;", "if (Camera.ScreenY(enemy.y) < 0) { invisible = true; }"),
        "finalY = Camera.Y(); done = 1;"));

    public static string LookaheadRegression(int horizontal, int vertical, bool configure = true) => ScriptedGame.Source(
        Declarations("lookahead.tmj"),
        "Enemy enemy; i16 ticks; bool jumped; i16 beforeX; i16 beforeY; i16 forwardX; i16 forwardY; i16 idleX; i16 idleY; " +
        "i16 reverseX; i16 reverseY; i16 edgeX; i16 edgeY; u8 done;",
        // The enemy ends its walk back at y 100, where the default follow's camera, its dead zone 3/8 of the screen
        // from the top, is still below the world's top, so the lookahead's can show more above it (#4163).
        $"enemy.x = 220; enemy.y = 160; Camera.Follow(enemy); {(configure ? $"Camera.SetLookahead({horizontal}, {vertical});" : "")}",
        ScriptedGame.EachFrame(120, "beforeX = Camera.X(); beforeY = Camera.Y(); enemy.x += 1; enemy.y += 1;",
            "ticks += 1; if (Camera.X() - beforeX > 2 || Camera.Y() - beforeY > 2) { jumped = true; }"),
        ScriptedGame.Wait(80),
        "forwardX = Camera.X(); forwardY = Camera.Y();",
        "idleX = Camera.X(); idleY = Camera.Y();",
        ScriptedGame.EachFrame(180, "beforeX = Camera.X(); beforeY = Camera.Y(); enemy.x -= 1; enemy.y -= 1;",
            "if (beforeX - Camera.X() > 2 || beforeY - Camera.Y() > 2) { jumped = true; }"),
        "reverseX = Camera.X(); reverseY = Camera.Y(); enemy.x = 700; enemy.y = 500;",
        ScriptedGame.Wait(300),
        "edgeX = Camera.X(); edgeY = Camera.Y(); done = 1;");

    // Equivalent static spellings of the GB 36 / NES 40 vertical profile.
    public static IEnumerable<string> EquivalentStaticFollowProfiles() =>
    [
        FollowProfileRegression("Camera.SetFollowProfile(0, Viewport.Height == 144 ? 36 : 40, 1, Viewport.Height == 144 ? 36 : 40, true, false);"),
        FollowProfileRegression("Camera.SetFollowProfile(0, Lead, 1, Lead, true, false);",
            declarations: "const i16 Lead = Viewport.Height == 144 ? 36 : 40;"),
        FollowProfileRegression(
            "if (Viewport.Height == 144) { Camera.SetFollowProfile(0, 36, 1, 36, true, false); } else { Camera.SetFollowProfile(0, 40, 1, 40, true, false); }"),
        FollowProfileRegression(
            "if (Viewport.Height != 144) { Camera.SetFollowProfile(0, 40, 1, 40, true, false); } else if (Viewport.Width == 160) { Camera.SetFollowProfile(0, 36, 1, 36, true, false); }"),
        FollowProfileRegression(string.Empty,
            beforeRegistration: "Camera.SetLookahead(8, 8); Camera.SetFollowProfile(0, Viewport.Height == 144 ? 36 : 40, 1, Viewport.Height == 144 ? 36 : 40, true, false);"),
        // Named arguments bind by name in any order, like helper-call arguments.
        FollowProfileRegression(
            "Camera.SetFollowProfile(centerVertical: false, verticalThreshold: Viewport.Height == 144 ? 36 : 40, horizontalLead: 0, " +
            "centerHorizontal: true, verticalLead: Viewport.Height == 144 ? 36 : 40, horizontalThreshold: 1);",
            beforeRegistration: "Camera.SetLookahead(vertical: 8, horizontal: 8);"),
        FollowProfileRegression("Camera.SetFollowProfile(0, Follow.Lead, 1, Follow.Lead, true, false);",
            declarations: "static class Follow { const i16 Lead = Viewport.Height == 144 ? 36 : 40; }"),
        // A named constant in the condition selects the same policy as the literal.
        FollowProfileRegression(NamedConstantCondition("Short"), declarations: "const i16 Short = 144; struct Dims { i16 Short; }"),
        FollowProfileRegression(NamedConstantCondition("Short"), declarations: "const Short = 144;"),
        FollowProfileRegression(NamedConstantCondition("View.Short"), declarations: "static class View { const i16 Short = 144; } struct Dims { i16 View; }"),
        // The class that declares the constant may have a conformance list.
        FollowProfileRegression(NamedConstantCondition("View.Short"),
            declarations: "struct View : ICameraTarget { const Short = 144; inline pure i16 X() => 0; inline pure i16 Y() => 0; }"),
    ];

    // The if/else spelling of the 36 / 40 profile with `height` in the condition.
    public static string NamedConstantCondition(string height) =>
        $"if (Viewport.Height == {height}) {{ Camera.SetFollowProfile(0, 36, 1, 36, true, false); }} " +
        "else { Camera.SetFollowProfile(0, 40, 1, 40, true, false); }";

    // Positional and named spellings of the same follow calls, in the first frame's Update (the dynamic
    // runtime) and in a game's Start and Update.
    public static IEnumerable<(string Positional, string Named)> NamedFollowArgumentPrograms() =>
    [
        (FollowProfileRegression(string.Empty, firstFrame:
                "Camera.SetPosition(8, 16); Camera.SetLookahead(12, 4); " +
                "Camera.SetFollowProfile(0, 36, 1, 36, true, false); i16 screenX = Camera.ScreenX(enemy.x);"),
            FollowProfileRegression(string.Empty, firstFrame:
                "Camera.SetPosition(y: 16, x: 8); Camera.SetLookahead(vertical: 4, horizontal: 12); " +
                "Camera.SetFollowProfile(centerVertical: false, verticalThreshold: 36, horizontalLead: 0, " +
                "horizontalThreshold: 1, verticalLead: 36, centerHorizontal: true); i16 screenX = Camera.ScreenX(worldX: enemy.x);")),
        (ManagedFollowRegression("Camera.SetFollowProfile(0, 12, 1, 64, true, false);", "Camera.SetPosition(0, 0);"),
            ManagedFollowRegression(
                "Camera.SetFollowProfile(horizontalLead: 0, verticalLead: 12, horizontalThreshold: 1, " +
                "verticalThreshold: 64, centerHorizontal: true, centerVertical: false);",
                "Camera.SetPosition(x: 0, y: 0);")),
    ];

    // A game that configures follow in Start and positions the camera from Update.
    public static string ManagedFollowRegression(string start, string update) => $$"""
        import RetroSharp.Portable2D;
        SceneAsset Large = Scene.Load("lookahead.tmj");
        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;
            inline pure i16 X() => x;
            inline pure i16 Y() => y;
        }
        struct FollowGame : IGame
        {
            Target target;
            i16 frames;
            void Start()
            {
                target.x = 250;
                target.y = 160;
                Camera.Follow(target);
                {{start}}
            }
            void Update()
            {
                frames += 1;
                target.x += 1;
                if (frames == 90) { {{update}} }
            }
            void Draw() { }
        }
        void Main() { FollowGame game; Game.Run(ref game); }
        """;

    // The capacity report's near-limit fixture: the same follow profile configured in Start (the compact,
    // specialized runtime) or in the first frame's Update (the general, dynamic runtime that keeps its policy
    // in follow state), padded with `paddingLocals` u8 locals of Start, whose sum the game keeps in `padLast`.
    public const string CompactFollowSetup = "Camera.SetFollowProfile(0, " + TargetLead + ", 1, " + TargetLead + ", true, false);";

    // The same profile with a horizontal lead and threshold on the centered axis, which it ignores.
    public const string CenteredAxisFollowSetup = "Camera.SetFollowProfile(12, " + TargetLead + ", 30, " + TargetLead + ", true, false);";

    // The GB 36 / NES 40 vertical lead the follow profile tests use.
    private const string TargetLead = "Viewport.Height == 144 ? 36 : 40";

    // The profile configured in the first frame's Update, which selects the dynamic runtime.
    public static string GeneralFollowProfile() => FollowProfileRegression(string.Empty, firstFrame: CompactFollowSetup);

    public static string PaddedFollowProfile(bool general, int paddingLocals) =>
        FollowProfileRegression(general ? string.Empty : CompactFollowSetup, firstFrame: general ? CompactFollowSetup : string.Empty,
            fields: "u8 padLast;",
            beforeRegistration: paddingLocals == 0
                ? string.Empty
                : $"u8 pad[{paddingLocals}]; pad[0] = 1; pad[{paddingLocals - 1}] = {(paddingLocals - 1) % 200 + 1}; padLast = pad[0] + pad[{paddingLocals - 1}];");

    public static byte PaddedFollowProfileLastValue(int paddingLocals) => (byte)(1 + ((paddingLocals - 1) % 200 + 1));

    // `setup` is the statement after registration in Start, and `beforeRegistration` goes before it.
    // `firstFrame` runs in the first frame's Update, where configuration selects the dynamic follow runtime.
    public static string FollowProfileRegression(string setup, string beforeRegistration = "", string declarations = "",
        string firstFrame = "", string fields = "") => ScriptedGame.Source(
        Declarations("lookahead.tmj", declarations),
        "Enemy enemy; i16 forwardScreenX; i16 forwardY; i16 correctionScreenX; i16 correctionY; i16 reverseY; u8 done; " + fields,
        $"enemy.x = 250; enemy.y = 160; {beforeRegistration} Camera.Follow(enemy); {setup}",
        firstFrame,
        "enemy.x += 1; enemy.y += 1; " + ScriptedGame.Wait(60),
        ScriptedGame.Wait(60),
        "forwardScreenX = enemy.x - Camera.X(); forwardY = Camera.Y();",
        "enemy.x -= 1; enemy.y -= 1; " + ScriptedGame.Wait(20),
        ScriptedGame.Wait(60),
        "correctionScreenX = enemy.x - Camera.X(); correctionY = Camera.Y();",
        "enemy.x -= 1; enemy.y -= 1; " + ScriptedGame.Wait(30),
        ScriptedGame.Wait(100),
        "reverseY = Camera.Y(); done = 1;");

    public static string FollowWindowRegression(int left, int right, int top, int bottom, bool bottomLock) => ScriptedGame.Source(
        Declarations("lookahead.tmj"),
        "Enemy enemy; i16 initialScreenX; i16 initialCameraY; i16 forwardScreenX; i16 steadyX; i16 correctionX; i16 restoredX; " +
        "i16 reverseScreenX; i16 reverseCameraX; i16 reverseCameraY; u8 done;",
        $"enemy.x = 250; enemy.y = 220; Camera.SetFollowWindow({left}, {right}, {top}, {bottom}); " +
        $"Camera.SetFollowBottomLock({(bottomLock ? "true" : "false")}); Camera.Follow(enemy); " +
        "initialScreenX = Camera.ScreenX(enemy.x); initialCameraY = Camera.Y();",
        "enemy.x += 1; " + ScriptedGame.Wait(40),
        ScriptedGame.Wait(40),
        "forwardScreenX = Camera.ScreenX(enemy.x); steadyX = Camera.X();",
        "enemy.x -= 1; " + ScriptedGame.Wait(8),
        "correctionX = Camera.X();",
        "enemy.x += 1; " + ScriptedGame.Wait(8),
        "restoredX = Camera.X();",
        "enemy.x -= 1; enemy.y -= 1; " + ScriptedGame.Wait(80),
        ScriptedGame.Wait(80),
        "reverseScreenX = Camera.ScreenX(enemy.x); reverseCameraX = Camera.X(); reverseCameraY = Camera.Y(); done = 1;");

    // `correction` steps back and forth on alternate frames.
    private static string BackAndForth(int correction) =>
        $"if ((wait & 1) == 0) {{ enemy.x += {correction}; enemy.y += {correction}; }} else {{ enemy.x -= {correction}; enemy.y -= {correction}; }}";

    public static string LookaheadJitterRegression(int correction) => ScriptedGame.Source(
        Declarations("lookahead.tmj"),
        "Enemy enemy; i16 startupX; i16 startupY; bool startupMoved; i16 steadyX; i16 steadyY; bool jitterMoved; i16 jitterTicks; " +
        "i16 reverseX; i16 reverseY; u8 done;",
        "enemy.x = 250; enemy.y = 130; Camera.Follow(enemy); Camera.SetLookahead(24, 12); startupX = Camera.X(); startupY = Camera.Y();",
        ScriptedGame.EachFrame(24, BackAndForth(2), "if (Camera.X() != startupX || Camera.Y() != startupY) { startupMoved = true; }"),
        "enemy.x += 1; enemy.y += 1; " + ScriptedGame.Wait(100),
        ScriptedGame.Wait(80),
        "steadyX = Camera.X(); steadyY = Camera.Y();",
        ScriptedGame.EachFrame(24, BackAndForth(-correction),
            "jitterTicks += 1; if (Camera.X() != steadyX || Camera.Y() != steadyY) { jitterMoved = true; }"),
        "enemy.x -= 1; enemy.y -= 1; " + ScriptedGame.Wait(100),
        "reverseX = Camera.X(); reverseY = Camera.Y(); done = 1;");

    /// <summary>
    /// The camera follows a 16x16 hero over <c>lookahead.tmj</c>, far enough from its edges for every policy and screen,
    /// under the default policy or the one <paramref name="setup"/> sets: the script records where the follow placed the
    /// hero (<c>startX</c>, <c>startY</c>), then the hero walks 80 pixels right and down, then 160 left and 120 of them
    /// up, and the script records the screen margin ahead of it once the camera has caught up each time
    /// (<c>rightMargin</c>, <c>bottomMargin</c>, <c>leftMargin</c>, <c>topMargin</c>) (#4163).
    /// </summary>
    public static string CentredTargetRegression(string setup) => ScriptedGame.Source(
        """
        SceneAsset Large = Scene.Load("lookahead.tmj");
        struct Hero : ICameraTarget
        {
            i16 x;
            i16 y;
            inline pure i16 X() => x;
            inline pure i16 Y() => y;
            inline pure i16 Width() => 16;
            inline pure i16 Height() => 16;
        }
        """,
        "Hero hero; i16 startX; i16 startY; i16 rightMargin; i16 bottomMargin; i16 leftMargin; i16 topMargin; u8 done;",
        $"hero.x = 248; hero.y = 168; Camera.Follow(hero); {setup}",
        "startX = Camera.ScreenX(hero.x); startY = Camera.ScreenY(hero.y);",
        ScriptedGame.EachFrame(80, "hero.x += 1; hero.y += 1;", ""),
        ScriptedGame.Wait(30),
        "rightMargin = Viewport.Width - (Camera.ScreenX(hero.x) + 16); bottomMargin = Viewport.Height - (Camera.ScreenY(hero.y) + 16);",
        ScriptedGame.EachFrame(160, "hero.x -= 1; if (wait < 120) { hero.y -= 1; }", ""),
        ScriptedGame.Wait(30),
        "leftMargin = Camera.ScreenX(hero.x); topMargin = Camera.ScreenY(hero.y); done = 1;");

    public static string ZeroLookaheadParityRegression(bool configure) => ScriptedGame.Source(
        Declarations("lookahead.tmj"),
        "Enemy enemy; i16 rightX; i16 correctionX; u8 done;",
        $"enemy.x = 250; enemy.y = 180; Camera.Follow(enemy); {(configure ? "Camera.SetLookahead(0, 0);" : "")}",
        "enemy.x += 1; " + ScriptedGame.Wait(60),
        ScriptedGame.Wait(20),
        "enemy.x += 3;",
        "rightX = Camera.X(); enemy.x -= 2;",
        "correctionX = Camera.X(); done = 1;");

    public CameraFollowFixture()
    {
        DirectoryPath = Path.Combine(Path.GetTempPath(), "RetroSharp.CameraFollow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
        LargeSize = (64 * 8, 40 * 8);
        SmallSize = (32 * 8, 32 * 8);
        WriteMap("large.tmj", LargeSize.Width / 8, LargeSize.Height / 8);
        WriteMap("small.tmj", SmallSize.Width / 8, SmallSize.Height / 8);
        WriteMap("lookahead.tmj", 64, 48);
        WriteMap("narrow.tmj", NarrowColumns, 18);
        WriteMap(OddScene, OddColumns, 12);
    }

    /// <summary>
    /// A scene of <see cref="OddColumns"/> columns and 12 rows, smaller than every target's screen: on a screen of 32
    /// columns and 30 rows it leaves 18 free on each axis, whose half, 9, is odd.
    /// </summary>
    public const string OddScene = "odd.tmj";

    /// <summary>The columns of <see cref="OddScene"/>.</summary>
    public const int OddColumns = 14;

    /// <summary>
    /// The columns of <c>narrow.tmj</c>, 18 rows tall: fewer than every target's screen shows, by an odd number of
    /// columns, so that the centred start rounds down.
    /// </summary>
    public const int NarrowColumns = 11;

    /// <summary>
    /// The camera follows the enemy over <paramref name="scene"/>, <c>narrow.tmj</c> or <see cref="OddScene"/>, the
    /// program's one scene, or under activation the scene Start
    /// activates after <paramref name="beside"/>, <c>small.tmj</c>, as wide as the widest screen, so that no scene is
    /// wider, or a scene as small: it records the camera
    /// once the follow has settled (<c>startX</c>, <c>startY</c>), after the enemy walks right and down across the scene
    /// (<c>walkedX</c>, <c>walkedY</c>) and,
    /// under activation, in the small scene again with the enemy past its right end (<c>wideX</c>, <c>wideY</c>). The
    /// enemy starts at Y <paramref name="enemyY"/> and walks 80 pixels down. The scene is declared after the one beside
    /// it, or before it when <paramref name="declaredFirst"/>.
    /// </summary>
    public static string NarrowSource(bool activate, string scene = "narrow.tmj", string beside = "small.tmj", int enemyY = 8, bool declaredFirst = false) => ScriptedGame.Source(
        !activate ? $"SceneAsset Narrow = Scene.Load(\"{scene}\");\n{Enemy}"
        : declaredFirst ? $"SceneAsset Narrow = Scene.Load(\"{scene}\");\nSceneAsset Large = Scene.Load(\"{beside}\");\n{Enemy}"
        : Declarations(beside, $"SceneAsset Narrow = Scene.Load(\"{scene}\");"),
        "Enemy enemy; i16 startX; i16 startY; i16 walkedX; i16 walkedY; i16 wideX; i16 wideY; u8 done;",
        (activate ? "Scene.Activate(Narrow); " : "") + $"enemy.x = 8; enemy.y = {enemyY}; Camera.Follow(enemy);",
        [
            "startX = Camera.X(); startY = Camera.Y();",
            ScriptedGame.EachFrame(80, "enemy.x += 1; enemy.y += 1;", ""),
            "walkedX = Camera.X(); walkedY = Camera.Y();" + (activate ? " enemy.x = 300; Scene.Activate(Large);" : ""),
            ScriptedGame.Wait(10),
            "wideX = Camera.X(); wideY = Camera.Y(); done = 1;",
        ]);

    public string DirectoryPath { get; }

    /// <summary>The size in pixels of <c>large.tmj</c>.</summary>
    public (int Width, int Height) LargeSize { get; }

    /// <summary>The size in pixels of <c>small.tmj</c>.</summary>
    public (int Width, int Height) SmallSize { get; }

    /// <summary><see cref="Source"/> in its one scene, which it never activates.</summary>
    public static string SingleWorldSource => Worlds(activate: false);

    /// <summary>
    /// The camera follows the enemy across both axes of the large scene, holds a position the game places, resumes,
    /// and keeps its bounds through activations of the small scene and of the large one again.
    /// </summary>
    public static string Source => Worlds(activate: true);

    private static string Worlds(bool activate) => ScriptedGame.Source(
        Declarations("large.tmj", activate ? "SceneAsset Small = Scene.Load(\"small.tmj\");" : ""),
        "Enemy enemy; i16 startX; i16 startY; i16 quietX; i16 quietY; bool outside; i16 ascendedX; i16 ascendedY; i16 edgeX; i16 edgeY; " +
        "i16 manualX; i16 manualY; i16 resumedX; i16 resumedY; i16 smallX; i16 smallY; i16 reusedX; i16 reusedY; i16 originX; i16 originY; u8 done;",
        (activate ? "Scene.Activate(Large); " : "") + "enemy.x = 300; enemy.y = 240; Camera.Follow(enemy);",
        [
            "startX = Camera.X(); startY = Camera.Y(); enemy.x -= 1; enemy.y -= 1;",
            "quietX = Camera.X(); quietY = Camera.Y();",
            // A fixed vertical camera loses this ascending target. Both axes move together and the point must
            // remain within the viewport.
            ScriptedGame.EachFrame(180, "enemy.x -= 1; enemy.y -= 1;",
                "i16 screenX = Camera.ScreenX(enemy.x); i16 screenY = Camera.ScreenY(enemy.y); " +
                "if (screenX < 0 || screenX >= Viewport.Width || screenY < 0 || screenY >= Viewport.Height) { outside = true; }"),
            "ascendedX = Camera.X(); ascendedY = Camera.Y(); enemy.x = 700; enemy.y = 400;",
            ScriptedGame.Wait(300),
            "edgeX = Camera.X(); edgeY = Camera.Y(); Camera.SetPosition(12, 10);",
            ScriptedGame.Wait(200),
            "manualX = Camera.X(); manualY = Camera.Y(); Camera.ResumeFollow();",
            "resumedX = Camera.X(); resumedY = Camera.Y();" + (activate ? " Scene.Activate(Small);" : ""),
            .. activate
                ? (string[])["smallX = Camera.X(); smallY = Camera.Y(); Scene.Activate(Large);", "reusedX = Camera.X(); reusedY = Camera.Y();"]
                : [],
            "enemy.x = -100; enemy.y = -100;",
            ScriptedGame.Wait(200),
            "originX = Camera.X(); originY = Camera.Y(); done = 1;",
        ]);

    private void WriteMap(string name, int width, int height) => File.WriteAllText(Path.Combine(DirectoryPath, name), $$"""
        {
          "type": "map", "orientation": "orthogonal", "infinite": false,
          "width": {{width}}, "height": {{height}}, "tilewidth": 8, "tileheight": 8,
          "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
          "tilesets": [],
          "layers": [{ "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}},
              "data": [{{string.Join(',', Enumerable.Repeat(0, width * height))}}] }]
        }
        """);

    public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
}
