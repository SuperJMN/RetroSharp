namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One copy of <paramref name="Function"/> a builder emitted (<see cref="CodeOwnerTracker.EnterCopy"/>): at a call,
/// or the one body of a function the program shares. <paramref name="Parent"/> is the copy it was emitted in,
/// <see cref="FunctionCopies.None"/> outside every copy, and <paramref name="Segment"/> the segment it begins.
/// </summary>
public sealed record FunctionCopy(string Function, int Parent, int Segment);

/// <summary>
/// What a builder emitted as copies of functions, segment by segment (<see cref="CodeOwnerTracker.Copies"/>), so a
/// target prices each function by the bytes it placed for each segment (<see cref="Costs"/>).
/// </summary>
public sealed class FunctionCopies(IReadOnlyList<FunctionCopy> copies, IReadOnlyList<int> copyBySegment, IReadOnlyList<string> ownerBySegment)
{
    /// <summary>The copy of bytes no copy of a function holds.</summary>
    public const int None = -1;

    /// <summary>
    /// What each function costs in the placed program: <paramref name="placed"/> gives the bytes placed for a
    /// segment, as often as the target places a run of it, and <see cref="None"/> for bytes no segment emitted (such
    /// as the veneers a linker adds), which no function owns. Bytes outside every copy belong to <c>Main</c> when it
    /// owns them, and to the runtime otherwise.
    /// </summary>
    public BuildReportFunctionCosts Costs(IEnumerable<(int Segment, int Bytes)> placed)
    {
        var own = new int[copies.Count];
        var mainBytes = 0;
        var runtimeBytes = 0;
        foreach (var (segment, bytes) in placed)
        {
            if (segment != None && copyBySegment[segment] is var copy and not None)
            {
                own[copy] += bytes;
            }
            else if (segment != None && ownerBySegment[segment] == BuildReportOwners.Main)
            {
                mainBytes += bytes;
            }
            else
            {
                runtimeBytes += bytes;
            }
        }

        // A copy is entered after the copy it is nested in, so its bytes are complete before they join its parent's.
        var bytesWithNested = own.ToArray();
        var mainWithNested = mainBytes;
        for (var copy = copies.Count - 1; copy >= 0; copy--)
        {
            if (copies[copy].Parent is var parent and not None)
            {
                bytesWithNested[parent] += bytesWithNested[copy];
            }
            else if (ownerBySegment[copies[copy].Segment] == BuildReportOwners.Main)
            {
                mainWithNested += bytesWithNested[copy];
            }
        }

        var functions = copies
            .Select((copy, index) => (copy.Function, Own: own[index], WithNested: bytesWithNested[index]))
            .GroupBy(copy => copy.Function, StringComparer.Ordinal)
            .Select(group => new BuildReportFunctionCost(group.Key, group.Count(), group.Sum(copy => copy.WithNested), group.Sum(copy => copy.Own)))
            .Append(new BuildReportFunctionCost(BuildReportOwners.Main, 1, mainWithNested, mainBytes))
            .OrderByDescending(function => function.Bytes)
            .ThenBy(function => function.Function, StringComparer.Ordinal)
            .ToArray();
        return new BuildReportFunctionCosts(runtimeBytes, functions);
    }

    /// <summary>
    /// Where <c>Main</c> and each copy of a function begin in the placed program, for a debugger to stop there: the first
    /// byte placed of the segments emitted in it, the copies nested in it included, or for <c>Main</c> of its first run of
    /// segments. <paramref name="placed"/> gives where the first byte of each run of a segment was placed, in the order the
    /// segment emitted them; a segment that placed nothing is left out. A copy is named <c>Function()</c>, the next copies
    /// of one function, in the order they were emitted, <c>Function()~2</c>, <c>Function()~3</c>..., and one that placed no
    /// byte has no entry. The parentheses keep the names apart from the variables', which may be spelled as a function is.
    /// </summary>
    public IReadOnlyList<BuildReportSymbol> Entries(IEnumerable<(int Segment, int? Bank, ushort Address)> placed)
    {
        var firstBytes = new Dictionary<int, BuildReportSymbol>();
        foreach (var (segment, bank, address) in placed)
        {
            firstBytes.TryAdd(segment, new BuildReportSymbol("", bank, address));
        }

        BuildReportSymbol? FirstByte(int start, Func<int, bool> inside)
        {
            for (var segment = start; segment < copyBySegment.Count && inside(segment); segment++)
            {
                if (firstBytes.TryGetValue(segment, out var at))
                {
                    return at;
                }
            }

            return null;
        }

        bool Within(int segment, int copy)
        {
            for (var current = copyBySegment[segment]; current != None; current = copies[current].Parent)
            {
                if (current == copy)
                {
                    return true;
                }
            }

            return false;
        }

        var entries = new List<BuildReportSymbol>();
        var main = Enumerable.Range(0, ownerBySegment.Count).FirstOrDefault(segment => ownerBySegment[segment] == BuildReportOwners.Main, -1);
        if (main >= 0 && FirstByte(main, segment => ownerBySegment[segment] == BuildReportOwners.Main) is { } mainEntry)
        {
            entries.Add(mainEntry with { Name = $"{BuildReportOwners.Main}()" });
        }

        var placedCopies = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var copy = 0; copy < copies.Count; copy++)
        {
            if (FirstByte(copies[copy].Segment, segment => Within(segment, copy)) is { } entry)
            {
                var function = copies[copy].Function;
                var number = placedCopies[function] = placedCopies.GetValueOrDefault(function) + 1;
                entries.Add(entry with { Name = number == 1 ? $"{function}()" : $"{function}()~{number}" });
            }
        }

        return entries;
    }

    /// <summary>
    /// The function a cut between <paramref name="segmentBefore"/> and <paramref name="segmentAfter"/> falls in: the
    /// innermost function copy holding both segments, or the owner of <paramref name="segmentBefore"/> when no copy
    /// holds both.
    /// </summary>
    public string FunctionAtCut(int segmentBefore, int segmentAfter)
    {
        var copyBefore = copyBySegment[segmentBefore];
        var copyAfter = copyBySegment[segmentAfter];
        if (copyBefore != None && copyAfter != None)
        {
            for (var current = copyBefore; current != None; current = copies[current].Parent)
            {
                if (WithinCopy(copyAfter, current))
                {
                    return copies[current].Function;
                }
            }
        }

        return ownerBySegment[segmentBefore];
    }

    private bool WithinCopy(int copy, int ancestor)
    {
        for (var current = copy; current != None; current = copies[current].Parent)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// The build report's <c>functions</c>: what each function the program emits costs (<see cref="FunctionCopies.Costs"/>),
/// and <paramref name="RuntimeBytes"/>, the code no function owns, such as the targets' runtime routines.
/// </summary>
public sealed record BuildReportFunctionCosts(int RuntimeBytes, IReadOnlyList<BuildReportFunctionCost> Functions);

/// <summary>
/// A function the program emits, spelled as the build report spells functions (a function the compiler makes under the name it gives it), <c>Main</c> included: its <paramref name="Copies"/>, a copy at
/// each call it is expanded at or its one shared body, their <paramref name="Bytes"/> with the copies of the functions
/// nested in them, and <paramref name="OwnBytes"/> without those, so the functions' own bytes do not overlap.
/// </summary>
public sealed record BuildReportFunctionCost(string Function, int Copies, int Bytes, int OwnBytes);

/// <summary>What emits the bytes of the copies of functions a <see cref="UserFunctionCallStack"/> enters: a builder.</summary>
public interface IFunctionCopies
{
    void EnterCopy(string function);

    void LeaveCopy(string function);
}
