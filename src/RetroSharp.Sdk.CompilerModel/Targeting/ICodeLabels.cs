namespace RetroSharp.Sdk.CompilerModel;

/// <summary>The labels of a CPU's code builder, for a rule written once over the operations of each CPU.</summary>
public interface ICodeLabels
{
    string CreateLabel(string prefix);

    void Label(string name);
}
