namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The frozen frost-arena copy (benchmarks/frost-arena) on the Master System, from the same project
// as on the Game Boy and the NES. Its large hero and enemy sheets page in VBlank (#4587) while static snowballs stay resident, and its theme plays from its NES
// trace. These tests gate what the target adds: the stage under the camera, the hero walking, jumping
// and shooting, the music, and every video write outside the displayed lines. On the Master System
// the game steps on every frame (#1162); on the Game Gear a heavy step can still take two frames,
// never more. Each test also plays the Game Gear build (ADR 0013), whose LCD shows the 160x144 window
// of the same picture.
[LongRunning]
public sealed class MasterSystemFrostArenaTests
{
    private const string GameDirectory = "benchmarks/frost-arena";
    private const string StageMap = "benchmarks/frost-arena/assets/maps/stage1.tmx";

    // A camera step a player sees as smooth scrolling.
    private const int MaximumCameraStep = 3;

    // The most frames a game step takes: one on the Master System (#1162). On the Game Gear the
    // heaviest steps still run past a frame interrupt.
    private static int MaximumFramesPerStep(bool gameGear) => gameGear ? 2 : 1;

    private static readonly Lazy<MasterSystemCompileResult> FrostArena = new(() => CompileProject(GameDirectory));

    private static readonly Lazy<MasterSystemCompileResult> GameGearFrostArena = new(() => CompileProject(GameDirectory, profile: MasterSystemProfile.GameGear));

    /// <summary>
    /// Idle, walking right, walking left while jumping, and walking right while shooting: once the
    /// display is on, every frame shows the stage under the applied camera, writes video memory and
    /// registers only outside the displayed lines, and moves the camera by a few pixels at most; the
    /// game steps on every frame on the Master System and at least every two on the Game Gear, and
    /// its music is served on every step.
    /// </summary>
    [Theory]
    [InlineData(false, "idle")]
    [InlineData(false, "right")]
    [InlineData(false, "left", "a")]
    [InlineData(false, "right", "b")]
    [InlineData(true, "idle")]
    [InlineData(true, "right")]
    [InlineData(true, "left", "a")]
    [InlineData(true, "right", "b")]
    public void Frost_arena_shows_its_stage_and_plays(bool gameGear, params string[] held)
    {
        var compiled = Compiled(gameGear);
        var variables = Variables(compiled);
        var world = TiledWorld(StageMap, Profile(gameGear));
        var machine = NewMachine(compiled, gameGear);
        var displayed = 0;
        var settled = false;
        var framesThisStep = 0;
        var sinceMusic = 0;
        var steps = 0;
        (int X, int Y)? previousCamera = null;
        var startX = 0;
        var highest = int.MaxValue;
        var shot = false;
        var rightmostCamera = 0;
        var lives = -1;
        for (var frame = 1; frame <= 600; frame++)
        {
            machine.Held.Clear();
            if (displayed > 30)
            {
                machine.Held.UnionWith(held.Where(button => button != "idle").Select(PadButton));
            }

            var step = Step(machine, QuietLine);
            var context = $"{Profile(gameGear).Id} [{string.Join(",", held)}] frame {frame}";
            AssertSafe(step, context);
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            displayed++;
            if (displayed == 31)
            {
                startX = Word(machine, variables["game.hero.motion.x"]);
                lives = machine.Peek(variables["game.round.lives"]);
            }

            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, world, context);

            // The camera starts at (0, 0) and steps to where the game places it.
            settled |= camera == MasterSystemSampleObservation.RequestedCamera(machine, compiled);
            if (!settled)
            {
                continue;
            }

            if (previousCamera is { } previous)
            {
                Assert.True(
                    Math.Abs(camera.X - previous.X) <= MaximumCameraStep && Math.Abs(camera.Y - previous.Y) <= MaximumCameraStep,
                    $"{context}: the camera jumped from {previous} to {camera}");
            }

            previousCamera = camera;
            // The frame interrupt sets the frame flag and a step's frame wait clears it, so a step
            // that runs past an interrupt shows as two interrupts with no wait between them, and the
            // next frame shows the same step again. The first step after the camera settles started
            // before the frames counted here.
            foreach (var write in step.CpuWrites.Where(write => write.Address == Layout.Interrupts.FramePending))
            {
                if (write.Value == 0)
                {
                    steps++;
                    framesThisStep = 0;
                }
                else if (++framesThisStep > MaximumFramesPerStep(gameGear) && steps != 0)
                {
                    Assert.Fail($"{context}: a game step took {framesThisStep} frames");
                }
            }

            // A loop serves the music once, in the frame its step starts or the next.
            sinceMusic = step.MusicServices != 0 ? 0 : sinceMusic + 1;
            Assert.True(sinceMusic < 2, $"{context}: the music was not served for {sinceMusic} frames");
            highest = Math.Min(highest, Word(machine, variables["game.hero.motion.y"]));

            // Until the hero loses a life, the camera keeps it on the screen, the Game Gear's window
            // included. A respawn places the hero before the camera pans back to it.
            var heroX = (short)Word(machine, variables["game.hero.motion.x"]) - camera.X;
            if (machine.Peek(variables["game.round.lives"]) == lives)
            {
                Assert.True(heroX >= 0 && heroX <= Profile(gameGear).Capabilities.ScreenPixels.Width - 16, $"{context}: the hero is at screen x {heroX}");
            }

            rightmostCamera = Math.Max(rightmostCamera, camera.X);
            shot |= machine.Peek(variables["game.shots.slots[0].active"]) != 0 || machine.Peek(variables["game.shots.slots[1].active"]) != 0;
        }

