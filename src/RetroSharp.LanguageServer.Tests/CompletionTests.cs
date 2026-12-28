using System.Text.Json.Nodes;
using Xunit;
using static RetroSharp.LanguageServer.Tests.SourceCursor;

namespace RetroSharp.LanguageServer.Tests;

public sealed class CompletionTests
{
    private const string Library = """
        // Starts the display.
        static class Video
        {
            const u8 Rows = 18;
            static void Init() { }
        }

        u8 count;
        """;

    private const string Types = """
        struct Player
        {
            u8 x;
            const u8 Max = 3;
            static u8 best;
            static Player Spawn() { Player player; return player; }
            void Move(u8 dx) { }
        }

        enum Dir { Left, Right }

        type Spot = Player;

        void Hurt(this Player player, u8 amount) { }
        """;

    [Fact]
    public async Task Names_come_nearest_scope_first_and_a_local_hides_a_top_level_name()
    {
        var items = await CompletionsAsync("""
            struct Enemy
            {
                u8 x;

                void Chase(u8 speed)
                {
                    u8 count = 1;
                    $x = speed;
                    u8 later = 2;
                }
            }
            """, Library);

        var ranks = items.ToDictionary(item => item.Label, item => item.Rank);
        Assert.Equal(
            [("count", 0), ("speed", 0), ("x", 1), ("Chase", 1), ("Enemy", 2), ("Video", 2), ("if", 3), ("true", 3), ("u8", 3)],
            new[] { "count", "speed", "x", "Chase", "Enemy", "Video", "if", "true", "u8" }.Select(name => (name, ranks[name])));
        Assert.Equal("u8 count = 1", items.Single(item => item.Label == "count").Detail);
        Assert.DoesNotContain(items, item => item.Label is "later" or "Init" or "Rows");
        Assert.Equal("built-in type", items.Single(item => item.Label == "u8").Detail);
    }

    [Fact]
    public async Task A_local_of_a_block_closed_before_the_cursor_is_not_offered()
    {
        var items = await CompletionsAsync("""
            void Main(u8 speed)
            {
                if (speed > 1) { u8 slow = 1; }
                $
            }
            """);

        Assert.Contains(items, item => item.Label == "speed");
        Assert.DoesNotContain(items, item => item.Label == "slow");
    }

    [Theory]
    [InlineData("Player.$", new[] { "Max", "best", "Spawn" })]
    [InlineData("Dir.$", new[] { "Left", "Right" })]
    [InlineData("Video.$", new[] { "Rows", "Init" })]
    [InlineData("p.$", new[] { "x", "Move", "Hurt" })]
    [InlineData("p.Mo$", new[] { "x", "Move", "Hurt" })]
    [InlineData("spot.$", new[] { "x", "Move", "Hurt" })]
    [InlineData("alias.$", new[] { "x", "Move", "Hurt" })]
    [InlineData("same.$", new[] { "x", "Move", "Hurt" })]
    [InlineData("p.$\n    Hurt(p, 1);", new[] { "x", "Move", "Hurt" })]
    [InlineData("players[1].$", new[] { "x", "Move", "Hurt" })]
    public async Task After_a_dot_come_the_static_members_of_a_type_or_the_members_of_a_value(string typed, string[] members)
    {
        var items = await CompletionsAsync($$"""
            void Main()
            {
                Player p;
                Player players[2];
                Spot spot;
                ref Player alias = ref p;
                let same = p;
                {{typed}}
            }
            """, Types, Library);

        Assert.Equal(members, items.Select(item => item.Label));
        Assert.All(items, item => Assert.Equal(0, item.Rank));
    }

    [Theory]
    [InlineData("u8 Twice(u8 value) => val$ * 2;", "value")]
    [InlineData("u8 Twice(u8 value) => val$;", "value")]
    [InlineData("union Shape(Player, Dir);\nu8 Size(Shape shape) => shape switch { Player hero => he$, _ => 0 };", "hero")]
    [InlineData("void Main(u8 value) { Player p; p.Hurt($); }", "value")]
    public async Task An_expression_body_an_arm_or_the_arguments_of_a_call_on_a_value_see_the_names_in_scope(string main, string name)
    {
        var items = await CompletionsAsync(main, Types);

        Assert.Contains(items, item => item.Label == name && item.Rank == 0);
        Assert.DoesNotContain(items, item => item.Label == "Move");
    }

    [Fact]
    public async Task A_line_the_parser_cannot_read_still_completes_from_the_declarations_around_it()
    {
        var items = await CompletionsAsync("""
            void Main(u8 speed)
            {
                Player hero;
                u8 total = sp$ + (
                hero.Move(1);
            }
            """, Types);

        Assert.Contains(items, item => item.Label == "speed" && item.Rank == 0);
        Assert.Contains(items, item => item.Label == "hero" && item.Rank == 0);
        Assert.Contains(items, item => item.Label == "Player" && item.Rank == 2);
    }

    [Theory]
    [InlineData("// count is p.$")]
    [InlineData("u8 a = /* p.$ */ 1;")]
    [InlineData("Print(\"p.$\");")]
    [InlineData("u8 a = ) p.$ q;")]
    public async Task Nothing_is_offered_inside_a_comment_a_string_or_text_the_parser_skips(string line)
    {
        var items = await CompletionsAsync($$"""
            void Main()
            {
                Player p;
                {{line}}
            }
            """, Types);

        Assert.Empty(items);
    }

    [Fact]
    public async Task Documentation_comes_with_the_declaration()
    {
        var video = (await CompletionsAsync("void Main() { V$ }", Library)).Single(item => item.Label == "Video");

        Assert.Equal(("Starts the display.", "static class Video"), (video.Documentation, video.Detail));
    }

    private static async Task<IReadOnlyList<Item>> CompletionsAsync(string main, params string[] libraries) =>
        (await AskAsync("textDocument/completion", main, libraries))!.AsArray().Select(item => new Item(
            item!["label"]!.GetValue<string>(),
            item["sortText"]!.GetValue<string>()[0] - '0',
            item["detail"]?.GetValue<string>(),
            item["documentation"]?["value"]?.GetValue<string>())).ToArray();

    private sealed record Item(string Label, int Rank, string? Detail, string? Documentation);
}
