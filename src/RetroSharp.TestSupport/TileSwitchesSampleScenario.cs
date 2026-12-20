namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// What a player of samples/tile-switches sees on every target (#1502): the runner walks right along the ground
/// and the gate stops it. It walks back to the switch near the start, which turns into a pressed switch at once,
/// while the gate, off the screen, turns into sky. It walks right again through where the gate stood, which the
/// camera streams in as sky, to the end of the level, far enough for the switch's column to leave the background,
/// and back: the switch stays pressed. A starts the level again: the switch is off and the gate stops the runner
/// again. Every frame is checked for resets and unsafe video writes.
/// </summary>
internal static class TileSwitchesSampleScenario
{
    public const string SampleDirectory = "samples/tile-switches";
    public const string SourcePath = "gate.rcs";

    private const string X = "game.runner.x";

    // The level's switch, gate and runner, in authored 16x16 cells and world pixels.
    private const int SwitchColumn = 2;
    private const int GateColumn = 20;
    private const int GroundRow = 7;
    private const int StartX = 96;
    private const int FirstX = 16;
    private const int LastX = 464;
    private const int BlockedX = GateColumn * 16 - 16;

    private const int ActivationFrames = 600;

    /// <summary>The sample as it is: a 512-pixel level that A activates again.</summary>
    public static void Run(TileChangeMachine machine) => Run(machine, LastX, reactivates: true);

    /// <summary>
    /// The sample's walk over a level whose runner walks right to <paramref name="lastX"/>, and its activation again
    /// when <paramref name="reactivates"/>.
    /// </summary>
    public static void Run(TileChangeMachine machine, int lastX, bool reactivates)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        Assert.Equal(StartX, machine.Word(X));
        var sky = Cell(machine, 0, 0);
        var off = Cell(machine, SwitchColumn, GroundRow);
        Assert.True(off.Any(tile => !sky.Contains(tile)), $"The switch's tiles {string.Join(", ", off)} are not told from the sky's {string.Join(", ", sky)}; the scenario cannot see it change.");

        // Right, up to the gate, which stops the runner.
        Walk(machine, "right", x => x >= BlockedX, Step);
        machine.Held.Add("right");
        for (var i = 0; i < 20; i++)
        {
            Step("pushing against the gate");
        }

        machine.Held.Remove("right");
        Assert.Equal(BlockedX, machine.Word(X));
        var gate = Cell(machine, GateColumn, GroundRow);
        Assert.True(gate.All(tile => !sky.Contains(tile)), $"The gate shows tiles {string.Join(", ", gate)}, which are not told from the sky's {string.Join(", ", sky)}, while it stops the runner.");

        // Back to the switch: it turns into a pressed switch at once, and the gate, off the screen, opens.
        Walk(machine, "left", x => x <= SwitchColumn * 16 + 8, Step);
        for (var i = 0; i < 3; i++)
        {
            Step("standing on the switch");
        }

        var pressed = Cell(machine, SwitchColumn, GroundRow);
        Assert.True(!pressed.SequenceEqual(off) && pressed.Any(tile => !sky.Contains(tile)), $"The switch shows tiles {string.Join(", ", pressed)} once the runner touched it, not a pressed switch: the off switch's are {string.Join(", ", off)} and the sky's {string.Join(", ", sky)}.");

        // Right again, through where the gate stood: the camera streams its column in as sky.
        Walk(machine, "right", x => x >= BlockedX + 32, Step);
        AssertCell(machine, GateColumn, GroundRow, sky, "once the camera streamed the opened gate in as sky");
        // A level wider than the background streams the switch's column out on the way, and back in on the way back.
        // A camera that counts round the active world may stream it in again past the level's end, off the screen.
        var streamedOut = false;
        Walk(machine, "right", x => x >= lastX, what =>
        {
            Step(what);
            streamedOut |= !Cell(machine, SwitchColumn, GroundRow).SequenceEqual(pressed);
        });
        for (var i = 0; i < 10; i++)
        {
            Step("at the end of the level");
        }

        if ((lastX + 32) / 8 - SwitchColumn * 2 > machine.RingColumns)
        {
            Assert.True(streamedOut,
                "On the way to the end of the level the background kept the pressed switch where the switch's column was, so the walk back does not stream it in again.");
        }

        // And back to the start: the switch stays pressed.
        Walk(machine, "left", x => x <= FirstX, Step);
        for (var i = 0; i < 10; i++)
        {
            Step("back at the start");
        }

        AssertCell(machine, SwitchColumn, GroundRow, pressed, "after the camera scrolled away and back");
        if (!reactivates)
        {
            return;
        }

        // A activates the level again: the switch is off and the gate stands.
        machine.Held.Add(machine.ButtonA);
        for (var i = 0; i < 4; i++)
        {
            Step("pressing A");
        }

