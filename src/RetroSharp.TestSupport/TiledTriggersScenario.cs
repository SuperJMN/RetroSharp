namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// samples/tiled-triggers, or a variant of its source, on one target's test machine, as
/// <see cref="TiledTriggersScenario"/> plays it. Each target project implements it over its own machine.
/// </summary>
internal abstract class TiledTriggersMachine
{
    /// <summary>The buttons held down, by the lower-case names the test machines use (<c>right</c>, <c>up</c>).</summary>
    public abstract ISet<string> Held { get; }

    /// <summary>The width of the screen in pixels, which the camera shows of the room.</summary>
    public abstract int ScreenWidth { get; }

    /// <summary>
    /// Runs one displayed frame, and asserts that it reset nothing and wrote video memory only while the
    /// hardware allows it.
    /// </summary>
    public abstract void Frame(string context);

    /// <summary>A byte variable of the sample, by the name its build gives it.</summary>
    public abstract int Byte(string variable);

    /// <summary>A signed word variable of the sample, by the name its build gives it.</summary>
    public abstract int Word(string variable);

    /// <summary>The active world: 1 for the first declared, 2 for the second, 0 for none.</summary>
    public abstract int ActiveWorld { get; }

    /// <summary>
    /// A value that the playing theme sets and keeps, such as where its data starts or loops, so two
    /// themes read differently and the same theme reads the same each time it plays.
    /// </summary>
    public abstract int Theme { get; }

    /// <summary>Whether the screen shows the picture: the LCD, the VDP's display or the PPU's rendering is on.</summary>
    public abstract bool DisplayOn { get; }

    /// <summary>
    /// The room pixel at the left edge of the screen, as the hardware scroll registers place the picture,
    /// modulo 256: the scroll registers hold no more.
    /// </summary>
    public abstract int ScrollX { get; }

    /// <summary>
    /// The room pixel at the top edge of the screen: 0, or the camera's start above a room shorter than the playfield,
    /// which shows centred (#3635).
    /// </summary>
    public virtual int ScrollY => 0;

    /// <summary>The hardware sprites the screen shows, as pieces in screen pixels.</summary>
    public abstract IReadOnlyList<PixelBox> Sprites();
}

/// <summary>Where a variant of the sample requests the door's world (#1497).</summary>
internal enum DoorActivation
{
    /// <summary>The door's <c>OnInteract</c>, as the sample does.</summary>
    Handler,

    /// <summary>A function outside every class, which the door's <c>OnInteract</c> calls.</summary>
    Helper,

    /// <summary>
    /// The step of an actor of an <c>ActorSlots</c> pool, which the game runs after the triggers: the door
    /// leaves its world in the player.
    /// </summary>
    Actor,
}

/// <summary>
/// What a player of samples/tiled-triggers sees on every target (#1445, #1497): the rooms are wider than
/// the screen and the camera follows the player. The player walks right through RoomA and back and
/// right again, each sign's message shows while it stands by the sign, both ways, and goes when it walks
/// on, and the room scrolls to its right end by the door. Up in front of the door takes it to RoomB at the
/// door's entry column with RoomB's music, and the camera starts there on the player; RoomB's signs and
/// door do the same back to RoomA and its first music. Up away from a door does nothing. Every frame is
/// checked for resets and unsafe video writes by the machine.
/// </summary>
internal static class TiledTriggersScenario
{
    public const string SampleDirectory = "samples/tiled-triggers";
    public const string SourcePath = "src/main.rcs";

    private const int RoomA = 1;
    private const int RoomB = 2;
    private const string X = "game.player.x";
    private const string Y = "game.player.y";
    private const string Message = "game.player.message";

