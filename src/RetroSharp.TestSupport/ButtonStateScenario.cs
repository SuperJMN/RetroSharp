namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A target's pad as <see cref="ButtonStateScenario"/> drives it: the portable buttons it has, by the lower-case
/// names <see cref="ButtonStateScenario.Buttons"/> gives them, how to hold a set of them, how to run until the
/// program's poll count reaches a value, and how to read a variable, a byte or a little-endian word by its size.
/// </summary>
internal sealed record ButtonStatePad(
    IReadOnlyList<string> Buttons,
    Action<IReadOnlyCollection<string>> Hold,
    Action<byte> RunUntilPolls,
    Func<string, int> Value);

/// <summary>
/// The state of the buttons answers alike on every target (#1651): after each poll, a button is down while held,
/// pressed on the first poll it is held, released on the first poll it is not, and its hold ticks count the polls in a
/// row it is held, up to 255, and go back to 0 when it is let go. The scenario holds each button the pad has alone,
/// all of them together, lets some go, and holds one past 255 polls, and checks every button's four answers after
/// each poll. The Game Boy, NES, Master System and Game Gear projects run it through their pads; what a poll reads
/// from the hardware stays in each project.
/// </summary>
internal static class ButtonStateScenario
{
    /// <summary>The portable buttons in <c>Button</c> order, each with its bit in <c>down</c>, <c>pressed</c> and <c>released</c>.</summary>
    public static IReadOnlyList<string> Buttons { get; } = ["a", "b", "select", "start", "right", "left", "up", "down"];

    /// <summary>
    /// Polls once a frame, then gathers each button's down, pressed and released answers into a mask, stores its hold
    /// ticks into a word, and counts the poll last.
    /// </summary>
    public static string Program { get; } = $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 down = 0;
            u8 pressed = 0;
            u8 released = 0;
        {{string.Join("\n", Buttons.Select(button => $"    i16 {Ticks(button)} = 0;"))}}
            u8 polls = 0;

            while (true)
            {
                Video.WaitVBlank();
                Input.Poll();
                down = 0;
                pressed = 0;
                released = 0;
        {{string.Join("\n", Buttons.Select(Reads))}}
                polls += 1;
            }
        }
        """;

    public static void Run(ButtonStatePad pad)
    {
        var polls = 0;
        var all = pad.Buttons;
        string[] none = [];

        Poll(none, none, none);
        foreach (var button in all)
        {
            Poll([button], [button], none, (button, 1));
            Poll([button], none, none, (button, 2));
            Poll(none, none, [button]);
        }

        string[] letGo = ["a", "right"];
        var kept = all.Except(letGo).ToArray();
        Poll(all, all, none, [.. all.Select(button => (button, 1))]);
        Poll(kept, none, letGo, [.. kept.Select(button => (button, 2))]);
        Poll(none, none, kept);

        Poll(["b"], ["b"], none, ("b", 1));
        PollsHolding("b", 253, ticks: 254);
        PollsHolding("b", 1, ticks: 255);
        PollsHolding("b", 45, ticks: 255);
        Poll(none, none, ["b"]);
        Poll(["b"], ["b"], none, ("b", 1));

        // Holds these buttons for the next poll: the down ones.
        void Poll(IReadOnlyCollection<string> held, IReadOnlyCollection<string> pressed, IReadOnlyCollection<string> released, params (string Button, int Ticks)[] ticks)
        {
            pad.Hold(held);
            polls++;
            pad.RunUntilPolls((byte)polls);
            Assert.Equal(State(held, pressed, released, ticks), Observed());
        }

        void PollsHolding(string button, int count, int ticks)
        {
            polls += count;
            pad.RunUntilPolls((byte)polls);
            Assert.Equal(State([button], [], [], [(button, ticks)]), Observed());
        }

        string Observed() =>
            $"down={pad.Value("down"):X2} pressed={pad.Value("pressed"):X2} released={pad.Value("released"):X2} "
            + string.Join(' ', Buttons.Select(button => $"{button}={pad.Value(Ticks(button))}"))
            + $" after poll {polls}";

        string State(IEnumerable<string> down, IEnumerable<string> pressed, IEnumerable<string> released, (string Button, int Ticks)[] ticks) =>
            $"down={Mask(down):X2} pressed={Mask(pressed):X2} released={Mask(released):X2} "
            + string.Join(' ', Buttons.Select(button => $"{button}={ticks.Where(tick => tick.Button == button).Sum(tick => tick.Ticks)}"))
            + $" after poll {polls}";
    }

    private static int Mask(IEnumerable<string> buttons) => buttons.Sum(button => 1 << Bit(button));

    private static int Bit(string button) => Buttons.ToList().IndexOf(button);

    private static string Ticks(string button) => "ticks" + char.ToUpperInvariant(button[0]) + button[1..];

    private static string Reads(string button)
    {
        var name = char.ToUpperInvariant(button[0]) + button[1..];
        var bit = 1 << Bit(button);
        return $$"""
                    if (Input.IsDown(Button.{{name}})) { down += {{bit}}; }
                    if (Input.WasPressed(Button.{{name}})) { pressed += {{bit}}; }
                    if (Input.WasReleased(Button.{{name}})) { released += {{bit}}; }
                    {{Ticks(button)}} = Input.HoldTicks(Button.{{name}});
            """;
    }
}
