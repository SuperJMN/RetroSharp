namespace RetroSharp.TestSupport;

using System.Text.Json;
using System.Text.RegularExpressions;
using RetroSharp.FrameBudget;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>A rectangle in pixels: a sprite piece or an actor's box, on the screen or in the world.</summary>
internal readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public int CenterX => X + (Width / 2);

    public int CenterY => Y + (Height / 2);

    public PixelBox Moved(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    public bool Holds(int x, int y, int margin) =>
        x >= X - margin && x < X + Width + margin && y >= Y - margin && y < Y + Height + margin;

    public bool Within(int width, int height) => X >= 0 && Y >= 0 && X + Width <= width && Y + Height <= height;

    public override string ToString() => $"({X},{Y} {Width}x{Height})";
}

/// <summary>
/// A game's variables in a target's memory, by the names its build report gives them
/// (<c>game.player.x</c>, <c>enemies[1].xHi</c>): a byte, or a signed little-endian word. A test
/// that sets them between frames passes how to write a byte.
/// </summary>
internal sealed class GameVariables(IReadOnlyDictionary<string, int> addresses, Func<int, byte> peek, Action<int, byte>? poke = null)
{
    public int Byte(string name) => peek(Address(name));

    public int Word(string name) => (short)(peek(Address(name)) | (peek(Address(name) + 1) << 8));

    public void SetByte(string name, int value) => Poke(Address(name), value);

    public void SetWord(string name, int value)
    {
        Poke(Address(name), value);
        Poke(Address(name) + 1, value >> 8);
    }

    private void Poke(int address, int value) =>
        (poke ?? throw new InvalidOperationException("These variables are read-only."))(address, (byte)value);

    private int Address(string name) =>
        addresses.TryGetValue(name, out var address) ? address : throw new KeyNotFoundException($"The build placed no variable '{name}'.");
}

/// <summary>An actor of a frame: whether the game keeps it alive, and its box in world pixels.</summary>
internal sealed record PerceivedActor(string Name, bool Live, PixelBox Box);

/// <summary>
/// What one displayed frame shows and the game state behind it, read the same way on every target:
/// the game steps the frame ran, Pilot's position, whether he stands on the ground and whether the
/// game is bringing him back from a fall, the camera its scroll registers show, the
/// actors (Pilot first) and the hardware sprites that show on the screen, as boxes in screen pixels.
/// </summary>
internal sealed record PerceivedFrame(
    int Frame,
    int Step,
    int GameplayTicks,
    int PlayerX,
    int PlayerY,
    bool Grounded,
    int RespawnPhase,
    int CameraX,
    int CameraY,
    IReadOnlyList<PerceivedActor> Actors,
    IReadOnlyList<PixelBox> Sprites);

