namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The user functions whose bodies a compiler is emitting, innermost last, so that what it emits
/// can be attributed to a function written in source. The language frontend has refused recursion, so a
/// function is never entered while it is already being emitted. Each function entered and left is a copy of it the
/// builder emits (<paramref name="copies"/>), named as <paramref name="spell"/> spells it for the build report.
/// </summary>
public sealed class UserFunctionCallStack(IFunctionCopies copies, Func<string, string> spell)
{
    private readonly List<string> frames = [];

    public void Add(string function)
    {
        frames.Add(function);
        copies.EnterCopy(spell(function));
    }

    public bool Remove(string function)
    {
        var index = frames.FindLastIndex(frame => string.Equals(frame, function, StringComparison.Ordinal));
        if (index < 0)
        {
            return false;
        }

        frames.RemoveAt(index);
        copies.LeaveCopy(spell(function));
        return true;
    }

    /// <summary>
    /// The innermost function being emitted that the author wrote, other than <paramref name="except"/>; outside
    /// every such function, the entry point.
    /// </summary>
    public string InnermostAuthored(Func<string, bool> isAuthored, string entryPoint, string? except = null)
    {
        var index = frames.FindLastIndex(frame => isAuthored(frame) && !string.Equals(frame, except, StringComparison.Ordinal));
        return index < 0 ? entryPoint : frames[index];
    }
}
