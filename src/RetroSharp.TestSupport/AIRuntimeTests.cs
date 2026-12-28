namespace RetroSharp.TestSupport;

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Mcp;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Cross-target runtime tests for <c>sdk/RetroSharp.AI</c> and <c>src/RetroSharp.Sdk.Plugins.AI</c> (#4213):
/// SPSC mailbox startup header, monotonic tick, unwritten-but-read host heartbeat pinning, timeout,
/// <c>IAIActor</c> dispatch (including signed/unsigned byte, word, bool, byte-enum, and wide/negative enum
/// parameters), <c>busy: true</c> rejection, invalid action rejection, and 8-slot event ring wrap without
/// resets or adjacent-RAM corruption. Each target project derives a sealed class naming its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class AIRuntimeTests
{
    private const string RuntimeProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        enum Spell
        {
            None = 0,
            Heal = 1,
            Spark = 2
        }

        enum Mood
        {
            Angry = -1,
            Calm = 0,
            Fierce = 300
        }

        enum Code
        {
            Base = 300,
            Max = 500
        }

        enum AIEvent
        {
            None = 0,
            Step = 1,
            Alert = 2
        }

        struct GameContext
        {
            u8 outU8;
            i8 outI8;
            u16 outU16;
            i16 outI16;
            u8 outBool;
            u8 outSpell;
            i16 outMood;
            u16 outCode;
            u8 invokeCount;
            u8 busyFlag;
            u8 emitBurst;
            u8 observedConnected;
        }

        struct BotActor : IAIActor
        {
            void Apply(ref GameContext ctx, u8 a, i8 b, u16 c, i16 d, bool flag, Spell spell, Mood mood, Code code)
            {
                ctx.outU8 = a;
                ctx.outI8 = b;
                ctx.outU16 = c;
                ctx.outI16 = d;
                ctx.outBool = flag ? 1 : 0;
                ctx.outSpell = (u8)spell;
                ctx.outMood = (i16)mood;
                ctx.outCode = (u16)code;
                ctx.invokeCount = (u8)(ctx.invokeCount + 1);
            }

            static void Ping(ref GameContext ctx, u8 value)
            {
                ctx.outU8 = value;
                ctx.invokeCount = (u8)(ctx.invokeCount + 1);
            }
        }

        static class Probe
        {
            static GameContext ctx;
        }

        void Main()
        {
            Video.Init();
            Video.Present();
            AI.Expose("ctx", Probe.ctx);

            while (true)
            {
                AI.Poll(ref Probe.ctx, busy: Probe.ctx.busyFlag != 0);
                Probe.ctx.observedConnected = AI.IsConnected() ? 1 : 0;
                if (Probe.ctx.emitBurst != 0)
                {
                    u8 count = Probe.ctx.emitBurst;
                    Probe.ctx.emitBurst = 0;
                    for (u8 i in 0..count)
                    {
                        AI.Emit(AIEvent.Step, i, (u8)(i + 10));
                    }
                }

                Video.WaitVBlank();
            }
        }
        """;

    private const string EmberwickFontCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>";

    // The dialogue's probe: a 1-row HUD, "HP 3", which the box covers (#4284).
    private const string DialogueProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        struct ProbeCtx
        {
            u8 openTalk;
            u8 openProactive;
            u8 openSign;
            u8 closeSign;
            u8 lastEvent;
            u8 eventCount;
            u8 openResult;
            u8 proactiveOpenResult;
            u8 gameplayTicks;
            u8 ringBurst;
        }

        enum AIEvent
        {
            None = 0,
            Rang = 1
        }

        struct Bell : IAIActor
        {
            static void Talk(ref ProbeCtx ctx, u8 speaker)
            {
                ctx.openTalk = speaker;
            }

            static void Ring(ref ProbeCtx ctx, u8 count)
            {
                ctx.ringBurst = count;
            }
        }

        static class Probe
        {
            static ProbeCtx ctx;
        }

        void Main()
        {
            Video.Init();
            AI.Expose("ctx", Probe.ctx);
            Hud.Print(Ui, 1, 0, "HP 3");

            while (true)
            {
                Input.Poll();
                AI.Poll(ref Probe.ctx);

                if (Probe.ctx.ringBurst != 0)
                {
                    u8 count = Probe.ctx.ringBurst;
                    Probe.ctx.ringBurst = 0;
                    for (u8 i in 0..count)
                    {
                        AI.Emit(AIEvent.Rang, i, (u8)(i + 10));
                    }
                }

                if (Probe.ctx.closeSign != 0)
                {
                    Probe.ctx.closeSign = 0;
                    Scene.Uncover();
                }

                if (Probe.ctx.openSign != 0)
                {
                    Probe.ctx.openSign = 0;
                    Scene.Cover(rows: 2);
                    if (Scene.IsCovered())
                    {
                        Text.Print(Ui, AIDialogue.Left, Viewport.Height / 8 - 2, "SIGN POST");
                    }
                }

                if (AIDialogue.IsOpen())
                {
                    AIDialogueEvent ev = AIDialogue.Update(Ui);
                    if (ev != AIDialogueEvent.None)
                    {
                        Probe.ctx.lastEvent = (u8)ev;
                        Probe.ctx.eventCount = (u8)(Probe.ctx.eventCount + 1);
                    }
                }
                else
                {
                    if (Probe.ctx.openTalk != 0)
                    {
                        u8 speaker = Probe.ctx.openTalk;
                        Probe.ctx.openTalk = 0;
                        Probe.ctx.openResult = AIDialogue.Open(Ui, speaker) ? 1 : 0;
                    }
                    else if (Probe.ctx.openProactive != 0)
                    {
                        Probe.ctx.openProactive = 0;
                        Probe.ctx.proactiveOpenResult = AIDialogue.OpenProactive(Ui) ? 1 : 0;
                    }

                    if (!Scene.IsCovered())
                    {
                        Probe.ctx.gameplayTicks = (u8)(Probe.ctx.gameplayTicks + 1);
                    }
                }

                Video.WaitVBlank();
            }
        }
        """;

    // The bark's probe: a 2-row HUD, "HP 3" and the bark's row below it, and no dialogue.
    private const string BarkProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        struct ProbeCtx
        {
            u8 gameplayTicks;
            u8 busyFlag;
        }

        static class Probe
        {
            static ProbeCtx ctx;
        }

        void Main()
        {
            Video.Init();
            AI.Expose("ctx", Probe.ctx);
            Hud.Print(Ui, 1, 0, "HP 3");

            while (true)
            {
                Input.Poll();
                AI.Poll(ref Probe.ctx, busy: Probe.ctx.busyFlag != 0);
                AIBark.Update<1>(Ui);
                Probe.ctx.gameplayTicks = (u8)(Probe.ctx.gameplayTicks + 1);
                Video.WaitVBlank();
            }
        }
        """;

    // Combined probe: a 2-row HUD ("HP 3" on row 0, AIBark on row 1) with AIDialogue covering both HUD rows (#4298).
    private const string DialogueAndBarkProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        struct ProbeCtx
        {
            u8 openTalk;
            u8 lastEvent;
        }

        static class Probe
        {
            static ProbeCtx ctx;
        }

        void Main()
        {
            Video.Init();
            AI.Expose("ctx", Probe.ctx);
            Hud.Print(Ui, 1, 0, "HP 3");

            while (true)
            {
                Input.Poll();
                AI.Poll(ref Probe.ctx);
                AIBark.Update<1>(Ui);

                if (AIDialogue.IsOpen())
                {
                    AIDialogueEvent ev = AIDialogue.Update(Ui);
                    if (ev != AIDialogueEvent.None)
                    {
                        Probe.ctx.lastEvent = (u8)ev;
                    }
                }
                else if (Probe.ctx.openTalk != 0)
                {
                    u8 speaker = Probe.ctx.openTalk;
                    Probe.ctx.openTalk = 0;
                    AIDialogue.Open(Ui, speaker);
                }

                Video.WaitVBlank();
            }
        }
        """;

    private static readonly ConcurrentDictionary<string, Lazy<TargetBuild>> CompiledProbes = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<TargetBuild>> CompiledUiProbes = new(StringComparer.Ordinal);

    internal abstract ITargetUnderTest Target { get; }

    private protected TargetBuild RuntimeProbeBuild =>
        CompiledProbes.GetOrAdd(Target.Id, _ => new Lazy<TargetBuild>(() => BuildAI(RuntimeProbeProgram))).Value;

    private TargetBuild DialogueProbeBuild =>
        CompiledUiProbes.GetOrAdd($"{Target.Id}:dialogue", _ => new Lazy<TargetBuild>(() => BuildUiProbe(DialogueProbeProgram))).Value;

    private TargetBuild BarkProbeBuild =>
        CompiledUiProbes.GetOrAdd($"{Target.Id}:bark", _ => new Lazy<TargetBuild>(() => BuildUiProbe(BarkProbeProgram))).Value;

    private TargetBuild DialogueAndBarkProbeBuild =>
        CompiledUiProbes.GetOrAdd($"{Target.Id}:dialogue-and-bark", _ => new Lazy<TargetBuild>(() => BuildUiProbe(DialogueAndBarkProbeProgram))).Value;

    /// <summary>The first screen column the probe's text shows on: the Master System hides its leftmost column.</summary>
    private int TextLeftColumn => Target.Id == "sms" ? 2 : 1;

    /// <summary>Characters per dialogue or bark row: full width between one-cell margins (18 GB/GG, 29 SMS, 30 NES).</summary>
    private int ExpectedCols => (Target.ScreenWidth / 8) - TextLeftColumn - 1;

    /// <summary>
    /// The screen rows above the dialogue probe's 1-row HUD, without the row the NES crops off.
    /// </summary>
    private int PlayfieldRows => (Target.ScreenHeight / 8) - 1 - (Target.Id == "nes" ? 1 : 0);

    /// <summary>AIDialogue's box: six rows on every target, the last the HUD's row, which it covers (#4284).</summary>
    private int DialogueTop => PlayfieldRows + 1 - 6;

    /// <summary>The frames a cover's text takes to reach the screen: the NES drains fewer cells a frame (8/frame for up to 30x6).</summary>
    private int CoverSettleFrames => Target.Id == "nes" ? 58 : 20;

    /// <summary>
    /// The frames a wait for the next window of a scrolling text allows: past the longest hold of any target, a first
    /// window's 8 frames a character of at most 30 (#4607).
    /// </summary>
    private const int MarqueeWaitFrames = 256;

    [Fact]
    public void Mailbox_header_tick_and_heartbeat_pinning_work_on_emulated_hardware()
    {
        var build = RuntimeProbeBuild;
        using var doc = JsonDocument.Parse(AIBuiltGame.ManifestJson(build));
        var manifest = doc.RootElement;
        var protocol = manifest.GetProperty("protocol");
        var fields = protocol.GetProperty("fields");
        var expectedBuildId = (ushort)protocol.GetProperty("buildId").GetInt32();
        var magicAddr = fields.GetProperty("magic").GetUInt16();
        var versionAddr = fields.GetProperty("protocolVersion").GetUInt16();
        var buildIdAddr = fields.GetProperty("buildId").GetUInt16();
        var tickAddr = fields.GetProperty("tick").GetUInt16();
        var connectedAddr = fields.GetProperty("connected").GetUInt16();
        var heartbeatAddr = fields.GetProperty("hostHeartbeat").GetUInt16();

        var ctxFields = manifest.GetProperty("resources").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "ctx")
            .GetProperty("storage").GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("storage").GetProperty("address").GetUInt16());
        var observedConnectedAddr = ctxFields["observedConnected"];

        var run = Target.Run(build);
        var frame = 0;
        void Advance(int delta)
        {
            frame += delta;
            run.RunFrames(frame);
        }

        while (!run.DisplayOn && frame < 30)
        {
            Advance(1);
        }

        Assert.True(run.DisplayOn);
        Advance(5);

        Assert.Equal(0, run.Resets);
        Assert.Equal(0xA1, run.ByteAt(magicAddr));
        Assert.Equal(1, run.ByteAt(versionAddr));
        Assert.Equal(expectedBuildId, ReadU16(run, buildIdAddr));

        var tick1 = ReadU16(run, tickAddr);
        Assert.True(tick1 > 0);
        Advance(3);
        var tick2 = ReadU16(run, tickAddr);
        Assert.True(tick2 > tick1);

        // Unwritten hostHeartbeat keeps AI.IsConnected() false
        Assert.Equal(0, run.ByteAt(connectedAddr));
        Assert.Equal(0, run.ByteAt(observedConnectedAddr));

        // Incrementing hostHeartbeat flips connected -> true (never folded / branch-pruned)
        run.SetByteAt(heartbeatAddr, 1);
        Advance(2);
        Assert.Equal(1, run.ByteAt(connectedAddr));
        Assert.Equal(1, run.ByteAt(observedConnectedAddr));

        // Without further heartbeat updates, timeout (180 frames) returns connected -> false
        Advance(185);
        Assert.Equal(0, run.ByteAt(connectedAddr));
        Assert.Equal(0, run.ByteAt(observedConnectedAddr));
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Runtime_command_dispatch_busy_rejection_and_event_ring_wrap_cleanly()
    {
        var build = RuntimeProbeBuild;
        using var doc = JsonDocument.Parse(AIBuiltGame.ManifestJson(build));
        var manifest = doc.RootElement;
        var protocol = manifest.GetProperty("protocol");
        var mailboxAddress = protocol.GetProperty("mailboxAddress").GetUInt16();
        var mailboxSize = protocol.GetProperty("mailboxSize").GetInt32();
        var region = manifest.GetProperty("addressSpace").GetProperty("regions")[0];
        var regionStart = region.GetProperty("busStart").GetInt32();
        var regionEnd = regionStart + region.GetProperty("size").GetInt32();

        var fields = protocol.GetProperty("fields");
        var connectedAddr = fields.GetProperty("connected").GetUInt16();
        var heartbeatAddr = fields.GetProperty("hostHeartbeat").GetUInt16();
        var cmdSeqAddr = fields.GetProperty("cmdSeq").GetUInt16();
        var appliedCmdSeqAddr = fields.GetProperty("appliedCmdSeq").GetUInt16();
        var cmdResultAddr = fields.GetProperty("cmdResult").GetUInt16();
        var cmdActionIdAddr = fields.GetProperty("cmdActionId").GetUInt16();
        var cmdArgsBase = fields.GetProperty("cmdArgsBase").GetUInt16();
        var eventHeadAddr = fields.GetProperty("eventHead").GetUInt16();
        var eventBufferAddr = fields.GetProperty("eventBuffer").GetUInt16();

        var ctxFields = manifest.GetProperty("resources").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "ctx")
            .GetProperty("storage").GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("storage").GetProperty("address").GetUInt16());

        var tools = manifest.GetProperty("actors").EnumerateArray().Single()
            .GetProperty("tools").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!);
        var applyId = (byte)tools["Apply"].GetProperty("actionId").GetInt32();
        var pingId = (byte)tools["Ping"].GetProperty("actionId").GetInt32();

        var run = Target.Run(build);
        var frame = 0;
        void Advance(int delta)
        {
            frame += delta;
            run.RunFrames(frame);
        }

        while (!run.DisplayOn && frame < 30)
        {
            Advance(1);
        }

        Assert.True(run.DisplayOn);
        Advance(4);

        // Disconnected command must be skipped
        run.SetByteAt(cmdArgsBase, 77);
        run.SetByteAt(cmdActionIdAddr, pingId);
        run.SetByteAt(cmdSeqAddr, 1);
        Advance(3);
        Assert.Equal(0, run.ByteAt(connectedAddr));
        Assert.Equal(0, run.ByteAt(appliedCmdSeqAddr));
        Assert.Equal(0, run.ByteAt(ctxFields["invokeCount"]));

        // Connect host; pending cmdSeq=1 now runs Ping(77)
        run.SetByteAt(heartbeatAddr, 1);
        Advance(2);
        Assert.Equal(1, run.ByteAt(connectedAddr));
        Assert.Equal(1, run.ByteAt(appliedCmdSeqAddr));
        Assert.Equal(1, run.ByteAt(cmdResultAddr));
        Assert.Equal(77, run.ByteAt(ctxFields["outU8"]));
        Assert.Equal(1, run.ByteAt(ctxFields["invokeCount"]));

        // Dispatch Apply(a=200, b=-42, c=0xBEEF, d=-1234, flag=true, spell=Spark(2), mood=Angry(-1), code=Max(500))
        run.SetByteAt(cmdArgsBase, 200);
        run.SetByteAt(cmdArgsBase + 1, unchecked((byte)(sbyte)-42));
        WriteU16(run, cmdArgsBase + 2, 0xBEEF);
        WriteU16(run, cmdArgsBase + 4, unchecked((ushort)(short)-1234));
        run.SetByteAt(cmdArgsBase + 6, 1);
        run.SetByteAt(cmdArgsBase + 7, 2);
        WriteU16(run, cmdArgsBase + 8, unchecked((ushort)(short)-1)); // Mood.Angry (-1, i16-backed enum)
        WriteU16(run, cmdArgsBase + 10, 500); // Code.Max (500, u16-backed enum)
        run.SetByteAt(cmdActionIdAddr, applyId);
        run.SetByteAt(cmdSeqAddr, 2);
        Advance(2);

        Assert.Equal(2, run.ByteAt(appliedCmdSeqAddr));
        Assert.Equal(1, run.ByteAt(cmdResultAddr));
        Assert.Equal(200, run.ByteAt(ctxFields["outU8"]));
        Assert.Equal((sbyte)-42, unchecked((sbyte)run.ByteAt(ctxFields["outI8"])));
        Assert.Equal(0xBEEF, ReadU16(run, ctxFields["outU16"]));
        Assert.Equal((short)-1234, unchecked((short)ReadU16(run, ctxFields["outI16"])));
        Assert.Equal(1, run.ByteAt(ctxFields["outBool"]));
        Assert.Equal(2, run.ByteAt(ctxFields["outSpell"]));
        Assert.Equal((short)-1, unchecked((short)ReadU16(run, ctxFields["outMood"])));
        Assert.Equal((ushort)500, ReadU16(run, ctxFields["outCode"]));
        Assert.Equal(2, run.ByteAt(ctxFields["invokeCount"]));

        // Busy rejection: busyFlag = 1 -> command skipped, cmdResult = RejectedBusy (2)
        run.SetByteAt(ctxFields["busyFlag"], 1);
        run.SetByteAt(cmdArgsBase, 99);
        run.SetByteAt(cmdActionIdAddr, pingId);
        run.SetByteAt(cmdSeqAddr, 3);
        Advance(2);

        Assert.Equal(3, run.ByteAt(appliedCmdSeqAddr));
        Assert.Equal(2, run.ByteAt(cmdResultAddr));
        Assert.Equal(200, run.ByteAt(ctxFields["outU8"]));
        Assert.Equal(2, run.ByteAt(ctxFields["invokeCount"]));

        // Invalid actionId -> RejectedInvalid (3)
        run.SetByteAt(ctxFields["busyFlag"], 0);
        run.SetByteAt(cmdActionIdAddr, 99);
        run.SetByteAt(cmdSeqAddr, 4);
        Advance(2);
        Assert.Equal(4, run.ByteAt(appliedCmdSeqAddr));
        Assert.Equal(3, run.ByteAt(cmdResultAddr));
        Assert.Equal(2, run.ByteAt(ctxFields["invokeCount"]));

        // Snapshot the byte immediately outside the contiguous mailbox to verify event writes never overflow it.
        var afterMailbox = mailboxAddress + mailboxSize;
        Assert.True(afterMailbox < regionEnd, "Mailbox no longer leaves a byte after it in the region; the test no longer checks it.");
        var afterBeforeEmit = run.ByteAt(afterMailbox);

        // Event ring wrap: emit 11 events across 8-slot capacity (0..7 then overwrite 0,1,2)
        run.SetByteAt(ctxFields["emitBurst"], 11);
        Advance(2);
        Assert.Equal(11, run.ByteAt(eventHeadAddr));
        for (byte slot = 0; slot < 8; slot++)
        {
            var expectedArg0 = slot < 3 ? (byte)(slot + 8) : slot;
            var baseAddr = eventBufferAddr + (slot * 3);
            Assert.Equal(1, run.ByteAt(baseAddr)); // AIEvent.Step
            Assert.Equal(expectedArg0, run.ByteAt(baseAddr + 1));
            Assert.Equal((byte)(expectedArg0 + 10), run.ByteAt(baseAddr + 2));
        }

        Assert.Equal(afterBeforeEmit, run.ByteAt(afterMailbox));

        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public async Task AIDialogue_pagination_choice_menu_cancel_disconnect_and_preloaded_races_work_on_emulated_hardware()
    {
        var build = DialogueProbeBuild;
        using var doc = JsonDocument.Parse(AIBuiltGame.ManifestJson(build));
        var manifest = doc.RootElement;
        var protoFields = manifest.GetProperty("protocol").GetProperty("fields");
        var heartbeatAddr = protoFields.GetProperty("hostHeartbeat").GetUInt16();

        var ui = manifest.GetProperty("ui");
        var dlg = ui.GetProperty("dialogue");
        var dlgFields = dlg.GetProperty("fields");
        var stateAddr = dlgFields.GetProperty("state").GetUInt16();
        var reqSeqAddr = dlgFields.GetProperty("reqSeq").GetUInt16();
        var reqKindAddr = dlgFields.GetProperty("reqKind").GetUInt16();
        var reqArgAddr = dlgFields.GetProperty("reqArg").GetUInt16();
        var ackRespSeqAddr = dlgFields.GetProperty("ackRespSeq").GetUInt16();
        var ackProactiveSeqAddr = dlgFields.GetProperty("ackProactiveSeq").GetUInt16();
        var proactiveResultAddr = dlgFields.GetProperty("proactiveResult").GetUInt16();
        var respSeqAddr = dlgFields.GetProperty("respSeq").GetUInt16();
        var proactiveSeqAddr = dlgFields.GetProperty("proactiveSeq").GetUInt16();
        var viewKindAddr = dlgFields.GetProperty("viewKind").GetUInt16();
        var pageIndexAddr = dlgFields.GetProperty("pageIndex").GetUInt16();
        var pageCountAddr = dlgFields.GetProperty("pageCount").GetUInt16();
        var optionCountAddr = dlgFields.GetProperty("optionCount").GetUInt16();
        var rowAddrs = dlgFields.GetProperty("rows").EnumerateArray().Select(e => e.GetUInt16()).ToArray();
        var saidAddrs = dlgFields.GetProperty("said").EnumerateArray().Select(e => e.GetUInt16()).ToArray();
        var cols = ExpectedCols;
        var optionCols = cols - 1;
        var optionChars = cols * 2;
        Assert.Equal(cols, dlg.GetProperty("cols").GetInt32());
        Assert.Equal(optionChars, dlg.GetProperty("optionChars").GetInt32());
        Assert.Equal(6, dlg.GetProperty("rows").GetInt32());
        Assert.Equal(6, rowAddrs.Length);

        var ctxFields = manifest.GetProperty("resources").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "ctx")
            .GetProperty("storage").GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("storage").GetProperty("address").GetUInt16());

        var run = Target.Run(build);
        var frame = 0;
        byte heartbeat = 0;
        Action? eachFrame = null;
        void Advance(int delta, bool keepAlive = true)
        {
            for (var i = 0; i < delta; i++)
            {
                if (keepAlive && (frame & 15) == 0)
                {
                    heartbeat++;
                    run.SetByteAt(heartbeatAddr, heartbeat);
                }

                frame++;
                run.RunFrames(frame);
                eachFrame?.Invoke();
            }
        }

        void Press(string button, int settle = 12)
        {
            run.Held.Add(button);
            Advance(2);
            run.Held.Remove(button);
            Advance(settle);
        }

        void WriteRow(int row, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            for (var i = 0; i < cols; i++)
            {
                run.SetByteAt(rowAddrs[row] + i, i < bytes.Length ? bytes[i] : 0);
            }
        }

        void WriteRows(string[] rows)
        {
            for (var row = 0; row < rowAddrs.Length; row++)
            {
                WriteRow(row, row < rows.Length ? rows[row] : "");
            }
        }

        void SendReply(byte viewKind, byte pageIndex, byte pageCount, byte optionCount, string[] rows, byte? forReqSeq = null)
        {
            WriteRows(rows);
            run.SetByteAt(viewKindAddr, viewKind);
            run.SetByteAt(pageIndexAddr, pageIndex);
            run.SetByteAt(pageCountAddr, pageCount);
            run.SetByteAt(optionCountAddr, optionCount);
            // Match RetroSharp.AI.Host (AIGameSession): commit respSeq = reqSeq LAST.
            run.SetByteAt(respSeqAddr, forReqSeq ?? (byte)run.ByteAt(reqSeqAddr));
        }

        byte proactiveSeq = 0;
        void SendProactive(byte viewKind, byte pageIndex, byte pageCount, byte optionCount, string[] rows)
        {
            WriteRows(rows);
            run.SetByteAt(viewKindAddr, viewKind);
            run.SetByteAt(pageIndexAddr, pageIndex);
            run.SetByteAt(pageCountAddr, pageCount);
            run.SetByteAt(optionCountAddr, optionCount);
            proactiveSeq++;
            run.SetByteAt(proactiveSeqAddr, proactiveSeq);
        }

        while (!run.DisplayOn && frame < 30)
        {
            Advance(1, keepAlive: false);
        }

        Assert.True(run.DisplayOn);
        heartbeat++;
        run.SetByteAt(heartbeatAddr, heartbeat);
        Advance(4, keepAlive: false);

        var leftCol = TextLeftColumn;
        var coverTop = DialogueTop;
        var hudRow = PlayfieldRows;
        var blankCell = (0, hudRow); // blank cell at col 0 of the HUD's row, and of the box's last row
        var coverSettle = CoverSettleFrames;

        // The cells of rows rows from top, each as the pixels it shows.
        string[] Cells(int top, int rows) =>
        [
            .. from row in Enumerable.Range(top, rows)
               from column in Enumerable.Range(0, Target.ScreenWidth / 8)
               select string.Join(',', from y in Enumerable.Range(row * 8, 8) from x in Enumerable.Range(column * 8, 8) select run.ScreenPixel(x, y)),
        ];

        // The cells of the dialogue box's six rows, the HUD's row the last (#4284).
        string[] Box() => Cells(coverTop, 6);

        // The more-text marker: the box's last cell, the right margin of its last row (#4268).
        var marker = (Column: leftCol + cols, Row: coverTop + 5);
        string Pad(string text) => text.PadRight(cols);
        string PadBox(string text) => text.PadRight(cols + 1);
        var blankRow = new string(' ', cols);
        var blankBoxRow = new string(' ', cols + 1);

        // The HUD before any dialogue opens: "HP 3", which each close must bring back as it was.
        AssertScreenText(run, [(1, hudRow, "HP 3")], blankCell);
        var hud = Cells(hudRow, 1);

        // #4260: the box changes from one view to the next in place. On every frame of the change each of its cells shows
        // what it showed before or what it shows after: a cell both views fill never blanks, so the box never reads as the
        // scene behind it. The marker's cell blinks by design, which AssertMarker checks.
        void AssertChangesInPlace(string change, Action steps)
        {
            var before = Box();
            var frames = new List<string[]>();
            eachFrame = () => frames.Add(Box());
            steps();
            eachFrame = null;
            var after = Box();
            var columns = Target.ScreenWidth / 8;
            var markerCell = ((marker.Row - coverTop) * columns) + marker.Column;
            foreach (var (shown, index) in frames.Select((shown, index) => (shown, index)))
            {
                var cell = Enumerable.Range(0, shown.Length)
                    .FirstOrDefault(cell => cell != markerCell && shown[cell] != before[cell] && shown[cell] != after[cell], -1);
                Assert.True(cell < 0, $"{change}: frame {index + 1} shows cell ({cell % columns}, {coverTop + (cell / columns)}) as neither view does.");
            }
        }

        Task AssertMarker(string page, bool leadsOn) =>
            AssertMarkerAsync(run, () =>
            {
                Advance(1);
                return Task.CompletedTask;
            }, page, leadsOn);

        // What the player said: the first length bytes of the said rows, as ASCII.
        string Said(int length) =>
            Encoding.ASCII.GetString([.. from row in saidAddrs from i in Enumerable.Range(0, cols) select (byte)run.ByteAt(row + i)])[..length];

        // 1. Player-initiated talk + stale proactive race: a proactive arrives right before player opens Talk -> superseded atomically.
        SendProactive(0, 0, 1, 0, ["STALE PROACTIVE"]);
        run.SetByteAt(ctxFields["openTalk"], 5);
        Advance(coverSettle);

        Assert.Equal(1, run.ByteAt(ctxFields["openResult"]));
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        Assert.Equal(1, run.ByteAt(reqSeqAddr));
        Assert.Equal(1, run.ByteAt(reqKindAddr)); // Talk
        Assert.Equal(5, run.ByteAt(reqArgAddr)); // speakerId
        Assert.Equal(proactiveSeq, run.ByteAt(ackProactiveSeqAddr));
        Assert.Equal(3, run.ByteAt(proactiveResultAddr)); // Superseded
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, "THINKING"),
                (leftCol, coverTop + 4, blankBoxRow),
                (leftCol, hudRow, blankBoxRow),
            ],
            blankCell);

        // 2. Host sends page 1 of 2 (with 2 options after last page), while another stale proactive raced in -> superseded on
        // reply commit. Every row of the box is text, the HUD's row too: no footer, no HUD. On wide targets (SMS/NES),
        // lines span past column 18 across the full printable width.
        var page1Row0 = cols > 18 ? "HELLO TRAVELER ACROSS THE SEA" : "HELLO TRAVELER!";
        var page1Row1 = cols > 18 ? "THE CAVE LIES FAR TO THE EAST" : "THE CAVE LIES EAST";
        var page1Row5 = cols > 18 ? "AND MIND THE BATS IN THE DARK" : "AND MIND THE BATS";
        SendProactive(0, 0, 1, 0, ["STALE RACE TWO"]);
        AssertChangesInPlace("The reply over THINKING", () =>
        {
            SendReply(0, 0, 2, 2, [page1Row0, page1Row1, "TO THE NORTH.", "IT IS DARK INSIDE", "BRING A TORCH", page1Row5]);
            Advance(coverSettle);
        });

        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        Assert.Equal(run.ByteAt(reqSeqAddr), run.ByteAt(ackRespSeqAddr));
        Assert.Equal(proactiveSeq, run.ByteAt(ackProactiveSeqAddr));
        Assert.Equal(3, run.ByteAt(proactiveResultAddr)); // Superseded
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, Pad(page1Row0)),
                (leftCol, coverTop + 1, Pad(page1Row1)),
                (leftCol, coverTop + 2, Pad("TO THE NORTH.")),
                (leftCol, coverTop + 3, Pad("IT IS DARK INSIDE")),
                (leftCol, coverTop + 4, Pad("BRING A TORCH")),
                (leftCol, hudRow, Pad(page1Row5)),
            ],
            blankCell);
        await AssertMarker("Page 1 of 2", leadsOn: true);

        // 3. Press A -> requests ViewSwap for page 1 (second page); page 1 stays until page 2 replaces it.
        // On wide targets, rows 2..5 span past column 18 so step 4 verifies that BlankRow clears the full box width.
        var page2Row2 = cols > 18 ? "CHOOSE YOUR ANSWER CAREFULLY" : "";
        var page2Row3 = cols > 18 ? "SAY YES OR NO ACROSS THE HALL" : "SAY YES OR NO";
        var page2Row4 = cols > 18 ? "OR SAY NOTHING TO THE GUARD" : "OR SAY NOTHING";
        var page2Row5 = cols > 18 ? "AT ALL BEFORE NIGHT FALLS NOW" : "AT ALL";
        AssertChangesInPlace("The turn to page 2", () =>
        {
            Press("a");
            Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
            Assert.Equal(2, run.ByteAt(reqSeqAddr));
            Assert.Equal(3, run.ByteAt(reqKindAddr)); // ViewSwap
            Assert.Equal(1, run.ByteAt(reqArgAddr)); // pageIndex 1

            // A host slower than the THINKING dots' 16 frames: the wait still draws nothing over page 1.
            Advance(20);
            SendReply(0, 1, 2, 2, ["BEWARE THE SLIME", "WILL YOU HELP?", page2Row2, page2Row3, page2Row4, page2Row5]);
            Advance(coverSettle);
        });
        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, Pad("BEWARE THE SLIME")),
                (leftCol, coverTop + 1, Pad("WILL YOU HELP?")),
                (leftCol, coverTop + 2, Pad(page2Row2)),
                (leftCol, coverTop + 3, Pad(page2Row3)),
                (leftCol, coverTop + 4, Pad(page2Row4)),
                (leftCol, hudRow, Pad(page2Row5)),
            ],
            blankCell);

        // The last page, with the menu after it: A leads on, so the marker shows.
        await AssertMarker("Page 2 of 2, with options", leadsOn: true);

        // 4. Press A on the last page -> ViewSwap menu (reqArg = 255).
        AssertChangesInPlace("The turn to the menu", () =>
        {
            Press("a");
            Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
            Assert.Equal(3, run.ByteAt(reqKindAddr)); // ViewSwap
            Assert.Equal(255, run.ByteAt(reqArgAddr)); // Menu

            SendReply(1, 0, 1, 2, ["YES I WILL GLADLY", "NO, I MUST GO NOW"]);
            Advance(coverSettle);
        });
        Assert.Equal(3, run.ByteAt(stateAddr)); // ChoosingOption
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, PadBox(">YES I WILL GLADLY")),
                (leftCol, coverTop + 1, PadBox(" NO, I MUST GO NOW")),
                (leftCol, coverTop + 2, PadBox(" ESCRIBIR...")),
                (leftCol, coverTop + 3, blankBoxRow),
                (leftCol, coverTop + 4, blankBoxRow),
                (leftCol, hudRow, blankBoxRow),
            ],
            blankCell);

        // 5. Move cursor down -> only cursor cells update; move up -> wraps/returns cleanly; press down + A -> Said, with the
        // phrase itself.
        Press("down", settle: 6);
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, PadBox(" YES I WILL GLADLY")),
                (leftCol, coverTop + 1, PadBox(">NO, I MUST GO NOW")),
            ],
            blankCell);
        Press("up", settle: 6);
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, PadBox(">YES I WILL GLADLY")),
                (leftCol, coverTop + 1, PadBox(" NO, I MUST GO NOW")),
            ],
            blankCell);
        Press("down", settle: 6);
        AssertChangesInPlace("The pick", () => Press("a", settle: 14));
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, PadBox("THINKING.")),
                (leftCol, coverTop + 1, blankBoxRow),
                (leftCol, coverTop + 2, blankBoxRow),
                (leftCol, coverTop + 3, blankBoxRow),
                (leftCol, coverTop + 4, blankBoxRow),
                (leftCol, hudRow, blankBoxRow),
            ],
            blankCell);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        Assert.Equal(2, run.ByteAt(reqKindAddr)); // Said
        Assert.Equal("NO, I MUST GO NOW", Said(run.ByteAt(reqArgAddr)));

        // 5b. Phrases longer than a menu row (#4408): the host stages phrase i in row i and the row three below it, up to
        // OptionChars (2 * Cols) characters. A row shows OptionCols (Cols - 1) characters and, in the box's right margin, a '>'
        // while the phrase goes on. Only the focused phrase scrolls: 8 frames a character of its first window on its start
        // (#4607), one character every 8 frames through all of them, 60 frames on its end, then its start again. No other row
        // changes while it scrolls, and a phrase the cursor leaves shows its start again.
        var longest = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[..optionChars];
        var beyond = "WHAT LIES BEYOND THE DARK CAVE TO THE NORTHWEST?"[..(cols + 8)];
        string? RowMismatch(int row, string text) => ScreenTextMismatch(run, [(leftCol, coverTop + row, text)], blankCell);
        void AdvanceUntilRow(int row, string text, Action? eachStep = null)
        {
            for (var waited = 0; RowMismatch(row, text) is not null; waited++)
            {
                Assert.True(waited < MarqueeWaitFrames, $"Row {row} never showed '{text}' within {MarqueeWaitFrames} frames: {RowMismatch(row, text)}");
                Advance(1);
                eachStep?.Invoke();
            }
        }

        // The whole menu shows within the cover's settle, before the first step.
        SendReply(1, 0, 1, 2, [longest[..cols], beyond[..cols], "", longest[cols..], beyond[cols..]]);
        Advance(coverSettle);
        Assert.Equal(3, run.ByteAt(stateAddr)); // ChoosingOption
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, ">" + MenuWindow(longest, 0, optionCols)),
                (leftCol, coverTop + 1, " " + MenuWindow(beyond, 0, optionCols)),
                (leftCol, coverTop + 2, PadBox(" ESCRIBIR...")),
                (leftCol, coverTop + 3, blankBoxRow),
                (leftCol, coverTop + 4, blankBoxRow),
                (leftCol, hudRow, blankBoxRow),
            ],
            blankCell);

        var unfocused = Cells(coverTop + 1, 5);
        void AssertUnfocusedStill() =>
            Assert.True(Cells(coverTop + 1, 5).SequenceEqual(unfocused), $"Frame {frame}: a row the cursor is not on changed while the focused phrase scrolled.");
        var scrollEnd = longest.Length - optionCols;
        int[] offsets = [.. Enumerable.Range(1, scrollEnd), 0, 1];
        var shownAt = new List<int>();
        foreach (var offset in offsets)
        {
            AdvanceUntilRow(0, ">" + MenuWindow(longest, offset, optionCols), AssertUnfocusedStill);
            shownAt.Add(frame);
        }

        int[] gaps = [.. Enumerable.Repeat(8, scrollEnd - 1), 60, optionCols * 8];
        Assert.Equal(gaps, shownAt.Zip(shownAt.Skip(1), (before, after) => after - before));

        // Down: the phrase the cursor leaves shows its start again, and the one it reaches scrolls.
        Press("down", settle: 6);
        AssertScreenText(run, [(leftCol, coverTop, " " + MenuWindow(longest, 0, optionCols)), (leftCol, coverTop + 1, ">" + MenuWindow(beyond, 0, optionCols))], blankCell);
        var left = Cells(coverTop, 1);
        AdvanceUntilRow(1, ">" + MenuWindow(beyond, 1, optionCols), () => Assert.True(Cells(coverTop, 1).SequenceEqual(left), $"Frame {frame}: the phrase the cursor left changed."));
        Press("up", settle: 6);
        AssertScreenText(run, [(leftCol, coverTop, ">" + MenuWindow(longest, 0, optionCols)), (leftCol, coverTop + 1, " " + MenuWindow(beyond, 0, optionCols))], blankCell);

        // Picking the long phrase says all of it.
        Press("a");
        Assert.Equal(2, run.ByteAt(reqKindAddr)); // Said
        Assert.Equal(optionChars, run.ByteAt(reqArgAddr));
        Assert.Equal(longest, Said(optionChars));
        run.AssertVideoSafe();

        // 6. Press B while waiting for host reply -> cancels cleanly & uncovers: the HUD shows again as it was.
        var cancelledReqSeq = (byte)run.ByteAt(reqSeqAddr);
        Press("b", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed
        Assert.Equal(5, run.ByteAt(ctxFields["lastEvent"])); // Cancelled
        Assert.Equal(hud, Cells(hudRow, 1));

        // 6b. Late reply to cancelled request is ignored after reopening a new request (respSeq != reqSeq).
        run.SetByteAt(ctxFields["openTalk"], 7);
        Advance(coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        var freshReqSeq = (byte)run.ByteAt(reqSeqAddr);
        Assert.NotEqual(cancelledReqSeq, freshReqSeq);
        SendReply(0, 0, 1, 0, ["STALE FROM OLD NPC"], forReqSeq: cancelledReqSeq);
        Advance(12);
        Assert.Equal(cancelledReqSeq, run.ByteAt(ackRespSeqAddr)); // acked so host stops waiting
        Assert.Equal(1, run.ByteAt(stateAddr)); // still WaitingAI (stale reply ignored!)
        AssertScreenText(run, [(leftCol, coverTop, "THINKING")], blankCell);
        SendReply(0, 0, 1, 0, ["FRESH NPC REPLY!"], forReqSeq: freshReqSeq);
        // One page and no options: A leads nowhere, so no marker shows from the frame the page does on (#4340).
        await AssertMarker("A one-page reply without options", leadsOn: false);
        Assert.Equal(freshReqSeq, run.ByteAt(ackRespSeqAddr));
        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        AssertScreenText(run, [(leftCol, coverTop, Pad("FRESH NPC REPLY!"))], blankCell);
        Press("b", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed

        // 7. Pages only go forward, and the last page of a reply with no options leads nowhere: no marker shows, and A
        // closes the box as B does, asking the host for nothing (#4340).
        run.SetByteAt(ctxFields["openTalk"], 1);
        Advance(8);
        SendReply(0, 0, 2, 0, ["PAGE ONE"]);
        Advance(coverSettle);
        Press("a");
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI on ViewSwap
        Assert.Equal(3, run.ByteAt(reqKindAddr));
        SendReply(0, 1, 2, 0, ["PAGE TWO"]);
        Advance(coverSettle);
        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        AssertScreenText(run, [(leftCol, coverTop, Pad("PAGE TWO"))], blankCell);
        await AssertMarker("Page 2 of 2, without options", leadsOn: false);
        var pageTwoReqSeq = run.ByteAt(reqSeqAddr);
        Press("a", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed
        Assert.Equal(4, run.ByteAt(ctxFields["lastEvent"])); // Closed
        Assert.Equal(pageTwoReqSeq, run.ByteAt(reqSeqAddr)); // no request

        // 8. B during a page turn's wait -> closes cleanly.
        run.SetByteAt(ctxFields["openTalk"], 1);
        Advance(8);
        SendReply(0, 0, 2, 0, ["PAGE ONE"]);
        Advance(coverSettle);
        Press("a");
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI on ViewSwap
        Press("b", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed
        Assert.Equal(5, run.ByteAt(ctxFields["lastEvent"])); // Cancelled

        // 9. Scene.IsCovered() guard: open non-AI sign cover -> proactive open is refused without clobbering sign text.
        run.SetByteAt(ctxFields["openSign"], 1);
        Advance(coverSettle);
        AssertScreenText(run, [(leftCol, PlayfieldRows - 2, "SIGN POST")], blankCell);
        SendProactive(0, 0, 1, 0, ["INTRUSION!"]);
        run.SetByteAt(ctxFields["openProactive"], 1);
        Advance(8);
        Assert.Equal(0, run.ByteAt(ctxFields["proactiveOpenResult"]));
        Assert.Equal(0, run.ByteAt(stateAddr)); // still Closed
        Assert.Equal(proactiveSeq, run.ByteAt(ackProactiveSeqAddr));
        Assert.Equal(2, run.ByteAt(proactiveResultAddr)); // RejectedBusy
        AssertScreenText(run, [(leftCol, PlayfieldRows - 2, "SIGN POST")], blankCell);

        // Close sign, then open a real proactive dialogue cleanly.
        run.SetByteAt(ctxFields["closeSign"], 1);
        Advance(coverSettle);
        SendProactive(0, 0, 1, 1, ["WATCH OUT!", "SLIME AHEAD!"]);
        run.SetByteAt(ctxFields["openProactive"], 1);
        // A box that opened on its own takes no A for AIDialogue.QuietFrames (30) frames (#4271): a press while it shows,
        // a few frames after it opens, leaves it on its page and sends no request.
        Advance(4);
        var seqBeforeQuietPress = run.ByteAt(reqSeqAddr);
        Press("a", settle: 0);
        Assert.Equal(2, run.ByteAt(stateAddr)); // still ShowingPage
        Assert.Equal(seqBeforeQuietPress, run.ByteAt(reqSeqAddr));
        Advance(coverSettle + 30);
        Assert.Equal(1, run.ByteAt(ctxFields["proactiveOpenResult"]));
        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        Assert.Equal(1, run.ByteAt(proactiveResultAddr)); // Opened
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, Pad("WATCH OUT!")),
                (leftCol, coverTop + 1, Pad("SLIME AHEAD!")),
                (leftCol, coverTop + 3, blankRow),
                (leftCol, hudRow, blankRow),
            ],
            blankCell);

        // 9b. A on the last page of a reply with a long phrase shows the menu (with '>' in the right margin), then
        // ESCRIBIR..., which opens the keyboard over the whole screen, ending on the box's last row, the HUD's.
        await AssertMarker("The last page, with an option", leadsOn: true);
        Press("a");
        Assert.Equal(255, run.ByteAt(reqArgAddr)); // Menu
        SendReply(1, 0, 1, 1, [longest[..cols], "", "", longest[cols..]]);
        Advance(coverSettle);
        AssertScreenText(run, [(leftCol, coverTop, ">" + MenuWindow(longest, 0, optionCols)), (leftCol, coverTop + 1, PadBox(" ESCRIBIR..."))], blankCell);
        Press("down", settle: 6);
        Press("a", settle: coverSettle);
        Assert.Equal(4, run.ByteAt(stateAddr)); // Typing
        // Two text rows (full Cols each), four rows of keys (3-cell spaced and centred on wide targets, compact on 18-col
        // targets) and the send key (centred on wide targets), ending on the box's last row. Any '>' in the right margin
        // from the menu is cleared.
        var keyboardTop = coverTop - 1;
        var keyStep = cols >= 24 ? 3 : 2;
        var keyIndent = keyStep > 2 ? (cols - 23) / 2 : 0;
        var sendIndent = keyStep > 2 ? (cols - 7) / 2 : 0;
        string KeyRowText(string keys, int? selectedCol = null)
        {
            var chars = Enumerable.Repeat(' ', cols).ToArray();
            for (var c = 0; c < 8; c++)
            {
                chars[keyIndent + (c * keyStep) + 1] = keys[c];
            }

            if (selectedCol is { } col)
            {
                chars[keyIndent + (col * keyStep)] = '>';
            }

            return new string(chars);
        }

        string SendRowText(bool selected) =>
            new string(' ', sendIndent) + (selected ? ">ENVIAR" : " ENVIAR") + new string(' ', cols - sendIndent - 7);

        AssertScreenText(
            run,
            [
                (leftCol, keyboardTop, blankRow),
                (leftCol, keyboardTop + 1, blankBoxRow),
                (leftCol, keyboardTop + 2, KeyRowText("ABCDEFGH", 0) + " "),
                (leftCol, keyboardTop + 3, KeyRowText("IJKLMNOP") + " "),
                (leftCol, keyboardTop + 4, KeyRowText("QRSTUVWX")),
                (leftCol, keyboardTop + 5, KeyRowText("YZ.,!?' ")),
                (leftCol, keyboardTop + 6, SendRowText(selected: false)),
            ],
            blankCell);

        // The D-pad moves, wrapping over the keys and the send key, A types, B deletes the last character. On the send
        // key, a single key, Left and Right do nothing, A with no text sends nothing, and Up goes back to the column the
        // cursor came from.
        Press("left", settle: 6);
        Press("up", settle: 6);
        AssertScreenText(run, [(leftCol, keyboardTop + 2, KeyRowText("ABCDEFGH")), (leftCol, keyboardTop + 6, SendRowText(selected: true))], blankCell);
        Press("right", settle: 6);
        var seqBeforeEmptySend = run.ByteAt(reqSeqAddr);
        Press("a", settle: 6);
        Assert.Equal(4, run.ByteAt(stateAddr)); // still Typing
        Assert.Equal(seqBeforeEmptySend, run.ByteAt(reqSeqAddr));
        Press("up", settle: 6);
        AssertScreenText(run, [(leftCol, keyboardTop + 5, KeyRowText("YZ.,!?' ", 7)), (leftCol, keyboardTop + 6, SendRowText(selected: false))], blankCell);
        Press("a", settle: 6);
        Press("down", settle: 6);
        Press("down", settle: 6);
        Press("right", settle: 6);
        Press("a", settle: 6);
        Press("a", settle: 6);
        Press("b", settle: 6);
        AssertScreenText(run, [(leftCol, keyboardTop, Pad(" A"))], blankCell);

        // The text fills the first row (Cols), then the second, up to SaidCols (2 * Cols) characters: an extra A types nothing.
        for (var i = 0; i < optionChars - 1; i++) { Press("a", settle: 2); }
        Press("b", settle: 6);
        AssertScreenText(
            run,
            [
                (leftCol, keyboardTop, " " + new string('A', cols - 1)),
                (leftCol, keyboardTop + 1, new string('A', cols - 1) + " "),
            ],
            blankCell);
        Press("a", settle: 6);
        Press("a", settle: 6);
        AssertScreenText(run, [(leftCol, keyboardTop + 1, new string('A', cols))], blankCell);

        // A on the send key sends the text.
        Press("up", settle: 6);
        Press("a", settle: coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        Assert.Equal(2, run.ByteAt(reqKindAddr)); // Said
        Assert.Equal(" " + new string('A', optionChars - 1), Said(run.ByteAt(reqArgAddr)));
        Assert.Equal(3, run.ByteAt(ctxFields["lastEvent"])); // Said
        AssertScreenText(run, [(leftCol, coverTop, "THINKING")], blankCell);

        // Start sends from any key.
        SendReply(1, 0, 1, 0, []);
        Advance(coverSettle);
        Press("a", settle: coverSettle);
        Assert.Equal(4, run.ByteAt(stateAddr)); // Typing
        Press("a", settle: 6);
        Press("start", settle: coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        Assert.Equal(2, run.ByteAt(reqKindAddr)); // Said
        Assert.Equal("A", Said(run.ByteAt(reqArgAddr)));
        AssertScreenText(run, [(leftCol, coverTop, "THINKING")], blankCell);

        // B with no text closes the keyboard and the dialogue, and the game goes on.
        SendReply(1, 0, 1, 0, []);
        Advance(coverSettle);
        Press("a", settle: coverSettle);
        Assert.Equal(4, run.ByteAt(stateAddr)); // Typing

        // A new keyboard starts blank; B deletes back across the rows, and with no text left closes the dialogue.
        AssertScreenText(run, [(leftCol, keyboardTop, blankRow), (leftCol, keyboardTop + 1, blankRow)], blankCell);
        for (var i = 0; i < cols + 1; i++) { Press("a", settle: 2); }
        Press("b", settle: 6);
        Press("b", settle: 6);
        AssertScreenText(run, [(leftCol, keyboardTop, new string('A', cols - 1) + " "), (leftCol, keyboardTop + 1, blankRow)], blankCell);
        for (var i = 0; i < cols - 1; i++) { Press("b", settle: 2); }
        Assert.Equal(4, run.ByteAt(stateAddr)); // Typing, with no text
        Press("b", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed
        Assert.Equal(4, run.ByteAt(ctxFields["lastEvent"])); // Closed
        var ticks = run.ByteAt(ctxFields["gameplayTicks"]);
        Advance(4);
        Assert.NotEqual(ticks, run.ByteAt(ctxFields["gameplayTicks"]));

        // 10. Disconnect safety: enter WaitingAI, stop heartbeats (> 180 frames) -> exits cleanly without trapping player.
        run.SetByteAt(ctxFields["openTalk"], 2);
        Advance(6);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        Advance(190, keepAlive: false);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Auto-closed on disconnect
        Assert.Equal(5, run.ByteAt(ctxFields["lastEvent"])); // Cancelled

        // While disconnected, AIDialogue.Open refuses cleanly so caller can fall back to offline dialogue.
        run.SetByteAt(ctxFields["openTalk"], 3);
        Advance(4, keepAlive: false);
        Assert.Equal(0, run.ByteAt(ctxFields["openResult"]));
        Assert.Equal(0, run.ByteAt(stateAddr));

        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void AIBark_renders_supersedes_and_autoclears_on_HUD_row_without_pausing_gameplay()
    {
        var build = BarkProbeBuild;
        using var doc = JsonDocument.Parse(AIBuiltGame.ManifestJson(build));
        var manifest = doc.RootElement;
        var heartbeatAddr = manifest.GetProperty("protocol").GetProperty("fields").GetProperty("hostHeartbeat").GetUInt16();

        var bark = manifest.GetProperty("ui").GetProperty("bark");
        var cols = ExpectedCols;
        var maxChars = bark.GetProperty("maxChars").GetInt32();
        Assert.Equal(cols, bark.GetProperty("cols").GetInt32());
        Assert.Equal(60, maxChars);
        var barkFields = bark.GetProperty("fields");
        var appliedSeqAddr = barkFields.GetProperty("appliedBarkSeq").GetUInt16();
        var barkFramesAddr = barkFields.GetProperty("barkFrames").GetUInt16();
        var barkSeqAddr = barkFields.GetProperty("barkSeq").GetUInt16();
        var barkDurationAddr = barkFields.GetProperty("barkDuration").GetUInt16();
        var barkTextAddr = barkFields.GetProperty("barkText").GetUInt16();

        var ctxFields = manifest.GetProperty("resources").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "ctx")
            .GetProperty("storage").GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("storage").GetProperty("address").GetUInt16());

        var run = Target.Run(build);
        var frame = 0;
        byte heartbeat = 0;
        void Advance(int delta)
        {
            for (var i = 0; i < delta; i++)
            {
                if ((frame & 15) == 0)
                {
                    heartbeat++;
                    run.SetByteAt(heartbeatAddr, heartbeat);
                }

                frame++;
                run.RunFrames(frame);
            }
        }

        byte barkSeq = 0;
        void SendBark(string text, byte duration)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            for (var i = 0; i < maxChars; i++)
            {
                run.SetByteAt(barkTextAddr + i, i < bytes.Length ? bytes[i] : 0);
            }

            run.SetByteAt(barkDurationAddr, duration);
            barkSeq++;
            run.SetByteAt(barkSeqAddr, barkSeq);
        }

        while (!run.DisplayOn && frame < 30)
        {
            frame++;
            run.RunFrames(frame);
        }

        Assert.True(run.DisplayOn);
        heartbeat++;
        run.SetByteAt(heartbeatAddr, heartbeat);
        Advance(4);

        var leftCol = TextLeftColumn;
        // The bark probe's HUD has two rows: the bark's, the second, is the dialogue probe's HUD row.
        var barkHudRow = PlayfieldRows;
        var blankCell = (0, barkHudRow);
        var blankBark = new string(' ', cols);
        var fullBark1 = cols == 18 ? "THAT IS A FINE AXE" : cols == 29 ? "THAT IS A FINE AXE FOR CAVES!" : "THAT IS A FINE AXE FOR A CAVE!";
        var fullBark2 = cols == 18 ? "HOLD ON, I AM HERE" : cols == 29 ? "HOLD ON, I AM RIGHT BEHIND U!" : "HOLD ON, I AM RIGHT BEHIND YOU";

        // Send first full-width bark (duration 40 frames) and verify gameplay ticks keep running at 60 FPS
        var ticksBefore = run.ByteAt(ctxFields["gameplayTicks"]);
        SendBark(fullBark1, 40);
        Advance(10);
        var ticksAfter = run.ByteAt(ctxFields["gameplayTicks"]);
        Assert.Equal((byte)(ticksBefore + 10), (byte)ticksAfter);
        Assert.Equal(barkSeq, run.ByteAt(appliedSeqAddr));
        Assert.InRange(run.ByteAt(barkFramesAddr), 28, 35);
        AssertScreenText(run, [(leftCol, barkHudRow, fullBark1)], blankCell);

        // Supersede before first bark expires with a shorter bark ("GO!" for 12 frames) -> trailing chars across all Cols blanked!
        SendBark("GO!", 12);
        Advance(6);
        Assert.Equal(barkSeq, run.ByteAt(appliedSeqAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, "GO!".PadRight(cols))], blankCell);

        // Wait past remaining duration -> barkFrames reaches 0 and HUD row auto-blanks across all Cols!
        Advance(16);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, blankBark)], blankCell);

        // Zero-duration bark clears an active full-width bark immediately without waiting for timer expiry.
        SendBark(fullBark2, 60);
        Advance(8);
        AssertScreenText(run, [(leftCol, barkHudRow, fullBark2)], blankCell);
        SendBark("", 0);
        Advance(8);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, blankBark)], blankCell);

        // Long bark (cols + 6 chars, space-padded): holds its start 8 frames a character of its first window (#4607), steps 1
        // char every 8 frames, holds end 60 frames, then clears.
        void AdvanceUntilBark(string expected, int limit = MarqueeWaitFrames)
        {
            for (var waited = 0; ScreenTextMismatch(run, [(leftCol, barkHudRow, expected)], blankCell) is not null; waited++)
            {
                Assert.True(
                    waited < limit,
                    $"HUD bark row never showed '{expected}' within {limit} frames: {ScreenTextMismatch(run, [(leftCol, barkHudRow, expected)], blankCell)}");
                Advance(1);
            }
        }

        const string sourceText = "WATCH OUT, SLIMES ARE HIDING UNDERNEATH THAT BIG BUSH BY YOU";
        Assert.Equal(60, sourceText.Length);
        const int scrollSteps = 6;
        var mediumBark = sourceText[..(cols + scrollSteps)];
        Assert.False(char.IsWhiteSpace(mediumBark[^1]));
        SendBark(mediumBark.PadRight(maxChars), 120);

        var shownAt = new List<int>();
        for (var offset = 0; offset <= scrollSteps; offset++)
        {
            AdvanceUntilBark(mediumBark.Substring(offset, cols));
            Assert.Equal(barkSeq, run.ByteAt(appliedSeqAddr));
            Assert.NotEqual(0, run.ByteAt(barkFramesAddr));
            shownAt.Add(frame);
        }

        AdvanceUntilBark(blankBark);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));
        shownAt.Add(frame);

        int[] expectedGaps = [cols * 8, .. Enumerable.Repeat(8, scrollSteps - 1), 60];
        Assert.Equal(expectedGaps, shownAt.Zip(shownAt.Skip(1), (before, after) => after - before));

        // Mid-scroll supersede by a short space-padded bark resets scroll state and auto-clears after its static duration.
        SendBark(mediumBark.PadRight(maxChars), 120);
        AdvanceUntilBark(mediumBark.Substring(1, cols));
        SendBark("GO!".PadRight(maxChars), 12);
        Advance(6);
        AssertScreenText(run, [(leftCol, barkHudRow, "GO!".PadRight(cols))], blankCell);
        Advance(16);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, blankBark)], blankCell);

        // Explicit AI.Poll(..., busy: true) without Scene.Cover holds a new bark until busy clears (#4420).
        run.SetByteAt(ctxFields["busyFlag"], 1);
        Advance(2);
        SendBark("WAIT", 12);
        Advance(10);
        Assert.NotEqual(barkSeq, run.ByteAt(appliedSeqAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, blankBark)], blankCell);
        run.SetByteAt(ctxFields["busyFlag"], 0);
        Advance(6);
        Assert.Equal(barkSeq, run.ByteAt(appliedSeqAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, "WAIT".PadRight(cols))], blankCell);
        Advance(16);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));
        AssertScreenText(run, [(leftCol, barkHudRow, blankBark)], blankCell);

        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void AIDialogue_over_a_two_row_HUD_with_AIBark_renders_covers_and_restores_both_HUD_rows()
    {
        var build = DialogueAndBarkProbeBuild;
        using var doc = JsonDocument.Parse(AIBuiltGame.ManifestJson(build));
        var manifest = doc.RootElement;
        var heartbeatAddr = manifest.GetProperty("protocol").GetProperty("fields").GetProperty("hostHeartbeat").GetUInt16();
        var busyAddr = manifest.GetProperty("protocol").GetProperty("fields").GetProperty("busy").GetUInt16();

        var dlgFields = manifest.GetProperty("ui").GetProperty("dialogue").GetProperty("fields");
        var stateAddr = dlgFields.GetProperty("state").GetUInt16();
        var reqSeqAddr = dlgFields.GetProperty("reqSeq").GetUInt16();
        var respSeqAddr = dlgFields.GetProperty("respSeq").GetUInt16();
        var viewKindAddr = dlgFields.GetProperty("viewKind").GetUInt16();
        var pageIndexAddr = dlgFields.GetProperty("pageIndex").GetUInt16();
        var pageCountAddr = dlgFields.GetProperty("pageCount").GetUInt16();
        var optionCountAddr = dlgFields.GetProperty("optionCount").GetUInt16();
        var rowAddrs = dlgFields.GetProperty("rows").EnumerateArray().Select(e => e.GetUInt16()).ToArray();

        var bark = manifest.GetProperty("ui").GetProperty("bark");
        var cols = ExpectedCols;
        var maxChars = bark.GetProperty("maxChars").GetInt32();
        Assert.Equal(cols, bark.GetProperty("cols").GetInt32());
        Assert.Equal(60, maxChars);
        var barkFields = bark.GetProperty("fields");
        var barkFramesAddr = barkFields.GetProperty("barkFrames").GetUInt16();
        Assert.False(barkFields.TryGetProperty("covered", out _));
        var barkSeqAddr = barkFields.GetProperty("barkSeq").GetUInt16();
        var barkDurationAddr = barkFields.GetProperty("barkDuration").GetUInt16();
        var barkTextAddr = barkFields.GetProperty("barkText").GetUInt16();

        var ctxFields = manifest.GetProperty("resources").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == "ctx")
            .GetProperty("storage").GetProperty("fields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("storage").GetProperty("address").GetUInt16());

        var run = Target.Run(build);
        var frame = 0;
        byte heartbeat = 0;
        void Advance(int delta)
        {
            for (var i = 0; i < delta; i++)
            {
                if ((frame & 15) == 0)
                {
                    heartbeat++;
                    run.SetByteAt(heartbeatAddr, heartbeat);
                }

                frame++;
                run.RunFrames(frame);
            }
        }

        void Press(string button, int settle = 4)
        {
            run.Held.Add(button);
            Advance(2);
            run.Held.Remove(button);
            Advance(settle);
        }

        byte barkSeq = 0;
        void SendBark(string text, byte duration)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            for (var i = 0; i < maxChars; i++)
            {
                run.SetByteAt(barkTextAddr + i, i < bytes.Length ? bytes[i] : 0);
            }

            run.SetByteAt(barkDurationAddr, duration);
            barkSeq++;
            run.SetByteAt(barkSeqAddr, barkSeq);
        }

        void SendReply(byte viewKind, byte pageIndex, byte pageCount, byte optionCount, string[] rows)
        {
            var seq = (byte)run.ByteAt(reqSeqAddr);
            for (var r = 0; r < 6; r++)
            {
                var bytes = r < rows.Length ? Encoding.ASCII.GetBytes(rows[r]) : [];
                for (var c = 0; c < cols; c++)
                {
                    run.SetByteAt(rowAddrs[r] + c, c < bytes.Length ? bytes[c] : 0);
                }
            }

            run.SetByteAt(viewKindAddr, viewKind);
            run.SetByteAt(pageIndexAddr, pageIndex);
            run.SetByteAt(pageCountAddr, pageCount);
            run.SetByteAt(optionCountAddr, optionCount);
            run.SetByteAt(respSeqAddr, seq);
        }

        while (!run.DisplayOn && frame < 30)
        {
            frame++;
            run.RunFrames(frame);
        }

        Assert.True(run.DisplayOn);
        heartbeat++;
        run.SetByteAt(heartbeatAddr, heartbeat);
        Advance(20);

        var leftCol = TextLeftColumn;
        // 2-row HUD: row 0 is PlayfieldRows - 1, row 1 (bark) is PlayfieldRows.
        var hudRow0 = PlayfieldRows - 1;
        var hudRow1 = PlayfieldRows;
        var coverTop = DialogueTop;
        var blankCell = (0, hudRow1);
        var coverSettle = CoverSettleFrames;

        // 1. Both HUD rows show: static "HP 3" on row 0 and AIBark on row 1.
        var initialBark = cols > 18 ? "WATCH THE CAVE TO THE EAST!" : "WATCH THE CAVE!";
        SendBark(initialBark, 240);
        Advance(16);
        AssertScreenText(run, [(1, hudRow0, "HP 3"), (leftCol, hudRow1, initialBark.PadRight(cols))], blankCell);

        // 2. Open AIDialogue: all 6 rows cover both HUD rows (rows 4 and 5 sit in the HUD's rows).
        var overHudRow1 = cols > 18 ? "OVER HUD ROW 1 ACROSS WIDTH" : "OVER HUD ROW 1";
        run.SetByteAt(ctxFields["openTalk"], 1);
        Advance(coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI
        SendReply(0, 0, 1, 1, ["LINE ONE OF SIX", "LINE TWO OF SIX", "LINE THREE", "LINE FOUR", "OVER HUD ROW 0", overHudRow1]);
        Advance(coverSettle);
        Assert.Equal(2, run.ByteAt(stateAddr)); // ShowingPage
        AssertScreenText(
            run,
            [
                (leftCol, coverTop, "LINE ONE OF SIX".PadRight(cols)),
                (leftCol, coverTop + 1, "LINE TWO OF SIX".PadRight(cols)),
                (leftCol, coverTop + 2, "LINE THREE".PadRight(cols)),
                (leftCol, coverTop + 3, "LINE FOUR".PadRight(cols)),
                (leftCol, hudRow0, "OVER HUD ROW 0".PadRight(cols)),
                (leftCol, hudRow1, overHudRow1.PadRight(cols)),
            ],
            blankCell);

        // 3. While covered, an incoming AIBark updates HUD row 1 unseen without clobbering the dialogue's bottom row.
        var unseenBark = cols > 18 ? "NEW WIDE BARK WHILE COVERED!" : "NEW BARK UNSEEN";
        SendBark(unseenBark, 240);
        Advance(16);
        AssertScreenText(run, [(leftCol, hudRow0, "OVER HUD ROW 0".PadRight(cols)), (leftCol, hudRow1, overHudRow1.PadRight(cols))], blankCell);

        // 4. Advance to menu and cancel with B.
        Press("a", settle: coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr)); // WaitingAI for menu ViewSwap
        SendReply(1, 0, 1, 1, ["YES", "", "", "", "", ""]);
        Advance(coverSettle);
        Assert.Equal(3, run.ByteAt(stateAddr)); // ChoosingOption
        Press("b", settle: coverSettle);
        Assert.Equal(0, run.ByteAt(stateAddr)); // Closed

        // 5. Closing restores both HUD rows, including the bark that arrived while covered.
        Advance(20);
        AssertScreenText(run, [(1, hudRow0, "HP 3"), (leftCol, hudRow1, unseenBark.PadRight(cols))], blankCell);

        // 6. Full 60-char (maxChars) bark pauses while Scene.IsCovered(), leaves dialogue intact, resumes to reveal char 59 (> 255 total frames), then clears.
        var blankBark = new string(' ', cols);
        void AdvanceUntilBark(string expected, int limit = MarqueeWaitFrames)
        {
            for (var waited = 0; ScreenTextMismatch(run, [(leftCol, hudRow1, expected)], blankCell) is not null; waited++)
            {
                Assert.True(
                    waited < limit,
                    $"HUD bark row never showed '{expected}' within {limit} frames: {ScreenTextMismatch(run, [(leftCol, hudRow1, expected)], blankCell)}");
                Advance(1);
            }
        }

        const string longBark = "WATCH OUT, SLIMES ARE HIDING UNDERNEATH THAT BIG BUSH BY YOU";
        Assert.Equal(60, longBark.Length);
        SendBark(longBark, 120);
        AdvanceUntilBark(longBark.Substring(0, cols));

        run.SetByteAt(ctxFields["openTalk"], 1);
        Advance(coverSettle);
        Assert.Equal(1, run.ByteAt(stateAddr));
        Assert.Equal(1, run.ByteAt(busyAddr));
        SendReply(0, 0, 1, 0, ["LINE ONE", "LINE TWO", "LINE THREE", "LINE FOUR", "OVER HUD ROW 0", overHudRow1]);
        Advance(coverSettle);
        AssertScreenText(run, [(leftCol, hudRow1, overHudRow1.PadRight(cols))], blankCell);

        // Stay covered for 360 frames (past every target's start hold + several steps): dialogue stays intact and bark
        // pauses.
        Advance(360);
        Assert.Equal(1, run.ByteAt(busyAddr));
        Assert.NotEqual(0, run.ByteAt(barkFramesAddr));
        AssertScreenText(run, [(leftCol, hudRow1, overHudRow1.PadRight(cols))], blankCell);

        // Close dialogue -> HUD restores at offset 0 (still in start hold), scrolls through char 59 (> 255 total frames), then clears.
        Press("b", settle: 2);
        Assert.Equal(0, run.ByteAt(stateAddr));
        Assert.Equal(0, run.ByteAt(busyAddr));
        AdvanceUntilBark(longBark.Substring(0, cols), limit: coverSettle);
        AdvanceUntilBark(longBark.Substring(1, cols));
        Assert.NotEqual(0, run.ByteAt(barkFramesAddr));
        AdvanceUntilBark(longBark.Substring(maxChars - cols, cols), limit: 400);
        Assert.NotEqual(0, run.ByteAt(barkFramesAddr));
        AdvanceUntilBark(blankBark);
        Assert.Equal(0, run.ByteAt(barkFramesAddr));

        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public async Task Host_and_MCP_server_drive_the_compiled_rom_end_to_end()
    {
        var build = DialogueProbeBuild;
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        var machine = run.Headless();
        var clock = machine.Clock;
        while (!run.DisplayOn && machine.Frames < 30)
        {
            clock.Step(1);
        }

        var transport = machine.Console();
        await using var runtime = new AIHostRuntime(
            manifest,
            transport,
            new EpisodicMemoryStore(clock: clock),
            Path.GetTempPath(),
            clock: clock);
        await using var mcp = await McpStdioClient.ServeAsync(runtime, transport);
        var requestId = 0;
        async Task<JsonObject> Request(string method, JsonObject parameters)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++requestId, ["method"] = method, ["params"] = parameters };
            var response = await mcp.RequestAsync(request.ToJsonString());
            return response!["result"]!.AsObject();
        }

        async Task<JsonObject> CallTool(string name, JsonObject arguments)
        {
            var result = await Request("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });
            Assert.False(result["isError"]!.GetValue<bool>(), result.ToJsonString());
            return result["structuredContent"]!.AsObject();
        }

        async Task Serve(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                clock.Step(1);
                await runtime.ServiceStepAsync();
            }
        }

        async Task Press(string button)
        {
            run.Held.Add(button);
            await Serve(2);
            run.Held.Remove(button);
            await Serve(CoverSettleFrames);
        }

        var dialogueTop = DialogueTop;
        var blankCell = (0, PlayfieldRows);

        // Heartbeat: the ROM reports AI.IsConnected() only once the host serves it.
        await Request("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" });
        Assert.Equal(0, run.ByteAt(manifest.Protocol.Fields.Connected));
        await Serve(4);
        Assert.Equal(1, run.ByteAt(manifest.Protocol.Fields.Connected));

        // State read: the MCP resource shows the live RAM of the exposed context.
        var ticksAddress = manifest.FindResource("ctx")!.Storage.Fields.Single(f => f.Name == "gameplayTicks").Storage.Address!.Value;
        var ctx = await Request("resources/read", new JsonObject { ["uri"] = "game://state/ctx" });
        var ctxValue = JsonNode.Parse(ctx["contents"]![0]!["text"]!.GetValue<string>())!["value"]!;
        Assert.Equal(run.ByteAt(ticksAddress), ctxValue["gameplayTicks"]!.GetValue<int>());
        Assert.True(ctxValue["gameplayTicks"]!.GetValue<int>() > 0);

        // Tool call and event ring: an actor action runs on the ROM, whose AI.Emit burst reaches game_wait_event in order.
        Assert.Equal("applied", (await CallTool("bell_ring", new JsonObject { ["count"] = 3 }))["status"]!.GetValue<string>());
        var waited = await CallTool("game_wait_event", new JsonObject { ["timeoutSeconds"] = 1 });
        Assert.Equal("event", waited["reason"]!.GetValue<string>());
        Assert.Equal(
            new[] { "Rang 0 10", "Rang 1 11", "Rang 2 12" },
            waited["events"]!.AsArray().Select(e => $"{e!["name"]} {e["arg0"]} {e["arg1"]}").ToArray());

        // Paginated dialogue: an action opens AIDialogue, the host splits the reply into pages, and A turns them.
        Assert.Equal("applied", (await CallTool("bell_talk", new JsonObject { ["speaker"] = 5 }))["status"]!.GetValue<string>());
        var request = await CallTool("game_wait_event", new JsonObject { ["timeoutSeconds"] = 2, ["onlyDialogue"] = true });
        Assert.Equal("dialogue", request["reason"]!.GetValue<string>());
        // The host wraps at the width and pages at the rows the ROM's manifest gives: ExpectedCols characters a row
        // (18 on GB/GG, 29 on SMS, 30 on NES), 6 rows a page on every target (#4284). A page the client splits itself
        // starts a page, and one longer than the box flows on to a page of its own: its seven lines make two pages, so
        // no word is lost (#4344).
        var cols = ExpectedCols;
        Assert.Equal(cols, manifest.Ui!.Dialogue!.Cols);
        var overflowingFirstPage = cols == 18
            ? "THE CAVE LIES EAST OF THE VILLAGE PAST THE OLD MILL AND THE DARK WOOD WHERE BATS SLEEP UNDER THE HILL BY THE OLD WELL"
            : "THE CAVE LIES EAST OF THE VILLAGE PAST THE OLD MILL AND THE DARK WOOD WHERE BATS SLEEP UNDER THE HIGH HILL BESIDE THE COLD RIVER AND THE MOSSY BRIDGE NEAR THE STONE GATE BY THE OLD WELL";
        (string[] Page1Rows, string Page2Row0) expected = cols switch
        {
            18 => (
                [
                    "THE CAVE LIES EAST",
                    "OF THE VILLAGE    ",
                    "PAST THE OLD MILL ",
                    "AND THE DARK WOOD ",
                    "WHERE BATS SLEEP  ",
                    "UNDER THE HILL BY ",
                ],
                "THE OLD WELL      "),
            29 => (
                [
                    "THE CAVE LIES EAST OF THE    ",
                    "VILLAGE PAST THE OLD MILL AND",
                    "THE DARK WOOD WHERE BATS     ",
                    "SLEEP UNDER THE HIGH HILL    ",
                    "BESIDE THE COLD RIVER AND THE",
                    "MOSSY BRIDGE NEAR THE STONE  ",
                ],
                "GATE BY THE OLD WELL         "),
            30 => (
                [
                    "THE CAVE LIES EAST OF THE     ",
                    "VILLAGE PAST THE OLD MILL AND ",
                    "THE DARK WOOD WHERE BATS SLEEP",
                    "UNDER THE HIGH HILL BESIDE THE",
                    "COLD RIVER AND THE MOSSY      ",
                    "BRIDGE NEAR THE STONE GATE BY ",
                ],
                "THE OLD WELL                  "),
            _ => throw new InvalidOperationException($"Unexpected dialogue column width: {cols}."),
        };
        var reply = await CallTool(
            "dialogue_reply",
            new JsonObject
            {
                ["pages"] = new JsonArray(overflowingFirstPage, "MIND THE BATS"),
            });
        Assert.Equal(3, reply["pageCount"]!.GetValue<int>());
        await Serve(CoverSettleFrames);
        (int Column, int Row, string Text)[] firstPage =
        [
            .. Enumerable.Range(0, 6).Select(r => (TextLeftColumn, dialogueTop + r, expected.Page1Rows[r])),
        ];

        AssertScreenText(run, firstPage, blankCell);
        await AssertMarkerAsync(run, () => Serve(1), "Page 1 of 3", leadsOn: true);

        // A reply that answers no request, while the player reads, writes nothing: the page stays, and so do the pages
        // after it (#4344). A preload waits for the box to close.
        var unrequested = await CallTool("dialogue_reply", new JsonObject { ["text"] = "SOMETHING ELSE ENTIRELY" });
        Assert.Equal("over", unrequested["status"]!.GetValue<string>());
        Assert.Equal("rejected_busy", (await CallTool("dialogue_preload", new JsonObject { ["text"] = "WATCH OUT" }))["status"]!.GetValue<string>());
        await Serve(CoverSettleFrames);
        AssertScreenText(run, firstPage, blankCell);

        // Nor does one while the turn to page 2 waits for the host: the turn shows page 2 of the reply the player reads.
        run.Held.Add("a");
        clock.Step(2);
        run.Held.Remove("a");
        clock.Step(2);
        Assert.Equal(manifest.Ui!.Dialogue!.States.WaitingAI, run.ByteAt(manifest.Ui.Dialogue.Fields.State));
        Assert.Equal("over", (await CallTool("dialogue_reply", new JsonObject { ["text"] = "SOMETHING ELSE ENTIRELY" }))["status"]!.GetValue<string>());
        await Serve(CoverSettleFrames);
        AssertScreenText(run, [(TextLeftColumn, dialogueTop, expected.Page2Row0), (TextLeftColumn, dialogueTop + 1, new string(' ', cols))], blankCell);
        await AssertMarkerAsync(run, () => Serve(1), "Page 2 of 3", leadsOn: true);

        // The last page of a reply with no options: A closes the box, so no marker shows (#4340).
        await Press("a");
        AssertScreenText(run, [(TextLeftColumn, dialogueTop, "MIND THE BATS".PadRight(cols)), (TextLeftColumn, dialogueTop + 1, new string(' ', cols))], blankCell);
        await AssertMarkerAsync(run, () => Serve(1), "Page 3 of 3", leadsOn: false);

        // Busy: an action called while the dialogue covers the screen is held, and a newer call replaces it.
        var eventHead = manifest.Protocol.Fields.EventHead;
        var headWhileBusy = run.ByteAt(eventHead);
        Assert.Equal("held", (await CallTool("bell_ring", new JsonObject { ["count"] = 2 }))["status"]!.GetValue<string>());
        Assert.Equal("held", (await CallTool("bell_ring", new JsonObject { ["count"] = 4 }))["status"]!.GetValue<string>());
        await Serve(CoverSettleFrames);
        Assert.Equal(headWhileBusy, run.ByteAt(eventHead));

        // Closing the dialogue with B frees the game: the host sends the newer action itself, with no further call from the
        // client.
        var dialogueState = manifest.Ui!.Dialogue!.Fields.State;
        var closed = manifest.Ui.Dialogue.States.Closed;
        run.Held.Add("b");
        await Serve(2);
        run.Held.Remove("b");
        var framesToClose = 0;
        while (run.ByteAt(dialogueState) != closed && framesToClose < CoverSettleFrames)
        {
            await Serve(1);
            framesToClose++;
        }

        Assert.Equal(closed, run.ByteAt(dialogueState));
        var framesToRing = 0;
        // The game's frame may end inside its loop that rings the bells: the host reads them as they are rung.
        while ((byte)(run.ByteAt(eventHead) - headWhileBusy) < 4 && framesToRing < CoverSettleFrames)
        {
            await Serve(1);
            framesToRing++;
        }

        Assert.InRange(framesToRing, 0, 2); // the action runs within a few frames of the dialogue closing
        Assert.Equal(4, (byte)(run.ByteAt(eventHead) - headWhileBusy));
        var rang = await CallTool("game_wait_event", new JsonObject { ["timeoutSeconds"] = 0 });
        Assert.Equal(
            new[] { "Rang 0 10", "Rang 1 11", "Rang 2 12", "Rang 3 13" },
            rang["events"]!.AsArray().Select(e => $"{e!["name"]} {e["arg0"]} {e["arg1"]}").ToArray());
        Assert.Equal(0, run.Resets);
    }

    // Two scenes the world probe activates (#4280), 64x4 tiles of 8x8 of the tile-pieces art: sky, with no class; a wall,
    // of class wall, along row 3; a door, of class door, which the maps do not place and Scene.SetTile draws; and a gate,
    // of class gate, at column 4 of row 1 of the town, and a coin, a collectible collected into sky, at column 8 of row 1
    // of the town, which the tileset marks remembered, so the scenes' memory keeps what the town shows there when the
    // game leaves it (#4307).
    private static readonly Lazy<string> WorldProbeMaps = new(() =>
    {
        object Property(string name, object value) => new { name, type = value is bool ? "bool" : "string", value };
        object Tile(int id, string name, string? type, params object[] more)
        {
            object[] properties = [Property("name", name), .. more];
            return new { id, type, properties };
        }

        object[] tiles =
        [
            Tile(0, "sky", null), Tile(1, "wall", "wall"), Tile(2, "door", "door"), Tile(3, "gate", "gate", Property("remembered", true)),
            Tile(4, "coin", null, Property("kind", "Coin"), Property("collected", "sky"), Property("remembered", true)),
        ];
        int[] Cells(bool town) => [.. Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : !town ? 1 : cell == 64 + 4 ? 4 : cell == 64 + 8 ? 5 : 1)];
        return CollectiblePrograms.Worlds("tile-pieces", 8, 64, 4, ("cave.tmj", Cells(town: false), tiles), ("town.tmj", Cells(town: true), tiles));
    });

    private const string WorldProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        SceneAsset Cave = Scene.Load("cave.tmj");
        SceneAsset Town = Scene.Load("town.tmj");

        enum TileKind { None, Coin }

        struct WorldCtx
        {
            u8 open;
            u8 take;
            u8 leave;
        }

        struct Opener : IAIActor
        {
            void Open(ref WorldCtx ctx)
            {
                ctx.open = 1;
            }

            void Take(ref WorldCtx ctx)
            {
                ctx.take = 1;
            }

            void Leave(ref WorldCtx ctx)
            {
                ctx.leave = 1;
            }
        }

        static class Probe
        {
            static WorldCtx ctx;
        }

        void Main()
        {
            Video.Init();
            AI.Expose("ctx", Probe.ctx);
            Scene.BeginActivate(Town);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Input.Poll();
                AI.Poll(ref Probe.ctx);
                if (Probe.ctx.open != 0)
                {
                    Probe.ctx.open = 0;
                    Scene.SetTile(32, 8, "door");
                }

                if (Probe.ctx.take != 0)
                {
                    Probe.ctx.take = 0;
                    Scene.Collect(64, 8, 8, 8, TileKind.Coin);
                }

                if (Probe.ctx.leave != 0)
                {
                    Probe.ctx.leave = 0;
                    Scene.BeginActivate(Cave);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                }

                Video.WaitVBlank();
            }
        }
        """;

    [Fact]
    public async Task The_host_sees_the_active_scene_as_Scene_SetTile_left_it_and_a_scene_left_as_its_memory_keeps_it()
    {
        var directory = WorldProbeMaps.Value;
        var build = BuildAI(WorldProbeProgram, directory);
        var bundle = AIBuiltGame.Bundle(build);
        var manifest = bundle.Manifest;
        var changes = manifest.World!.TileChanges!;
        var tile = changes.Fields.Single(field => field.Name == "changes").Storage.Element!.Fields.Single(field => field.Name == "tile").Storage;
        Assert.Equal(["door"], tile.EnumValues.Values);
        Assert.Equal(["Cave", "Town"], manifest.World.ActiveScene!.EnumValues.Values.Order(StringComparer.Ordinal));
        Assert.All(manifest.Assets.Scenes, scene => Assert.Equal(("scene", 0), (scene.Tiles!.Layer, scene.Tiles.FirstRow)));
        // The memory keeps a byte for each of the town's remembered cells, the gate's, whose value 1 shows the door, and
        // the coin's, which shows sky once taken, at 128, the first kind the game collects.
        AIStorageNode Field(AIStorageNode cell, string name) => cell.Fields.Single(field => field.Name == name).Storage;
        Assert.Equal(
            [("Town", 4L, 1L, "door"), ("Town", 8L, 1L, "door")],
            manifest.World.Memory!.Fields.Select(cell => (Field(cell.Storage, "scene").EnumValues.Values.Single(), Field(cell.Storage, "column").Value, Field(cell.Storage, "row").Value, Field(cell.Storage, "tile").EnumValues[1])));
        Assert.Equal("sky", Field(manifest.World.Memory.Fields[1].Storage, "tile").EnumValues[128]);
        Assert.DoesNotContain(128L, Field(manifest.World.Memory.Fields[0].Storage, "tile").EnumValues.Keys);
        // One that takes the coin and changes no tile describes the coin's byte and where it falls, and no change list.
        var collecting = AIBuiltGame.Manifest(BuildAI(WorldProbeProgram.Replace("Scene.SetTile(32, 8, \"door\");", string.Empty, StringComparison.Ordinal), directory));
        Assert.Null(collecting.World!.TileChanges);
        Assert.Equal(new Dictionary<long, string> { [128] = "sky" }, Field(Assert.Single(collecting.World.Memory!.Fields).Storage, "tile").EnumValues);
        Assert.All(collecting.Assets.Scenes, scene => Assert.Equal("scene", scene.Tiles!.Layer));
        // A program that neither changes a tile nor takes a collectible describes no change list nor memory; its scenes
        // still name the layer they are drawn from, which a host draws them from (#4464).
        var unchanging = AIBuiltGame.Manifest(BuildAI(WorldProbeProgram
            .Replace("Scene.SetTile(32, 8, \"door\");", string.Empty, StringComparison.Ordinal)
            .Replace("Scene.Collect(64, 8, 8, 8, TileKind.Coin);", string.Empty, StringComparison.Ordinal), directory));
        Assert.Null(unchanging.World);
        Assert.All(unchanging.Assets.Scenes, scene => Assert.Equal("scene", scene.Tiles!.Layer));

        var run = Target.Run(build);
        var machine = run.Headless();
        var clock = machine.Clock;
        // The first AI.Poll, once the town is active, writes the mailbox's header.
        while (run.ByteAt(manifest.Protocol.Fields.Magic) != manifest.Protocol.Magic && machine.Frames < 120)
        {
            clock.Step(1);
        }

        var transport = machine.Console();
        await using var runtime = new AIHostRuntime(manifest, transport, new EpisodicMemoryStore(clock: clock), bundle.Root, clock: clock);
        async Task Serve(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                clock.Step(1);
                await runtime.ServiceStepAsync();
            }
        }

        await Serve(20);
        var designed = runtime.GetWorldSummary();
        var before = await runtime.ReadWorldAsync();
        Assert.Equal(designed.Scenes.Select(scene => scene.Terrain), before.Scenes.Select(scene => scene.Terrain));
        Assert.All(before.Scenes, scene => Assert.Empty(scene.Changes));

        Assert.Equal(AICommandStatus.Applied, (await runtime.Session.ExecuteActionAsync("Opener", "Open", new Dictionary<string, object?>())).Status);
        await Serve(4);

        // The town's wall at column 4 of row 1 is a door now; every other cell, and the cave, is as Tiled drew it.
        var after = await runtime.ReadWorldAsync();
        var town = after.Scenes.Single(scene => scene.Name == "Town");
        var change = Assert.Single(town.Changes);
        Assert.Equal((4, 1, "door"), (change.Column, change.Row, change.Tile));
        Assert.Equal(["door"], change.Terrain);
        Assert.Equal(new Dictionary<string, int> { ["wall"] = 64, ["door"] = 1 }, town.Terrain);
        var cave = after.Scenes.Single(scene => scene.Name == "Cave");
        Assert.Empty(cave.Changes);
        Assert.Equal(designed.Scenes.Single(scene => scene.Name == "Cave").Terrain, cave.Terrain);

        // The game takes the coin and leaves for the cave: there, the town shows its gate as the door and the coin's cell
        // as the sky its memory keeps; the cave is as Tiled drew it.
        Assert.Equal(AICommandStatus.Applied, (await runtime.Session.ExecuteActionAsync("Opener", "Take", new Dictionary<string, object?>())).Status);
        await Serve(4);
        Assert.Equal(AICommandStatus.Applied, (await runtime.Session.ExecuteActionAsync("Opener", "Leave", new Dictionary<string, object?>())).Status);
        await Serve(30);
        Assert.Equal("Cave", (await runtime.Session.ReadWorldStateAsync())!.ActiveScene);
        var left = await runtime.ReadWorldAsync();
        Assert.Equal(
            [(4, 1, "door"), (8, 1, "sky")],
            left.Scenes.Single(scene => scene.Name == "Town").Changes.Select(cell => (cell.Column, cell.Row, cell.Tile)));
        Assert.Empty(left.Scenes.Single(scene => scene.Name == "Cave").Changes);

        // game://world reads the same live view.
        await using var mcp = await McpStdioClient.ServeAsync(runtime, transport);
        var read = JsonNode.Parse((await mcp.RequestAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "resources/read",
            ["params"] = new JsonObject { ["uri"] = "game://world" },
        }.ToJsonString()))!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!;
        var townJson = read["scenes"]!.AsArray().Single(scene => scene!["name"]!.GetValue<string>() == "Town")!;
        Assert.Equal("door", townJson["changes"]![0]!["tile"]!.GetValue<string>());
        Assert.Equal(0, run.Resets);
    }

    // Two scenes the collect probe activates (#4308), 64x4 tiles of 8x8 of the tile-pieces art: sky, named sky, with no
    // class; a wall, of class wall, along row 3; and a coin, of class coin, a Coin collected into sky, at columns 4 and 5
    // of row 2 of the town and at column 9 of row 2 of the cave.
    private static readonly Lazy<string> CollectProbeMaps = new(() =>
    {
        object Property(string name, string value) => new { name, type = "string", value };
        object[] tiles =
        [
            new { id = 0, properties = new[] { Property("name", "sky") } },
            new { id = 1, type = "wall", properties = Array.Empty<object>() },
            new { id = 2, type = "coin", properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
        ];
        int[] Cells(params int[] coins) => [.. Enumerable.Range(0, 64 * 4).Select(cell => cell / 64 == 3 ? 2 : cell / 64 == 2 && coins.Contains(cell % 64) ? 3 : 1)];
        return CollectiblePrograms.Worlds("tile-pieces", 8, 64, 4, ("cave.tmj", Cells(9), tiles), ("town.tmj", Cells(4, 5), tiles));
    });

    private const string CollectProbeProgram = """
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        enum TileKind { None, Coin }

        SceneAsset Cave = Scene.Load("cave.tmj");
        SceneAsset Town = Scene.Load("town.tmj");

        struct CollectCtx
        {
            u8 take;
        }

        struct Taker : IAIActor
        {
            void Take(ref CollectCtx ctx)
            {
                ctx.take = 1;
            }
        }

        static class Probe
        {
            static CollectCtx ctx;
        }

        void Main()
        {
            Video.Init();
            AI.Expose("ctx", Probe.ctx);
            Scene.BeginActivate(Town);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Input.Poll();
                AI.Poll(ref Probe.ctx);
                if (Probe.ctx.take != 0)
                {
                    Probe.ctx.take = 0;
                    Scene.Collect(32, 16, 8, 8, TileKind.Coin);
                }

                Video.WaitVBlank();
            }
        }
        """;

    [Fact]
    public async Task The_host_sees_the_collectibles_Scene_Collect_took_in_the_active_scene()
    {
        var directory = CollectProbeMaps.Value;
        var build = BuildAI(CollectProbeProgram, directory);
        var bundle = AIBuiltGame.Bundle(build);
        var manifest = bundle.Manifest;
        // Each scene's coins, each with its cell, its kind and the tile it shows once taken, and the active scene's byte; no
        // change list.
        AIStorageNode Field(AIStorageNode cell, string name) => cell.Fields.Single(field => field.Name == name).Storage;
        Assert.Equal(
            [("Cave", 9L, 2L, "Coin", "sky"), ("Town", 4L, 2L, "Coin", "sky"), ("Town", 5L, 2L, "Coin", "sky")],
            manifest.World!.Collectibles!.Fields
                .Select(cell => (Field(cell.Storage, "scene").EnumValues.Values.Single(), Field(cell.Storage, "column").Value, Field(cell.Storage, "row").Value, Field(cell.Storage, "kind").EnumValues.Values.Single(), Field(cell.Storage, "collected").EnumValues.Values.Single()))
                .Order());
        Assert.NotNull(manifest.World.ActiveScene);
        Assert.Null(manifest.World.TileChanges);

        var run = Target.Run(build);
        var machine = run.Headless();
        var clock = machine.Clock;
        // The first AI.Poll, once the town is active, writes the mailbox's header.
        while (run.ByteAt(manifest.Protocol.Fields.Magic) != manifest.Protocol.Magic && machine.Frames < 120)
        {
            clock.Step(1);
        }

        var transport = machine.Console();
        await using var runtime = new AIHostRuntime(manifest, transport, new EpisodicMemoryStore(clock: clock), bundle.Root, clock: clock);
        async Task Serve(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                clock.Step(1);
                await runtime.ServiceStepAsync();
            }
        }

        await Serve(20);
        var designed = runtime.GetWorldSummary();
        Assert.Equal(2, designed.Scenes.Single(scene => scene.Name == "Town").Terrain["coin"]);
        var before = await runtime.ReadWorldAsync();
        Assert.All(before.Scenes, scene => Assert.Empty(scene.Changes));

        Assert.Equal(AICommandStatus.Applied, (await runtime.Session.ExecuteActionAsync("Taker", "Take", new Dictionary<string, object?>())).Status);
        await Serve(4);

        // The town's coin at column 4 of row 2 is taken and shows sky; its other coin, and the cave's, stay.
        var after = await runtime.ReadWorldAsync();
        var townNow = after.Scenes.Single(scene => scene.Name == "Town");
        var taken = Assert.Single(townNow.Changes);
        Assert.Equal((4, 2, "sky"), (taken.Column, taken.Row, taken.Tile));
        Assert.Equal(new Dictionary<string, int> { ["wall"] = 64, ["coin"] = 1 }, townNow.Terrain);
        var cave = after.Scenes.Single(scene => scene.Name == "Cave");
        Assert.Empty(cave.Changes);
        Assert.Equal(designed.Scenes.Single(scene => scene.Name == "Cave").Terrain, cave.Terrain);

        // game://world reads the same live view.
        await using var mcp = await McpStdioClient.ServeAsync(runtime, transport);
        var read = JsonNode.Parse((await mcp.RequestAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "resources/read",
            ["params"] = new JsonObject { ["uri"] = "game://world" },
        }.ToJsonString()))!["result"]!["contents"]![0]!["text"]!.GetValue<string>())!;
        var townJson = read["scenes"]!.AsArray().Single(scene => scene!["name"]!.GetValue<string>() == "Town")!;
        Assert.Equal((4, "sky"), (townJson["changes"]![0]!["column"]!.GetValue<int>(), townJson["changes"]![0]!["tile"]!.GetValue<string>()));
        Assert.Equal(0, run.Resets);
    }

    private TargetBuild BuildUiProbe(string program)
    {
        var dir = Directory.CreateTempSubdirectory("retrosharp-ai-ui-");
        try
        {
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(dir.FullName, "font.png"));
            return BuildAI(program, dir.FullName);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // Over 40 frames of step, the more-text marker in the box's last cell, the right margin of its last row (#4268), shows
    // on some and is blank on others while A leads on from the page: it blinks, while the page stays. When A leads
    // nowhere, the cell stays blank on all 40.
    private async Task AssertMarkerAsync(ProgramRun run, Func<Task> step, string page, bool leadsOn)
    {
        var marker = (Column: TextLeftColumn + ExpectedCols, Row: DialogueTop + 5);
        var blank = (0, PlayfieldRows);
        var shown = 0;
        var hidden = 0;
        for (var i = 0; i < 40; i++)
        {
            await step();
            if (ScreenTextMismatch(run, [(marker.Column, marker.Row, ">")], blank) is null) { shown++; }
            if (ScreenTextMismatch(run, [(marker.Column, marker.Row, " ")], blank) is null) { hidden++; }
        }

        Assert.True(
            leadsOn ? shown > 0 && hidden > 0 : hidden == 40,
            $"{page}: the marker showed on {shown} frames and was blank on {hidden} of 40.");
    }

    /// <summary>
    /// What a menu row shows of a phrase scrolled to <paramref name="offset"/>, after its cursor cell (#4408):
    /// <paramref name="optionCols"/> of its characters and, in the box's right margin, '>' while it goes on past them.
    /// </summary>
    internal static string MenuWindow(string phrase, int offset, int optionCols = 17) =>
        phrase.PadRight(offset + optionCols)[offset..(offset + optionCols)] + (offset + optionCols < phrase.Length ? ">" : " ");

    private void AssertScreenText(ProgramRun run, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank)
    {
        var mismatch = ScreenTextMismatch(run, lines, blank);
        Assert.True(mismatch is null, mismatch);
    }

    private string? ScreenTextMismatch(ProgramRun run, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank) =>
        RuntimeTilemapSetCases.TextMismatch(
            run.ScreenPixel,
            run.ScreenRgb,
            lines,
            blank,
            columns: Target.ScreenWidth / 8,
            font: (TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), EmberwickFontCharacters));

    private TargetBuild BuildAI(string source, string? baseDirectory = null)
    {
        var libraries = SdkLibraryRegistry.FromDirectories(
        [
            TestRepository.Directory("sdk/RetroSharp.Portable2D"),
            TestRepository.Directory("sdk/RetroSharp.AI"),
        ]);
        var plugins = Portable2DTestLibrary.WithPortable2D(new SdkPluginRegistry([AIPlugin.Create()]));
        return Target.Build(source, baseDirectory: baseDirectory, libraries: libraries, plugins: plugins);
    }

    private static ushort ReadU16(ProgramRun run, int address) =>
        (ushort)(run.ByteAt(address) | (run.ByteAt(address + 1) << 8));

    private static void WriteU16(ProgramRun run, int address, ushort value)
    {
        run.SetByteAt(address, value & 0xFF);
        run.SetByteAt(address + 1, value >> 8);
    }
}

/// <summary>
/// The game bundle of a build with <c>RetroSharp.AI</c>, from the catalog its build renders (<see cref="AIPlugin.CatalogSuffix"/>),
/// which holds that one game: its manifest's text in memory, or the catalog written as the CLI's build writes it.
/// </summary>
internal static class AIBuiltGame
{
    /// <summary>
    /// The text of the bundle's manifest, <see cref="AIGameBundle.ManifestFileName"/>, in the bundle the catalog holds
    /// under the ROM's file name, <see cref="TargetBuild.RomFileName"/>.
    /// </summary>
    public static string ManifestJson(TargetBuild build) =>
        Catalog(build).Files!.Single(file => file.Path == build.RomFileName + "/" + AIGameBundle.ManifestFileName).Text!;

    /// <summary>The bundle's manifest, parsed.</summary>
    public static AIManifest Manifest(TargetBuild build) => AIManifestLoader.LoadFromJson(ManifestJson(build));

    /// <summary>
    /// The bundle, read from its catalog written in a new directory, which the test process deletes when it exits: its
    /// <see cref="AIGameBundle.Root"/> is the host's asset root. The files it copies must still be there.
    /// </summary>
    public static AIGameBundle Bundle(TargetBuild build)
    {
        var catalog = Directory.CreateTempSubdirectory("retrosharp-ai-catalog-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(catalog, recursive: true);
        return AIGameCatalog.Load(WriteCatalog(build, catalog)).Bundles.Single();
    }

    /// <summary>Writes the build's catalog sidecar into <paramref name="directory"/> and returns its path.</summary>
    public static string WriteCatalog(TargetBuild build, string directory)
    {
        foreach (var file in Catalog(build).Files!)
        {
            var path = Path.Combine(directory, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (file.Source is { } source)
            {
                File.Copy(source, path, overwrite: true);
            }
            else
            {
                File.WriteAllText(path, file.Text);
            }
        }

        return directory;
    }

    private static RetroSharp.Sdk.Plugin.SdkPluginSidecar Catalog(TargetBuild build) => build.Sidecars[AIPlugin.CatalogSuffix];
}
