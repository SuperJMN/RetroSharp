namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// A banked ROM table an analyzer names (<see cref="SdkPluginProgramAnalysis.DeclareImportedRomTable"/>) and the machine
/// extension of its library fills at lowering, from what the target's import made of a resource declaration: numbers
/// only the import knows, such as the tiles it placed. Source reads it with <c>bank_read</c> by its
/// <paramref name="Name"/>, as a C <c>extern</c> table the linker defines.
/// </summary>
/// <param name="Name">The table's name, which <c>bank_read</c> names.</param>
/// <param name="Library">The id of the plugin whose analyzer declares it, the id of the machine extension that fills it.</param>
/// <param name="Resource">The declaration's symbol, as the target's resources carry it (<c>SdkResourceHandle.Symbol</c>).</param>
/// <param name="ResourceName">The declaration's name, as its author wrote it.</param>
/// <param name="Declaration">Where the declaration is written.</param>
/// <param name="Owner">The analyzer that declares it, as an error names it.</param>
public sealed record ImportedRomTable(string Name, string Library, string Resource, string ResourceName, SourceSpan Declaration, string Owner)
{
    /// <summary>The table with its bytes, which break the extension's contract when they break <see cref="CompilerGeneratedRomTable.ProblemOf"/>.</summary>
    public CompilerGeneratedRomTable Fill(byte[] data) => CompilerGeneratedRomTable.DeclaredBanked(Name, data, Owner);

    /// <summary>
    /// The error at the <paramref name="argument"/> naming this table that no extension filled, with a
    /// note at the declaration it is declared from.
    /// </summary>
    public CompilerDiagnosticException Unfilled(SdkOperand argument) => Diagnostics.Error(
            argument.Span,
            DiagnosticCodes.ExternIntrinsicCall,
            $"{argument.Description} names ROM data table '{Name}', which {Owner} declares from '{ResourceName}'. " +
            $"No machine extension fills this table on {argument.Invocation.Target.TargetName}. Use a library that supplies its data.")
        .WithNotes([new DiagnosticNote(Declaration, $"'{ResourceName}' declared here")]);

    /// <summary>
    /// The build's tables with the imported ones' names checked as <see cref="CompilerGeneratedRomTable.Merge"/> checks
    /// theirs: a name two declare is an error naming both.
    /// </summary>
    public static void RequireFreeNames(IReadOnlyList<ImportedRomTable> imported, IEnumerable<CompilerGeneratedRomTable> tables) =>
        _ = CompilerGeneratedRomTable.Merge(tables.Concat(imported.Select(table => new CompilerGeneratedRomTable(table.Name, []) { Owner = table.Owner, IsBanked = true })));
}
