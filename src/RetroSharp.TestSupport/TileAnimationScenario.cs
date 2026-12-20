namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A target running <see cref="TileAnimationScenario.Program"/> as the scenario reads it: one more displayed frame,
/// the program's count of frame waits, and the color the background shows at a screen pixel after that frame, in
/// any encoding the target likes.
/// </summary>
internal sealed record TileAnimationScreen(Action RunFrame, Func<int> Waits, Func<int, int, uint> Pixel);

/// <summary>
/// Animated background tiles keep time alike on every target (#1652): an animation shows each frame for its duration,
/// counted in frame waits, then the next, and back to the first after the last; two animations with different
/// durations keep their own time; switching the animations off holds each on its frame with the ticks it had left,
/// switching them on again resumes them from there, and switching them on while they run changes nothing. The world
/// has two animated cells and no camera; each frame of theirs is a tile whose top rows are lit, one more row per tile,
/// so the screen tells which frame a cell shows. The Game Boy, NES, Master System and Game Gear projects run it
/// through their screens; each checks its own video safety.
/// </summary>
internal static class TileAnimationScenario
{
    /// <summary>The frame wait after which the program switches the animations off.</summary>
    public const int OffAfter = 30;

    /// <summary>The frame wait after which the program switches them on again.</summary>
    public const int OnAfter = 47;

    // A frame of an animation: the tile it shows and how long, in milliseconds and the 60 Hz ticks they make.
    private sealed record Frame(int Tile, int Milliseconds, int Ticks);

    // Each animation's root tile, its cell on the screen and its frames.
    private static readonly (int Column, int Row, Frame[] Frames)[] Animations =
    [
        (1, 1, [new(0, 50, 3), new(1, 83, 5)]),
        (3, 1, [new(2, 67, 4), new(3, 33, 2), new(4, 100, 6)]),
    ];

    private const int Tiles = 5;
    private const int Waits = 110;

