namespace RetroSharp.Core;

/// <summary>A range of UTF-16 code units in a source file; <c>default</c> is an unknown location.</summary>
public readonly record struct SourceSpan(SourceFile? Document, int Start, int Length)
{
    /// <summary>
    /// The location of a diagnostic about the whole program rather than a line of it, such as a capacity warning. The host
    /// places it on the declaration of the resource the diagnostic is about, otherwise on <c>Main</c>
    /// (<see cref="ProgramLocations"/>); where there is no file it stays without a place.
    /// </summary>
    public static SourceSpan Program { get; } = new(null, -1, 0);

    /// <summary>A diagnostic about a file as a whole, such as a binary resource: it has no range, only the file.</summary>
    public static SourceSpan WholeFile(SourceFile file) => new(file, -1, 0);

    public bool IsWholeFile => Document is not null && Start < 0;

    public bool IsProgram => Document is null && Start < 0;

    /// <summary>
    /// Whether the author wrote what the span covers: a file of the project, or text a stage wrote into its program,
    /// and not a library's file, whose code is complete only with the SDK plugin that declares what it calls.
    /// </summary>
    public bool IsAuthored => Document is { IsLibrary: false };

    /// <summary>Whether <paramref name="other"/> lies within this span, in its document.</summary>
    public bool Contains(SourceSpan other) =>
        other.Document == Document && other.Start >= Start && other.Start + other.Length <= Start + Length;

    /// <summary>
    /// The items in the order of the source that writes them: by their document, as <paramref name="documents"/>, the
    /// project's documents in composed order, list it, a document they do not list following them, and by the place
    /// in it.
    /// </summary>
    public static IEnumerable<T> InSourceOrder<T>(IEnumerable<T> items, Func<T, SourceSpan> span, IReadOnlyList<SourceFile> documents)
    {
        var order = documents.Select((document, index) => (document, index)).ToDictionary(entry => entry.document, entry => entry.index);
        return items
            .OrderBy(item => span(item).Document is { } document && order.TryGetValue(document, out var index) ? index : int.MaxValue)
            .ThenBy(item => span(item).Start);
    }
}
