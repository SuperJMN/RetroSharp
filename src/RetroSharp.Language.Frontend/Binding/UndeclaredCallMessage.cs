using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The function whose names <see cref="NameBinder"/> binds, as its author spells it, in the namespace of the file that
/// declares it, and its receiver, if it has one; or code no function holds, spelled empty: the top-level code
/// (<see cref="None"/>) and a type's initializers, in its type's namespace.
/// </summary>
internal sealed record Caller(string Spelling, string? Namespace, CallerReceiver? Receiver)
{
    public static Caller None { get; } = new("", null, null);

    /// <summary>The names are read in a top-level declaration's factory arguments, not in a function.</summary>
    public bool IsDeclaration { get; init; }

    /// <summary>Where the names are read, as a message says it: <c>'Main'</c>, or <c>the declaration of 'Background'</c>.</summary>
    public string Place => IsDeclaration ? $"the declaration of '{Spelling}'" : $"'{Spelling}'";
}

/// <summary>
/// The receiver of a caller: its type, and the name of the <c>this</c> parameter of a function that declares one, or
/// none for an instance method, which calls its type's methods by their names alone.
/// </summary>
internal sealed record CallerReceiver(string Type, string? Name);

/// <summary>
/// What the error of a call of a function no scope declares says: the function as its author wrote it and the function
/// that calls it, and what to write: the function another namespace declares with that name, else the function the
/// caller can call with that name, else the types whose method has that name, else the declared function whose name
/// is closest, if one is close, else a declaration.
/// </summary>
internal sealed class UndeclaredCallMessage
{
    private readonly ProgramSyntax program;
    private readonly IReadOnlyDictionary<string, string> types;
    private readonly IReadOnlyDictionary<string, string> functions;
    private readonly IReadOnlyDictionary<string, DeclarationSymbol> authored;
    private readonly Lazy<IReadOnlyList<Candidate>> callable;

    /// <param name="program">The program, whose classes are still as written.</param>
    /// <param name="types">Each type of the program as its author spells it, by its lowered name.</param>
    /// <param name="namespaces">The namespace of each type composition recorded one for, by its lowered name.</param>
    /// <param name="functions">Each function composition renamed as its author spells it.</param>
    /// <param name="authored">The author's name and namespace of each function composition renamed.</param>
    public UndeclaredCallMessage(
        ProgramSyntax program,
        IReadOnlyDictionary<string, string> types,
        IReadOnlyDictionary<string, string> namespaces,
        IReadOnlyDictionary<string, string> functions,
        IReadOnlyDictionary<string, DeclarationSymbol> authored)
    {
        this.program = program;
        this.types = types;
        this.functions = functions;
        this.authored = authored;

        // The functions an author calls by name, as the author spells them: a static method as 'Geometry.Axis', also
        // matched by its method name alone, and a function a namespace declares by its bare name.
        callable = new(() => program.Functions
            .Where(function => !function.IsCompilerGenerated && function.Parameters.FirstOrDefault() is not { IsReceiver: true })
            .Select(function => authored.GetValueOrDefault(function.Name) is { } author
                ? new Candidate(Spelled(function.Name), author.Name, author.Namespace, author.Name)
                : new Candidate(function.Name, function.Name, null, null))
            .Concat(program.Aggregates.SelectMany(source => source.StaticMethods
                .Where(method => !method.IsCompilerGenerated)
                .Select(method => new Candidate(
                    $"{types.GetValueOrDefault(source.Name) ?? source.Name}.{method.Name}",
                    method.Name,
                    namespaces.GetValueOrDefault(source.Name),
                    null))))
            .Distinct()
            .ToList());
    }

