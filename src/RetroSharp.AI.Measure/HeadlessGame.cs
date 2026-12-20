namespace RetroSharp.AI.Measure;

using System.Net;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Mcp;
using RetroSharp.AI.Runner;
using RetroSharp.GameBoy.Testing;

/// <summary>
/// A Game Boy ROM with the AI host, as the service serves it to a handheld: the ROM runs headless in process on
/// <see cref="GameBoyTestCpu"/> (<see cref="PowerOn"/>), its whole bus readable as RetroArch with Gambatte gives it, and
/// the host, attached through its <see cref="HeadlessMachine"/>, is the console <c>handheld</c> of a service on loopback.
/// Time passes only as frames run: those the measurement plays, after each of which the host is served as the service's
/// background loop serves it, and those the host's own waits run (<see cref="HeadlessMachine.Clock"/>), among them the wait for
/// dialogue the runner keeps open beside a model's call, which runs frames for as long as the model thinks. The
/// player's side is here too: the buttons, the scene staged (<see cref="StageAsync"/>), which holds on every one of those
/// frames, and the keyboard typed on.
/// </summary>
public sealed class HeadlessGame : IAsyncDisposable
{
    private const string Token = "retrosharp-ai-measure";

    // A foe nearer the hero than this, on both axes, is put this far below him, out of a fight's reach.
    private const int FoeClearance = 72;

    // The host's heartbeat interval, 500 ms, in frames.
    private const int HeartbeatFrames = 30;

    private readonly HeadlessMachine machine;
    private readonly AIConsole console;
    private readonly McpHttpServer server;
    private AIManifest? manifest;
    private GamePlayer? player;
    private AIHostRuntime? runtime;

    // The scene staged and the fields held with it: put again before every frame.
    private (SightScene Scene, IReadOnlyList<SightField> Hold)? staged;

    // While the measurement runs a frame, which it serves the host after; otherwise a frame is one of the host's waits.
    private bool stepping;

    private HeadlessGame(HeadlessMachine machine, AIConsole console, McpHttpServer server, McpConsoleClient client)
    {
        this.machine = machine;
        this.console = console;
        this.server = server;
        Client = client;
        machine.BeforeFrame = HoldStaged;
        machine.AfterFrame = BeatInWaits;
    }

    /// <summary>The service's client, scoped to the companion's actions, as the runner plays through it.</summary>
    public McpConsoleClient Client { get; }

    private AIManifest Manifest => manifest ?? throw new MeasureException("The console serves no game yet.");

    private GamePlayer Player => player ?? throw new MeasureException("The console serves no game yet.");

    /// <summary>
    /// Powers <paramref name="rom"/> on with the host of the game bundle the catalog beside it holds
    /// (<c>&lt;rom&gt;.ai-catalog</c>), and serves it until the host recognizes the game.
    /// </summary>
    public static async Task<HeadlessGame> StartAsync(string rom, HttpClient http)
    {
        var catalog = rom + AIGameBundle.CatalogSuffix;
        if (!Directory.Exists(catalog))
        {
            throw new FileNotFoundException($"No game bundle beside the ROM: '{catalog}' does not exist. Build the ROM with the AI SDK.");
        }

        var (_, machine) = PowerOn(File.ReadAllBytes(rom));
        var games = new McpGameRegistry(catalog, AIGameCatalog.Load(catalog));
        var console = new AIConsole(
            games.Catalog,
            machine.Console(bus: true),
            (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root, clock: machine.Clock));
        var server = new McpHttpServer(
            new IPEndPoint(IPAddress.Loopback, 0),
            [new McpServiceUser("owner", Token, games, new Dictionary<string, AIConsole> { ["handheld"] = console })]);
        var endpoint = new Uri(await server.StartAsync(), "consoles/handheld/mcp?role=CompanionActions");
        var game = new HeadlessGame(machine, console, server, new McpHttpConsoleClient(http, endpoint, Token));
        for (var frame = 0; game.runtime is null; frame++)
        {
            if (frame == 600)
            {
                throw new MeasureException($"The host recognized no game of '{catalog}' in {frame} frames.");
            }

            machine.Step(1);
            if ((await console.GameAsync())?.Runtime is { } served)
            {
                (game.manifest, game.runtime) = (served.Manifest, served);
                game.player = machine.Player(served.Manifest);
            }
        }

        await game.StepAsync(60);
        return game;
    }

