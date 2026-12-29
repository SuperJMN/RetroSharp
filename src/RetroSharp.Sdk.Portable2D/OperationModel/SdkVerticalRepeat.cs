namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// Target-neutral rules of <c>Scene.RepeatVertically()</c>: the declared world repeats every
/// height rows, so the camera Y runs past its last row, or above its first, without end. Each
/// target streams the repeated rows and reports its own limits with these diagnostics.
/// </summary>
/// <remarks>
/// A camera query takes a world Y and finds its row by counting from the camera's top source row,
/// as the screen shows it, instead of dividing the world Y by the period: the camera word wraps at
/// 65536 pixels, which a period need not divide, and counting from the camera keeps the answer on
/// the rows the screen shows however far the camera went. The row offset of a word Y from the
/// camera's top tile is a signed 13-bit value; adding <see cref="RowBias"/> to it and to the top
/// source row makes it non-negative and at most <see cref="RowMaximum"/>, ready for an unsigned
/// modulo by the height.
/// </remarks>
public static class SdkVerticalRepeat
{
    /// <summary>The source spelling of the declaration.</summary>
    public const string Declaration = "Scene.RepeatVertically()";

    /// <summary>The tallest world that repeats: row cursors are bytes.</summary>
    public const int MaximumHeight = byte.MaxValue;

    // A word pixel shifted right by three: rows from -4096 to 4095.
    private const int SignedRowSpan = 4096;

    /// <summary>
    /// A multiple of <paramref name="height"/> at least as large as the most negative row offset of
    /// a word Y from the camera, so offset plus bias stays non-negative and keeps its row.
    /// </summary>
    public static int RowBias(int height) => (SignedRowSpan + height - 1) / height * height;

    /// <summary>
    /// The largest biased row: the farthest row offset below the camera, the last value of the
    /// camera's top row cursor and the bias. The cursor counts below <paramref name="cameraRows"/>:
    /// the height, or a multiple of it the target counts round instead.
    /// </summary>
    public static int RowMaximum(int height, int cameraRows) => SignedRowSpan - 1 + cameraRows - 1 + RowBias(height);

    /// <summary>A power-of-two height wraps a two's complement row with a mask, without the bias.</summary>
    public static bool WrapsByMask(int height) => (height & (height - 1)) == 0;

    /// <summary>
    /// The steps of a binary long division of a value up to <paramref name="maximum"/> by
    /// <paramref name="height"/>, largest first: the height shifted left by each step.
    /// </summary>
    public static IReadOnlyList<int> DivisionSteps(int height, int maximum)
    {
        var step = 0;
        while ((height << (step + 1)) <= maximum)
        {
            step++;
        }

        var steps = new List<int>(step + 1);
        for (; step >= 0; step--)
        {
            steps.Add(height << step);
        }

        return steps;
    }

    /// <summary>
    /// Refuses a second declaration of the repeat, at its call: a scene repeats vertically by one
    /// <c>Scene.RepeatVertically()</c> or one <c>Scene.Strip</c>, which composes a scene that repeats. Beside a strip,
    /// <c>Scene.RepeatVertically()</c> is the one refused, whichever comes first, as the strip already says it. A second
    /// strip is a second scene, which the plan refuses before (SdkStaticSetupPlan.RefuseSecondScenes).
    /// </summary>
    /// <param name="declarations">The program's declarations, in walk order (<see cref="SdkStaticSetupPlan.RepeatsVertically"/>).</param>
    internal static void Require(IEnumerable<SdkStaticSetupStep> declarations)
    {
        SdkStaticSetupStep? first = null;
        foreach (var step in declarations)
        {
            if (first is null)
            {
                first = step;
                continue;
            }

            if (first.GetType() == step.GetType())
            {
                throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkOperationTarget, $"{Declaration} is already declared.");
            }

            var repeat = step is SdkStaticSetupStep.WorldRepeatVertically ? step : first;
            throw Diagnostics.Error(
                repeat.Span,
                DiagnosticCodes.SdkOperationTarget,
                $"{SdkWorldStrip.Declaration} already repeats the scene vertically; remove {Declaration}.");
        }
    }

    /// <summary>
    /// The camera an initialization sets up over a repeating scene: the width it names, over the scene's every row from the
    /// scene's own, whatever stream row and height it names, since the camera shows the scene's rows in turn without end.
    /// </summary>
    public static SdkCameraInitCall Camera(SdkCameraInitRules rules, SdkCameraInitCall init, SourceSpan repeatAt) =>
        init with { StreamY = rules.WorldRow, Height = rules.WorldHeight, SceneRowsAt = repeatAt };

    /// <summary>
    /// The scene a target repeats: it starts at the target's top row, <paramref name="sceneRow"/> counting from it, and is
    /// at most <see cref="MaximumHeight"/> rows tall. A refusal is placed <paramref name="at"/>, the declaration of the repeat.
    /// </summary>
    public static void RequireScene(string target, SourceSpan at, int sceneRow, int height)
    {
        if (sceneRow != 0)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"Target '{target}' repeats a scene vertically only when the scene starts at the top row; it starts at row {sceneRow}. Start it at row 0.");
        }

        if (height > MaximumHeight)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"Target '{target}' repeats a scene vertically only up to {MaximumHeight} rows tall; the scene has {height}. Use a shorter scene.");
        }
    }

    /// <summary>A world this target cannot repeat, and why.</summary>
    public static CompilerDiagnosticException Unsupported(string target, SourceSpan at, string reason) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget, $"Target '{target}' cannot repeat this scene vertically: {reason}.");

    /// <summary>The vertical scroll maximum has no answer over a world whose camera Y has no end.</summary>
    public static CompilerDiagnosticException NoVerticalScrollMax(string target, SourceSpan at) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget,
            $"Target '{target}' has no Camera.VerticalScrollMax() for a scene that repeats vertically: its camera Y has no end. Remove the query or use a scene that does not repeat.");
}
