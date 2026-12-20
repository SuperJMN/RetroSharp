namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// The `for` loops around a draw and the band they give it, by one set of rules for whoever follows the loops: the
// frame-region summary (FrameRegions.cs), the stream walk (Streams.cs), sprite placement (SpritePlacement.cs) and a
// target as it emits them (Sdk2DCallReader).
public static partial class Portable2DAnalysis
{
    /// <summary>
    /// What is known of a <c>for</c> loop only once its body is read, and decides the band of its draws: whether it
    /// waits for a frame on every pass, so each pass draws in a frame of its own and its draws keep the single
    /// reservation of their sites, and whether an array element owns some of its draws, so its other draws own the
    /// band of their pass.
    /// </summary>
    internal readonly record struct LoopDrawFacts(bool WaitsEveryPass, bool HasOwnedDraws)
    {
        /// <summary>The band a draw of the loop keeps, of the <paramref name="band"/> the loop gives it.</summary>
        public DrawBand? Settle(DrawBand band) =>
            WaitsEveryPass ? null
            : HasOwnedDraws && band.Owner is null ? band with { Owner = band.Index }
            : band;
    }

    /// <param name="effects">What the program's code writes, which tells a loop that counts constant passes.</param>
    internal sealed class DrawLoops(FunctionEffects effects)
    {
        // The loops around the statement being read, innermost last: the band a counted loop gives its draws, or
        // null for a loop that cannot band them. Draws take the band of the innermost loop that runs more than once.
        private List<(int Id, DrawBand? Band, bool OnePass)> enclosing = [];
        private int nextId;

        /// <summary>The loops around the statement being read, to come back to (<see cref="Restore"/>).</summary>
        public object Save() => enclosing;

        public void Restore(object saved) => enclosing = (List<(int, DrawBand?, bool)>)saved;

        /// <summary>Enters a loop: its id, the band it gives its draws and whether it runs one pass, which adds none for a band to tell apart.</summary>
        public (int Id, DrawBand? Band, bool OnePass) Enter(ForSyntax loop)
        {
            var id = nextId++;
            var band = DrawBandOf(loop, id, effects);
            var entered = (id, band, band is { Count: 1 });
            enclosing.Add(entered);
            return entered;
        }

        public void Leave() => enclosing.RemoveAt(enclosing.Count - 1);

        /// <summary>A body emitted once, outside every caller's loop.</summary>
        public void EnterDetachedBody() => enclosing = [];

        /// <summary>The draw with the loops around it, and the band of the one that bands it.</summary>
        public SpriteDraw Place(SpriteDraw draw) =>
            draw with { Band = EnclosingBand(), Loops = enclosing.Select(loop => loop.Id).ToArray() };

        // A draw takes the band of the innermost loop around it that runs more than once, or none when that loop's
        // passes are not counted. Any loop around that one must wait for a frame on every pass or run once, or the
        // draw stops the build when the walk of that loop ends.
        public DrawBand? EnclosingBand() =>
            BandingLoop() is var index and >= 0 ? enclosing[index].Band : null;

        // The innermost loop around the draw that runs more than once, or the innermost one when every loop runs
        // once; -1 outside loops.
        private int BandingLoop()
        {
            for (var index = enclosing.Count - 1; index >= 0; index--)
            {
                if (!enclosing[index].OnePass)
                {
                    return index;
                }
            }

            return enclosing.Count - 1;
        }

        /// <summary>
        /// Enters a call of <paramref name="function"/> expanded where it stands. When it runs the method of an
        /// array element in a banded loop (things[k].Draw()), the band has no owner yet and k is a variable other
        /// than the loop's, the draws the method makes show the element, so its index owns their band; not for
        /// things[i].Draw() over the loop variable i, where the position already follows the element. Only the
        /// outermost such call names the owner. <see cref="Restore"/> leaves the call.
        /// </summary>
        public void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
        {
            if (EnclosingBand() is not { Owner: null, Index: SdkByteExpression.Variable { Location: SdkStorageLocation.Local loopVariable } } band)
            {
                return;
            }

            var arguments = call.Parameters.ToList();
            for (var index = 0; index < function.Parameters.Count && index < arguments.Count; index++)
            {
                if (function.Parameters[index].IsReceiver
                    && arguments[index] is IndexExpressionSyntax { Index: IdentifierSyntax element }
                    && element.Identifier != loopVariable.Name)
                {
                    var banding = BandingLoop();
                    enclosing = [.. enclosing];
                    enclosing[banding] = enclosing[banding] with
                    {
                        Band = band with { Owner = new SdkByteExpression.Variable(new SdkStorageLocation.Local(element.Identifier)) },
                    };
                    return;
                }
            }
        }
    }
}