    /// <summary>
    /// Counts its frame waits, switches the animations off after <see cref="OffAfter"/> of them and on again after
    /// <see cref="OnAfter"/>, and on once more after 15 while they run.
    /// </summary>
    public static string Program { get; } = $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("animated.tmj");
            u8 waits = 0;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 15) { BackgroundAnimation.SetEnabled(true); }
                if (waits == {{OffAfter}}) { BackgroundAnimation.SetEnabled(false); }
                if (waits == {{OnAfter}}) { BackgroundAnimation.SetEnabled(true); }
            }
        }
        """;

    /// <summary>Writes the scenario's world, <c>animated.tmj</c>, its tile set and its art into a new directory.</summary>
    public static string WriteWorld()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-animation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestPng.Write(
            Path.Combine(directory, "animated.png"),
            Tiles * 8,
            8,
            (x, y) => y <= x / 8 ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255));
        var tiles = string.Join(
            ",\n",
            Animations.Select(animation =>
                $$"""
                    { "id": {{animation.Frames[0].Tile}}, "animation": [{{string.Join(", ", animation.Frames.Select(frame => $$"""{ "tileid": {{frame.Tile}}, "duration": {{frame.Milliseconds}} }"""))}}] }
                """));
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            $$"""
            {
              "type": "tileset",
              "name": "animated",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": {{Tiles}},
              "columns": {{Tiles}},
              "image": "animated.png",
              "imagewidth": {{Tiles * 8}},
              "imageheight": 8,
              "tiles": [
            {{tiles}}
              ]
            }
            """);
        // As wide and as tall as every target's screen, so that the screen shows its cells at their own columns and rows,
        // a narrower or shorter scene showing centred (#3524, #3604, #3635).
        const int width = 32;
        const int height = 30;
        var cells = new int[width * height];
        foreach (var animation in Animations)
        {
            cells[animation.Row * width + animation.Column] = animation.Frames[0].Tile + 1;
        }

        File.WriteAllText(
            Path.Combine(directory, "animated.tmj"),
            $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": {{width}},
              "height": {{height}},
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "animated.tsj" }
              ],
              "layers": [
                { "type": "tilelayer", "name": "background", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(",", cells)}}] },
                { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(",", new int[width * height])}}] }
              ]
            }
            """);
        return directory;
    }

    /// <summary>
    /// Writes a synthetic <c>animated.tmj</c> map with <paramref name="roots"/> animated tiles of
    /// <paramref name="frameCount"/> frames into a new temporary directory and returns the map path.
    /// </summary>
    public static string WriteAnimatedMap(int frameCount, int lastFrameDurationMs = 16, int roots = 1, int tileSize = 8)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-animation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        byte[] tileColors = [.. Enumerable.Range(0, roots).SelectMany(_ => new byte[] { 1, 2 })];
        (byte R, byte G, byte B, byte A)[] palette = [(0xFF, 0xFF, 0xFF, 0xFF), (0xB8, 0xB8, 0xB8, 0xFF), (0x68, 0x68, 0x68, 0xFF), (0x00, 0x00, 0x00, 0xFF)];
        TestPng.Write(Path.Combine(directory, "animated.png"), tileSize * tileColors.Length, tileSize, (x, _) => palette[tileColors[x / tileSize]]);
        var animatedTiles = string.Join(
            ",\n",
            Enumerable.Range(0, roots).Select(root =>
            {
                var frames = string.Join(
                    ",\n",
                    Enumerable.Range(0, frameCount)
                        .Select(frameIndex => frameIndex + 1 == frameCount
                            ? $"{{ \"tileid\": {(root * 2) + 1}, \"duration\": {lastFrameDurationMs} }}"
                            : $"{{ \"tileid\": {root * 2}, \"duration\": 16 }}"));
                return $$"""
                         { "id": {{root * 2}}, "animation": [ {{frames}} ] }
                         """;
            }));
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            $$"""
              {
                "type": "tileset",
                "name": "animated",
                "tilewidth": {{tileSize}},
                "tileheight": {{tileSize}},
                "tilecount": {{roots * 2}},
                "columns": {{roots * 2}},
                "image": "animated.png",
                "imagewidth": {{roots * 2 * tileSize}},
                "imageheight": {{tileSize}},
                "tiles": [
                  {{animatedTiles}}
                ]
              }
              """);
        var background = string.Join(", ", Enumerable.Range(0, roots).Select(root => (root * 2) + 1));
        var world = string.Join(", ", Enumerable.Repeat(0, roots));
        var mapPath = Path.Combine(directory, "animated.tmj");
        File.WriteAllText(
            mapPath,
            $$"""
              {
                "type": "map",
                "orientation": "orthogonal",
                "infinite": false,
                "width": {{roots}},
                "height": 1,
                "tilewidth": {{tileSize}},
                "tileheight": {{tileSize}},
                "properties": [
                  { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                ],
                "tilesets": [
                  { "firstgid": 1, "source": "animated.tsj" }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "background", "width": {{roots}}, "height": 1, "data": [{{background}}] },
                  { "type": "tilelayer", "name": "scene", "width": {{roots}}, "height": 1, "data": [{{world}}] }
                ]
              }
              """);
        return mapPath;
    }

    /// <summary>
    /// Runs the program for <see cref="Waits"/> frame waits and checks, after every displayed frame, that each cell
    /// shows the frame its animation is on after the ticks the waits so far gave it. A target may show a frame some
    /// waits after its timer reaches it, the same number for every change of both cells.
    /// </summary>
    public static void Run(TileAnimationScreen screen)
    {
        var samples = new List<(int Waits, int[] Shown)>();
        for (var frame = 0; frame < 2 * Waits && screen.Waits() < Waits; frame++)
        {
            screen.RunFrame();
            if (screen.Waits() == 0)
            {
                continue; // the program is still starting
            }

            samples.Add((screen.Waits(), [.. Animations.Select(animation => ShownFrame(screen, animation))]));
        }

        Assert.True(screen.Waits() >= Waits, $"The program made {screen.Waits()} frame waits in {samples.Count} frames.");
        var lags = Enumerable.Range(0, 4).Where(lag => samples.All(sample => Matches(sample, lag))).ToArray();
        Assert.True(
            lags.Length != 0,
            "No delay of 0 to 3 frame waits explains the frames the cells showed:\n"
            + string.Join("\n", samples.Select(sample =>
                $"after wait {sample.Waits}: shows {string.Join(" ", sample.Shown)}, timers {string.Join(" ", Expected(sample.Waits))}")));
    }

    private static bool Matches((int Waits, int[] Shown) sample, int lag) =>
        Expected(sample.Waits - lag).SequenceEqual(sample.Shown);

    // The frame each animation is on after `waits` frame waits: each wait ticks it, except the ones while it is off.
    private static IEnumerable<int> Expected(int waits)
    {
        var ticks = Enumerable.Range(1, Math.Max(0, waits)).Count(wait => wait is <= OffAfter or > OnAfter);
        return Animations.Select(animation =>
        {
            var cycle = animation.Frames.Sum(frame => frame.Ticks);
            var position = ticks % cycle;
            var index = 0;
            while (position >= animation.Frames[index].Ticks)
            {
                position -= animation.Frames[index].Ticks;
                index++;
            }

            return index;
        });
    }

    // The frame of the animation whose tile the cell shows: tile n lights its top n + 1 rows, and the others are dark.
    private static int ShownFrame(TileAnimationScreen screen, (int Column, int Row, Frame[] Frames) animation)
    {
        var x = animation.Column * 8;
        var y = animation.Row * 8;
        var lit = screen.Pixel(x, y);
        var dark = screen.Pixel(x, y + 7);
        var rows = string.Concat(Enumerable.Range(0, 8).Select(row =>
            Enumerable.Range(0, 8).Select(column => screen.Pixel(x + column, y + row)).Distinct().ToArray() switch
            {
                [var color] when color == lit => '1',
                [var color] when color == dark => '0',
                _ => '?',
            }));
        var index = Array.FindIndex(animation.Frames, frame => rows == new string('1', frame.Tile + 1).PadRight(8, '0'));
        Assert.True(
            index >= 0,
            $"The cell at column {animation.Column}, row {animation.Row} shows none of its animation's frames: its rows read {rows}.");
        return index;
    }
}
