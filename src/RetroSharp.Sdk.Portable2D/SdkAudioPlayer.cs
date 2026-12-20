namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A target's audio player, which emits the code of each portable audio call.</summary>
public interface ISdkAudioPlayer
{
    void EmitInit();

    void EmitUpdate();

    void EmitMusicStop();

    void EmitMusicPlay(string themeId);

    void EmitSfxPlay(string soundId);

    void EmitSfxStop();
}

/// <summary>The one lowering of the portable audio calls: each call emitted by the program's player.</summary>
public static class SdkAudioPlayer
{
    /// <summary>
    /// Emits <paramref name="call"/>, a call of the extern <paramref name="function"/>, with the program's player when
    /// it is an audio call; false when it is none.
    /// </summary>
    public static bool TryEmit(
        FunctionSyntax function,
        FunctionCall call,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        ISdkAudioPlayer? player)
    {
        if (SdkAudioOperationCollector.Read(function, targetIntrinsics) is not { } operation)
        {
            return false;
        }

        if (player is null)
        {
            throw new InternalCompilerError("A Portable2D audio call reached its lowering in a program its setup found playing no audio.");
        }

        // The asset a play names: the plugin's validators have checked the call's operand shape before it lowers.
        string Asset() =>
            TargetIntrinsicResolver.ResolveCall(function, call, targetIntrinsics, resourceDeclarations: resourceDeclarations)
                .CompileTimeOperands.Single(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef).Identifier
            ?? throw new InternalCompilerError($"Portable2D's {operation} call reached its emitter without its compile-time asset.");

        switch (operation)
        {
            case SdkAudioCall.Init:
                player.EmitInit();
                return true;
            case SdkAudioCall.Update:
                player.EmitUpdate();
                return true;
            case SdkAudioCall.MusicStop:
                player.EmitMusicStop();
                return true;
            case SdkAudioCall.MusicPlay:
                player.EmitMusicPlay(Asset());
                return true;
            case SdkAudioCall.SfxPlay:
                player.EmitSfxPlay(Asset());
                return true;
            case SdkAudioCall.SfxStop:
                player.EmitSfxStop();
                return true;
            default:
                throw new InternalCompilerError($"Portable2D's audio has no lowering for {operation}.");
        }
    }
}