/// <summary>
/// A frozen copy of a reference game under <c>benchmarks/</c> as the perception tests play it: its
/// project, its input script, and how its variables hold Pilot, the camera and the crawlers. The
/// sprite sizes come from the copy's own <c>Sprite.Asset</c> calls. The copies change only by
/// migration (docs/workflow/Gameplay.md, "Benchmarks"), so these tests do not move with the live games.
/// </summary>
internal sealed record PerceptionGame(
    string Id,
    string Directory,
    PixelBox PlayerSize,
    PixelBox EnemySize,
    int Enemies,
    Func<GameVariables, int, (bool Live, int X, int Y)> Enemy,
    int EnemiesShownTogether)
{
    public static IReadOnlyList<string> Ids { get; } = ["runner", "runner-lift"];

    public static PerceptionGame Get(string id) => id switch
    {
        // runner's crawlers are ActorSlots<Crawler, 2>: a Crawler holds its slot while its health is
        // not 0, at the position of its PatrolMotion.
        "runner" => Read(id, "PilotPlayer", "CrawlerSprite", 2, (read, index) => (
            read.Byte($"game.enemies.slots[{index}].health") != 0,
            read.Word($"game.enemies.slots[{index}].patrol.x"),
            read.Word($"game.enemies.slots[{index}].patrol.y")), together: 1),

        // runner-lift's crawlers are ActorSlots<EnemyState, 2>; a slot whose mode is 0 is inactive.
        "runner-lift" => Read(id, "PilotPlayer", "CrawlerSprite", 2, (read, index) => (
            read.Byte($"game.enemies.slots[{index}].mode") != 0,
            read.Word($"game.enemies.slots[{index}].x"),
            read.Word($"game.enemies.slots[{index}].y")), together: 2),
        _ => throw new ArgumentException($"No perception game '{id}'.", nameof(id)),
    };

    /// <summary>The copy's project directory, relative to the repository root.</summary>
    public string Project => $"benchmarks/{Id}";

    /// <summary>
    /// The copy's project as the CLI reads it, its files in their namespaces, and the SDK
    /// libraries it imports with the directory of each: what a target's in-process compiler takes, so a
    /// test can lower its capacity.
    /// </summary>
    public (SdkProjectSources Source, string[] Libraries, string[] LibraryDirectories) ComposedProject()
    {
        using var project = JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory, $"{Id}.retrosharp.json")));
        var root = project.RootElement;
        var files = root.GetProperty("sources").EnumerateArray()
            .Select(item => Path.Combine(Directory, item.GetString()!))
            .Select(path => new PhysicalNamespaceSourceFile(path, File.ReadAllText(path)))
            .ToArray();
        var source = SdkProjectSources.InNamespaces(
            files,
            root.GetProperty("rootNamespace").GetString()!,
            Path.Combine(Directory, root.GetProperty("sourceRoot").GetString()!));
        var libraries = root.GetProperty("libraries").EnumerateArray().Select(library => library.GetString()!).ToArray();
        return (source, libraries, libraries.Select(library => TestRepository.Path($"sdk/{library}")).ToArray());
    }

    /// <summary>The copy's own input script, indexed by game step.</summary>
    public InputScript Script => InputScript.Load(Path.Combine(Directory, "script.json"));

    /// <summary>
    /// The frame a target observed, from the game's variables and the camera and sprites on its screen.
    /// </summary>
    public PerceivedFrame Frame(int frame, int step, int ticks, GameVariables read, (int X, int Y) camera, IReadOnlyList<PixelBox> sprites)
    {
        var playerX = read.Word("game.player.x");
        var playerY = read.Word("game.player.vertical.y");
        var actors = new List<PerceivedActor> { new("Pilot", true, PlayerSize.Moved(playerX, playerY)) };
        for (var index = 0; index < Enemies; index++)
        {
            var (live, x, y) = Enemy(read, index);
            actors.Add(new PerceivedActor($"crawler {index}", live, EnemySize.Moved(x, y)));
        }

        return new PerceivedFrame(
            frame,
            step,
            ticks,
            playerX,
            playerY,
            read.Byte("game.player.vertical.grounded") != 0,
            read.Byte("game.frame.respawn.phase"),
            camera.X,
            camera.Y,
            actors,
            sprites);
    }

    private static PerceptionGame Read(
        string id,
        string player,
        string enemy,
        int enemies,
        Func<GameVariables, int, (bool, int, int)> read,
        int together)
    {
        var directory = TestRepository.Path($"benchmarks/{id}");
        var main = File.ReadAllText(Path.Combine(directory, "src/main.rcs"));
        return new PerceptionGame(id, directory, Size(directory, main, player), Size(directory, main, enemy), enemies, read, together);
    }

    // The NES art's size, which the Game Boy's shares.
    private static PixelBox Size(string directory, string main, string asset)
    {
        var match = Regex.Match(main, $@"\b{asset} = Sprite\.Asset\(""([^""]*)\.aseprite""\);");
        Assert.True(match.Success, $"main.rcs of the frozen copy no longer declares {asset} as the Sprite.Asset of an Aseprite file.");
        var sheet = AsepriteFile.Read(Path.Combine(directory, $"{match.Groups[1].Value}.nes.aseprite")).Sheet(asset, asset);
        return new PixelBox(0, 0, sheet.FrameWidth, sheet.FrameHeight);
    }
}

/// <summary>
/// The four things a player of runner or runner-lift notices, checked on the frames a target played,
/// with the tolerance of what goes unnoticed (docs/workflow/Gameplay.md, "Gameplay acceptance"):
/// Pilot does not fall through the floor; the sprites on the screen are the live actors on it, with
/// none missing and none left over; the camera follows Pilot when he runs right; and the game does
/// not freeze for more than an isolated frame.
/// </summary>
internal static class GameplayPerception
{
    /// <summary>
    /// The frames between the state a frame shows and the state the game holds when it is read. A
    /// target draws a loop's sprites into a shadow table that the next vertical blank publishes, and
    /// the Master System loop draws before it updates, so a frame shows the actors of up to two game
    /// steps before under the camera of one step before.
    /// </summary>
    public const int PipelineFrames = 2;

