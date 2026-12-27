namespace RetroSharp.Sdk.Portable2D.Tiled;

using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public static class SdkAnimationTimers
{
    // A scene may be loaded without ever stepping its timers. Only a reachable Tick keeps the
    // duration counters among Main's statics, regardless of other hardware waits in the program.
    public static bool HasTimers(SdkProgramIndex program) =>
        Field(program.Declarations, "remaining") is { } counters &&
        program.Main!.Block.Statements.OfType<DeclarationSyntax>().Any(local => local.Name == counters);

    public static string? Field(IReadOnlyList<DeclarationSymbol> declarations, string name)
    {
        var owner = declarations.SingleOrDefault(symbol =>
            symbol is { Kind: DeclarationKind.Type, Namespace: "RetroSharp.Portable2D", Name: "__rs_animation" });
        return owner is null ? null : declarations.Single(symbol =>
            symbol.Kind == DeclarationKind.StaticField && symbol.Owner == owner.Lowered && symbol.Name == name).Lowered;
    }
}
