namespace RetroSharp.MasterSystem.Lowering;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The VDP's sprite palette and sprite pattern table.</summary>
public static class MasterSystemObjectPatternWindow
{
    /// <summary>The first CRAM entry of the sprite palette.</summary>
    public const int CramBase = 16;

    /// <summary>The tiles of the sprite pattern table, from <c>$2000</c> to the name table at <c>$3800</c>.</summary>
    public const int Tiles = (MasterSystemVram.NameTable - MasterSystemVram.SpritePatterns) / MasterSystemVram.TileBytes;
}

/// <summary>Inputs handed to <see cref="MasterSystemMachineExtension.CreateObjectPatterns"/> while the Master System builds a program's video.</summary>
public sealed class MasterSystemObjectPatternSetup
{
    internal MasterSystemObjectPatternSetup(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string? baseDirectory,
        MasterSystemProfile profile)
    {
        MainBlock = mainBlock;
        Functions = functions;
        SharedBodies = sharedBodies;
        TargetIntrinsics = targetIntrinsics;
        ResourceDeclarations = resourceDeclarations;
        BaseDirectory = baseDirectory;
        Profile = profile;
    }

    public BlockSyntax MainBlock { get; }

    public ProgramFunctions Functions { get; }

    public SharedBodyPlan SharedBodies { get; }

    public TargetIntrinsicCatalog TargetIntrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    /// <summary>The directory the program's files resolve from.</summary>
    public string? BaseDirectory { get; }

    /// <summary>The machine the program is built for: the Master System or the Game Gear.</summary>
    public MasterSystemProfile Profile { get; }
}

/// <summary>The sprite pattern bytes a library leaves the VDP to load (ADR 0019).</summary>
public interface IMasterSystemObjectPatterns
{
    /// <summary>The patterns the boot loads from tile 0 of the sprite pattern table.</summary>
    byte[] BootPatterns { get; }

    /// <summary>What the library warns of the program's sprites.</summary>
    IReadOnlyList<Diagnostic> Warnings { get; }
}

internal sealed class MasterSystemNoObjectPatterns : IMasterSystemObjectPatterns
{
    public byte[] BootPatterns => [];
    public IReadOnlyList<Diagnostic> Warnings => [];
}