    /// <summary>
    /// The frames a picture may lag the state it is read with: <see cref="PipelineFrames"/>, and one
    /// more when a loop finishes after the vertical blank and the picture repeats once while the game
    /// still runs its step, which goes unnoticed (<see cref="LongestUnnoticedStall"/>).
    /// </summary>
    public const int LagFrames = PipelineFrames + LongestUnnoticedStall;

    /// <summary>
    /// How far, in pixels, a sprite piece's centre may fall outside its actor's box: an 18 pixel wide
    /// Pilot takes three 8 pixel columns, which a flipped frame may align to either edge.
    /// </summary>
    public const int PieceMargin = 4;

    /// <summary>
    /// The longest run of displayed frames without a game step that goes unnoticed: one repeated
    /// frame. Two in a row are a visible hitch.
    /// </summary>
    public const int LongestUnnoticedStall = 1;

    /// <summary>
    /// The game steps over which camera progress is compared with Pilot's: one second of play, which
    /// a slower game shows over more displayed frames.
    /// </summary>
    public const int CameraWindow = 60;

    /// <summary>
    /// How much more than the camera Pilot may advance in <see cref="CameraWindow"/> steps, as a
    /// share of the screen width: the room the follow window leaves him before the camera moves,
    /// which in these games is at most a quarter of the screen (from his start to the NES follow
    /// window's right edge, 72 to 128 of 256 pixels).
    /// </summary>
    public const int CameraSlackScreenDivisor = 4;

    /// <summary>
    /// How far beyond the slack Pilot must advance in a window for the camera check to apply: the
    /// camera must then have moved at least this much.
    /// </summary>
    public const int CameraCheckedMargin = 16;

    /// <summary>Checks the four invariants and that the script exercised each one.</summary>
    public static void AssertPlayersSeeTheGame(PerceptionGame game, string target, int screenWidth, int screenHeight, PerceivedPlay play)
    {
        var failures = Failures(game, screenWidth, screenHeight, play);
        Assert.True(
            failures.Count == 0,
            $"{game.Id} on {target}, played with {game.Project}/script.json, shows what a player would notice:\n  "
            + string.Join("\n  ", failures.Take(12))
            + (failures.Count > 12 ? $"\n  ... and {failures.Count - 12} more" : string.Empty));
    }

    /// <summary>
    /// What a player would notice in <paramref name="play"/>, each failure tagged with its
    /// invariant (<c>[floor]</c>, <c>[sprites]</c>, <c>[camera]</c>, <c>[stall]</c>; a game that hung
    /// or a machine that stopped is a <c>[stall]</c>), and what the script no longer exercises,
    /// tagged <c>[setup]</c>.
    /// </summary>
    public static List<string> Failures(PerceptionGame game, int screenWidth, int screenHeight, PerceivedPlay play)
    {
        var frames = play.Frames;
        var failures = new List<string>();
        if (play.Stopped is { } stopped)
        {
            failures.Add($"[stall] {stopped}");
        }

        if (frames.Count <= CameraWindow)
        {
            failures.Add($"[setup] {game.Id} showed sprites on only {frames.Count} frames of its script: the script no longer plays the game.");
            return failures;
        }

        failures.AddRange(FallsThroughTheFloor(frames));
        failures.AddRange(SpritesMismatchActors(frames, screenWidth, screenHeight, game.EnemiesShownTogether));
        failures.AddRange(CameraLagsThePlayer(frames, screenWidth, game.PlayerSize.Width));
        failures.AddRange(Stalls(frames));
        return failures.OrderBy(failure => failure.StartsWith("[setup]", StringComparison.Ordinal) ? 1 : 0).ToList();
    }

