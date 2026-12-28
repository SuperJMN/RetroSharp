namespace RetroSharp.Sdk.Portable2D;

using System.Collections.Immutable;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A font's trimmed ASCII glyph mapping (<c>[FirstCode .. FirstCode + Codes.Length - 1]</c>, <c>1..127</c>) for dynamic
/// byte-array (<c>u8[N]</c>) text runs (#4211, #4223): unmapped ASCII bytes within the span, bytes <c>0</c>, and bytes outside the
/// span map to <paramref name="BlankGlyph"/> (the font's <c>' '</c> glyph when declared, else null for tile 0).
/// </summary>
public sealed record SdkAsciiGlyphs(int FirstCode, ImmutableArray<int?> Codes, int? BlankGlyph)
{
    /// <summary>The number of distinct ASCII glyphs (including space when declared) loaded by this mapping.</summary>
    internal int LoadedCount => LoadedGlyphs.Length;

    /// <summary>The distinct font glyph indices loaded by this ASCII mapping.</summary>
    internal ImmutableArray<int?> LoadedGlyphs => [.. Codes.Append(BlankGlyph).OfType<int>().Distinct().Order().Select(glyph => (int?)glyph)];

    internal static SdkAsciiGlyphs From(SdkPluginFontAssetDescriptor font)
    {
        var runes = font.Characters.EnumerateRunes().ToList();
        int? blank = runes.IndexOf(new Rune(' ')) is >= 0 and var space ? space : null;
        var ascii = new Dictionary<int, int>();
        for (var index = 0; index < runes.Count; index++)
        {
            var code = runes[index].Value;
            if (code is >= 1 and <= 127)
            {
                ascii.TryAdd(code, index);
            }
        }

        if (ascii.Count == 0)
        {
            return new SdkAsciiGlyphs(0, [], blank);
        }

        var first = ascii.Keys.Min();
        var last = ascii.Keys.Max();
        var codes = Enumerable.Range(first, last - first + 1)
            .Select(code => ascii.TryGetValue(code, out var glyph) ? (int?)glyph : blank)
            .ToImmutableArray();
        return new SdkAsciiGlyphs(first, codes, blank);
    }
}

/// <summary>
/// The glyphs of a font that the program's setup prints load (#3232): <paramref name="Glyphs"/> are the font's glyph
/// indexes they use, in the font's order, and <paramref name="Pixels"/> their 8x8 pixels, row by row, each the font
/// image's color, or null where it is transparent and shows a blank cell's color. <paramref name="At"/> is the first
/// print of the font, where a target that cannot load the glyphs says why. A font's glyphs are its characters', then
/// the program's declared icons, in declaration order (#3376): an icon a print shows is a glyph of that print's font,
/// <see cref="IconGlyph"/>, read from the icon's image, so every stage that places, colors and copies a font's glyphs
/// does so for it.
/// </summary>
public sealed record SdkLoadedFont(string Name, string Characters, ImmutableArray<int> Glyphs, IReadOnlyList<PaletteRgb?[]> Pixels, SourceSpan At)
{
    /// <summary>
    /// The glyph each code of a number's cell shows (<see cref="SdkStaticSetupStep.PrintNumber"/>), or null where none
    /// does; empty for a font no number shows (#3235).
    /// </summary>
    public ImmutableArray<int?> Codes { get; init; } = [];

    /// <summary>The trimmed ASCII glyph mapping when a dynamic <c>u8[N]</c> run prints with this font; null otherwise (#4211, #4223).</summary>
    public SdkAsciiGlyphs? Ascii { get; init; }

    /// <summary>The names of the program's icons, in declaration order, whose glyphs follow the characters'.</summary>
    public ImmutableArray<string> Icons { get; init; } = [];

    /// <summary>The loaded characters, in the font's order, as the build report lists them.</summary>
    public string LoadedCharacters => string.Concat(Glyphs.Order().Where(glyph => glyph < CharacterCount(Characters)).Select(glyph => char.ConvertFromUtf32(Characters.EnumerateRunes().ElementAt(glyph).Value)));

    /// <summary>The loaded icons, by name, in declaration order, as the build report lists them.</summary>
    public IReadOnlyList<string> LoadedIcons => [.. Glyphs.Order().Where(glyph => glyph >= CharacterCount(Characters)).Select(glyph => Icons[glyph - CharacterCount(Characters)])];

    /// <summary>
    /// The colors of the opaque pixels of the loaded glyphs, by the asset whose art they are, as warnings name it: the
    /// font for its characters' glyphs, and each icon for its own (#3376).
    /// </summary>
    public IEnumerable<(string Kind, string Name, IReadOnlyList<PaletteRgb> Colors)> Art =>
        Glyphs.Select((glyph, place) => (Glyph: glyph, Place: place))
            .GroupBy(each => each.Glyph < CharacterCount(Characters) ? (Kind: "font", Name) : (Kind: "icon", Name: Icons[each.Glyph - CharacterCount(Characters)]))
            .Select(group => (group.Key.Kind, group.Key.Name, (IReadOnlyList<PaletteRgb>)[.. group.SelectMany(each => Pixels[each.Place]).OfType<PaletteRgb>()]));

    /// <summary>The place among the loaded glyphs of the font's glyph <paramref name="glyph"/>.</summary>
    public int Place(int glyph) => Glyphs.IndexOf(glyph);

    /// <summary>
    /// The font with the loaded glyphs of <paramref name="first"/> placed first, in the font's order, and its others after
    /// them (#4248), so a target that copies only those keeps them together.
    /// </summary>
    internal SdkLoadedFont Leading(IReadOnlySet<int> first)
    {
        var places = Enumerable.Range(0, Glyphs.Length).OrderBy(place => !first.Contains(Glyphs[place])).ToArray();
        return this with { Glyphs = [.. places.Select(place => Glyphs[place])], Pixels = [.. places.Select(place => Pixels[place])] };
    }

