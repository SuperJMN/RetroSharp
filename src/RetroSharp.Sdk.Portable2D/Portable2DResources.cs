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
        int? Integer(string operand) => operands.TryGetValue(operand, out var expression)
            ? declaration.Constant(expression, $"Sprite asset '{name}' {operand}")
            : null;
        void RequirePositive(string operand, int? value)
        {
            if (value is <= 0)
            {
                throw Author(declaration.Span, $"Sprite asset '{name}' {operand} must be a positive compile-time integer constant.");
            }
        }

        void RequireNonNegative(string operand, int? value)
        {
            if (value is < 0)
            {
                throw Author(declaration.Span, $"Sprite asset '{name}' {operand} must be a non-negative compile-time integer constant.");
            }
        }

        // Each form names the frame's width and height together, as frameWidth and frameHeight or sourceFrameWidth and sourceFrameHeight.
        var sourceWidth = Integer("sourceFrameWidth") ?? Integer("frameWidth");
        var sourceHeight = Integer("sourceFrameHeight") ?? Integer("frameHeight");
        RequirePositive("frameWidth", sourceWidth);
        RequirePositive("frameHeight", sourceHeight);
        // The upper bound is the target's MaxPaletteSlotsPerSprite, checked once the target is known.
        var palettes = Integer("maxPaletteSlots") ?? 2;
        if (palettes < 1)
        {
            throw Author(declaration.Span, $"Sprite asset '{name}' maxPaletteSlots must be at least 1; got {palettes}.");
        }

        var logicalWidth = Integer("logicalWidth");
        var logicalHeight = Integer("logicalHeight");
        var logicalOriginX = Integer("logicalOriginX");
        var logicalOriginY = Integer("logicalOriginY");
        if (logicalWidth.HasValue)
        {
            RequirePositive("logicalWidth", logicalWidth);
            RequirePositive("logicalHeight", logicalHeight);
            RequireNonNegative("logicalOriginX", logicalOriginX);
            RequireNonNegative("logicalOriginY", logicalOriginY);
            if (logicalHeight is not int height || logicalOriginX is not int originX || logicalOriginY is not int originY
                || sourceWidth is not int width || sourceHeight is not int sourceFrameHeight
                || (long)originX + logicalWidth.Value > width
                || (long)originY + height > sourceFrameHeight)
            {
                throw Author(declaration.Span, $"Sprite asset '{name}' logical rectangle at ({logicalOriginX}, {logicalOriginY}) with size {logicalWidth}x{logicalHeight} must fit inside source frame {sourceWidth}x{sourceHeight}.");
            }
        }

        return new SdkPluginSpriteAssetResourceDeclaration(
            declaration.Handle,
            new SdkPluginSpriteAssetDescriptor(declaration.Handle.Symbol, name, path, sourceWidth, sourceHeight, palettes, logicalWidth, logicalHeight, logicalOriginX, logicalOriginY),
            declaration.Span);
    }

    /// <summary>The sheet of a sprite asset on one target (<see cref="SdkPluginSpriteAssetResourceDeclaration.ReadSheet"/>).</summary>
    public static SpriteSheet ReadSprite(SdkPluginSpriteAssetResourceDeclaration declaration, string targetName, string platform, string? baseDirectory)
    {
        var sprite = declaration.Descriptor;
        var path = PlatformAssetPathResolver.ResolvePngVariant(SdkCallReader.ResolveHostPath(sprite.DeclaredPath, baseDirectory), platform);
        if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset '{sprite.DeclaredPath}' must be a .png file.");
        }

        if (!File.Exists(path))
        {
            throw Author(declaration.Span, $"{targetName} sprite asset file '{sprite.DeclaredPath}' does not exist.");
        }

        var image = PngImage.Read(path);
        var width = sprite.SourceFrameWidth ?? image.Width;
        var height = sprite.SourceFrameHeight ?? image.Height;
        if (width <= 0 || height <= 0 || image.Width < width || image.Width % width != 0 || image.Height != height)
        {
            throw Author(declaration.Span, $"PNG sprite asset '{sprite.DeclaredPath}' requires matching positive frame width and height; omit both for one full-image frame.");
        }

        var sheet = SpriteSheet.Cut(declaration.Handle.Symbol, declaration.Handle.Name, path, image, width, height);
        return sprite.HasExplicitLayout
            ? sheet with
            {
                Box = new SpriteSheetBox(sprite.LogicalWidth!.Value, sprite.LogicalHeight!.Value, sprite.LogicalOriginX!.Value, sprite.LogicalOriginY!.Value),
                HasExplicitLayout = true,
            }
            : sheet;
    }

    private static SdkPluginAnimationClipResourceDeclaration BindAnimationClip(SdkResourceDeclaration declaration)
    {
        var name = declaration.Name;
        var arguments = declaration.Arguments;
        // A leading value of AnimationRepeat is the clip's repeat mode; any other leading argument is its first frame.
        var repeat = SdkPluginAnimationRepeat.Loop;
        if (arguments.Count > 0 && arguments[0] is not NamedArgumentSyntax && RepeatMode(arguments[0], declaration) is { } leading)
        {
            repeat = leading;
            arguments = arguments.Skip(1).ToList();
        }

        var form = declaration.Form(arguments.Count);
        if (form.Operands.Count != 2 || !form.Operands[1].IsVariadic || arguments.Any(argument => argument is NamedArgumentSyntax))
        {
            throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceFactoryArguments,
                $"{declaration.Contract.Factory} for '{name}' does not accept named arguments for its variadic duration list.");
        }

        var firstFrame = declaration.Constant(arguments[0], $"Animation clip '{name}' first frame");
        var durations = arguments.Skip(1).Select(argument => declaration.Constant(argument, $"Animation clip '{name}' frame duration")).ToList();

        if (firstFrame is < 0 or > 255)
        {
            throw Author(declaration.Span, $"Animation clip '{name}' frame indices must fit in one byte.");
        }

        if (durations.Any(duration => duration is < 1 or > 255))
        {
            throw Author(declaration.Span, $"Animation clip '{name}' frame durations must be compile-time integer constants from 1 to 255.");
        }

        if (firstFrame + durations.Count - 1 > 255)
        {
            throw Author(declaration.Span, $"Animation clip '{name}' frame indices must fit in one byte.");
        }

        var pingPong = repeat is SdkPluginAnimationRepeat.PingPong or SdkPluginAnimationRepeat.PingPongOnce;
        if (SdkPluginAnimationTimeline.Expand(durations, repeat).Sum(entry => entry.Duration) > 255)
        {
            throw Author(declaration.Span, $"Animation clip '{name}' total duration must be 255 ticks or less{(pingPong ? ", the way back included." : ".")}");
        }

        return new SdkPluginAnimationClipResourceDeclaration(
            declaration.Handle,
            new SdkPluginAnimationClipDescriptor(declaration.Handle.Symbol, name, firstFrame, durations, repeat));
    }

    // The repeat mode an Animation.Clip leads with, a value of the library's AnimationRepeat, whose members the library
    // declares in the order of SdkPluginAnimationRepeat's (no cast to an enum is a constant, so the value is a member's);
    // null for an expression of any other type.
    private static SdkPluginAnimationRepeat? RepeatMode(ExpressionSyntax expression, SdkResourceDeclaration declaration) =>
        declaration.IsOf(expression, Portable2DIds.AnimationRepeatType)
            ? (SdkPluginAnimationRepeat)declaration.Constant(expression, $"Animation clip '{declaration.Name}' repeat mode")
            : null;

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
        var form = VgmImporter.IsVgm(resolvedPath)
            ? SdkPluginMusicSourceForm.DirectTrace
            : SdkPluginMusicSourceForm.PortableEnvelope;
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
            PlatformAssetPathResolver.ResolvePngVariant(declaration.Resolve(path), declaration.TargetId),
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
