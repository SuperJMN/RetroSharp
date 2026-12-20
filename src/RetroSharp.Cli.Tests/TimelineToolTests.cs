namespace RetroSharp.Cli.Tests;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The timeline tool (<c>RetroSharp.Timeline</c>, #4362, #4370) on <c>samples/emberwick-ai</c> as the CLI builds it, with
/// the catalog of its game bundle and its symbols, on each target the tool runs: every frame a test checks comes from the
/// tool's output alone.
/// </summary>
public sealed class TimelineToolTests
{
    private const string SampleId = "emberwick-ai-fixture";

    private static readonly ConcurrentDictionary<string, Lazy<SampleBuild>> Builds = new(StringComparer.Ordinal);

    // ROMs that write video memory while the picture is drawn, every frame, and reset every 32 frames, by name.
    private static readonly Dictionary<string, byte[]> UnsafeLoops = new(StringComparer.Ordinal)
    {
        ["gb"] = GameBoySafetyLoopRom.Build(unsafeWrite: true, reset: true),
        ["sms-vram"] = MasterSystemLoop(MasterSystemSafetyLoopRom.Writes.VramOnLine64),
        ["sms-registers"] = MasterSystemLoop(MasterSystemSafetyLoopRom.Writes.RegistersOnLine64),
    };

    // The hero walks beside Lyra and talks with A, facing her; the host's client answers, B closes the box, the client sends
    // her to follow, and the hero walks away.
    [Theory]
    [InlineData("gb")]
    [InlineData("sms")]
    public async Task The_timeline_tool_shows_a_talk_its_box_closing_and_a_follow_each_at_its_frame(string target)
    {
        const string connected = "RetroSharp_AI___rs_ai_State::mailbox.connected";
        var (exit, lines, errors) = await RunTimelineTool(
            target,
            Sample(target).Rom,
            """
            [
              { "frames": 40 },
              { "frames": 16, "buttons": ["down"] },
              { "frames": 16, "buttons": ["left"] },
              { "frames": 10 },
              { "frames": 2, "buttons": ["a"] },
              { "frames": 12 },
              { "call": "dialogue_reply", "arguments": { "text": "Right behind you!" } },
              { "frames": 30 },
              { "frames": 2, "buttons": ["b"] },
              { "frames": 10 },
              { "call": "companion_follow" },
              { "frames": 120 },
              { "frames": 40, "buttons": ["right"] },
              { "frames": 20, "buttons": ["left"] }
            ]
            """,
            frames: 340,
            "--watch", connected, "--field", "player.body", "--field", "villager.x", "--field", "villager.mode", "--field", "dialogue");

        Assert.True(exit == 0, errors);
        int FrameOf(Func<JsonObject, bool> line, int after = 0) => lines.First(each => each["frame"]?.GetValue<int>() > after && line(each))["frame"]!.GetValue<int>();
        Func<JsonObject, bool> Event(string name) => line => (string?)line["event"] == name;
        Func<JsonObject, bool> Field(string name, object value) =>
            line => (string?)line["event"] == "field" && (string?)line["name"] == name && line["value"]!.ToJsonString() == JsonValue.Create(value)!.ToJsonString();
        Func<JsonObject, bool> Input(string button) =>
            line => (string?)line["event"] == "input" && line["buttons"]!.AsArray().Select(node => (string?)node).SequenceEqual([button]);
        Func<JsonObject, bool> Call(string tool) => line => (string?)line["event"] == "call" && (string?)line["name"] == tool;

        var talk = FrameOf(Input("a"));
        Assert.True(lines.Any(Field("player.body.x", 272)) && FrameOf(Field("player.body.x", 272)) < talk, "The hero no longer reaches Lyra's side before he talks.");
        Assert.True(FrameOf(Field(connected, "01")) < talk, "The host was not connected when the hero talked.");

        // The talk opens the box, waiting on the host, at the frame A is pressed; the reply shows at once.
        Assert.Equal(talk, FrameOf(Field("dialogue.state", "WaitingAI")));
        var reply = FrameOf(Call("dialogue_reply"));
        Assert.Equal(reply + 1, FrameOf(Field("dialogue.state", "ShowingPage")));
        Assert.Equal(reply + 1, FrameOf(Field("dialogue.rows[0]", "Right behind you!")));

        // B closes it at the frame it is pressed.
        var close = FrameOf(Input("b"));
        Assert.Equal(close, FrameOf(Field("dialogue.state", "Closed"), after: reply));

        // The follow applies within the call, in the frame whose tick the host's applied line carries, and Lyra moves only
        // once the hero walks away.
        var follow = lines.First(Field("villager.mode", "Follow"));
        Assert.InRange(follow["frame"]!.GetValue<int>(), close + 1, FrameOf(Call("companion_follow")));
        var applied = lines.Single(line => (string?)line["event"] == "command" && (string?)line["status"] == "applied");
        Assert.Equal(follow["tick"]!.GetValue<int>(), applied["tick"]!.GetValue<int>());
        var walkAway = FrameOf(Input("right"));
        var move = FrameOf(line => Event("field")(line) && (string?)line["name"] == "villager.x", after: follow["frame"]!.GetValue<int>());
        Assert.InRange(move, walkAway + 1, 340);

        // The fields are those the options name, and the watched symbol, which no --field names; the frames and the ROM's ticks of the tool's lines only go forwards, past
        // 255 too; and nothing reset or wrote video memory unsafely.
        Assert.All(
            lines.Where(Event("field")),
            line => Assert.Matches(@"^(RetroSharp_AI___rs_ai_State::mailbox\.connected|player\.body\.|villager\.x|villager\.mode|dialogue\.)", (string?)line["name"]));
        var stamped = lines.Where(line => line.ContainsKey("frame")).ToArray();
        Assert.True(stamped[^1]["tick"]!.GetValue<int>() > 255, "The run no longer reaches a tick past 255.");
        Assert.All(stamped.Zip(stamped.Skip(1)), pair =>
        {
            Assert.True(pair.First["frame"]!.GetValue<int>() <= pair.Second["frame"]!.GetValue<int>());
            Assert.True(pair.First["tick"]!.GetValue<int>() <= pair.Second["tick"]!.GetValue<int>());
        });
        Assert.DoesNotContain(lines, line => Event("unsafe_write")(line) || Event("reset")(line));
    }

    // #4460: a client looks at the screen while the player's talk waits for its reply. The look runs no frame and writes
    // nothing: every line of the run but the look's own (its call, and the host's trace of it, #4461) is the line of the
    // same talk with no look, the talk's view the host reads as the talk opens (#4462) included. On the Game Boy the
    // console gives its video memory, and the look's picture is the screen; the Master System's gives none, and the
    // picture is the scene drawn from its map (#4464).
    [Theory]
    [InlineData("gb", "screen")]
    [InlineData("sms", "map")]
    public async Task A_look_during_a_talk_leaves_the_talks_request_and_reply_as_they_are_without_it(string target, string source)
    {
        string Talk(string look) =>
            $$"""
            [
              { "frames": 40 },
              { "frames": 16, "buttons": ["down"] },
              { "frames": 16, "buttons": ["left"] },
              { "frames": 10 },
              { "frames": 2, "buttons": ["a"] },
              { "frames": 12 },
              {{look}}
              { "call": "dialogue_reply", "arguments": { "text": "Right behind you!" } },
              { "frames": 30 }
            ]
            """;
        var (exit, lines, errors) = await RunTimelineTool(target, Sample(target).Rom, Talk("""{ "call": "look" },"""), frames: 160, "--field", "dialogue");
        var (_, without, _) = await RunTimelineTool(target, Sample(target).Rom, Talk(""), frames: 160, "--field", "dialogue");

        Assert.True(exit == 0, errors);
        var look = lines.Single(line => (string?)line["event"] == "call" && (string?)line["name"] == "look");
        Assert.Equal("WaitingAI", lines.Last(line => (string?)line["name"] == "dialogue.state" && line["frame"]!.GetValue<int>() <= look["frame"]!.GetValue<int>())["value"]!.GetValue<string>());
        Assert.Equal(source, (string?)look["result"]!["source"]);
        Assert.Null(look["result"]!["missing"]);
        var traced = lines.Single(line => (string?)line["event"] == "look" && line["talk"] is null);
        Assert.Null(traced["missing"]);
        Assert.Equal(without.Select(line => line.ToJsonString()), lines.Where(line => line != look && line != traced).Select(line => line.ToJsonString()));
    }

    // #4402: the client sends Lyra to follow while the box is open, so the game holds the move; the host sends it again only
    // once B frees the game, and the move shows as three host lines. The steps after the call keep the frames they were
    // given, those the host runs while it waits for the game included. The run and the host are the same on every target.
    [Fact]
    public async Task The_timeline_tool_keeps_each_steps_frames_while_the_game_holds_a_move()
    {
        var (exit, lines, errors) = await RunTimelineTool(
            "gb",
            Sample("gb").Rom,
            """
            [
              { "frames": 40 },
              { "frames": 16, "buttons": ["down"] },
              { "frames": 16, "buttons": ["left"] },
              { "frames": 10 },
              { "frames": 2, "buttons": ["a"] },
              { "frames": 12 },
              { "call": "dialogue_reply", "arguments": { "text": "Right behind you!" } },
              { "call": "companion_follow" },
              { "frames": 30 },
              { "frames": 2, "buttons": ["b"] },
              { "frames": 10 },
              { "frames": 40, "buttons": ["right"] }
            ]
            """,
            frames: 240,
            "--field", "villager.mode", "--field", "dialogue.state");

        Assert.True(exit == 0, errors);
        int FrameOf(Func<JsonObject, bool> line) => lines.First(line)["frame"]!.GetValue<int>();
        Func<JsonObject, bool> Input(params string[] buttons) =>
            line => (string?)line["event"] == "input" && line["buttons"]!.AsArray().Select(node => (string?)node).SequenceEqual(buttons);

        var follow = lines.Single(line => (string?)line["event"] == "call" && (string?)line["name"] == "companion_follow");
        Assert.Equal("held", follow["result"]!["status"]!.GetValue<string>());
        var called = follow["frame"]!.GetValue<int>();
        var close = FrameOf(Input("b"));
        Assert.Equal(called + 30 + 1, close);
        Assert.Equal(close + 2, FrameOf(line => Input()(line) && line["frame"]!.GetValue<int>() > close));
        Assert.Equal(close + 2 + 10, FrameOf(Input("right")));
        Assert.Equal(
            ["sent", "held", "applied"],
            lines.Where(line => (string?)line["event"] == "command").Select(line => (string?)line["status"]));
        Assert.InRange(FrameOf(line => (string?)line["event"] == "field" && (string?)line["name"] == "villager.mode" && (string?)line["value"] == "Follow"), close, close + 3);
    }

    // #4403: the hero stands still from power-on while the client sends Lyra twice to a point: first where she stands, so
    // her walk ends while the call waits for the game, then beside her, so it ends after the call. The run shows what a
    // client waiting on the host would get: the ROM's CompanionStopped event in the frame each walk ends, and the host's
    // player_idle observation once he has stood six seconds since the host connected, within two of its samples.
    [Fact]
    public async Task The_timeline_tool_shows_the_roms_events_and_the_hosts_observations_at_their_frames()
    {
        const string connected = "RetroSharp_AI___rs_ai_State::mailbox.connected";
        var (exit, lines, errors) = await RunTimelineTool(
            "gb",
            Sample("gb").Rom,
            """
            [
              { "frames": 40 },
              { "call": "companion_go_to", "arguments": { "targetX": 256, "targetY": 272 } },
              { "frames": 20 },
              { "call": "companion_go_to", "arguments": { "targetX": 224, "targetY": 272 } }
            ]
            """,
            frames: 600,
            "--watch", connected, "--field", "player.body.x", "--field", "player.body.y", "--field", "villager.goal");

        Assert.True(exit == 0, errors);
        int FrameOf(JsonObject line) => line["frame"]!.GetValue<int>();
        var arrived = lines.Where(line => (string?)line["event"] == "field" && (string?)line["name"] == "villager.goal" && (string?)line["value"] == "Arrived").Select(FrameOf).ToArray();
        var calls = lines.Where(line => (string?)line["event"] == "call").Select(FrameOf).ToArray();
        Assert.True(arrived.Length == 2 && arrived[0] == calls[0] && arrived[1] > calls[1], "The walks no longer end one within its call and one after it.");
        var stopped = lines.Where(line => (string?)line["event"] == "rom_event" && (string?)line["name"] == "CompanionStopped").Select(FrameOf);
        Assert.Equal(arrived, stopped);

        // The ROM sets mailbox.connected on the frame after the host connects (writing hostHeartbeat and taking its first sample).
        var still = Math.Max(
            lines.Where(line => (string?)line["event"] == "field" && (string?)line["name"] is "player.body.x" or "player.body.y").Max(FrameOf),
            lines.Where(line => (string?)line["event"] == "field" && (string?)line["name"] == connected).Max(FrameOf) - 1);
        var idle = lines.Single(line => (string?)line["event"] == "synthetic_event" && (string?)line["name"] == "player_idle");
        Assert.InRange(FrameOf(idle), still + 360, still + 360 + 24);
    }

    // #4466: Lyra notices a new sight with no `notable` in Tiled. The hero stands a minute where the game starts, walks up
    // to the signpost (notable) and back, east to the lake (whose tiles nothing marks) and back, waits past the cooldown of
    // new sights and walks there and back again, then starts a new game from the bag (Start, A held) and walks to the lake once more.
    [Fact]
    public async Task The_hero_first_coming_near_the_lake_is_one_new_sight_in_a_game_and_the_signpost_one_wake()
    {
        var (exit, lines, errors) = await RunTimelineTool(
            "gb",
            Sample("gb").Rom,
            """
            [
              { "frames": 40 },
              { "frames": 3600 },
              { "frames": 16, "buttons": ["up"] },
              { "frames": 56, "buttons": ["right"] },
              { "frames": 60 },
              { "frames": 56, "buttons": ["left"] },
              { "frames": 16, "buttons": ["down"] },
              { "frames": 30 },
              { "frames": 160, "buttons": ["right"] },
              { "frames": 30 },
              { "frames": 160, "buttons": ["left"] },
              { "frames": 1300 },
              { "frames": 160, "buttons": ["right"] },
              { "frames": 30 },
              { "frames": 160, "buttons": ["left"] },
              { "frames": 30 },
              { "frames": 2, "buttons": ["start"] },
              { "frames": 20 },
              { "frames": 150, "buttons": ["a"] },
              { "frames": 90 },
              { "frames": 160, "buttons": ["right"] },
              { "frames": 30 }
            ]
            """,
            frames: 6500,
            "--field", "none");

        Assert.True(exit == 0, errors);
        int FrameOf(JsonObject line) => line["frame"]!.GetValue<int>();
        var inputs = lines.Where(line => (string?)line["event"] == "input").Select(FrameOf).ToArray();
        var newGames = lines.Where(line => (string?)line["event"] == "rom_event" && (string?)line["name"] == "NewGame").Select(FrameOf).ToArray();
        var wakes = lines.Where(line => (string?)line["event"] == "synthetic_event" && (string?)line["name"] is "player_sees_new" or "player_finds").ToArray();
        IReadOnlyList<string> Between(int from, int to) =>
            wakes.Where(line => FrameOf(line) >= from && FrameOf(line) < to).Select(line => $"{line["name"]} {line["thing"]}".Trim()).ToList();

        // A minute standing where the game starts; the signpost, which is notable; the lake, the first time and then again
        // once the cooldown of the first sight has passed, so only the lake's tiles being seen keeps it from being new;
        // after the new game, the lake.
        var (up, firstLake, secondLake, newGameLake) = (inputs[0], inputs[6], inputs[10], inputs[^2]);
        Assert.Equal(2, newGames.Length);
        var firstSight = wakes.Where(line => (string?)line["name"] == "player_sees_new").Select(FrameOf).First();
        Assert.True(secondLake - firstSight >= 1200, "The hero no longer comes back to the lake after the new sights' cooldown.");
        Assert.True(up - newGames[0] >= 3600, "The hero no longer stands a minute where the game starts.");
        Assert.Empty(Between(0, up));
        Assert.Equal<string>(["player_finds signpost"], Between(up, firstLake));
        Assert.Equal<string>(["player_sees_new"], Between(firstLake, secondLake));
        Assert.Empty(Between(secondLake, newGames[1]));
        Assert.Equal<string>(["player_sees_new"], Between(newGames[1], 6500));
        Assert.True(newGameLake > newGames[1], "The new game no longer begins before the hero walks to the lake again.");
        Assert.Equal(["water"], Assert.IsType<JsonArray>(wakes[^1]["terrain"]).Select(terrain => (string?)terrain));
    }

    // #4451: the host reads the world from the maps of the game bundle beside the ROM: the hero walks down to the boulder
    // south of where he starts and stands there, and the observation that he stands still names the terrain around him.
    [Fact]
    public async Task The_timeline_tool_reads_the_terrain_around_the_hero_from_the_maps_of_the_bundle_beside_the_rom()
    {
        var (exit, lines, errors) = await RunTimelineTool(
            "gb",
            Sample("gb").Rom,
            """
            [
              { "frames": 40 },
              { "frames": 90, "buttons": ["down"] }
            ]
            """,
            frames: 520,
            "--field", "none");

        Assert.True(exit == 0, errors);
        var idle = lines.Single(line => (string?)line["event"] == "synthetic_event" && (string?)line["name"] == "player_idle");
        Assert.Equal(["boulder"], Assert.IsType<JsonArray>(idle["terrain"]).Select(terrain => (string?)terrain));
    }

    // A ROM that writes video memory while the picture is drawn, every frame, and jumps to its reset vector every 32
    // frames: the tool flags each write, with its memory, address and line, and each reset, at its frame. The Game Boy's
    // writes VRAM and OAM on line 0; the Master System's VRAM, or color 0 and register 8 (the X scroll), on line 64, and
    // the Game Gear runs the same ROM. (The ROM's boot after each reset turns the display on wherever the reset left the
    // beam, which the tool flags too, as a register 1 write.) The tool needs a game bundle; the sample's stands in, whose host
    // finds no mailbox in this ROM and waits, as it waits before any ROM's first frames.
    [Theory]
    [InlineData("gb", "gb", "vram", "$9800", 0, 0)]
    [InlineData("gb", "gb", "oam", "$FE00", 0, 0)]
    [InlineData("sms", "sms-vram", "vram", "$3800", 64, 65)]
    [InlineData("sms", "sms-registers", "cram", "$0000", 64, 65)]
    [InlineData("sms", "sms-registers", "vdp", "$0008", 64, 65)]
    [InlineData("gg", "sms-vram", "vram", "$3800", 64, 65)]
    public async Task The_timeline_tool_flags_each_unsafe_video_write_and_reset(
        string target, string loop, string memory, string address, int firstLine, int lastLine)
    {
        var (exit, lines, errors) = await RunTimelineTool(target, UnsafeLoops[loop], "[]", frames: 70);

        Assert.True(exit == 0, errors);
        var writes = lines
            .Where(line => (string?)line["event"] == "unsafe_write" && (string?)line["memory"] == memory && (string?)line["address"] == address)
            .ToArray();
        Assert.All(writes, write => Assert.InRange(write["line"]!.GetValue<int>(), firstLine, lastLine));
        Assert.InRange(writes.Select(write => write["frame"]!.GetValue<int>()).Distinct().Count(), 60, 70);
        Assert.InRange(lines.Count(line => (string?)line["event"] == "reset"), 1, 3);
    }

    // Start held on the Game Gear reaches the game, as its own button: the pad state the runtime polls changes while it is
    // held, and back once it is let go (on the Master System, Pause is an interrupt instead).
    [Fact]
    public async Task The_timeline_tool_holds_start_on_the_game_gear()
    {
        const string held = "RetroSharp_Portable2D_Input::held";
        // The watched symbol prints anyway; --field, which names no field of the sidecar, leaves it the only field.
        var (exit, lines, errors) = await RunTimelineTool(
            "gg", Sample("gg").Rom, """[{ "frames": 40 }, { "frames": 6, "buttons": ["start"] }, { "frames": 10 }]""", frames: 56, "--watch", held, "--field", held);

        Assert.True(exit == 0, errors);
        var states = lines.Where(line => (string?)line["event"] == "field").Select(line => (Frame: line["frame"]!.GetValue<int>(), Value: (string?)line["value"])).ToArray();
        Assert.Contains(states, state => state.Frame is >= 41 and <= 46 && state.Value != "00");
        Assert.Equal("00", states.Last().Value);
    }

    // A step or a watch the run cannot play is refused before the first frame, with what it can play. WramEcho names the
    // echo of the Game Boy's work RAM, $E000, which the machine keeps as no RAM of its own; Main() is code, on every target.
    [Theory]
    [InlineData("gb", """[{ "call": "companion_fly" }]""", "", "no host tool 'companion_fly'; the host offers", "companion_follow")]
    [InlineData("gb", """[{ "call": "game_wait_event" }]""", "", "no host tool 'game_wait_event'; the host offers", "companion_follow")]
    [InlineData("gb", """[{ "frames": 2, "buttons": ["jump"] }]""", "", "unknown buttons 'jump'; use", "select")]
    [InlineData("gb", "[]", "WramEcho", "'WramEcho' ($E000-$E000) is outside the RAM the run reads", "$C000-$DFFF and $FF80-$FFFE")]
    [InlineData("sms", "[]", "Main()", "'Main()' ($", "is outside the RAM the run reads, $C000-$DFFF.")]
    public async Task The_timeline_tool_refuses_a_step_it_cannot_play_and_names_what_it_can(
        string target, string timeline, string watch, string refusal, string offered)
    {
        var (exit, lines, errors) = await RunTimelineTool(target, Sample(target).Rom, timeline, frames: 10, watch == "" ? [] : ["--watch", watch]);

        Assert.Equal(3, exit);
        Assert.Empty(lines);
        Assert.Contains(refusal, errors, StringComparison.Ordinal);
        Assert.Contains(offered, errors, StringComparison.Ordinal);
    }

    // The tool reads a function the symbol file names with its bank, BB:AAAA, as the debuggers do, and refuses to watch it:
    // its code lies in ROM, outside the RAM the run reads.
    [Fact]
    public async Task The_timeline_tool_refuses_to_watch_a_function_the_symbol_file_names_with_its_bank()
    {
        var banked = RetroSharp.Sdk.CompilerModel.SymbolFileProjection.ParseSymbols(Sample("gb").Symbols)
            .FirstOrDefault(symbol => symbol.Value.Bank is not null);
        Assert.True(banked.Key is not null, "The Game Boy sample's symbol file names no function with a bank: the test no longer reads one.");

        var (exit, lines, errors) = await RunTimelineTool("gb", Sample("gb").Rom, "[]", frames: 10, "--watch", banked.Key);

        Assert.Equal(3, exit);
        Assert.Empty(lines);
        Assert.Contains($"'{banked.Key}' (${banked.Value.Address:X4}-${banked.Value.Address:X4}) is outside the RAM the run reads", errors, StringComparison.Ordinal);
    }

    // A Game Boy ROM that stops the machine stops the run at that frame, with exit 3 and the lines until then: one runs an
    // opcode the SM83 lacks, one starts an OAM DMA and goes on outside high RAM, where the CPU cannot fetch during it.
    [Theory]
    [InlineData(new byte[] { 0xD3 }, "Unsupported SM83 opcode")]                 // no SM83 opcode
    [InlineData(new byte[] { 0x3E, 0xC0, 0xE0, 0x46, 0x00 }, "OAM DMA is active")] // ld a,$C0; ldh ($46),a; nop
    public async Task The_timeline_tool_stops_with_exit_3_at_the_frame_a_rom_stops_the_machine(byte[] code, string fault)
    {
        var rom = new byte[0x8000];
        code.CopyTo(rom, 0x0100);

        var (exit, _, errors) = await RunTimelineTool("gb", rom, "[]", frames: 10);

        Assert.Equal(3, exit);
        Assert.StartsWith("Frame 1: the ROM stopped the machine: ", errors, StringComparison.Ordinal);
        Assert.Contains(fault, errors, StringComparison.Ordinal);
    }

    // The steps after the last frame do not run: the follow called past it is never sent.
    [Fact]
    public async Task The_timeline_tool_plays_no_step_past_its_last_frame()
    {
        var (exit, lines, errors) = await RunTimelineTool(
            "gb", Sample("gb").Rom, """[{ "frames": 5 }, { "call": "companion_follow" }]""", frames: 5, "--field", "villager.mode");

        Assert.True(exit == 0, errors);
        Assert.NotEmpty(lines);
        Assert.DoesNotContain(lines, line => (string?)line["event"] is "call" or "command");
    }

    [Fact]
    public async Task The_timeline_tool_without_a_frame_count_exits_2_with_its_usage()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();

        var exit = await RetroSharp.Timeline.TimelineTool.RunAsync(["--rom", "game.gb", "--timeline", "timeline.json"], output, errors);

        Assert.Equal(2, exit);
        Assert.Empty(output.ToString());
        Assert.StartsWith("--frames is required.", errors.ToString(), StringComparison.Ordinal);
        Assert.Contains("Usage: RetroSharp.Timeline", errors.ToString(), StringComparison.Ordinal);
    }

    private static byte[] MasterSystemLoop(MasterSystemSafetyLoopRom.Writes writes) =>
        MasterSystemSafetyLoopRom.Build(writes, reset: true, RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout.Interrupts.FramePending);

    private static SampleBuild Sample(string target) => Builds.GetOrAdd(target, _ => new Lazy<SampleBuild>(() => Build(target))).Value;

    // The sample as the CLI builds it for a target: its ROM, the files of the catalog the build writes beside it, by path in
    // the catalog, and its symbols.
    private static SampleBuild Build(string target)
    {
        var sample = ManifestBuilds.Samples().Single(entry => entry.Id == SampleId);
        var output = Directory.CreateTempSubdirectory("retrosharp-timeline-build-");
        try
        {
            var pluginPaths = ManifestBuilds.StagePlugins(sample, Path.Combine(output.FullName, "plugins"));
            var log = new StringWriter();
            var exit = CliRunner.Run(ManifestBuilds.Arguments(TestRepository.Root(), sample, target, output.FullName, pluginPaths), log, log);
            Assert.True(exit == 0, $"{SampleId} does not build for {target}:\n{log}");
            var rom = Path.Combine(output.FullName, SampleId + SupportedTargets.Find(target)!.RomExtension);
            return new SampleBuild(File.ReadAllBytes(rom), BuiltCatalog.BesideRom(rom), File.ReadAllText(rom + ".sym"));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    // Runs the timeline tool on a ROM, beside which it finds the sample's catalog for a target, with the sample's symbols.
    private static async Task<(int Exit, IReadOnlyList<JsonObject> Lines, string Errors)> RunTimelineTool(
        string target, byte[] rom, string timeline, int frames, params string[] options)
    {
        var build = Sample(target);
        var directory = Directory.CreateTempSubdirectory("retrosharp-timeline-");
        try
        {
            var romPath = Path.Combine(directory.FullName, SampleId + SupportedTargets.Find(target)!.RomExtension);
            await File.WriteAllBytesAsync(romPath, rom);
            build.Catalog.WriteTo(romPath + AIGameBundle.CatalogSuffix);

            var symbolsPath = Path.Combine(directory.FullName, $"{SampleId}.sym");
            await File.WriteAllTextAsync(symbolsPath, build.Symbols);
            var timelinePath = Path.Combine(directory.FullName, "timeline.json");
            await File.WriteAllTextAsync(timelinePath, timeline);
            using var output = new StringWriter();
            using var errors = new StringWriter();
            var exit = await RetroSharp.Timeline.TimelineTool.RunAsync(
                [
                    "--rom", romPath, "--timeline", timelinePath, "--frames", frames.ToString(CultureInfo.InvariantCulture),
                    "--symbols", symbolsPath, .. options,
                ],
                output,
                errors);
            var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();
            return (exit, lines, errors.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed record SampleBuild(byte[] Rom, BuiltCatalog Catalog, string Symbols);
}