    /// <summary>The font with only its first <paramref name="count"/> loaded glyphs.</summary>
    internal SdkLoadedFont Take(int count) => this with { Glyphs = Glyphs[..count], Pixels = [.. Pixels.Take(count)] };

    /// <summary>The color of each opaque pixel of the loaded glyphs.</summary>
    public IEnumerable<PaletteRgb> OpaquePixels => Pixels.SelectMany(pixels => pixels).OfType<PaletteRgb>();

    /// <summary>
    /// How an error that <paramref name="fonts"/>' glyphs take too many tiles says to load fewer: for a font a
    /// dynamic <c>u8[N]</c> print loads every ASCII glyph of (<see cref="Ascii"/>, #4211, #4223), whose characters are known only
    /// at run time, trim the font to those its prints need (#4244); for the glyphs that mapping does not load, constant
    /// characters and icons of any font, print fewer different characters.
    /// </summary>
    public static string FewerGlyphs(IReadOnlyList<SdkLoadedFont> fonts)
    {
        var whole = fonts.Where(font => font.Ascii is { LoadedCount: > 0 }).Select(font => $"'{font.Name}'").ToArray();
        var trim = whole.Length switch
        {
            0 => null,
            1 => $"trim font {whole[0]} to the characters its dynamic text prints need",
            _ => $"trim fonts {string.Join(", ", whole[..^1])} and {whole[^1]} to the characters their dynamic text prints need",
        };
        var fewer = fonts.Any(font => font.Glyphs.Length > (font.Ascii?.LoadedCount ?? 0));
        return trim is null ? "print fewer different characters" : fewer ? $"print fewer different characters, {trim}" : trim;
    }

    // The glyphs of a font of characters, which its icons' follow.
    private static int CharacterCount(string characters) => characters.EnumerateRunes().Count();

    /// <summary>The glyph of <paramref name="font"/> that shows <paramref name="icon"/>, one of the program's <paramref name="icons"/>.</summary>
    internal static int IconGlyph(SdkPluginFontAssetResourceDeclaration font, IReadOnlyList<SdkPluginIconAssetResourceDeclaration> icons, SdkPluginIconAssetResourceDeclaration icon) =>
        CharacterCount(font.Descriptor.Characters) + icons.ToList().IndexOf(icon);

    internal static SdkLoadedFont Load(
        SdkPluginFontAssetResourceDeclaration font,
        IReadOnlyList<SdkPluginIconAssetResourceDeclaration> icons,
        IEnumerable<int> glyphs,
        SourceSpan at,
        IEnumerable<SdkStaticSetupStep.PrintNumber> numbers)
    {
        var runs = numbers.ToList();
        var shown = runs.Where(run => !run.IsAscii).ToList();
        var ascii = runs.Select(run => run.Ascii).FirstOrDefault(table => table is not null);
        var image = PngImage.Read(font.ResolvedPath);
        var count = CharacterCount(font.Descriptor.Characters);
        var used = glyphs.Distinct().Order().ToImmutableArray();
        var pixels = used
            .Select(glyph => (glyph < count
                    ? CanonicalTileGenerator.BuildTiles(image, glyph, count, image.Width / 8, 8, 8, 1, 1, SourceSpan.Program)
                    : CanonicalTileGenerator.BuildTiles(PngImage.Read(icons[glyph - count].ResolvedPath), 0, 1, 1, 8, 8, 1, 1, SourceSpan.Program))[0]
                .Select(color => color == CanonicalTileGenerator.Transparent ? (PaletteRgb?)null : PaletteRgb.FromKey(color))
                .ToArray())
            .ToArray();
        return new SdkLoadedFont(font.Handle.Name, font.Descriptor.Characters, used, pixels, at)
        {
            Icons = [.. icons.Select(icon => icon.Handle.Name)],
            Codes = shown.Count == 0
                ? []
                : [.. Enumerable.Range(0, SdkStaticSetupStep.PrintNumber.CodeCount).Select(code => shown.Select(number => number.Codes[code]).FirstOrDefault(glyph => glyph is not null))],
            Ascii = ascii,
        };
    }
}

/// <summary>
/// The glyphs of a program whose scenes number their own background tiles (#3234), which take the first background
/// tiles a scene numbers, the same in every scene, every scene numbering its own after them: <see cref="Count"/> tiles
/// on every target, from its first scene tile. <paramref name="Scenes"/> names the program's scenes, a declared one by
/// its declaration and the others by their file.
/// </summary>
public sealed record SdkSceneGlyphs(IReadOnlyList<SdkLoadedFont> Fonts, IReadOnlyList<string> Scenes)
{
    /// <summary>A program without such a scene, or without glyphs.</summary>
    public static SdkSceneGlyphs None { get; } = new([], []);

    /// <summary>The name its errors give a scene loaded from <paramref name="path"/> without a declaration: its file.</summary>
    public static string SceneName(string path) => Path.GetFileName(path);

    /// <summary>The background tiles the glyphs take before every scene's own.</summary>
    public int Count => Fonts.Sum(font => font.Glyphs.Length);

    /// <summary>
    /// The build error for <paramref name="scenes"/>, whose own tiles find no room beside the glyphs from
    /// <paramref name="firstTile"/> on: with them, they pass <paramref name="room"/>, the target's tiles for scenes. It
    /// names the fonts, their glyphs and the scenes, at the first font's first print.
    /// </summary>
    public CompilerDiagnosticException NoRoom(IReadOnlyList<string> scenes, int firstTile, string room)
    {
        var (scene, have, their, theScenes) = scenes.Count == 1
            ? ($"scene {Named(scenes)}", "has", "its", "the scene")
            : ($"scenes {Named(scenes)}", "have", "their", "the scenes");
        return Diagnostics.Error(
            Fonts[0].At,
            DiagnosticCodes.ResourceLimitExceeded,
            $"'Text.Print' loads {Count} glyphs from {Named(Fonts.Select(font => font.Name))}, which take background tiles {firstTile} to {firstTile + Count - 1} in every scene, "
            + $"and {scene} {have} no room beside them for {their} own tiles: together they pass {room}; {SdkLoadedFont.FewerGlyphs(Fonts)}, or draw {theScenes} with fewer tiles.");
    }