    // Each room is 512 px wide and 144 px high, a screen or less, so the camera stays at y 0. Its signs
    // span x 224 to 240 and 288 to 304 and its door 448 to 464, at the player's height; the player is 16 px
    // wide, so it overlaps the signs from x 209 to 239 and 273 to 303 and the door from 433 to 463. RoomA's
    // signs show messages 1 and 3, RoomB's 2 and 4. A door takes the player to the object it names, the point
    // "middle" of the other room at x 256, where the camera centres it, away from both ends of the room.
    private const int RoomWidth = 512;
    private const int FirstSign = 224;
    private const int SecondSign = 288;
    private const int StartX = 24;
    private const int EntryX = 256;
    // Where the player stops by the door: past 352 + 100 - 8, where the camera of a 160-pixel screen, whose dead zone
    // ends 100 pixels into it for the player's centre, reaches the room's right end with a follow step to spare.
    private const int AtDoorX = 448;

    // An activation copies a whole world, a few rows a frame on the NES; it completes well within this.
    private const int ActivationFrames = 600;
    private const int SettleFrames = 300;

    // With the display still off after the commit, the camera walks to the player's entry as fast as the
    // target's camera moves: at once with the Game Boy's LCD off, 8 pixels a frame on the others, so at
    // most the 176 pixels of a 160-pixel screen in 22 frames. A settle at the two pixels a frame of an
    // ordinary follow would take 64 to 88.
    private const int HiddenSettleFrames = 30;

    // How far the camera moves in a frame of the game: the follow's step.
    private const int FollowStep = 2;

    /// <summary>The whole walk: signs both ways and the doors of both rooms.</summary>
    public static void Run(TiledTriggersMachine machine)
    {
        var step = Start(machine);
        var themeA = machine.Theme;

        // Up where there is no door changes nothing.
        Press(machine, "up", step);
        for (var i = 0; i < 30; i++)
        {
            step("up away from the door");
        }

        Assert.True(machine.ActiveWorld == RoomA, "Up away from a door left RoomA.");
        Assert.True(machine.Theme == themeA, "Up away from a door changed the music.");

        WalkPastTheSigns(machine, 1, 3, step);
        GoThroughTheDoor(machine, RoomB, step);
        Assert.True(machine.Theme != themeA, "RoomB's door did not change the music: RoomA's theme still plays.");

        WalkPastTheSigns(machine, 2, 4, step);
        GoThroughTheDoor(machine, RoomA, step);
        Assert.True(machine.Theme == themeA, "RoomB's door did not bring RoomA's theme back.");
    }

    /// <summary>
    /// The doors alone, for a variant that requests their worlds elsewhere (<see cref="WithDoorActivation"/>):
    /// the player walks to RoomA's door and through it, then to RoomB's and back to RoomA.
    /// </summary>
    public static void RunThroughTheDoors(TiledTriggersMachine machine)
    {
        var step = Start(machine);
        var themeA = machine.Theme;
        WalkToTheDoor(machine, step);
        GoThroughTheDoor(machine, RoomB, step);
        Assert.True(machine.Theme != themeA, "RoomB's door did not change the music: RoomA's theme still plays.");
        WalkToTheDoor(machine, step);
        GoThroughTheDoor(machine, RoomA, step);
        Assert.True(machine.Theme == themeA, "RoomB's door did not bring RoomA's theme back.");
    }

    /// <summary>The sample's source with the door's world requested from <paramref name="activation"/>.</summary>
    public static string WithDoorActivation(string source, DoorActivation activation)
    {
        const string request = "Scene.Activate(target.scene);";
        Assert.Contains(request, source, StringComparison.Ordinal);
        return activation switch
        {
            DoorActivation.Handler => source,
            DoorActivation.Helper => source
                .Replace(request, "Travel(target.scene);", StringComparison.Ordinal)
                .Replace("struct TriggersGame", "void Travel(SceneAsset world) { Scene.Activate(world); }\n\nstruct TriggersGame", StringComparison.Ordinal),
            DoorActivation.Actor => Replace(source,
                (request, "player.next = target.scene; player.leaving = true;"),
                ("    pure i16 X() => x;\n", "    SceneAsset next;\n    bool leaving;\n\n    pure i16 X() => x;\n"),
                ("struct TriggersGame", """
                    struct Usher : IActor
                    {
                        bool active;
                        pure bool IsActive() => active;
                        pure i16 X() => 0;
                        pure i16 Y() => 0;
                        void Draw(i16 screenX, i16 screenY) { }
                        void Step(ref Player player)
                        {
                            if (player.leaving) { player.leaving = false; Scene.Activate(player.next); }
                        }
                    }

                    struct TriggersGame
                    """),
                ("    Player player;\n", "    Player player;\n    ActorSlots<Usher, 1> ushers;\n"),
                ("        Camera.Follow(player);\n", "        Camera.Follow(player);\n        ushers.slots[0].active = true;\n"),
                ("Input.WasPressed(Button.Up));\n    }",
                    "Input.WasPressed(Button.Up));\n        for (u8 i in 0..countof(ushers.slots)) { if (ushers.slots[i].IsActive()) { ushers.slots[i].Step(ref player); } }\n    }")),
            _ => throw new ArgumentOutOfRangeException(nameof(activation)),
        };

        static string Replace(string text, params (string Old, string New)[] edits)
        {
            foreach (var (old, replacement) in edits)
            {
                Assert.Contains(old, text, StringComparison.Ordinal);
                text = text.Replace(old, replacement, StringComparison.Ordinal);
            }

            return text;
        }
    }

