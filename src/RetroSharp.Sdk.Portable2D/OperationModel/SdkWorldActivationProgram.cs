namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public abstract record SdkWorldActivationOperation
{
    public sealed record BeginActivate(SdkResourceHandle World) : SdkWorldActivationOperation;

    public sealed record AdvanceActivation : SdkWorldActivationOperation;

    public sealed record IsActive(SdkResourceHandle World) : SdkWorldActivationOperation;
}

public sealed class SdkWorldCatalog
{
    public SdkWorldCatalog(IEnumerable<WorldAssetDeclaration> worlds)
    {
        Worlds = worlds.ToArray();
        var duplicate = Worlds
            .GroupBy(world => world.Handle.Symbol, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InternalCompilerError($"World resource '{duplicate.Key}' is declared more than once.");
        }

        var invalid = Worlds.FirstOrDefault(world =>
            !string.Equals(world.Handle.ResourceId, Portable2DIds.WorldAssetResourceId, StringComparison.Ordinal));
        if (invalid is not null)
        {
            throw new InternalCompilerError(
                $"World catalog entry '{invalid.Handle.Name}' must use resource id 'world_load'.");
        }
    }

    public IReadOnlyList<WorldAssetDeclaration> Worlds { get; }

    public WorldAssetDeclaration? StartupWorld => Worlds.Count == 1 ? Worlds[0] : null;

    public WorldAssetDeclaration Resolve(SdkResourceHandle handle)
    {
        return Worlds.FirstOrDefault(world => world.Handle == handle)
               ?? throw new InternalCompilerError($"Unknown SceneAsset resource '{handle.Name}'.");
    }

    public int OrdinalOf(SdkResourceHandle handle)
    {
        _ = Resolve(handle);
        return Worlds
            .Select((world, index) => (world, index))
            .Single(item => item.world.Handle == handle)
            .index + 1;
    }
}

public sealed class SdkWorldActivationProgram
{
    public SdkWorldActivationProgram(
        SdkWorldCatalog catalog,
        IEnumerable<SdkWorldActivationOperation> operations,
        bool holdsDisplay = false)
    {
        Catalog = catalog;
        Operations = operations.ToArray();
        HoldsDisplay = holdsDisplay;
        foreach (var worldOperation in Operations
                     .Select(operation => operation switch
                     {
                         SdkWorldActivationOperation.BeginActivate begin => begin.World,
                         SdkWorldActivationOperation.IsActive isActive => isActive.World,
                         _ => null,
                     })
                     .Where(handle => handle is not null))
        {
            _ = catalog.Resolve(worldOperation!);
        }
    }

    public SdkWorldCatalog Catalog { get; }

    public IReadOnlyList<SdkWorldActivationOperation> Operations { get; }

    /// <summary>
    /// Whether the program shows a world after its commit (the follow camera's settle, #1507): each commit then
    /// leaves the display off, and the program turns it on again once the camera is where the game starts.
    /// </summary>
    public bool HoldsDisplay { get; }

    public bool RequiresTargetAdapter => Catalog.Worlds.Count > 1 || Operations.Count != 0;

    /// <summary>
    /// Whether each commit also leaves the display off until the next frame wait has written the palette (#4954,
    /// #4955): a program that activates scenes and writes the palette at its frame waits, so the screen shows the
    /// colors the program, such as the screen effect's source, wrote after the commit.
    /// </summary>
    public bool HoldsDisplayForPalettes(bool writesPaletteAtFrameWaits) => RequiresTargetAdapter && writesPaletteAtFrameWaits;

    /// <summary>
    /// Whether the boot leaves the display off for the program to show its one scene (#2370): a follow camera
    /// without activation settles on its target unseen, and its first picture already has the camera there.
    /// </summary>
    public bool HoldsBootDisplay => HoldsDisplay && !RequiresTargetAdapter;
}