    private static string Named(IEnumerable<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToArray();
        return quoted.Length == 1 ? quoted[0] : $"{string.Join(", ", quoted[..^1])} and {quoted[^1]}";
    }
}

/// <summary>
/// The background palette a glyph's cell shows, as the program's setup leaves it (#3253): <paramref name="Colors"/>
/// are the colors its entries show, and <paramref name="Fixed"/> the entries the program set, which glyphs may share
/// but not change; entry 0, which a blank cell and a glyph's transparent pixel show, is fixed too.
/// <paramref name="HardwarePalette"/> is the target's fixed color palette: two colors with the same nearest hardware
/// color show alike. <paramref name="Encode"/> turns a tile's 64 entries into the target's tile bytes, and
/// <paramref name="Variant"/> names the target in a font image's variant, as in <c>font.nes.png</c>.
/// <paramref name="Scenes"/> are the entries each scene of the program colors with its own art (#3291), which show no
/// one color: glyphs neither take nor share them, and entry 0 among them shows each scene's backdrop.
/// </summary>
public sealed record SdkGlyphPalette(
    IReadOnlyList<PaletteRgb> Colors,
    IReadOnlySet<int> Fixed,
    TargetColorPalette HardwarePalette,
    Func<byte[], byte[]> Encode,
    string Variant)
{
    /// <summary>The entries the scenes color their own way; none in a program without scenes that color them.</summary>
    public IReadOnlySet<int> Scenes { get; init; } = new HashSet<int>();

    /// <summary>
    /// The palettes the cells of each font's run-time prints show over each scene the program activates (#3324), which
    /// <see cref="SdkGlyphTiles.Paint"/> paints that font for and judges its colors against; none in a program whose
    /// every scene shows the glyphs' entries alike. A target that lists them keeps every entry <see cref="Fixed"/>.
    /// </summary>
    public SdkGlyphScenes Shown { get; init; } = SdkGlyphScenes.None;

    /// <summary>
    /// Whether the palette is a sprite palette (#3241), whose entry 0 is transparent: a glyph's transparent pixels take
    /// it, and no color shares it.
    /// </summary>
    public bool Sprites { get; init; }
}

/// <summary>A background palette the cells of a run-time print show over <paramref name="Scene"/>, by entry (#3324).</summary>
public sealed record SdkScenePalette(string Scene, IReadOnlyList<PaletteRgb> Colors)
{
    /// <summary>
    /// The colors of the palette most scenes of <paramref name="palettes"/> show, as <paramref name="identity"/> tells
    /// colors that show alike, the first one's on a tie (the first scene's, and of its palettes the first a target lists):
    /// those the glyphs keep over the most scenes when painted for it.
    /// </summary>
    internal static IReadOnlyList<PaletteRgb> MostShown(IReadOnlyList<SdkScenePalette> palettes, Func<PaletteRgb, int> identity) =>
        palettes
            .GroupBy(palette => string.Join(',', palette.Colors.Select(identity)))
            .MaxBy(group => group.Select(palette => palette.Scene).Distinct().Count())!
            .First().Colors;
}

/// <summary>
/// The palettes each font's run-time prints show over the program's scenes (#3324), by font: several of one scene when
/// the cells its prints reach lie in several of its palettes.
/// </summary>
public sealed record SdkGlyphScenes(IReadOnlyDictionary<string, IReadOnlyList<SdkScenePalette>> Fonts)
{
    /// <summary>A program without run-time prints over scenes.</summary>
    public static SdkGlyphScenes None { get; } = new(new Dictionary<string, IReadOnlyList<SdkScenePalette>>());

    /// <summary>The palettes the run-time prints of <paramref name="font"/> show over the scenes; none for another font.</summary>
    internal IReadOnlyList<SdkScenePalette> For(string font) => Fonts.TryGetValue(font, out var palettes) ? palettes : [];
}

/// <summary>
/// The background tiles of the glyphs the setup's prints load (#3232), one decision for every target: the fonts' glyphs
/// follow each other in load order from <see cref="FirstTile"/>, the target's first background tile after the sprite
/// assets' tiles, or its first scene tile before every scene's own (<see cref="SdkSceneGlyphs"/>, #3234), among the 256
/// a background cell numbers. Once the setup has set the palette, <see cref="Paint"/>
/// gives them its colors (#3253): then <see cref="TileData"/> holds them in the target's tile format and
/// <see cref="Fonts"/> is what the build report lists. A target that draws the HUD with sprites places the glyphs the HUD
/// can show among its sprite tiles too (#3241), the first of the background's (<see cref="SdkHud.SpriteGlyphs"/>, #4248),
/// in the same order, so such a glyph's sprite tile is its background tile plus one constant.
/// </summary>
public sealed class SdkGlyphTiles
{
    /// <summary>The background tiles a cell numbers on every target.</summary>
    internal const int TileCount = 256;

    private readonly IReadOnlyList<SdkLoadedFont> loaded;
    private readonly string targetName;
    private readonly Dictionary<string, (SdkLoadedFont Font, int FirstTile)> fonts = new(StringComparer.Ordinal);

    /// <summary>
    /// Places <paramref name="loaded"/> from <paramref name="firstTile"/> on, among the first <paramref name="tileCount"/>
    /// tiles of a kind, <paramref name="kind"/> as errors name it, or fails at the first print of the font that passes the
    /// last of them.
    /// </summary>
    public SdkGlyphTiles(IReadOnlyList<SdkLoadedFont> loaded, int firstTile, string targetName, int tileCount = TileCount, string kind = "background")
    {
        this.loaded = loaded;
        this.targetName = targetName;
        FirstTile = firstTile;
        var next = firstTile;
        foreach (var font in loaded)
        {
            if (next + font.Glyphs.Length > tileCount)
            {
                throw Diagnostics.Error(
                    font.At,
                    DiagnosticCodes.ResourceLimitExceeded,
                    $"Font '{font.Name}' loads {font.Glyphs.Length} glyphs from {kind} tile {next}, past the {tileCount} {kind} tiles the {targetName} numbers; {SdkLoadedFont.FewerGlyphs([font])}, or use fewer sprite tiles.");
            }

            fonts[font.Name] = (font, next);
            next += font.Glyphs.Length;
        }
    }

