using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Structural type identity used while closing generic declarations. Runtime-facing AST nodes
/// continue to carry the canonical name after specialization has erased generic syntax.
/// </summary>
internal sealed class ClosedTypeReference : IEquatable<ClosedTypeReference>
{
    private ClosedTypeReference(string name, IReadOnlyList<ClosedTypeReference> typeArguments)
    {
        Name = name;
        TypeArguments = typeArguments;
        CanonicalName = typeArguments.Count == 0
            ? name
            : $"{name}<{string.Join(",", typeArguments.Select(argument => argument.CanonicalName))}>";
    }

    public string Name { get; }
    public IReadOnlyList<ClosedTypeReference> TypeArguments { get; }
    public string CanonicalName { get; }

    public static ClosedTypeReference Named(
        string name,
        IEnumerable<ClosedTypeReference>? typeArguments = null) =>
        new(name, typeArguments?.ToList() ?? []);

    public static ClosedTypeReference Parse(string text)
    {
        var parser = new Parser(text);
        var result = parser.ParseType();
        if (!parser.AtEnd)
        {
            throw new InternalCompilerError($"Type '{text}' is not a representable closed type.");
        }

        return result;
    }

    public ClosedTypeReference Substitute(IReadOnlyDictionary<string, ClosedTypeReference> substitutions)
    {
        if (TypeArguments.Count == 0 && substitutions.TryGetValue(Name, out var substituted))
        {
            return substituted;
        }

        return TypeArguments.Count == 0
            ? this
            : Named(Name, TypeArguments.Select(argument => argument.Substitute(substitutions)));
    }

    /// <summary>
    /// Whether a type that names the parameters closes to the actual one, each parameter standing for one type or number
    /// throughout, which the substitutions record: <c>ActorSlots&lt;T,N&gt;</c> closes to <c>ActorSlots&lt;Enemy,4&gt;</c>.
    /// </summary>
    public static bool Unify(
        ClosedTypeReference pattern,
        ClosedTypeReference actual,
        IReadOnlySet<string> parameterNames,
        IDictionary<string, ClosedTypeReference> substitutions)
    {
        if (pattern.TypeArguments.Count == 0 && parameterNames.Contains(pattern.Name))
        {
            if (substitutions.TryGetValue(pattern.Name, out var prior))
            {
                return prior.Equals(actual);
            }

            substitutions[pattern.Name] = actual;
            return true;
        }

        return pattern.Name == actual.Name
               && pattern.TypeArguments.Count == actual.TypeArguments.Count
               && pattern.TypeArguments.Zip(actual.TypeArguments).All(pair =>
                   Unify(pair.First, pair.Second, parameterNames, substitutions));
    }

    public bool ContainsAny(IReadOnlySet<string> names) =>
        TypeArguments.Count == 0 && names.Contains(Name)
        || TypeArguments.Any(argument => argument.ContainsAny(names));

    public bool Equals(ClosedTypeReference? other) =>
        other is not null && string.Equals(CanonicalName, other.CanonicalName, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ClosedTypeReference other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(CanonicalName);
    public override string ToString() => CanonicalName;

    private sealed class Parser(string text)
    {
        private int offset;
        public bool AtEnd => offset == text.Length;

        public ClosedTypeReference ParseType()
        {
            var start = offset;
            while (offset < text.Length && (char.IsLetterOrDigit(text[offset]) || text[offset] is '_' or '.' or ':'))
            {
                offset++;
            }

            if (start == offset)
            {
                throw new InternalCompilerError($"Type '{text}' is not a representable type reference.");
            }

            var name = text[start..offset];
            if (offset == text.Length || text[offset] != '<')
            {
                return Named(name);
            }

            offset++;
            var arguments = new List<ClosedTypeReference>();
            while (true)
            {
                arguments.Add(ParseType());
                if (offset >= text.Length)
                {
                    throw new InternalCompilerError($"Type '{text}' has an unterminated type argument list.");
                }

                if (text[offset] == '>')
                {
                    offset++;
                    break;
                }

                if (text[offset] != ',')
                {
                    throw new InternalCompilerError($"Type '{text}' has an invalid type argument list.");
                }

                offset++;
            }

            return Named(name, arguments);
        }
    }
}
