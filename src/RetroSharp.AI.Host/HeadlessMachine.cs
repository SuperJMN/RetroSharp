namespace RetroSharp.AI.Host;

/// <summary>
/// A ROM on a target's test machine in this process, wired as the AI host and a player reach it: the console the host
/// reads and writes (<see cref="Console"/>), the host's clock, whose time passes only as the machine runs frames
/// (<see cref="Clock"/>), the player's hand on the RAM (<see cref="Player"/>) and the buttons held. The machine itself
/// is the one part a target gives: a RAM byte read and written by its CPU bus address, the held-button set, a frame run,
/// and, when the machine has them, a reader of its whole CPU bus and of the frame it shows. <c>RetroSharp.AI.Measure</c>
/// and the AI tests of every target drive a game through it.
/// </summary>
public sealed class HeadlessMachine
{
    private readonly Func<int, int> readRam;
    private readonly Action<int, int> writeRam;
    private readonly Action runFrame;
    private readonly Func<int, int>? readBus;
    private readonly Func<AIFrame>? readFrame;

    public HeadlessMachine(
        Func<int, int> readRam,
        Action<int, int> writeRam,
        ISet<string> held,
        Action runFrame,
        Func<int, int>? readBus = null,
        Func<AIFrame>? readFrame = null)
    {
        this.readRam = readRam;
        this.writeRam = writeRam;
        this.runFrame = runFrame;
        this.readBus = readBus;
        this.readFrame = readFrame;
        Held = held;
        Clock = new FrameSteppingClock(RunFrame);
    }

    /// <summary>The host's clock: each of its waits runs the machine's frames, as <see cref="Step"/> does.</summary>
    public FrameSteppingClock Clock { get; }

    /// <summary>The buttons held on the frames that run next, by the names the machine reads them by.</summary>
    public ISet<string> Held { get; }

    /// <summary>The frames run since power-on.</summary>
    public int Frames { get; private set; }

    /// <summary>What runs before every frame, whoever runs it: a step or one of the host's waits.</summary>
    public Action? BeforeFrame { get; set; }

    /// <summary>What runs after every frame, whoever runs it, as RetroArch answers its network commands between frames.</summary>
    public Action? AfterFrame { get; set; }

    /// <summary>Runs frames.</summary>
    public void Step(int frames) => Clock.Step(frames);

    /// <summary>The RAM byte at a CPU bus address.</summary>
    public int Read(int address) => readRam(address);

    /// <summary>Writes the RAM byte at a CPU bus address.</summary>
    public void Write(int address, int value) => writeRam(address, value);

    /// <summary>
    /// The console as a host reaches it: its RAM, and its whole CPU bus (<paramref name="bus"/>) and the frame it shows
    /// (<paramref name="frame"/>) when asked for and the machine has them; without them the console refuses, as
    /// RetroArch's cores for the Master System and the NES do. <paramref name="onHostWrite"/> runs after each write of
    /// the host.
    /// </summary>
    public HeadlessEmulatorTransport Console(bool bus = false, bool frame = false, Action? onHostWrite = null) =>
        new(readRam, writeRam, onHostWrite, bus ? readBus : null, frame ? readFrame : null);

    /// <summary>The player's hand on the RAM of the game <paramref name="manifest"/> describes.</summary>
    public GamePlayer Player(AIManifest manifest) =>
        new(manifest, address => (byte)Read(address), (address, value) => Write(address, value));

    private void RunFrame()
    {
        BeforeFrame?.Invoke();
        runFrame();
        Frames++;
        AfterFrame?.Invoke();
    }
}