    /// <summary>A program whose setup prints no glyph.</summary>
    public static SdkGlyphTiles None { get; } = new([], 0, string.Empty);

    /// <summary>The background tile of the first glyph.</summary>
    public int FirstTile { get; }

    /// <summary>The glyphs placed, which take the tiles from <see cref="FirstTile"/> on.</summary>
    public int Count => loaded.Sum(font => font.Glyphs.Length);

    /// <summary>The glyphs' tiles, from <see cref="FirstTile"/> on, once painted.</summary>
    public byte[] TileData { get; private set; } = [];

    /// <summary>Each font's loaded glyphs and bytes, as the build report lists them, once painted.</summary>
    public IReadOnlyList<BuildReportFont> Fonts { get; private set; } = [];

    /// <summary>A warning for each font with colors the palette has no room for, once painted.</summary>
    public IReadOnlyList<Diagnostic> Warnings { get; private set; } = [];

    /// <summary>
    /// Places these already-painted glyphs starting at <paramref name="firstTile"/> without re-painting them (#4570).
    /// </summary>
    public SdkGlyphTiles PlacedAt(int firstTile, int tileCount = TileCount, string kind = "background")
    {
        var placed = new SdkGlyphTiles(loaded, firstTile, targetName, tileCount, kind)
        {
            TileData = TileData,
            Fonts = Fonts,
            Warnings = Warnings,
        };
        return placed;
    }

    /// <summary>
    /// Gives the glyphs the colors of <paramref name="palette"/> and returns the colors they write into its entries. A
    /// glyph color that an entry the program set already shows takes it; the others take, through the shared palette
    /// rule (<see cref="PalettePlan"/>), the entries the program left, which keep their colors where no glyph needs them.
    /// A color the palette has no room for shows as the nearest color it holds, and the font or icon whose art holds it
    /// gets a warning, at its declaration. A font of
    /// the run-time prints over scenes (<see cref="SdkGlyphPalette.Shown"/>, #3324) is painted for the palette most of
    /// them show under its prints' cells instead, and gets one more warning naming the scenes whose palette shows a
    /// color it holds otherwise, with those colors.
    /// </summary>
    public IReadOnlyDictionary<int, TargetHardwareColor> Paint(SdkGlyphPalette palette)
    {
        var hardware = palette.HardwarePalette;
        Func<PaletteRgb, int> identity = hardware.Identity;
        Dictionary<int, (PaletteRgb Source, TargetHardwareColor Hardware)> Held(IReadOnlyList<PaletteRgb> colors) => Enumerable.Range(0, colors.Count)
            .Where(entry => ((entry == 0 && !palette.Sprites) || palette.Fixed.Contains(entry)) && !palette.Scenes.Contains(entry))
            .ToDictionary(entry => entry, entry => (colors[entry], hardware.Nearest(colors[entry])));
        var held = Held(palette.Colors);
        var free = Enumerable.Range(1, palette.Colors.Count - 1)
            .Where(entry => !palette.Fixed.Contains(entry) && !palette.Scenes.Contains(entry))
            .ToArray();
        var wanted = Unheld(loaded, held.Values.Select(item => item.Source), identity)
            .GroupBy(color => color)
            .ToDictionary(group => group.Key, group => group.Count());
        var written = new Dictionary<int, TargetHardwareColor>();
        var writtenEntries = new Dictionary<int, (PaletteRgb Source, TargetHardwareColor Hardware)>();
        if (wanted.Count != 0 && free.Length != 0)
        {
            // One palette of entry 0, which a glyph's transparent pixels show as a sprite's do, then the entries left: no
            // wanted color takes entry 0, whose color, when one shows there, is held.
            var profile = new PalettePlanProfile(free.Length + 1, 0, 1, 1, true, false, hardware);
            var plan = PalettePlan.Create(profile, [new PaletteColorSet("glyphs", PaletteKind.Sprite, wanted)]);
            for (var place = 1; place < profile.ColorsPerPalette; place++)
            {
                if (plan.Palettes[0].Entries[place] is { } source && plan.Palettes[0].HardwareColors[place] is { } hw)
                {
                    written[free[place - 1]] = hw;
                    writtenEntries[free[place - 1]] = (source, hw);
                }
            }
        }

        var data = new List<byte>();
        var report = new List<BuildReportFont>();
        var warnings = new List<Diagnostic>();
        foreach (var font in loaded)
        {
            // A font of the run-time prints is painted for the palette most scenes show under its prints' cells, which
            // a target that lists them keeps whole; any other for the palette the setup leaves.
            var scenes = palette.Shown.For(font.Name);
            var shown = (scenes.Count != 0 ? Held(SdkScenePalette.MostShown(scenes, identity)) : held).Concat(writtenEntries).ToArray();
            int? Holding(PaletteRgb color) =>
                shown.Where(pair => pair.Value.Source == color).Select(pair => (int?)pair.Key).FirstOrDefault()
                ?? shown.Where(pair => pair.Value.Hardware.Id == identity(color)).Select(pair => (int?)pair.Key).FirstOrDefault();
            int EntryOf(PaletteRgb color) => Holding(color) ?? shown.MinBy(pair => PaletteColorMetric.DistanceSquared(pair.Value.Hardware.Color, color)).Key;

            var tiles = font.Pixels.SelectMany(pixels => palette.Encode([.. pixels.Select(pixel => pixel is { } color ? (byte)EntryOf(color) : (byte)0)])).ToArray();
            data.AddRange(tiles);
            report.Add(new BuildReportFont(font.Name, font.LoadedCharacters, tiles.Length, fonts[font.Name].FirstTile) { Icons = font.LoadedIcons });
            // Each warning names the asset whose art holds the colors, the font or an icon, at its declaration.
            foreach (var (kind, name, colors) in font.Art)
            {
                var lost = colors.Distinct().Where(color => Holding(color) is null).OrderBy(color => color.Key).ToArray();
                if (lost.Length != 0)
                {
                    warnings.Add(Diagnostics.ResourceWarning(name, DiagnosticCodes.AssetLimitation, LostColors(kind, name, lost, palette)));
                }

                if (scenes.Count != 0)
                {
                    // A color the palette holds shows as itself where its entry shows a color of its identity: over a scene
                    // whose palette holds another there, a run-time print shows it otherwise.
                    var shows = colors.Distinct().Where(color => Holding(color) is not null).ToArray();
                    var over = scenes
                        .Select(scene => (scene.Scene, Changed: shows.Where(color => identity(scene.Colors[EntryOf(color)]) != identity(color)).ToArray()))
                        .Where(scene => scene.Changed.Length != 0)
                        .ToArray();
                    if (over.Length != 0)
                    {
                        warnings.Add(Diagnostics.ResourceWarning(
                            name,
                            DiagnosticCodes.AssetLimitation,
                            OtherColors(kind, name, [.. over.SelectMany(scene => scene.Changed).Distinct().OrderBy(color => color.Key)], [.. over.Select(scene => scene.Scene).Distinct()])));
                    }
                }
            }
        }

        TileData = [.. data];
        Fonts = report;
        // An icon two fonts print, painted alike for both, warns once.
        Warnings = [.. warnings.DistinctBy(warning => (warning.Subject, warning.Message))];
        return written;
    }

