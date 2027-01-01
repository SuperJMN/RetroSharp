namespace RetroSharp.Sdk.Portable2D;

using System.Text;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Portable2D declaration binders and resolved resource identities.</summary>
internal static class Portable2DResources
{
    // Reading a file during analysis and binding its declaration must name the same resource in a diagnostic.
    internal static string FileKind(string resourceId) => resourceId switch
    {
        Portable2DIds.WorldAssetResourceId => "Scene asset",
        Portable2DIds.SpriteAssetResourceId => "Sprite asset",
        Portable2DIds.SfxAssetResourceId => "SFX asset",
        Portable2DIds.MusicAssetResourceId => "Music asset",
        Portable2DIds.FontAssetResourceId => "Font",
        Portable2DIds.IconAssetResourceId => "Icon",
        _ => "Resource",
    };

    private static string FilePath(SdkResourceDeclaration declaration) =>
        declaration.AssetPath(FileKind(declaration.Handle.ResourceId));

    /// <summary>The binders of the resources a declaration declares, by resource id.</summary>
    public static IReadOnlyDictionary<string, SdkResourceDeclarationBinder> Binders { get; } = new Dictionary<string, SdkResourceDeclarationBinder>(StringComparer.Ordinal)
    {
        [Portable2DIds.SpriteAssetResourceId] = BindSprite,
        [Portable2DIds.AnimationClipResourceId] = BindAnimationClip,
        [Portable2DIds.MusicAssetResourceId] = BindMusic,
        [Portable2DIds.SfxAssetResourceId] = declaration => new SoundEffectAssetDeclaration(declaration.Handle, FilePath(declaration), declaration.Span),
        [Portable2DIds.FontAssetResourceId] = BindFont,
        [Portable2DIds.IconAssetResourceId] = BindIcon,
        [Portable2DIds.WorldAssetResourceId] = declaration => new WorldAssetDeclaration(declaration.Handle, FilePath(declaration), declaration.Span),
        [Portable2DIds.BackgroundPaletteResourceId] = declaration => BindPalette(declaration, PaletteKind.Background),
        [Portable2DIds.SpritePaletteResourceId] = declaration => BindPalette(declaration, PaletteKind.Sprite),
    };

