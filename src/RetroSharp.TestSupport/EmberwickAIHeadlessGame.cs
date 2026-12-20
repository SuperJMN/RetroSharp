namespace RetroSharp.TestSupport;

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;
using Xunit;

/// <summary>
/// The ROM of <c>samples/emberwick-ai</c> on a target's test machine (<see cref="Machine"/>), and the host attached to
/// it: a console that gives its RAM only, as RetroArch's cores for the Master System and the NES do, and, when asked,
/// its screen too: the frame, as RetroArch's AI Service posts it (#4465), or the CPU bus on the Game Boy (#4459).
/// </summary>
internal sealed class EmberwickAIHeadlessGame : IAsyncDisposable
{
    private const string SampleDirectory = "samples/emberwick-ai";

    private static readonly ConcurrentDictionary<string, Lazy<(TargetBuild Build, AIGameBundle Bundle)>> Builds = new(StringComparer.Ordinal);

    private readonly ITargetUnderTest target;

    private EmberwickAIHeadlessGame(ITargetUnderTest target, ProgramRun run, AIGameBundle bundle, bool givesFrame, Func<AIFrame, AIFrame>? cropFrame)
    {
        this.target = target;
        Run = run;
        Machine = run.Headless(cropFrame is null ? Frame : () => cropFrame(Frame()));
        Runtime = new AIHostRuntime(
            bundle.Manifest, Machine.Console(bus: givesFrame, frame: givesFrame), new EpisodicMemoryStore(clock: Machine.Clock), bundle.Root, clock: Machine.Clock);
        Player = Machine.Player(bundle.Manifest);
    }

    public ProgramRun Run { get; }

    // The target's test machine the ROM runs on, as the host and the player reach it.
    private HeadlessMachine Machine { get; }

    /// <summary>The hero and the game's fields, by what the manifest says of them, as the measurement plays them.</summary>
    public GamePlayer Player { get; }

    public AIHostRuntime Runtime { get; }

    /// <summary>The sample's build for <paramref name="target"/> and its bundle, built once.</summary>
    public static (TargetBuild Build, AIGameBundle Bundle) Build(ITargetUnderTest target) =>
        Builds.GetOrAdd(target.Id, _ => new Lazy<(TargetBuild, AIGameBundle)>(() =>
        {
            var directory = TestRepository.Directory(SampleDirectory);
            var libraries = SdkLibraryRegistry.FromDirectories(
            [
                TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                TestRepository.Directory("sdk/RetroSharp.AI"),
            ]);
            var plugins = Portable2DTestLibrary.WithPortable2D(new SdkPluginRegistry([AIPlugin.Create()]));
            var build = target.Build(
                File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
                baseDirectory: directory,
                libraries: libraries,
                plugins: plugins,
                romFileName: $"emberwick-ai.{target.Id}");
            return (build, AIBuiltGame.Bundle(build));
        })).Value;

    public static async Task<EmberwickAIHeadlessGame> StartAsync(ITargetUnderTest target, bool givesFrame = false, Func<AIFrame, AIFrame>? cropFrame = null)
    {
        var (build, bundle) = Build(target);
        var game = new EmberwickAIHeadlessGame(target, target.Run(build), bundle, givesFrame, cropFrame);
        game.Machine.Step(40);
        for (var waited = 0; waited < 240 && (game.Run.ByteAt(bundle.Manifest.Protocol.MailboxAddress) != bundle.Manifest.Protocol.Magic || !game.Run.DisplayOn); waited++)
        {
            game.Machine.Step(1);
        }

        Assert.True(
            game.Run.ByteAt(bundle.Manifest.Protocol.MailboxAddress) == bundle.Manifest.Protocol.Magic && game.Run.DisplayOn,
            $"Overworld did not finish boot activation and initialize mailbox magic 0x{bundle.Manifest.Protocol.Magic:X2} within {game.Machine.Frames} frames.");

        await game.Runtime.ConnectAsync();
        await game.StepAsync(4);
        return game;
    }

    /// <summary>The frame the machine shows now, each pixel of the target's screen.</summary>
    public AIFrame Frame() => Frame(target, Run);

    /// <summary>The frame <paramref name="run"/>'s machine shows now, each pixel of the target's screen.</summary>
    public static AIFrame Frame(ITargetUnderTest target, ProgramRun run) => new(
        target.ScreenWidth,
        target.ScreenHeight,
        [.. from y in Enumerable.Range(0, target.ScreenHeight) from x in Enumerable.Range(0, target.ScreenWidth) select run.ScreenRgb(x, y) & 0xFFFFFF]);

    // The colours of the scene's pixels a picture shows, one per pixel of the scene, row by row.
    public static uint[] Colors(AIScreenView picture) =>
        [.. from y in Enumerable.Range(0, picture.Height / picture.Scale)
            from x in Enumerable.Range(0, picture.Width / picture.Scale)
            select picture.Palette[picture.Pixels[(y * picture.Scale * picture.Width) + (x * picture.Scale)]]];

    // Holds a button for some frames, the host serving the game after each.
    public async Task HoldAsync(string button, int frames)
    {
        Machine.Held.Add(button);
        await StepAsync(frames);
        Machine.Held.Remove(button);
    }

    // Walks the hero to a place, a pixel a frame: down or up first, then across. A pixel from the end of each way, it lets a
    // frame pass with no button before the last step: the Game Gear moves the hero a frame after the press, so one more
    // press would take him past the place, and the next way would then start a pixel off it.
    public async Task WalkToAsync(int x, int y)
    {
        var settled = false;
        for (var frame = 0; Player.Hero != (x, y); frame++)
        {
            Assert.True(frame < 1200, $"Walking to ({x}, {y}), the hero stopped at {Player.Hero}.");
            var (heroX, heroY) = Player.Hero;
            if ((heroY != y ? Math.Abs(heroY - y) : Math.Abs(heroX - x)) == 1 && !settled)
            {
                settled = true;
                await StepAsync(1);
                continue;
            }

            settled = false;
            await HoldAsync(heroY != y ? (heroY > y ? "up" : "down") : (heroX > x ? "left" : "right"), 1);
        }
    }

    // Walks the hero the way given until he is in the room named, by its scene, and the room has come in.
    public async Task WalkIntoDoorAsync(string toward, string room)
    {
        for (var frame = 0; Player.Room != room; frame++)
        {
            Assert.True(frame < 120, $"Walking {toward} into the door to {room}, the hero stopped at {Player.Hero}.");
            await HoldAsync(toward, 1);
        }

        await StepAsync(30);
    }

    // Runs frames, the host serving the game after each, as a connected host does.
    public async Task StepAsync(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            Machine.Step(1);
            await Runtime.ServiceStepAsync();
        }
    }

    public async Task<JsonObject> CallToolAsync(string tool, JsonObject arguments)
    {
        var catalog = new AIToolCatalog(Runtime.Manifest);
        var outcome = await AIToolExecutor.ExecuteAsync(Runtime, Runtime.CreateEventCursor(), catalog.FindTool(tool)!, arguments, catalog.FindTool);
        Assert.False(outcome.IsError, outcome.Payload.ToJsonString());
        return outcome.Payload;
    }

    public ValueTask DisposeAsync() => Runtime.DisposeAsync();
}