    /// <summary>
    /// The pixels of <paramref name="fonts"/> whose color no color of <paramref name="held"/> shows, as
    /// <paramref name="identity"/> tells colors that show alike: those the glyphs need entries of their own for.
    /// </summary>
    public static IEnumerable<PaletteRgb> Unheld(IEnumerable<SdkLoadedFont> fonts, IEnumerable<PaletteRgb> held, Func<PaletteRgb, int> identity)
    {
        var shown = held.Select(identity).ToHashSet();
        return fonts.SelectMany(font => font.OpaquePixels).Where(color => !shown.Contains(identity(color)));
    }

    // The warnings of the art of kind, a font or an icon, called name.
    private string LostColors(string kind, string name, IReadOnlyList<PaletteRgb> lost, SdkGlyphPalette palette)
    {
        var (count, show) = lost.Count == 1 ? ("1 color", "which shows as the nearest color") : ($"{lost.Count} colors", "which show as the nearest colors");
        return $"{Titled(kind)} '{name}' has {count} the {targetName} {(palette.Sprites ? "sprite" : "background")} palette has no room for, {Listed(lost)}, {show} it holds; draw the {kind} in fewer colors or in colors the palette already holds, or supply a .{palette.Variant}.png variant of it.";
    }

    private string OtherColors(string kind, string name, IReadOnlyList<PaletteRgb> changed, IReadOnlyList<string> scenes)
    {
        var (whose, holds) = scenes.Count == 1 ? ("palette", "holds") : ("palettes", "hold");
        return $"{Titled(kind)} '{name}' shows {Listed(changed)} in other colors at run time over {Listed([.. scenes.Select(scene => $"scene '{scene}'")])}, whose {targetName} background {whose} {holds} other colors where the glyphs take theirs; "
            + $"draw the {kind} in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.";
    }

    private static string Titled(string kind) => char.ToUpperInvariant(kind[0]) + kind[1..];

    public static string Listed<T>(IReadOnlyList<T> items) =>
        items.Count == 1 ? $"{items[0]}" : $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}";

    /// <summary>
    /// The cells of <paramref name="step"/> on a screen of <paramref name="screen"/> cells: a glyph shows its tile, and a
    /// blank cell tile 0, which every target keeps blank in a program without a scene.
    /// </summary>
    internal IEnumerable<(int Column, int Row, int Tile)> Cells(SdkStaticSetupStep.PrintText step, Size2D screen)
    {
        var tiles = Tiles(step);
        return SdkTextPrints.Visible(step, screen).Select(cell => (cell.Column, cell.Row, tiles[cell.Index]));
    }

    /// <summary>
    /// The tiles a run-time <paramref name="print"/> copies on a screen of <paramref name="screen"/> cells, one entry for
    /// each run of its constant text between its numbers (#3235), by the cell of the print it copies from: at a constant
    /// position those of its cells the screen shows, in order; at a column or row that is not a constant every
    /// character's, which the run-time placement clips (#3264), or none when no value of them reaches the screen.
    /// </summary>
    public IEnumerable<(int Offset, int[] Tiles)> Copied(SdkStaticSetupStep.PrintText print, Size2D screen)
    {
        if (print is { X: not null, Y: not null })
        {
            var shown = SdkTextPrints.Visible(print, screen).Select(cell => cell.Index).ToHashSet();
            var tiles = Tiles(print);
            return print.Runs()
                .Select(run => Enumerable.Range(run.Offset, run.Glyphs.Length).Where(shown.Contains).ToArray())
                .Where(cells => cells.Length != 0)
                .Select(cells => (cells[0], cells.Select(index => tiles[index]).ToArray()));
        }

        return SdkTextPrints.Reach(print, screen).Any()
            ? print.Runs().Select(run => (run.Offset, Tiles(print)[run.Offset..(run.Offset + run.Glyphs.Length)]))
            : [];
    }

    /// <summary>
    /// The fonts the program's numbers show, each with the tile of each code of a number's cell
    /// (<see cref="SdkStaticSetupStep.PrintNumber"/>): its glyph's, or the blank background's, 0, where it shows none.
    /// </summary>
    public IEnumerable<(string Font, int[] Tiles)> NumberTiles =>
        loaded.Where(font => !font.Codes.IsEmpty).Select(font => (font.Name, font.Codes.Select(glyph => glyph is { } shown ? Tile(font.Name, shown) : 0).ToArray()));

    /// <summary>
    /// A font's trimmed ASCII ROM lookup table for dynamic <c>u8[N]</c> runs (#4211, #4223): <paramref name="Tiles"/>
    /// holds the tiles for <c>[FirstCode .. FirstCode + Count - 1]</c> followed by one trailing <c>BlankTile</c> entry
    /// at index <c>Count</c> that out-of-range bytes clamp to.
    /// </summary>
    public sealed record AsciiTileTable(string Font, int FirstCode, int[] Tiles)
    {
        public int Count => Tiles.Length == 0 ? 0 : Tiles.Length - 1;

        internal int BlankTile => Tiles.Length == 0 ? 0 : Tiles[^1];
    }

    /// <summary>The fonts the program's dynamic <c>u8[N]</c> runs show, each with its trimmed ASCII ROM tile table.</summary>
    public IEnumerable<AsciiTileTable> AsciiTables =>
        loaded
            .Where(font => font.Ascii is { Codes.Length: > 0 })
            .Select(font =>
            {
                var ascii = font.Ascii!;
                var blank = ascii.BlankGlyph is { } space ? Tile(font.Name, space) : 0;
                int[] tiles = [.. ascii.Codes.Select(glyph => glyph is { } shown ? Tile(font.Name, shown) : blank), blank];
                return new AsciiTileTable(font.Name, ascii.FirstCode, tiles);
            });

    /// <summary>The tile of each character of <paramref name="step"/>, in its order, as <see cref="Cells"/> shows it.</summary>
    internal int[] Tiles(SdkStaticSetupStep.PrintText step) =>
        [.. step.Glyphs.Select(glyph => glyph is { } shown ? Tile(step.Font.Handle.Name, shown) : 0)];

    private int Tile(string font, int glyph)
    {
        var (loaded, firstTile) = fonts[font];
        return firstTile + loaded.Place(glyph);
    }
}