    /// <summary>
    /// Invariant 1. The script keeps clear of pits, so Pilot never starts the fall recovery, and while
    /// he stands on the ground his feet never sink below the floor he started on, the lowest one the
    /// script reaches. The script must make him leave the ground (jump) and land again.
    /// </summary>
    public static IEnumerable<string> FallsThroughTheFloor(IReadOnlyList<PerceivedFrame> frames)
    {
        var start = frames.FirstOrDefault(frame => frame.Grounded);
        if (start is null)
        {
            yield return "[setup] Pilot never stands on the ground: the script no longer plays on the floor.";
            yield break;
        }

        if (!frames.Any(frame => !frame.Grounded) || !frames.SkipWhile(frame => frame.Grounded).Any(frame => frame.Grounded))
        {
            yield return "[setup] Pilot never jumps and lands again: the script no longer exercises the floor.";
        }

        var fall = frames.FirstOrDefault(frame => frame.RespawnPhase != 0);
        if (fall is not null)
        {
            yield return $"[floor] frame {fall.Frame} (step {fall.Step}): Pilot fell and the game began bringing him back (respawn phase {fall.RespawnPhase}) at x {fall.PlayerX}, y {fall.PlayerY}.";
        }

        var sunk = frames.FirstOrDefault(frame => frame.Grounded && frame.PlayerY > start.PlayerY);
        if (sunk is not null)
        {
            yield return $"[floor] frame {sunk.Frame} (step {sunk.Step}): Pilot stands at y {sunk.PlayerY}, below the floor he started on at y {start.PlayerY}.";
        }
    }

    /// <summary>
    /// Invariant 2. Each live actor wholly on the screen shows at least one sprite piece within its
    /// box, and every sprite piece on the screen lies within the box of an actor the game keeps alive:
    /// none goes missing, none is left behind or shown at the wrong place. Boxes are compared rather
    /// than pieces, so 8x16 Game Boy pieces, NES metasprites with colour overlays and Master System
    /// pieces all qualify. An actor and the camera may come from any of the last
    /// <see cref="LagFrames"/> frames, the lag between the state and the picture, and a piece's
    /// centre may stray <see cref="PieceMargin"/> pixels from the box.
    /// </summary>
    public static IEnumerable<string> SpritesMismatchActors(
        IReadOnlyList<PerceivedFrame> frames,
        int screenWidth,
        int screenHeight,
        int enemiesShownTogether)
    {
        var failures = new List<string>();
        var actorCount = frames[0].Actors.Count;
        var required = new int[actorCount];
        var mostTogether = 0;
        for (var index = LagFrames; index < frames.Count; index++)
        {
            var frame = frames[index];
            // The last LagFrames frames, and further back over frames that ran no step, so that the
            // history spans LagFrames game steps.
            var first = index - LagFrames;
            while (first > 0 && frames[first - 1].Step >= frame.Step - LagFrames)
            {
                first--;
            }

            var history = frames.Skip(first).Take(index - first + 1).ToArray();
            var cameras = history.Select(state => (state.CameraX, state.CameraY)).ToArray();
            IEnumerable<PixelBox> Candidates(int actor, bool liveOnly) =>
                history.Where(state => !liveOnly || state.Actors[actor].Live)
                    .SelectMany(state => cameras.Select(camera => state.Actors[actor].Box.Moved(-camera.CameraX, -camera.CameraY)));

            var together = 0;
            for (var actor = 0; actor < actorCount; actor++)
            {
                var boxes = Candidates(actor, liveOnly: false).ToArray();
                if (!history.All(state => state.Actors[actor].Live) || !boxes.All(box => box.Within(screenWidth, screenHeight)))
                {
                    continue;
                }

                required[actor]++;
                together += actor == 0 ? 0 : 1;
                if (!frame.Sprites.Any(piece => boxes.Any(box => box.Holds(piece.CenterX, piece.CenterY, PieceMargin))))
                {
                    var current = frame.Actors[actor].Box.Moved(-frame.CameraX, -frame.CameraY);
                    failures.Add($"[sprites] frame {frame.Frame} (step {frame.Step}): {frame.Actors[actor].Name} is alive on the screen at {current} but no sprite shows it; sprites: {Pieces(frame)}.");
                }
            }

            mostTogether = Math.Max(mostTogether, together);
            foreach (var piece in frame.Sprites)
            {
                var owned = Enumerable.Range(0, actorCount).Any(actor =>
                    Candidates(actor, liveOnly: true).Any(box => box.Holds(piece.CenterX, piece.CenterY, PieceMargin)));
                if (!owned)
                {
                    var actors = string.Join(", ", frame.Actors.Where(actor => actor.Live).Select(actor => $"{actor.Name} {actor.Box.Moved(-frame.CameraX, -frame.CameraY)}"));
                    failures.Add($"[sprites] frame {frame.Frame} (step {frame.Step}): a sprite at {piece} belongs to no live actor; live actors on the screen: {actors}.");
                }
            }
        }

        if (required[0] == 0)
        {
            failures.Add("[setup] Pilot is never wholly on the screen: the script no longer shows him.");
        }

        if (mostTogether < enemiesShownTogether)
        {
            failures.Add($"[setup] at most {mostTogether} crawler(s) are alive and wholly on the screen at once, fewer than {enemiesShownTogether}: the script no longer shows them together.");
        }

        return failures;
    }

