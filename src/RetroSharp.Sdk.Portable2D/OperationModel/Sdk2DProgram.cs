using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

// The portable SDK operations a program holds, split into a main stream plus a
// stream for each body the program shares, collected once, which its calls
// reference through a CallSubroutine marker. It is what a target plans from the
// program whole; a target emits a call from its own reading of that call
// (Sdk2DCallReader), never from these streams.
public abstract record SpriteStreamItem
{
    // An operation, in the order the walk reaches it.
    public sealed record Op(SpriteDraw Operation) : SpriteStreamItem;

    // A call of a body the program shares, whose operations are in the stream of its name.
    public sealed record CallSubroutine(string Name) : SpriteStreamItem;
}

public sealed record Sdk2DProgram(
    IReadOnlyList<SpriteStreamItem> Main,
    IReadOnlyDictionary<string, IReadOnlyList<SpriteStreamItem>> Subroutines,
    SdkCameraProgram? Camera = null,
    SdkCollisionProgram? Collision = null,
    SdkTileChangeProgram? TileChanges = null)
{
    /// <summary>The Animation.Pose calls of the program, each where the walk meets it, which <see cref="SpriteArt.ClipsOf"/> checks against the art.</summary>
    public IReadOnlyList<ResolvedTargetIntrinsicCall> Poses { get; init; } = [];

    public SdkCameraProgram CameraProgram => Camera ?? SdkCameraProgram.Empty;

    public SdkCollisionProgram CollisionProgram => Collision ?? SdkCollisionProgram.Empty;

    public SdkTileChangeProgram TileChangeProgram => TileChanges ?? SdkTileChangeProgram.Empty;
    /// <summary>
    /// The operations in the order the program reaches them: the main stream with each subroutine's operations at
    /// each of its calls, as many times as it is called, whatever order the subroutines' bodies are emitted in.
    /// </summary>
    public IReadOnlyList<SpriteDraw> InCallOrder()
    {
        var operations = new List<SpriteDraw>();
        Expand(Main, operations);
        return operations;
    }

    /// <summary>
    /// Every operation once: the main stream's, then each subroutine's. What a target plans
    /// from the operations a program holds, whatever the number of calls that reach each, reads these.
    /// </summary>
    public IReadOnlyList<SpriteDraw> EachOnce() =>
        Main
            .Concat(Subroutines.Values.SelectMany(stream => stream))
            .OfType<SpriteStreamItem.Op>()
            .Select(item => item.Operation)
            .ToArray();

    private void Expand(IReadOnlyList<SpriteStreamItem> stream, List<SpriteDraw> operations)
    {
        foreach (var item in stream)
        {
            switch (item)
            {
                case SpriteStreamItem.Op op:
                    operations.Add(op.Operation);
                    break;
                case SpriteStreamItem.CallSubroutine call:
                    if (!Subroutines.TryGetValue(call.Name, out var subroutine))
                    {
                        throw new InternalCompilerError($"SDK program references missing subroutine stream '{call.Name}'.");
                    }

                    Expand(subroutine, operations);
                    break;
            }
        }
    }
}
