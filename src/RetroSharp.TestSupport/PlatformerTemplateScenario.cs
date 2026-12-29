namespace RetroSharp.TestSupport;

using System.Text.Json;
using RetroSharp.Core.Imaging;
using Xunit;

/// <summary>
/// An 8x8 cell of a sprite a target shows, in screen pixels: its top-left pixel and its opaque
/// pixels, one value per row with the leftmost pixel in bit 7. A taller hardware sprite is cut into
/// cells, and a flipped one is read as it shows.
/// </summary>
internal sealed record ShownSpriteCell(int X, int Y, int[] Rows);

/// <summary>
/// The <c>platformer</c> template (templates/RetroSharp.Templates/content/platformer) played on any
/// target: the player walks right, lands on the first walker, walks on to the right end of the level
/// and back to the start. What a player sees:
/// <list type="bullet">
/// <item>Two walkers patrol: each one that lies on the screen shows there in its walk poses, and every
/// walker sprite on the screen is a walker; each moves 1 px every other frame while it walks.</item>
/// <item>Landing on a walker's top bounces the player and plays a sound effect; the walker stops and
/// shows its defeated pose for about 30 frames, then leaves the screen.</item>
/// <item>The defeated walker does not come back once the camera has left its place and returned.</item>
/// </list>
/// <see cref="effectStarted"/> reports whether the frame that just ran started a sound effect. The
/// target reads the game's variables, that signal and the camera its scroll registers show through
/// the delegates, holds the buttons <see cref="Pad"/> asks for, runs a frame and passes the sprites
/// it shows to <see cref="Observe"/>. The picture may show the walkers of up to two frames before
/// the variables, under the camera its scroll registers show, so a sprite counts when it matches one
/// of the last three states there.
/// </summary>
internal sealed class PlatformerTemplateScenario(
    Func<string, int> word,
    Func<string, int> @byte,
    Func<bool> effectStarted,
    Func<(int X, int Y)> shownCamera,
    int screenWidth,
    int screenHeight)
{
    /// <summary>The frames a run may take before it must have come back to the start.</summary>
    public const int MaximumFrames = 1_600;

    // The walkers of assets/maps/level.tmx: the first is the one the player lands on.
    private const int StompedSpawnX = 176;
    private const int OtherSpawnX = 352;
    private const int SpawnY = 256;
    private const int LevelWidth = 512;
    private const int WalkerSize = 16;
    private const int PlayerWidth = 18;
    // Walker art: frames 0 and 1 walk, and frame 1 is also the defeated pose.
    private const int DefeatedPose = 1;
    private const int PoseTicks = 16;
    // Walker.Step runs on every other frame and the defeated pose holds for 15 of them.
    private const int DefeatedFrames = 30;
    private const int DefeatedTolerance = 3;
    // A held A raises the jump; this many frames lands about 24 frames later, falling onto a 16 px walker.
    private const int JumpHoldFrames = 4;
    private const int LandingFrames = 24;
    private const int StartX = 80;

    private readonly bool[][,] walkerPoses = LoadPoses();
    private readonly List<State> history = [];
    private readonly int[] spawns = new int[2];
    private readonly Dictionary<int, int> walkFrames = new() { [StompedSpawnX] = 0, [OtherSpawnX] = 0 };
    private readonly Dictionary<int, int> movedFrames = new() { [StompedSpawnX] = 0, [OtherSpawnX] = 0 };
    private readonly Dictionary<int, int> framesShown = new() { [StompedSpawnX] = 0, [OtherSpawnX] = 0 };
    private readonly Dictionary<int, HashSet<int>> posesShown = new() { [StompedSpawnX] = [], [OtherSpawnX] = [] };
    private Phase phase = Phase.Approach;
    private int jumpFrames;
    private bool pressedA;
    private Stomp? stomp;
    private int defeatedShown;
    private int effectStarts;
    private bool windowLeftStompedSpawn;
    private bool windowReturnedToStompedSpawn;
    private int frame;

    private enum Phase
    {
        Approach,
        Right,
        Left,
        Done,
    }

    private sealed record Walker(bool Active, int X, int Y, int AnimationTick, bool Defeated);

    private sealed record State(int CameraX, int CameraY, int PlayerX, int VelocityY, bool Grounded, Walker[] Walkers, bool EffectStarted);

    private sealed record Stomp(int Frame, int Slot, int X, int Y, int Pose);

    public bool Finished => phase == Phase.Done;

    /// <summary>The template's sources as the CLI composes them: in the order of its project file.</summary>
    public static string ComposedSource(string directory)
    {
        using var project = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "game.retrosharp.json")));
        return string.Concat(project.RootElement.GetProperty("sources").EnumerateArray()
            .Select(source => File.ReadAllText(Path.Combine(directory, source.GetString()!)))
            .Select(text => text.EndsWith('\n') ? text : text + Environment.NewLine));
    }

    /// <summary>The directory in the checkout of the platformer template, or of the template named.</summary>
    public static string TemplateDirectory(string template = "platformer") =>
        TestRepository.Directory("templates/RetroSharp.Templates/content/" + template);

    /// <summary>
    /// Detects an effect start from a cursor that is null while no effect plays and walks forward
    /// through the playing effect's bytes while it runs.
    /// </summary>
    public static Func<bool> CursorJumped(Func<int?> cursor)
    {
        int? previous = null;
        return () =>
        {
            var now = cursor();
            var started = now is { } current && (previous is not { } before || current < before || current - before > 32);
            previous = now;
            return started;
        };
    }

    /// <summary>
    /// From reset, the first frame that shows the picture already has the camera where the player's
    /// start puts it, never on its way there from the scene's corner, and a sprite shows in it. The
    /// target runs a frame, tells whether its display is on, and gives the camera it shows and whether
    /// any sprite shows.
    /// </summary>
    public static void AssertFirstPictureIsAtStart(Action runFrame, Func<bool> displayOn, Func<(int X, int Y)> shownCamera, Func<bool> spritesShown)
    {
        const int FramesToShow = 60;
        const int FramesToSettle = 300;
        var frames = 0;
        while (!displayOn())
        {
            Assert.True(++frames <= FramesToShow, $"The display was still off after {FramesToShow} frames.");
            runFrame();
        }

        var first = shownCamera();
        Assert.True(spritesShown(), "No sprite showed in the first frame the display was on.");
        for (var frame = 0; frame < FramesToSettle; frame++)
        {
            runFrame();
        }

        Assert.Equal(shownCamera(), first);
    }

    /// <summary>Records the state before the first observed frame.</summary>
    public void Start()
    {
        history.Add(Read());
        TrackSpawns(null, history[0]);
    }

    /// <summary>The buttons to hold on the next frame, by the lower-case names the test machines use.</summary>
    public ISet<string> Pad()
    {
        var now = history[^1];
        var buttons = new HashSet<string>(StringComparer.Ordinal);
        pressedA = false;
        switch (phase)
        {
            case Phase.Approach:
                Approach(now, buttons);
                break;
            case Phase.Right when now.PlayerX >= LevelWidth - PlayerWidth - 24 && now.CameraX >= LevelWidth - screenWidth:
                phase = Phase.Left;
                buttons.Add("left");
                break;
            case Phase.Right:
                buttons.Add("right");
                break;
            case Phase.Left when now.PlayerX <= StartX:
                phase = Phase.Done;
                break;
            case Phase.Left:
                buttons.Add("left");
                break;
        }

        return buttons;
    }

    /// <summary>Checks the frame that just ran against the previous ones, and the sprites it ended with.</summary>
    public void Observe(IReadOnlyList<ShownSpriteCell> shown)
    {
        frame++;
        var previous = history[^1];
        var now = Read();
        history.Add(now);
        TrackSpawns(previous, now);
        var recent = history.TakeLast(3).Reverse().ToArray();

        for (var slot = 0; slot < 2; slot++)
        {
            Walk(slot, previous.Walkers[slot], now.Walkers[slot]);
        }

        Bounce(previous, now);
        Window(now);

        // A sprite shows a state of the last three; the first frames the test observes show states from before it
        // started, as a scenario that starts at the first picture does.
        var walkersShown = WalkersShown(shown);
        if (recent.Length == 3)
        {
            foreach (var (left, top, pose) in walkersShown)
            {
                var match = recent
                    .SelectMany(state => Enumerable.Range(0, 2).Select(slot => (state, slot)))
                    .FirstOrDefault(entry => entry.state.Walkers[entry.slot].Active &&
                        entry.state.Walkers[entry.slot].X - now.CameraX == left &&
                        entry.state.Walkers[entry.slot].Y - now.CameraY == top);
                Assert.True(
                    match.state is not null,
                    $"Frame {frame}: a walker sprite (pose {pose}) shows at screen ({left}, {top}) where no walker is; walkers: {Describe(recent)}.");
            }
        }

        for (var slot = 0; slot < 2; slot++)
        {
            // A walker must show once it has been on the screen for the last three states, as the first
            // frames the test observes may follow its spawn by less (#2370).
            var positions = recent.Select(state => state.Walkers[slot]).ToArray();
            if (positions.Length < 3 || !positions.All(walker => walker.Active && Inside(walker.X - now.CameraX, walker.Y - now.CameraY)))
            {
                continue;
            }

            var poses = walkersShown
                .Where(sprite => positions.Any(walker => walker.X - now.CameraX == sprite.Left && walker.Y - now.CameraY == sprite.Top))
                .Select(sprite => sprite.Pose)
                .ToHashSet();
            Assert.True(
                poses.Count > 0,
                $"Frame {frame}: the walker of slot {slot} at scene ({now.Walkers[slot].X}, {now.Walkers[slot].Y}) lies on the {screenWidth}x{screenHeight} screen but shows no walker sprite there.");
            framesShown[spawns[slot]]++;
            if (!now.Walkers[slot].Defeated)
            {
                posesShown[spawns[slot]].UnionWith(poses);
            }
        }

        Defeated(now, walkersShown);
    }

    /// <summary>Checks that the run showed every behavior, so that the frame checks were not vacuous.</summary>
    public void AssertSeen()
    {
        Assert.True(stomp is not null, $"The player never bounced off a walker within {MaximumFrames} frames.");
        Assert.True(Finished, $"The player did not come back to the start within {MaximumFrames} frames (phase {phase}).");
        foreach (var spawn in new[] { StompedSpawnX, OtherSpawnX })
        {
            Assert.True(framesShown[spawn] >= 60, $"The walker placed at x {spawn} showed on the screen on only {framesShown[spawn]} frames.");
            Assert.True(
                posesShown[spawn].SetEquals([0, 1]),
                $"The walker placed at x {spawn} showed walk poses {string.Join(", ", posesShown[spawn])}: it does not animate.");
        }

        foreach (var spawn in new[] { StompedSpawnX, OtherSpawnX })
        {
            Assert.True(walkFrames[spawn] >= 100, $"The walker placed at x {spawn} walked on only {walkFrames[spawn]} frames.");
            var ratio = (double)movedFrames[spawn] / walkFrames[spawn];
            Assert.True(
                ratio is > 0.45 and < 0.55,
                $"The walker placed at x {spawn} moved on {movedFrames[spawn]} of its {walkFrames[spawn]} walking frames: a walker steps 1 px on every other frame.");
        }

        Assert.True(
            stomp.Pose != DefeatedPose,
            "The walker was stomped in its second walk pose, the one it also shows when defeated: the run no longer tells the two apart.");
        Assert.True(
            Math.Abs(defeatedShown - DefeatedFrames) <= DefeatedTolerance,
            $"The stomped walker showed its defeated pose on {defeatedShown} frames, not about {DefeatedFrames}.");
        Assert.True(effectStarts > 0, "No sound effect started when the player bounced off the walker.");
        Assert.True(
            windowLeftStompedSpawn && windowReturnedToStompedSpawn,
            $"The camera did not leave the stomped walker's place and come back to it (left: {windowLeftStompedSpawn}, back: {windowReturnedToStompedSpawn}): the run does not show that it stays defeated.");
    }

    // Walks right to the first walker, waits until a jump would land on its top while it shows its
    // first walk pose, and jumps.
    private void Approach(State now, HashSet<string> buttons)
    {
        if (jumpFrames > 0)
        {
            jumpFrames--;
            buttons.Add("right");
            buttons.Add("a");
            pressedA = true;
            return;
        }

        var slot = Array.FindIndex(now.Walkers, walker => walker.Active && !walker.Defeated && SpawnOf(walker.X) == StompedSpawnX);
        if (slot < 0 || !now.Grounded)
        {
            buttons.Add("right");
            return;
        }

        // Where the walker's left edge lies from the player's right edge, and its pose, when a jump
        // started now comes down on it: the player walks 1 px a frame, the walker half that.
        var walker = now.Walkers[slot];
        var gap = walker.X - (now.PlayerX + PlayerWidth) - (LandingFrames / 2);
        var tick = (walker.AnimationTick + (LandingFrames / 2)) % (2 * PoseTicks);
        if (gap > -6)
        {
            buttons.Add("right");
        }
        else if (gap < -(PlayerWidth + WalkerSize - 6))
        {
            buttons.Add("left");
        }
        else if (tick is >= 3 and <= PoseTicks - 3)
        {
            jumpFrames = JumpHoldFrames - 1;
            buttons.Add("right");
            buttons.Add("a");
            pressedA = true;
        }
    }

    private void Walk(int slot, Walker before, Walker now)
    {
        if (!before.Active || !now.Active || before.Defeated || now.Defeated)
        {
            return;
        }

        var step = now.X - before.X;
        Assert.True(Math.Abs(step) <= 1, $"Frame {frame}: the walker of slot {slot} jumped {step} px.");
        Assert.True(now.Y == SpawnY, $"Frame {frame}: the walker of slot {slot} stands at y {now.Y}, not on the floor at {SpawnY} where Tiled places it.");
        walkFrames[spawns[slot]]++;
        if (step != 0)
        {
            movedFrames[spawns[slot]]++;
        }
    }

    // A bounce: the player falls, then rises again without pressing A.
    private void Bounce(State previous, State now)
    {
        var defeated = Enumerable.Range(0, 2).Where(slot => now.Walkers[slot].Defeated && !previous.Walkers[slot].Defeated).ToArray();
        var bounced = previous.VelocityY > 0 && now.VelocityY < 0 && !pressedA;
        Assert.True(
            defeated.Length == 0 || bounced,
            $"Frame {frame}: the walker of slot {defeated.FirstOrDefault()} was defeated, but the player (velocity {previous.VelocityY} -> {now.VelocityY}) did not bounce.");
        if (!bounced)
        {
            return;
        }

        Assert.True(stomp is null, $"Frame {frame}: the player bounced a second time, after the stomp on frame {stomp?.Frame}.");
        Assert.True(defeated.Length == 1, $"Frame {frame}: the player bounced, but no walker was defeated.");
        var slot = defeated[0];
        var walker = previous.Walkers[slot];
        Assert.Equal(StompedSpawnX, spawns[slot]);
        stomp = new Stomp(frame, slot, now.Walkers[slot].X, now.Walkers[slot].Y, walker.AnimationTick / PoseTicks % 2);
        if (now.EffectStarted)
        {
            effectStarts++;
        }

        phase = Phase.Right;
    }

    // The defeated walker holds its pose where it was stomped, then never shows again.
    private void Defeated(State now, List<(int Left, int Top, int Pose)> walkersShown)
    {
        if (stomp is null)
        {
            return;
        }

        if (frame == stomp.Frame + 1 && now.EffectStarted)
        {
            effectStarts++;
        }

        var (left, top) = (stomp.X - now.CameraX, stomp.Y - now.CameraY);
        var atStomp = walkersShown.Where(sprite => Math.Abs(sprite.Left - left) <= 1 && sprite.Top == top).ToList();
        if (frame > stomp.Frame + 2)
        {
            Assert.True(
                atStomp.All(sprite => sprite.Pose == DefeatedPose && sprite.Left == left),
                $"Frame {frame}: the stomped walker shows {string.Join(", ", atStomp)} instead of its defeated pose where it was stomped.");
        }

        if (atStomp.Any(sprite => sprite.Pose == DefeatedPose))
        {
            defeatedShown++;
        }

        var walker = now.Walkers[stomp.Slot];
        if (walker.Active && spawns[stomp.Slot] == StompedSpawnX)
        {
            Assert.True(walker.X == stomp.X, $"Frame {frame}: the stomped walker moved from x {stomp.X} to {walker.X}.");
        }
    }

    // Whether the camera has left the stomped walker's place since the stomp, and come back to it.
    private void Window(State now)
    {
        if (stomp is null)
        {
            return;
        }

        var inWindow = StompedSpawnX >= now.CameraX && StompedSpawnX < now.CameraX + screenWidth;
        windowLeftStompedSpawn |= !inWindow;
        windowReturnedToStompedSpawn |= windowLeftStompedSpawn && inWindow;
    }

    // Which Tiled walker each slot holds: a slot that comes in takes the walker placed nearest.
    private void TrackSpawns(State? previous, State now)
    {
        for (var slot = 0; slot < 2; slot++)
        {
            if (!now.Walkers[slot].Active || previous?.Walkers[slot].Active == true)
            {
                continue;
            }

            spawns[slot] = SpawnOf(now.Walkers[slot].X);
            Assert.True(
                stomp is null || spawns[slot] != StompedSpawnX,
                $"Frame {frame}: the walker stomped on frame {stomp?.Frame} came back in slot {slot} at x {now.Walkers[slot].X}.");
        }
    }

    private static int SpawnOf(int x) => Math.Abs(x - StompedSpawnX) < Math.Abs(x - OtherSpawnX) ? StompedSpawnX : OtherSpawnX;

    private bool Inside(int left, int top) => left >= 0 && left + WalkerSize <= screenWidth && top >= 0 && top + WalkerSize <= screenHeight;

    // The walkers the sprites show: the cells of a walker pose, cut from its first row or from a lower one (#348), at
    // their places from a cell that lies on the screen.
    private List<(int Left, int Top, int Pose)> WalkersShown(IReadOnlyList<ShownSpriteCell> shown)
    {
        var cells = shown.Select(cell => (cell.X, cell.Y, Rows: string.Join(',', cell.Rows))).ToHashSet();
        var found = new List<(int Left, int Top, int Pose)>();
        foreach (var (origin, startRow) in shown.Select(cell => (cell.X, cell.Y)).Distinct()
            .SelectMany(cell => Enumerable.Range(0, 8).Select(startRow => ((cell.X, Y: cell.Y - startRow), startRow))))
        {
            if (!Inside(origin.X, origin.Y))
            {
                continue;
            }

            for (var pose = 0; pose < walkerPoses.Length; pose++)
            {
                var pieces = Pieces(walkerPoses[pose], startRow);
                if (pieces.All(piece => cells.Contains((origin.X + piece.X, origin.Y + piece.Y, piece.Rows))))
                {
                    found.Add((origin.X, origin.Y, pose));
                }
            }
        }

        return found;
    }

    private static List<(int X, int Y, string Rows)> Pieces(bool[,] pose, int startRow)
    {
        var pieces = new List<(int X, int Y, string Rows)>();
        for (var top = startRow; top < WalkerSize; top += 8)
        {
            for (var left = 0; left < WalkerSize; left += 8)
            {
                var rows = Enumerable.Range(0, 8)
                    .Select(row => Enumerable.Range(0, 8).Sum(column => top + row < WalkerSize && pose[top + row, left + column] ? 0x80 >> column : 0))
                    .ToArray();
                if (rows.Any(row => row != 0))
                {
                    pieces.Add((left, top, string.Join(',', rows)));
                }
            }
        }

        return pieces;
    }

    // The opaque pixels of each walker frame. The Game Boy and the other targets have their own art,
    // with the same shapes.
    private static bool[][,] LoadPoses()
    {
        var image = PngImage.Read(Path.Combine(TemplateDirectory(), "assets", "sprites", "walker.nes.png"));
        return Enumerable.Range(0, image.Width / WalkerSize)
            .Select(pose =>
            {
                var opaque = new bool[WalkerSize, WalkerSize];
                for (var y = 0; y < WalkerSize; y++)
                {
                    for (var x = 0; x < WalkerSize; x++)
                    {
                        opaque[y, x] = image.RgbaPixels[image.PixelOffset((pose * WalkerSize) + x, y) + 3] >= 128;
                    }
                }

                return opaque;
            })
            .ToArray();
    }

    private State Read()
    {
        var camera = shownCamera();
        return new(
            camera.X,
            camera.Y,
            word("game.player.x"),
            (sbyte)@byte("game.player.velocityY"),
            @byte("game.player.grounded") != 0,
            [ReadWalker(0), ReadWalker(1)],
            effectStarted());
    }

    private Walker ReadWalker(int slot) => new(
        @byte($"game.enemies.slots[{slot}].live") != 0,
        word($"game.enemies.slots[{slot}].x"),
        word($"game.enemies.slots[{slot}].y"),
        @byte($"game.enemies.slots[{slot}].animationTick"),
        @byte($"game.enemies.slots[{slot}].defeatedSteps") != 0);

    private static string Describe(IEnumerable<State> states) => string.Join(
        "; ",
        states.Select(state => $"camera ({state.CameraX}, {state.CameraY}) " +
            string.Join(" ", state.Walkers.Select(walker => walker.Active ? $"({walker.X}, {walker.Y})" : "-"))));
}
