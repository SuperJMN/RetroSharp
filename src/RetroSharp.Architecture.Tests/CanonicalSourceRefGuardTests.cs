namespace RetroSharp.Architecture.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Parser;

public sealed class CanonicalSourceRefGuardTests
{
    [Fact]
    public void Canonical_source_marks_every_caller_visible_aggregate_mutation_ref()
    {
        var violations = CanonicalSourceGroups()
            .SelectMany(group => AggregateMutationAudit.Analyze(group.Sources))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Canonical aggregate parameter ref contract violations:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("samples/platformer-landing/src/main.rcs", "ScreenX", "player")]
    [InlineData("samples/platformer-landing/src/main.rcs", "ScreenY", "player")]
    [InlineData("samples/oneway-platform/src/main.rcs", "ScreenX", "player")]
    [InlineData("samples/oneway-platform/src/main.rcs", "ScreenY", "player")]
    public void Canonical_read_only_controls_remain_non_ref(string path, string helper, string parameter)
    {
        var source = ParseSource(path, File.ReadAllText(TestRepository.Path(path)));
        var function = Assert.Single(source.Program.Functions, candidate => candidate.Name == helper);
        var parameterSyntax = Assert.Single(function.Parameters, candidate => candidate.Name == parameter);

        Assert.False(parameterSyntax.IsRef);
        Assert.DoesNotContain(
            AggregateMutationAudit.Analyze([source]),
            violation => violation.Contains($"helper '{helper}'", StringComparison.Ordinal)
                         && violation.Contains($"parameter '{parameter}'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("state.value = 1;")]
    [InlineData("state.value += 1;")]
    [InlineData("state.value++;")]
    public void Audit_reports_direct_compound_and_postfix_writes(string mutation)
    {
        var source = ParseSource(
            "samples/synthetic/direct.rcs",
            $"struct State {{ u8 value; }} void Mutate(State state) {{ {mutation} }}");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("samples/synthetic/direct.rcs", violation, StringComparison.Ordinal);
        Assert.Contains("helper 'Mutate'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_reports_forwarding_to_a_ref_parameter()
    {
        var source = ParseSource(
            "samples/synthetic/forward.rcs",
            "struct State { u8 value; } void Mutate(ref State state) { state.value = 1; } void Forward(State state) { Mutate(ref state); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
        Assert.Contains("ref forwarding", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_propagates_mutating_receiver_effects_to_a_fixed_point()
    {
        var source = ParseSource(
            "samples/synthetic/receiver.rcs",
            "struct State { u8 value; void Touch() { value++; } void Relay() { Touch(); } } void Forward(State state) { state.Relay(); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
        Assert.Contains("mutating receiver", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_propagates_mutations_through_a_receiver_field()
    {
        var source = ParseSource(
            "samples/synthetic/receiver-field.rcs",
            "struct Phase { u8 value; void Advance() { value++; } } "
            + "struct Frame { Phase phase; void Advance() { phase.Advance(); } } "
            + "void Forward(Frame frame) { frame.Advance(); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'frame'", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_does_not_mix_receiver_homonyms_with_different_types_or_arities()
    {
        var source = ParseSource(
            "samples/synthetic/homonyms.rcs",
            "struct Hot { u8 value; void Apply(u8 amount) { value += amount; } } "
            + "struct Cold { u8 value; void Apply() { } } "
            + "void Observe(Cold state) { state.Apply(); }");

        Assert.Empty(AggregateMutationAudit.Analyze([source]));
    }

    [Fact]
    public void Audit_follows_an_inline_receiver_method_declared_in_another_source()
    {
        var level = ParseSource(
            "samples/synthetic/level.rcs",
            "struct LevelState { u8 last; inline void Probe(u8 x, u8 y) { last = x; } }");
        var rules = ParseSource(
            "samples/synthetic/rules.rcs",
            "struct Boxes { u8 count; void CheckSolved(LevelState board) { board.Probe(count, count); } }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([level, rules]));

        Assert.Contains("helper 'CheckSolved'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'board'", violation, StringComparison.Ordinal);
        Assert.Contains("mutating receiver call 'Probe'", violation, StringComparison.Ordinal);
    }

    // The audit binds a receiver call on a local by the local's type, and a ref local writes what it aliases.
    [Fact]
    public void Audit_follows_a_mutating_receiver_call_on_a_ref_local_of_a_parameter()
    {
        var source = ParseSource(
            "samples/synthetic/ref-local.rcs",
            "struct State { u8 value; void Touch() { value++; } } void Forward(State state) { ref State alias = ref state; alias.Touch(); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
        Assert.Contains("mutating receiver call 'Touch'", violation, StringComparison.Ordinal);
    }

    // A function the sources do not declare has no body to read: what it takes by ref it writes.
    [Fact]
    public void Audit_reports_a_ref_argument_to_an_undeclared_function()
    {
        var source = ParseSource(
            "samples/synthetic/undeclared.rcs",
            "struct State { u8 value; } void Forward(State state) { Load(ref state); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
        Assert.Contains("ref argument of 'Load'", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } union Item(Sword, Shield); "
        + "struct Bag { u8 count; void Add(Item item) { count++; } } "
        + "void Forward(Bag bag, Sword sword) { bag.Add(sword); }",
        "bag",
        "mutating receiver call 'Add'")]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } type Weapon = Sword; union Item(Weapon, Shield); "
        + "struct Bag { u8 count; void Add(Item item) { count++; } } "
        + "void Forward(Bag bag, Sword sword) { bag.Add(sword); }",
        "bag",
        "mutating receiver call 'Add'")]
    [InlineData(
        "struct None { u8 tag; } struct Hero { u8 hp; } type Player = Hero; union Option<T>(None, T); "
        + "struct Slot { u8 count; void Store(Option<Player> item) { count++; } } "
        + "void Forward(Slot slot, Hero hero) { slot.Store(hero); }",
        "slot",
        "mutating receiver call 'Store'")]
    public void Audit_binds_a_union_case_argument_to_its_union_parameter(string source, string parameter, string site)
    {
        var parsed = ParseSource("samples/synthetic/union-case.rcs", source);

        var violation = Assert.Single(AggregateMutationAudit.Analyze([parsed]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains($"parameter '{parameter}'", violation, StringComparison.Ordinal);
        Assert.Contains(site, violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "interface ISource { u8 Read(); } struct Tiles : ISource { u8 Read() => 1; } "
        + "struct Body { u8 x; void Move(ISource source) { x += source.Read(); } } "
        + "void Forward(Body body, Tiles tiles) { body.Move(tiles); }",
        "body",
        "mutating receiver call 'Move'")]
    [InlineData(
        "interface IBase { u8 Read(); } interface IDerived : IBase { } "
        + "struct Tiles : IDerived { u8 Read() => 1; } "
        + "struct Body { u8 x; void Move(IBase source) { x += source.Read(); } } "
        + "void Forward(Body body, Tiles tiles) { body.Move(tiles); }",
        "body",
        "mutating receiver call 'Move'")]
    [InlineData(
        "interface IBase { u8 Read(); } interface IDerived : IBase { } "
        + "struct A : IDerived { u8 v; } struct B : IDerived { u8 v; } union Choice(A, B) : IDerived; "
        + "struct Body { u8 x; void Move(IBase source) { x += source.Read(); } } "
        + "void Forward(Body body, Choice choice) { body.Move(choice); }",
        "body",
        "mutating receiver call 'Move'")]
    [InlineData(
        "interface IBase { u8 Read(); } interface IDerived : IBase { } "
        + "struct Body { u8 x; void Move(IBase source) { x += source.Read(); } } "
        + "void Forward(Body body, IDerived source) { body.Move(source); }",
        "body",
        "mutating receiver call 'Move'")]
    [InlineData(
        "interface IBase { u8 Read(); } struct Box<T> : IBase { T value; } "
        + "struct Body { u8 x; void Move(IBase source) { x += source.Read(); } } "
        + "void Forward(Body body, Box<u8> box) { body.Move(box); }",
        "body",
        "mutating receiver call 'Move'")]
    [InlineData(
        "interface ICounter { void Inc(); } struct Counter : ICounter { u8 count; void Inc() { count++; } } "
        + "struct Body { u8 x; void Step(ref ICounter counter) { x++; } } "
        + "void Forward(Body body, ref Counter counter) { body.Step(ref counter); }",
        "body",
        "mutating receiver call 'Step'")]
    public void Audit_binds_an_implementing_argument_to_an_interface_parameter(string source, string parameter, string site)
    {
        var parsed = ParseSource("samples/synthetic/interface-param.rcs", source);

        var violation = Assert.Single(AggregateMutationAudit.Analyze([parsed]));

        Assert.Contains("helper 'Forward'", violation, StringComparison.Ordinal);
        Assert.Contains($"parameter '{parameter}'", violation, StringComparison.Ordinal);
        Assert.Contains(site, violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "interface ISource { u8 Read(); } struct Rock { u8 weight; } "
        + "struct Body { u8 x; void Move(ISource source) { x += source.Read(); } } "
        + "void Observe(Body body, Rock rock) { body.Move(rock); }")]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } union Item(Sword, Shield); "
        + "struct State { u8 value; } "
        + "void Mutate(ref Item item, State state) { state.value++; } "
        + "void Observe(ref Sword sword, State state) { Mutate(ref sword, state); }")]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } union Item(Sword, Shield); "
        + "struct State { u8 value; } "
        + "void Touch(this Item item, State state) { state.value++; } "
        + "void Observe(Sword sword, State state) { sword.Touch(state); }")]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } union Item(Sword, Shield); "
        + "struct State { u8 value; } "
        + "void Put<T>(T value, State state) { } "
        + "void Put(Item item, State state) { state.value++; } "
        + "void Observe(Sword sword, State state) { Put(sword, state); }")]
    [InlineData(
        "struct Sword { u8 power; } struct State { u8 value; } "
        + "void Use(Sword sword, State state) { } "
        + "void Use<T>(T value, State state) { state.value++; } "
        + "void Observe(Sword sword, State state) { Use(sword, state); }")]
    [InlineData(
        "interface ISource { u8 Read(); } struct Rock { u8 weight; } struct State { u8 value; } "
        + "void Use<T>(T source, State state) where T : ISource { state.value++; } "
        + "void Observe(Rock rock, State state) { Use(rock, state); }")]
    [InlineData(
        "struct Sword { u8 power; } struct Shield { u8 defense; } struct State { u8 value; } "
        + "void Put<T>(T value, State state) { state.value++; } "
        + "void Observe(Sword sword, State state) { Put<Shield>(sword, state); }")]
    [InlineData(
        "struct Hero { u8 hp; } struct State { u8 value; } "
        + "struct Holder<T> { u8 tag; void Add<U>(U item, State state) { state.value++; } } "
        + "void Observe(Holder<Hero> holder, Hero hero, State state) { holder.Add<Hero, Hero>(hero, state); }")]
    [InlineData(
        "struct Other { u8 value; } struct State { u8 value; } "
        + "void Touch(Other other, State state) { state.value++; } "
        + "void Observe(byte count, State state) { Touch(count, state); }")]
    public void Audit_respects_applicability_boundaries_for_non_matching_ref_receiver_and_exact_overloads(string source)
    {
        var parsed = ParseSource("samples/synthetic/applicability-bounds.rcs", source);

        Assert.DoesNotContain(
            AggregateMutationAudit.Analyze([parsed]),
            violation => violation.Contains("helper 'Observe'", StringComparison.Ordinal));
    }

    [Fact]
    public void Audit_terminates_on_an_alias_cycle_through_generic_type_arguments()
    {
        var one = ParseSource(
            "samples/synthetic/cycle-a.rcs",
            "struct Box<T> { u8 tag; } struct State { u8 value; } type A = Box<B>; void Touch(A a, State state) { state.value++; }");
        var two = ParseSource(
            "samples/synthetic/cycle-b.rcs",
            "type B = Box<A>; void Observe(B b, State state) { Touch(b, state); }");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([one, two]));

        Assert.Contains("helper 'Touch'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_reports_unnecessary_ref_on_a_read_only_aggregate()
    {
        var source = ParseSource(
            "samples/synthetic/unnecessary.rcs",
            "struct State { u8 value; } pure u8 Observe(ref State state) => state.value;");

        var violation = Assert.Single(AggregateMutationAudit.Analyze([source]));

        Assert.Contains("helper 'Observe'", violation, StringComparison.Ordinal);
        Assert.Contains("parameter 'state'", violation, StringComparison.Ordinal);
        Assert.Contains("unnecessary 'ref'", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_ignores_compiler_generated_helpers()
    {
        var parsed = ParseSource(
            "samples/synthetic/generated.rcs",
            "struct State { u8 value; } void Generated(State state) { state.value = 1; }");
        var function = Assert.Single(parsed.Program.Functions);
        var generated = new FunctionSyntax(
            function.Type,
            function.Name,
            function.Parameters,
            function.Block,
            function.IsExpressionBodied,
            function.IsInline,
            function.IsPure,
            function.IsExtern,
            function.Attributes,
            isCompilerGenerated: true);
        var program = new ProgramSyntax(
            parsed.Program.Imports,
            parsed.Program.TypeAliases,
            parsed.Program.Constants,
            parsed.Program.Enums,
            parsed.Program.Structs,
            parsed.Program.TopLevelDeclarations,
            [generated]);

        Assert.Empty(AggregateMutationAudit.Analyze([new ParsedSource(parsed.Path, program, true)]));
    }

    private static IEnumerable<SourceGroup> CanonicalSourceGroups()
    {
        var root = TestRepository.Root();
        var manifest = ReadJson<SampleManifest>(Path.Combine(root, "samples/manifest.json"));

        foreach (var sample in manifest.Samples)
        {
            yield return new SourceGroup(sample.Id, ProjectSources(root, sample.Path).ToArray());
        }

        var packageRoots = manifest.Samples
            .SelectMany(sample => sample.LibraryPaths ?? [])
            .Concat(Directory.EnumerateDirectories(Path.Combine(root, "sdk"))
                .Select(path => RelativePath(root, path)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (var packageRoot in packageRoots)
        {
            foreach (var manifestPath in LibraryManifestPaths(root, packageRoot))
            {
                var library = ReadJson<SourceManifest>(Path.Combine(root, manifestPath));
                var directory = Path.GetDirectoryName(manifestPath)
                    ?? throw new InvalidOperationException($"Could not resolve package directory for '{manifestPath}'.");
                var sourcePaths = library.Sources
                    .Select(path => RelativePath(root, Path.GetFullPath(Path.Combine(root, directory, path))))
                    .Where(path => !IsGeneratedPath(path))
                    .ToArray();
                yield return new SourceGroup(
                    manifestPath,
                    sourcePaths.Select(path => ParseSource(path, File.ReadAllText(Path.Combine(root, path)), library: true)).ToArray());
            }
        }
    }

    private static IEnumerable<ParsedSource> ProjectSources(string root, string entryPath)
    {
        if (!IsProjectFile(entryPath))
        {
            if (!IsGeneratedPath(entryPath))
            {
                yield return ParseSource(entryPath, File.ReadAllText(Path.Combine(root, entryPath)));
            }
            yield break;
        }

        var project = ReadJson<SourceManifest>(Path.Combine(root, entryPath));
        var directory = Path.GetDirectoryName(entryPath)
            ?? throw new InvalidOperationException($"Could not resolve project directory for '{entryPath}'.");
        foreach (var source in project.Sources)
        {
            var path = RelativePath(root, Path.GetFullPath(Path.Combine(root, directory, source)));
            if (!IsGeneratedPath(path))
            {
                yield return ParseSource(path, File.ReadAllText(Path.Combine(root, path)));
            }
        }

        foreach (var libraryPath in project.LibraryPaths ?? [])
        {
            var packageRoot = RelativePath(root, Path.GetFullPath(Path.Combine(root, directory, libraryPath)));
            foreach (var manifestPath in LibraryManifestPaths(root, packageRoot))
            {
                var library = ReadJson<SourceManifest>(Path.Combine(root, manifestPath));
                var libraryDirectory = Path.GetDirectoryName(manifestPath)
                    ?? throw new InvalidOperationException($"Could not resolve package directory for '{manifestPath}'.");
                foreach (var source in library.Sources)
                {
                    var path = RelativePath(root, Path.GetFullPath(Path.Combine(root, libraryDirectory, source)));
                    if (!IsGeneratedPath(path))
                    {
                        yield return ParseSource(path, File.ReadAllText(Path.Combine(root, path)), library: true);
                    }
                }
            }
        }

    }

    private static IEnumerable<string> LibraryManifestPaths(string root, string packageRoot)
    {
        var direct = Path.Combine(root, packageRoot, "retrosharp-library.json");
        if (File.Exists(direct))
        {
            yield return RelativePath(root, direct);
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(
                     Path.Combine(root, packageRoot),
                     "retrosharp-library.json",
                     SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            yield return RelativePath(root, path);
        }
    }

    private static bool IsProjectFile(string path)
    {
        var fileName = Path.GetFileName(path);
        return string.Equals(fileName, "retrosharp.json", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".retrosharp.json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGeneratedPath(string path)
    {
        var normalized = "/" + path.Replace(Path.DirectorySeparatorChar, '/') + "/";
        return normalized.Contains("/bin/", StringComparison.Ordinal)
               || normalized.Contains("/obj/", StringComparison.Ordinal)
               || normalized.Contains("/generated/", StringComparison.OrdinalIgnoreCase);
    }

    // A library's source is the SDK's, which declares the names the compiler and the SDK reserve.
    private static ParsedSource ParseSource(string path, string source, bool library = false)
    {
        var result = new RetroSharpParser().Parse(new SourceFile("", source) { IsVirtual = true, IsLibrary = library });
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Could not parse canonical source '{path}': {result.Error.Message}");
        }

        return new ParsedSource(path, LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(result.Value)), false);
    }

    private static T ReadJson<T>(string path)
    {
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
               ?? throw new InvalidOperationException($"'{path}' is empty.");
    }

    private static string RelativePath(string root, string path) =>
        Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed record SampleManifest(SampleEntry[] Samples);

    private sealed record SampleEntry(string Id, string Path, string[]? LibraryPaths = null);

    private sealed record SourceManifest(
        string[] Sources,
        string[]? Plugins = null,
        ProjectResource[]? Resources = null,
        string[]? LibraryPaths = null);

    private sealed record ProjectResource(string Name, string Importer, string Path);

    private sealed record SourceGroup(string Id, IReadOnlyList<ParsedSource> Sources);

    private sealed record ParsedSource(string Path, ProgramSyntax Program, bool IsGenerated);

    private static class AggregateMutationAudit
    {
        public static IEnumerable<string> Analyze(IReadOnlyList<ParsedSource> sources) =>
            LanguageFrontend.AuditAggregateParameterRefs(sources
                .Select(source => new LanguageSourceProgram(source.Path, source.Program, source.IsGenerated))
                .ToArray());
    }
}
