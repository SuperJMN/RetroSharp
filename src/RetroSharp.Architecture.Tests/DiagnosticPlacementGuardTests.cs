namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Text.RegularExpressions;
using RetroSharp.LanguageServer;

/// <summary>
/// A diagnostic is placed where the compiler put it, from its node (#2428). Code that presents diagnostics never looks for
/// a position itself, so a diagnostic without a place stays without one. The rule is read from the compiled code of the
/// CLI and the language server: code that reads the message of a diagnostic or of a check report (its text), or that
/// builds a placed diagnostic (<c>BuildDiagnostic</c>, <c>LocatedDiagnostic</c>: the sink a
/// locator must reach, whatever form the message travels in) must not, nor anything it calls, lambdas and iterators
/// included, search text or a document's tokens for a position (<see cref="Regex"/>, <c>IndexOf</c>, the position lookups of <see cref="SourceDocument"/>).
/// </summary>
public sealed class DiagnosticPlacementGuardTests
{
    private static readonly Assembly Cli = typeof(RetroSharp.Cli.CliRunner).Assembly;
    private static readonly Assembly Server = typeof(CheckReport).Assembly;
    private static readonly Assembly[] Presenters = [Cli, Server];

    // Everything the rule depends on is resolved here, and a missing symbol (renamed, moved) fails the run instead of
    // silently emptying the rule.
    private static readonly MethodBase[] MessageReaders =
    [
        Getter<RetroSharp.Core.Diagnostic>(nameof(RetroSharp.Core.Diagnostic.Message)),
        Getter<CheckDiagnostic>(nameof(CheckDiagnostic.Message)),
        Getter<CheckReport>(nameof(CheckReport.Error)),
        Getter<TargetCheck>(nameof(TargetCheck.Errors)),
    ];

    private static readonly Type[] PlacedDiagnosticSinks =
    [
        Cli.GetType("RetroSharp.Cli.BuildDiagnostic", throwOnError: true)!,
        Server.GetType("RetroSharp.LanguageServer.LocatedDiagnostic", throwOnError: true)!,
    ];

    private static MethodBase Getter<T>(string property) =>
        typeof(T).GetProperty(property)?.GetMethod ?? throw new InvalidOperationException($"{typeof(T).FullName}.{property} no longer exists; update the guard.");

    [Fact]
    public void Code_that_reads_a_diagnostic_message_does_not_search_text_or_tokens_for_a_position()
    {
        var members = Presenters
            .SelectMany(assembly => assembly.GetTypes())
            .SelectMany(ArchitectureSymbolAssertions.ExecutableMembers)
            .ToArray();
        var reached = Reachable(members.Where(member => ArchitectureSymbolAssertions.CalledMethods(member).Any(IsMessageReadOrPlacedDiagnosticBuilt)), members);

        var violations = reached
            .SelectMany(member => ArchitectureSymbolAssertions.CalledMethods(member)
                .Where(IsPositionSearch)
                .Select(searched => $"{member.DeclaringType?.FullName}.{member.Name} calls {searched.DeclaringType?.Name}.{searched.Name}"))
            .Distinct()
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Code that reads the text of a diagnostic, and what it calls, must take the diagnostic's place from the diagnostic and print one " +
            "without a place as it is; it must not look for a position by matching a message or reading a document:\n" + string.Join('\n', violations));
    }

    /// <summary>
    /// What <paramref name="start"/> runs: the methods of these assemblies it calls, transitively, and, for a lambda, local
    /// function or iterator the compiler generated (a type it creates), every member of that generated type.
    /// </summary>
    private static IReadOnlyCollection<MethodBase> Reachable(IEnumerable<MethodBase> start, IReadOnlyList<MethodBase> all)
    {
        var known = all.ToDictionary(member => (member.Module, member.MetadataToken));
        var reached = new Dictionary<(Module, int), MethodBase>();
        var pending = new Stack<MethodBase>(start);
        while (pending.TryPop(out var member))
        {
            if (!reached.TryAdd((member.Module, member.MetadataToken), member))
            {
                continue;
            }

            foreach (var called in ArchitectureSymbolAssertions.CalledMethods(member))
            {
                var callees = called.DeclaringType is { } type && type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)
                    ? known.Values.Where(other => other.DeclaringType == type)
                    : known.TryGetValue((called.Module, called.MetadataToken), out var found) ? [found] : [];
                // A document's own members are the lookups the rule bans, not code that presents diagnostics.
                foreach (var callee in callees.Where(callee => callee.DeclaringType != typeof(SourceDocument)))
                {
                    pending.Push(callee);
                }
            }
        }

        return reached.Values;
    }

    private static bool IsMessageReadOrPlacedDiagnosticBuilt(MethodBase called) =>
        MessageReaders.Any(reader => reader == called)
        || (PlacedDiagnosticSinks.Contains(called.DeclaringType)
            && (called.IsConstructor || called.Name == "<Clone>$"));

    private static bool IsPositionSearch(MethodBase called) =>
        called.DeclaringType == typeof(Regex)
        || (called.DeclaringType == typeof(string) && called.Name.Contains("IndexOf", StringComparison.Ordinal))
        || (called.DeclaringType == typeof(MemoryExtensions) && called.Name.Contains("IndexOf", StringComparison.Ordinal))
        || (called.DeclaringType == typeof(SourceDocument) && called.Name is not ("Parse" or "get_Path" or "get_Text" or "get_SyntaxErrors"));
}
