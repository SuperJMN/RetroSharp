namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>The music and sound-effect assets the program declares, compiled for the NES APU.</summary>
internal sealed class Portable2DNesAudioAssets
{
    private readonly List<NesCompiledMusicAsset> musicAssetsInLoadOrder = [];
    private readonly Dictionary<string, NesCompiledMusicAsset> musicAssets = [];
    private readonly List<NesCompiledSoundEffectAsset> soundEffectAssetsInLoadOrder = [];
    private readonly Dictionary<string, NesCompiledSoundEffectAsset> soundEffectAssets = [];
    private readonly List<Diagnostic> warnings = [];

    public IReadOnlyList<NesCompiledMusicAsset> MusicAssetsInLoadOrder => musicAssetsInLoadOrder;

    public IReadOnlyDictionary<string, NesCompiledMusicAsset> MusicAssets => musicAssets;

    public IReadOnlyList<NesCompiledSoundEffectAsset> SoundEffectAssetsInLoadOrder => soundEffectAssetsInLoadOrder;

    public IReadOnlyDictionary<string, NesCompiledSoundEffectAsset> SoundEffectAssets => soundEffectAssets;

    /// <summary>What audio conversion lost or changed, one line per asset and loss.</summary>
    internal IReadOnlyList<Diagnostic> Warnings => warnings;

    /// <summary>Whether the program declares any music or sound effect.</summary>
    internal bool Any => musicAssetsInLoadOrder.Count != 0 || soundEffectAssetsInLoadOrder.Count != 0;

    /// <summary>Recompiles the music so that a sound effect may take its channels, once every asset is loaded.</summary>
    internal void PrepareMusicForSoundEffectArbitration()
    {
        byte channelMask = 0;
        foreach (var soundEffect in soundEffectAssetsInLoadOrder)
        {
            channelMask |= soundEffect.ChannelMask;
        }

        if (channelMask == 0)
        {
            return;
        }

        var replacements = new Dictionary<NesCompiledMusicAsset, NesCompiledMusicAsset>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < musicAssetsInLoadOrder.Count; index++)
        {
            var asset = musicAssetsInLoadOrder[index];
            var replacement = NesMusicAssetCompiler.WithTriggerHydration(asset, channelMask);
            replacements.Add(asset, replacement);
            musicAssetsInLoadOrder[index] = replacement;
        }

        foreach (var symbol in musicAssets.Keys.ToArray())
        {
            musicAssets[symbol] = replacements[musicAssets[symbol]];
        }
    }

    private static IReadOnlyList<string> Platforms => PlatformAssetPathResolver.AudioPlatforms("nes");

    internal void AddMusic(SdkPluginMusicAssetResourceDeclaration music, Func<string, string> pathOf)
    {
        var interpretation = music.Interpretation;
        if (musicAssets.ContainsKey(interpretation.HandleSymbol))
        {
            throw new InternalCompilerError($"Music asset '{interpretation.DisplayName}' is already declared.");
        }

        var path = pathOf(music.ResolvedPath);
        NesCompiledMusicAsset Load(IReadOnlyList<string> candidates) => VgmImporter.Load(
            candidates,
            VgmChip.Nes2A03,
            interpretation.DisplayName,
            warnings,
            (file, stream) => NesMusicAssetCompiler.CompileStream(interpretation.DisplayName, file, stream),
            (file, stream) => NesMusicAssetCompiler.TryCompileStream(interpretation.DisplayName, file, stream));
        var asset = interpretation.SourceForm == SdkPluginMusicSourceForm.PortableEnvelope
            ? MusicEnvelope.Read(path, Platforms, "NES", Load)
            : Load(Portable2DAudioLogs.MusicLogs(music, path, NesTarget.Intrinsics.TargetName, Platforms));
        musicAssets.Add(interpretation.HandleSymbol, asset);
        musicAssetsInLoadOrder.Add(asset);
    }

    internal void AddSoundEffect(SoundEffectAssetDeclaration soundEffect, Func<string, string> pathOf)
    {
        var (symbol, name) = (soundEffect.Handle.Symbol, soundEffect.Handle.Name);
        if (soundEffectAssets.ContainsKey(symbol))
        {
            throw new InternalCompilerError($"SFX asset '{name}' is already declared.");
        }

        var path = pathOf(soundEffect.DeclaredPath);
        NesSoundEffectAssetCompiler.RequireVgm(path);
        var asset = VgmImporter.Load(
            Portable2DAudioLogs.SoundEffectLogs(soundEffect, path, NesTarget.Intrinsics.TargetName, Platforms),
            VgmChip.Nes2A03,
            name,
            warnings,
            (file, stream) => NesSoundEffectAssetCompiler.CompileStream(name, file, stream),
            (file, stream) => NesSoundEffectAssetCompiler.TryCompileStream(name, file, stream)) with { Span = soundEffect.Span };
        soundEffectAssets.Add(symbol, asset);
        soundEffectAssetsInLoadOrder.Add(asset);
    }
}
