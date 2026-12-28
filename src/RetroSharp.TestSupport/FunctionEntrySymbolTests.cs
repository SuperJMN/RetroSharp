namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>
/// The symbol file <c>--symbols-out</c> writes names where each function begins (#4358), so a debugger stops there
/// when the function runs: <c>Main()</c>, a function's one shared body as <c>Add()</c>, and each copy a call expands
/// inline, the first as <c>Bump()</c> and the next as <c>Bump()~2</c>. Each target project derives a sealed class that
/// names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class FunctionEntrySymbolTests
{
    // Bump is small, so each call is a copy of it; Add is large enough for every target to emit it once and call it.
    private const string Source = """
        static class Tally { static u8 bumps; static u16 words; static u8 bytes; static u8 calls; }
        void Bump() { Tally.bumps++; }
        void Add(u16 far, u8 near, bool twice)
        {
            Tally.words += far;
            Tally.bytes += near;
            if (twice)
            {
                Tally.words += far;
                Tally.bytes += near;
            }
            Tally.words += 1;
            Tally.words -= 1;
            Tally.calls++;
        }
        void Main()
        {
            Bump();
            Bump();
            u16 first = 300;
            u8 step = 5;
            Add(first, step, false);
            Add(first + 1000, step + 2, true);
            u8 done = 1;
            while (true) { }
        }
        """;

    private static readonly (string Function, string State)[] Stops =
    [
        ("Main()", "Tally::bumps=0 Tally::calls=0"),
        ("Bump()", "Tally::bumps=0 Tally::calls=0"),
        ("Bump()~2", "Tally::bumps=1 Tally::calls=0"),
        ("Add()", "Tally::bumps=2 Tally::calls=0"),
    ];

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// <see cref="Source"/> built with the target's test banks of a few bytes, so its code spans switchable banks; it
    /// asserts that it does.
    /// </summary>
    internal abstract TargetBuild BuildInSmallBanks(string source);

    [Fact]
    public void A_debugger_stops_at_each_function_the_symbol_file_names_when_it_runs()
    {
        var called = Target.CalledFunctions(Source);
        Assert.True(called.Contains("Add") && !called.Contains("Bump"), $"The test needs Add shared and Bump expanded at each call; {Target.Name} shares {string.Join(", ", called)}.");
        AssertStopsAtEachFunction(Target.Build(Source));
    }

    // A function in a switchable bank is named with that bank, which the debugger finds mapped when it stops there.
    [Fact]
    public void A_debugger_stops_at_a_function_in_a_switchable_bank_with_that_bank_mapped()
    {
        var build = BuildInSmallBanks(Source);
        var symbols = SymbolFileProjection.ParseSymbols(build.Symbols);
        Assert.True(
            Stops.Any(stop => symbols.TryGetValue(stop.Function, out var entry) && entry.Bank is not null),
            $"No function the test stops at landed in a switchable bank of the {Target.Name} build: the test no longer names a bank.");
        AssertStopsAtEachFunction(build);
    }

    private void AssertStopsAtEachFunction(TargetBuild build)
    {
        var symbols = SymbolFileProjection.ParseSymbols(build.Symbols);
        var run = Target.Run(build);

        // The runtime clears the static fields before Main, so a stop that comes before that reads these bytes instead.
        foreach (var field in new[] { "Tally::bumps", "Tally::calls" })
        {
            run.SetByteAt(run.Variables[field].Address, 0x5A);
        }

        foreach (var (function, state) in Stops)
        {
            Assert.True(symbols.TryGetValue(function, out var entry), $"The {Target.Name} symbol file names no '{function}'.");
            run.RunUntilExecuting(entry);
            run.AssertValues(state);
        }

        Assert.DoesNotContain("Bump()~3", symbols.Keys);
    }
}
