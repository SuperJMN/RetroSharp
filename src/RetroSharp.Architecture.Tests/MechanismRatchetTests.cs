namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RetroSharp.TestSupport;

/// <summary>
/// The mechanisms docs/AgentWorkflow.md "Mechanisms" calls defects, counted per production file. Existing code is not
/// precedent: each count may only go down, and each drop is written into the baseline, so a known case never spreads.
/// A site that matches a rule but is not a defect is kept by its member in <see cref="Kept"/>, with the reason, as
/// Roslyn's global suppressions keep one by its target; a kept member's count may only go down too.
/// </summary>
public sealed class MechanismRatchetTests
{
    private const string Baseline = "src/RetroSharp.Architecture.Tests/MechanismBaseline.txt";
    private const string Kept = "src/RetroSharp.Architecture.Tests/MechanismKept.txt";

    /// <summary>A production file: its text, its syntax tree and the string constants every production file declares.</summary>
    private sealed record Source(string Text, SyntaxNode Root, IReadOnlySet<string> Constants);

    private sealed record Rule(string Name, Func<Source, IEnumerable<int>> Sites, string Fix);

    private sealed record Site(string Rule, string File, string Member);

    private static readonly Rule[] Rules =
    [
        new("generic-throw", GenericThrowSites,
            "throw a Diagnostics.Error with a code and the author's place when author code is involved, or an InternalCompilerError when none is"),
        Text("regex", @"\b(Generated)?Regex\b",
            "read the datum from the syntax tree or carry it as data; text the author wrote is read by the parser"),
        Text("exception-message", @"\.Message\s*(\.\s*(Contains|StartsWith|EndsWith|IndexOf|Split|Substring|Replace)\b|==)",
            "carry what the caller needs in the exception's or the diagnostic's data, not in its message"),
        Text("name-split", @"\.(Split|IndexOf|LastIndexOf)\(\s*('\.'|""\.""|'_'|""_""|""::"")",
            "keep a name's or path's parts as nodes or symbols instead of splitting its text"),
        new("generated-prefix", PrefixSites,
            "mark what the compiler generates on its node or symbol instead of recognizing its name or cutting it"),
        new("generic-catch", GenericCatchSites,
            "catch by type the failures the call is expected to raise, so that an internal error propagates, or return the failure as data"),
    ];

    [Fact]
    public void Defect_mechanisms_per_file_only_go_down()
    {
        var drift = Drift(File.ReadAllLines(TestRepository.File(Baseline)), File.ReadAllLines(TestRepository.File(Kept)),
            ProductionFiles(TestRepository.Root()));

        // The whole message, which Assert.Empty would cut short.
        Assert.True(drift.Length == 0, string.Join(Environment.NewLine, drift));
    }

    [Fact]
    public void A_kept_member_that_gains_a_site_fails() =>
        Assert.StartsWith("generic-catch C.cs C.M: 2, ",
            Assert.Single(Drift([], ["generic-catch C.cs C.M 1 a reason"], [("C.cs", Class("void M() { try { } catch { } try { } catch { } }"))])));

    [Theory]
    [InlineData("generated-prefix", "bool M(string s) => s.StartsWith(Prefix);")]
    [InlineData("generated-prefix", "bool M(string s) => s.EndsWith(Names.Prefix);")]
    [InlineData("generated-prefix", "string M(string s) => s[Prefix.Length..];")]
    [InlineData("generated-prefix", "string M(string s) => s.Substring(Names.Prefix.Length);")]
    [InlineData("generated-prefix", "bool M(string s) => s.StartsWith(\"__rs_\");")]
    [InlineData("generated-prefix", "bool M(string s) => s.Contains(\"$p\");")]
    [InlineData("generated-prefix", "bool M(string s, string p) => s.StartsWith(p) && s.AsSpan(p.Length).IsEmpty;")]
    [InlineData("generic-throw", "void M() { throw new ArgumentException(); }", "C.M:ArgumentException")]
    [InlineData("generic-throw", "Exception M() => new System.IO.InvalidDataException();", "C.M:InvalidDataException")]
    [InlineData("generic-throw", "FormatException M() => new();", "C.M:FormatException")]
    [InlineData("generic-throw", "System.NotSupportedException M() { return new(); }", "C.M:NotSupportedException")]
    [InlineData("generic-throw", "void M() { InvalidOperationException Error() => new(); throw Error(); }", "C.M:InvalidOperationException")]
    [InlineData("generic-catch", "void M() { try { } catch { } }")]
    [InlineData("generic-catch", "void M() { try { } catch (System.Exception) { } }")]
    [InlineData("generic-catch", "void M() { try { } catch (InvalidOperationException e) when (e.HResult == 0) { } }")]
    [InlineData("generic-catch", "void M() { try { } catch (Exception e) when (e is not ArgumentException) { } }")]
    [InlineData("generic-catch", "void M() { try { } catch (Exception e) when (e is IOException or InvalidOperationException) { } }")]
    public void A_rule_counts_each_site_it_forbids(string rule, string member, string owner = "C.M") =>
        Assert.Equal([new Site(rule, "C.cs", owner)], Sites([("C.cs", Class(member))]));