    /// <summary>
    /// Invariant 3. When Pilot runs right in <see cref="CameraWindow"/> game steps by more than the slack
    /// of the follow window (a <see cref="CameraSlackScreenDivisor"/>th of the screen) plus
    /// <see cref="CameraCheckedMargin"/>, the camera advances by as much less that slack; and Pilot
    /// never leaves the screen sideways. The script must make him run right that far.
    /// </summary>
    public static IEnumerable<string> CameraLagsThePlayer(IReadOnlyList<PerceivedFrame> frames, int screenWidth, int playerWidth)
    {
        var slack = screenWidth / CameraSlackScreenDivisor;
        var checkedWindows = 0;
        string? lag = null;
        var end = 0;
        for (var index = 0; lag is null; index++)
        {
            var from = frames[index];
            while (end < frames.Count && frames[end].Step < from.Step + CameraWindow)
            {
                end++;
            }

            if (end == frames.Count)
            {
                break;
            }

            var to = frames[end];
            var player = to.PlayerX - from.PlayerX;
            if (player < slack + CameraCheckedMargin)
            {
                continue;
            }

            checkedWindows++;
            var camera = to.CameraX - from.CameraX;
            if (camera < player - slack)
            {
                lag = $"[camera] frames {from.Frame}-{to.Frame} (steps {from.Step}-{to.Step}): Pilot ran right {player} px (x {from.PlayerX} -> {to.PlayerX}) but the camera moved {camera} px (x {from.CameraX} -> {to.CameraX}).";
            }
        }

        if (lag is not null)
        {
            yield return lag;
        }
        else if (checkedWindows == 0)
        {
            yield return $"[setup] Pilot never runs right {slack + CameraCheckedMargin} px within {CameraWindow} game steps: the script no longer exercises the camera.";
        }

        var off = frames.FirstOrDefault(frame => frame.PlayerX - frame.CameraX < 0 || frame.PlayerX - frame.CameraX + playerWidth > screenWidth);
        if (off is not null)
        {
            yield return $"[camera] frame {off.Frame} (step {off.Step}): Pilot at x {off.PlayerX} is off the screen of the camera at x {off.CameraX}.";
        }
    }

    /// <summary>
    /// Invariant 4. The longest run of displayed frames in which the game ran no step is at most
    /// <see cref="LongestUnnoticedStall"/>: an isolated repeated frame passes, a visible freeze fails.
    /// </summary>
    public static IEnumerable<string> Stalls(IReadOnlyList<PerceivedFrame> frames)
    {
        var longest = LongestStall(frames);
        if (longest.Length > LongestUnnoticedStall)
        {
            yield return $"[stall] frames {longest.End - longest.Length + 1}-{longest.End}: {longest.Length} displayed frames in a row without a game step (at most {LongestUnnoticedStall} go unnoticed).";
        }
    }

    /// <summary>A line on what the play covered, for the test output.</summary>
    public static string Summary(IReadOnlyList<PerceivedFrame> frames) =>
        frames.Count == 0
            ? "no frame showed a sprite"
            : $"{frames.Count} frames, steps {frames[0].Step}-{frames[^1].Step}; " +
              $"{frames.Count(frame => frame.GameplayTicks == 0)} frames without a game step (longest run {LongestStall(frames).Length}); " +
              $"Pilot x {frames.Min(frame => frame.PlayerX)}-{frames.Max(frame => frame.PlayerX)}, camera x {frames.Min(frame => frame.CameraX)}-{frames.Max(frame => frame.CameraX)}; " +
              $"{frames.Count(frame => !frame.Grounded)} frames in the air.";

