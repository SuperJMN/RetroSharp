namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// How <see cref="Portable2DAnalysis"/> walks a program. <paramref name="TargetIntrinsics"/> resolves the
/// extern functions the program calls; without it only the raw map stream operations are collected.
/// <paramref name="ResourceDeclarations"/> recognises the resource declaration calls, which produce no
/// operation.
/// </summary>
public sealed record Sdk2DCollectionOptions(
    TargetIntrinsicCatalog? TargetIntrinsics,
    SdkResourceDeclarationRegistry ResourceDeclarations)
{
    /// <summary>
    /// Stops each block at a statement that leaves it (break, continue, return, or an if whose arms both leave),
    /// and skips the body of a <c>while (false)</c>, as the targets that emit only reachable code do.
    /// </summary>
    public bool SkipUnreachableStatements { get; init; }

    internal bool BeforeFolding { get; init; }

    // Only the emission walk knows both the setup and the arms an expanded or shared body keeps.
    internal bool WithoutScene { get; init; }

    // Runtime writes the frame walk reaches, with their helper arguments substituted.
    internal ICollection<FunctionCall>? RuntimeWrites { get; init; }

    /// <summary>
    /// The locals the program names apart (<see cref="LanguageFrontend.AuthoredLocals"/>), so that a message spells them
    /// as written. The first walk of a program, which resolves every intrinsic call, sets it.
    /// </summary>
    public IReadOnlyDictionary<string, string> AuthoredLocals { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The lowered program's declarations, used to recognise <c>ActorSlots</c> actor <c>Draw</c> methods and spell
    /// actor types in single-draw scanline diagnostics.
    /// </summary>
    public IReadOnlyList<DeclarationSymbol> Declarations { get; init; } = [];
}