    [Theory]
    [InlineData("string M() => \"throw new InvalidOperationException(\";")]
    [InlineData("InternalCompilerError M() => new();")]
    [InlineData("bool M(string prefix) => prefix.StartsWith(prefix);")]
    [InlineData("bool M(string s) => s.StartsWith(Number);")]
    [InlineData("string M(string s, string p) => s[p.Length..];")]
    [InlineData("bool M(string[] names) => names.Contains(Prefix);")]
    [InlineData("void M() { try { } catch (IOException) { } }")]
    [InlineData("void M() { try { } catch (Exception e) when (e is IOException) { } }")]
    [InlineData("void M() { try { } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { } }")]
    public void A_rule_leaves_out_what_it_does_not_forbid(string member) =>
        Assert.Empty(Sites([("C.cs", Class(member))]));

    private static string Class(string member) =>
        $$"""
        class Names { public const string Prefix = "__rs_name_"; }
        class C { const string Prefix = "$p_"; const int Number = 1; {{member}} }
        """;

    // The baseline's lines are "rule file count", per file; the kept list's "rule file Type.Member[:Exception] count reason".
    private static string[] Drift(string[] baseline, string[] keptLines, IReadOnlyList<(string File, string Text)> files)
    {
        var expected = baseline.Select(line => line.Split(' '))
            .ToDictionary(parts => new Site(parts[0], parts[1], ""), parts => int.Parse(parts[2]));
        var kept = keptLines.Select(line => line.Split(' ', 5))
            .ToDictionary(parts => new Site(parts[0], parts[1], parts[2]), parts => int.Parse(parts[3]));
        Assert.All(expected.Keys.Concat(kept.Keys), key => Assert.Contains(Rules, rule => rule.Name == key.Rule));
        var sites = Sites(files);
        // A baseline key has no member: the baseline counts per file.
        return Ratchet.Drift(expected, sites.Where(site => !kept.ContainsKey(site)).CountBy(site => site with { Member = "" }).ToDictionary(), Baseline, Describe, Fix)
            .Concat(Ratchet.Drift(kept, sites.Where(kept.ContainsKey).CountBy(site => site).ToDictionary(), Kept, Describe, Fix))
            .ToArray();
    }

    private static string Fix(Site site) => Rules.Single(rule => rule.Name == site.Rule).Fix;

    private static string Describe(Site site) => site.Member == "" ? $"{site.Rule} {site.File}" : $"{site.Rule} {site.File} {site.Member}";

    private static Rule Text(string name, string pattern, string fix) =>
        new(name, source => new Regex(pattern).Matches(source.Text).Select(match => match.Index), fix);