/// <summary>
/// The cells the program's run-time Text.Print calls keep in RAM (#3233): in each row of the screen, the cells from the
/// first one of them writes to the last, in reading order, so the cells of one print follow each other and a cell's
/// place among them, its <see cref="Slot"/>, follows from its position, by its row's first (<see cref="Rows"/>), at
/// build time and at run time alike. A print copies its glyphs there and marks them changed, and the frame
/// boundary moves the changed ones into the tilemap writes while they have room, so a print never waits and the store
/// has room for every cell. Each cell takes two bytes, its tile and whether it changed, and the store one more, whether
/// any did. In a program whose page covers the HUD's rows too (<see cref="SdkStaticSetupPlan.CoversHud"/>, #4281) the
/// page's cells at those rows are a copy of the HUD's, right before them (<see cref="PageHudFirst"/>).
/// </summary>
public sealed class SdkKeptCells
{
    /// <summary>The bytes each kept cell takes.</summary>
    public const int CellBytes = 2;

    private SdkKeptCells(IReadOnlyList<(int First, int Count)> spans, Size2D screen, bool placesAtRunTime, SdkHud hud, bool printsUncoveredScene, bool coversHud)
    {
        Screen = screen;
        PlacesAtRunTime = placesAtRunTime;
        PrintsUncoveredScene = printsUncoveredScene;
        // The HUD's rows come after the copy of them that the page keeps, when it does.
        var hudRows = hud.Rows == 0 ? spans.Count : hud.Top;
        var pageHud = coversHud ? spans.Skip(hudRows).Sum(span => span.Count) : 0;
        var slot = 0;
        var rows = new List<(int First, int Count, int Slot)>();
        foreach (var (first, count) in spans)
        {
            slot += rows.Count == hudRows ? pageHud : 0;
            rows.Add((first, count, slot));
            slot += count;
        }

        Rows = rows;
        (int Column, int Row)[] screenCells = [.. rows.SelectMany((span, row) => Enumerable.Range(span.First, span.Count).Select(column => (Column: column, Row: row)))];
        var outside = screenCells.Count(cell => cell.Row < hudRows);
        Cells = [.. screenCells.Take(outside), .. screenCells.Skip(outside).Take(pageHud), .. screenCells.Skip(outside)];
        HudFirst = hud.Rows == 0 ? Cells.Count : rows[hud.Top].Slot;
        PageHudFirst = HudFirst - pageHud;
        HudTop = hud.PlayfieldRows(screen);
        HudWhole = "the HUD's rows whole"
            + (hud.Top + hud.Rows < screen.Height ? " and below them the bottom overscan a television may crop" : "");
    }

    /// <summary>The screen row of the HUD's first row (#1225), the first of the kept cells from <see cref="HudFirst"/>; the screen's rows without a HUD.</summary>
    public int HudTop { get; }

    /// <summary>The screen, in cells, whose cells the prints keep.</summary>
    public Size2D Screen { get; }

    /// <summary>
    /// Whether a print's column or row is not a constant, or a print shows a number (#3235), so it finds its first slot,
    /// or its number's cells, at run time, by its row's entry in <see cref="Rows"/> (#3264).
    /// </summary>
    public bool PlacesAtRunTime { get; }

    /// <summary>
    /// Each row of the screen, from the top: the first kept column, how many follow it, the kept cells being those
    /// from the first to the last a print writes in that row (none for a count of 0), and the slot of the first.
    /// </summary>
    public IReadOnlyList<(int First, int Count, int Slot)> Rows { get; }

    /// <summary>
    /// The slot of the first kept cell in the HUD's area (#3236), its rows and those below them a television may crop
    /// (#3477), to the screen's last, which are kept whole: the kept cells from it to the last are the HUD's, which the
    /// boot marks changed, and whose rows no scene activation writes (#4097, #4121), so the HUD's rows show whole, with
    /// what was last printed and the blank background elsewhere, over every scene. The cell count in a program without a HUD.
    /// </summary>
    public int HudFirst { get; }

    /// <summary>How many of the kept cells are the HUD's, the last (<see cref="HudFirst"/>).</summary>
    public int HudCells => Cells.Count - HudFirst;