        Assert.True(steps != 0, "the game never stepped");
        Assert.Equal(0, machine.ResetCount);
        var endX = Word(machine, variables["game.hero.motion.x"]);
        switch (held)
        {
            case ["right", ..]:
                Assert.True(endX > startX, $"the hero did not walk right: {startX} to {endX}");
                // The arena is one Master System screen wide; the Game Gear's window follows the hero.
                Assert.True(gameGear ? rightmostCamera > 0 : rightmostCamera == 0, $"the camera reached x {rightmostCamera}");
                break;
            case ["left", "a"]:
                Assert.True(endX < startX, $"the hero did not walk left: {startX} to {endX}");
                Assert.True(highest < Word(machine, variables["game.hero.motion.y"]) - 8, "the hero did not jump");
                break;
        }

        if (held is ["right", "b"])
        {
            Assert.True(shot, "the hero did not shoot");
        }
    }

    /// <summary>
    /// Random play, the buttons changing every few frames, climbs and runs across the arena: on the
    /// Game Gear the camera then steps on both axes at once, and its column and row share the VBlank
    /// with the streamed sprite tiles. Every frame writes video memory only outside the displayed
    /// lines.
    /// </summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void Frost_arena_random_play_writes_video_only_outside_the_picture(bool gameGear, int seed)
    {
        string[][] choices = [[], ["right"], ["left"], ["right", "a"], ["left", "a"], ["a"], ["right", "b"], ["left", "b"], ["b"]];
        var random = new Random(seed);
        var compiled = Compiled(gameGear);
        var machine = NewMachine(compiled, gameGear);
        string[] held = [];
        var cameras = new HashSet<(int X, int Y)>();
        for (var frame = 1; frame <= 4000; frame++)
        {
            if (frame % 12 == 0)
            {
                held = choices[random.Next(choices.Length)];
            }

            machine.Held.Clear();
            machine.Held.UnionWith(held.Select(PadButton));
            AssertSafe(Step(machine, QuietLine), $"{Profile(gameGear).Id} seed {seed} frame {frame}");
            cameras.Add(MasterSystemCameraTests.ShownCamera(machine, compiled, $"seed {seed} frame {frame}"));
        }

        Assert.Equal(0, machine.ResetCount);
        if (gameGear)
        {
            // The window followed the hero on both axes.
            Assert.True(cameras.Count > 40, $"the camera visited {cameras.Count} positions");
        }
    }

    private static MasterSystemProfile Profile(bool gameGear) => gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    private static MasterSystemCompileResult Compiled(bool gameGear) => gameGear ? GameGearFrostArena.Value : FrostArena.Value;
}
