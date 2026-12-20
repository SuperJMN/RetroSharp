namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;

/// <summary>
/// Who owns the bytes a builder emits, from what the builder itself records, as debug info does it:
/// an owner begins where a routine is entered, never where a name of some shape is placed. A routine is
/// entered where the compiler names it explicitly (<see cref="Begin"/>: Main, a user function by its
/// compiled name), or at a label control enters from outside (<see cref="Entered"/>): the target of a
/// call, of a jump the compiler generates into a helper, or a published entry point. Loading the address
/// of data is not an entry. A label that is only the target of a branch or an ordinary jump opens
/// nothing, and neither does one inside an explicit owner. The owner of a label the builder
/// made up is the prefix it was made from (<see cref="Generated"/>), so two routines made from one
/// prefix share a name; otherwise it is the label's own name.
/// </summary>
/// <remarks>
/// The bytes emitted are tagged with <see cref="Segment"/>, which changes at every owner and label; the
/// owner of each segment is only known once the program is complete and every call has been seen, so
/// <see cref="Owners"/> is read then. A segment also says which copy of a function it is emitted in
/// (<see cref="EnterCopy"/>), whatever its owner, so the bytes each function costs are counted where they are
/// placed (<see cref="Copies"/>).
/// </remarks>
public sealed class CodeOwnerTracker
{
    private enum StartKind
    {
        Owner,
        Label,
        Copy,
        Continue,
    }

    private readonly record struct Start(string Name, StartKind Kind, int Copy);

    private readonly List<Start> segments = [new(BuildReportOwners.Runtime, StartKind.Owner, FunctionCopies.None)];
    private readonly Dictionary<string, string> prefixes = new(StringComparer.Ordinal);
    private readonly HashSet<string> entries = new(StringComparer.Ordinal);
    private readonly List<FunctionCopy> copies = [];
    private readonly List<int> emitting = [];

    private int CurrentCopy => emitting.Count > 0 ? emitting[^1] : FunctionCopies.None;

    /// <summary>The segment the bytes emitted now belong to.</summary>
    public int Segment => segments.Count - 1;

    /// <summary>Records that the builder made up <paramref name="label"/> from <paramref name="prefix"/>.</summary>
    public void Generated(string label, string prefix) => prefixes[label] = prefix;

    /// <summary>Records that control enters the routine at <paramref name="label"/> from outside it.</summary>
    public void Entered(string label) => entries.Add(label);

    /// <summary>
    /// Names the owner explicitly until the next explicit owner; <see cref="BuildReportOwners.Runtime"/>
    /// ends the explicit owner, and labels entered open owners again.
    /// </summary>
    public int Begin(string owner)
    {
        segments.Add(new Start(owner, StartKind.Owner, CurrentCopy));
        return Segment;
    }

    /// <summary>Notes the placement of <paramref name="label"/>, which starts a new segment.</summary>
    public int OnLabel(string label)
    {
        segments.Add(new Start(label, StartKind.Label, CurrentCopy));
        return Segment;
    }

    /// <summary>
    /// Starts a segment that keeps the owner and the copy, where the builder goes on emitting in another section of
    /// its code, so each segment's bytes lie in one section, in the order they were emitted (<see cref="FunctionCopies.Entries"/>).
    /// </summary>
    public int Continue()
    {
        segments.Add(new Start("", StartKind.Continue, CurrentCopy));
        return Segment;
    }

    /// <summary>
    /// The bytes emitted from here on are a copy of <paramref name="function"/>, nested in the copy emitted until now,
    /// until <see cref="LeaveCopy"/>; the owner stays.
    /// </summary>
    public int EnterCopy(string function)
    {
        copies.Add(new FunctionCopy(function, CurrentCopy, Segment + 1));
        emitting.Add(copies.Count - 1);
        segments.Add(new Start(function, StartKind.Copy, CurrentCopy));
        return Segment;
    }

    /// <summary>
    /// Ends the innermost copy, which is one of <paramref name="function"/>, since copies nest: the bytes emitted from
    /// here on are the copy it was nested in.
    /// </summary>
    public int LeaveCopy(string function)
    {
        if (emitting.Count == 0 || !string.Equals(copies[emitting[^1]].Function, function, StringComparison.Ordinal))
        {
            throw new InternalCompilerError($"A copy of '{function}' is left while it is not the innermost copy emitted.");
        }

        emitting.RemoveAt(emitting.Count - 1);
        segments.Add(new Start(function, StartKind.Copy, CurrentCopy));
        return Segment;
    }

    /// <summary>The owner of each segment, by segment number; call once the program is complete.</summary>
    public IReadOnlyList<string> Owners()
    {
        var owners = new string[segments.Count];
        var current = BuildReportOwners.Runtime;
        var held = false;
        for (var index = 0; index < segments.Count; index++)
        {
            var (name, kind, _) = segments[index];
            if (kind is StartKind.Owner)
            {
                current = name;
                held = name != BuildReportOwners.Runtime;
            }
            else if (kind is StartKind.Label && !held && entries.Contains(name))
            {
                current = prefixes.GetValueOrDefault(name, name);
            }

            owners[index] = current;
        }

        return owners;
    }

    /// <summary>The copies of functions the segments were emitted in, with their owners; call once the program is complete.</summary>
    public FunctionCopies Copies() => new(copies.ToArray(), segments.Select(start => start.Copy).ToArray(), Owners());
}
