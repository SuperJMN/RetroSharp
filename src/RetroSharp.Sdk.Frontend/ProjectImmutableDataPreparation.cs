namespace RetroSharp.Sdk;

using RetroSharp.Sdk.CompilerModel;

/// <summary>Prepares project-owned immutable byte tables for the existing target ROM-table path.</summary>
public static class ProjectImmutableDataPreparation
{
    /// <summary>The project's tables, each owned by the data file that declares it, which its reader checked.</summary>
    public static IReadOnlyList<CompilerGeneratedRomTable> Prepare(IReadOnlyList<ProjectImmutableDataTable>? tables) =>
        (tables ?? []).Select(table => new CompilerGeneratedRomTable(table.FunctionName, table.Data) { Owner = $"project immutable data '{table.DeclaredPath}'", OfProject = true }).ToList();
}
