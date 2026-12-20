namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// Which copy of a call a program holds: a helper expanded where two calls of it stand holds each call of its body
/// twice, at one place in the source, and a body the program shares holds its calls once however many calls reach it.
/// The site of a call names its copy: the places in the source, file included, of the statement calls expanded around
/// it, outermost first, from the main block or from the body the program shares that holds it, then its own. Whoever
/// follows those expansions gives the same call the same site: the walk over the program, which plans from it, and a
/// target, as it emits each copy (<see cref="Sdk2DCallReader"/>).
/// <para>
/// Sprite draws that share an enclosing site and span (such as lowered asset conditionals or union dispatch to an
/// inherited interface method) also carry a sibling ordinal counted across sprite draws alone
/// (<see cref="Sdk2DCallSites.ForDraw"/>). Other operations use
/// the pure expansion path (<see cref="Sdk2DCallSites.Of"/>), where calls in a helper expanded inside an expression,
/// calls in two bodies the program shares of one function, and spanless calls share a site.
/// </para>
/// </summary>
public sealed class Sdk2DCallSite : IEquatable<Sdk2DCallSite>
{
    private readonly (SourceSpan Span, int SiblingOrdinal)[] places;

    private Sdk2DCallSite((SourceSpan Span, int SiblingOrdinal)[] places) => this.places = places;

    /// <summary>The site of an operation no call produced, and what encloses a call nothing is expanded around.</summary>
    public static Sdk2DCallSite None { get; } = new([]);

    /// <summary>The site of the call written at <paramref name="place"/>, where this site's call is expanded.</summary>
    internal Sdk2DCallSite Inside(SourceSpan place, int siblingOrdinal = 0) => new([.. places, (place, siblingOrdinal)]);

    public bool Equals(Sdk2DCallSite? other) => other is not null && places.AsSpan().SequenceEqual(other.places);

    public override bool Equals(object? obj) => Equals(obj as Sdk2DCallSite);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var place in places)
        {
            hash.Add(place);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// A <c>for</c> (or normalized range-<c>for</c>) loop in the program: the enclosing <see cref="Sdk2DCallSite"/>, the
/// loop's own source span (falling back to its body span when the loop node carries none), and its ordinal among loops
/// sharing the same call site and span. <c>while</c> and <c>do-while</c> loops have no loop site because only
/// <c>for</c> loops carry band/loop-facts entries.
/// </summary>
public readonly record struct Sdk2DLoopSite(Sdk2DCallSite CallSite, SourceSpan LoopSpan, int SiblingOrdinal);

/// <summary>The expansions around the statement being read, by whoever follows them (<see cref="Sdk2DCallSite"/>).</summary>
internal sealed class Sdk2DCallSites
{
    private readonly Stack<Sdk2DCallSite> enclosing = new([Sdk2DCallSite.None]);
    private readonly Dictionary<(Sdk2DCallSite CallSite, SourceSpan Span), int> seenDraws = [];
    private readonly Dictionary<(Sdk2DCallSite CallSite, SourceSpan LoopSpan), int> seenLoops = [];

    /// <summary>The site of <paramref name="call"/>, a call of the statement being read.</summary>
    public Sdk2DCallSite Of(FunctionCall call) => enclosing.Peek().Inside(call.Span);

    /// <summary>
    /// The site of a sprite draw written at <paramref name="span"/> in the current expansion, disambiguated by its
    /// ordinal among sprite draws sharing the same enclosing site and span.
    /// </summary>
    public Sdk2DCallSite ForDraw(SourceSpan span)
    {
        var callSite = enclosing.Peek();
        var key = (callSite, span);
        var ordinal = seenDraws.GetValueOrDefault(key);
        seenDraws[key] = ordinal + 1;
        return callSite.Inside(span, ordinal);
    }

    /// <summary>The site of <paramref name="loop"/> in the current expansion.</summary>
    public Sdk2DLoopSite Loop(ForSyntax loop)
    {
        var callSite = enclosing.Peek();
        var span = loop.Span.Document is not null ? loop.Span : loop.Body.Span;
        var key = (callSite, span);
        var ordinal = seenLoops.GetValueOrDefault(key);
        seenLoops[key] = ordinal + 1;
        return new Sdk2DLoopSite(callSite, span, ordinal);
    }

    /// <summary>A statement call expanded where it stands, until <see cref="Leave"/>.</summary>
    public void EnterExpandedCall(FunctionCall call) => enclosing.Push(Of(call));

    /// <summary>A body the program shares, which a target emits once, apart from the calls around its own, until <see cref="LeaveSharedBody"/>.</summary>
    public void EnterSharedBody() => enclosing.Push(Sdk2DCallSite.None);

    public void LeaveSharedBody() => enclosing.Pop();

    public void Leave() => enclosing.Pop();
}
