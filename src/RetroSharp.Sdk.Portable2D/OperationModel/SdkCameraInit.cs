namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// What a target's camera allows its initialization call, <c>(width, streamY, height)</c>, to name over
/// its world.
/// </summary>
/// <param name="Target">The target id the diagnostics name.</param>
/// <param name="WorldWidth">The world's width in columns: the most a camera may cover, or what it must name.</param>
/// <param name="WorldHeight">The world's height in rows: the most rows a camera may name.</param>
public sealed record SdkCameraInitRules(string Target, int WorldWidth, int WorldHeight)
{
    /// <summary>The background row the world's rows start at, where the camera over the world starts (<see cref="SdkCameraInit.World"/>).</summary>
    public int WorldRow { get; init; }

    /// <summary>
    /// The camera writes the world's rows from its own stream row, so that row must be <see cref="WorldRow"/>;
    /// otherwise the camera's stream row is its own.
    /// </summary>
    public bool StartsAtWorldRow { get; init; }

    /// <summary>
    /// The camera covers the world's own width from <see cref="WorldRow"/>, with a height of up to
    /// the world's rows, which the world's own placement on the background already fits; otherwise it
    /// covers up to the world's width, within <see cref="StreamRows"/>.
    /// </summary>
    public bool CoversWorldWidth { get; init; }

    /// <summary>The background rows the camera's stream area starts within.</summary>
    public int StreamRows { get; init; }

    /// <summary>
    /// The target buffers only the rows that fit below the stream row and streams the rest, so only
    /// the stream row must fall within <see cref="StreamRows"/>; otherwise the whole height must.
    /// </summary>
    public bool ClipsHeight { get; init; }
}

/// <summary>
/// Target-neutral argument rules and diagnostics of the camera's initialization call,
/// <c>(width, streamY, height)</c>: the width the camera covers, the background row its stream area starts at, and the rows it names. Each
/// target reads the arguments as constants, supplies its world and background with
/// <see cref="SdkCameraInitRules"/>, and keeps the rules of its own buffers and of a repeating world
/// (<see cref="SdkVerticalRepeat"/>). A program that names no initialization has the camera over its world
/// (<see cref="World"/>, #1717). The camera needs a scene, and its vertical scroll limit
/// is answered here too (<see cref="VerticalScrollMax"/>), from the rows each target's camera names.
/// </summary>
public static class SdkCameraInit
{
    /// <summary>The widest world a camera covers, in columns.</summary>
    public const int MaximumWidth = 4096;

    // The public names the refusals give, the same on every target.
    private const string VerticalScrollMaxQuery = "Camera.VerticalScrollMax()";
    internal const string InitCall = "Camera.Init";

    /// <summary>The fixed routine, on every target, that draws the boot's screen again for a camera that restarts (#2143).</summary>
    public const string RestartLabel = "camera_restart_screen";

    /// <summary>The public call that moves the camera, as refusals name it.</summary>
    public const string SetPositionCall = "Camera.SetPosition";

    /// <summary>
    /// Checks the arguments in declaration order. A camera that starts on the world's own row still
    /// reports a band outside the background before a mismatch with that row.
    /// </summary>
    public static void Require(SdkCameraInitRules rules, SdkCameraInitCall init)
    {
        if (rules.CoversWorldWidth)
        {
            Check(init, 0, init.Width, rules.WorldWidth, rules.WorldWidth, rules.Target, $"{rules.WorldWidth} to match the scene's width");
            RequireWorldRow();
            Check(init, 2, init.Height, 1, rules.WorldHeight, rules.Target);
            return;
        }

        Check(init, 0, init.Width, 1, Math.Min(MaximumWidth, rules.WorldWidth), rules.Target);
        Check(init, 1, init.StreamY, 0, rules.StreamRows - 1, rules.Target);
        var height = rules.ClipsHeight ? rules.WorldHeight : Math.Min(rules.WorldHeight, rules.StreamRows - init.StreamY);
        Check(init, 2, init.Height, 1, height, rules.Target);
        if (rules.StartsAtWorldRow) RequireWorldRow();

        void RequireWorldRow() => Check(init, 1, init.StreamY, rules.WorldRow, rules.WorldRow, rules.Target,
            $"{rules.WorldRow} to match the scene's stream row");
    }

