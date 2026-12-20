namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>The music and sound-effect assets the program declares, compiled for the Game Boy APU, in load order.</summary>
internal sealed class Portable2DGameBoyAudioAssets
{
    private readonly List<(string Symbol, GameBoyCompiledMusicAsset Asset)> music = [];
    private readonly List<(string Symbol, GameBoyCompiledSoundEffectAsset Asset)> soundEffects = [];
    private readonly List<Diagnostic> warnings = [];

    internal IReadOnlyList<(string Symbol, GameBoyCompiledMusicAsset Asset)> Music => music;

    internal IReadOnlyList<(string Symbol, GameBoyCompiledSoundEffectAsset Asset)> SoundEffects => soundEffects;

    /// <summary>What audio conversion lost or changed, one line per asset and loss.</summary>
    internal IReadOnlyList<Diagnostic> Warnings => warnings;

    private static IReadOnlyList<string> Platforms => PlatformAssetPathResolver.AudioPlatforms("gb");

    internal GameBoyCompiledSoundEffectAsset SoundEffect(string symbol) =>
        soundEffects.FirstOrDefault(entry => entry.Symbol == symbol).Asset
        ?? throw new InternalCompilerError($"Game Boy SFX asset '{symbol}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");

    internal void AddMusic(SdkPluginMusicAssetResourceDeclaration declaration, Func<string, string> pathOf)
    {
        var interpretation = declaration.Interpretation;
        if (music.Any(entry => entry.Symbol == interpretation.HandleSymbol))
        {
            throw new InternalCompilerError($"Music asset '{interpretation.DisplayName}' is already declared.");
        }

        var path = pathOf(declaration.ResolvedPath);
        GameBoyCompiledMusicAsset Load(IReadOnlyList<string> candidates) => VgmImporter.Load(
            candidates,
            VgmChip.GameBoyDmg,
            interpretation.DisplayName,
            warnings,
            (file, stream) => GameBoyMusicAssetCompiler.CompileLog(interpretation.DisplayName, file, stream),
            (file, stream) => GameBoyMusicAssetCompiler.TryCompileLog(interpretation.DisplayName, file, stream));
        var asset = interpretation.SourceForm == SdkPluginMusicSourceForm.PortableEnvelope
            ? MusicEnvelope.Read(path, Platforms, "Game Boy", Load)
            : Load(Portable2DAudioLogs.MusicLogs(declaration, path, GameBoyTarget.Intrinsics.TargetName, Platforms));
        music.Add((interpretation.HandleSymbol, asset));
    }

    internal void AddSoundEffect(SoundEffectAssetDeclaration declaration, Func<string, string> pathOf)
    {
        var (symbol, name) = (declaration.Handle.Symbol, declaration.Handle.Name);
        if (soundEffects.Any(entry => entry.Symbol == symbol))
        {
            throw new InternalCompilerError($"SFX asset '{name}' is already declared.");
        }

        var path = pathOf(declaration.DeclaredPath);
        GameBoySoundEffectAssetCompiler.RequireVgm(path);
        var asset = VgmImporter.Load(
            Portable2DAudioLogs.SoundEffectLogs(declaration, path, GameBoyTarget.Intrinsics.TargetName, Platforms),
            VgmChip.GameBoyDmg,
            name,
            warnings,
            (file, stream) => GameBoySoundEffectAssetCompiler.CompileLog(name, file, stream),
            (file, stream) => GameBoySoundEffectAssetCompiler.TryCompileLog(name, file, stream));
        soundEffects.Add((symbol, asset));
    }
}
