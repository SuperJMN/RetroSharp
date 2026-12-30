using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class TypeAliasResolver
{
    // The C# names of the fixed-width integers, which every program may write for them.
    private static readonly IReadOnlyDictionary<string, string> BuiltInAliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["byte"] = "u8",
        ["sbyte"] = "i8",
        ["ushort"] = "u16",
        ["short"] = "i16",
    };

    /// <summary>The C# names of the fixed-width integers, which every program may write for them, as a type it knows.</summary>
    public static IEnumerable<string> BuiltInAliasNames => BuiltInAliases.Keys;

    /// <summary>
    /// Replaces each built-in alias, each enum whose values fit no byte and each opaque enum with the type that stores it,
    /// wherever a type is named, so every later pass and target sees that type and its width, in a program whose declared
    /// aliases are resolved already (<see cref="ResolveAliases(ProgramSyntax, NameBinding)"/>).
    /// </summary>
    public static ProgramSyntax Resolve(ProgramSyntax program, NameBinding binding) =>
        Resolve(program, null, binding.WideEnums()
            .Concat(program.Enums
                .Where(enumeration => enumeration.IsOpaque && binding.WideStorageOf(enumeration.Name) is null)
                .Select(enumeration => KeyValuePair.Create(enumeration.Name, "u8")))
            .ToDictionary(StringComparer.Ordinal));

    /// <summary>
    /// Replaces each built-in alias wherever a type is named, and keeps every enum's name: the passes up to the enum rule
    /// (<see cref="BoolConversionValidator"/>) read a wider enum as the enum it is, and type its values by the type that
    /// stores it (<see cref="ExpressionTypes.TypeResult.Declared"/>). <see cref="Resolve(ProgramSyntax, NameBinding)"/> stores it after
    /// them. The program's declared aliases are resolved already.
    /// </summary>
    public static ProgramSyntax ResolveAliases(ProgramSyntax program) => Resolve(program, null, new Dictionary<string, string>());

    /// <summary>
    /// <see cref="ResolveAliases(ProgramSyntax)"/> in a program that still declares aliases, each of which names the type
    /// the bind follows its chain to; the aliases themselves go.
    /// </summary>
    public static ProgramSyntax ResolveAliases(ProgramSyntax program, NameBinding binding) => Resolve(program, binding, new Dictionary<string, string>());

    private static ProgramSyntax Resolve(ProgramSyntax program, NameBinding? binding, IReadOnlyDictionary<string, string> wideEnums)
    {
        RejectBuiltInNames(program);
        var table = new AliasTable(program, binding, wideEnums.Count == 0 ? null : name => wideEnums.GetValueOrDefault(name));
        return (ProgramSyntax)new AliasRewriter(program, table.Resolve, wideEnums).Rewrite(program);
    }

    /// <summary>
    /// The type that stores each type <see cref="Resolve(ProgramSyntax, NameBinding)"/> replaces, each alias the program declares
    /// resolved as the bind follows it, for a program as written, which may have errors another pass reports: an enum
    /// whose values no integer type holds keeps its name, and so does an alias of a cycle.
    /// </summary>
    public static Func<string, string> Resolution(ProgramSyntax program, NameBinding binding) =>
        Resolution(program, binding, binding.WideStorageOf);

    internal static Func<string, string> Resolution(ProgramSyntax program, NameBinding binding, Func<string, string?>? wideEnum) =>
        new AliasTable(program, binding, wideEnum).Resolve;

    // A type the program declares cannot take a built-in alias's name. The message quotes the declaration as written,
    // keyword and name, so it lands on the declaration and not on a use of the name.
    private static void RejectBuiltInNames(ProgramSyntax program)
    {
        var declared = program.TypeAliases.Select(alias => ("type", alias.Name, (Syntax)alias))
            .Concat(program.Enums.Select(enumSyntax => ("enum", enumSyntax.Name, (Syntax)enumSyntax)))
            .Concat(program.Interfaces.Select(interfaceSyntax => ("interface", interfaceSyntax.Name, (Syntax)interfaceSyntax)))
            .Concat(program.Unions.Select(union => ("union", union.Name, (Syntax)union)))
            .Concat(program.Structs.Select(structSyntax => (structSyntax.DeclarationKind.Keyword(), structSyntax.Name, (Syntax)structSyntax)));
        foreach (var (keyword, name, declaration) in declared)
        {
            if (BuiltInAliases.TryGetValue(name, out var type))
            {
                throw Diagnostics.Error(
                    declaration.Span,
                    DiagnosticCodes.TypeAliasViolation,
                    $"Cannot declare '{keyword} {name}': '{name}' is a built-in name for {type}; rename the type.");
            }
        }
    }

    /// <summary>
    /// Resolves a type name through built-in integer aliases, <paramref name="wideEnum"/>, and <paramref name="target"/>
    /// (the resolved target of a declared alias, if any), recursively resolving each generic type argument.
    /// </summary>
    internal static string ResolveType(string type, Func<string, string?> target, Func<string, string?>? wideEnum = null) =>
        type == DeclarationSyntax.InferredTypeName ? type
        : !type.Contains('<') ? StoredName(type, wideEnum) ?? target(type) ?? type
        : ResolveReference(ClosedTypeReference.Parse(type), target, wideEnum).CanonicalName;

    private static ClosedTypeReference ResolveReference(
        ClosedTypeReference type,
        Func<string, string?> target,
        Func<string, string?>? wideEnum) =>
        type.TypeArguments.Count == 0 && StoredName(type.Name, wideEnum) is null && target(type.Name) is { } resolved
            ? ClosedTypeReference.Parse(resolved)
            : StoredReference(type, target, wideEnum);

    // A type whose head names no alias the program declares: its head the type that stores it, each argument resolved.
    private static ClosedTypeReference StoredReference(
        ClosedTypeReference type,
        Func<string, string?> target,
        Func<string, string?>? wideEnum) =>
        type.TypeArguments.Count == 0
            ? StoredName(type.Name, wideEnum) is { } storage ? ClosedTypeReference.Parse(storage) : type
            : ClosedTypeReference.Named(type.Name, type.TypeArguments.Select(argument => ResolveReference(argument, target, wideEnum)));

    private static string? StoredName(string name, Func<string, string?>? wideEnum) =>
        BuiltInAliases.TryGetValue(name, out var builtIn) ? builtIn : wideEnum?.Invoke(name);

    // Which type each name written as a type names: a built-in alias its integer type, a wide enum the type that stores it,
    // and an alias the program declares the type its last alias is written as, the alias the bind follows its chain to
    // (AliasTarget.LastOf), as this program spells that type, its arguments resolved the same way. The bind's aliases and
    // the program's are matched by name, which no lowering changes while the program declares them. An alias of a cycle
    // names no type, so it stays as written; the bind reports it. Resolving an argument ends: an alias reached again through
    // the arguments of the last alias of a chain would put that alias on a cycle, whose chain LastOf ends.
    private sealed class AliasTable
    {
        private readonly Func<string, string?>? wideEnum;
        private readonly IReadOnlyDictionary<string, TypeAliasSyntax> bound;
        private readonly IReadOnlyDictionary<string, string> spelled;
        private readonly Func<Syntax, NameSymbol?> symbolOf;
        private readonly Func<string, string?> lookup;
        private readonly Dictionary<string, string?> targets = new(StringComparer.Ordinal);

        public AliasTable(ProgramSyntax program, NameBinding? binding, Func<string, string?>? wideEnum)
        {
            if (binding is null && program.TypeAliases.Count != 0)
            {
                throw new InternalCompilerError($"Type alias '{program.TypeAliases[0].Name}' reached a pass that resolves types without the bind; resolve the aliases with the bind first.");
            }

            this.wideEnum = wideEnum;

            // A type name declared twice is DuplicateTypeNameValidator's error; the first declaration names the type.
            bound = FirstByName(binding?.Program.TypeAliases ?? []).ToDictionary(alias => alias.Name, alias => alias, StringComparer.Ordinal);
            spelled = FirstByName(program.TypeAliases).ToDictionary(alias => alias.Name, alias => alias.Type, StringComparer.Ordinal);
            symbolOf = binding is null ? _ => null : binding.SymbolOf;
            lookup = Target;
        }

        public string Resolve(string type) => ResolveType(type, lookup, wideEnum);

        private string? Target(string name)
        {
            if (!targets.TryGetValue(name, out var target))
            {
                targets[name] = target = spelled.ContainsKey(name) && Last(name) is { } last
                    ? StoredReference(ClosedTypeReference.Parse(spelled[last.Name]), lookup, wideEnum).CanonicalName
                    : null;
            }

            return target;
        }

        private TypeAliasSyntax? Last(string name)
        {
            if (!bound.TryGetValue(name, out var alias))
            {
                throw new InternalCompilerError($"Type alias '{name}' is no alias the bind found; a pass declared it after the bind.");
            }

            var last = AliasTarget.LastOf(alias, symbolOf);
            return last is null || spelled.ContainsKey(last.Name)
                ? last
                : throw new InternalCompilerError($"Type alias '{last.Name}', which '{name}' leads to, reached a pass that no longer declares it.");
        }

        private static IEnumerable<TypeAliasSyntax> FirstByName(IEnumerable<TypeAliasSyntax> aliases) =>
            aliases.DistinctBy(alias => alias.Name, StringComparer.Ordinal);
    }

    // Puts, wherever a type is named (a declaration's type, a parameter's, a cast's, a type argument and the rest), the
    // type that stores it, and drops the aliases themselves.
    private sealed class AliasRewriter(
        ProgramSyntax program,
        Func<string, string> resolve,
        IReadOnlyDictionary<string, string> storedEnums) : TypeReferenceRewriter
    {
        protected override string Resolve(string type, TypeSyntax? written) => resolve(type);

        protected override ProgramSyntax RewriteProgram(ProgramSyntax node)
        {
            var rewritten = base.RewriteProgram(node);
            return rewritten.TypeAliases.Count == 0 ? rewritten : rewritten.With(typeAliases: []);
        }

        // Here, while the names the developer wrote are known: union lowering sees only the stored types.
        protected override UnionSyntax RewriteUnion(UnionSyntax node)
        {
            var rewritten = base.RewriteUnion(node);
            var cases = rewritten.CaseTypes;
            for (var later = 1; later < cases.Count; later++)
            {
                var earlier = cases.Take(later).ToList().IndexOf(cases[later]);
                if (earlier >= 0 && node.CaseTypes[earlier] != node.CaseTypes[later])
                {
                    throw Diagnostics.Error(
                        node.Span,
                        DiagnosticCodes.TypeAliasViolation,
                        $"Fixed union '{node.Name}' declares case types '{node.CaseTypes[earlier]}' and '{node.CaseTypes[later]}', " +
                        $"which are both stored as '{cases[later]}'; case-to-union conversion would be ambiguous.");
                }
            }

            return rewritten;
        }

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            // Here, so the error names the enum rather than the u16 or i16 that would replace it.
            if (node.IsConstArray && storedEnums.TryGetValue(node.Type, out var storage) && storage != "u8")
            {
                throw ConstArrayLowerer.UnsupportedElementType(StaticMethodSpellings.Build(program).SpellVariable(node.Name) ?? node.Name, node.Type, node.Span);
            }

            return base.RewriteDeclaration(node);
        }
    }
}
