namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Game-defined tile kinds that cannot work stop the build with a message that says what to write instead
/// (#1442): a map whose tiles name a kind the game does not declare, or any kind in a game that declares none.
/// The checks are the SDK's, alike on every target, so the Game Boy runs them; the enum's own shape is checked
/// in TileKindDeclarationTests.
/// </summary>
public sealed class TileKindDiagnosticTests
{
    public static TheoryData<string, string, string> Programs => new()
    {
        {
            "a map kind the game does not declare",
            Program("enum TileKind { None, Mud }"),
            "Tiled map 'kinds.tmj' tileset 'kinds' tile 0 names tile kind 'Wind', which enum TileKind does not declare; its kinds are Mud."
        },
        {
            "map kinds in a game that declares none",
            Program(""),
            "Tiled map 'kinds.tmj' tileset 'kinds' tile 0 names tile kind 'Wind', but the game declares no tile kinds"
        },
    };

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_tile_kind_that_cannot_work_stops_the_build(string what, string source, string message)
    {
        var error = Assert.ThrowsAny<Exception>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, TileKindPrograms.WorldDirectory));

        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{what}: {error.Message}");
    }

    private static string Program(string kinds) => $$"""
        {{kinds}}

        void Main()
        {
            Scene.Load("{{TileKindPrograms.MapFileName}}");
            while (true) { }
        }
        """;
}
