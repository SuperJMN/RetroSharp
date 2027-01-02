namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Bind the list routines to the same fixed bytes that map readers and streaming use.</summary>
public sealed class ChangeList(ushort count, ushort entries, ushort column, ushort row, ushort tile, ushort position, ushort missing, ushort scratch)
{
    private readonly RuntimeRamRange work = new("change list", scratch, 7);

    private static readonly ProgramSyntax Program = RuntimeSource.Lower(RuntimeSource.Parse("ChangeList.rcs"));
    public static readonly int Capacity = (int)LanguageFrontend.ConstantValue(Program.Constants.Single(c => c.Name == nameof(Capacity)).Value)!;
    private static readonly Dictionary<string, BlockSyntax> Bodies = Program.Functions.ToDictionary(f => f.Name, f => f.Block);

    public RuntimeRoutine FirstRow => new(Bodies[nameof(FirstRow)], bytes, work);
    public RuntimeRoutine Lookup => new(Bodies[nameof(Lookup)], bytes, work);
    public RuntimeRoutine Update => new(Bodies[nameof(Update)], bytes, work);

    private readonly IReadOnlyDictionary<string, ushort> bytes = new Dictionary<string, ushort>(
        Enumerable.Range(0, Capacity * WorldTileChanges.EntryBytes).Select(i =>
            KeyValuePair.Create(LocalDeclarations.IndexedElementName("list.entries", i), checked((ushort)(entries + i)))))
    {
        ["list.count"] = count,
        ["list.column"] = column,
        ["list.row"] = row,
        ["list.tile"] = tile,
        ["list.position"] = position,
        ["list.missing"] = missing,
    };
}
