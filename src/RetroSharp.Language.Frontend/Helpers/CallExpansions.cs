namespace RetroSharp.Language.Frontend;

/// <summary>
/// One expansion per site in a program. Before lowering, a constant return is shared by every
/// call with the same specialization. After lowering, a site is the actual call, including its spans.
/// </summary>
internal sealed class CallExpansions<TSite, TResult>(IEqualityComparer<TSite>? comparer = null) where TSite : notnull
{
    private readonly Dictionary<TSite, TResult> expanded = new(comparer);
    private int recursion;

    public TResult At(TSite site, Func<TResult> expand)
    {
        if (expanded.TryGetValue(site, out var known)) return known;

        var before = recursion;
        var result = expand();
        if (before == recursion) expanded.Add(site, result);
        return result;
    }

    // Only the fold can meet recursion, before the language rejects it. Every expansion on
    // the stack then depends on where the cycle was cut. Independent siblings still share.
    public void DiscardActive() => recursion++;
}