    // The longest run of displayed frames without a game step, and the frame it ends on.
    private static (int Length, int End) LongestStall(IReadOnlyList<PerceivedFrame> frames)
    {
        var run = 0;
        var longest = (Length: 0, End: 0);
        foreach (var frame in frames)
        {
            run = frame.GameplayTicks == 0 ? run + 1 : 0;
            if (run > longest.Length)
            {
                longest = (run, frame.Frame);
            }
        }

        return longest;
    }

    private static string Pieces(PerceivedFrame frame) =>
        frame.Sprites.Count == 0 ? "none" : string.Join(" ", frame.Sprites.Take(16));
}

/// <summary>
/// The frames a play kept, and why it stopped before the end of its script when it did: the game ran
/// no step for <see cref="PerceptionPlay.FramesWithoutStep"/> frames, or the machine stopped.
/// </summary>
internal sealed record PerceivedPlay(IReadOnlyList<PerceivedFrame> Frames, string? Stopped);

/// <summary>
/// Plays a perception game's script on a target, frame by frame, from power-on: a target supplies how
/// to hold buttons, run one displayed frame and read what it shows; this keeps the game steps, holds
/// the script's buttons for the step the game runs next, and keeps the frames from the first one that
/// shows a sprite, once the game draws, to the end of the script.
/// </summary>
internal static class PerceptionPlay
{
    /// <summary>Displayed frames a run may go without a game step before it gives up.</summary>
    public const int FramesWithoutStep = 600;

    /// <summary>
    /// Plays the script, the copy's own unless another is given. A game that hangs, or a machine
    /// that stops (an exception from a target's frame), ends the play with the reason in
    /// <see cref="PerceivedPlay.Stopped"/>: a player sees a frozen game, which the checks report.
    /// </summary>
    public static PerceivedPlay Run(
        PerceptionGame game,
        Action<IReadOnlySet<string>> hold,
        Func<int> runFrame,
        Func<int, int, int, PerceivedFrame> observe,
        InputScript? script = null)
    {
        script ??= game.Script;
        var frames = new List<PerceivedFrame>();
        var step = 0;
        var started = false;
        var drawing = false;
        var idle = 0;
        for (var frame = 0; step < script.TotalSteps; frame++)
        {
            int ticks;
            try
            {
                hold(started ? script.Held(step) : new HashSet<string>());
                ticks = runFrame();
            }
            catch (Exception exception)
            {
                return new PerceivedPlay(frames, $"frame {frame} (step {step}): the machine stopped: {exception.GetType().Name}: {exception.Message}");
            }

            started |= ticks > 0;
            step += ticks;
            idle = ticks == 0 ? idle + 1 : 0;
            if (idle >= FramesWithoutStep)
            {
                return new PerceivedPlay(frames, $"frame {frame} (step {step}): {game.Id} ran no game step for {FramesWithoutStep} frames: it hung or never started.");
            }

            if (started)
            {
                // The game draws once its camera has reached Pilot; the frames from there on are play.
                var observed = observe(frame, step, ticks);
                drawing |= observed.Sprites.Count > 0;
                if (drawing)
                {
                    frames.Add(observed);
                }
            }
        }

        return new PerceivedPlay(frames, null);
    }
}

/// <summary>
/// A target playing a frozen copy from power-on, frame by frame: its variables, how to hold
/// buttons, how to run one displayed frame (returning the game steps it ran), how to run to the
/// next point between two game steps, where no step is half done and the state a step reads can be
/// written (a step that overruns its frame is still running when the frame ends), and the camera its
/// scroll registers show and the sprites on its screen.
/// </summary>
internal sealed record PerceptionMachine(
    GameVariables Variables,
    Action<IReadOnlySet<string>> Hold,
    Func<int> RunFrame,
    Action RunToStepBoundary,
    Func<(int X, int Y)> Camera,
    Func<IReadOnlyList<PixelBox>> Sprites)
{
    /// <summary>The frame the machine shows now, the <paramref name="frame"/>th, after <paramref name="step"/> game steps, <paramref name="ticks"/> of them in it.</summary>
    public PerceivedFrame Frame(PerceptionGame game, int frame, int step, int ticks) =>
        game.Frame(frame, step, ticks, Variables, Camera(), Sprites());
}

