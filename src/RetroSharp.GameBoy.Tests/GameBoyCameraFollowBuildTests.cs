namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// What the build says of a camera follow, which the game analyzer decides for every target: the follows it refuses
/// and the policies it warns are dynamic. No test here runs a frame.
/// </summary>
[LongRunning]
public sealed class GameBoyCameraFollowBuildTests
{
    // Camera.Follow exists only under Game.Run, which runs the follow each frame: a game's own loop is refused at the
    // registration, before the Scene.Activate it also makes is refused for the same reason. The game analyzer decides
    // it for every target.
    [Fact]
    public void A_follow_in_a_game_that_game_run_does_not_run_is_refused_at_the_registration()
    {
        using var fixture = new CameraFollowFixture();
        const string source = """
            import RetroSharp.Portable2D;
            SceneAsset Large = Scene.Load("large.tmj");
            struct Enemy : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            void Main()
            {
                Video.Init();
                Enemy enemy;
                Camera.Follow(enemy);
                Scene.Activate(Large);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        // Built as the build command builds a file, with the map of where the program comes from, so the error has a place in it.
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(fixture.DirectoryPath, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, fixture.DirectoryPath, sdkLibraryImports: [Portable2DTestLibrary.Import]));

        Assert.Equal(
            "Portable2D camera follow: Camera.Follow needs Game.Run, which runs the follow each frame; " +
            "register it in the Start method of the IGame struct and run the game with Game.Run(ref game).",
            error.Message);
        Assert.Equal(DiagnosticCodes.PluginSourceError, error.Diagnostics[0].Code);
        Assert.Equal(source.IndexOf("Camera.Follow(", StringComparison.Ordinal), error.Diagnostics[0].Location.Start);
    }

    // Declarations beside the following game, Main's body, the text the error is at and what it says: the game analyzer
    // reads Game.Run's one call before the follow, and the follow steps a field of the game, which a union's value lacks.
    public static TheoryData<string, string, string, string> FollowsGameRunCannotRun => new()
    {
        { "struct Rest : IGame { void Start() { } void Update() { } void Draw() { } } union Mode(Chase, Rest) : IGame;", "Mode game; Game.Run(ref game);", "Camera.Follow(", "'Mode' is a union" },
        { "", "Chase game; Chase other; Game.Run(ref game); Game.Run(ref other);", "Game.Run(ref other)", "exactly one Game.Run" },
        { "", "Chase game; let x = Camera.X(); if (x == 0) { Game.Run(ref game); }", "Game.Run(ref game)", "unconditional statement in Main" },
    };

    [Theory]
    [MemberData(nameof(FollowsGameRunCannotRun))]
    public void A_follow_under_a_game_run_that_cannot_run_it_is_reported_in_the_authors_file(string declarations, string main, string at, string says)
    {
        using var fixture = new CameraFollowFixture();
        var source = $$"""
            import RetroSharp.Portable2D;
            SceneAsset Large = Scene.Load("large.tmj");
            struct Enemy : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            struct Chase : IGame
            {
                Enemy enemy;
                void Start() { Camera.Follow(enemy); Scene.Activate(Large); }
                void Update() { }
                void Draw() { }
            }
            {{declarations}}
            void Main() { {{main}} }
            """;

        var file = Path.Combine(fixture.DirectoryPath, "main.rcs");
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(file, source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, fixture.DirectoryPath, sdkLibraryImports: [Portable2DTestLibrary.Import]));

        var diagnostic = error.Diagnostics[0];
        Assert.Equal((DiagnosticCodes.PluginSourceError, file, source.IndexOf(at, StringComparison.Ordinal)), (diagnostic.Code, diagnostic.Location.Document!.Path, diagnostic.Location.Start));
        Assert.Contains(says, diagnostic.Message, StringComparison.Ordinal);
    }

    // A follow policy the build cannot decide follows with the dynamic policy, which costs RAM and code: the game analyzer
    // warns at each place that makes it dynamic, naming the setter and what makes it dynamic there, and so the static form,
    // and a static policy warns nothing. A name hidden by a local or a game field is that value, not the constant (#2227);
    // the innermost construct that keeps a call out of Start's statements decides. The analyzer decides it for every target.
    [Theory]
    [MemberData(nameof(FollowPolicyPrograms))]
    public void A_follow_policy_the_build_cannot_decide_warns_where_it_becomes_dynamic(string source, (string At, string Says, string[] Names)[] expected)
    {
        using var fixture = new CameraFollowFixture();
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(fixture.DirectoryPath, "main.rcs"), source)]);
        var warnings = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                program, fixture.DirectoryPath, sdkLibraryImports: [Portable2DTestLibrary.Import])
            .Report.Warnings.Where(warning => warning.Code == DiagnosticCodes.PluginWarning).OrderBy(warning => warning.Location.Start).ToArray();

        Assert.Equal(expected.Select(each => source.IndexOf(each.At, StringComparison.Ordinal)), warnings.Select(warning => warning.Location.Start));
        Assert.All(expected.Zip(warnings), pair =>
        {
            Assert.Contains("the camera follows with the dynamic policy", pair.Second.Message, StringComparison.Ordinal);
            Assert.Contains(pair.First.Says, pair.Second.Message, StringComparison.Ordinal);
            Assert.All(pair.First.Names, name => Assert.Single(pair.Second.Message.Split(name)[1..]));
        });
    }

    public static TheoryData<string, (string At, string Says, string[] Names)[]> FollowPolicyPrograms()
    {
        const string profile = "Camera.SetFollowProfile";
        const string lookahead = "Camera.SetLookahead";
        const string condition = "this condition is known only at run time and decides";
        const string argument = "is known only at run time";
        const string loop = "runs in a loop";
        static string Program(string setup, string beforeRegistration = "", string declarations = "", string firstFrame = "", string fields = "") =>
            CameraFollowFixture.FollowProfileRegression(setup, beforeRegistration, declarations, firstFrame, fields);
        return new()
        {
            { Program("if (enemy.x == 250) { Camera.SetFollowProfile(0, 36, 1, 36, true, false); } else { Camera.SetFollowProfile(0, 40, 1, 40, true, false); }"),
                [("enemy.x == 250", condition, [profile])] },
            { Program("if (enemy.y == 160) { Camera.SetLookahead(12, 4); Camera.SetFollowBottomLock(true); }"),
                [("enemy.y == 160", condition, [lookahead, "Camera.SetFollowBottomLock"])] },
            { Program(CameraFollowFixture.NamedConstantCondition("Short"), beforeRegistration: "i16 Short = 10;", declarations: "const i16 Short = 144;"),
                [("Viewport.Height == Short", condition, [profile])] },
            { Program("Camera.SetFollowProfile(0, Short, 1, Short, true, false);", beforeRegistration: "i16 Short = 10;", declarations: "const i16 Short = 144;"),
                [("Short, 1", argument, ["this argument of " + profile]), ("Short, true", argument, ["this argument of " + profile])] },
            { Program(CameraFollowFixture.NamedConstantCondition("View.Short"), beforeRegistration: "View.Short = 160;",
                    declarations: "struct Dims { i16 Short; } static class View { const i16 Short = 144; }", fields: "Dims View;"),
                [("Viewport.Height == View.Short", condition, [profile])] },
            { Program(CameraFollowFixture.NamedConstantCondition("View.Short"), beforeRegistration: "View.Short = 160;",
                    declarations: "struct Box<const N> { i16 Short; } static class View { const i16 Short = 144; }", fields: "Box<4> View;"),
                [("Viewport.Height == View.Short", condition, [profile])] },
            { Program("u8 i = 0; while (i < 2) { Camera.SetLookahead(12, 4); i += 1; }"), [(lookahead, loop, [lookahead])] },
            { Program("if (enemy.x == 250) { u8 i = 0; while (i < 2) { Camera.SetLookahead(12, 4); i += 1; } }"), [(lookahead, loop, [lookahead])] },
            { Program("switch (enemy.x) { case 250 { Camera.SetLookahead(12, 4); } default { } }"), [(lookahead, "runs in a switch", [lookahead])] },
            { Program("Configure();", fields: "void Configure() { Camera.SetLookahead(12, 4); }"),
                [(lookahead, "is called in Script.Configure, not in Start", [lookahead])] },
            { Program(string.Empty, firstFrame: "Camera.SetLookahead(enemy.x, 4);"),
                [(lookahead, "is called in Script.Update, not in Start", [lookahead]), ("enemy.x, 4", argument, ["this argument of " + lookahead])] },
            { Program("Camera.SetLookahead(12, 4); Camera.SetLookahead(12, 4); Camera.SetLookahead(12, 4); Camera.SetLookahead(12, 4); Camera.SetFollowBottomLock(true);"),
                [("Camera.SetFollowBottomLock", "is the fifth follow policy call", ["Camera.SetFollowBottomLock"])] },
            { Program("Camera.SetFollowProfile(0, 36, 1, 36, true, false);"), [] },
            { Program(CameraFollowFixture.NamedConstantCondition("144")), [] },
            { Program(CameraFollowFixture.NamedConstantCondition("Short"), declarations: "const i16 Short = 144;"), [] },
            { Program(CameraFollowFixture.NamedConstantCondition("Short"), beforeRegistration: "const i16 Short = 144;"), [] },
        };
    }
}
