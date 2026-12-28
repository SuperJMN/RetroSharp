namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A constraint, conformance or contract error names each declaration as its author wrote it (<c>Engine.Run</c>,
/// <c>IPlay</c>, <c>ICameraTarget.X</c>), not by the name the composed program gives it, whether a library, a physical
/// project or a flat one declares it (#2658), a generic one as its template (#2706).
/// </summary>
public sealed class AuthoredNameDiagnosticTests
{
    // The engine's file, with the static methods a case adds to its class.
    private static string Engine(string members = "") => $$"""
        interface IPlay { void Update(); }
        interface IItem { void Use(); }
        static class Engine
        {
            static u8 count;
            static inline void Run<T>(ref T game) where T : IPlay { game.Update(); }
            static void Reset(ref Score score) { score.value = 0; }
            static inline u8 Read<T>(ref T score) { return 1; }
            {{members}}
        }
        inline u8 Peek<T>(ref T score) { return 1; }
        struct Score { u8 value; }
        struct Box<T> where T : IItem { T item; }
        """;

    private const string Constraint = "struct WorldGame { void Update() { } }\nvoid Main() { WorldGame world; Engine.Run(ref world); }";

    private const string ConstraintMessage =
        "Type argument 'WorldGame' for 'T' in helper 'Engine.Run' does not satisfy the full transitive constraint set: IPlay.";

    private const string MissingRef = "void Main() { Score score; Engine.Reset(score); }";

    private const string MissingRefMessage = "Helper 'Engine.Reset' parameter 'score' requires argument 'ref score'.";

    private const string IndexedRef = "void Check(Score scores[2]) { u8 i = 0; u8 seen = Engine.Read(ref scores[i]); } void Main() { Score scores[2]; Check(scores); }";

    private const string IndexedRefRule = "requires a writable fixed array for indexed ref; 'scores' is read-only.";

    private const string IndexedRefMessage = $"Helper 'Engine.Read' parameter 'score' {IndexedRefRule}";

    public static TheoryData<string, string, string> ProjectCases => new()
    {
        { "", Constraint, ConstraintMessage },
        { "", "struct WorldGame : IPlay { }\nvoid Main() { WorldGame world; Engine.Run(ref world); }", "Type 'WorldGame' does not implement required member 'void IPlay.Update()'." },
        { "", MissingRef, MissingRefMessage },
        { "", IndexedRef, IndexedRefMessage },
        { "", "void Check(Score scores[2]) { u8 i = 0; u8 seen = Peek(ref scores[i]); } void Main() { Score scores[2]; Check(scores); }", $"Helper 'Peek' parameter 'score' {IndexedRefRule}" },
        {
            "",
            "struct Coin : IItem { void Use() { } }\nvoid Main() { Box<Coin> box; Engine.Run(ref box); }",
            "Type argument 'Box<Coin>' for 'T' in helper 'Engine.Run' does not satisfy the full transitive constraint set: IPlay."
        },
        {
            "static inline u8 Peek(IPlay p) { return p.value; }",
            "struct WorldGame : IPlay { u8 value; void Update() { } }\nvoid Main() { WorldGame world; u8 seen = Engine.Peek(world); }",
            "Interface 'IPlay' exposes required methods only; member access 'value' would depend on concrete storage layout."
        },
        {
            "static inline u8 Pick(u8 a) { if (a > 1) { return 1; } }",
            "void Main() { u8 seen = Engine.Pick(3); }",
            "value helper 'Engine.Pick' does not return a value on every path; end each path with 'return <value>;'."
        },
        {
            "static pure u8 Bump() { count = count + 1; return count; }",
            "void Main() { u8 seen = Engine.Bump(); }",
            "pure function 'Engine.Bump' writes outside its own locals here; a pure function writes only its locals and its by-value parameters, so write to a local and return it, or remove 'pure'."
        },
        {
            "static inline void Look(IPlay p) { p.Draw(); }",
            "struct WorldGame : IPlay { void Update() { } }\nvoid Main() { WorldGame world; Engine.Look(world); }",
            "Interface 'IPlay' has no requirement 'Draw'."
        },
    };

    public static TheoryData<string, string> FlatCases => new()
    {
        { Constraint, ConstraintMessage },
        { MissingRef, MissingRefMessage },
        { IndexedRef, IndexedRefMessage },
    };

    public static TheoryData<string, string> LibraryCases => new()
    {
        { Constraint, ConstraintMessage },
        { IndexedRef, IndexedRefMessage },
    };

    private const string Scene = "SceneAsset Stage = Scene.Load(\"assets/maps/level.tmx\");\n";

    private const string Run = "void Main() { Play game; Game.Run(ref game); }";

    public static TheoryData<string, string> Portable2DCases => new()
    {
        {
            "struct Hero { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }\n" +
            "struct Play : IGame { Hero hero; void Start() { Camera.Follow(hero); } void Update() { } void Draw() { } }\n" + Run,
            "Type argument 'Hero' for 'T' in helper 'Camera.Follow' does not satisfy the full transitive constraint set: ICameraTarget."
        },
        {
            "struct Hero : ICameraTarget { i16 x; i16 y; u8 reads; i16 X() { reads = reads + 1; return x; } i16 Y() => y; }\n" +
            "struct Play : IGame { Hero hero; void Start() { Camera.Follow(hero); } void Update() { } void Draw() { } }\n" + Run,
            "Type 'Hero' member 'X' must be pure to satisfy 'ICameraTarget.X'."
        },
        {
            "struct Play : IGame { void Start() { } u8 Update() { return 0; } void Draw() { } }\n" + Run,
            "Type 'Play' member 'Update' must return 'void' to satisfy 'IGame.Update', found 'u8'."
        },
        {
            "struct Play : IGame { ICameraTarget target; void Start() { } void Update() { } void Draw() { } }\n" + Run,
            "Interface type 'ICameraTarget' may only appear as a helper parameter; field 'Play.target' would require runtime interface storage."
        },
    };

    [Theory]
    [MemberData(nameof(ProjectCases))]
    public void A_physical_project_names_its_declarations_as_written(string members, string program, string message)
    {
        var project = SdkProjectSources.InNamespaces(
            [new PhysicalNamespaceSourceFile("/app/src/engine.rcs", Engine(members)), new PhysicalNamespaceSourceFile("/app/src/main.rcs", program)],
            "Acme", "/app/src");

        AssertError(new(project, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities), message);
    }

    [Theory]
    [MemberData(nameof(FlatCases))]
    public void A_flat_project_names_its_static_methods_as_written(string program, string message) =>
        AssertError(new(Engine() + "\n" + program, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities), message);

    [Theory]
    [MemberData(nameof(LibraryCases))]
    public void A_library_names_its_declarations_as_written(string program, string message)
    {
        var group = new PhysicalNamespaceSourceGroup([new PhysicalNamespaceSourceFile("/lib/src/engine.rcs", Engine())], "Acme.Engine", "/lib/src");
        var registry = new SdkLibraryRegistry([new SdkLibrary("Acme.Engine", _ => SdkLibrarySourceSet.Of(group))]);

        AssertError(
            new("import Acme.Engine;\n" + program, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities) { BaseLibraryRegistry = registry },
            message);
    }

    [Theory]
    [MemberData(nameof(Portable2DCases))]
    public void Portable2D_interfaces_are_named_as_written(string program, string message) =>
        AssertError(
            new("import RetroSharp.Portable2D;\n" + Scene + program, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities)
            {
                BaseDirectory = TestRepository.Directory("validation/fixtures/portable2d-camera-follow-v1"),
                BaseLibraryRegistry = Portable2DTestLibrary.Registry,
                PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
            },
            message);

    private static void AssertError(FrontendRequest options, string message)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => TargetFrontendPreparation.Prepare(options));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }
}