    public static string? IdOf(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        functions.TryGetValue(call.Name, out var function) && SdkResourceDeclarationResolver.TryResolve(function, out var resource, resources)
            ? resource.ResourceId
            : null;

    /// <summary>Whether <paramref name="call"/> calls the function of the resource <paramref name="resourceId"/>.</summary>
    public static bool Calls(
        FunctionCall call,
        string resourceId,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        functions.TryGetValue(call.Name, out var function)
        && SdkResourceDeclarationResolver.TryResolve(function, out var resource, resources)
        && resource.ResourceId == resourceId;

    private static SdkPluginSpriteAssetResourceDeclaration BindSprite(SdkResourceDeclaration declaration)
    {
        var arguments = declaration.Arguments;
        var form = declaration.Form(arguments.Count);
        var operands = declaration.Operands(arguments, form);
        var path = FilePath(declaration);
        var name = declaration.Name;
        // The upper bound is the target's MaxPaletteSlotsPerSprite, checked once the target is known.
        var palettes = operands.TryGetValue("maxPaletteSlots", out var slots) ? declaration.Constant(slots, $"Sprite asset '{name}' maxPaletteSlots") : 2;
        if (palettes < 1)
        {
            throw Author(declaration.Span, $"Sprite asset '{name}' maxPaletteSlots must be at least 1; got {palettes}.");
        }

        return new SdkPluginSpriteAssetResourceDeclaration(
            declaration.Handle,
            new SdkPluginSpriteAssetDescriptor(declaration.Handle.Symbol, name, path, palettes),
            declaration.Span);
    }

    private static SdkPluginAnimationClipResourceDeclaration BindAnimationClip(SdkResourceDeclaration declaration)
    {
        var form = declaration.Contract.Forms.Single();
        if (declaration.Arguments.Count == form.Operands.Count)
        {
            var operands = declaration.Operands(declaration.Arguments, form);
            if (declaration.Resource(operands["sprite"]) is { ResourceId: Portable2DIds.SpriteAssetResourceId } sprite)
            {
                return new SdkPluginAnimationClipResourceDeclaration(
                    declaration.Handle, sprite, declaration.Text(operands["tag"], $"Animation clip '{declaration.Name}' tag"), declaration.Span);
            }
        }

        throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceFactoryArguments,
            $"Animation clip '{declaration.Name}' takes a SpriteAsset declared at top level and the name of a tag of its file: Animation.Clip(Hero, \"walk\").");
    }

    private static SdkPluginMusicAssetResourceDeclaration BindMusic(SdkResourceDeclaration declaration)
    {
        var declaredPath = FilePath(declaration);
        var resolvedPath = declaration.Resolve(declaredPath);
        var extension = Path.GetExtension(resolvedPath);
        if (extension.Equals(".uge", StringComparison.OrdinalIgnoreCase))
        {
            throw Author(declaration.Span,
                $"Music asset '{declaration.Name}' is a '.uge' file, which RetroSharp does not read. Declare a Game Boy DMG VGM/VGZ log of the song instead (for example recorded from an emulator).");
        }

        // Any other file is a music envelope (retrosharp.music.v1), which the target reads when it materializes the
        // asset (MusicEnvelope), so its errors, placed in the file, come after the binding errors.
        var form = VgmImporter.IsVgm(resolvedPath) || VgmImporter.IsSpc(resolvedPath)
            ? SdkPluginMusicSourceForm.DirectTrace
            : SdkPluginMusicSourceForm.PortableEnvelope;
        if (form == SdkPluginMusicSourceForm.PortableEnvelope && !File.Exists(resolvedPath))
        {
            throw Author(declaration.Span,
                $"Music asset '{declaration.Name}' file '{declaredPath}' does not exist. Add a music envelope there or name a VGM/VGZ log.");
        }

        return new SdkPluginMusicAssetResourceDeclaration(
            declaration.Handle,
            new SdkPluginMusicAssetInterpretation(declaration.Handle.Symbol, declaration.Name, form),
            declaredPath,
            resolvedPath,
            declaration.Span);
    }

    // A font for the build's target, checked against the art that target would load: each character once and in
    // Latin-1, one byte for each, and one 8x8 glyph of the target's art for each, read left to right and top to bottom.
    private static SdkPluginFontAssetResourceDeclaration BindFont(SdkResourceDeclaration declaration)
    {
        var kind = FileKind(declaration.Handle.ResourceId);
        var art = TextArt(declaration, kind);
        var characters = declaration.Text(kind);
        var font = declaration.Name;
        if (characters.Length == 0)
        {
            throw Author(declaration.Span, $"Font '{font}' lists no characters; write the character of each glyph, left to right and top to bottom.");
        }

        var seen = new HashSet<Rune>();
        foreach (var character in characters.EnumerateRunes())
        {
            if (character.Value > 0xFF)
            {
                throw Author(declaration.Span,
                    $"Font '{font}' lists '{character}' (U+{character.Value:X4}), which is outside Latin-1 (U+0000 to U+00FF); write a Latin-1 character in its place.");
            }

            if (!seen.Add(character))
            {
                throw Author(declaration.Span, $"Font '{font}' lists '{character}' twice; write each character once.");
            }
        }

        var (image, width, height) = Image(declaration, art, $"Font '{font}'", "8x8 glyphs");
        if (width % 8 != 0 || height % 8 != 0)
        {
            throw Author(declaration.Span,
                $"Font '{font}' image '{image}' is {width}x{height} pixels; a font is a grid of 8x8 glyphs, so make its width and height multiples of 8.");
        }

        var glyphs = width / 8 * (height / 8);
        if (glyphs != characters.Length)
        {
            throw Author(declaration.Span,
                $"Font '{font}' lists {characters.Length} characters, but '{image}' holds {glyphs} glyphs of 8x8; write one character for each glyph, left to right and top to bottom.");
        }

        return new SdkPluginFontAssetResourceDeclaration(
            declaration.Handle,
            new SdkPluginFontAssetDescriptor(declaration.Handle.Symbol, font, characters),
            art.ResolvedPath);
    }

    // An icon for the build's target (#3376), checked against the art that target would load: a PNG of one 8x8
    // picture, which a print shows in one cell.
    private static SdkPluginIconAssetResourceDeclaration BindIcon(SdkResourceDeclaration declaration)
    {
        var art = TextArt(declaration, FileKind(declaration.Handle.ResourceId));
        var icon = declaration.Name;
        var (image, width, height) = Image(declaration, art, $"Icon '{icon}'", "one 8x8 picture");
        if ((width, height) != (8, 8))
        {
            throw Author(declaration.Span,
                $"Icon '{icon}' image '{image}' is {width}x{height} pixels; an icon takes one cell of text, so draw it in 8x8 pixels.");
        }

        return new SdkPluginIconAssetResourceDeclaration(declaration.Handle, new SdkPluginIconAssetDescriptor(declaration.Handle.Symbol, icon), art.ResolvedPath);
    }

    // The art of a font's or an icon's declaration, kind as its errors name it: the path it declares, the PNG the
    // build's target loads (its variant for that target, as every PNG resource picks it) and the variant's path.
    private static (string Path, string ResolvedPath, string VariantPath) TextArt(SdkResourceDeclaration declaration, string kind)
    {
        var path = declaration.AssetPath(kind);
        return (
            path,
            PlatformAssetPathResolver.ResolveImageVariant(declaration.Resolve(path), declaration.TargetId),
            PlatformAssetPathResolver.VariantPath(path, declaration.TargetId));
    }

    // The PNG of a font or an icon, what, which holds holds, for the build's target: the art the target loads, named as
    // the declaration names its directory, and its size.
    private static (string Image, int Width, int Height) Image(
        SdkResourceDeclaration declaration,
        (string Path, string ResolvedPath, string VariantPath) art,
        string what,
        string holds)
    {
        if (!Path.GetExtension(art.Path).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw Author(declaration.Span, $"{what} image '{art.Path}' must be a .png file.");
        }

        if (!File.Exists(art.ResolvedPath))
        {
            throw Author(declaration.Span,
                $"{what} image '{art.Path}' does not exist; add a PNG of {holds} there, or its variant for this target, '{art.VariantPath}'.");
        }

        var image = Path.Combine(Path.GetDirectoryName(art.Path) ?? string.Empty, Path.GetFileName(art.ResolvedPath)).Replace('\\', '/');
        var (width, height) = PngSize(art.ResolvedPath) ?? throw Author(declaration.Span, $"{what} image '{image}' is not a valid PNG.");
        return (image, width, height);
    }

    private static SdkPluginPaletteResourceDeclaration BindPalette(SdkResourceDeclaration declaration, PaletteKind kind)
    {
        var arguments = declaration.Arguments;
        var form = declaration.Form(arguments.Count);
        var operands = declaration.Operands(arguments, form);
        var factory = declaration.Contract.Factory;
        // The one form's five operands each take an argument: Operands refuses a call that names one twice or leaves one out.
        var slot = declaration.Constant(operands["slot"], $"{factory} argument 1");
        int[] tones =
        [
            declaration.Constant(operands["c0"], $"{factory} argument 2"),
            declaration.Constant(operands["c1"], $"{factory} argument 3"),
            declaration.Constant(operands["c2"], $"{factory} argument 4"),
            declaration.Constant(operands["c3"], $"{factory} argument 5"),
        ];
        if (slot < 0)
        {
            throw Author(declaration.Span, $"{kind} palette '{declaration.Name}' slot must be a non-negative compile-time integer constant.");
        }

        for (var index = 0; index < tones.Length; index++)
        {
            if (tones[index] < 0 || tones[index] >= SdkLogicalPalette.ToneCount)
            {
                throw Author(declaration.Span,
                    $"{kind} palette '{declaration.Name}' tone {index} must be a compile-time integer constant from 0 to {SdkLogicalPalette.ToneCount - 1}.");
            }
        }

        return new SdkPluginPaletteResourceDeclaration(
            declaration.Handle,
            new SdkPluginPaletteDescriptor($"'{factory}'", kind, slot, tones),
            declaration.Span);
    }

    /// <summary>
    /// The characters printable in a font whose authored glyph string is <paramref name="characters"/>:
    /// its authored characters plus ASCII space (<c>' '</c>) when absent, because <see cref="Glyphs"/>
    /// and dynamic <c>u8[N]</c> runs render an unmapped space as the blank cell.
    /// </summary>
    public static string PrintableCharacters(string characters) =>
        string.IsNullOrEmpty(characters) || characters.Contains(' ', StringComparison.Ordinal)
            ? characters
            : characters + " ";

    /// <summary>
    /// The glyphs of a printed text in <paramref name="font"/>, one for each character in order: the index of the font's
    /// glyph, or null for a space the font lacks, which shows the blank background; an error at <paramref name="at"/> for
    /// any other character it lacks. <paramref name="number"/> says the text is the characters a number of the print can show (#3235).
    /// </summary>
    public static IReadOnlyList<int?> Glyphs(SdkPluginFontAssetDescriptor font, string text, bool number, SourceSpan at)
    {
        var characters = font.Characters.EnumerateRunes().ToList();
        var printable = PrintableCharacters(font.Characters).EnumerateRunes().ToHashSet();
        return [.. text.EnumerateRunes().Select(character =>
        {
            var glyph = characters.IndexOf(character);
            return glyph >= 0 ? glyph : printable.Contains(character) ? (int?)null : throw Author(at, number
                ? $"This number shows the characters '{text}', and font '{font.DisplayName}' lacks '{character}'; add its glyph to the font's image and the character to its characters."
                : $"Text '{text}' uses '{character}', which font '{font.DisplayName}' lacks; add its glyph to the font's image and the character to its characters, or write another character.");
        })];
    }

    private static CompilerDiagnosticException Author(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.PluginSourceError, message);

    // The width and height a PNG's header gives, or null for a file that is no PNG.
    private static (int Width, int Height)? PngSize(string path)
    {
        var header = InputFiles.ReadAllBytes(path);
        return header.Length >= 24 && header.AsSpan(0, 4).SequenceEqual((ReadOnlySpan<byte>)[137, 80, 78, 71])
            ? (ReadBigEndian(header, 16), ReadBigEndian(header, 20))
            : null;
    }

    private static int ReadBigEndian(IReadOnlyList<byte> bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
}