/// <summary>
/// A target's work RAM as the game's last finished step left it. A step that overruns its frame can
/// still be running where a frame is observed, halfway through its updates (the camera follows Pilot only
/// after he moved): while one runs, the RAM reads as it stood when the last step finished, which the
/// target keeps (<see cref="Keep"/>) where a step finishes or, the same RAM, where the next begins.
/// Writes between frames land in both.
/// </summary>
internal sealed class FinishedStepRam(
    int start,
    Func<byte[]> readAll,
    Func<int, byte> read,
    Action<int, byte> write,
    Func<bool> stepRunning)
{
    private byte[]? finished;

    /// <summary>Keeps the RAM as it stands, which a finished step left.</summary>
    public void Keep() => finished = readAll();

    public byte Read(int address) =>
        finished is { } kept && stepRunning() && address - start is var offset && offset >= 0 && offset < kept.Length
            ? kept[offset]
            : read(address);

    public void Write(int address, byte value)
    {
        write(address, value);
        if (finished is { } kept && address - start is var offset && offset >= 0 && offset < kept.Length)
        {
            kept[offset] = value;
        }
    }
}

/// <summary>
/// What runner does with its crawlers where its scripts never go, set up by writing Pilot's state
/// between frames or between game steps: a stomp is taken exactly where the V1 actor pool took it
/// before runner moved to ActorSlots. Its spans are counted in game steps, which a slower game
/// shows over more displayed frames.
/// </summary>
internal static class RunnerCrawlers
{
    private const int StepsToFirstCrawler = 900;

    /// <summary>
    /// The edges of the V1 actor pool's stomp, and one pixel past each: across, the crawler's X less
    /// Pilot's from -15 to 17; down, Pilot's Y + 32 less the crawler's Y from 1 to 8.
    /// </summary>
    public static TheoryData<int, int, bool> StompEdges => new()
    {
        { -16, 4, false },
        { -15, 4, true },
        { 17, 4, true },
        { 18, 4, false },
        { 0, 0, false },
        { 0, 1, true },
        { 0, 8, true },
        { 0, 9, false },
    };

    // A game this many times slower than its steps is stuck rather than slow.
    private const int FramesPerStepAtMost = 8;

    /// <summary>
    /// Places Pilot falling one pixel a step beside the first crawler that comes in, his box's left
    /// edge <paramref name="crawlerRight"/> pixels left of the crawler's (the crawler's X less his) and
    /// the row under his feet <paramref name="footDepth"/> rows below the crawler's top (his Y + 32
    /// less the crawler's Y), and says whether the next game step stomped it. The V1 actor pool, which
    /// runner used before ActorSlots, stomped a crawler from -15 to 17 across and from 1 to 8 down.
    /// Pilot is placed between two steps, so the step that judges the stomp runs wholly from his
    /// placed state even when it overruns its frame.
    /// </summary>
    public static bool StompIsTaken(PerceptionGame game, PerceptionMachine machine, string target, int crawlerRight, int footDepth)
    {
        var slot = RunRightToACrawler(game, machine, target);
        machine.RunToStepBoundary();
        var (_, x, y) = game.Enemy(machine.Variables, slot);
        machine.Variables.SetWord("game.player.x", x - crawlerRight);
        machine.Variables.SetWord("game.player.vertical.y", y + footDepth - 32);
        machine.Variables.SetByte("game.player.vertical.velocityY", 0x10);
        machine.Variables.SetByte("game.player.vertical.grounded", 0);
        machine.Variables.SetByte("game.player.vertical.jumping", 0);
        machine.RunToStepBoundary();
        return machine.Variables.Byte($"game.enemies.slots[{slot}].defeatedTicks") != 0;
    }

    // Runs right from power-on until a crawler comes in, and returns its slot.
    private static int RunRightToACrawler(PerceptionGame game, PerceptionMachine machine, string target)
    {
        var right = new HashSet<string>(["right"], StringComparer.Ordinal);
        for (int frame = 0, step = 0; step < StepsToFirstCrawler && frame < StepsToFirstCrawler * FramesPerStepAtMost; frame++)
        {
            for (var slot = 0; slot < game.Enemies; slot++)
            {
                if (game.Enemy(machine.Variables, slot).Live)
                {
                    machine.Hold(new HashSet<string>(StringComparer.Ordinal));
                    return slot;
                }
            }

            machine.Hold(right);
            step += machine.RunFrame();
        }

        Assert.Fail($"{game.Id} on {target}: no crawler came in while Pilot ran right for {StepsToFirstCrawler} game steps.");
        return -1;
    }
}
