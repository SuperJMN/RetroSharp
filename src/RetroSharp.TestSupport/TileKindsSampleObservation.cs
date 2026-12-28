namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// What a player sees of samples/tile-kinds, frame by frame on any target: the runner walks right 2 px a
/// frame, 1 px while its feet touch the mud patch the map's kinds.tsj names <c>Mud</c>, and 3 px while its
/// box touches the gust named <c>Wind</c>, and starts again at the level's start; its methods run for the kinds
/// Scene.TouchTiles walks. The game counts the frames each method slowed or pushed it, and Scene.TileKindAt
/// tells it whether the ground under its middle is mud. The target reads the sample's variables through
/// the delegates.
/// </summary>
internal sealed class TileKindsSampleObservation(Func<int> runnerX, Func<int> mudFrames, Func<int> windFrames, Func<bool> onMud, Func<string, int>? trace)
{
    /// <summary>The frames before the observation starts, while the game starts, and the frames observed: two laps.</summary>
    public const int StartFrames = 60;
    public const int Frames = 600;

    // kinds.rcs: the runner's 16 px box reaches one pixel below its feet; it walks from FirstX to LastX.
    private const int FirstX = 8;
    private const int LastX = 480;
    private const int Box = 16;
    private const int Walk = 2;

    // level.tmj: the mud is the ground row under the feet, columns 20..27; the wind fills the rows of the
    // box above it, columns 40..43.
    private const int MudLeft = 20 * 8;
    private const int MudEnd = 28 * 8;
    private const int WindLeft = 40 * 8;
    private const int WindEnd = 44 * 8;

    public static void CheckTileContactLoop(ITargetUnderTest target)
    {
        var run = target.RunToDone("""
            struct G { u8 n; bool More() { n++; return n < 3; } }
            bool Id(bool x) => x;
            bool Allowed(bool more, u8 visits) => more && visits < 2;
            void Main() {
                G g;
                g.n = 0;
                u8 passes = 0;
                do { passes++; } while (Id(g.More()));

                G policy;
                policy.n = 0;
                u8 visits = 0;
                do {
                    visits++;
                    if (visits == 1) { continue; }
                    break;
                } while (Allowed(policy.More(), visits));
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("g.n=3 passes=3 policy.n=1 visits=2");
    }

    public static string Source(string path, bool primed)
    {
        var source = File.ReadAllText(path);
        if (!primed)
        {
            return source;
        }

        // Publish the count after the walk so a frame boundary sees the completed contacts.
        // At most three columns by two rows, each cell packed as its low two row bits and column.
        const string loop = "while (touch.Next())";
        const string end = "if (runner.speed < Track.Walk)";
        Assert.Contains(loop, source);
        Assert.Contains(end, source);
        return source.Replace("bool onMud;", "bool onMud; u8 contacts; u8 cells[6];", StringComparison.Ordinal)
            .Replace(loop, "u8 count = 0; if (touch.Next()) { do", StringComparison.Ordinal)
            .Replace("if (touch.kind == TileKind.Mud)", """
                cells[count] = (u8)(touch.contact.row * 64 + touch.contact.column);
                count++;
                if (touch.kind == TileKind.Mud)
                """, StringComparison.Ordinal)
            .Replace(end, "while (KeepGoing(touch.Next())); } contacts = count; " + end, StringComparison.Ordinal)
            + "\nbool KeepGoing(bool b) => b;";
    }

    private int previous;
    private int mud;
    private int wind;

    public void Start() => previous = runnerX();

    /// <summary>Checks the frame that just ran: the runner moved at the pace of the kinds its box touched.</summary>
    public void Observe(int frame)
    {
        var speed = Overlaps(previous, MudLeft, MudEnd) ? Walk / 2 : Overlaps(previous, WindLeft, WindEnd) ? Walk + 1 : Walk;
        mud += speed < Walk ? 1 : 0;
        wind += speed > Walk ? 1 : 0;
        var expected = previous + speed >= LastX ? FirstX : previous + speed;
        var x = runnerX();
        Assert.True(x == expected, $"On frame {frame} the runner went from {previous} to {x}, not to {expected}: {Pace(speed)}.");
        var underMiddle = x + Box / 2;
        Assert.True(onMud() == underMiddle is >= MudLeft and < MudEnd,
            $"On frame {frame} Scene.TileKindAt said the ground under x {underMiddle} is{(onMud() ? "" : " not")} mud.");
        if (trace is not null)
        {
            // The 64-column map has wind on rows 24 and 25 and mud on row 26.
            var columns = Enumerable.Range(previous / 8, (previous + Box - 1) / 8 - previous / 8 + 1);
            var windColumns = columns.Where(column => column is >= 40 and < 44);
            var cells = windColumns.Concat(windColumns.Select(column => 64 + column))
                .Concat(columns.Where(column => column is >= 20 and < 28).Select(column => 128 + column));
            var actual = Enumerable.Range(0, trace("game.contacts")).Select(i => trace($"game.cells[{i}]")).ToArray();
            Assert.Equal(cells, actual);
        }

        previous = x;
    }

    /// <summary>Both handlers ran on as many frames as the runner touched their kinds.</summary>
    public void Finish()
    {
        Assert.True(mud > 0 && wind > 0, "The runner never reached the mud or the wind, so the run does not exercise the handlers.");
        Assert.Equal(mud % 256, mudFrames());
        Assert.Equal(wind % 256, windFrames());
    }

    private static bool Overlaps(int x, int left, int end) => x + Box > left && x < end;

    private static string Pace(int speed) => speed switch
    {
        Walk / 2 => "its feet were in the mud, whose handler halves its pace",
        Walk + 1 => "its box was in the wind, whose handler pushes it on",
        _ => "it touched no handled kind",
    };
}
