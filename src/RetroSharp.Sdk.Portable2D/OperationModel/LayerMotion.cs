namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The addresses of a word's bytes, in whichever order the machine keeps them.</summary>
public readonly record struct RuntimeWord(ushort Low, ushort High);

/// <summary>
/// Where a layer lies on one axis for a camera position: the pixel of the layer's own art at the screen's left or top
/// edge, <c>floor((Step * camera + Start) / 65536)</c>. It depends on the camera alone, so no route drifts. The result is
/// the pixel nearest the exact position, halves rounded right and down. <see cref="Step"/> and <see cref="Start"/> are
/// rounded up, so over the scene's camera positions their error never takes an exact half to the pixel before, and stays
/// under a 65536th of a pixel for each pixel the camera moves.
/// </summary>
public readonly record struct LayerMotion(int Step, long Start)
{
    /// <summary>The <see cref="Step"/> of a layer that moves as the camera does.</summary>
    public const int WholeStep = 65536;

    private static readonly ProgramSyntax Source = RuntimeSource.Parse("LayerMotion.rcs");

    /// <summary>Bytes the routine of <see cref="Place"/> works in.</summary>
    public const int ScratchBytes = 10;

    /// <summary>
    /// The motion of a layer with a parallax factor and an offset, over a map whose parallax origin lies at
    /// <paramref name="origin"/>, on a screen of <paramref name="view"/> pixels. The camera is in pixels of the scene,
    /// which starts at the map's pixel <paramref name="sceneStart"/> and is <paramref name="scene"/> pixels long; over one
    /// shorter than the screen the camera is negative. Null when a position, or a value it comes from, does not fit an i16.
    /// </summary>
    public static LayerMotion? Create(double factor, double offset, double origin, int view, int sceneStart, int scene)
    {
        if (new[] { factor, offset, origin }.Any(value => !(Math.Abs(value) <= short.MaxValue)))
        {
            return null;
        }

        // A decimal keeps the factor Tiled wrote, such as 0.15, where a double is only near it.
        var exactFactor = (decimal)factor;
        var (first, last) = (Math.Min(0, scene - view), Math.Max(0, scene - view));
        var step = (int)Math.Ceiling(exactFactor * WholeStep);
        var left = first + sceneStart;
        var exact = left + ((exactFactor - 1) * (left + (view / 2m) - (decimal)origin)) - (decimal)offset;
        var motion = new LayerMotion(step, (long)Math.Ceiling((exact + 0.5m) * WholeStep) - ((long)step * first));
        return Fits(motion.At(first)) && Fits(motion.At(last)) ? motion : null;

        static bool Fits(long position) => position is >= short.MinValue and <= short.MaxValue;
    }

    public long At(int camera) => (((long)Step * camera) + Start) >> 16;

    /// <summary>
    /// The routine that writes the position for the camera whose bytes it reads, which are those of the camera on screen
    /// and not of the one the game asked for.
    /// </summary>
    public RuntimeRoutine Place(RuntimeWord camera, RuntimeWord position, ushort scratch)
    {
        var program = RuntimeSource.Lower(Source,
            ("StepWhole", Step >> 16), ("StepHigh", (byte)(Step >> 8)), ("StepLow", (byte)Step),
            ("StartWhole", (short)(Start >> 16)), ("StartHigh", (byte)(Start >> 8)), ("StartLow", (byte)Start));
        return new(program.Functions.Single().Block, new Dictionary<string, ushort>
        {
            ["axis.cameraLow"] = camera.Low,
            ["axis.cameraHigh"] = camera.High,
            ["axis.positionLow"] = position.Low,
            ["axis.positionHigh"] = position.High,
        }, new("layer motion", scratch, ScratchBytes));
    }
}