    /// <summary>
    /// The camera a program has when it names no initialization: the world's width from the world's row, and the
    /// world's rows when the camera clips them or covers the world, otherwise the rows the background holds from that
    /// row, the band a camera that streams no rows can show (#1717). It passes <see cref="Require"/> by construction, as
    /// a scene's declaration already holds its width to <see cref="MaximumWidth"/>.
    /// </summary>
    public static SdkCameraInitCall World(SdkCameraInitRules rules)
    {
        var height = rules.ClipsHeight || rules.CoversWorldWidth
            ? rules.WorldHeight
            : Math.Min(rules.WorldHeight, rules.StreamRows - rules.WorldRow);
        return new SdkCameraInitCall(rules.WorldWidth, rules.WorldRow, height);
    }

    /// <summary>
    /// The camera <paramref name="camera"/> and <paramref name="callOrder"/>, a program's operations in the order it
    /// reaches them, set up: its first initialization, or, in a program that moves, applies or queries the camera and
    /// names none, the camera over its world (<see cref="World"/> of <paramref name="rules"/>); <see langword="null"/> when it never uses one. Every target
    /// reads it before it emits the program, so that where a camera call is compiled never decides whether it works
    /// (#1859): every camera call compiles for its camera, and the boot sets the camera up at its start, as the
    /// initialization does, so a call that runs before any initialization finds the camera at (0, 0). The camera over
    /// the world is never an operation of the program.
    /// A program has one camera band: a later initialization restarts the camera (<see cref="Restarts"/>) and must name
    /// the first one's band, so every camera call and routine compiles against the one this returns, and the first that
    /// names another is refused at its call, alike on every target (#3686).
    /// </summary>
    public static SdkCameraInitCall? Setup(
        SdkCameraProgram camera,
        SdkCollisionProgram collision,
        Func<SdkCameraInitRules> rules)
    {
        SdkCameraInitCall? setup = null;
        foreach (var init in camera.InCallOrder().OfType<SdkCameraInitCall>())
        {
            setup ??= init;
            RequireBand(setup, init);
        }

        return setup ?? (HasCamera(camera, collision) ? World(rules()) : null);
    }

    /// <summary>
    /// Whether the program <paramref name="camera"/> and <paramref name="collision"/> come from has a camera, the one
    /// <see cref="Setup"/> sets up: it initializes, moves or applies one, or queries the camera's boxes.
    /// </summary>
    public static bool HasCamera(SdkCameraProgram camera, SdkCollisionProgram collision) =>
        camera.EachOnce().Any(operation => operation is SdkCameraInitCall or SdkCameraSetPositionCall or SdkCameraApplyCall)
        || collision.HasCameraQueries;

    // Refuses a later initialization that names another band than the program's first, at its call.
    private static void RequireBand(SdkCameraInitCall first, SdkCameraInitCall later)
    {
        Match(0, later.Width, first.Width);
        Match(1, later.StreamY, first.StreamY);
        Match(2, later.Height, first.Height);

        void Match(int slot, int value, int expected)
        {
            if (value != expected)
                Check(later, slot, value, expected, expected, null, $"{expected} to match the first camera band");
        }
    }

    /// <summary>
    /// The initializations <paramref name="camera"/> reaches after its first, which the boot sets up
    /// (<see cref="Setup"/>), by the site of their call (<see cref="SdkCameraOperation.Site"/>), or none for a program that
    /// activates worlds: each places the camera at run time as the boot does, so a target draws the screen again for
    /// it, from the world at the camera's start (#2143), instead of leaving the old camera's picture in the background.
    /// A call a shared body holds, reached twice, is one of them: its one copy also runs after the first.
    /// </summary>
    public static IReadOnlySet<Sdk2DCallSite> Restarts(SdkCameraProgram camera, bool activatesWorlds)
    {
        var inits = camera.InitsInCallOrder();
        if (activatesWorlds || inits.Count == 0)
        {
            // A program that activates worlds keeps the old camera's screen: the boot's is not the active world's.
            return new HashSet<Sdk2DCallSite>();
        }

        return inits.Skip(1).Select(init => init.Site).ToHashSet();
    }

