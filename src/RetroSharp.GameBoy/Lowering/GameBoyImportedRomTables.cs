namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The ROM tables a library's analyzer named for its Game Boy extension to fill (<see cref="ImportedRomTable"/>), handed
/// to <see cref="GameBoyMachineExtension.FillImportedRomTables"/> once the Game Boy has imported the program's
/// resources, in each run of its setup, and before it resolves <c>bank_read</c> and lays out the ROM.
/// </summary>
public sealed class GameBoyImportedRomTables
{
    private readonly GameBoyBackgroundImage image;
    private readonly List<CompilerGeneratedRomTable> filled;

    private GameBoyImportedRomTables(
        IReadOnlyList<ImportedRomTable> tables,
        GameBoyBackgroundImage image,
        List<CompilerGeneratedRomTable> filled)
    {
        Tables = tables;
        this.image = image;
        this.filled = filled;
    }

    /// <summary>The tables the extension's library named, in the order its analyzers named them.</summary>
    public IReadOnlyList<ImportedRomTable> Tables { get; }

    /// <summary>
    /// The tile numbers the import gave each animated tile of the map <paramref name="resource"/> declares
    /// (<see cref="ImportedRomTable.Resource"/>), as the program uploads them: each animation's tiles and each frame's
    /// source tiles. Empty for a map with none; null when the program imports no map of that declaration.
    /// </summary>
    public IReadOnlyList<GameBoyAnimationTileIds>? AnimationTilesOf(string resource) => image.AnimationTilesOf(resource);

    /// <summary>
    /// Writes <paramref name="table"/>'s bytes, 1..65,536 of them; a table is filled once, and only one of
    /// <see cref="Tables"/>: the build stops on a breach as the extension's broken contract.
    /// </summary>
    public void Fill(ImportedRomTable table, byte[] data)
    {
        if (!Tables.Contains(table))
        {
            throw new SdkPluginContractException($"It fills the ROM table '{table.Name}', which its library did not name.");
        }

        if (filled.Any(other => other.FunctionName == table.Name))
        {
            throw new SdkPluginContractException($"It fills the ROM table '{table.Name}' twice.");
        }

        filled.Add(table.Fill(data));
    }

    /// <summary>The tables each extension fills of those its library named.</summary>
    internal static IReadOnlyList<CompilerGeneratedRomTable> FillAll(
        MachineExtensionSet<GameBoyMachineExtension> extensions,
        IReadOnlyList<ImportedRomTable> tables,
        GameBoyBackgroundImage image)
    {
        var filled = new List<CompilerGeneratedRomTable>();
        foreach (var extension in extensions.Extensions)
        {
            if (tables.Where(table => table.Library == extension.Id).ToArray() is { Length: > 0 } own)
            {
                SdkPluginHooks.Contract(
                    $"The Game Boy machine extension '{extension.Id}'",
                    () => extension.FillImportedRomTables(new GameBoyImportedRomTables(own, image, filled)));
            }
        }

        return filled;
    }
}