    /// <summary>
    /// The slot of the first of the page's cells at the HUD's rows, in a program whose page covers them too (#4281): a
    /// copy of the HUD's cells, the same cells of the same rows in the same order, right before them, so a HUD cell's
    /// copy is <see cref="PageHudCells"/> slots before it. They are cells outside the HUD, of the screen's places at those
    /// rows, which the target puts on its page. <see cref="HudFirst"/> in any other program.
    /// </summary>
    public int PageHudFirst { get; }

    /// <summary>How many of the kept cells are the page's at the HUD's rows (<see cref="PageHudFirst"/>): the HUD's or none.</summary>
    public int PageHudCells => HudFirst - PageHudFirst;

    /// <summary>
    /// Whether any run-time print that reaches cells outside the HUD may run while the scene is uncovered (#4059):
    /// false when every such print is proved to run only on a cover (<see cref="SdkStaticSetupPlan.CoveredPrints"/>).
    /// </summary>
    public bool PrintsUncoveredScene { get; }

    /// <summary>
    /// What the HUD's kept cells (<see cref="HudCells"/>) are, as a build's text names them: the HUD's rows whole, and the
    /// rows below them a television may crop where the target leaves them blank (#3477).
    /// </summary>
    internal string HudWhole { get; }

    /// <summary>What the kept cells are, as the build report's storage names them.</summary>
    public string Description =>
        $"the {Cells.Count} cells the run-time Text.Print calls write, from the first to the last of each row{(HudCells == 0 ? "" : $", and {HudWhole}")}{(PageHudCells == 0 ? "" : ", twice: the HUD's and the page's that covers them")}, "
        + "kept until the frame boundary writes them";

    /// <summary>The kept cells, by screen column and row, in reading order.</summary>
    public IReadOnlyList<(int Column, int Row)> Cells { get; }

    /// <summary>The place among the kept cells of the cell at <paramref name="column"/>, <paramref name="row"/>, a kept cell.</summary>
    public int Slot(int column, int row) =>
        Rows[row] is var span && column >= span.First && column < span.First + span.Count
            ? span.Slot + column - span.First
            : throw new InternalCompilerError($"The run-time text cell {column}, {row} is not kept.");

    /// <summary>
    /// The cells the run-time prints of <paramref name="plan"/> may write on a screen of <paramref name="screen"/> cells
    /// (<see cref="SdkTextPrints.Reach"/>), and in each row those between them, so a cell's slot follows from its row's
    /// first, the HUD's rows whole, and where its HUD's cells start.
    /// </summary>
    internal static SdkKeptCells Of(SdkStaticSetupPlan plan, Size2D screen, IEnumerable<(int Column, int Row)>? initial = null)
    {
        var prints = plan.RuntimePrints;
        // Include setup cells when the first picture goes through the same queue.
        var written = prints.SelectMany(print => SdkTextPrints.Reach(print, screen)).Concat(initial ?? []).ToLookup(cell => cell.Row, cell => cell.Column);
        return new(
            [.. Enumerable.Range(0, screen.Height).Select(row =>
                plan.Hud.Holds(row) ? (0, screen.Width)
                : written[row].Any() ? (written[row].Min(), written[row].Max() - written[row].Min() + 1)
                : (0, 0))],
            screen,
            prints.Any(print => print.X is null || print.Y is null || !print.Numbers.IsEmpty),
            plan.Hud,
            prints.Any(print => !plan.CoveredPrints.Contains(print.Span)
                && SdkTextPrints.Reach(print, screen).Any(cell => !plan.Hud.Holds(cell.Row))),
            plan.CoversHud);
    }

    /// <summary>
    /// The warning for each of <paramref name="prints"/> whose cells on the screen pass the tilemap writes one vertical
    /// blank of the target takes, <paramref name="perFrame"/>: its text shows over that many frames.
    /// </summary>
    internal static IEnumerable<Diagnostic> FrameWarnings(IEnumerable<SdkStaticSetupStep.PrintText> prints, Size2D screen, int perFrame, string targetName)
    {
        foreach (var print in prints)
        {
            var cells = SdkTextPrints.MostCells(print, screen);
            if (cells > perFrame)
            {
                yield return Diagnostics.Warning(
                    print.Span,
                    Portable2DDiagnosticCodes.TextOverFrames,
                    $"{print.InvocationName} writes {cells} cells at run time, and the {targetName} writes {perFrame} a frame, so its text shows over "
                    + $"{(cells + perFrame - 1) / perFrame} frames; print at most {perFrame} cells in a frame, counting every print of that frame, to show them in it.");
            }
        }
    }

    /// <summary>
    /// The warning for each of <paramref name="prints"/> whose column or row is not a constant (#3264): it may write any
    /// cell of <see cref="SdkTextPrints.Reach"/>, which the build keeps and whose changed flags the frame boundary scans,
    /// where a constant position keeps only its own.
    /// </summary>
    internal static IEnumerable<Diagnostic> CostWarnings(IEnumerable<SdkStaticSetupStep.PrintText> prints, Size2D screen)
    {
        foreach (var print in prints.Where(print => (print.X is null || print.Y is null) && SdkTextPrints.Reach(print, screen).Any()))
        {
            var (position, cheaper) = (print.X, print.Y) switch
            {
                (null, null) => ("a column and a row that are not constants", "a constant column and row"),
                (null, _) => ("a column that is not a constant", "a constant column"),
                _ => ("a row that is not a constant", "a constant row"),
            };
            var cells = SdkTextPrints.Reach(print, screen).Count();
            yield return Diagnostics.Warning(
                print.Span,
                DiagnosticCodes.CostlyConstruct,
                $"{print.InvocationName} at {position} may write {cells} cells of the screen, which the build keeps for it in {cells * CellBytes} bytes of RAM "
                + $"and whose changed flags each frame boundary after a print scans; {cheaper} keeps only the {print.Glyphs.Length} cells it writes.");
        }
    }
}

