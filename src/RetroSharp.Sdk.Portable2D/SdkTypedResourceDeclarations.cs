namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

// The declarations Portable2D's binders (Portable2DResources) make of its resources, which the targets read.

/// <summary>
/// A declaration the library's tenant of a target's object patterns reads (#4916): a target that walks the typed
/// resources itself passes it by.
/// </summary>
public interface ISdkObjectPatternResourceDeclaration : SdkTypedResourceDeclaration;

/// <summary>A checked SpriteAsset declaration, with the span of its factory call.</summary>
public sealed record SdkPluginSpriteAssetResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginSpriteAssetDescriptor Descriptor,
    SourceSpan Span) : ISdkObjectPatternResourceDeclaration
{
    /// <summary>
    /// The asset's pixels and geometry on one target, the only way a target gets them: read from the variant of its
    /// declared path that <paramref name="platform"/> loads. <paramref name="targetName"/> names the target in the error
    /// at the declaration when that is no PNG of whole frames.
    /// </summary>
    public SpriteSheet ReadSheet(string targetName, string platform, string? baseDirectory) =>
        Portable2DResources.ReadSprite(this, targetName, platform, baseDirectory);
}

/// <summary>A checked AnimationClip declaration.</summary>
public sealed record SdkPluginAnimationClipResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginAnimationClipDescriptor Descriptor) : ISdkObjectPatternResourceDeclaration;

/// <summary>A checked MusicAsset declaration, with the path of its file as declared and resolved, and the span of its factory call.</summary>
public sealed record SdkPluginMusicAssetResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginMusicAssetInterpretation Interpretation,
    string DeclaredPath,
    string ResolvedPath,
    SourceSpan Span) : SdkTypedResourceDeclaration;

/// <summary>A checked logical palette declaration, with the span of its factory call.</summary>
public sealed record SdkPluginPaletteResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginPaletteDescriptor Descriptor,
    SourceSpan Span) : SdkTypedResourceDeclaration;

/// <summary>
/// A FontAsset declaration, checked against the art of the build's target, whose path it keeps. A font loads nothing by
/// itself: the setup's prints load the glyphs they use from that art.
/// </summary>
public sealed record SdkPluginFontAssetResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginFontAssetDescriptor Descriptor,
    string ResolvedPath) : SdkTypedResourceDeclaration;

/// <summary>
/// An IconAsset declaration (#3376), checked against the art of the build's target, whose path it keeps. An icon loads
/// nothing by itself: a print that shows it loads it beside its font's glyphs.
/// </summary>
public sealed record SdkPluginIconAssetResourceDeclaration(
    SdkResourceHandle Handle,
    SdkPluginIconAssetDescriptor Descriptor,
    string ResolvedPath) : SdkTypedResourceDeclaration;

/// <summary>A checked SfxAsset declaration, with the path of its file as declared and the span of its factory call.</summary>
public sealed record SoundEffectAssetDeclaration(
    SdkResourceHandle Handle,
    string DeclaredPath,
    SourceSpan Span) : SdkTypedResourceDeclaration;

/// <summary>A checked SceneAsset declaration, with the path of its file as declared and the span of its factory call.</summary>
public sealed record WorldAssetDeclaration(
    SdkResourceHandle Handle,
    string DeclaredPath,
    SourceSpan Span) : SdkTypedResourceDeclaration;
