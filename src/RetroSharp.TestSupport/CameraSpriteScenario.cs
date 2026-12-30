namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// <see cref="CameraSpriteScenario"/>'s programs on one target's test machine. Each target project implements
/// it over its own machine.
/// </summary>
internal abstract class CameraSpriteMachine
{
    /// <summary>
    /// Runs one displayed frame up to the middle of its picture, and asserts that it reset nothing and wrote
    /// video memory and the scroll registers only while the hardware allows it.
    /// </summary>
    public abstract void Frame(string context);

    /// <summary>
    /// The world pixel at the screen's top-left corner, as the scroll registers place it now, modulo
    /// <see cref="ScrollRange"/> on each axis.
    /// </summary>
    public abstract (int X, int Y) Scroll { get; }

    /// <summary>
    /// The world pixel at the screen's top-left corner the picture shows now, whole: the scroll registers'
    /// low bits, placed beside the camera the target holds.
    /// </summary>
    public abstract (int X, int Y) ShownCamera(string context);

    /// <summary>The screen's size in pixels: the Game Gear's LCD window on the Game Gear.</summary>
    public abstract (int Width, int Height) Screen { get; }

    /// <summary>Every hardware sprite the screen shows now, as its box in screen pixels.</summary>
    public abstract IReadOnlyList<PixelBox> Pieces { get; }

    /// <summary>
    /// The top-left screen pixel of the marker the program draws, the only sprite it draws, as the hardware
    /// shows it now, or null when no sprite shows.
    /// </summary>
    public (int X, int Y)? Marker
    {
        get
        {
            var pieces = Pieces;
            return pieces.Count == 0 ? null : (pieces.Min(piece => piece.X), pieces.Min(piece => piece.Y));
        }
    }

    /// <summary>How many pixels the scroll registers span before they wrap: 256, or 512 with the NES's nametable bit.</summary>
    public virtual int ScrollRange => 256;

    /// <summary>
    /// Asserts that the background the screen shows now is the world under the camera the picture shows, when
    /// the machine knows the world and does not check it on each frame already; otherwise checks nothing.
    /// </summary>
    public virtual void AssertShowsTheWorld(string context)
    {
    }

    /// <summary>Whether the screen shows the picture: the LCD, the VDP's display or the PPU's rendering is on.</summary>
    public abstract bool DisplayOn { get; }

    /// <summary>
    /// The most pixels one placement walks the target's camera toward a position set farther away, or
    /// <see cref="int.MaxValue"/> when the target places the camera wherever it is set.
    /// </summary>
    public virtual int MaximumCameraStep => int.MaxValue;

    /// <summary>
    /// Called once the run ends: asserts what the machine watched of the world's animated tiles on each frame
    /// (<see cref="AssertShowsTheWorld"/>), when it watches them; otherwise checks nothing.
    /// </summary>
    public virtual void AssertAnimationRan(string target)
    {
    }

    /// <summary>The tile the background map holds now at <paramref name="column"/>, <paramref name="row"/>.</summary>
    public virtual int TilemapCell(int column, int row) =>
        throw new NotSupportedException("The machine does not read its background map's cells.");

    /// <summary>The target's tile that shows subtile <paramref name="cell"/> of the scene's tile <paramref name="number"/>.</summary>
    public virtual int SceneTile(int number, int cell) =>
        throw new NotSupportedException("The machine does not know the scene's tile table.");
}

/// <summary>
/// The managed camera pans while the game draws a sprite at a fixed place in the world (#1566). On every
/// displayed frame the scroll registers and the sprite the hardware shows must put the sprite on that place,
/// whether <c>Camera.Follow</c> moves the camera or the game sets it with <c>Camera.SetPosition</c> and
/// <c>Game.Run</c> applies it: the background must not lead the sprite by a camera step while the view moves.
/// </summary>
internal static class CameraSpriteScenario
{
    /// <summary>The sample whose world and sprite the programs use, from the repository's root.</summary>
    public const string BaseDirectory = "samples/managed-world";

    // Each period pans 128 pixels right, rests, pans back and rests.
    private const int Period = 160;

    private const int PanPixels = 128;

    // The frames before the observation: the camera reaches its first place and the first pan starts.
    private const int WarmUpFrames = 240;

    private const string RoomDeclaration = """SceneAsset Room = Scene.Load("../shared/managed-world/room.tmx");""";

    private const string Header = $"""
                                  import RetroSharp.Portable2D;

                                  SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
                                  BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                                  SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                                  {RoomDeclaration}

                                  """;

    // The pan's script: each period of 160 frames Update moves `moved` from 0 to 128 by SPEED pixels a frame,
    // and back from frame 80.
    private const string Pan = """
                                       if (step < 80) { if (moved < 128) { moved += SPEED; } }
                                       else if (moved > 0) { moved -= SPEED; }
                                       step += 1;
                                       if (step >= 160) { step = 0; }
                               """;

    /// <summary>
    /// <c>Camera.Follow</c> on a target that walks the pan from x 240. The follow keeps the target between a
    /// quarter and half of the screen's width, so the camera rests between 240 less a quarter of the width and
    /// 368 less half of it, and a marker at x 300 stays on the screen of every target.
    /// </summary>
    public static CameraSpriteProgram Follow(int speed) => new($"follow at {speed}", speed, 300, (Header + """
                                                           struct Walker : ICameraTarget
                                                           {
                                                               i16 x;
                                                               i16 y;

                                                               pure i16 X() => x;
                                                               pure i16 Y() => y;
                                                           }

                                                           struct PanGame : IGame
                                                           {
                                                               Walker walker;
                                                               i16 moved;
                                                               u8 step;

                                                               void Start()
                                                               {
                                                                   walker.x = 240;
                                                                   walker.y = 72;
                                                                   Camera.Follow(walker);
                                                               }

                                                               void Update()
                                                               {
                                                           PAN
                                                                   walker.x = 240 + moved;
                                                               }

                                                               void Draw()
                                                               {
                                                                   Sprite.DrawWorld(Hero, 300, 64, 0);
                                                               }
                                                           }

                                                           void Main()
                                                           {
                                                               PanGame game;
                                                               Game.Run(ref game);
                                                           }
                                                           """).Replace("PAN", Pan, StringComparison.Ordinal).Replace("SPEED", speed.ToString(), StringComparison.Ordinal));