    /// <summary>
    /// The Game Boy test machine an AI game runs on headless, powered on with <paramref name="rom"/> and, when given, the
    /// cartridge's battery-backed RAM: its LY and its VRAM writes as the hardware times them, its whole bus readable.
    /// </summary>
    public static (GameBoyTestCpu Cpu, HeadlessMachine Machine) PowerOn(byte[] rom, byte[]? battery = null)
    {
        var cpu = new GameBoyTestCpu(rom, battery) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        return (cpu, new HeadlessMachine(
            address => cpu.Wram((ushort)address),
            (address, value) => cpu.SetWram((ushort)address, (byte)value),
            cpu.Held,
            () => cpu.RunPhysicalFrame(),
            address => cpu.Peek((ushort)address)));
    }

    /// <summary>Runs frames, each a frame of the host's time, serving the host after each one.</summary>
    public async Task StepAsync(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            stepping = true;
            try
            {
                machine.Step(1);
            }
            finally
            {
                stepping = false;
            }

            await runtime!.ServeFrameAsync();
        }
    }

    /// <summary>Holds a button for two frames, then lets it go and runs <paramref name="settle"/> frames.</summary>
    public async Task PressAsync(string button, int settle = 4)
    {
        machine.Held.Add(button);
        await StepAsync(2);
        machine.Held.Remove(button);
        await StepAsync(settle);
    }

    /// <summary>The state of the dialogue box: one of the manifest's codes (<see cref="Dialogue"/>).</summary>
    public byte DialogueState => (byte)machine.Read(Manifest.Ui!.Dialogue!.Fields.State);

    public AIDialogueStateCodes Dialogue => Manifest.Ui!.Dialogue!.States;

    /// <summary>Runs frames until the dialogue box is in one of <paramref name="states"/>; false after <paramref name="frames"/>.</summary>
    public async Task<bool> StepUntilAsync(int frames, params byte[] states)
    {
        for (var frame = 0; !states.Contains(DialogueState); frame++)
        {
            if (frame == frames)
            {
                return false;
            }

            await StepAsync(1);
        }

        return true;
    }

    /// <summary>The room the hero is in, by its scene's name.</summary>
    public string Room => Player.Room;

    /// <summary>False while the staged scene's foe has no live slot in the hero's room; true for a scene with no foe.</summary>
    public bool FoeStaged { get; private set; }

    // Walks through the fewest of the scenes' doors that lead from the hero's room to another; the scene staged holds no
    // more.
    private async Task GoToAsync(string room, SightScenes scenes)
    {
        staged = null;
        foreach (var door in Route(Room, room, scenes.Doors))
        {
            Player.PlaceHero(door.X, door.Y, door.Walk);
            for (var frame = 0; Room != door.To; frame++)
            {
                if (frame == 600)
                {
                    throw new MeasureException($"Walking {door.Walk} from ({door.X}, {door.Y}) did not lead from {door.From} to {door.To}.");
                }

                Hold(scenes.Hold);
                var step = Player.DoorStep(door.X, door.Y, door.Walk.ToLowerInvariant());
                machine.Held.Add(step);
                await StepAsync(1);
                machine.Held.Remove(step);
            }

            await StepAsync(30);
        }
    }

    // The fewest doors that lead from a room to another, found breadth first: none from a room to itself.
    private static List<SightDoor> Route(string from, string to, IReadOnlyList<SightDoor> doors)
    {
        var reached = new Dictionary<string, SightDoor?> { [from] = null };
        var rooms = new Queue<string>([from]);
        while (!reached.ContainsKey(to) && rooms.TryDequeue(out var room))
        {
            foreach (var door in doors.Where(each => each.From == room && !reached.ContainsKey(each.To)))
            {
                reached[door.To] = door;
                rooms.Enqueue(door.To);
            }
        }

        if (!reached.ContainsKey(to))
        {
            throw new MeasureException($"No door of the scenes leads from {from} to {to}.");
        }

        var route = new List<SightDoor>();
        for (var room = to; reached[room] is { } door; room = door.From)
        {
            route.Insert(0, door);
        }

        return route;
    }

    /// <summary>
    /// Stages a scene: the hero walks through the scenes' doors to its room and the companion's tool brings her behind
    /// him; then the hero at the scene's place, its foe in front of him, the other foes of his room near him away and the
    /// scenes' fields at their values, now and before every frame the console runs from here on, whoever asks for the
    /// frame, until another scene is staged.
    /// </summary>
    public async Task StageAsync(SightScene scene, SightScenes scenes)
    {
        await GoToAsync(scene.Room, scenes);
        var (dx, dy) = Direction(scene.Facing);
        var teleport = await Client.CallToolAsync(
            scenes.Teleport,
            new JsonObject { ["room"] = scene.Room, ["targetX"] = scene.X - (dx * 24), ["targetY"] = scene.Y - (dy * 24) });
        if (teleport.IsError)
        {
            throw new MeasureException($"{scene.Name}: {scenes.Teleport} failed: {teleport.Payload.ToJsonString()}");
        }

        staged = (scene, scenes.Hold);
        FoeStaged = Place(scene, scenes.Hold);
    }

    // Puts the hero at the scene's place, the scene's foe in front of him and the other foes of his room near him away,
    // and the fields at their values. False while the scene's foe has no live slot in the room.
    private bool Place(SightScene scene, IReadOnlyList<SightField> hold)
    {
        Player.PlaceHero(scene.X, scene.Y, scene.Facing);
        Hold(hold);
        var (dx, dy) = Direction(scene.Facing);
        var foePlaced = scene.Foe is null;
        foreach (var (actor, slot) in Player.LiveActors().ToList())
        {
            var (x, y) = Player.At(actor, slot);
            if (!foePlaced && actor.Name == scene.Foe!.Name)
            {
                Player.Put(actor, slot, scene.X + (dx * scene.Foe.Ahead), scene.Y + (dy * scene.Foe.Ahead));
                foePlaced = true;
            }
            else if (Math.Abs(x - scene.X) < FoeClearance && Math.Abs(y - scene.Y) < FoeClearance)
            {
                Player.Put(actor, slot, scene.X, scene.Y + FoeClearance);
            }
        }

        return foePlaced;
    }

    /// <summary>Types text on AIDialogue's keyboard from its first key.</summary>
    public async Task TypeAsync(string text)
    {
        foreach (var button in GamePlayer.KeyboardPresses((0, 0), text))
        {
            await PressAsync(button, settle: 2);
        }
    }

    /// <summary>A step of a facing (Up, Down, Left, Right).</summary>
    public static (int X, int Y) Direction(string facing) => AIPerceivedFacing.Directions.TryGetValue(facing, out var step)
        ? step
        : throw new MeasureException($"No facing '{facing}': {string.Join(", ", AIPerceivedFacing.Directions.Keys)}.");

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await server.DisposeAsync();
        await console.DisposeAsync();
    }

    // Before every frame: the scene staged.
    private void HoldStaged()
    {
        if (staged is { } held)
        {
            FoeStaged = Place(held.Scene, held.Hold);
        }
    }

    // After every frame: in the host's own waits, which run the frames themselves, the host's heartbeat every
    // HeartbeatFrames, as the service's background loop beats it beside a wait; the frames the measurement runs are
    // served, and so beaten, by the host after each one.
    private void BeatInWaits()
    {
        if (!stepping && manifest is not null && machine.Frames % HeartbeatFrames == 0)
        {
            var heartbeat = Manifest.Protocol.Fields.HostHeartbeat;
            machine.Write(heartbeat, unchecked((byte)(machine.Read(heartbeat) + 1)));
        }
    }

    private void Hold(IReadOnlyList<SightField> hold)
    {
        foreach (var field in hold)
        {
            Player.Set(field.Field, field.Value);
        }
    }
}