    // Boots the game and waits for RoomA, with the player at its start and the camera at the room's left end.
    private static Action<string> Start(TiledTriggersMachine machine)
    {
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");

        // Before the game starts, its memory holds what power-on left.
        for (var i = 0; i < 10; i++)
        {
            Step("boot");
        }

        for (var i = 0; i < ActivationFrames && machine.ActiveWorld != RoomA; i++)
        {
            Step("activating RoomA");
        }

        for (var i = 0; i < 10; i++)
        {
            Step("start");
        }

        Assert.True(machine.ActiveWorld == RoomA, $"RoomA is not active at the start: scene {machine.ActiveWorld}.");
        Assert.Equal(StartX, machine.Word(X));
        Assert.Equal(0, machine.Byte(Message));
        Assert.True(machine.ScrollX == 0, $"At the start the room shows from x {machine.ScrollX}, not from its left end.");
        return Step;
    }

    // Walks right from the room's entry to its door, back left past both signs and right to the door
    // again: each sign's message shows while the player stands by it, also when it comes back, and goes
    // once it has walked past. The player moves two pixels a frame; a few pixels either side of each edge
    // are left out, so the check does not depend on the step a frame shows.
    private static void WalkPastTheSigns(TiledTriggersMachine machine, int first, int second, Action<string> step)
    {
        var shown = new HashSet<(int Sign, string Way)>();
        void Walk(string button, Func<int, bool> until)
        {
            machine.Held.Add(button);
            for (var i = 0; i < 400 && !until(machine.Word(X)); i++)
            {
                step($"walking {button}");
                var x = machine.Word(X);
                var message = machine.Byte(Message);
                var expected = x switch
                {
                    _ when Math.Abs(x - FirstSign) <= 11 => first,
                    _ when Math.Abs(x - SecondSign) <= 11 => second,
                    _ when Math.Abs(x - FirstSign) >= 19 && Math.Abs(x - SecondSign) >= 19 => 0,
                    _ => -1,
                };
                if (expected < 0)
                    continue;
                Assert.True(message == expected, $"Walking {button} at x {x}, the message is {message}, not {expected}.");
                if (expected != 0)
                    shown.Add((expected, button));
            }

            machine.Held.Remove(button);
        }

        Walk("right", x => x >= AtDoorX);
        Walk("left", x => x <= FirstSign - 24);
        WalkToTheDoor(machine, step, Walk);
        Assert.True(shown.SetEquals([(first, "right"), (second, "right"), (first, "left"), (second, "left")]),
            $"The player did not stand by each sign both ways, so the walk does not exercise them: {string.Join(", ", shown)}.");
    }

    // Walks right to the door; the camera has followed the player to the right end of the room.
    private static void WalkToTheDoor(TiledTriggersMachine machine, Action<string> step, Action<string, Func<int, bool>>? walk = null)
    {
        if (walk is null)
        {
            machine.Held.Add("right");
            for (var i = 0; i < 400 && machine.Word(X) < AtDoorX; i++)
            {
                step("walking right");
            }

            machine.Held.Remove("right");
        }
        else
        {
            walk("right", x => x >= AtDoorX);
        }

        Assert.InRange(machine.Word(X), AtDoorX, 463);
        var end = RoomWidth - machine.ScreenWidth;
        Assert.True(machine.ScrollX == (end & 0xFF),
            $"By the door the room shows from x {machine.ScrollX} (modulo 256), not from its right end, {end}: the room does not scroll with the player.");
        AssertPlayerShown(machine, machine.Word(X) - end, 2 * FollowStep, "By the door");
    }