    /// <summary>A short scene keeps the follow at its centred start. Other scenes use the scroll limit.</summary>
    public static int? FixedFollowY(int? startRow) =>
        startRow < 0 ? startRow * SdkCameraStreamPlan.TilePixels : null;

    /// <summary>
    /// The largest camera Y, in pixels, whose screen of <paramref name="visibleRows"/> rows stays within the
    /// <paramref name="rows"/> rows below camera Y 0; 0 when they fit the screen.
    /// </summary>
    public static int LargestY(int rows, int visibleRows) => Math.Max(0, (rows - visibleRows) * SdkCameraStreamPlan.TilePixels);

    /// <summary>
    /// The vertical scroll limit's answer, the camera's <see cref="LargestY"/>, which its result holds in a byte.
    /// </summary>
    /// <param name="rows">
    /// The rows below camera Y 0 that the camera names: the setup's (<see cref="Setup"/>), or, in a program that never
    /// moves the camera, those of the camera over its world (<see cref="World"/>).
    /// </param>
    /// <param name="visibleRows">The rows the target's screen shows, a fact of the target.</param>
    /// <param name="startRow">The row the camera's band starts at, which <paramref name="rows"/> counts in; 0 when it starts at the top.</param>
    /// <param name="at">The query's call, where a limit past the byte is refused.</param>
    public static byte VerticalScrollMax(SourceSpan at, int rows, int visibleRows, int startRow = 0)
    {
        RequireByte(at, rows, visibleRows, startRow == 0 ? $"a scene, or a {InitCall} height," : $"a {InitCall} height", startRow);
        return (byte)LargestY(rows, visibleRows);
    }

    /// <summary>
    /// Refuses a world of <paramref name="worldRows"/> rows whose vertical scroll limit, when the camera answers it
    /// from the world's own height, does not fit the query's byte, at the query's call <paramref name="at"/>.
    /// </summary>
    public static void RequireWorldWithinVerticalScrollMax(SourceSpan at, int worldRows, int visibleRows) => RequireByte(at, worldRows, visibleRows, "a scene", 0);

    private static void RequireByte(SourceSpan at, int rows, int visibleRows, string shorter, int startRow)
    {
        var largestY = LargestY(rows, visibleRows);
        if (largestY > byte.MaxValue)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{VerticalScrollMaxQuery} would be {largestY}px, which exceeds its 8-bit result; use {shorter} " +
                $"of at most {visibleRows + (byte.MaxValue / SdkCameraStreamPlan.TilePixels) - startRow} rows" +
                (startRow == 0 ? "." : $", as its band starts at row {startRow}."));
        }
    }

    private static void Check(SdkCameraInitCall init, int slot, int value, int min, int max, string? target, string? meaning = null)
    {
        if (meaning is null && min == max) meaning = $"{min}";
        if ((slot == 0 ? init.SceneWidthAt : init.SceneRowsAt) is { } scene)
        {
            var dimension = slot switch
            {
                0 => $"Combined scene width ({value} columns)",
                1 => $"Scene stream row ({value})",
                _ => $"Scene height ({value} rows)",
            };
            SdkArgumentRange.Checked(value, min, max, dimension, scene, target, meaning);
        }
        else if (init.Invocation?.Argument(slot) is { } operand)
            SdkArgumentRange.Checked(value, min, max, operand, operand.Span, operand.Invocation.Target.TargetName, meaning);
        else
            SdkArgumentRange.Checked(value, min, max, $"'{InitCall}' argument {slot + 1}", init.Span, target, meaning);
    }
}