    public string Of(string name, Caller caller)
    {
        var called = caller.Spelling.Length == 0 ? "" : caller.IsDeclaration ? $" called in {caller.Place}" : $" called in function '{caller.Spelling}'";
        var elsewhere = authored.Values.Where(symbol => symbol.Name == name && symbol.Namespace != caller.Namespace)
            .Select(symbol => symbol.Namespace)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (elsewhere.Count != 0)
        {
            // A local or a type can hide the first name of a qualified call. A using opens the namespace directly.
            var open = elsewhere.Count == 1 ? "Open it" : "Open only one of them";
            var directives = string.Join(" or ", elsewhere.Select(path => $"'using {path};'"));
            return $"Function '{name}'{called} is declared in {string.Join(" and ", elsewhere)}. {open} with {directives} at the top of this file.";
        }

        var closest = Closest(name, caller);
        if (closest is { Distance: 0 })
        {
            return $"Function '{name}'{called} is not declared; call '{closest.Value.Spelling}', or declare '{name}'.";
        }

        var owners = program.Aggregates
            .Where(source => source.InstanceMethods.Any(method => !method.IsCompilerGenerated && method.Name == name))
            .Select(source => $"'{types.GetValueOrDefault(source.Name) ?? source.Name}'")
            .Order(StringComparer.Ordinal)
            .ToList();
        if (owners.Count != 0)
        {
            return $"Function '{name}'{called} is a method of {string.Join(" and ", owners)}; call it on a receiver of type {string.Join(" or ", owners)}, or declare '{name}'.";
        }

        return closest is { } close
            ? $"Function '{name}'{called} is not declared; call '{close.Spelling}', or declare '{name}'."
            : $"Function '{name}'{called} is not declared; declare it, or call a function the program declares.";
    }

    private string Spelled(string function) => functions.GetValueOrDefault(function) ?? function;

    // The declared spelling nearest the name, if a few edits reach it, in the form the call site can write, and how
    // many; of equally near ones, the caller's own namespace first.
    private (string Spelling, int Distance)? Closest(string name, Caller caller) => callable.Value
        .Concat(OfReceiver(caller.Receiver))
        .Select(candidate => (
            Spelling: candidate.AuthorName is { } author && candidate.Namespace == caller.Namespace ? author : candidate.Spelling,
            candidate.Namespace,
            Distance: Math.Min(Distance(name, candidate.Spelling), Distance(name, candidate.Method))))
        .Where(candidate => candidate.Distance <= Math.Max(1, name.Length / 3))
        .OrderBy(candidate => candidate.Distance)
        .ThenBy(candidate => candidate.Namespace == caller.Namespace ? 0 : 1)
        .ThenBy(candidate => candidate.Spelling, StringComparer.Ordinal)
        .Select(candidate => ((string, int)?)(candidate.Spelling, candidate.Distance))
        .FirstOrDefault();

    // What the caller calls on its receiver: an instance method, its type's methods, by their names alone; a function
    // with a 'this' parameter, those methods and the other functions that take a receiver of its type, through that
    // parameter, as 'h.Bump'.
    private IEnumerable<Candidate> OfReceiver(CallerReceiver? receiver)
    {
        if (receiver is null)
        {
            return [];
        }

        var methods = program.Aggregates.Where(source => source.Name == receiver.Type)
            .SelectMany(source => source.InstanceMethods)
            .Where(method => !method.IsCompilerGenerated)
            .Select(method => method.Name);
        if (receiver.Name is null)
        {
            return methods.Distinct(StringComparer.Ordinal).Select(method => new Candidate(method, method, null, null));
        }

        return methods
            .Concat(program.Functions
                .Where(function => !function.IsCompilerGenerated
                                   && function.Parameters.FirstOrDefault() is { IsReceiver: true } self
                                   && self.Type == receiver.Type)
                .Select(function => authored.GetValueOrDefault(function.Name)?.Name ?? function.Name))
            .Distinct(StringComparer.Ordinal)
            .Select(method => new Candidate($"{receiver.Name}.{method}", method, null, null));
    }

    // The fewest single-character insertions, deletions and substitutions that turn one name into the other.
    private static int Distance(string first, string second)
    {
        var previous = Enumerable.Range(0, second.Length + 1).ToArray();
        for (var i = 1; i <= first.Length; i++)
        {
            var current = new int[second.Length + 1];
            current[0] = i;
            for (var j = 1; j <= second.Length; j++)
            {
                var substitution = previous[j - 1] + (first[i - 1] == second[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j], current[j - 1]) + 1);
            }

            previous = current;
        }

        return previous[second.Length];
    }

    // A function as its author spells it and by its method name alone, the namespace of its file or type, and the
    // author's bare name, which a caller in that namespace writes.
    private sealed record Candidate(string Spelling, string Method, string? Namespace, string? AuthorName);
}