    // Up in front of the door: its world becomes active with the player at the door's entry column, and the
    // camera settles there, with the player at the middle of the screen, before the game runs again. Right
    // is held from the press on, so the first step the game takes moves the player: at that step the camera
    // is already on the player, where a camera that followed it from the room's left end would still be
    // on its way. The display stays off until then (#1507): the first picture of the new room already has
    // the camera on the player, and from it on the picture scrolls no faster than the follow steps.
    private static void GoThroughTheDoor(TiledTriggersMachine machine, int target, Action<string> step)
    {
        Press(machine, "up", step);
        machine.Held.Add("right");
        for (var i = 0; i < ActivationFrames && machine.ActiveWorld != target; i++)
        {
            step("activating the door's scene");
        }

        Assert.True(machine.ActiveWorld == target, $"Up at the door did not activate scene {target}: scene {machine.ActiveWorld} is active.");
        // The camera centres the player, 16 pixels wide.
        var centred = EntryX + 8 - machine.ScreenWidth / 2;
        Assert.True(centred > 0 && centred < RoomWidth - machine.ScreenWidth,
            $"The entry's camera x {centred} is at an end of the room, so the test does not tell a camera placed on the player from one left at an end.");
        var hidden = 0;
        for (; hidden < SettleFrames && !machine.DisplayOn; hidden++)
        {
            Assert.True(machine.Word(X) == EntryX, $"In scene {target} the game ran, the player at x {machine.Word(X)}, while the display was still off.");
            step("settling on the player unseen");
        }

        Assert.True(machine.DisplayOn, $"World {target} never showed: the display stayed off {hidden} frames after its activation.");
        Assert.True(hidden <= HiddenSettleFrames,
            $"World {target} stayed hidden {hidden} frames after its activation, more than the {HiddenSettleFrames} its camera needs to reach the player.");
        AssertScrollNear(machine, centred, $"In scene {target} the first picture");
        var scroll = machine.ScrollX;
        for (var i = 0; i < SettleFrames && machine.Word(X) == EntryX; i++)
        {
            step("settling on the player");
            scroll = AssertScrolledOneStep(machine, scroll, target);
        }

        machine.Held.Remove("right");
        // The Game Boy's commit and settle run with its LCD off, which counts no frames, so the frame that
        // shows the new room may already hold the game's second step.
        var walked = machine.Word(X) - EntryX;
        Assert.True(walked is 2 or 4,
            $"In scene {target} the game's first frame left the player at x {machine.Word(X)}, not a step or two right of the door's entry x {EntryX}.");
        // The camera may already have followed those steps by the time the frame is read.
        Assert.True(((machine.ScrollX - centred) & 0xFF) <= walked,
            $"In scene {target} the game ran again showing the room from x {machine.ScrollX} (modulo 256), not from {centred}, where the player at the door's entry x {EntryX} is at the middle of the screen.");
        for (var i = 0; i < 10; i++)
        {
            step("in the new room");
            scroll = AssertScrolledOneStep(machine, scroll, target);
        }

        Assert.True(machine.ActiveWorld == target, $"World {target} did not stay active.");
        // The player's step or two from the middle of the screen stay within the follow's dead zone, centred on the
        // screen (#4163), so the camera stays where the entry placed it.
        var shownX = (machine.Word(X) - machine.ScrollX) & 0xFF;
        Assert.InRange(shownX, machine.ScreenWidth / 2 - 8 + walked, machine.ScreenWidth / 2 - 8 + 4);
        Assert.Equal(0, machine.Byte(Message));
        AssertPlayerShown(machine, shownX, FollowStep, $"In scene {target}");
    }

