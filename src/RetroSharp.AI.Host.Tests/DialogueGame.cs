namespace RetroSharp.AI.Host.Tests;

using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// A game whose dialogue mailbox the tests write as the ROM does, with a runtime on a fake clock and the tools a client
/// calls.
/// </summary>
internal sealed class DialogueGame : IAsyncDisposable
{
    private const byte WaitingAI = 1;
    private const byte Said = 2;

    private readonly AIToolCatalog catalog;
    private readonly AIEventCursor cursor;

    private DialogueGame(AIHostRuntime runtime, InMemoryEmulatorTransport ram, FakeAIHostClock clock)
    {
        Runtime = runtime;
        Ram = ram;
        Clock = clock;
        catalog = new AIToolCatalog(runtime.Manifest, roleFilter: null, includeWaitEvent: false);
        cursor = runtime.CreateEventCursor();
        MoveTool = catalog.Tools.Single(tool => tool.Action?.Name == "MoveTo").Name;
    }

    public AIHostRuntime Runtime { get; }

    public InMemoryEmulatorTransport Ram { get; }

    public FakeAIHostClock Clock { get; }

    /// <summary>Advances both the host wall clock and the running game's tick at 60 Hz.</summary>
    public void Advance(TimeSpan time) => TestFixtures.Pass(Clock, Ram, time);

    public string MoveTool { get; }

    public byte ReqSeq { get; private set; }

    public byte RespSeq => Ram.ReadByte(TestFixtures.DlgRespSeqAddress);

    // The first row of the reply on show, as the ROM reads it.
    public string Row0 => TestFixtures.ReadAscii(Ram, TestFixtures.DlgRow0Address, 18).TrimEnd();

    public static async Task<DialogueGame> StartAsync(AIHostRuntimeOptions? options = null, AIManifest? manifest = null)
    {
        var ram = TestFixtures.CreateInitializedRam(tick: 100);
        var clock = new FakeAIHostClock();
        var runtime = new AIHostRuntime(
            manifest ?? TestFixtures.LoadEmberManifest(), ram, new EpisodicMemoryStore(clock: clock), Path.GetTempPath(), options, clock: clock);
        await runtime.ConnectAsync();
        return new DialogueGame(runtime, ram, clock);
    }

    // The ROM's request: kind, then reqSeq last.
    public void Request(byte kind, byte arg = 0)
    {
        Ram.WriteByte(TestFixtures.DlgStateAddress, WaitingAI);
        Ram.WriteByte(TestFixtures.DlgReqKindAddress, kind);
        Ram.WriteByte(TestFixtures.DlgReqArgAddress, arg);
        ReqSeq++;
        Ram.WriteByte(TestFixtures.DlgReqSeqAddress, ReqSeq);
    }

    // AIDialogue's Said request: the words in said0, which phrase they are, then the request.
    public void Say(string words, byte option)
    {
        var row = new byte[18];
        Encoding.ASCII.GetBytes(words).CopyTo(row, 0);
        Ram.WriteBytes(TestFixtures.DlgSaid0Address, row);
        Ram.WriteBytes(TestFixtures.DlgSaid1Address, new byte[18]);
        Ram.WriteByte(TestFixtures.DlgSaidOptionAddress, option);
        Request(Said, (byte)words.Length);
    }

    public async Task<JsonObject> CallAsync(string tool, JsonObject arguments) =>
        (await AIToolExecutor.ExecuteAsync(Runtime, cursor, catalog.FindTool(tool)!, arguments, catalog.FindTool)).Payload;

    public Task<AIToolOutcome> TryCallAsync(string tool, JsonObject arguments) =>
        AIToolExecutor.InvokeAsync(() => AIToolExecutor.ExecuteAsync(Runtime, cursor, catalog.FindTool(tool)!, arguments, catalog.FindTool));

    public Task<AIWaitEventResult> WaitAsync() =>
        Runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: true);

    // The wake-up's reason and the words of the request it leaves to the client.
    public async Task<(string Reason, string? Said)> WakeAsync()
    {
        var wake = await WaitAsync();
        return (wake.Reason, wake.Dialogue?.Said);
    }

    public ValueTask DisposeAsync() => Runtime.DisposeAsync();
}