        machine.Held.Remove(machine.ButtonA);
        for (var i = 0; i < ActivationFrames && !Cell(machine, SwitchColumn, GroundRow).SequenceEqual(off); i++)
        {
            Step("activating the level");
        }

        for (var i = 0; i < 10; i++)
        {
            Step("the level again");
        }

        Assert.Equal(StartX, machine.Word(X));
        AssertCell(machine, SwitchColumn, GroundRow, off, "after the level was activated again");
        Walk(machine, "right", x => x >= BlockedX, Step);
        machine.Held.Add("right");
        for (var i = 0; i < 20; i++)
        {
            Step("pushing against the gate again");
        }

        machine.Held.Remove("right");
        Assert.Equal(BlockedX, machine.Word(X));
        AssertCell(machine, GateColumn, GroundRow, gate, "after the level was activated again");
    }

    /// <summary>
    /// The sample with its level <paramref name="width"/> tiles of 16 pixels wide, its runner walking to its end,
    /// without the activation A asks for when <paramref name="reactivates"/> is false, so the program declares no
    /// activation, and its ground tile animated when <paramref name="animatedGround"/> and its sky, which the gate opens
    /// into, when <paramref name="animatedSky"/>, in a directory of its own. It returns the source, the directory and the
    /// runner's last x.
    /// </summary>
    public static (string Source, string Directory, int LastX) Variant(string repository, int width, bool reactivates, bool animatedGround, bool animatedSky = false)
    {
        var sample = Path.Combine(repository, SampleDirectory);
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-switches-variant", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var lastX = width * 16 - 48;
        var source = File.ReadAllText(Path.Combine(sample, SourcePath))
            .Replace($"const i16 LastX = {LastX};", $"const i16 LastX = {lastX};", StringComparison.Ordinal)
            .Replace("../shared/", Path.Combine(repository, "samples", "shared") + "/", StringComparison.Ordinal);
        if (!reactivates)
        {
            var start = source.IndexOf("        // A starts the level again", StringComparison.Ordinal);
            var end = source.IndexOf("    void Draw()", StringComparison.Ordinal);
            source = string.Concat(source.AsSpan(0, start), "    }\n\n", source.AsSpan(end));
        }

        var tilesetsDir = Path.Combine(directory, "assets", "tilesets");
        var mapsDir = Path.Combine(directory, "assets", "maps");
        Directory.CreateDirectory(tilesetsDir);
        Directory.CreateDirectory(mapsDir);
        var tileset = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "tilesets", "switches.tsj")))!;
        tileset["image"] = Path.Combine(repository, "samples", "shared", "tile-switches", "tiles.png");
        if (animatedGround)
        {
            tileset["tiles"]![1]!["animation"] = new JsonArray(
                new JsonObject { ["tileid"] = 1, ["duration"] = 250 },
                new JsonObject { ["tileid"] = 0, ["duration"] = 250 });
        }

        if (animatedSky)
        {
            tileset["tiles"]![0]!["animation"] = new JsonArray(
                new JsonObject { ["tileid"] = 0, ["duration"] = 250 },
                new JsonObject { ["tileid"] = 2, ["duration"] = 250 });
        }

        File.WriteAllText(Path.Combine(tilesetsDir, "switches.tsj"), tileset.ToJsonString());
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "level.tmj")))!;
        var oldWidth = (int)map["width"]!;
        var height = (int)map["height"]!;
        var data = map["layers"]![0]!["data"]!.AsArray().Select(gid => (int)gid!).ToArray();
        var wide = new JsonArray();
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                wide.Add(column < oldWidth ? data[row * oldWidth + column] : data[row * oldWidth]);
            }
        }

        map["width"] = width;
        map["layers"]![0]!["width"] = width;
        map["layers"]![0]!["data"] = wide;
        File.WriteAllText(Path.Combine(mapsDir, "level.tmj"), map.ToJsonString());
        return (source, directory, lastX);
    }

    private static void Walk(TileChangeMachine machine, string button, Func<int, bool> until, Action<string> step)
    {
        machine.Held.Add(button);
        for (var i = 0; i < 600 && !until(machine.Word(X)); i++)
        {
            step($"walking {button}");
        }

        machine.Held.Remove(button);
        Assert.True(until(machine.Word(X)), $"Walking {button} did not get the runner there: it is at x {machine.Word(X)}.");
    }

    // The four 8x8 cells of the 16x16 tile at an authored column and row.
    private static int[] Cell(TileChangeMachine machine, int column, int row) =>
        [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
         machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];

    private static void AssertCell(TileChangeMachine machine, int column, int row, int[] expected, string when)
    {
        var shown = Cell(machine, column, row);
        Assert.True(shown.SequenceEqual(expected), $"The cell at column {column}, row {row} shows tiles {string.Join(", ", shown)} {when}, not {string.Join(", ", expected)}.");
    }
}