    /// <summary>
    /// The game sets the camera with <c>Camera.SetPosition</c> each update, from x 128 to 256, and
    /// <c>Game.Run</c> applies it after each frame wait; a marker at x 260 stays on the screen of every target. It
    /// names no <c>Camera.Init</c>: the camera is the room's (#1717).
    /// </summary>
    public static CameraSpriteProgram SetPosition(int speed) => new($"set position at {speed}", speed, 260, (Header + """
                                                                struct PanGame : IGame
                                                                {
                                                                    i16 moved;
                                                                    u8 step;

                                                                    void Start()
                                                                    {
                                                                        Camera.SetPosition(128, 0);
                                                                    }

                                                                    void Update()
                                                                    {
                                                                PAN
                                                                        Camera.SetPosition(128 + moved, 0);
                                                                    }

                                                                    void Draw()
                                                                    {
                                                                        Sprite.DrawWorld(Hero, 260, 64, 0);
                                                                    }
                                                                }

                                                                void Main()
                                                                {
                                                                    PanGame game;
                                                                    Game.Run(ref game);
                                                                }
                                                                """).Replace("PAN", Pan, StringComparison.Ordinal).Replace("SPEED", speed.ToString(), StringComparison.Ordinal));

    /// <summary>
    /// A game loop of its own, with no <c>Game.Run</c>: after each frame wait it applies the camera, draws, and
    /// sets the next camera position, from x 128 to 256 as <see cref="SetPosition"/> does. It names no
    /// <c>Camera.Init</c>: the camera is the room's (#1717).
    /// </summary>
    public static CameraSpriteProgram OwnLoop(int speed) => OwnLoopDrawing(speed, $"own loop at {speed}", "Sprite.DrawWorld(Hero, 260, 64, 0);");

    /// <summary>
    /// <see cref="OwnLoop"/> drawing its marker in screen space where <c>Camera.ScreenX</c> and <c>Camera.ScreenY</c>
    /// put it, so it stays on its world pixel only if <c>Camera.X()</c> and <c>Camera.Y()</c> read the camera the
    /// screen shows, with no <c>Camera.Follow</c> and no <c>Camera.Init</c> (#1717).
    /// </summary>
    public static CameraSpriteProgram ReadsCamera(int speed) =>
        OwnLoopDrawing(speed, $"own loop reading the camera at {speed}", "Sprite.Draw(Hero, Camera.ScreenX(260), Camera.ScreenY(64), 0);");

    private static CameraSpriteProgram OwnLoopDrawing(int speed, string name, string draw) => new(name, speed, 260, (Header + """
                                                                void Main()
                                                                {
                                                                    Video.Init();
                                                                    i16 moved = 0;
                                                                    u8 step = 0;
                                                                    while (true)
                                                                    {
                                                                        Video.WaitVBlank();
                                                                        Camera.Apply();
                                                                        DRAW
                                                                PAN
                                                                        Camera.SetPosition(128 + moved, 0);
                                                                    }
                                                                }
                                                                """).Replace("DRAW", draw, StringComparison.Ordinal).Replace("PAN", Pan, StringComparison.Ordinal).Replace("SPEED", speed.ToString(), StringComparison.Ordinal));

