using System.Text.Json.Nodes;
using Xunit;
using static RetroSharp.LanguageServer.Tests.SourceCursor;

namespace RetroSharp.LanguageServer.Tests;

public sealed class SignatureHelpTests
{
    private const string Types = """
        struct Player
        {
            u8 x;
            void Move(u8 a, u8 b) { }
        }

        struct Enemy { u8 y; }

        // Draws a tile.
        void Draw(u8 tile) { }
        void Draw(u8 tile, u8 x, u8 y = 0) { }
        u8 Clamp(u8 value, u8 low, u8 high) => value;
        void Hurt(this Player player, u8 amount) { }
        void Paint(this Player player, u8 color) { }
        void Paint(this Enemy enemy, u8 color, u8 shade) { }
        void Show<T>(this T value, u8 x) { }
        void Show<T>(this T value, i16 x) { }

        static class Video
        {
            static void Scroll(i16 dx, i16 dy) { }
        }
        """;

    [Theory]
    [InlineData("Draw($", 0, 0)]
    [InlineData("Draw(1, $", 1, 1)]
    [InlineData("Draw(1, 2, $", 1, 2)]
    [InlineData("Draw(1, Clamp(3, 4, 5), $", 1, 2)]
    [InlineData("Draw(1, (2 + $", 1, 1)]
    [InlineData("Draw(y: $", 1, 2)]
    public async Task Every_overload_is_offered_and_the_first_that_takes_the_argument_is_active(string typed, int activeSignature, int activeParameter)
    {
        var help = await HelpAsync(typed);

        Assert.Equal(["void Draw(u8 tile)", "void Draw(u8 tile, u8 x, u8 y = 0)"], help!.Signatures.Select(signature => signature.Label));
        Assert.Equal(activeSignature, help.ActiveSignature);
        Assert.Equal(activeParameter, help.Signatures[activeSignature].ActiveParameter);
        Assert.Equal("Draws a tile.", help.Signatures[0].Documentation);
    }

    [Theory]
    [InlineData("Draw(1, Clamp(3, $", "u8 Clamp(u8 value, u8 low, u8 high)", new[] { "u8 value", "u8 low", "u8 high" }, 1)]
    [InlineData("p.Hurt($", "void Hurt(this Player player, u8 amount)", new[] { "u8 amount" }, 0)]
    [InlineData("Video.Scroll(1, $", "static void Scroll(i16 dx, i16 dy)", new[] { "i16 dx", "i16 dy" }, 1)]
    [InlineData("p.Move(1, $", "void Move(u8 a, u8 b)", new[] { "u8 a", "u8 b" }, 1)]
    [InlineData("players[1].Move(1$, 2);", "void Move(u8 a, u8 b)", new[] { "u8 a", "u8 b" }, 0)]
    [InlineData("Move(p, 1, $", "void Move(u8 a, u8 b)", new[] { "u8 a", "u8 b" }, 1)]
    public async Task The_innermost_call_is_described_with_the_parameters_its_parentheses_take(
        string typed, string function, string[] parameters, int activeParameter)
    {
        var help = await HelpAsync(typed);

        var signature = Assert.Single(help!.Signatures);
        Assert.Equal(function, signature.Label);
        Assert.Equal(parameters, signature.Parameters);
        Assert.Equal(activeParameter, signature.ActiveParameter);
    }

    // A receiver function written for the type is a member its methods call through the receiver (#3068), so a bare call
    // takes the parameters after its receiver.
    [Fact]
    public async Task A_bare_call_of_a_receiver_function_of_the_class_takes_the_parameters_after_its_receiver()
    {
        var help = await AskAsync("textDocument/signatureHelp", """
            struct Hero
            {
                u8 x;
                void Run() { Push(1, $ }
            }
            void Push(this Hero hero, u8 a, u8 b) { }
            """);

        var signature = Read(help!["signatures"]!.AsArray().Single()!.AsObject());
        Assert.Equal(["u8 a", "u8 b"], signature.Parameters);
        Assert.Equal(1, signature.ActiveParameter);
    }

    [Fact]
    public async Task A_call_that_names_no_one_function_offers_each_it_may_name()
    {
        var help = await HelpAsync("Paint($");

        Assert.Equal(
            ["void Paint(this Player player, u8 color)", "void Paint(this Enemy enemy, u8 color, u8 shade)"],
            help!.Signatures.Select(signature => signature.Label));
    }

    [Theory]
    [InlineData("p.Show($", 0)]
    [InlineData("i16 x = 300; p.Show(x$);", 1)]
    [InlineData("i16 x = 300; players[0].Show(x$);", 1)]
    public async Task A_call_through_a_value_lists_the_receivers_overloads_even_while_typing(string typed, int active)
    {
        var help = await HelpAsync(typed);

        Assert.NotNull(help);
        Assert.Equal(["u8 x", "i16 x"], help.Signatures.Select(signature => Assert.Single(signature.Parameters)));
        Assert.Equal(active, help.ActiveSignature);
        Assert.Equal(0, help.Signatures[active].ActiveParameter);
    }

    [Theory]
    [InlineData("Cue(cue, x$)", "")]
    [InlineData("Cue(cue, x$)", "struct Quiet : ICue { u8 hp; void Cue(i16 step) { } }")]
    [InlineData("cue.Cue(x$)", "")]
    [InlineData("Cue(cue, $", "")]
    public async Task A_call_through_an_interface_offers_its_member_in_either_form(string typed, string other)
    {
        var help = await AskAsync("textDocument/signatureHelp", $$"""
            interface ICue { void Cue(i16 amount); }
            struct Fader : ICue { u8 v; }
            void Cue(this Fader f, i16 delta) { }
            {{other}}
            inline void Bell(ICue cue, i16 x) { {{typed}}; }
            """);

        var signature = Read(Assert.Single(help!["signatures"]!.AsArray())!.AsObject());
        Assert.Equal(["i16 amount"], signature.Parameters);
        Assert.Equal(0, signature.ActiveParameter);
    }

    [Theory]
    [InlineData("u8 a = 1 + $")]
    [InlineData("Draw(1); $")]
    [InlineData("if (p.x == $")]
    public async Task Outside_an_argument_list_there_is_no_call(string typed)
    {
        Assert.Null(await HelpAsync(typed));
    }

    private static async Task<Help?> HelpAsync(string typed)
    {
        var help = await AskAsync("textDocument/signatureHelp", $$"""
            void Main()
            {
                Player p;
                Player players[2];
                {{typed}}
            }
            """, Types);
        return help is null ? null : new Help(
            help["signatures"]!.AsArray().Select(signature => Read(signature!.AsObject())).ToArray(),
            help["activeSignature"]!.GetValue<int>());
    }

    // Each parameter as the text of the label its offsets mark.
    private static Signature Read(JsonObject signature)
    {
        var label = signature["label"]!.GetValue<string>();
        return new Signature(
            label,
            signature["parameters"]!.AsArray().Select(parameter => label[parameter!["label"]![0]!.GetValue<int>()..parameter["label"]![1]!.GetValue<int>()]).ToArray(),
            signature["activeParameter"]!.GetValue<int>(),
            signature["documentation"]?["value"]?.GetValue<string>());
    }

    private sealed record Help(IReadOnlyList<Signature> Signatures, int ActiveSignature);

    private sealed record Signature(string Label, IReadOnlyList<string> Parameters, int ActiveParameter, string? Documentation);
}