    private static List<Site> Sites(IReadOnlyList<(string File, string Text)> files)
    {
        var roots = files.Select(file => CSharpSyntaxTree.ParseText(file.Text).GetRoot()).ToArray();
        var constants = roots.SelectMany(root => root.DescendantNodes().OfType<FieldDeclarationSyntax>())
            .Where(field => field.Modifiers.Any(SyntaxKind.ConstKeyword)
                && field.Declaration.Type is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword or (int)SyntaxKind.CharKeyword })
            .SelectMany(field => field.Declaration.Variables.Select(variable => variable.Identifier.Text))
            .ToHashSet(StringComparer.Ordinal);
        return files.Zip(roots, (file, root) => (file.File, Source: new Source(file.Text, root, constants)))
            .SelectMany(file => Rules.SelectMany(rule => rule.Sites(file.Source)
                .Select(position => new Site(rule.Name, file.File, Member(file.Source.Root, position, rule.Name)))))
            .ToList();
    }

    // Compiler production sources only: test projects (any project whose name holds "Test"), the test tooling
    // (functional acceptance, frame budget) and obj/bin are left out.
    private static List<(string File, string Text)> ProductionFiles(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part is "obj" or "bin") && !path.Split('/')[1].Contains("Test", StringComparison.Ordinal)
                && path.Split('/')[1] is not ("RetroSharp.FunctionalAcceptance" or "RetroSharp.FrameBudget"))
            .Select(path => (path, File.ReadAllText(Path.Combine(root, path))))
            .ToList();

    /// <summary>The method a site is in, as its type's name and its own (<c>CliRunner.Run</c>), or its type's name alone.</summary>
    private static string Member(SyntaxNode root, int position, string rule)
    {
        var ancestors = root.FindToken(position).Parent?.AncestorsAndSelf().ToArray() ?? [];
        var type = ancestors.OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text ?? "";
        var member = ancestors.OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } method ? $"{type}.{method.Identifier.Text}" : type;
        // Keeping an argument guard must never keep another exception in the same method.
        return rule == "generic-throw" && ancestors.FirstOrDefault() is BaseObjectCreationExpressionSyntax creation
            ? $"{member}:{TypeName(CreationType(creation)!)}"
            : member;
    }

    // A name tested or cut by a prefix: a literal one, as the compiler's ("__rs_", "$"), or a named string constant.
    // Contains and IndexOf by a constant are left out: they are also a collection's, which the syntax cannot tell apart.
    private static IEnumerable<int> PrefixSites(Source source) =>
        source.Root.DescendantNodes().Where(node => node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access, ArgumentList.Arguments: [var first, ..] } =>
                access.Name.Identifier.Text switch
                {
                    "StartsWith" or "EndsWith" => IsPrefix(first.Expression, source),
                    "Contains" or "IndexOf" => first.Expression is LiteralExpressionSyntax && IsPrefix(first.Expression, source),
                    "Substring" or "AsSpan" => IsPrefixLength(first.Expression, source),
                    _ => false,
                },
            ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax { LeftOperand: { } start } }] } =>
                IsPrefixLength(start, source),
            _ => false,
        }).Select(node => node.SpanStart);

    private static bool IsPrefix(ExpressionSyntax expression, Source source) => expression switch
    {
        LiteralExpressionSyntax literal => Regex.IsMatch(literal.Token.ValueText, @"^(__\w*_|\$)"),
        IdentifierNameSyntax name => source.Constants.Contains(name.Identifier.Text),
        MemberAccessExpressionSyntax access => source.Constants.Contains(access.Name.Identifier.Text),
        _ => false,
    };

    // A cut by a prefix's length: a literal's or a constant's, or that of whatever the same method tests the name with
    // StartsWith, such as a field or parameter that holds the compiler's prefix.
    private static bool IsPrefixLength(ExpressionSyntax expression, Source source) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length", Expression: var prefix }
        && (IsPrefix(prefix, source)
            || prefix.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Any(call => call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "StartsWith" }, ArgumentList.Arguments: [var first, ..] }
                    && first.Expression.IsEquivalentTo(prefix)) == true);

    // Count the construction, including a factory returning the exception and a target-typed new in one.
    private static IEnumerable<int> GenericThrowSites(Source source) =>
        source.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            .Where(node => CreationType(node) is { } type && TypeName(type) is
                "InvalidOperationException" or "ArgumentException" or "FormatException" or "InvalidDataException" or "NotSupportedException")
            .Select(node => node.SpanStart);

    private static TypeSyntax? CreationType(BaseObjectCreationExpressionSyntax node) => node switch
    {
        ObjectCreationExpressionSyntax creation => creation.Type,
        { Parent: EqualsValueClauseSyntax { Parent.Parent: VariableDeclarationSyntax variable } } => variable.Type,
        { Parent: ArrowExpressionClauseSyntax arrow } => ReturnType(arrow.Parent),
        { Parent: ReturnStatementSyntax statement } => ReturnType(statement.Ancestors().FirstOrDefault(declaration =>
            declaration is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)),
        _ => null,
    };

    private static TypeSyntax? ReturnType(SyntaxNode? declaration) => declaration switch
    {
        MethodDeclarationSyntax method => method.ReturnType,
        LocalFunctionStatementSyntax local => local.ReturnType,
        PropertyDeclarationSyntax property => property.Type,
        _ => null,
    };

    private static readonly string[] GenericExceptions = ["Exception", "InvalidOperationException"];

    // A catch with no type, or one whose type is generic and that its filter does not narrow to specific types
    // (`when (e is IOException or JsonException)`): a filter that excludes types (`is not`) narrows nothing.
    private static IEnumerable<int> GenericCatchSites(Source source) =>
        source.Root.DescendantNodes().OfType<CatchClauseSyntax>()
            .Where(clause => clause.Declaration is not { } declaration
                || (GenericExceptions.Contains(TypeName(declaration.Type))
                    && (clause.Filter is not { } filter
                        || Narrowed(filter.FilterExpression, declaration.Identifier.Text) is not { } types
                        || types.Any(GenericExceptions.Contains))))
            .Select(clause => clause.SpanStart);

    /// <summary>The types a filter narrows its exception to, or null when it does not narrow it.</summary>
    private static IEnumerable<string?>? Narrowed(ExpressionSyntax filter, string exception) => filter switch
    {
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression, Left: IdentifierNameSyntax subject, Right: TypeSyntax type }
            when subject.Identifier.Text == exception => [TypeName(type)],
        IsPatternExpressionSyntax { Expression: IdentifierNameSyntax subject, Pattern: var pattern }
            when subject.Identifier.Text == exception => Types(pattern),
        _ => null,
    };

    private static IEnumerable<string?>? Types(PatternSyntax pattern) => pattern switch
    {
        ConstantPatternSyntax constant => [TypeName(constant.Expression)],
        BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern } either =>
            Types(either.Left) is { } left && Types(either.Right) is { } right ? [.. left, .. right] : null,
        _ => null,
    };

    private static string? TypeName(ExpressionSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
        SimpleNameSyntax simple => simple.Identifier.Text,
        _ => null,
    };
}
