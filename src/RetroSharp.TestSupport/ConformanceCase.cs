namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// What a conformance program does on one target: it leaves these values (<c>name=value</c> pairs, as
/// <see cref="CodegenRun{TMachine}.AssertValues"/> reads them), or its build fails with a message that
/// contains <see cref="Rejection"/>.
/// </summary>
internal sealed record ConformanceOutcome(string? Values, string? Rejection)
{
    public static ConformanceOutcome Leaves(string values) => new(values, null);

    public static ConformanceOutcome Rejects(string message) => new(null, message);
}

/// <summary>
/// A program that the Game Boy, NES and Master System test projects each run, and its outcome on each target, the
/// same unless a target differs in substance, with the directory of the Tiled worlds it loads (<see cref="Worlds"/>),
/// when it loads any.
/// </summary>
internal sealed record ConformanceCase(string Name, string Source, ConformanceOutcome GameBoy, ConformanceOutcome Nes, ConformanceOutcome MasterSystem)
{
    public ConformanceCase(string name, string source, ConformanceOutcome everywhere)
        : this(name, source, everywhere, everywhere, everywhere)
    {
    }

    /// <summary>The directory of the files the program loads, its worlds or its font, written once per test run; none for a program that loads none.</summary>
    public Lazy<string>? Worlds { get; init; }

    public ConformanceOutcome For(string target) => target switch
    {
        "Game Boy" => GameBoy,
        "NES" => Nes,
        "Master System" => MasterSystem,
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "No outcome for this target."),
    };

    public override string ToString() => Name;

    /// <summary>The names of <paramref name="cases"/>, for a theory that runs each.</summary>
    public static TheoryData<string> Names(IEnumerable<ConformanceCase> cases)
    {
        var names = new TheoryData<string>();
        foreach (var conformanceCase in cases)
        {
            names.Add(conformanceCase.Name);
        }

        return names;
    }

    /// <summary>
    /// Runs the program on a target, or builds it there, and checks the target's outcome; the run takes the program
    /// and the directory of the worlds it loads, if any.
    /// </summary>
    public void Assert<TMachine>(string target, Func<string, string?, CodegenRun<TMachine>> run)
    {
        var outcome = For(target);
        var worlds = Worlds?.Value;
        if (outcome.Rejection is { } rejection)
        {
            var error = Xunit.Assert.ThrowsAny<InvalidOperationException>(() => run(Source, worlds));
            Xunit.Assert.True(
                error.Message.Contains(rejection, StringComparison.Ordinal),
                $"{target}: '{Name}' failed with '{error.Message}', not with '{rejection}'.");
            return;
        }

        run(Source, worlds).AssertValues(outcome.Values!);
    }
}
