namespace RetroSharp.Sdk.Portable2D;

using System.Collections.Concurrent;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>An opaque RGB color taken from resource art.</summary>
public readonly record struct PaletteRgb(byte R, byte G, byte B)
{
    public int Key => (R << 16) | (G << 8) | B;

    public static PaletteRgb FromKey(int key) => new((byte)(key >> 16), (byte)(key >> 8), (byte)key);

    public int Luminance => ((R * 299) + (G * 587) + (B * 114)) / 1000;

    public override string ToString() => $"#{Key:X6}";
}

/// <summary>One color a target's hardware palette can display.</summary>
public readonly record struct TargetHardwareColor(int Id, PaletteRgb Color);

/// <summary>
/// Perceptual color distance and lightness in CIELAB (D65) using CIEDE2000 (kL = kC = kH = 1).
/// Shared by every target for choosing the nearest hardware color, measuring palette quantization
/// error, and preserving ramp luminance order.
/// </summary>
public static class PaletteColorMetric
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;
    private const double Pow25To7 = 6_103_515_625.0; // 25^7

    private static readonly double[] LinearChannel = Enumerable.Range(0, 256)
        .Select(value =>
        {
            var s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        })
        .ToArray();

    internal readonly record struct CieLab(double L, double A, double B);

    // A color at or below this CIELAB chroma (C*ab) counts as gray (#4156).
    private const double GrayChroma = 10.0;

    private static double Chroma(CieLab lab) => Math.Sqrt((lab.A * lab.A) + (lab.B * lab.B));

    internal static bool IsGray(CieLab lab) => Chroma(lab) <= GrayChroma;

    /// <summary>Squared CIEDE2000 perceptual distance between two sRGB colors.</summary>
    public static double DistanceSquared(PaletteRgb left, PaletteRgb right) =>
        left == right ? 0.0 : DistanceSquared(ToLab(left), ToLab(right));

    internal static CieLab ToLab(PaletteRgb color)
    {
        var r = LinearChannel[color.R];
        var g = LinearChannel[color.G];
        var b = LinearChannel[color.B];
        var x = ((0.4124564 * r) + (0.3575761 * g) + (0.1804375 * b)) / 0.95047;
        var y = (0.2126729 * r) + (0.7151522 * g) + (0.0721750 * b);
        var z = ((0.0193339 * r) + (0.1191920 * g) + (0.9503041 * b)) / 1.08883;
        var fx = LabTransfer(x);
        var fy = LabTransfer(y);
        var fz = LabTransfer(z);
        return new((116.0 * fy) - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
    }

    // Exact CIEDE2000 squared distance. Since |R_T| < 2, tC^2 + tH^2 + R_T * tC * tH >= 0, so
    // (dL' / S_L)^2 is an exact lower bound that prunes distant candidates before trigonometry.
    internal static double DistanceSquared(CieLab left, CieLab right, double upperBound = double.PositiveInfinity)
    {
        var dLp = right.L - left.L;
        var lpBar = 0.5 * (left.L + right.L);
        var lp50Sq = (lpBar - 50.0) * (lpBar - 50.0);
        var sL = 1.0 + ((0.015 * lp50Sq) / Math.Sqrt(20.0 + lp50Sq));
        var tL = dLp / sL;
        var tLSq = tL * tL;
        if (tLSq >= upperBound)
        {
            return tLSq;
        }

        var c1 = Math.Sqrt((left.A * left.A) + (left.B * left.B));
        var c2 = Math.Sqrt((right.A * right.A) + (right.B * right.B));
        var cBar = 0.5 * (c1 + c2);
        var cBar3 = cBar * cBar * cBar;
        var cBar7 = cBar3 * cBar3 * cBar;
        var g = 0.5 * (1.0 - Math.Sqrt(cBar7 / (cBar7 + Pow25To7)));

        var a1p = (1.0 + g) * left.A;
        var a2p = (1.0 + g) * right.A;
        var c1p = Math.Sqrt((a1p * a1p) + (left.B * left.B));
        var c2p = Math.Sqrt((a2p * a2p) + (right.B * right.B));
        var c1p2p = c1p * c2p;

        var h1p = c1p == 0.0 ? 0.0 : PositiveDegrees(Math.Atan2(left.B, a1p) * RadToDeg);
        var h2p = c2p == 0.0 ? 0.0 : PositiveDegrees(Math.Atan2(right.B, a2p) * RadToDeg);

        var dCp = c2p - c1p;
        double dhp;
        if (c1p2p == 0.0)
        {
            dhp = 0.0;
        }
        else
        {
            var diff = h2p - h1p;
            dhp = Math.Abs(diff) <= 180.0 ? diff : diff > 180.0 ? diff - 360.0 : diff + 360.0;
        }

        var dHp = 2.0 * Math.Sqrt(c1p2p) * Math.Sin(0.5 * dhp * DegToRad);
        var cpBar = 0.5 * (c1p + c2p);
        double hpBar;
        if (c1p2p == 0.0)
        {
            hpBar = h1p + h2p;
        }
        else if (Math.Abs(h1p - h2p) <= 180.0)
        {
            hpBar = 0.5 * (h1p + h2p);
        }
        else
        {
            hpBar = h1p + h2p < 360.0 ? 0.5 * (h1p + h2p + 360.0) : 0.5 * (h1p + h2p - 360.0);
        }

        var t = 1.0
            - (0.17 * Math.Cos((hpBar - 30.0) * DegToRad))
            + (0.24 * Math.Cos((2.0 * hpBar) * DegToRad))
            + (0.32 * Math.Cos(((3.0 * hpBar) + 6.0) * DegToRad))
            - (0.20 * Math.Cos(((4.0 * hpBar) - 63.0) * DegToRad));
        var thetaRatio = (hpBar - 275.0) / 25.0;
        var dTheta = 30.0 * Math.Exp(-(thetaRatio * thetaRatio));
        var cpBar3 = cpBar * cpBar * cpBar;
        var cpBar7 = cpBar3 * cpBar3 * cpBar;
        var rC = 2.0 * Math.Sqrt(cpBar7 / (cpBar7 + Pow25To7));
        var sC = 1.0 + (0.045 * cpBar);
        var sH = 1.0 + (0.015 * cpBar * t);
        var rT = -Math.Sin(2.0 * dTheta * DegToRad) * rC;

        var tC = dCp / sC;
        var tH = dHp / sH;
        var result = tLSq + (tC * tC) + (tH * tH) + (rT * tC * tH);
        return result < 0.0 ? 0.0 : result;
    }

    private static double LabTransfer(double value) =>
        value > 0.008856451679035631 ? Math.Cbrt(value) : (7.787037037037037 * value) + (16.0 / 116.0);

    private static double PositiveDegrees(double degrees) => degrees < 0.0 ? degrees + 360.0 : degrees;
}

/// <summary>
/// The fixed set of colors a target's hardware can display. Targets declare only this table;
/// <see cref="PalettePlan"/> chooses nearest hardware colors and separates colliding ramp tones
/// with the shared perceptual metric (<see cref="PaletteColorMetric"/>).
/// </summary>
public sealed class TargetColorPalette
{
    private readonly Entry[] entries;
    private readonly Dictionary<int, Entry> byId;
    private readonly ConcurrentDictionary<PaletteRgb, TargetHardwareColor> nearestCache = new();

    public TargetColorPalette(IReadOnlyList<TargetHardwareColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count == 0)
        {
            throw new InternalCompilerError("A target color palette must declare at least one displayable color.");
        }

        // Visually identical hardware slots collapse to their lowest Id so ramp separation never
        // mistakes two equal-RGB hardware slots for distinct visible tones.
        entries = colors
            .OrderBy(color => color.Id)
            .DistinctBy(color => color.Color.Key)
            .Select(color => new Entry(color, PaletteColorMetric.ToLab(color.Color)))
            .ToArray();
        byId = entries.ToDictionary(entry => entry.Hardware.Id);
        Grays = entries.All(entry => PaletteColorMetric.IsGray(entry.Lab));
    }

    /// <summary>Whether every hardware color is a gray (<see cref="PaletteColorMetric"/>), as on the Game Boy.</summary>
    public bool Grays { get; }

    /// <summary>Game Boy's four fixed gray shades, lightest first (0..3).</summary>
    public static TargetColorPalette Grayscale4 { get; } = new(
    [
        new(0, new(0xFF, 0xFF, 0xFF)),
        new(1, new(0xAA, 0xAA, 0xAA)),
        new(2, new(0x55, 0x55, 0x55)),
        new(3, new(0x00, 0x00, 0x00)),
    ]);

    /// <summary>Master System's 64 RGB222 colors, identity %RRGGBB.</summary>
    public static TargetColorPalette Rgb222 { get; } = new(BuildChannelCube(levels: 4, scale: 85, shift: 2));

    /// <summary>Mega Drive’s 512 RGB333 colors, identity %RRRGGGBBB.</summary>
    public static TargetColorPalette Rgb333 { get; } = new(BuildChannelCube(8, 255.0 / 7, 3));

    /// <summary>Game Gear's 4096 RGB444 colors, identity 0xRGB.</summary>
    public static TargetColorPalette Rgb444 { get; } = new(BuildChannelCube(levels: 16, scale: 17, shift: 4));

    public static TargetColorPalette For(TargetColorSpace colorSpace) => colorSpace switch
    {
        TargetColorSpace.Grayscale4 => Grayscale4,
        TargetColorSpace.Rgb222 => Rgb222,
        TargetColorSpace.Rgb333 => Rgb333,
        TargetColorSpace.Rgb444 => Rgb444,
        _ => throw new InternalCompilerError(
            $"Color space {colorSpace} needs the target's own hardware color table to build a palette plan."),
    };

    /// <summary>The perceptually nearest hardware color (ties break by lowest Id).</summary>
    public TargetHardwareColor Nearest(PaletteRgb color) =>
        nearestCache.GetOrAdd(color, FindNearest);

    /// <summary>Hardware identity of <paramref name="color"/> under the shared perceptual metric.</summary>
    public int Identity(PaletteRgb color) => Nearest(color).Id;

    internal PaletteColorMetric.CieLab LabOf(int id) => byId[id].Lab;

    /// <summary>The distinct displayable colors, by Id.</summary>
    public IEnumerable<TargetHardwareColor> Colors => entries.Select(entry => entry.Hardware);

    private TargetHardwareColor FindNearest(PaletteRgb color)
    {
        var lab = PaletteColorMetric.ToLab(color);
        var bestDistance = double.PositiveInfinity;
        var best = entries[0].Hardware;
        foreach (var entry in entries)
        {
            if (entry.Hardware.Color == color)
            {
                return entry.Hardware;
            }

            var distance = PaletteColorMetric.DistanceSquared(lab, entry.Lab, bestDistance);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = entry.Hardware;
            }
        }

        return best;
    }

    private static TargetHardwareColor[] BuildChannelCube(int levels, double scale, int shift)
    {
        var colors = new TargetHardwareColor[levels * levels * levels];
        var index = 0;
        for (var r = 0; r < levels; r++)
        {
            for (var g = 0; g < levels; g++)
            {
                for (var b = 0; b < levels; b++)
                {
                    var id = (r << (2 * shift)) | (g << shift) | b;
                    colors[index++] = new(id, new((byte)Math.Round(r * scale), (byte)Math.Round(g * scale), (byte)Math.Round(b * scale)));
                }
            }
        }

        return colors;
    }

    private readonly record struct Entry(TargetHardwareColor Hardware, PaletteColorMetric.CieLab Lab);
}

/// <summary>
/// The opaque colors one resource unit needs from a single palette choice: a background tile, or a
/// sprite asset. <see cref="Weight"/> scales its pixel counts, for example by how often a tile is
/// placed.
/// </summary>
public sealed record PaletteColorSet(
    string Id,
    PaletteKind Kind,
    IReadOnlyDictionary<PaletteRgb, int> Colors,
    int Weight = 1,
    int MaxPalettes = 1)
{
    /// <summary>
    /// The hardware palette that keeps the set's colors (#3478), such as a HUD font's, which the target shows in it: they
    /// take its first free entries, most used first, before every other set of its kind packs around them, and when those
    /// no longer fit, the others merge the shades that cost least. Its most used colors, up to the palette's capacity, are
    /// kept; the shared background color stays the other sets'. Null for a set that takes any palette, as most do. Only a
    /// packed layout keeps one.
    /// </summary>
    public int? Palette { get; init; }
}

/// <summary>
/// For <see cref="PaletteEntryLayout.RelativeRamp"/>: the opaque entry (0 = first of
/// <paramref name="opaqueEntries"/>) a one-color set uses.
/// </summary>
public delegate int PaletteSingleColorRampEntry(PaletteRgb color, int opaqueEntries);

/// <summary>Ready-made rules for where a one-color set goes on a relative ramp.</summary>
public static class PaletteSingleColorRamp
{
    /// <summary>
    /// The opaque entry is the number of luminance thresholds, in descending order, that the color is
    /// below: for thresholds 192 and 96, a light color takes the first entry and a dark one the third.
    /// </summary>
    public static PaletteSingleColorRampEntry Thresholds(params int[] descendingLuminance) =>
        (color, _) => descendingLuminance.Count(threshold => color.Luminance < threshold);
}

/// <summary>How a kind's colors take palette entries.</summary>
public enum PaletteEntryLayout
{
    /// <summary>
    /// Compatible sets share packed palettes. A packed palette lists its colors by ascending identity;
    /// a palette chosen by quantization keeps its source set's most used colors in order.
    /// </summary>
    Packed,

    /// <summary>
    /// The entry is the color's identity, for fixed ramps such as four gray shades; nothing is packed.
    /// </summary>
    Identity,

