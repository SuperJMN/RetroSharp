namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkCameraInitTests
{
    // A camera over up to the world's width, whose whole stream area must fit 30 background rows.
    private static readonly SdkCameraInitRules Band = new("NES", WorldWidth: 64, WorldHeight: 12)
    {
        StreamRows = 30,
    };

    // The same camera over a background that buffers what fits below the stream row.
    private static readonly SdkCameraInitRules Clipped = Band with { StreamRows = 32, ClipsHeight = true };

    // A camera that must name the world's own width and stream row.
    private static readonly SdkCameraInitRules Matching = new("Master System", WorldWidth: 40, WorldHeight: 4) { WorldRow = 10, StartsAtWorldRow = true, CoversWorldWidth = true };

    // The author's Camera.Init call.
    private static SdkCameraInitCall Init(int width, int streamY, int height) =>
        new(width, streamY, height) { Span = OperationSpan.At };

    // A refusal of the call's arguments, placed on the call.
    private static string Refusal(SdkCameraInitRules rules, int width, int streamY, int height) =>
        OperationSpan.Located(DiagnosticCodes.SdkArgumentOutOfRange, () => SdkCameraInit.Require(rules, Init(width, streamY, height))).Diagnostics[0].Message;

    [Fact]
    public void The_last_activated_scene_sets_the_right_edge_of_the_combined_band()
    {
        var rules = Clipped with { WorldWidth = 4097 };
        var camera = SdkCameraInit.World(rules).WithSceneSources(OperationSpan.At, default);

        var error = OperationSpan.Located(DiagnosticCodes.SdkArgumentOutOfRange, () => SdkCameraInit.Require(rules, camera));

        Assert.Contains("Combined scene width (4097 columns) must be between 1 and 4096", error.Diagnostics[0].Message);
    }

    [Fact]
    public void The_repeating_scene_sets_the_stream_row()
    {
        var rules = Band with { WorldRow = 30 };
        var camera = SdkVerticalRepeat.Camera(rules, new SdkCameraInitCall(1, 0, 1), OperationSpan.At);

        var error = OperationSpan.Located(DiagnosticCodes.SdkArgumentOutOfRange, () => SdkCameraInit.Require(rules, camera));

        Assert.Contains("Scene stream row (30) must be between 0 and 29 on NES.", error.Diagnostics[0].Message);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(64, 18, 12)]
    [InlineData(64, 29, 1)]
    public void A_camera_within_the_world_and_the_stream_rows_is_accepted(int width, int streamY, int height) =>
        SdkCameraInit.Require(Band, Init(width, streamY, height));

    [Theory]
    [InlineData(0, 0, 1, "argument 1 must be between 1 and 64")]
    [InlineData(4097, 0, 1, "argument 1 must be between 1 and 64")]
    [InlineData(65, 0, 1, "argument 1 must be between 1 and 64")]
    [InlineData(64, -1, 1, "argument 2 must be between 0 and 29")]
    [InlineData(64, 0, 0, "argument 3 must be between 1 and 12")]
    [InlineData(64, 0, 13, "argument 3 must be between 1 and 12")]
    [InlineData(64, 19, 12, "argument 3 must be between 1 and 11")]
    public void A_camera_outside_the_world_or_the_stream_rows_is_rejected(int width, int streamY, int height, string message)
    {
        var error = Refusal(Band, width, streamY, height);
        Assert.Equal($"'Camera.Init' {message} on NES.", error);
    }

    // A clipping background only needs the stream row among its rows; the height may run past them.
    [Fact]
    public void A_clipping_background_holds_the_stream_row_and_streams_the_rest()
    {
        SdkCameraInit.Require(Clipped, Init(64, 31, 12));

        Assert.Contains(
            "argument 2 must be between 0 and 31",
            Refusal(Clipped, 64, 32, 1),
            StringComparison.Ordinal);
    }

    // A camera that writes the world's rows from its stream row, over a world whose rows start at background row 6.
    private static readonly SdkCameraInitRules FromWorldRow = Band with { WorldRow = 6, StartsAtWorldRow = true };

    // The camera keeps every other rule of its band: up to the world's width, any height that fits. Its stream row
    // must be the world's, and a stream area outside the background still names the background first.
    [Theory]
    [InlineData(64, 6, 12, null)]
    [InlineData(1, 6, 1, null)]
    [InlineData(64, 0, 12, "argument 2 must be 6 to match the scene's stream row")]
    [InlineData(64, 8, 12, "argument 2 must be 6 to match the scene's stream row")]
    [InlineData(64, 19, 12, "argument 3 must be between 1 and 11")]
    public void A_camera_that_writes_from_its_stream_row_names_the_worlds_row(int width, int streamY, int height, string? message)
    {
        if (message is null)
        {
            SdkCameraInit.Require(FromWorldRow, Init(width, streamY, height));
            return;
        }

        var error = Refusal(FromWorldRow, width, streamY, height);
        Assert.Equal($"'Camera.Init' {message} on NES.", error);
    }

    [Theory]
    [InlineData(40, 10, 1, null)]
    [InlineData(40, 10, 4, null)]
    [InlineData(32, 10, 4, "argument 1 must be 40 to match the scene's width")]
    [InlineData(40, 9, 4, "argument 2 must be 10 to match the scene's stream row")]
    [InlineData(40, 10, 0, "argument 3 must be between 1 and 4")]
    [InlineData(40, 10, 5, "argument 3 must be between 1 and 4")]
    public void A_matching_camera_names_the_worlds_width_and_stream_row(int width, int streamY, int height, string? message)
    {
        if (message is null)
        {
            SdkCameraInit.Require(Matching, Init(width, streamY, height));
            return;
        }

        Assert.Equal($"'Camera.Init' {message} on Master System.", Refusal(Matching, width, streamY, height));
    }

    public static TheoryData<string, SdkCameraInitRules, int, int, int> WorldCameras => new()
    {
        // The rows the background holds from the world's row, when the camera streams no rows.
        { "a band over a world that fits it", Band, 64, 0, 12 },
        { "a band over a world taller than the background", Band with { WorldHeight = 40 }, 64, 0, 30 },
        { "a band from row 6 over a world taller than the background", FromWorldRow with { WorldHeight = 40 }, 64, 6, 24 },
        // Every row of the world, when the camera clips rows or covers the world.
        { "a clipping background", Clipped with { WorldHeight = 40 }, 64, 0, 40 },
        { "a camera that covers the world", Matching, 40, 10, 4 },
    };

    // A program that names no Camera.Init has the camera over its world, which the target's own rules accept (#1717).
    [Theory]
    [MemberData(nameof(WorldCameras))]
    public void The_world_camera_covers_what_the_target_holds_of_the_world(string world, SdkCameraInitRules rules, int width, int streamY, int height)
    {
        var camera = SdkCameraInit.World(rules);

        Assert.True((camera.Width, camera.StreamY, camera.Height) == (width, streamY, height), $"{world}: ({camera.Width}, {camera.StreamY}, {camera.Height})");
        SdkCameraInit.Require(rules, camera);
    }

    // A call of the program other than the one a refusal names.
    private static readonly SourceSpan Elsewhere = new(new SourceFile("game.rcs", "Camera.Init(32, 0, 4);"), 0, 22);

    // A program has one camera band: the first Camera.Init in call order sets it up, a later one must repeat it, and the
    // first that names another band is refused at its call (#3686).
    [Theory]
    [InlineData(32, 0, 4, null)]
    [InlineData(31, 0, 4, "argument 1 must be 32")]
    [InlineData(32, 1, 4, "argument 2 must be 0")]
    [InlineData(32, 0, 3, "argument 3 must be 4")]
    public void The_setup_is_the_first_band_and_a_later_init_repeats_it(int width, int streamY, int height, string? refused)
    {
        var first = new SdkCameraInitCall(32, 0, 4) { Span = Elsewhere };
        var later = Init(width, streamY, height);
        SdkCameraInitCall[] callOrder = [first, later, new SdkCameraInitCall(16, 0, 2) { Span = Elsewhere }];

        if (refused is null)
        {
            Assert.Same(first, SdkCameraInit.Setup(SdkCameraProgram.FromOperations(callOrder.Take(2)), SdkCollisionProgram.Empty, () => Band));
            return;
        }

        var error = OperationSpan.Located(DiagnosticCodes.SdkArgumentOutOfRange, () => SdkCameraInit.Setup(SdkCameraProgram.FromOperations(callOrder), SdkCollisionProgram.Empty, () => Band));
        Assert.Equal(
            $"'Camera.Init' {refused} to match the first camera band.",
            error.Diagnostics[0].Message);
    }

    // Camera.VerticalScrollMax() answers a byte: a camera whose largest Y does not fit it is refused at the query.
    [Fact]
    public void A_vertical_scroll_limit_past_a_byte_is_refused_at_the_query()
    {
        Assert.Equal(248, SdkCameraInit.VerticalScrollMax(OperationSpan.At, rows: 18 + 31, visibleRows: 18));

        var error = OperationSpan.Located(
            DiagnosticCodes.SdkOperationTarget,
            () => SdkCameraInit.VerticalScrollMax(OperationSpan.At, rows: 18 + 32, visibleRows: 18));
        Assert.Equal(
            "Camera.VerticalScrollMax() would be 256px, which exceeds its 8-bit result; use a scene, or a Camera.Init height, of at most 49 rows.",
            error.Diagnostics[0].Message);
        OperationSpan.Located(
            DiagnosticCodes.SdkOperationTarget,
            () => SdkCameraInit.RequireWorldWithinVerticalScrollMax(OperationSpan.At, worldRows: 18 + 32, visibleRows: 18));
    }

    [Fact]
    public void A_camera_program_expands_subroutine_calls_in_order_and_visits_each_body_once()
    {
        var init = new SdkCameraInitCall(32, 0, 18);
        var move = new SdkCameraSetPositionCall(8, 0, ScrollAxes.Horizontal);
        var program = new SdkCameraProgram(
            [
                new SdkCameraStreamItem.Op(init),
                new SdkCameraStreamItem.CallSubroutine("step"),
                new SdkCameraStreamItem.CallSubroutine("step"),
            ],
            new Dictionary<string, IReadOnlyList<SdkCameraStreamItem>>(StringComparer.Ordinal)
            {
                ["step"] = [new SdkCameraStreamItem.Op(move)],
            });

        Assert.Equal(new SdkCameraOperation[] { init, move, move }, program.InCallOrder());
        Assert.Equal(new SdkCameraOperation[] { init, move }, program.EachOnce());
        Assert.Equal([move], program.SetPositionsEachOnce());
        Assert.Same(init, SdkCameraInit.Setup(program, SdkCollisionProgram.Empty, () => Band));
    }
}
