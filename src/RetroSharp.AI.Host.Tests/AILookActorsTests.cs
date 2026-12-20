namespace RetroSharp.AI.Host.Tests;

using Xunit;

/// <summary>
/// The actors a look's caption names (#4463), on a console that gives no video memory: the host reads the fields the
/// manifest's <c>placed</c> gives for each actor the game exposes.
/// </summary>
public sealed class AILookActorsTests
{
    private const ushort Foes = 0xD400;
    private const ushort Chief = 0xD440;

    // Three slots of a union of Slime (tag 0: x, y as i16 at +1 and +3, live at +5) and Bat (tag 1: x, y as u8 at +2 and
    // +3, live at +4), eight bytes apart, and a chief outside any array.
    private static readonly AIPlacedActor[] Placed =
    [
        new("foes", "Slime", Leaf(Foes + 1, "i16", 3), Leaf(Foes + 3, "i16", 3), Leaf(Foes + 5, "bool", 3), [new(Leaf(Foes, "u8", 3), 0)]),
        new("foes", "Bat", Leaf(Foes + 2, "u8", 3), Leaf(Foes + 3, "u8", 3), Leaf(Foes + 4, "bool", 3), [new(Leaf(Foes, "u8", 3), 1)]),
        new("chief", "Chief", Leaf(Chief, "i16", null), Leaf(Chief + 2, "i16", null), Leaf(Chief + 4, "bool", null), []),
    ];

    // A slot is an actor while its union holds the actor's case and its active field is set: a live slime, a live bat
    // whose bytes would read as a live slime's too, a dead slime, and the chief, each at its own position. With no
    // picture none has a place in one.
    [Fact]
    public async Task A_look_lists_each_live_actor_of_the_case_its_slot_holds_at_the_position_its_fields_give()
    {
        var ram = new InMemoryEmulatorTransport();
        var runtime = Runtime(ram);
        WriteSlime(ram, slot: 0, x: 300, y: -4, live: true);
        Write(ram, Foes + 8, 1);
        Write(ram, Foes + 8 + 2, 200);
        Write(ram, Foes + 8 + 3, 40);
        Write(ram, Foes + 8 + 4, 1);
        Write(ram, Foes + 8 + 5, 1);
        WriteSlime(ram, slot: 2, x: 64, y: 64, live: false);
        ram.WriteUInt16(Chief, 500);
        ram.WriteUInt16(Chief + 2, 96);
        Write(ram, Chief + 4, 1);

        var look = await runtime.LookAsync(new AILookRequest(AILookForm.Screen));
        Write(ram, Chief + 4, 0);
        Write(ram, Foes + 5, 0);
        Write(ram, Foes + 8 + 4, 0);
        var none = await runtime.LookAsync(new AILookRequest(AILookForm.Screen));

        Assert.Null(look.Picture);
        Assert.Equal(
            [
                new AILookPlaced("Slime", "foes", 0, 300, -4, null),
                new AILookPlaced("Bat", "foes", 1, 200, 40, null),
                new AILookPlaced("Chief", "chief", null, 500, 96, null),
            ],
            look.Actors);
        Assert.Equal(
            """[{"name":"Slime","resource":"foes","slot":0,"x":300,"y":-4},{"name":"Bat","resource":"foes","slot":1,"x":200,"y":40},{"name":"Chief","resource":"chief","x":500,"y":96}]""",
            AIToolExecutor.BuildLookJson(look)["actors"]!.ToJsonString());
        Assert.Empty(none.Actors);
        Assert.False(AIToolExecutor.BuildLookJson(none).ContainsKey("actors"));
    }

    // The tool says which names the caption's actors can have, only for a game that places some.
    [Fact]
    public void The_look_tool_names_the_actors_a_game_places()
    {
        string Look(AIManifest manifest) => new AIToolCatalog(manifest, roleFilter: null, includeWaitEvent: false).Tools.Single(tool => tool.Name == "look").Description;
        var plain = TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false, includePerception: true);

        Assert.Contains("actors lists the live sprites the game names (Slime, Bat, Chief)", Look(plain with { Placed = [.. Placed, Placed[0]] }));
        Assert.DoesNotContain("actors", Look(plain));
    }

    private static AIHostRuntime Runtime(InMemoryEmulatorTransport ram)
    {
        TestFixtures.InitializeValidMailbox(ram, tick: 10, appliedCmdSeq: 0);
        var clock = new FakeAIHostClock();
        return new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false, includePerception: true) with { Placed = Placed },
            ram,
            new EpisodicMemoryStore(clock: clock),
            Path.GetTempPath(),
            clock: clock);
    }

    private static void WriteSlime(InMemoryEmulatorTransport ram, int slot, int x, int y, bool live)
    {
        var at = Foes + (slot * 8);
        Write(ram, at, 0);
        ram.WriteUInt16((ushort)(at + 1), unchecked((ushort)x));
        ram.WriteUInt16((ushort)(at + 3), unchecked((ushort)y));
        Write(ram, at + 5, live ? 1 : 0);
    }

    private static void Write(InMemoryEmulatorTransport ram, int address, int value) => ram.WriteByte((ushort)address, (byte)value);

    private static AIStorageNode Leaf(int address, string wireType, int? length) => new(
        AIStorageKind.Scalar,
        wireType,
        wireType,
        "WRAM",
        (ushort)address,
        wireType == "i16" ? 2 : 1,
        length,
        length is null ? null : 8,
        new Dictionary<long, string>(),
        null,
        [],
        null,
        []);
}
