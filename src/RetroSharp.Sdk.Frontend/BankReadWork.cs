namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The named ROM reads of <c>bank_read</c> and <c>vblank_tile_upload</c> (#3346, #4821, #4824):
/// which ROM data tables the compiled program reads through a <c>DataName</c> operand, validating that each named table is
/// declared in the build, and resolving each call's compile-time table and runtime offset expression. Each target keeps
/// only its hardware: bank placement, window mapping, and flow-bank restoration.
/// </summary>
public sealed class BankReadWork
{
    private readonly IReadOnlySet<string> byteReads;

    public static BankReadWork Empty { get; } = new([], new HashSet<string>());

    private BankReadWork(IReadOnlyList<CompilerGeneratedRomTable> referencedTables, IReadOnlySet<string> byteReads)
    {
        ReferencedTables = referencedTables;
        this.byteReads = byteReads;
    }

    /// <summary>The ROM data tables read by reachable named reads, ordered by name for deterministic layout.</summary>
    public IReadOnlyList<CompilerGeneratedRomTable> ReferencedTables { get; }

    /// <summary>The banked ROM data tables (<see cref="CompilerGeneratedRomTable.IsBanked"/>) read by reachable named reads.</summary>
    public IEnumerable<CompilerGeneratedRomTable> ReferencedBankedTables =>
        ReferencedTables.Where(table => table.IsBanked);

    /// <summary>Banked tables read by bank_read, excluding tables used only for bulk transfers.</summary>
    public IEnumerable<CompilerGeneratedRomTable> BankedByteReads =>
        ReferencedBankedTables.Where(table => byteReads.Contains(table.FunctionName));

    /// <summary>Whether the compiled program reads a named table.</summary>
    public bool IsUsed => ReferencedTables.Count > 0;

    /// <summary>Whether any referenced banked table exceeds a single switchable bank of <paramref name="bankBytes"/> bytes.</summary>
    public bool HasMultiBankTable(int bankBytes) =>
        ReferencedBankedTables.Any(table => table.Data.Length > bankBytes);

    /// <summary>
    /// Walks the program's reachable compiled code (expanding helpers with compile-time parameters at their call sites),
    /// validates every <c>DataName</c> call's table name against <paramref name="tables"/>, and returns the tables
    /// referenced. A read of one of the build's <paramref name="imported"/> tables that <paramref name="tables"/> does not
    /// hold, which no machine extension filled, is <see cref="ImportedRomTable.Unfilled"/>.
    /// </summary>
    public static BankReadWork Find(
        ProgramFunctions functions,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable> tables,
        IReadOnlyList<ImportedRomTable> imported)
    {
        var walk = new CompiledCodeWalker(pruneConstantArms: true);
        walk.VisitReached(functions.Values, expandCompileTimeHelpers: functions);
        var referenced = new SortedDictionary<string, CompilerGeneratedRomTable>(StringComparer.Ordinal);
        var byteReads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in walk.Calls)
        {
            if (!functions.TryGetValue(call.Name, out var function)
                || !function.IsExtern
                || !TargetIntrinsicResolver.TryResolve(function, intrinsics, out var intrinsic, out _)
                || !intrinsic.CompileTimeOperands.Any(operand => operand.Role == TargetIntrinsicOperandRole.DataName))
            {
                continue;
            }

            var (table, _) = ResolveCall(function, call, intrinsics, resourceDeclarations, tables, imported);
            referenced.TryAdd(table.FunctionName, table);
            if (intrinsic.Operation == TargetIntrinsicOperation.ReadBankByte) byteReads.Add(table.FunctionName);
        }

        return referenced.Count == 0 ? Empty : new BankReadWork([.. referenced.Values], byteReads);
    }

    /// <summary>
    /// Resolves a <c>DataName</c> call to its declared <see cref="CompilerGeneratedRomTable"/> and
    /// runtime offset expression.
    /// </summary>
    public static (CompilerGeneratedRomTable Table, ExpressionSyntax Offset) ResolveCall(
        FunctionSyntax function,
        FunctionCall call,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable> tables,
        IReadOnlyList<ImportedRomTable>? imported = null)
    {
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, intrinsics, resourceDeclarations);
        var operand = resolved.CompileTimeOperands.Single(item => item.Role == TargetIntrinsicOperandRole.DataName);
        var name = operand.Identifier!;
        if (!tables.TryGetValue(name, out var table))
        {
            var argument = resolved.Argument(operand.Slot);
            throw imported?.FirstOrDefault(table => table.Name == name)?.Unfilled(argument) ?? Diagnostics.Error(
                argument.Span,
                DiagnosticCodes.ExternIntrinsicCall,
                $"{argument.Description} names ROM data table '{name}', which is not declared in this build. Use the name of a declared table.");
        }

        return (table, resolved.RuntimeOperands[0].Expression);
    }
}