    /// <summary>
    /// A game loop of its own that updates the game after each frame wait, then sets the camera position and
    /// applies it at once, then draws, from x 128 to 256 as <see cref="SetPosition"/> does (#1575). The update
    /// takes the rest of the vertical blank, so the application runs while the picture is drawn and must leave
    /// its video writes to the next frame wait. With <paramref name="sourceWorld"/> the world is written in
    /// source, 64 columns of 4 rows from row 10, instead of loaded from the sample's room. With
    /// <paramref name="waitsLast"/> the loop waits for the frame after it draws instead of before its update (#2089).
    /// </summary>
    public static CameraSpriteProgram OwnLoopSetPositionFirst(int speed, bool sourceWorld = false, bool waitsLast = false)
    {
        var header = sourceWorld ? Header.Replace(RoomDeclaration, string.Empty, StringComparison.Ordinal) : Header;
        var world = sourceWorld
            ? string.Concat(Enumerable.Range(0, 64).Select(column => $"Scene.Column({column}, {1 + (column % 5)}, {1 + ((column + 1) % 5)}, {1 + ((column + 2) % 5)}, {1 + ((column + 3) % 5)});\n"))
              + "Scene.Map(64, 10, 4);\nCamera.Init(64, 10, 4);"
            : "Camera.Init(64, 0, 18);";
        var (waitFirst, waitLast) = waitsLast ? (string.Empty, "Video.WaitVBlank();") : ("Video.WaitVBlank();", string.Empty);
        return new($"own loop setting the position first{(sourceWorld ? " over a source world" : string.Empty)}{(waitsLast ? " waiting last" : string.Empty)} at {speed}", speed, 260, (header + """
                                                                void Main()
                                                                {
                                                                    Video.Init();
                                                                WORLD
                                                                    i16 moved = 0;
                                                                    u8 step = 0;
                                                                    u8 busy = 0;
                                                                    while (true)
                                                                    {
                                                                        WAITFIRST
                                                                        for (u8 work = 0; work < 150; work++) { busy += work; }
                                                                PAN
                                                                        Camera.SetPosition(128 + moved, 0);
                                                                        Camera.Apply();
                                                                        Sprite.DrawWorld(Hero, 260, 64, 0);
                                                                        WAITLAST
                                                                    }
                                                                }
                                                                """).Replace("WORLD", world, StringComparison.Ordinal).Replace("WAITFIRST", waitFirst, StringComparison.Ordinal).Replace("WAITLAST", waitLast, StringComparison.Ordinal).Replace("PAN", Pan, StringComparison.Ordinal).Replace("SPEED", speed.ToString(), StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs two periods of the pan and checks every displayed frame: the marker shows, its screen pixel plus the
    /// scroll is its world pixel horizontally, and the same on every frame vertically, where the camera never
    /// moves. The view must have moved on as many frames as one whole pan takes, by the program's speed at a
    /// time somewhere, or by the camera's whole walk when the program asks for more, so the check is not vacuous.
    /// With <paramref name="smooth"/>, at a speed whose smoothness the camera guarantees
    /// (<see cref="CameraSpriteTopSpeedScenario.SmoothSpeed"/>), the view moves its whole step on every frame of each
    /// pan: it never holds a frame and then makes up for it.
    /// </summary>
    public static void Run(CameraSpriteMachine machine, string targetName, CameraSpriteProgram program, bool smooth = false)
    {
        var target = $"{targetName} {program.Name}";
        var speed = program.Speed;
        Assert.True(
            !smooth || speed <= CameraSpriteTopSpeedScenario.SmoothSpeed,
            $"{target}: the camera guarantees a smooth pan only up to {CameraSpriteTopSpeedScenario.SmoothSpeed} pixels a frame.");
        for (var frame = 0; frame < WarmUpFrames; frame++)
        {
            machine.Frame($"{target} warm-up frame {frame}");
        }

        var moves = 0;
        var largest = 0;
        int? worldY = null;
        (int X, int Y)? previous = null;
        for (var frame = 0; frame < 2 * Period; frame++)
        {
            var context = $"{target} frame {frame}";
            machine.Frame(context);
            var scroll = machine.Scroll;
            var marker = machine.Marker;
            Assert.True(marker is not null, $"{context}: the marker does not show under scroll {scroll.X},{scroll.Y}.");
            var world = (X: (marker!.Value.X + scroll.X) % machine.ScrollRange, Y: (marker.Value.Y + scroll.Y) % machine.ScrollRange);
            Assert.True(
                world.X == program.MarkerX % machine.ScrollRange,
                $"{context}: the marker shows at world x {world.X} under scroll {scroll.X},{scroll.Y} (screen {marker.Value.X},{marker.Value.Y}), not at {program.MarkerX}.");
            worldY ??= world.Y;
            Assert.True(
                world.Y == worldY,
                $"{context}: the marker shows at world y {world.Y} under scroll {scroll.X},{scroll.Y} (screen {marker.Value.X},{marker.Value.Y}), where it showed at {worldY}.");
            if (previous is { } last && last.X != scroll.X)
            {
                moves++;
                var step = ((scroll.X - last.X) % machine.ScrollRange + machine.ScrollRange) % machine.ScrollRange;
                largest = Math.Max(largest, Math.Min(step, machine.ScrollRange - step));
                Assert.True(
                    !smooth || Math.Min(step, machine.ScrollRange - step) == speed,
                    $"{context}: the view moved from scroll {last.X} to {scroll.X}, not by the pan's {speed} pixels.");
            }

            previous = scroll;
        }

        // The run watches two periods from the start of a pan back: four whole pans.
        Assert.True(
            !smooth || moves == 4 * PanPixels / speed,
            $"{target}: the view moved on {moves} frames of four pans of {PanPixels / speed} steps each, so a pan held a frame.");
        var shownSpeed = Math.Min(speed, machine.MaximumCameraStep);
        Assert.True(
            moves >= PanPixels / shownSpeed && largest >= shownSpeed,
            $"{target}: the view moved on {moves} frames, at most {largest} pixels at a time, so the run no longer pans at {shownSpeed} pixels a frame (it rests at {previous}).");
    }
}

/// <summary>
/// The camera pans across world changes (#1566): a world's commit resets the camera and its scroll, and the
/// next frame waits must show the new world's camera, never the scroll the old world's camera left behind.
/// </summary>
internal static class CameraSpriteWorldChangeScenario
{
    // Two rooms 64 by 18 tiles, whose columns every target streams; the marker stands at the same world place
    // in both.
    private const string Source = """
                                  import RetroSharp.Portable2D;

                                  SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
                                  BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                                  SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                                  SceneAsset Room = Scene.Load("../shared/tiled-triggers/room-a.tmj");
                                  SceneAsset Again = Scene.Load("../shared/tiled-triggers/room-b.tmj");

                                  struct PanGame : IGame
                                  {
                                      i16 moved;
                                      u8 step;
                                      u8 changes;

                                      void Start()
                                      {
                                          Camera.Init(64, 0, 18);
                                          Camera.SetPosition(20, 0);
                                      }

                                      void Update()
                                      {
                                          if (step < 80) { if (moved < 128) { moved += 8; } }
                                          else if (moved > 0) { moved -= 8; }
                                          step += 1;
                                          if (step >= 160) { step = 0; }
                                          if (step == 60 && changes < 2)
                                          {
                                              changes += 1;
                                              if (changes == 1) { Scene.Activate(Again); }
                                              else { Scene.Activate(Room); }
                                              return;
                                          }
                                          Camera.SetPosition(20 + moved, 0);
                                      }

                                      void Draw()
                                      {
                                          Sprite.DrawWorld(Hero, 200, 64, 0);
                                      }
                                  }

                                  void Main()
                                  {
                                      PanGame game;
                                      Game.Run(ref game);
                                  }
                                  """;

    private const int MarkerX = 200;

    // The camera walks from 20 to 148 and back, and each change comes at 148, far from the commit's camera, 0,
    // whatever multiple of 256 the scroll registers drop.
    private const int CheckedMarkers = 100;

    private const int MaximumFrames = 2_000;

    /// <summary>The program, compiled by each target.</summary>
    public static string Program => Source;

    /// <summary>
    /// Runs the game through two world changes, each while the camera is far from where the commit puts it. On
    /// every displayed frame that shows the marker it stands at its world place. From the second frame a world
    /// shows, the scroll moves by at most <paramref name="cameraStep"/> pixels a frame: a frame wait that showed
    /// the old world's camera again would move it as far as the commit did.
    /// </summary>
    public static void Run(CameraSpriteMachine machine, string target, int cameraStep)
    {
        // Boot and the first world's activation come first: the run starts once the game draws in its world.
        var frame = 0;
        for (; machine.Marker is null || !machine.DisplayOn; frame++)
        {
            Assert.True(frame < MaximumFrames, $"{target}: the game never drew its marker.");
            machine.Frame($"{target} frame {frame}");
        }

        var changes = 0;
        var displayed = 1;
        var largestCommitMove = 0;
        var markers = 0;
        (int X, int Y)? previous = machine.Scroll;
        for (; changes < 2 || displayed < 60; frame++)
        {
            Assert.True(frame < MaximumFrames, $"{target}: the game did not get through its scene changes.");
            var context = $"{target} frame {frame}";
            machine.Frame(context);
            if (!machine.DisplayOn)
            {
                if (displayed > 0)
                {
                    changes++;
                }

                displayed = 0;
                continue;
            }

            displayed++;
            var scroll = machine.Scroll;
            if (previous is { } last)
            {
                var step = Math.Abs(((scroll.X - last.X) % machine.ScrollRange + machine.ScrollRange + (machine.ScrollRange / 2)) % machine.ScrollRange - (machine.ScrollRange / 2));
                if (displayed == 1)
                {
                    largestCommitMove = Math.Max(largestCommitMove, step);
                }
                else
                {
                    Assert.True(
                        step <= cameraStep,
                        $"{context}: the scroll moved {step} pixels from {last.X} to {scroll.X} on the scene's frame {displayed}, more than the camera's step.");
                }
            }

            previous = scroll;

            // The marker leaves the screen while the camera walks from the commit's place.
            if (machine.Marker is not { } marker)
            {
                continue;
            }

            markers++;
            var world = (marker.X + scroll.X) % machine.ScrollRange;
            Assert.True(
                world == MarkerX % machine.ScrollRange,
                $"{context}: the marker shows at world x {world} under scroll {scroll.X},{scroll.Y} (screen {marker.X},{marker.Y}), not at {MarkerX}.");
        }

        Assert.True(markers >= CheckedMarkers, $"{target}: the marker showed on {markers} frames, so the test does not watch it.");
        Assert.True(
            largestCommitMove > 2 * cameraStep,
            $"{target}: the commits moved the scroll at most {largestCommitMove} pixels, so a frame showing the old scene's camera again would pass.");
    }
}

/// <summary>
/// The camera pans at its target's top speed over a frozen game's world (#1676): the game sets it with
/// <c>Camera.SetPosition</c> from the world's left end to its right end and back, along the world's bottom, resting
/// two seconds at each end, and draws the 16-pixel markers that stand every 128 pixels along it, eight of them around
/// the camera's place, with <c>Sprite.DrawWorld</c>. A diagonal pan also climbs from the bottom and comes back down
/// while it runs, zigzagging (#1714). On every displayed frame each
/// sprite piece the hardware shows is a piece of a marker at its world place under the camera the picture shows,
/// every marker the screen holds whole shows all its pieces, the picture never moves faster across than the pan, and
/// the machine checks the background, the video writes and resets. Up to <see cref="SmoothSpeed"/> pixels a frame on
/// each axis, the speed whose smoothness the camera guarantees on every machine (#1821), the picture also moves at the
/// pan's speed on each axis whenever it is between the ends, without a stalled frame; above it the picture may stutter.
/// A busy game spends a growing while of each update, up to most of a frame, on work of its own, so the camera's commit
/// starts on every line of the picture; its picture may then also hold still on a frame its update overran. A game
/// that sets tiles also sets, in each update, a tile of the scene's 16 by 16 grid of 16-pixel tiles that the screen does
/// not show, 13 columns right and 12 rows down of the camera it places, wrapping, to a tile of that camera's column
/// (#1714, #2373): the four cells of the tile set for the camera a frame shows hold its tile's subtiles by the next
/// frame, and the camera streams over them before the screen shows them.
/// </summary>
internal static class CameraSpriteTopSpeedScenario
{
    /// <summary>The most pixels a frame on each axis at which the camera guarantees a smooth picture (#1821).</summary>
    public const int SmoothSpeed = 4;

    private const int SetColumnsAhead = 13;
    private const int SetRowsAhead = 12;

    private const int MarkerSize = 16;
    private const int FirstMarkerX = 64;
    private const int MarkerSpacing = 128;

    // The markers stand this far above the world's bottom, on the screen of every target.
    private const int MarkerRise = 48;

    private const int MaximumWarmUpFrames = 2_000;

    // A target may show a screen-tall world one tile row lower, so that its bottom row clears the overscan (the
    // NES); its sprites move with it.
    private const int RowInset = 8;

    private const string Source = """
                                  import RetroSharp.Portable2D;

                                  SpriteAsset Marker = Sprite.Asset("SPRITE");
                                  SceneAsset Level = Scene.Load("MAP");

                                  struct PanGame : IGame
                                  {
                                      i16 x;
                                      i16 y;
                                      bool back;
                                      bool up;
                                      u8 rest;
                                      u16 busy;
                                      u16 work;

                                      void Start()
                                      {
                                          Camera.Init(COLUMNS, 0, ROWS);
                                          y = BOTTOM;
                                          up = true;
                                          Camera.SetPosition(0, y);
                                          rest = 120;
                                      }

                                      // The camera rests while the picture reaches it, runs to an end, rests there, and runs back,
                                      // climbing and coming down between TOP and the bottom while it runs.
                                      void Update()
                                      {
                                          BUSYWORK
                                          if (rest > 0)
                                          {
                                              rest -= 1;
                                          }
                                          else
                                          {
                                              if (back)
                                              {
                                                  x -= SPEED;
                                                  if (x <= 0) { x = 0; back = false; rest = 120; }
                                              }
                                              else
                                              {
                                                  x += SPEED;
                                                  if (x >= RIGHT) { x = RIGHT; back = true; rest = 120; }
                                              }

                                              if (up)
                                              {
                                                  y -= RISE;
                                                  if (y <= TOP) { y = TOP; up = false; }
                                              }
                                              else
                                              {
                                                  y += RISE;
                                                  if (y >= BOTTOM) { y = BOTTOM; up = true; }
                                              }
                                          }

                                          Camera.SetPosition(x, y);
                                          SETTILE
                                      }

                                      // The eight markers around the camera's place: the picture may trail it while it runs.
                                      void Draw()
                                      {
                                          i16 first = ((x >> 7) << 7) - 448;
                                          for (u8 marker = 0; marker < 8; marker++)
                                          {
                                              Sprite.DrawWorld(Marker, first + (((i16)marker) << 7), MARKERY, 0);
                                          }
                                      }
                                  }

                                  void Main()
                                  {
                                      PanGame game;
                                      Game.Run(ref game);
                                  }
                                  """;

    /// <summary>
    /// The program over <paramref name="game"/>'s frozen world (runner or runner-lift), its crawler as the
    /// marker, panning <paramref name="speed"/> pixels a frame on a screen of <paramref name="screen"/>, and
    /// <paramref name="rise"/> pixels a frame up and down while it pans, and, when <paramref name="busy"/>, busy; when
    /// <paramref name="sets"/>, it sets a tile in each update.
    /// </summary>
    public static CameraSpriteTopSpeedProgram Program(string game, int speed, (int Width, int Height) screen, int rise = 0, bool busy = false, bool sets = false)
    {
        var (map, sprite) = game switch
        {
            "runner" => ("assets/maps/stage1.tmx", "assets/crawler.aseprite"),
            "runner-lift" => ("assets/maps/Part2.tmx", "assets/shared/sprites/crawler.aseprite"),
            _ => throw new ArgumentException($"No frozen scene for '{game}'.", nameof(game)),
        };
        var directory = PerceptionGame.Get(game).Directory;
        var mapPath = Path.Combine(directory, map);
        var level = System.Xml.Linq.XDocument.Load(mapPath).Root!;
        int Attribute(string name) => int.Parse(level.Attribute(name)!.Value, System.Globalization.CultureInfo.InvariantCulture);
        var width = Attribute("width") * Attribute("tilewidth");
        var height = Attribute("height") * Attribute("tileheight");
        var markerY = height - MarkerRise;
        var right = width - screen.Width;
        var bottom = height - screen.Height;
        // The climb ends on a whole number of steps, so the picture moves the whole rise on every frame of the pan.
        var top = rise == 0 ? bottom : bottom % rise;
        // The loop grows 3 iterations an update and starts again past 240; near its peak the update outlasts the frame on
        // the slower targets (about 200 lines of a 154-line frame on the Game Boy), and such a frame's picture is held.
        var work = busy ? "busy += 3; if (busy > 240) { busy = 0; } for (u16 i = 0; i < busy; i++) { work += i; }" : "";
        var setTile = sets ? $"Tilemap.Set((u8)(((x >> 4) + {SetColumnsAhead}) & 15), (u8)(((y >> 4) + {SetRowsAhead}) & 15), (u8)((x >> 4) & 7));" : "";
        var source = Source
            .Replace("BUSYWORK", work, StringComparison.Ordinal)
            .Replace("SETTILE", setTile, StringComparison.Ordinal)
            .Replace("SPRITE", sprite, StringComparison.Ordinal)
            .Replace("MAP", map, StringComparison.Ordinal)
            .Replace("SPEED", speed.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("RISE", rise.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("TOP", top.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("RIGHT", right.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("COLUMNS", (width / 8).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("ROWS", (height / 8).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("BOTTOM", bottom.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("MARKERY", markerY.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var name = (rise == 0 ? $"{game} at {speed}" : $"{game} at {speed} rising {rise}") + (busy ? " busy" : "") + (sets ? " setting tiles" : "");
        return new(name, speed, rise, busy, sets, directory, mapPath, width, bottom, markerY, right, source);
    }

    /// <summary>
    /// Runs the program from its first displayed frame with a marker until the picture has reached the world's
    /// right end and come back to its left end, checking every frame.
    /// </summary>
    public static void Run(CameraSpriteMachine machine, string targetName, CameraSpriteTopSpeedProgram program)
    {
        var smooth = program.Speed <= SmoothSpeed && program.Rise <= SmoothSpeed;
        var target = $"{targetName} {program.Name}";
        var frame = 0;
        for (; !(machine.DisplayOn && machine.Pieces.Count > 0 && machine.ShownCamera($"{target} frame {frame}").Y - program.Bottom is >= 0 and <= RowInset); frame++)
        {
            Assert.True(frame < MaximumWarmUpFrames, $"{target}: the game never showed its scene with a marker.");
            machine.Frame($"{target} warm-up frame {frame}");
        }

        var previous = machine.ShownCamera($"{target} frame {frame}");
        var reachedRight = false;
        var wholeMarkers = 0;
        var lastFrame = frame + (4 * program.RightEnd / program.Speed) + 600;
        for (var back = false; !back; frame++)
        {
            Assert.True(frame < lastFrame, $"{target}: the picture did not reach the scene's right end and come back (it reached the right end: {reachedRight}; it shows x {previous.X}).");
            var context = $"{target} frame {frame}";
            machine.Frame(context);
            Assert.True(machine.DisplayOn, $"{context}: the screen went dark while the camera panned.");
            var camera = machine.ShownCamera(context);
            var step = Math.Abs(camera.X - previous.X);
            Assert.True(
                step <= program.Speed,
                $"{context}: the picture moved from {previous.X},{previous.Y} to {camera.X},{camera.Y}, faster across than the pan's {program.Speed} pixels a frame.");
            if (smooth)
            {
                // Between the ends the picture runs; at an end it rests or sets off. It climbs only while it runs, and a
                // busy game's picture holds still on a frame its update overran.
                var rise = Math.Abs(camera.Y - previous.Y);
                var runs = step != 0 || (previous.X != 0 && previous.X != program.RightEnd);
                var moves = runs && !(program.Busy && step == 0 && rise == 0);
                Assert.True(
                    moves ? step == program.Speed && rise == program.Rise : rise == 0,
                    $"{context}: the picture moved from {previous.X},{previous.Y} to {camera.X},{camera.Y}, where it {(runs ? $"runs {program.Speed} pixels a frame across and {program.Rise} up or down" : "rests")}.");
            }

            machine.AssertShowsTheWorld(context);
            if (program.Sets)
            {
                AssertSetTile(machine, previous, context);
            }

            wholeMarkers += AssertMarkersInPlace(machine, program, camera, context);
            reachedRight |= camera.X == program.RightEnd;
            back = reachedRight && camera.X == 0;
            previous = camera;
        }

        Assert.True(wholeMarkers > 0, $"{target}: no marker showed whole, so the test does not watch the sprites.");
        machine.AssertAnimationRan(target);
    }

    // The four cells of the tile the game set for the camera the last frame showed hold that camera's tile's subtiles.
    private static void AssertSetTile(CameraSpriteMachine machine, (int X, int Y) camera, string context)
    {
        var (column, row) = (((camera.X >> 4) + SetColumnsAhead) & 15, ((camera.Y >> 4) + SetRowsAhead) & 15);
        var number = (camera.X >> 4) & 7;
        for (var cell = 0; cell < 4; cell++)
        {
            var (x, y) = ((2 * column) + (cell % 2), (2 * row) + (cell / 2));
            var shown = machine.TilemapCell(x, y);
            Assert.True(
                shown == machine.SceneTile(number, cell),
                $"{context}: the cell {x},{y} the game set for camera {camera.X},{camera.Y}, shown the frame before, holds tile {shown}, not subtile {cell} of tile {number}, {machine.SceneTile(number, cell)}.");
        }
    }

    // Each piece shown is a piece of a marker at its world place, 8 pixels wide on a column of the marker and a
    // whole number of its heights down it; each marker the screen holds whole shows all its pieces. Returns how
    // many markers the screen holds whole.
    private static int AssertMarkersInPlace(CameraSpriteMachine machine, CameraSpriteTopSpeedProgram program, (int X, int Y) camera, string context)
    {
        var pieces = machine.Pieces;
        var height = pieces.Count == 0 ? 8 : pieces[0].Height;
        IEnumerable<(int X, int Y)> Parts(int markerX) =>
            from dx in new[] { 0, 8 }
            from dy in Enumerable.Range(0, MarkerSize / height).Select(row => row * height)
            select (markerX + dx, program.MarkerY + dy);

        var markers = Enumerable.Range(0, ((program.WorldWidth - FirstMarkerX - 1) / MarkerSpacing) + 1).Select(index => FirstMarkerX + (index * MarkerSpacing)).ToArray();
        var parts = markers.SelectMany(Parts).ToHashSet();
        var shown = pieces.Select(piece => (X: camera.X + piece.X, Y: camera.Y + piece.Y)).ToHashSet();
        var stray = pieces.Where(piece => piece.Width != 8 || piece.Height != height || !parts.Contains((camera.X + piece.X, camera.Y + piece.Y))).ToArray();
        Assert.True(
            stray.Length == 0,
            $"{context}: under camera {camera.X},{camera.Y} sprite pieces show at screen {string.Join(", ", stray.Take(4).Select(piece => $"{piece.X},{piece.Y} ({piece.Width}x{piece.Height})"))}, at no marker's scene place.");
        var screen = machine.Screen;
        var whole = markers.Where(x => x >= camera.X && x + MarkerSize <= camera.X + screen.Width
                                       && program.MarkerY >= camera.Y && program.MarkerY + MarkerSize <= camera.Y + screen.Height).ToArray();
        foreach (var markerX in whole)
        {
            var missing = Parts(markerX).Where(part => !shown.Contains(part)).ToArray();
            Assert.True(
                missing.Length == 0,
                $"{context}: the marker at scene {markerX},{program.MarkerY}, whole on the screen under camera {camera.X},{camera.Y}, misses its pieces at scene {string.Join(", ", missing)}.");
        }

        return whole.Length;
    }
}

/// <summary>
/// One of <see cref="CameraSpriteTopSpeedScenario"/>'s programs: its name, its top speed, its climb a frame, whether it is
/// busy, the frozen game's directory, its world's map, the world's width in pixels, the camera's y at the world's bottom, the markers'
/// world y, the camera's right end and its source.
/// </summary>
internal sealed record CameraSpriteTopSpeedProgram(string Name, int Speed, int Rise, bool Busy, bool Sets, string Directory, string MapPath, int WorldWidth, int Bottom, int MarkerY, int RightEnd, string Source);

/// <summary>One of <see cref="CameraSpriteScenario"/>'s programs: its name, its pan's speed, the marker's world x and its source.</summary>
internal sealed record CameraSpriteProgram(string Name, int Speed, int MarkerX, string Source);

/// <summary>
/// The camera jumps (#1790): a loop of the game's own sets the camera, from the world's top-left corner, to its far
/// right end, then to its bottom too, then a tile left of the world, then a tile above it. On every displayed frame the
/// picture moves toward the position the game asked for, never past it, at most the camera's step on each axis, until
/// it shows that position, where it stays. The walk may stutter: it runs above the 4 pixels a frame whose smoothness
/// the camera guarantees (#1821).
/// </summary>
internal static class CameraJumpScenario
{
    private const int Columns = 64;
    private const int Rows = 40;

    // Each target is set this many frames after the one before, long enough for the slowest walk.
    private const int FramesPerJump = 150;

    private const int MaximumWarmUpFrames = 600;

    // The world is written in source, which every target keeps whole; no row repeats a column's tile.
    private const string Source = """
                                  import RetroSharp.Portable2D;

                                  void Main()
                                  {
                                      Video.Init();
                                  WORLD
                                      Scene.Map(COLUMNS, 0, ROWS);
                                      Camera.Init(COLUMNS, 0, ROWS);
                                      i16 x = 0;
                                      i16 y = 0;
                                      u16 frames = 0;
                                      while (true)
                                      {
                                          Video.WaitVBlank();
                                          Camera.Apply();
                                          if (frames == JUMP1) { x = RIGHT; }
                                          if (frames == JUMP2) { y = BOTTOM; }
                                          if (frames == JUMP3) { x = -8; }
                                          if (frames == JUMP4) { y = -8; }
                                          frames += 1;
                                          Camera.SetPosition(x, y);
                                      }
                                  }
                                  """;

    /// <summary>The program for a screen of <paramref name="screen"/> pixels, and the positions it sets in order.</summary>
    public static (string Source, IReadOnlyList<(int X, int Y)> Targets) Program((int Width, int Height) screen)
    {
        var right = (Columns * 8) - screen.Width;
        var bottom = (Rows * 8) - screen.Height;
        var world = string.Concat(Enumerable.Range(0, Columns).Select(column =>
            $"Scene.Column({column}, {string.Join(", ", Enumerable.Range(0, Rows).Select(row => 1 + ((column + row) % 5)))});\n"));
        var source = Source
            .Replace("WORLD", world, StringComparison.Ordinal)
            .Replace("COLUMNS", Columns.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("ROWS", Rows.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("RIGHT", right.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("BOTTOM", bottom.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("JUMP1", FramesPerJump.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("JUMP2", (2 * FramesPerJump).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("JUMP3", (3 * FramesPerJump).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("JUMP4", (4 * FramesPerJump).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return (source, [(right, 0), (right, bottom), (-8, bottom), (-8, -8)]);
    }

    /// <summary>
    /// Runs the program from its first displayed frame through its jumps, each walked at most <paramref name="step"/>
    /// pixels a frame on each axis. <paramref name="targets"/> are the positions the camera walks to, those of
    /// <see cref="Program"/> kept where the target keeps them.
    /// </summary>
    public static void Run(CameraSpriteMachine machine, string target, IReadOnlyList<(int X, int Y)> targets, (int X, int Y) step)
    {
        // The run starts once the game has turned the screen on over its world, after the boot's picture.
        var frame = 0;
        var dark = false;
        for (; !(dark && machine.DisplayOn && machine.ShownCamera($"{target} frame {frame}") == (0, 0)); frame++)
        {
            Assert.True(frame < MaximumWarmUpFrames, $"{target}: the game never showed its scene at the top-left corner.");
            dark |= !machine.DisplayOn;
            machine.Frame($"{target} warm-up frame {frame}");
        }

        var shown = (X: 0, Y: 0);
        foreach (var jump in targets)
        {
            var from = shown;
            var lastFrame = frame + FramesPerJump + 60;
            for (; shown != jump; frame++)
            {
                Assert.True(frame < lastFrame, $"{target}: the camera did not reach {jump.X},{jump.Y} from {from.X},{from.Y} (it shows {shown.X},{shown.Y}).");
                var context = $"{target} frame {frame} toward {jump.X},{jump.Y}";
                machine.Frame(context);
                Assert.True(machine.DisplayOn, $"{context}: the screen went dark while the camera walked.");
                var camera = Signed(machine.ShownCamera(context));
                var moved = (X: Math.Abs(camera.X - shown.X), Y: Math.Abs(camera.Y - shown.Y));
                Assert.True(
                    moved.X <= step.X && moved.Y <= step.Y,
                    $"{context}: the picture moved from {shown.X},{shown.Y} to {camera.X},{camera.Y}, more than the step of {step.X},{step.Y}.");
                Assert.True(
                    Between(from.X, camera.X, jump.X) && Between(from.Y, camera.Y, jump.Y),
                    $"{context}: the picture shows {camera.X},{camera.Y}, outside the walk from {from.X},{from.Y}.");
                shown = camera;
            }
        }

        for (var rest = 0; rest < 30; rest++, frame++)
        {
            var context = $"{target} frame {frame} at rest";
            machine.Frame(context);
            Assert.True(Signed(machine.ShownCamera(context)) == shown, $"{context}: the picture left {shown.X},{shown.Y}.");
        }
    }

    private static (int X, int Y) Signed((int X, int Y) camera) => ((short)camera.X, (short)camera.Y);

    private static bool Between(int from, int value, int to) => Math.Min(from, to) <= value && value <= Math.Max(from, to);
}

/// <summary>
/// A sprite not drawn since the last publication is not seen, on every target (#1684): the game draws its marker
/// on five frames out of eight, one pixel further right on each frame, while the camera pans 8 pixels a frame, so
/// a target that skips a publication at a frame boundary whose vertical blank a camera commit already spent does
/// so here. A skipped draw must leave the screen, and a pose the screen showed must never show again.
/// </summary>
internal static class SpriteHideScenario
{
    private const string Source = """
                                  import RetroSharp.Portable2D;

                                  SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
                                  BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                                  SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                                  SceneAsset Room = Scene.Load("../shared/managed-world/room.tmx");

                                  struct BlinkGame : IGame
                                  {
                                      i16 moved;
                                      u8 back;
                                      u8 tick;

                                      void Start()
                                      {
                                          Camera.Init(64, 0, 18);
                                          Camera.SetPosition(128, 0);
                                      }

                                      void Update()
                                      {
                                          if (back == 0) { moved += 8; if (moved >= 128) { back = 1; } }
                                          else { moved -= 8; if (moved <= 0) { back = 0; } }
                                          Camera.SetPosition(128 + moved, 0);
                                          if (tick < LastTick) { tick += 1; }
                                      }

                                      void Draw()
                                      {
                                          if ((tick & 7) < 5) { Sprite.Draw(Hero, FirstX + tick, MarkerY, 0); }
                                      }
                                  }

                                  void Main()
                                  {
                                      BlinkGame game;
                                      Game.Run(ref game);
                                  }
                                  """;

    private const int FirstX = 8;
    private const int MarkerY = 64;
    private const int LastTick = 136;
    private const int ObservedFrames = 180;
    private const int MaximumFrames = 2_000;

    /// <summary>The program, compiled by each target.</summary>
    public static string Program => Source
        .Replace("LastTick", LastTick.ToString(), StringComparison.Ordinal)
        .Replace("FirstX", FirstX.ToString(), StringComparison.Ordinal)
        .Replace("MarkerY", MarkerY.ToString(), StringComparison.Ordinal);

    /// <summary>
    /// Runs the game from its first drawn marker and checks every displayed frame: the marker, when it shows, is a
    /// whole pose the game drew; a pose that left the screen, for nothing or for a newer one, never shows again;
    /// and every run of three skipped draws between the first and the last pose shown leaves the screen empty on
    /// some frame. <paramref name="afterFrame"/> runs after each observed frame.
    /// </summary>
    public static void Run(CameraSpriteMachine machine, string target, Action? afterFrame = null)
    {
        var frame = 0;
        for (; machine.Marker is null || !machine.DisplayOn; frame++)
        {
            Assert.True(frame < MaximumFrames, $"{target}: the game never drew its marker.");
            machine.Frame($"{target} frame {frame}");
        }

        var first = machine.Marker!.Value.X;
        var last = first;
        var hiddenSinceLast = false;
        var hiddenRuns = 0;
        for (var observed = 0; observed < ObservedFrames; observed++, frame++)
        {
            var context = $"{target} frame {frame}";
            machine.Frame(context);
            afterFrame?.Invoke();
            Assert.True(machine.DisplayOn, $"{context}: the display went off.");
            if (machine.Marker is not { } marker)
            {
                hiddenRuns += hiddenSinceLast ? 0 : 1;
                hiddenSinceLast = true;
                continue;
            }

            var tick = marker.X - FirstX;
            Assert.True(
                marker.Y == MarkerY && tick is >= 0 and <= LastTick && (tick & 7) < 5,
                $"{context}: the screen shows a sprite at {marker.X},{marker.Y}, which is no pose the game drew.");
            Assert.True(
                hiddenSinceLast ? marker.X > last : marker.X >= last,
                $"{context}: the screen shows the pose at x {marker.X} again after {(hiddenSinceLast ? "it left the screen" : "the pose at x " + last)}.");
            last = marker.X;
            hiddenSinceLast = false;
        }

        // The runs of skipped draws, ticks 8k+5 to 8k+7, wholly between the first pose shown and the last.
        var skippedRuns = Enumerable.Range(0, (LastTick / 8) + 1)
            .Count(k => FirstX + (8 * k) + 5 > first && FirstX + (8 * k) + 7 < last);
        Assert.True(skippedRuns >= 8, $"{target}: the poses shown went from x {first} to {last}, so the test watches only {skippedRuns} runs of skipped draws.");
        Assert.True(
            hiddenRuns >= skippedRuns,
            $"{target}: the screen was empty on {hiddenRuns} runs of frames, but the game skipped its draw on {skippedRuns} runs of three frames between the poses it showed.");
    }
}