    /// <summary>
    /// A set limited to one palette spreads over its opaque entries by relative luminance: the
    /// lightest color takes the first entry, the darkest the last, and the rest the entries between
    /// them. A set allowed several palettes splits its most used colors into palette-sized chunks,
    /// and each chunk takes consecutive entries lightest first. A one-color palette uses
    /// <see cref="PalettePlanProfile.SingleColorRampEntry"/>.
    /// </summary>
    RelativeRamp,
}

/// <summary>
/// The hardware palette layout a plan fills, derived from <see cref="TargetColorCapabilities"/>.
/// <see cref="HardwarePalette"/> declares the target's displayable colors; <see cref="PalettePlan"/>
/// matches art RGB to them with the shared perceptual rule (<see cref="PaletteColorMetric"/>) and
/// separates colliding ramp tones into free entries.
/// </summary>
public sealed record PalettePlanProfile(
    int ColorsPerPalette,
    int TransparentIndex,
    int BackgroundPalettes,
    int SpritePalettes,
    bool SpritesShareBackgroundPalettes,
    bool BackgroundPalettesShareFirstColor,
    TargetColorPalette HardwarePalette)
{
    public PaletteEntryLayout BackgroundLayout { get; init; } = PaletteEntryLayout.Packed;

    public PaletteEntryLayout SpriteLayout { get; init; } = PaletteEntryLayout.Packed;

    /// <summary>
    /// For <see cref="PaletteEntryLayout.Packed"/>: whether a set's colors that share an identity count
    /// as one color (the default) or each distinct RGB counts, as the NES background derivation does.
    /// </summary>
    public bool CountDistinctRgbColors { get; init; }

    /// <summary>
    /// For <see cref="PaletteEntryLayout.RelativeRamp"/>: where a one-color set goes. By default the
    /// ramp splits luminance into equal bands, lightest first.
    /// </summary>
    public PaletteSingleColorRampEntry? SingleColorRampEntry { get; init; }

    /// <summary>
    /// The entries each hardware palette holds, in plan order, when the palettes differ (#4157): its first ones, and
    /// none past them. Null when every palette holds <see cref="ColorsPerPalette"/>, which is then the most any holds.
    /// </summary>
    public IReadOnlyList<int>? PaletteEntries { get; init; }

    /// <summary>The entries hardware palette <paramref name="index"/> holds.</summary>
    public int EntriesOf(int index) => PaletteEntries?[index] ?? ColorsPerPalette;

    public PaletteEntryLayout LayoutFor(PaletteKind kind) =>
        kind == PaletteKind.Background ? BackgroundLayout : SpriteLayout;

    public static PalettePlanProfile From(TargetColorCapabilities color, TargetColorPalette? hardwarePalette = null) =>
        new(
            color.ColorsPerPalette,
            color.SpriteTransparentIndex,
            color.BackgroundPalettes,
            color.SpritePalettes,
            color.SpritesShareBackgroundPalettes,
            color.BackgroundPalettesShareFirstColor,
            hardwarePalette ?? TargetColorPalette.For(color.ColorSpace));

    /// <summary>Rejects layouts the planner cannot represent.</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(HardwarePalette);
        if (ColorsPerPalette < 2 || BackgroundPalettes < 1 || SpritePalettes < 0
            || TransparentIndex < 0 || TransparentIndex >= ColorsPerPalette)
        {
            throw new InternalCompilerError("A palette plan profile needs at least one background palette of two or more colors and a transparent index inside the palette.");
        }

        if (PaletteEntries is { } entries
            && (entries.Count != HardwarePalettes || entries.Any(count => count < 2 || count > ColorsPerPalette)))
        {
            throw new InternalCompilerError("A palette plan profile's palette sizes name each hardware palette, with two to ColorsPerPalette entries.");
        }

        if (SpritesShareBackgroundPalettes && SpritePalettes > BackgroundPalettes)
        {
            throw new InternalCompilerError("Sprites cannot share more palettes than the background has.");
        }

        if (SpritesShareBackgroundPalettes && BackgroundPalettesShareFirstColor && TransparentIndex == 0)
        {
            throw new InternalCompilerError("A palette shared by sprites cannot also show the common background color at its transparent entry.");
        }

        if (SpritesShareBackgroundPalettes && (BackgroundLayout != PaletteEntryLayout.Packed || SpriteLayout != PaletteEntryLayout.Packed))
        {
            throw new InternalCompilerError("Palettes shared by sprites and background need the packed layout.");
        }
    }

    /// <summary>Hardware palettes in plan order: background palettes, then any sprite-only palettes.</summary>
    public int HardwarePalettes => SpritesShareBackgroundPalettes ? BackgroundPalettes : BackgroundPalettes + SpritePalettes;

    public IReadOnlyList<int> PaletteIndexes(PaletteKind kind) => kind switch
    {
        PaletteKind.Background => Enumerable.Range(0, BackgroundPalettes).ToArray(),
        PaletteKind.Sprite => SpritesShareBackgroundPalettes
            ? Enumerable.Range(BackgroundPalettes - SpritePalettes, SpritePalettes).ToArray()
            : Enumerable.Range(BackgroundPalettes, SpritePalettes).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

/// <summary>Where a set's color lands: a hardware palette and an entry inside it.</summary>
public readonly record struct PaletteEntryRef(int Palette, int Entry);

/// <summary>Two colors whose pixels touch where the art is shown, in either order.</summary>
public readonly record struct PaletteContact(PaletteRgb First, PaletteRgb Second);

/// <summary>The palettes one color set uses and the entry each of its colors maps to.</summary>
public sealed class PaletteSetAssignment
{
    private readonly Func<PaletteRgb, PaletteEntryRef> resolve;

    internal PaletteSetAssignment(
        string setId,
        IReadOnlyList<int> palettes,
        IEnumerable<PaletteRgb> colors,
        Func<PaletteRgb, PaletteEntryRef> resolve,
        IReadOnlyList<PlannedPalette>? ownPalettes = null)
    {
        SetId = setId;
        Palettes = palettes;
        this.resolve = resolve;
        Colors = colors.Distinct().OrderBy(color => color.Key).ToDictionary(color => color, resolve);
        OwnPalettes = ownPalettes ?? [];
    }

    /// <summary>
    /// For a relative ramp, the palettes this set would need on its own, in <see cref="Palettes"/>
    /// order: each entry holds the color that represents it, for a target that derives a palette per
    /// resource.
    /// </summary>
    public IReadOnlyList<PlannedPalette> OwnPalettes { get; }

    public string SetId { get; }

    public IReadOnlyList<int> Palettes { get; }

    /// <summary>The entry of each color of the set.</summary>
    public IReadOnlyDictionary<PaletteRgb, PaletteEntryRef> Colors { get; }

    /// <summary>
    /// The entry any color maps to in this set's palettes, such as a downscaled pixel the set did not
    /// list. Packed palettes take an exact source match or an entry with the same identity first,
    /// otherwise the perceptually nearest entry; the identity layout takes the resolved identity entry;
    /// a relative ramp maps only its own colors.
    /// </summary>
    public PaletteEntryRef EntryFor(PaletteRgb color) => Colors.TryGetValue(color, out var entry) ? entry : resolve(color);
}

/// <summary>
/// One hardware palette: <see cref="Entries"/> has one slot per entry; null marks a transparent or
/// unused entry. <see cref="HardwareColors"/> holds the resolved hardware color of each non-null
/// entry (including any ramp separation).
/// </summary>
public sealed record PlannedPalette(
    int Index,
    IReadOnlyList<PaletteRgb?> Entries,
    IReadOnlyList<TargetHardwareColor?> HardwareColors);

/// <summary>Colors of the art that one hardware color shows (<see cref="PalettePlan.Merges"/>).</summary>
public sealed record PaletteMerge(PaletteRgb Shown, IReadOnlyList<PaletteRgb> Colors);

public enum PalettePlanDiagnosticKind
{
    /// <summary>One set uses more colors than its palettes hold; the ones it does not keep map to the nearest kept color.</summary>
    SetColorsQuantized,

    /// <summary>The sets of one kind need more palettes than the target has; colors are quantized to fit.</summary>
    PalettesExceeded,

    /// <summary>
    /// The packing search stopped at its budget without proving the sets cannot share the palettes;
    /// colors are quantized to fit.
    /// </summary>
    PackingAbandoned,
}

/// <summary>
/// A quantization the plan made. Targets decide whether it is a warning or, for their own art
/// contract, an error.
/// </summary>
public sealed record PalettePlanDiagnostic(
    PalettePlanDiagnosticKind Kind,
    PaletteKind PaletteKind,
    string? SetId,
    string Message);

/// <summary>
/// The target-neutral palette decisions for a set of resources: which colors go into which hardware
/// palette and which entry each source color uses. Targets project the entries onto their hardware
/// color format; the plan emits no target bytes.
/// </summary>
public sealed record PalettePlan(
    IReadOnlyList<PlannedPalette> Palettes,
    IReadOnlyDictionary<string, PaletteSetAssignment> Assignments,
    IReadOnlyList<PalettePlanDiagnostic> Diagnostics)
{
    public static PaletteRgb? MostUsedBackground(IEnumerable<PaletteColorSet> sets) =>
        PalettePlanner.BackgroundByUse(sets).FirstOrDefault();

    /// <summary>The color every background palette shows at entry 0, when the target shares one.</summary>
    public PaletteRgb? SharedBackgroundColor { get; init; }

    /// <param name="forcedSharedBackgroundColor">
    /// The common background color chosen by the author, for example a map's background color. A
    /// forced color claims every source color with its identity; a derived one only its exact RGB.
    /// </param>
    /// <param name="unsharedIdentities">
    /// The color identities a derived shared background color avoids while the sets offer another, such as the colors a
    /// font prints in over the palette's cells (#3992); a forced color is kept whatever its identity.
    /// </param>
    /// <param name="contacts">
    /// The colors whose pixels touch where the art is shown, inside a set or across two sets side by side, such as a tile
    /// and the map's background color around it. Every layout keeps the tones of a contact apart as it keeps a set's
    /// (<c>ResolveRamps</c>, <c>PlanIdentityTones</c>).
    /// </param>
    public static PalettePlan Create(
        PalettePlanProfile profile,
        IReadOnlyList<PaletteColorSet> sets,
        PaletteRgb? forcedSharedBackgroundColor = null,
        IReadOnlySet<int>? unsharedIdentities = null,
        IReadOnlyCollection<PaletteContact>? contacts = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(sets);
        profile.Validate();
        var unshared = unsharedIdentities ?? new HashSet<int>();
        var touching = contacts ?? [];
        var plan = new PalettePlanner(profile, sets, forcedSharedBackgroundColor, unshared, keepsLightnessRange: false, touching).Plan();
        if (plan.Diagnostics.All(diagnostic => diagnostic.Kind != PalettePlanDiagnosticKind.SetColorsQuantized))
        {
            return plan with { Contacts = touching };
        }

        // A set with more colors than its palettes hold keeps its most used ones, or else its darkest and lightest, then
        // those its kind uses most, which keep a tile's black outline where it uses a dark tone more (#4088): the plan
        // that shows the art closer wins, the most used among equals.
        var ranged = new PalettePlanner(profile, sets, forcedSharedBackgroundColor, unshared, keepsLightnessRange: true, touching).Plan();
        return (ranged.Error(sets) < plan.Error(sets) ? ranged : plan) with { Contacts = touching };
    }

    /// <summary>The colors whose pixels touch, which the plan kept apart as it keeps a set's (<see cref="Create"/>).</summary>
    public IReadOnlyCollection<PaletteContact> Contacts { get; init; } = [];

    /// <summary>
    /// The pixel-weighted squared perceptual distance from every color of <paramref name="sets"/> to the hardware color
    /// it shows: the planner's SetError over the final assignment rather than each set's nearest candidate. Of two plans
    /// of the same art, the lower one shows it closer.
    /// </summary>
    public double Error(IReadOnlyList<PaletteColorSet> sets) =>
        sets.Sum(set => set.Weight * AssignmentFor(set.Id).Colors.Sum(pair =>
            Palettes[pair.Value.Palette].HardwareColors[pair.Value.Entry] is { } shown
                ? set.Colors[pair.Key] * PaletteColorMetric.DistanceSquared(pair.Key, shown.Color)
                : 0.0));

    /// <summary>
    /// The tones the plan merged (#4156): each hardware color that shows two colors at least <see cref="NoticeableContrast"/>
    /// apart, both of one set or the two of a contact (#4160), with every such color it shows. A target names them in a
    /// warning. A set the plan quantized is left out: its <see cref="Diagnostics"/> already say why its tones merge. A
    /// contact names colors, not sets, so each of its colors counts with every hardware color the other sets show it as,
    /// and the <see cref="SharedBackgroundColor"/> with the color entry 0 shows.
    /// </summary>
    public IReadOnlyList<PaletteMerge> Merges(IEnumerable<PaletteColorSet> sets)
    {
        var merged = new Dictionary<PaletteRgb, SortedSet<int>>();
        var shownAs = new Dictionary<PaletteRgb, HashSet<PaletteRgb>>();
        void Merge(PaletteRgb first, PaletteRgb second, PaletteRgb shown)
        {
            if (PaletteColorMetric.DistanceSquared(first, second) >= NoticeableContrast * NoticeableContrast)
            {
                var into = merged.TryGetValue(shown, out var existing) ? existing : merged[shown] = [];
                into.Add(first.Key);
                into.Add(second.Key);
            }
        }

        foreach (var set in sets.Where(set => !Diagnostics.Any(diagnostic => diagnostic.PaletteKind == set.Kind && (diagnostic.SetId ?? set.Id) == set.Id)))
        {
            var shown = AssignmentFor(set.Id).Colors
                .Where(pair => set.Colors.ContainsKey(pair.Key))
                .Select(pair => (Color: pair.Key, Shown: Palettes[pair.Value.Palette].HardwareColors[pair.Value.Entry]?.Color))
                .Where(pair => pair.Shown is not null)
                .GroupBy(pair => pair.Shown!.Value);
            foreach (var group in shown)
            {
                var colors = group.Select(pair => pair.Color).ToArray();
                for (var a = 0; a < colors.Length; a++)
                {
                    (shownAs.TryGetValue(colors[a], out var known) ? known : shownAs[colors[a]] = []).Add(group.Key);
                    for (var b = a + 1; b < colors.Length; b++)
                    {
                        Merge(colors[a], colors[b], group.Key);
                    }
                }
            }
        }

        // The shared background color, which a contact pairs with a tile beside an empty cell, shows entry 0's color.
        if (SharedBackgroundColor is { } background)
        {
            foreach (var palette in Palettes.Where(palette => palette.Entries.Count != 0 && palette.Entries[0] == background))
            {
                if (palette.HardwareColors[0] is { } shown)
                {
                    (shownAs.TryGetValue(background, out var known) ? known : shownAs[background] = []).Add(shown.Color);
                }
            }
        }

        foreach (var contact in Contacts)
        {
            if (shownAs.TryGetValue(contact.First, out var first) && shownAs.TryGetValue(contact.Second, out var second))
            {
                foreach (var shown in first.Intersect(second))
                {
                    Merge(contact.First, contact.Second, shown);
                }
            }
        }

        return merged
            .OrderBy(pair => pair.Key.Key)
            .Select(pair => new PaletteMerge(pair.Key, pair.Value.Select(PaletteRgb.FromKey).ToArray()))
            .ToArray();
    }

    /// <summary>
    /// The ΔE00 under which two colors of a set count as one tone, such as capture noise (2.7 between black and #070000).
    /// </summary>
    public const double NoticeableContrast = 3.0;

    public PaletteSetAssignment AssignmentFor(string setId) =>
        Assignments.TryGetValue(setId, out var assignment)
            ? assignment
            : throw new InternalCompilerError($"Palette plan has no assignment for '{setId}'.");
}

// The packed layout generalizes the NES background derivation: each set offers its most used
// colors as a candidate palette, candidates whose identities fit together share a hardware palette,
// and when they cannot all fit, palettes are chosen greedily by the weighted perceptual color error
// they save. When the profile declares a hardware palette and a subpalette has room, distinct source
// tones that collide onto one hardware color are separated while preserving perceptual lightness order.
internal sealed class PalettePlanner
{
    // Exhaustive packing explores at most this many placements before falling back to first-fit.
    private const int SearchBudget = 20_000;

    // Structure before accuracy (#4156): what two tones shown on one hardware color lose, against the distortion a tone
    // takes to keep them apart. A merged contrast weighs StructureWeight times its ΔE00, so a tone takes a color up to
    // that many times the contrast it keeps further from the art; but never more than MaxStructureStep beyond the
    // contrast itself, so a ramp's step stays bounded. The tree's rings of Emberwick's overworld, 5.5 apart, need their
    // lighter ring 12.8 further from the art on the Master System (2.3 times their contrast); capture noise, 2.7 apart
    // and 19 from the next shade, stays merged.
    private const double StructureWeight = 3.0;
    private const double MaxStructureStep = 15.0;

    // A hue family (#4156): a chromatic color keeps hues within MaxHueShift degrees of its own; a gray
    // (PaletteColorMetric.IsGray) a chromatic color takes only when its nearest is gray too.
    private const double MaxHueShift = 30.0;

    private readonly PalettePlanProfile profile;
    private readonly IReadOnlyList<PaletteColorSet> sets;
    private readonly PaletteRgb? sharedColor;
    private readonly TargetHardwareColor? sharedHardware;
    private readonly PaletteRgb? forcedBackdropColor;
    private readonly IReadOnlyCollection<PaletteContact> contacts;
    private readonly bool keepsLightnessRange;
    private readonly bool sharedColorForced;
    private readonly List<PalettePlanDiagnostic> diagnostics = [];
    private readonly Dictionary<PaletteKind, PaletteSlot[]> slotsByKind = [];
    private readonly PaletteSlot[] palettes;

    public PalettePlanner(
        PalettePlanProfile profile,
        IReadOnlyList<PaletteColorSet> sets,
        PaletteRgb? forcedSharedColor,
        IReadOnlySet<int> unsharedIdentities,
        bool keepsLightnessRange,
        IReadOnlyCollection<PaletteContact> contacts)
    {
        this.profile = profile;
        this.contacts = contacts;
        this.keepsLightnessRange = keepsLightnessRange;
        forcedBackdropColor = forcedSharedColor;
        this.sets = sets
            .OrderBy(set => set.Kind)
            .ThenBy(set => set.Id, StringComparer.Ordinal)
            .ToArray();
        var duplicate = this.sets.GroupBy(set => set.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InternalCompilerError($"Palette plan received color set '{duplicate.Key}' more than once.");
        }

        foreach (var set in this.sets)
        {
            if (set.Weight < 1 || set.MaxPalettes < 1 || set.Colors.Values.Any(count => count < 1))
            {
                throw new InternalCompilerError($"Palette color set '{set.Id}' needs a positive weight, palette count, and pixel counts.");
            }

            if (set.Kind == PaletteKind.Background && set.MaxPalettes != 1)
            {
                throw new InternalCompilerError($"Background color set '{set.Id}' uses one palette; it asked for {set.MaxPalettes}.");
            }
        }

        if (profile.BackgroundPalettesShareFirstColor)
        {
            sharedColorForced = forcedSharedColor is not null;
            sharedColor = forcedSharedColor ?? MostUsedColor(unsharedIdentities);
            sharedHardware = sharedColor is { } shared ? SharedHardwareOf(shared, unsharedIdentities) : null;
        }

        palettes = Enumerable.Range(0, profile.HardwarePalettes).Select(CreateSlot).ToArray();
        foreach (var kind in new[] { PaletteKind.Background, PaletteKind.Sprite })
        {
            var indexes = profile.PaletteIndexes(kind);
            slotsByKind[kind] = palettes.Where(slot => indexes.Contains(slot.Index)).ToArray();
        }
    }

    public PalettePlan Plan()
    {
        var assignments = new Dictionary<string, PaletteSetAssignment>(StringComparer.Ordinal);

        // Sprites go first: on targets where they share background palettes, their colors constrain
        // what background tiles may add to those palettes.
        foreach (var kind in new[] { PaletteKind.Sprite, PaletteKind.Background })
        {
            var kindSets = sets.Where(set => set.Kind == kind).ToArray();
            if (kindSets.Length == 0)
            {
                continue;
            }

            var candidates = slotsByKind[kind];
            if (candidates.Length == 0)
            {
                throw new InternalCompilerError($"The target has no {kind} palettes for '{kindSets[0].Id}'.");
            }

            var layout = profile.LayoutFor(kind);
            if (layout == PaletteEntryLayout.Identity)
            {
                AssignIdentityKind(kindSets, candidates[0], assignments);
                continue;
            }

            if (layout == PaletteEntryLayout.RelativeRamp)
            {
                foreach (var set in kindSets)
                {
                    assignments.Add(set.Id, AssignRelativeRamp(set, candidates));
                }

                continue;
            }

            PlanPackedKind(kind, kindSets, candidates, assignments);
        }

        return new PalettePlan(palettes.Select(ToPlannedPalette).ToArray(), assignments, diagnostics.ToArray())
        {
            SharedBackgroundColor = sharedColor,
        };
    }

    private void PlanPackedKind(
        PaletteKind kind,
        PaletteColorSet[] kindSets,
        PaletteSlot[] candidates,
        Dictionary<string, PaletteSetAssignment> assignments)
    {
        // A kept set's palette (#3478): its own, which it fills first.
        PaletteSlot[] PalettesOf(PaletteColorSet set) => set.Palette is { } kept ? [palettes[kept]] : candidates;

        var naturalMap = kindSets
            .SelectMany(set => set.Colors.Keys)
            .Distinct()
            .ToDictionary(color => color, Natural);

        // Try resolving colliding ramp tones up front so every tile/sprite gets one consistent
        // hardware color when the target's palettes can hold them.
        var preResolved = TryBuildPrePackRamps(kind, kindSets, candidates);
        if (preResolved is not null
            && TryPackWithResolved(kind, kindSets, candidates, PalettesOf, naturalMap, preResolved, out var preRequirements, out var prePinnedCounts))
        {
            var preKeptEntries = KeptEntryPositions(kindSets, candidates, prePinnedCounts);
            AlignWithKeptSlots(candidates, prePinnedCounts, preKeptEntries);
            foreach (var set in kindSets)
            {
                assignments.Add(set.Id, Assign(set, preRequirements[set.Id], PalettesOf(set), preResolved, preKeptEntries));
            }

            return;
        }

        var requirementsBySet = kindSets.ToDictionary(
            set => set.Id,
            set => Requirements(set, PalettesOf(set), naturalMap, recordDiagnostics: true).ToArray(),
            StringComparer.Ordinal);
        foreach (var set in kindSets.Where(set => set.Palette is not null))
        {
            var slot = PalettesOf(set)[0];
            foreach (var color in requirementsBySet[set.Id].SelectMany(requirement => requirement.Colors))
            {
                if (slot.Colors.Count >= slot.Capacity)
                {
                    break;
                }

                var id = IdentityOf(color, naturalMap);
                if (!IdentitiesOf(slot).Contains(id) && slot.SharedHardware?.Id != id)
                {
                    slot.Add(color, HardwareOf(color, naturalMap));
                }
            }
        }

        var packedSets = kindSets.Where(set => set.Palette is null).ToArray();
        var pinnedEntryCounts = candidates.ToDictionary(slot => slot.Index, slot => slot.Entries.Count);
        var requirements = packedSets.SelectMany(set => requirementsBySet[set.Id]).ToArray();
        var packing = Pack(requirements, candidates, naturalMap);
        if (packing != PackResult.Packed)
        {
            diagnostics.Add(packing == PackResult.Impossible
                ? new PalettePlanDiagnostic(
                    PalettePlanDiagnosticKind.PalettesExceeded,
                    kind,
                    null,
                    $"{kind} art needs more than {candidates.Length} palette(s) of up to {candidates.Max(slot => slot.Capacity)} colors; colors are quantized to fit. Reduce colors or supply a target-specific variant for exact art.")
                : new PalettePlanDiagnostic(
                    PalettePlanDiagnosticKind.PackingAbandoned,
                    kind,
                    null,
                    $"{kind} art could not be packed into {candidates.Length} palette(s) within the search budget; colors are quantized to fit."));
            Quantize(packedSets, requirements, candidates, naturalMap);
        }

        var keptEntries = KeptEntryPositions(kindSets, candidates, pinnedEntryCounts);
        AlignWithKeptSlots(candidates, pinnedEntryCounts, keptEntries);

        var chosenSlots = kindSets.ToDictionary(
            set => set.Id,
            set => ChooseSlots(set, requirementsBySet[set.Id], PalettesOf(set), naturalMap, keptEntries),
            StringComparer.Ordinal);

        // If any palette slot still has free entries after natural packing, separate colliding ramp
        // tones among the sets assigned to that slot.
        ExpandSlotRamps(kind, kindSets, candidates, chosenSlots, pinnedEntryCounts);

        foreach (var set in kindSets)
        {
            var used = chosenSlots[set.Id];
            assignments.Add(set.Id, new PaletteSetAssignment(
                set.Id,
                used.Select(slot => slot.Index).ToArray(),
                set.Colors.Keys,
                color => EntryFor(set.Kind, used, color, naturalMap)));
        }
    }

    private Dictionary<PaletteRgb, TargetHardwareColor>? TryBuildPrePackRamps(
        PaletteKind kind,
        PaletteColorSet[] kindSets,
        PaletteSlot[] candidates)
    {
        var hardwarePalette = profile.HardwarePalette;

        // Kept sets (such as a HUD font pinned to palette 0) belong to a separate resource and share
        // hardware colors with the scene instead of forcing the scene's tones to split away from them.
        var packedSets = kindSets.Where(set => set.Palette is null).ToArray();
        var counts = AggregateColorCounts(packedSets);
        if (counts.Count < 2)
        {
            return null;
        }

        var fixedColors = new Dictionary<PaletteRgb, TargetHardwareColor>();
        var reservedIds = new HashSet<int>();
        if (kind == PaletteKind.Background && sharedColor is { } shared)
        {
            var sharedHw = Natural(shared);
            fixedColors[shared] = sharedHw;
            reservedIds.Add(sharedHw.Id);
            counts.TryAdd(shared, 1);
        }

        // Preserve any colors already committed to shared palettes (for example sprites before background).
        foreach (var slot in candidates)
        {
            foreach (var entry in slot.Entries)
            {
                fixedColors.TryAdd(entry.Source, entry.Hardware);
                reservedIds.Add(entry.Hardware.Id);
                counts.TryAdd(entry.Source, 1);
            }
        }

        // A kept set's colors fill entries of the capacity too, though it does not make the scene's tones split from them.
        foreach (var color in kindSets.Where(set => set.Palette is not null).SelectMany(set => set.Colors.Keys))
        {
            var kept = Natural(color);
            fixedColors.TryAdd(color, kept);
            reservedIds.Add(kept.Id);
            counts.TryAdd(color, 1);
        }

        var totalCapacity = candidates.Sum(slot => slot.Capacity) + (kind == PaletteKind.Background && sharedColor is not null ? 1 : 0);
        var scopes = packedSets.Select(set => set.Colors.Keys).ToArray();
        if (counts.Keys.Select(color => fixedColors.TryGetValue(color, out var pinned) ? pinned.Id : profile.HardwarePalette.Nearest(color).Id).Union(reservedIds).Count() > totalCapacity)
        {
            // Art that needs more colors than the palettes hold is quantized (Quantize) before its ramps separate.
            return null;
        }

        var resolved = ResolveRamps(counts.Keys, scopes, totalCapacity, fixedColors, reservedIds);
        return resolved.Any(pair => pair.Value.Id != Natural(pair.Key).Id) ? resolved : null;
    }

    private bool TryPackWithResolved(
        PaletteKind kind,
        PaletteColorSet[] kindSets,
        PaletteSlot[] candidates,
        Func<PaletteColorSet, PaletteSlot[]> palettesOf,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor> naturalMap,
        Dictionary<PaletteRgb, TargetHardwareColor> resolved,
        out Dictionary<string, Requirement[]> requirementsBySet,
        out Dictionary<int, int> pinnedEntryCounts)
    {
        var builtRequirements = new Dictionary<string, Requirement[]>(StringComparer.Ordinal);
        requirementsBySet = builtRequirements;
        pinnedEntryCounts = [];

        // Ramp separation must never cause a set to quantize colors that fit under natural identities.
        foreach (var set in kindSets)
        {
            var setCandidates = palettesOf(set);
            var limit = setCandidates.Max(slot => slot.Capacity) * Math.Min(set.MaxPalettes, setCandidates.Length);
            if (!profile.CountDistinctRgbColors)
            {
                var naturalDistinct = DistinctNonSharedCount(set, naturalMap);
                var resolvedDistinct = DistinctNonSharedCount(set, resolved);
                if (naturalDistinct <= limit && resolvedDistinct > limit)
                {
                    return false;
                }
            }
        }

        var snapshots = candidates.Select(slot => slot.Entries.Count).ToArray();
        var diagnosticsCount = diagnostics.Count;

        foreach (var set in kindSets)
        {
            builtRequirements[set.Id] = Requirements(set, palettesOf(set), resolved, recordDiagnostics: true).ToArray();
        }

        foreach (var set in kindSets.Where(set => set.Palette is not null))
        {
            var slot = palettesOf(set)[0];
            foreach (var color in builtRequirements[set.Id].SelectMany(requirement => requirement.Colors))
            {
                if (slot.Colors.Count >= slot.Capacity)
                {
                    break;
                }

                var id = IdentityOf(color, resolved);
                if (!IdentitiesOf(slot).Contains(id) && slot.SharedHardware?.Id != id)
                {
                    slot.Add(color, HardwareOf(color, resolved));
                }
            }
        }

        pinnedEntryCounts = candidates.ToDictionary(slot => slot.Index, slot => slot.Entries.Count);
        var packedSets = kindSets.Where(set => set.Palette is null).ToArray();
        var requirements = packedSets.SelectMany(set => builtRequirements[set.Id]).ToArray();
        if (Pack(requirements, candidates, resolved) == PackResult.Packed)
        {
            return true;
        }

        // Packing with all separated ramps did not fit; roll back to natural packing.
        for (var i = 0; i < candidates.Length; i++)
        {
            candidates[i].Truncate(snapshots[i]);
        }

        diagnostics.RemoveRange(diagnosticsCount, diagnostics.Count - diagnosticsCount);
        return false;
    }

    private int DistinctNonSharedCount(PaletteColorSet set, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor> map) =>
        set.Colors.Keys
            .Where(color => !IsShared(set.Kind, color, map))
            .Select(color => IdentityOf(color, map))
            .Distinct()
            .Count();

    private void ExpandSlotRamps(
        PaletteKind kind,
        PaletteColorSet[] kindSets,
        PaletteSlot[] candidates,
        Dictionary<string, List<PaletteSlot>> chosenSlots,
        IReadOnlyDictionary<int, int> pinnedEntryCounts)
    {
        var hardwarePalette = profile.HardwarePalette;
        foreach (var slot in candidates)
        {
            if (slot.Entries.Count >= slot.Capacity)
            {
                continue;
            }

            var slotSets = kindSets.Where(set => set.Palette is null && chosenSlots[set.Id].Contains(slot)).ToArray();
            if (slotSets.Length == 0)
            {
                continue;
            }

            var existingIds = IdentitiesOf(slot);
            if (slot.SharedHardware is { } sharedHw)
            {
                existingIds.Add(sharedHw.Id);
            }

            var counts = new Dictionary<PaletteRgb, long>();
            foreach (var set in slotSets)
            {
                foreach (var (color, count) in set.Colors)
                {
                    var naturalId = Natural(color).Id;
                    if (!existingIds.Contains(naturalId))
                    {
                        continue;
                    }

                    var weighted = (long)count * set.Weight;
                    counts[color] = counts.TryGetValue(color, out var existing) ? existing + weighted : weighted;
                }
            }

            var fixedColors = new Dictionary<PaletteRgb, TargetHardwareColor>();
            var reservedIds = new HashSet<int>(existingIds);
            if (slot.SharedColor is { } shared && slot.SharedHardware is { } sharedHardware)
            {
                fixedColors[shared] = sharedHardware;
                counts.TryAdd(shared, 1);
            }

            // Pin entries already committed by earlier kinds or kept sets so their assignments stay stable.
            // Entries placed by packing for this kind may transfer their anchor source to the member that
            // stays on the natural hardware color when moving the original anchor gives a better separation.
            var pinnedCount = pinnedEntryCounts[slot.Index];
            for (var i = 0; i < slot.Entries.Count; i++)
            {
                var entry = slot.Entries[i];
                counts.TryAdd(entry.Source, 1);
                if (i < pinnedCount)
                {
                    fixedColors.TryAdd(entry.Source, entry.Hardware);
                }
            }

            var totalCapacity = slot.Capacity + (slot.SharedColor is not null ? 1 : 0);
            var scopes = slotSets.Select(set => set.Colors.Keys).ToArray();
            var resolved = ResolveRamps(counts.Keys, scopes, totalCapacity, fixedColors, reservedIds);
            var added = resolved
                .Where(pair => !existingIds.Contains(pair.Value.Id))
                .OrderBy(pair => pair.Value.Id)
                .ThenBy(pair => pair.Key.Key);
            foreach (var (source, hw) in added)
            {
                if (slot.Entries.Count >= slot.Capacity)
                {
                    break;
                }

                var naturalId = Natural(source).Id;
                var movedEntry = -1;
                for (var i = pinnedCount; i < slot.Entries.Count; i++)
                {
                    if (slot.Entries[i].Source == source && slot.Entries[i].Hardware.Id == naturalId)
                    {
                        movedEntry = i;
                        break;
                    }
                }

                if (movedEntry >= 0)
                {
                    var replacement = resolved
                        .Where(pair => pair.Value.Id == naturalId && pair.Key != source)
                        .OrderBy(pair => pair.Key.Key)
                        .Select(pair => (PaletteRgb?)pair.Key)
                        .FirstOrDefault();
                    if (replacement is not { } stayed)
                    {
                        continue;
                    }

                    slot.ReplaceSource(movedEntry, stayed);
                }

                if (existingIds.Add(hw.Id))
                {
                    slot.Add(source, hw);
                }
            }
        }
    }

    private PaletteSlot CreateSlot(int index)
    {
        var reserved = new HashSet<int>();
        PaletteRgb? shared = null;
        TargetHardwareColor? sharedHardware = null;
        if (profile.PaletteIndexes(PaletteKind.Sprite).Contains(index))
        {
            reserved.Add(profile.TransparentIndex);
        }

        if (profile.PaletteIndexes(PaletteKind.Background).Contains(index) && sharedColor is { } color)
        {
            reserved.Add(0);
            shared = color;
            sharedHardware = this.sharedHardware;
        }

        // A palette smaller than the most any holds has none of the entries past its own (#4157).
        reserved.UnionWith(Enumerable.Range(profile.EntriesOf(index), profile.ColorsPerPalette - profile.EntriesOf(index)));

        return new PaletteSlot(index, profile.ColorsPerPalette - reserved.Count, reserved, shared, sharedHardware);
    }

    // A set's candidate palettes: its colors other than the shared one, most used first (then lighter,
    // then lower RGB), in palette-sized chunks. Colors beyond what the set's palettes hold are left to
    // map to the nearest kept entry.
    private IEnumerable<Requirement> Requirements(
        PaletteColorSet set,
        IReadOnlyList<PaletteSlot> candidates,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map,
        bool recordDiagnostics)
    {
        var capacity = candidates.Max(slot => slot.Capacity);
        var spans = Math.Min(set.MaxPalettes, candidates.Count);
        var colors = set.Colors.Where(pair => !IsShared(set.Kind, pair.Key, map));
        if (!profile.CountDistinctRgbColors)
        {
            // One color per effective identity: its most used RGB, carrying the identity's whole count.
            colors = colors
                .GroupBy(pair => IdentityOf(pair.Key, map))
                .Select(group => new KeyValuePair<PaletteRgb, int>(
                    ByUse(group).First().Key,
                    group.Sum(pair => pair.Value)));
        }

        var ordered = ByUse(colors).Select(pair => pair.Key).ToArray();
        var limit = capacity * spans;
        if (ordered.Length > limit && recordDiagnostics)
        {
            diagnostics.Add(new PalettePlanDiagnostic(
                PalettePlanDiagnosticKind.SetColorsQuantized,
                set.Kind,
                set.Id,
                $"{set.Kind} '{set.Id}' uses {ordered.Length} colors, more than {limit}; the rest are quantized to the nearest kept color."));
        }

        // A color the shared entry already shows takes no entry of its own, so the entry it would take keeps another
        // tone (#4105).
        ordered = ordered.Where(color => !ShowsShared(set.Kind, color, map)).ToArray();
        if (ordered.Length > limit)
        {
            ordered = keepsLightnessRange ? KeptColors(set.Kind, ordered, limit) : ordered[..limit];
        }

        for (var start = 0; start < ordered.Length; start += capacity)
        {
            var chunk = ordered[start..Math.Min(ordered.Length, start + capacity)];
            yield return new Requirement(set, chunk, IdentityMask(set.Kind, chunk, map));
        }
    }

    // Identities a chunk needs from its palette; the shared color's identity never takes an entry.
    private HashSet<int> IdentityMask(PaletteKind kind, IEnumerable<PaletteRgb> colors, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map)
    {
        var mask = colors.Select(color => IdentityOf(color, map)).ToHashSet();
        if (kind == PaletteKind.Background && sharedColor is { } shared)
        {
            mask.Remove(IdentityOf(shared, map));
        }

        return mask;
    }

    // Places every distinct identity mask into a palette whose identities, together with it, stay
    // within capacity. Larger masks go first, then lower masks by their highest identity; failed
    // states are remembered. The search stops after SearchBudget placements and then tries first-fit.
    private PackResult Pack(
        IReadOnlyList<Requirement> requirements,
        IReadOnlyList<PaletteSlot> candidates,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map)
    {
        var ordered = requirements
            .Select(requirement => requirement.Mask)
            .Where(mask => mask.Count > 0)
            .DistinctBy(Signature)
            .OrderByDescending(mask => mask.Count)
            .ThenBy(mask => mask, MaskValueComparer.Instance)
            .ToArray();
        var contents = candidates.Select(slot => IdentitiesOf(slot)).ToArray();
        var distinct = ordered.SelectMany(mask => mask).Distinct().Count(identity => contents.All(content => !content.Contains(identity)));
        if (distinct > candidates.Sum(slot => slot.Capacity - slot.Colors.Count))
        {
            return PackResult.Impossible;
        }

        var failed = new HashSet<string>(StringComparer.Ordinal);
        var budget = SearchBudget;
        if (!Place(0) && !FirstFit())
        {
            return budget < 0 ? PackResult.Abandoned : PackResult.Impossible;
        }

        var representatives = requirements
            .SelectMany(requirement => requirement.Colors)
            .GroupBy(color => IdentityOf(color, map))
            .ToDictionary(group => group.Key, group => group.MinBy(color => color.Key));
        for (var index = 0; index < candidates.Count; index++)
        {
            var added = contents[index].Except(IdentitiesOf(candidates[index])).Order();
            foreach (var identity in added)
            {
                var rep = representatives[identity];
                candidates[index].Add(rep, HardwareOf(rep, map));
            }
        }

        return PackResult.Packed;

        bool Place(int index)
        {
            if (index == ordered.Length)
            {
                return true;
            }

            if (--budget < 0)
            {
                return false;
            }

            // Palettes of equal capacity are interchangeable, so the state ignores their order.
            var state = index + ":" + string.Join("|", contents.Select((content, slot) => $"{candidates[slot].Capacity}/{candidates[slot].SharedColor}/{Signature(content)}").Order(StringComparer.Ordinal));
            if (!failed.Add(state))
            {
                return false;
            }

            var required = ordered[index];
            var triedEmpty = new HashSet<(int Capacity, PaletteRgb? Shared)>();
            for (var slot = 0; slot < contents.Length; slot++)
            {
                // Empty palettes with the same capacity and shared color are interchangeable.
                if (contents[slot].Count == 0 && !triedEmpty.Add((candidates[slot].Capacity, candidates[slot].SharedColor)))
                {
                    continue;
                }

                var added = required.Where(identity => !contents[slot].Contains(identity)).ToArray();
                if (contents[slot].Count + added.Length > candidates[slot].Capacity)
                {
                    continue;
                }

                contents[slot].UnionWith(added);
                if (Place(index + 1))
                {
                    return true;
                }

                contents[slot].ExceptWith(added);
            }

            return false;
        }

        bool FirstFit()
        {
            for (var slot = 0; slot < contents.Length; slot++)
            {
                contents[slot] = IdentitiesOf(candidates[slot]);
            }

            foreach (var required in ordered)
            {
                var fit = Enumerable.Range(0, contents.Length)
                    .Select(slot => (Slot: slot, Added: required.Count(identity => !contents[slot].Contains(identity))))
                    .Where(item => contents[item.Slot].Count + item.Added <= candidates[item.Slot].Capacity)
                    .OrderBy(item => item.Added)
                    .ThenBy(item => item.Slot)
                    .Select(item => (int?)item.Slot)
                    .FirstOrDefault();
                if (fit is not { } chosen)
                {
                    return false;
                }

                contents[chosen].UnionWith(required);
            }

            return true;
        }
    }

    // Greedily fills incomplete palettes (including kept-set and sprite-shared slots) with the
    // candidate colors that most reduce the weighted perceptual error of all sets. When all sets
    // share a single palette, every entry helps every set directly, so picking one color at a time
    // and refining non-pinned entries by single-color swaps avoids wasting entries on near-duplicate
    // shades of one tile. When sets choose among multiple palettes, whole tile options let a tile
    // move into a fresh or partially filled subpalette together.
    private void Quantize(
        IReadOnlyList<PaletteColorSet> kindSets,
        IReadOnlyList<Requirement> requirements,
        IReadOnlyList<PaletteSlot> candidates,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor> map)
    {
        if (candidates.Count == 1)
        {
            QuantizeSingleSlot(kindSets, requirements, candidates[0], map);
            return;
        }

        var options = requirements
            .Select(requirement => requirement.Colors)
            .Where(colors => colors.Count > 0)
            .DistinctBy(Sequence)
            .OrderBy(Sequence, StringComparer.Ordinal)
            .ToArray();
        while (candidates.Any(slot => slot.Colors.Count < slot.Capacity))
        {
            var baseError = TotalError(kindSets, candidates, trial: null, [], map);
            var bestGain = 0.0;
            PaletteSlot? bestSlot = null;
            PaletteRgb[]? bestAddition = null;
            foreach (var slot in candidates)
            {
                var room = slot.Capacity - slot.Colors.Count;
                if (room <= 0)
                {
                    continue;
                }

                var identities = IdentitiesOf(slot);
                foreach (var option in options)
                {
                    var addition = option
                        .Where(color => !identities.Contains(IdentityOf(color, map)))
                        .DistinctBy(color => IdentityOf(color, map))
                        .Take(room)
                        .ToArray();
                    if (addition.Length == 0)
                    {
                        continue;
                    }

                    var trialColors = slot.Colors.Count == 0
                        ? addition
                        : slot.Colors.Concat(addition).ToArray();
                    var gain = baseError - TotalError(kindSets, candidates, slot, trialColors, map);
                    if (gain > bestGain)
                    {
                        bestGain = gain;
                        bestSlot = slot;
                        bestAddition = addition;
                    }
                }
            }

            if (bestSlot is null || bestAddition is null)
            {
                break;
            }

            foreach (var color in bestAddition)
            {
                bestSlot.Add(color, HardwareOf(color, map));
            }
        }
    }

    // Single-palette quantization (k-medoids greedy + 1-swap refinement): precomputes per-color
    // weighted pixel counts and squared perceptual distances once so both filling and swapping
    // stay fast and deterministic.
    private void QuantizeSingleSlot(
        IReadOnlyList<PaletteColorSet> kindSets,
        IReadOnlyList<Requirement> requirements,
        PaletteSlot slot,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor> map)
    {
        var kind = kindSets[0].Kind;
        var pixelWeights = new Dictionary<PaletteRgb, long>();
        foreach (var set in kindSets)
        {
            foreach (var (color, count) in set.Colors)
            {
                if (IsShared(kind, color, map))
                {
                    continue;
                }

                var weighted = (long)count * set.Weight;
                pixelWeights[color] = pixelWeights.TryGetValue(color, out var existing) ? existing + weighted : weighted;
            }
        }

        if (pixelWeights.Count == 0)
        {
            return;
        }

        var sources = pixelWeights.Keys.OrderBy(color => color.Key).ToArray();
        var weights = sources.Select(color => pixelWeights[color]).ToArray();
        var pool = requirements
            .SelectMany(requirement => requirement.Colors)
            .DistinctBy(color => IdentityOf(color, map))
            .OrderBy(color => color.Key)
            .ToArray();
        if (pool.Length == 0)
        {
            return;
        }

        var hasShared = kind == PaletteKind.Background && sharedColor is not null;
        var sharedDisplay = hasShared ? DisplayColor(sharedColor!.Value, map) : default;
        var poolDisplay = pool.Select(color => DisplayColor(color, map)).ToArray();
        var poolIds = pool.Select(color => IdentityOf(color, map)).ToArray();
        var pinnedDisplay = slot.Colors.Select(color => DisplayColor(color, map)).ToArray();

        // Precompute squared perceptual distance from each source color to fixed entries and pool candidates.
        var fixedBest = new double[sources.Length];
        for (var s = 0; s < sources.Length; s++)
        {
            var best = hasShared ? PaletteColorMetric.DistanceSquared(sources[s], sharedDisplay) : 10_000.0;
            for (var p = 0; p < pinnedDisplay.Length; p++)
            {
                var d = PaletteColorMetric.DistanceSquared(sources[s], pinnedDisplay[p]);
                if (d < best)
                {
                    best = d;
                }
            }

            fixedBest[s] = best;
        }

        var dist = new double[sources.Length, pool.Length];
        for (var s = 0; s < sources.Length; s++)
        {
            for (var c = 0; c < pool.Length; c++)
            {
                dist[s, c] = PaletteColorMetric.DistanceSquared(sources[s], poolDisplay[c]);
            }
        }

        var existingIds = IdentitiesOf(slot);
        var chosen = new List<int>();
        var currentBest = (double[])fixedBest.Clone();

        while (slot.Colors.Count + chosen.Count < slot.Capacity)
        {
            var bestCand = -1;
            var bestGain = 0.0;
            for (var c = 0; c < pool.Length; c++)
            {
                if (existingIds.Contains(poolIds[c]))
                {
                    continue;
                }

                var gain = 0.0;
                for (var s = 0; s < sources.Length; s++)
                {
                    var d = dist[s, c];
                    if (d < currentBest[s])
                    {
                        gain += weights[s] * (currentBest[s] - d);
                    }
                }

                if (gain > bestGain)
                {
                    bestGain = gain;
                    bestCand = c;
                }
            }

            if (bestCand < 0)
            {
                break;
            }

            chosen.Add(bestCand);
            existingIds.Add(poolIds[bestCand]);
            for (var s = 0; s < sources.Length; s++)
            {
                if (dist[s, bestCand] < currentBest[s])
                {
                    currentBest[s] = dist[s, bestCand];
                }
            }
        }

        // 1-swap refinement over the non-pinned entries just chosen.
        var maxSwaps = Math.Max(1, chosen.Count * 4);
        var currentError = 0.0;
        for (var s = 0; s < sources.Length; s++)
        {
            currentError += weights[s] * currentBest[s];
        }

        for (var step = 0; step < maxSwaps && chosen.Count > 0; step++)
        {
            var bestPos = -1;
            var bestCand = -1;
            var bestError = currentError - 1e-6;
            for (var pos = 0; pos < chosen.Count; pos++)
            {
                // Best distance per source without chosen[pos].
                var without = (double[])fixedBest.Clone();
                for (var other = 0; other < chosen.Count; other++)
                {
                    if (other == pos)
                    {
                        continue;
                    }

                    var oc = chosen[other];
                    for (var s = 0; s < sources.Length; s++)
                    {
                        if (dist[s, oc] < without[s])
                        {
                            without[s] = dist[s, oc];
                        }
                    }
                }

                for (var c = 0; c < pool.Length; c++)
                {
                    if (existingIds.Contains(poolIds[c]))
                    {
                        continue;
                    }

                    var trialError = 0.0;
                    for (var s = 0; s < sources.Length; s++)
                    {
                        var d = dist[s, c];
                        trialError += weights[s] * (d < without[s] ? d : without[s]);
                    }

                    if (trialError < bestError)
                    {
                        bestError = trialError;
                        bestPos = pos;
                        bestCand = c;
                    }
                }
            }

            if (bestPos < 0)
            {
                break;
            }

            existingIds.Remove(poolIds[chosen[bestPos]]);
            chosen[bestPos] = bestCand;
            existingIds.Add(poolIds[bestCand]);
            currentError = bestError;
        }

        foreach (var c in chosen)
        {
            var color = pool[c];
            slot.Add(color, HardwareOf(color, map));
        }
    }

    private double TotalError(
        IReadOnlyList<PaletteColorSet> kindSets,
        IReadOnlyList<PaletteSlot> candidates,
        PaletteSlot? trial,
        IReadOnlyList<PaletteRgb> trialColors,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map)
    {
        var options = candidates
            .Where(slot => slot.Colors.Count > 0 || (slot == trial && trialColors.Count > 0))
            .Select(slot => slot == trial ? trialColors : slot.Colors)
            .ToArray();
        return kindSets.Sum(set => set.Weight * (options.Length == 0
            ? SetError(set, [], map)
            : options.Min(colors => SetError(set, colors, map))));
    }

    // Pixel-weighted squared perceptual distance from every non-shared color of a set to its nearest entry.
    private double SetError(PaletteColorSet set, IReadOnlyList<PaletteRgb> colors, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map)
    {
        var hasShared = sharedColor is not null && set.Kind == PaletteKind.Background;
        var sharedDisplay = hasShared ? DisplayColor(sharedColor!.Value, map) : default;
        var colorCount = colors.Count;
        var total = 0.0;
        if (!hasShared && colorCount == 0)
        {
            foreach (var pair in set.Colors)
            {
                if (!IsShared(set.Kind, pair.Key, map))
                {
                    total += pair.Value * 10_000.0;
                }
            }

            return total;
        }

        // Cache mapped display colors once per SetError call without heap allocation for typical small palettes (<= 16 entries).
        Span<PaletteRgb> displayColors = colorCount <= 16
            ? stackalloc PaletteRgb[colorCount]
            : new PaletteRgb[colorCount];
        for (var i = 0; i < colorCount; i++)
        {
            displayColors[i] = DisplayColor(colors[i], map);
        }

        foreach (var pair in set.Colors)
        {
            if (IsShared(set.Kind, pair.Key, map))
            {
                continue;
            }

            var best = hasShared
                ? PaletteColorMetric.DistanceSquared(pair.Key, sharedDisplay)
                : double.PositiveInfinity;
            for (var i = 0; i < colorCount; i++)
            {
                var distance = PaletteColorMetric.DistanceSquared(pair.Key, displayColors[i]);
                if (distance < best)
                {
                    best = distance;
                }
            }

            total += pair.Value * best;
        }

        return total;
    }

    // When a kept set pins colors to specific entries (such as a HUD font in palette 0), other slots
    // that already hold those hardware colors place them at the same entry positions so glyphs painted
    // for the kept slot render in the right color over those slots too.
    private static Dictionary<int, int> KeptEntryPositions(
        PaletteColorSet[] kindSets,
        PaletteSlot[] candidates,
        IReadOnlyDictionary<int, int> pinnedEntryCounts)
    {
        var keptEntries = new Dictionary<int, int>();
        foreach (var set in kindSets.Where(set => set.Palette is not null))
        {
            var slot = candidates.FirstOrDefault(candidate => candidate.Index == set.Palette!.Value);
            if (slot is null)
            {
                continue;
            }

            for (var i = 0; i < pinnedEntryCounts[slot.Index]; i++)
            {
                keptEntries.TryAdd(slot.Entries[i].Hardware.Id, i);
            }
        }

        return keptEntries;
    }

    private static void AlignWithKeptSlots(
        PaletteSlot[] candidates,
        IReadOnlyDictionary<int, int> pinnedEntryCounts,
        IReadOnlyDictionary<int, int> keptEntries)
    {
        if (keptEntries.Count == 0)
        {
            return;
        }

        foreach (var slot in candidates)
        {
            if (pinnedEntryCounts[slot.Index] > 0 || slot.Entries.Count < 2)
            {
                continue;
            }

            var reordered = new (PaletteRgb Source, TargetHardwareColor Hardware)?[slot.Entries.Count];
            var rest = new List<(PaletteRgb Source, TargetHardwareColor Hardware)>();
            foreach (var entry in slot.Entries)
            {
                if (keptEntries.TryGetValue(entry.Hardware.Id, out var target)
                    && target < reordered.Length
                    && reordered[target] is null)
                {
                    reordered[target] = entry;
                }
                else
                {
                    rest.Add(entry);
                }
            }

            var next = 0;
            for (var i = 0; i < reordered.Length; i++)
            {
                reordered[i] ??= rest[next++];
            }

            slot.Reorder(reordered.Select(entry => entry!.Value));
        }
    }

    private static int KeptEntryMatches(PaletteSlot slot, IReadOnlyDictionary<int, int>? keptEntries)
    {
        if (keptEntries is null || keptEntries.Count == 0)
        {
            return 0;
        }

        var matches = 0;
        foreach (var (hwId, index) in keptEntries)
        {
            if (index < slot.Entries.Count && slot.Entries[index].Hardware.Id == hwId)
            {
                matches++;
            }
        }

        return matches;
    }

    // Each chunk's palette: one that holds all its colors, else, when the set keeps its lightness range, one that holds
    // most of its darkest and lightest (#4107), then the one that shows the set closest.
    private List<PaletteSlot> ChooseSlots(
        PaletteColorSet set,
        IReadOnlyList<Requirement> chunks,
        IReadOnlyList<PaletteSlot> candidates,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map,
        IReadOnlyDictionary<int, int>? keptEntries = null)
    {
        var used = new List<PaletteSlot>();
        foreach (var chunk in chunks)
        {
            var available = candidates.Where(candidate => !used.Contains(candidate)).ToArray();
            var compatible = available.Where(candidate => chunk.Mask.IsSubsetOf(IdentitiesOf(candidate))).ToArray();
            var range = keepsLightnessRange ? LightnessRange(chunk.Colors).Select(color => IdentityOf(color, map)).ToHashSet() : [];
            var slot = (compatible.Length > 0 ? compatible : available)
                .OrderByDescending(candidate => range.Count(IdentitiesOf(candidate).Contains))
                .ThenBy(candidate => SetError(set, candidate.Colors, null))
                .ThenByDescending(candidate => KeptEntryMatches(candidate, keptEntries))
                .ThenBy(candidate => candidate.Index)
                .FirstOrDefault();
            if (slot is null)
            {
                break;
            }

            used.Add(slot);
        }

        if (used.Count == 0)
        {
            used.Add(candidates[0]);
        }

        return used;
    }

    private PaletteSetAssignment Assign(
        PaletteColorSet set,
        IReadOnlyList<Requirement> chunks,
        IReadOnlyList<PaletteSlot> candidates,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map,
        IReadOnlyDictionary<int, int>? keptEntries = null)
    {
        var used = ChooseSlots(set, chunks, candidates, map, keptEntries);
        return new PaletteSetAssignment(set.Id, used.Select(slot => slot.Index).ToArray(), set.Colors.Keys, color => EntryFor(set.Kind, used, color, map));
    }

    // Exact source match first (so ramp-separated colors keep their own entries), then a forced
    // shared color's identity, then an entry with the color's hardware identity, then the perceptually
    // nearest entry.
    private PaletteEntryRef EntryFor(
        PaletteKind kind,
        IReadOnlyList<PaletteSlot> used,
        PaletteRgb color,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map)
    {
        var entries = used
            .SelectMany((slot, order) => EntriesOf(slot).Select(entry => (Slot: slot, Order: order, entry.Index, entry.Source, entry.Hardware)))
            .ToArray();
        foreach (var entry in entries)
        {
            if (entry.Source == color)
            {
                return new PaletteEntryRef(entry.Slot.Index, entry.Index);
            }
        }

        var identity = IdentityOf(color, map);
        if (kind == PaletteKind.Background && sharedColorForced && sharedColor is { } shared && IdentityOf(shared, map) == identity)
        {
            return new PaletteEntryRef(used[0].Index, 0);
        }

        foreach (var entry in entries)
        {
            if (entry.Hardware.Id == identity)
            {
                return new PaletteEntryRef(entry.Slot.Index, entry.Index);
            }
        }

        var nearest = entries
            .OrderBy(entry => PaletteColorMetric.DistanceSquared(color, entry.Hardware.Color))
            .ThenBy(entry => entry.Order)
            .ThenBy(entry => entry.Index)
            .Select(entry => new PaletteEntryRef(entry.Slot.Index, entry.Index))
            .FirstOrDefault();
        return entries.Length == 0 ? new PaletteEntryRef(used[0].Index, FirstFreeEntry(used[0])) : nearest;
    }

    private int FirstFreeEntry(PaletteSlot slot) =>
        Enumerable.Range(0, profile.ColorsPerPalette).First(index => !slot.Reserved.Contains(index));

    private void AssignIdentityKind(
        PaletteColorSet[] kindSets,
        PaletteSlot slot,
        Dictionary<string, PaletteSetAssignment> assignments)
    {
        var hardwarePalette = profile.HardwarePalette;
        var counts = AggregateColorCounts(kindSets);
        var fixedColors = new Dictionary<PaletteRgb, TargetHardwareColor>();
        var reservedIds = new HashSet<int>(slot.Reserved);
        if (forcedBackdropColor is { } backdrop)
        {
            var backdropHw = hardwarePalette.Nearest(backdrop);
            fixedColors[backdrop] = backdropHw;
            counts.TryAdd(backdrop, 1);
        }

        var resolved = PlanIdentityTones(counts.Keys, fixedColors, reservedIds);

        foreach (var set in kindSets)
        {
            foreach (var color in set.Colors.Keys.OrderBy(color => color.Key))
            {
                var identity = UsableIdentity(set, slot, color, resolved);
                var hw = HardwareOf(color, resolved);
                if (!slot.FixedEntries.TryGetValue(identity, out var existing) || IsMoreUsed(color, existing.Source))
                {
                    slot.FixedEntries[identity] = (color, hw);
                }
            }

            assignments.Add(set.Id, new PaletteSetAssignment(
                set.Id,
                [slot.Index],
                set.Colors.Keys,
                color => new PaletteEntryRef(slot.Index, UsableIdentity(set, slot, color, resolved))));
        }
    }

    // The identity layout's tones (#4106). Every usable entry is a fixed hardware color, so the layout only chooses
    // each color's: the colors, lightest first by CIELAB L*, are cut into consecutive runs, one per usable entry
    // (lightest first, a run may be empty), so a lighter color never shows darker than a darker one. Of those cuts it
    // takes the one that loses least: each color's distance to its entry's color, plus what each contact that one entry
    // shows loses (Loss of the contrast grays show, ShownContrast). It is the rule ResolveRamps applies one move at a time (a tone moves when the distortion it
    // adds is less than what it keeps), made exact and free to move a tone to a shade other colors use when it touches
    // none of them; a tone takes only a shade of its hue family (SameHue). Pixel counts do not weigh, as there: a tone
    // drawn in a few pixels is a detail, kept as a large one. A run's cost is its colors' distortion and the contacts
    // inside it, so runs add, and a dynamic programme over the cuts finds the cheapest exactly. A fixed color shows its
    // pinned entry.
    private Dictionary<PaletteRgb, TargetHardwareColor> PlanIdentityTones(
        IEnumerable<PaletteRgb> kindColors,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor> fixedColors,
        IReadOnlySet<int> reservedIds)
    {
        var hardwarePalette = profile.HardwarePalette;
        var shades = hardwarePalette.Colors
            .Where(hardware => hardware.Id < profile.ColorsPerPalette && !reservedIds.Contains(hardware.Id))
            .OrderByDescending(hardware => hardwarePalette.LabOf(hardware.Id).L)
            .ThenBy(hardware => hardware.Id)
            .ToArray();
        var colors = kindColors
            .Select(color => (Color: color, Lab: PaletteColorMetric.ToLab(color)))
            .OrderByDescending(color => color.Lab.L)
            .ThenBy(color => color.Color.Key)
            .ToArray();
        var count = colors.Length;
        var position = Enumerable.Range(0, count).ToDictionary(index => colors[index].Color);

        double Distance(PaletteColorMetric.CieLab left, PaletteColorMetric.CieLab right) =>
            Math.Sqrt(PaletteColorMetric.DistanceSquared(left, right));

        var distortion = new double[count, shades.Length];
        for (var index = 0; index < count; index++)
        {
            var color = colors[index];
            for (var shade = 0; shade < shades.Length; shade++)
            {
                distortion[index, shade] = fixedColors.TryGetValue(color.Color, out var pinned)
                    ? pinned.Id == shades[shade].Id ? Distance(color.Lab, hardwarePalette.LabOf(shades[shade].Id)) : double.PositiveInfinity
                    : SameHue(color.Lab, hardwarePalette.Nearest(color.Color), shades[shade], hardwarePalette)
                        ? Distance(color.Lab, hardwarePalette.LabOf(shades[shade].Id))
                        : double.PositiveInfinity;
            }
        }

        // merged[a, b], a < b: the contrast lost when colors a and b touch and show one entry.
        var merged = new double[count, count];
        foreach (var contact in contacts)
        {
            if (position.TryGetValue(contact.First, out var first) && position.TryGetValue(contact.Second, out var second) && first != second)
            {
                var (a, b) = (Math.Min(first, second), Math.Max(first, second));
                merged[a, b] = Loss(ShownContrast(colors[a].Lab, colors[b].Lab, hardwarePalette));
            }
        }

        // mergedBefore[a, end]: what color a loses with the colors after it and before end.
        var mergedBefore = new double[count, count + 1];
        for (var a = 0; a < count; a++)
        {
            for (var end = a + 2; end <= count; end++)
            {
                mergedBefore[a, end] = mergedBefore[a, end - 1] + merged[a, end - 1];
            }
        }

        // best[shade + 1, end]: the cheapest cut of colors [0, end) into the first shade + 1 entries; from[...] its last
        // run's start.
        var best = new double[shades.Length + 1, count + 1];
        var from = new int[shades.Length + 1, count + 1];
        for (var end = 1; end <= count; end++)
        {
            best[0, end] = double.PositiveInfinity;
        }

        for (var shade = 0; shade < shades.Length; shade++)
        {
            for (var end = 0; end <= count; end++)
            {
                // The run [start, end) on this shade, grown leftwards: its distortion and the pairs inside it.
                var cheapest = best[shade, end];
                var cheapestStart = end;
                var run = 0.0;
                for (var start = end - 1; start >= 0; start--)
                {
                    run += distortion[start, shade] + mergedBefore[start, end];
                    var cost = best[shade, start] + run;
                    if (cost < cheapest)
                    {
                        cheapest = cost;
                        cheapestStart = start;
                    }
                }

                best[shade + 1, end] = cheapest;
                from[shade + 1, end] = cheapestStart;
            }
        }

        if (double.IsPositiveInfinity(best[shades.Length, count]))
        {
            throw new InternalCompilerError("The identity layout has no usable entry, in lightness order, for each pinned color.");
        }

        var assigned = new Dictionary<PaletteRgb, TargetHardwareColor>(count);
        for (int shade = shades.Length, end = count; shade > 0; shade--)
        {
            var start = from[shade, end];
            for (var index = start; index < end; index++)
            {
                assigned[colors[index].Color] = shades[shade - 1];
            }

            end = start;
        }

        return assigned;
    }

    private int UsableIdentity(
        PaletteColorSet set,
        PaletteSlot slot,
        PaletteRgb color,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? resolved)
    {
        var identity = IdentityOf(color, resolved);
        return identity >= 0 && identity < profile.ColorsPerPalette && !slot.Reserved.Contains(identity)
            ? identity
            : throw new InternalCompilerError(
                $"{set.Kind} '{set.Id}' color {color} has identity {identity}, which is not a usable entry of a {profile.ColorsPerPalette}-entry palette.");
    }

    private bool IsMoreUsed(PaletteRgb color, PaletteRgb existing)
    {
        var colorCount = WeightedCount(color);
        var existingCount = WeightedCount(existing);
        return colorCount > existingCount || (colorCount == existingCount && color.Key < existing.Key);
    }

    // The limit colors of a set that holds more, in their order: its darkest and its lightest, which hold its contrast,
    // then those its kind's sets use most, so that alike tiles keep alike colors.
    private PaletteRgb[] KeptColors(PaletteKind kind, PaletteRgb[] colors, int limit)
    {
        var range = LightnessRange(colors);
        var kept = colors
            .OrderByDescending(range.Contains)
            .ThenByDescending(color => WeightedCount(color, kind))
            .Take(limit)
            .ToHashSet();
        return colors.Where(kept.Contains).ToArray();
    }

    // The darkest and the lightest of the colors, which hold their contrast.
    private static PaletteRgb[] LightnessRange(IReadOnlyCollection<PaletteRgb> colors) =>
        colors.Count == 0
            ? []
            : [colors.MinBy(color => PaletteColorMetric.ToLab(color).L), colors.MaxBy(color => PaletteColorMetric.ToLab(color).L)];

    // The color's pixels, by weight, in the sets of the kind, or of every kind.
    private long WeightedCount(PaletteRgb color, PaletteKind? kind = null) =>
        sets.Where(set => kind is null || set.Kind == kind).Sum(set => set.Colors.TryGetValue(color, out var count) ? (long)count * set.Weight : 0);

    private PaletteSetAssignment AssignRelativeRamp(PaletteColorSet set, IReadOnlyList<PaletteSlot> candidates)
    {
        var spans = Math.Min(set.MaxPalettes, candidates.Count);
        return spans <= 1 ? AssignSingleRamp(set, candidates[0]) : AssignRampChunks(set, candidates.Take(spans).ToArray());
    }

    // Distinct exact colors by luminance: the lightest wins a tie with the darkest, matching a ramp
    // that gives a uniformly lit set its first entry.
    private PaletteSetAssignment AssignSingleRamp(PaletteColorSet set, PaletteSlot slot)
    {
        var opaque = OpaqueEntries(slot);
        var colors = set.Colors.Keys.OrderBy(color => color.Key).ToArray();
        var entries = new Dictionary<PaletteRgb, PaletteEntryRef>();
        var own = new PaletteRgb?[profile.ColorsPerPalette];
        if (colors.Length == 1)
        {
            PlaceSingleColor(colors[0], slot, opaque, entries, own);
        }
        else if (colors.Length > 1)
        {
            var lightest = colors.OrderByDescending(color => PaletteColorMetric.ToLab(color).L).ThenBy(color => color.Key).First();
            var darkest = colors.OrderBy(color => PaletteColorMetric.ToLab(color).L).ThenByDescending(color => color.Key).First();
            var middle = colors
                .Where(color => color != lightest && color != darkest)
                .OrderByDescending(color => PaletteColorMetric.ToLab(color).L)
                .ThenBy(color => color.Key)
                .ToArray();
            entries.Add(lightest, new PaletteEntryRef(slot.Index, opaque[0]));
            entries.Add(darkest, new PaletteEntryRef(slot.Index, opaque[^1]));
            own[opaque[0]] = lightest;
            own[opaque[^1]] = darkest;
            var inner = Math.Max(1, opaque.Length - 2);
            for (var rank = 0; rank < middle.Length; rank++)
            {
                var ordinal = Math.Min(opaque.Length - 1, 1 + (rank * inner / middle.Length));
                entries.Add(middle[rank], new PaletteEntryRef(slot.Index, opaque[ordinal]));
            }

            // An inner entry is represented by its most saturated color, then the most used.
            foreach (var group in middle.GroupBy(color => entries[color].Entry))
            {
                own[group.Key] = group
                    .OrderByDescending(Saturation)
                    .ThenByDescending(color => set.Colors[color])
                    .ThenBy(color => color.Key)
                    .First();
            }
        }

        return new PaletteSetAssignment(
            set.Id,
            [slot.Index],
            entries.Keys,
            color => entries.TryGetValue(color, out var entry)
                ? entry
                : throw new InternalCompilerError($"{set.Kind} '{set.Id}' has no ramp entry for {color}; a relative ramp maps only its own colors."),
            [ToRelativePlannedPalette(slot.Index, own, set)]);
    }

    // The most used colors (then lower RGB) in palette-sized chunks, one chunk per palette; inside a
    // chunk colors take consecutive opaque entries, lightest first. Colors beyond the chunks map to
    // the perceptually nearest kept color.
    private PaletteSetAssignment AssignRampChunks(PaletteColorSet set, IReadOnlyList<PaletteSlot> slots)
    {
        var capacity = OpaqueEntries(slots[0]).Length;
        var ordered = set.Colors
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key.Key)
            .Select(pair => pair.Key)
            .ToArray();
        var limit = capacity * slots.Count;
        if (ordered.Length > limit)
        {
            diagnostics.Add(new PalettePlanDiagnostic(
                PalettePlanDiagnosticKind.SetColorsQuantized,
                set.Kind,
                set.Id,
                $"{set.Kind} '{set.Id}' uses {ordered.Length} colors, more than {limit}; the least used are quantized to the nearest kept color."));
        }

        var entries = new Dictionary<PaletteRgb, PaletteEntryRef>();
        var own = new List<PlannedPalette>();
        var used = new List<int>();
        for (var chunk = 0; chunk * capacity < Math.Min(ordered.Length, limit); chunk++)
        {
            var slot = slots[chunk];
            var opaque = OpaqueEntries(slot);
            var colors = ordered.Skip(chunk * capacity).Take(capacity).ToArray();
            var palette = new PaletteRgb?[profile.ColorsPerPalette];
            if (colors.Length == 1)
            {
                PlaceSingleColor(colors[0], slot, opaque, entries, palette);
            }
            else
            {
                var byLightness = colors.OrderByDescending(color => PaletteColorMetric.ToLab(color).L).ThenBy(color => color.Key).ToArray();
                for (var index = 0; index < byLightness.Length; index++)
                {
                    entries.Add(byLightness[index], new PaletteEntryRef(slot.Index, opaque[index]));
                    palette[opaque[index]] = byLightness[index];
                }
            }

            used.Add(slot.Index);
            own.Add(ToRelativePlannedPalette(slot.Index, palette, set));
        }

        if (used.Count == 0)
        {
            used.Add(slots[0].Index);
            own.Add(ToRelativePlannedPalette(slots[0].Index, new PaletteRgb?[profile.ColorsPerPalette], set));
        }

        var kept = entries.Keys.ToArray();
        return new PaletteSetAssignment(
            set.Id,
            used,
            set.Colors.Keys,
            color => entries.TryGetValue(color, out var entry)
                ? entry
                : entries[kept.OrderBy(candidate => PaletteColorMetric.DistanceSquared(color, candidate)).ThenBy(candidate => candidate.Key).First()],
            own);
    }

    private PlannedPalette ToRelativePlannedPalette(int slotIndex, PaletteRgb?[] own, PaletteColorSet set)
    {
        var present = own.OfType<PaletteRgb>().Distinct().ToDictionary(
            color => color,
            color => set.Colors.TryGetValue(color, out var count) ? (long)count * set.Weight : 1L);
        var resolved = ResolveRamps(present.Keys, [present.Keys], present.Count);
        var hardware = own.Select(color => color is { } rgb ? resolved[rgb] : (TargetHardwareColor?)null).ToArray();
        return new PlannedPalette(slotIndex, own, hardware);
    }

    // Ramp separation (#1856, #4156): which hardware color each color shows, so that the tones shown together keep apart.
    // Colors are shown together when one scope holds them (a tile, a sprite) or a contact of the plan names them. Each
    // color starts on its nearest hardware color, or its pinned one. A color off its nearest adds its distortion; two
    // colors shown together on one hardware color lose their contrast, which weighs as Loss says: structure before
    // accuracy. One move at a time, the cheapest first, a color takes another hardware color while that lowers the sum:
    // its added distortion, plus what it loses with the colors it joins, is less than what it keeps from those it leaves.
    // Pixel counts do not weigh, as in the identity layout (PlanIdentityTones): a tone drawn in a few pixels is a detail,
    // kept as a large one. A move keeps the color's hue (SameHue), and keeps it lighter than each color of its hue
    // family shown with it that it is lighter than, and darker than each it is darker than. A move to a hardware color
    // no color shows yet takes a free entry of the capacity, or else frees the entry whose colors lose least moving to
    // the entries left; colors that already need more entries than the capacity move only onto the colors shown.
    private Dictionary<PaletteRgb, TargetHardwareColor> ResolveRamps(
        IEnumerable<PaletteRgb> kindColors,
        IReadOnlyList<IEnumerable<PaletteRgb>> scopes,
        int capacity,
        IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? fixedColors = null,
        IReadOnlySet<int>? reservedIds = null)
    {
        var palette = profile.HardwarePalette;
        var colors = kindColors.Distinct().OrderBy(color => color.Key).ToArray();
        var labs = colors.ToDictionary(color => color, PaletteColorMetric.ToLab);
        var assigned = colors.ToDictionary(
            color => color,
            color => fixedColors is not null && fixedColors.TryGetValue(color, out var pinned) ? pinned : palette.Nearest(color));
        if (colors.Length < 2)
        {
            return assigned;
        }

        // partners[color]: the colors shown with it and what merging with each loses.
        var partners = colors.ToDictionary(color => color, _ => new Dictionary<PaletteRgb, double>());
        void Show(PaletteRgb first, PaletteRgb second)
        {
            if (first != second && partners.TryGetValue(first, out var firstPartners) && partners.ContainsKey(second) && !firstPartners.ContainsKey(second))
            {
                var loss = Loss(ShownContrast(labs[first], labs[second], palette));
                firstPartners[second] = loss;
                partners[second][first] = loss;
            }
        }

        foreach (var scope in scopes)
        {
            var members = scope.Where(partners.ContainsKey).Distinct().ToArray();
            for (var a = 0; a < members.Length; a++)
            {
                for (var b = a + 1; b < members.Length; b++)
                {
                    Show(members[a], members[b]);
                }
            }
        }

        foreach (var contact in contacts)
        {
            Show(contact.First, contact.Second);
        }

        var reserved = reservedIds ?? new HashSet<int>();
        var showing = new Dictionary<int, TargetHardwareColor>();
        var shownBy = new Dictionary<int, int>();
        foreach (var hardware in assigned.Values)
        {
            showing[hardware.Id] = hardware;
            shownBy[hardware.Id] = shownBy.GetValueOrDefault(hardware.Id) + 1;
        }

        int Used() => showing.Keys.Union(reserved).Count();
        bool Fixed(PaletteRgb color) => fixedColors is not null && fixedColors.ContainsKey(color);
        double Distortion(PaletteRgb color, TargetHardwareColor hardware, double bound = double.PositiveInfinity) =>
            Math.Sqrt(PaletteColorMetric.DistanceSquared(labs[color], palette.LabOf(hardware.Id), bound * bound));

        // Whether color, shown on to, shows darker than a darker color of its ramp shown with it, or lighter than a lighter
        // one, where it does not already. A ramp is a hue family (SameHue): a green ring may show lighter than a brown path.
        bool Inverts(PaletteRgb color, TargetHardwareColor to)
        {
            var from = assigned[color];
            foreach (var partner in partners[color].Keys.Where(partner => SameFamily(labs[color], labs[partner])))
            {
                var order = labs[color].L.CompareTo(labs[partner].L);
                if (order != 0 && Inverted(order, to, assigned[partner]) && !Inverted(order, from, assigned[partner]))
                {
                    return true;
                }
            }

            return false;
        }

        bool Inverted(int order, TargetHardwareColor shown, TargetHardwareColor partnerShown) =>
            palette.LabOf(shown.Id).L.CompareTo(palette.LabOf(partnerShown.Id).L) is var shownOrder && shownOrder != 0 && shownOrder != order;

        bool Allowed(PaletteRgb color, TargetHardwareColor to) =>
            SameHue(labs[color], palette.Nearest(color), to, palette) && !Inverts(color, to);

        // What moving color to `to` changes in the sum.
        double MoveCost(PaletteRgb color, TargetHardwareColor to)
        {
            var from = assigned[color];
            var cost = Distortion(color, to) - Distortion(color, from);
            foreach (var (partner, loss) in partners[color])
            {
                var shown = assigned[partner].Id;
                cost += shown == to.Id ? loss : shown == from.Id ? -loss : 0.0;
            }

            return cost;
        }

        void Move(PaletteRgb color, TargetHardwareColor to)
        {
            var from = assigned[color].Id;
            if (--shownBy[from] == 0)
            {
                shownBy.Remove(from);
                showing.Remove(from);
            }

            showing[to.Id] = to;
            shownBy[to.Id] = shownBy.GetValueOrDefault(to.Id) + 1;
            assigned[color] = to;
        }

        void Apply(IEnumerable<(PaletteRgb Color, TargetHardwareColor To)> moves)
        {
            foreach (var (color, to) in moves)
            {
                Move(color, to);
            }
        }

        // The cheapest way to empty hardware color id: its colors, one at a time, each to the shown color that costs least
        // and that it may take; null when a color there is pinned or may take none.
        (double Cost, (PaletteRgb Color, TargetHardwareColor To)[] Moves)? Freeing(int id)
        {
            if (reserved.Contains(id) || colors.Any(color => assigned[color].Id == id && Fixed(color)))
            {
                return null;
            }

            var moved = new List<(PaletteRgb Color, TargetHardwareColor To, TargetHardwareColor From)>();
            var total = 0.0;
            foreach (var color in colors.Where(color => assigned[color].Id == id))
            {
                var options = showing.Values
                    .Where(to => to.Id != id && Allowed(color, to))
                    .Select(to => (To: to, Cost: MoveCost(color, to)))
                    .OrderBy(candidate => candidate.Cost)
                    .ThenBy(candidate => candidate.To.Id)
                    .ToArray();
                if (options.Length == 0)
                {
                    moved.Reverse();
                    Apply(moved.Select(move => (move.Color, move.From)));
                    return null;
                }

                moved.Add((color, options[0].To, assigned[color]));
                total += options[0].Cost;
                Move(color, options[0].To);
            }

            moved.Reverse();
            Apply(moved.Select(move => (move.Color, move.From)));
            moved.Reverse();
            return (total, moved.Select(move => (move.Color, move.To)).ToArray());
        }

        (double Cost, (PaletteRgb Color, TargetHardwareColor To)[] Moves)? CheapestFreeing(int keep) =>
            showing.Keys
                .Where(id => id != keep)
                .ToArray()
                .Select(id => (Id: id, Freeing: Freeing(id)))
                .Where(candidate => candidate.Freeing is not null)
                .OrderBy(candidate => candidate.Freeing!.Value.Cost)
                .ThenBy(candidate => candidate.Id)
                .Select(candidate => candidate.Freeing)
                .FirstOrDefault();

        while (true)
        {
            (double Cost, PaletteRgb Color, TargetHardwareColor To, (PaletteRgb Color, TargetHardwareColor To)[] Free)? best = null;
            var freeings = new Dictionary<int, (double Cost, (PaletteRgb Color, TargetHardwareColor To)[] Moves)?>();
            foreach (var color in colors.Where(color => !Fixed(color)))
            {
                var from = assigned[color];
                var reach = Distortion(color, from) + partners[color].Where(pair => assigned[pair.Key].Id == from.Id).Sum(pair => pair.Value);
                foreach (var to in palette.Colors)
                {
                    if (to.Id == from.Id || reserved.Contains(to.Id) && !showing.ContainsKey(to.Id) || Distortion(color, to, reach) >= reach)
                    {
                        continue;
                    }

                    var free = Array.Empty<(PaletteRgb Color, TargetHardwareColor To)>();
                    double cost;
                    if (!showing.ContainsKey(to.Id) && Used() >= capacity)
                    {
                        if (Used() > capacity)
                        {
                            continue;
                        }

                        if (!freeings.TryGetValue(from.Id, out var entry))
                        {
                            freeings[from.Id] = entry = CheapestFreeing(from.Id);
                        }

                        if (entry is not { } freeing)
                        {
                            continue;
                        }

                        // The move is costed after the freeing, which may move the colors shown with it.
                        var undo = freeing.Moves.Select(step => (step.Color, To: assigned[step.Color])).ToArray();
                        Apply(freeing.Moves);
                        double? trial = Allowed(color, to) ? freeing.Cost + MoveCost(color, to) : null;
                        Apply(undo);
                        if (trial is not { } freed)
                        {
                            continue;
                        }

                        cost = freed;
                        free = freeing.Moves;
                    }
                    else if (Allowed(color, to))
                    {
                        cost = MoveCost(color, to);
                    }
                    else
                    {
                        continue;
                    }

                    if (cost < -1e-9 && (best is null || cost < best.Value.Cost))
                    {
                        best = (cost, color, to, free);
                    }
                }
            }

            if (best is not { } move)
            {
                return assigned;
            }

            Apply(move.Free);
            Move(move.Color, move.To);
        }
    }

    // What two tones shown on one hardware color lose, by their ΔE00 contrast.
    private static double Loss(double contrast) => Math.Min(StructureWeight * contrast, contrast + MaxStructureStep);

    // The ΔE00 contrast between two colors that the hardware palette can show: on a palette of grays (the Game Boy), a
    // difference of hue alone shows as none, so only their lightness counts.
    private static double ShownContrast(PaletteColorMetric.CieLab first, PaletteColorMetric.CieLab second, TargetColorPalette palette) =>
        palette.Grays
            ? Math.Sqrt(PaletteColorMetric.DistanceSquared(first with { A = 0, B = 0 }, second with { A = 0, B = 0 }))
            : Math.Sqrt(PaletteColorMetric.DistanceSquared(first, second));

    // Whether a color may show `to`: its nearest, or a color of its hue family.
    private static bool SameHue(PaletteColorMetric.CieLab color, TargetHardwareColor nearest, TargetHardwareColor to, TargetColorPalette palette)
    {
        if (to.Id == nearest.Id)
        {
            return true;
        }

        var target = palette.LabOf(to.Id);
        var colorChromatic = !PaletteColorMetric.IsGray(color);
        if (PaletteColorMetric.IsGray(target))
        {
            return !colorChromatic || PaletteColorMetric.IsGray(palette.LabOf(nearest.Id));
        }

        if (!colorChromatic)
        {
            return false;
        }

        return HueShift(color, target) <= MaxHueShift;
    }

    // Whether two colors are of one hue family: both gray, or both chromatic within MaxHueShift degrees.
    private static bool SameFamily(PaletteColorMetric.CieLab first, PaletteColorMetric.CieLab second)
    {
        var (firstChromatic, secondChromatic) = (!PaletteColorMetric.IsGray(first), !PaletteColorMetric.IsGray(second));
        return firstChromatic == secondChromatic && (!firstChromatic || HueShift(first, second) <= MaxHueShift);
    }

    private static double HueShift(PaletteColorMetric.CieLab first, PaletteColorMetric.CieLab second)
    {
        var shift = Math.Abs(Math.Atan2(first.B, first.A) - Math.Atan2(second.B, second.A)) * 180.0 / Math.PI;
        return Math.Min(shift, 360.0 - shift);
    }

    private static Dictionary<PaletteRgb, long> AggregateColorCounts(IEnumerable<PaletteColorSet> kindSets)
    {
        var counts = new Dictionary<PaletteRgb, long>();
        foreach (var set in kindSets)
        {
            foreach (var (color, count) in set.Colors)
            {
                var weighted = (long)count * set.Weight;
                counts[color] = counts.TryGetValue(color, out var existing) ? existing + weighted : weighted;
            }
        }

        return counts;
    }

    private int IdentityOf(PaletteRgb color, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map) =>
        HardwareOf(color, map).Id;

    private TargetHardwareColor HardwareOf(PaletteRgb color, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map) =>
        map is not null && map.TryGetValue(color, out var hw)
            ? hw
            : Natural(color);

    // The hardware a color shows before ramps separate it: the nearest, but the shared color's own (SharedHardwareOf).
    private TargetHardwareColor Natural(PaletteRgb color) =>
        color == sharedColor && sharedHardware is { } hardware ? hardware : profile.HardwarePalette.Nearest(color);

    // The hardware the shared background color shows. A forced one shows its nearest. A derived one may also show what
    // the ramps (ResolveRamps) of the colors one palette holds with it give it: those of each packed background set
    // that uses it, or of every set when one palette holds nearly all of them: when the kind has one palette, as on the
    // Master System, or when its other palettes take only some entries (PaletteEntries), as the sprite entries a Master
    // System scene may take beside its background palette (#4157), so that a tile there does not move the color every
    // other tile shows. So a tone that its nearest
    // would merge with it, and that has no near color of its own to move to, stays apart, such as a cave floor's two
    // shades, both nearest to one NES color (#4105). It never shows an unshared identity (#3992). Every palette shows
    // the shared color, so of those it shows the one that the fewest weighted pixels of the other colors of those
    // palettes are nearest to, its nearest among equals: a move that would merge more of another tone than it
    // separates is not made. A color of a set without the shared color shows its own entry, so it costs nothing.
    private TargetHardwareColor SharedHardwareOf(PaletteRgb shared, IReadOnlySet<int> unsharedIdentities)
    {
        var nearest = profile.HardwarePalette.Nearest(shared);
        if (sharedColorForced)
        {
            return nearest;
        }

        var packed = sets.Where(set => set.Kind == PaletteKind.Background && set.Palette is null).ToArray();
        var scopes = (profile.BackgroundPalettes == 1 || profile.PaletteEntries is not null
                ? [AggregateColorCounts(packed)]
                : packed.Select(set => AggregateColorCounts([set])))
            .Where(counts => counts.ContainsKey(shared))
            .ToArray();
        var others = scopes
            .SelectMany(counts => counts.Where(pair => pair.Key != shared))
            .GroupBy(pair => profile.HardwarePalette.Identity(pair.Key))
            .ToDictionary(group => group.Key, group => group.Sum(pair => pair.Value));
        return scopes
            .Select(counts => ResolveRamps(counts.Keys, [counts.Keys], profile.ColorsPerPalette)[shared])
            .Where(hardware => !unsharedIdentities.Contains(hardware.Id))
            .Append(nearest)
            .Distinct()
            .OrderBy(hardware => others.GetValueOrDefault(hardware.Id))
            .ThenByDescending(hardware => hardware.Id == nearest.Id)
            .ThenBy(hardware => hardware.Id)
            .First();
    }

    private PaletteRgb DisplayColor(PaletteRgb color, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map) =>
        HardwareOf(color, map).Color;

    private int[] OpaqueEntries(PaletteSlot slot) =>
        Enumerable.Range(0, profile.ColorsPerPalette).Where(index => !slot.Reserved.Contains(index)).ToArray();

    private void PlaceSingleColor(
        PaletteRgb color,
        PaletteSlot slot,
        int[] opaque,
        Dictionary<PaletteRgb, PaletteEntryRef> entries,
        PaletteRgb?[] palette)
    {
        var entry = opaque[SingleColorOrdinal(color, opaque.Length)];
        entries.Add(color, new PaletteEntryRef(slot.Index, entry));
        palette[entry] = color;
    }

    private int SingleColorOrdinal(PaletteRgb color, int opaqueEntries) =>
        Math.Clamp(
            profile.SingleColorRampEntry?.Invoke(color, opaqueEntries) ?? (255 - color.Luminance) * opaqueEntries / 256,
            0,
            opaqueEntries - 1);

    private static int Saturation(PaletteRgb color) =>
        Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));

    // Entries in hardware order: the shared color at entry 0, then the palette's colors in the entries
    // that are not reserved.
    private IEnumerable<(int Index, PaletteRgb Source, TargetHardwareColor Hardware)> EntriesOf(PaletteSlot slot)
    {
        if (slot.SharedColor is { } shared && slot.SharedHardware is { } sharedHardware)
        {
            yield return (0, shared, sharedHardware);
        }

        var free = Enumerable.Range(0, profile.ColorsPerPalette).Where(index => !slot.Reserved.Contains(index));
        foreach (var (index, entry) in free.Zip(slot.Entries))
        {
            yield return (index, entry.Source, entry.Hardware);
        }
    }

    private PlannedPalette ToPlannedPalette(PaletteSlot slot)
    {
        var entries = new PaletteRgb?[profile.ColorsPerPalette];
        var hardware = new TargetHardwareColor?[profile.ColorsPerPalette];
        foreach (var (index, source, hw) in EntriesOf(slot))
        {
            entries[index] = source;
            hardware[index] = hw;
        }

        foreach (var (index, item) in slot.FixedEntries)
        {
            entries[index] = item.Source;
            hardware[index] = item.Hardware;
        }

        return new PlannedPalette(slot.Index, entries, hardware);
    }

    private HashSet<int> IdentitiesOf(PaletteSlot slot) =>
        slot.Entries.Select(entry => entry.Hardware.Id).ToHashSet();

    internal static IEnumerable<PaletteRgb?> BackgroundByUse(IEnumerable<PaletteColorSet> sets)
    {
        // A kept set's colors take entries of their own (#3478): the shared color stays the other sets'.
        var counts = sets
            .Where(set => set.Kind == PaletteKind.Background && set.Palette is null)
            .SelectMany(set => set.Colors.Select(pair => (Color: pair.Key, Count: (long)pair.Value * set.Weight)))
            .GroupBy(item => item.Color)
            .Select(group => new KeyValuePair<PaletteRgb, long>(group.Key, group.Sum(item => item.Count)))
            .ToArray();
        return ByUse(counts).Select(pair => (PaletteRgb?)pair.Key);
    }

    // Prefer a shareable identity, falling back to the most used color when all are excluded.
    private PaletteRgb? MostUsedColor(IReadOnlySet<int> unshared)
    {
        var byUse = BackgroundByUse(sets).ToArray();
        return byUse.FirstOrDefault(color => !unshared.Contains(profile.HardwarePalette.Identity(color!.Value)), byUse.FirstOrDefault());
    }

    // Most used first, then lighter, then lower RGB.
    private static IEnumerable<KeyValuePair<PaletteRgb, TCount>> ByUse<TCount>(IEnumerable<KeyValuePair<PaletteRgb, TCount>> colors)
        where TCount : IComparable<TCount> =>
        colors
            .OrderByDescending(pair => pair.Value)
            .ThenByDescending(pair => PaletteColorMetric.ToLab(pair.Key).L)
            .ThenBy(pair => pair.Key.Key);

    // A forced shared color stands for every color with its effective identity; a derived one only for itself.
    private bool IsShared(PaletteKind kind, PaletteRgb color, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map) =>
        kind == PaletteKind.Background
        && sharedColor is { } shared
        && (sharedColorForced ? IdentityOf(shared, map) == IdentityOf(color, map) : shared == color);

    // Whether a background color's hardware is the shared color's, which entry 0 of every background palette shows.
    private bool ShowsShared(PaletteKind kind, PaletteRgb color, IReadOnlyDictionary<PaletteRgb, TargetHardwareColor>? map) =>
        kind == PaletteKind.Background && sharedColor is { } shared && IdentityOf(shared, map) == IdentityOf(color, map);

    private static string Signature(IEnumerable<int> identities) =>
        string.Join(",", identities.Order().Select(identity => identity.ToString("X6")));

    private static string Sequence(IEnumerable<PaletteRgb> colors) =>
        string.Join(",", colors.Select(color => color.Key.ToString("X6")));

    private sealed record Requirement(PaletteColorSet Set, IReadOnlyList<PaletteRgb> Colors, HashSet<int> Mask);

    private enum PackResult
    {
        Packed,
        Impossible,
        Abandoned,
    }

    // Orders identity masks by the number whose bits they set: the higher identity decides first.
    private sealed class MaskValueComparer : IComparer<HashSet<int>>
    {
        public static MaskValueComparer Instance { get; } = new();

        public int Compare(HashSet<int>? left, HashSet<int>? right)
        {
            var a = left!.OrderDescending().ToArray();
            var b = right!.OrderDescending().ToArray();
            for (var index = 0; index < Math.Min(a.Length, b.Length); index++)
            {
                if (a[index] != b[index])
                {
                    return a[index].CompareTo(b[index]);
                }
            }

            return a.Length.CompareTo(b.Length);
        }
    }

    private sealed class PaletteSlot(int index, int capacity, IReadOnlySet<int> reserved, PaletteRgb? sharedColor, TargetHardwareColor? sharedHardware)
    {
        public int Index { get; } = index;

        public int Capacity { get; } = capacity;

        public IReadOnlySet<int> Reserved { get; } = reserved;

        public PaletteRgb? SharedColor { get; } = sharedColor;

        public TargetHardwareColor? SharedHardware { get; } = sharedHardware;

        // Colors in entry order (after the shared and reserved entries).
        public List<(PaletteRgb Source, TargetHardwareColor Hardware)> Entries { get; } = [];

        public List<PaletteRgb> Colors { get; } = [];

        // Entries placed by a fixed layout rather than by packing.
        public SortedDictionary<int, (PaletteRgb Source, TargetHardwareColor Hardware)> FixedEntries { get; } = [];

        public void Add(PaletteRgb source, TargetHardwareColor hardware)
        {
            Entries.Add((source, hardware));
            Colors.Add(source);
        }

        public void ReplaceSource(int index, PaletteRgb source)
        {
            Entries[index] = (source, Entries[index].Hardware);
            Colors[index] = source;
        }

        public void Reorder(IEnumerable<(PaletteRgb Source, TargetHardwareColor Hardware)> ordered)
        {
            var items = ordered.ToArray();
            Entries.Clear();
            Colors.Clear();
            foreach (var (source, hardware) in items)
            {
                Entries.Add((source, hardware));
                Colors.Add(source);
            }
        }

        public void Truncate(int count)
        {
            if (count < Entries.Count)
            {
                Entries.RemoveRange(count, Entries.Count - count);
                Colors.RemoveRange(count, Colors.Count - count);
            }
        }
    }
}