    // Sprite.DrawWorld shows the player where it stands in the room, less the camera, also in a room that
    // does not start the Game Boy's map holding both (#1527): at screen x, and at its room y, within
    // slackX: a step, or two while the player walks, as the picture may show where it stood two steps before.
    private static void AssertPlayerShown(TiledTriggersMachine machine, int x, int slackX, string where)
    {
        var y = machine.Word(Y) - machine.ScrollY;
        var sprites = machine.Sprites();
        Assert.True(sprites.Any(piece => Math.Abs(piece.X - x) <= slackX && Math.Abs(piece.Y - y) <= FollowStep),
            $"{where} the screen shows no sprite at the player's screen x {x}, y {y}: {string.Join(", ", sprites.Take(8))}.");
    }

    // The picture shows the room from the centred camera x, or a follow step past it, as the camera may
    // already have followed the player's first step.
    private static void AssertScrollNear(TiledTriggersMachine machine, int centred, string what)
    {
        var offset = (machine.ScrollX - centred) & 0xFF;
        Assert.True(offset <= FollowStep,
            $"{what} shows the room from x {machine.ScrollX} (modulo 256), not from {centred}, where the player at the door's entry is at the middle of the screen.");
    }

    // A frame of the game scrolls the picture by at most a follow step, either way: no pan.
    private static int AssertScrolledOneStep(TiledTriggersMachine machine, int previous, int target)
    {
        var scroll = machine.ScrollX;
        var moved = (sbyte)(byte)(scroll - previous);
        Assert.True(machine.DisplayOn, $"World {target} went dark again after it showed.");
        Assert.True(Math.Abs(moved) <= FollowStep,
            $"In scene {target} a frame scrolled the picture from x {previous} to {scroll} (modulo 256), more than the follow's step of {FollowStep}.");
        return scroll;
    }

    /// <summary>
    /// The sample's source with each room's trigger layer replaced by <paramref name="objects"/> objects,
    /// doors and signs in turn when <paramref name="mixed"/>, doors otherwise, spread over the room, in
    /// a directory of their own, to measure what each object costs (#1445).
    /// </summary>
    public static (string Source, string Directory) Scaled(string repository, int objects, bool mixed)
    {
        var sample = Path.Combine(repository, SampleDirectory);
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-tiled-triggers-scaled", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var (room, other, music) in new[] { ("a", "b", "ThemeB"), ("b", "a", "ThemeA") })
        {
            var map = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, $"samples/shared/tiled-triggers/room-{room}.tmj")))!;
            map["tilesets"]![0]!["source"] = Path.Combine(repository, "samples/shared/world-activation", Path.GetFileName((string)map["tilesets"]![0]!["source"]!));
            var layer = new JsonArray();
            for (var i = 0; i < objects; i++)
            {
                var door = !mixed || i % 2 == 0;
                var properties = door
                    ? new JsonArray(Property("target", "string", $"room-{other}/middle"), Property("music", "string", music))
                    : new JsonArray(Property("message", "int", 1 + i % 3));
                layer.Add(new JsonObject
                {
                    ["id"] = i + 1, ["type"] = door ? "Door" : "Sign",
                    ["x"] = i * 7 % 140, ["y"] = i * 13 % 120, ["width"] = 16, ["height"] = 16,
                    ["properties"] = properties,
                });
            }

            map["layers"]![1]!["objects"] = layer;
            File.WriteAllText(Path.Combine(directory, $"room-{room}.tmj"), map.ToJsonString());
        }

        var source = File.ReadAllText(Path.Combine(sample, SourcePath))
            .Replace("../shared/tiled-triggers/", directory + "/", StringComparison.Ordinal)
            .Replace("../shared/", Path.Combine(repository, "samples/shared") + "/", StringComparison.Ordinal);
        return (source, sample);
    }

    private static JsonObject Property(string name, string type, JsonNode value) => new() { ["name"] = name, ["type"] = type, ["value"] = value };

    private static void Press(TiledTriggersMachine machine, string button, Action<string> step)
    {
        machine.Held.Add(button);
        step($"{button} pressed");
        step($"{button} held");
        machine.Held.Remove(button);
    }
}
