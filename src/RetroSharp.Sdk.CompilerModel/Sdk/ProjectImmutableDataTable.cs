namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One project-owned immutable byte table prepared by the host before either target is selected.
/// </summary>
public sealed record ProjectImmutableDataTable
{
    private readonly byte[] data;

    public ProjectImmutableDataTable(string FunctionName, string DeclaredPath, byte[] Data)
    {
        this.FunctionName = FunctionName;
        this.DeclaredPath = DeclaredPath;
        data = Data.ToArray();
    }

    public string FunctionName { get; }

    public string DeclaredPath { get; }

    public byte[] Data => data.ToArray();
}