/// <summary>Which cells of the screen a Text.Print writes, and the warning for its cells past the screen's edge (#3232).</summary>
public static class SdkTextPrints
{
    /// <summary>Whether the screen of <paramref name="screen"/> cells shows the cell at <paramref name="column"/>, <paramref name="row"/>.</summary>
    internal static bool Shows(int column, int row, Size2D screen) => column >= 0 && column < screen.Width && row >= 0 && row < screen.Height;

    /// <summary>
    /// The cells of <paramref name="print"/>, at a constant position, the screen of <paramref name="screen"/> cells
    /// shows, left to right, each with the index of its character among the print's glyphs.
    /// </summary>
    public static IEnumerable<(int Column, int Row, int Index)> Visible(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        print is { X: { } column, Y: { } row }
            ? Enumerable.Range(0, print.Glyphs.Length)
                .Select(index => (Column: column + index, Row: row, Index: index))
                .Where(cell => Shows(cell.Column, cell.Row, screen))
            : throw new InternalCompilerError($"{print.InvocationName} has no constant position, so its cells are known only at run time.");

    /// <summary>
    /// The cells of the screen of <paramref name="screen"/> cells that <paramref name="print"/> may write, in reading
    /// order (#3264): in its row, or in every row when its row is not a constant, those of its characters, or every
    /// column when its column is not a constant. At a constant position, the cells it shows.
    /// </summary>
    internal static IEnumerable<(int Column, int Row)> Reach(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        from row in Rows(print, screen)
        from column in Columns(print, screen)
        select (column, row);

    /// <summary>
    /// The cells each font's <paramref name="prints"/> may write on the screen of <paramref name="screen"/> cells
    /// (<see cref="Reach"/>), by font, in the order its prints first reach them (#3324).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(int Column, int Row)>> ReachByFont(IEnumerable<SdkStaticSetupStep.PrintText> prints, Size2D screen) =>
        prints
            .GroupBy(print => print.Font.Handle.Name, StringComparer.Ordinal)
            .ToDictionary(
                font => font.Key,
                IReadOnlyList<(int Column, int Row)> (font) => [.. font.SelectMany(print => Reach(print, screen)).Distinct()],
                StringComparer.Ordinal);

    /// <summary>The most cells one call of <paramref name="print"/> shows on the screen of <paramref name="screen"/> cells.</summary>
    internal static int MostCells(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        Rows(print, screen).Any() ? Math.Min(print.Glyphs.Length, Columns(print, screen).Count()) : 0;

    // The rows of the screen a print may write: its row, or every row when its row is not a constant.
    private static IEnumerable<int> Rows(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        (print.Y is { } y ? [y] : Enumerable.Range(0, screen.Height)).Where(row => Shows(0, row, screen));

    // The columns of the screen a print may write in its row: those of its characters, or every column when its column is
    // not a constant.
    private static IEnumerable<int> Columns(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        (print.X is { } x ? Enumerable.Range(x, print.Glyphs.Length) : Enumerable.Range(0, screen.Width)).Where(column => Shows(column, 0, screen));

    /// <summary>
    /// The warning for each print of <paramref name="steps"/> at a constant position whose cells pass the edge of the
    /// target's screen, and for each at a column or row that is not a constant that no value of them brings onto it
    /// (#3264); which cells of another print at such a position show is known only at run time.
    /// </summary>
    internal static IEnumerable<Diagnostic> ClipWarnings(IEnumerable<SdkStaticSetupStep> steps, Size2D screen, string targetName)
    {
        foreach (var step in steps.OfType<SdkStaticSetupStep.PrintText>().Where(print => print is { X: not null, Y: not null } || !Reach(print, screen).Any()))
        {
            var length = step.Glyphs.Length;
            var hidden = length - (step is { X: not null, Y: not null } ? Visible(step, screen).Count() : 0);
            if (hidden != 0)
            {
                yield return Diagnostics.Warning(
                    step.Span,
                    Portable2DDiagnosticCodes.TextClipped,
                    $"{step.InvocationName} writes {length} {(length == 1 ? "cell" : "cells")} from {(step.X is { } x ? $"column {x}" : "a column that is not a constant")} "
                    + $"of {(step.Y is { } y ? $"row {y}" : "a row that is not a constant")}, past the {targetName} screen's "
                    + $"{screen.Width} columns and {screen.Height} rows, so {hidden} of them {(hidden == 1 ? "does" : "do")} not show; move the text or shorten it.");
            }
        }
    }

    /// <summary>
    /// The warning for each print of <paramref name="steps"/>, drawn with the setup or at run time, that may write outside
    /// the <paramref name="hud"/>'s rows, at a constant row of it or a row that is not a constant, where the
    /// <paramref name="camera"/> scrolls the map and the program never covers the scene (<paramref name="coversScene"/>):
    /// the print writes the background the camera scrolls, so its text does not stay at the screen cell it names
    /// (#4014). Whether a print of a program that covers the scene runs while it is covered, on the page at its screen
    /// cells, is known only at run time.
    /// </summary>
    internal static IEnumerable<Diagnostic> ScrollWarnings(
        IEnumerable<SdkStaticSetupStep> steps,
        SdkHud hud,
        SdkCameraStreamingFeatures camera,
        bool coversScene)
    {
        var (across, down) = (camera.StreamsColumns, camera.StreamsRows);
        var moves = across && down ? "horizontally and vertically" : across ? "horizontally" : "vertically";
        var edges = across && down ? "columns and rows" : across ? "columns" : "rows";
        return steps.OfType<SdkStaticSetupStep.PrintText>()
            .Where(print => camera.Scrolls && !coversScene && !(print.Y is { } y && hud.Holds(y)))
            .Select(print => Diagnostics.Warning(
                print.Span,
                Portable2DDiagnosticCodes.TextScrolled,
                $"{print.InvocationName} writes the background, which this camera scrolls {moves}, so the text does not stay at the screen cell it names: "
                + $"it moves with the scene, may show cut, off the screen or not at all, and the camera's next {edges} write over it. "
                + "Show text over a scrolling scene in a box, Scene.Cover(rows), in the HUD, Hud.Print, or with sprites."));
    }
}
