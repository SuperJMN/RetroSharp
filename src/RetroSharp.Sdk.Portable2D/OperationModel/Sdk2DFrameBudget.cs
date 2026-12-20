namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The most non-optional hardware sprites a single draw puts on any one scanline, with the sprite it draws,
/// the actor drawing it when the draw runs inside an <c>ActorSlots</c> actor's <c>Draw</c>, and its source span.
/// </summary>
public sealed record Sdk2DSingleDrawScanline(
    string SpriteId,
    int Sprites,
    SourceSpan Span = default,
    string? Actor = null);

public sealed class Sdk2DFrameBudget
{
    public static Sdk2DFrameBudget Empty { get; } = new();

    public Sdk2DFrameBudget(
        int hardwareSprites = 0,
        SpriteSizeMode spriteSizeModes = SpriteSizeMode.None,
        IReadOnlyDictionary<int, int>? hardwareSpritesByScanline = null,
        SourceSpan span = default,
        Sdk2DSingleDrawScanline? widestSingleDraw = null)
        : this(
            hardwareSprites,
            spriteSizeModes,
            hardwareSpritesByScanline?.ToDictionary() ?? new Dictionary<int, int>(),
            span,
            (hardwareSpritesByScanline ?? new Dictionary<int, int>()).ToDictionary(pair => pair.Key, _ => span),
            SizeModeList(spriteSizeModes).ToDictionary(mode => mode, _ => span),
            widestSingleDraw)
    {
    }

    private Sdk2DFrameBudget(
        int hardwareSprites,
        SpriteSizeMode spriteSizeModes,
        Dictionary<int, int> hardwareSpritesByScanline,
        SourceSpan span,
        Dictionary<int, SourceSpan> scanlineSpans,
        Dictionary<SpriteSizeMode, SourceSpan> sizeModeSpans,
        Sdk2DSingleDrawScanline? widestSingleDraw)
    {
        Span = span;
        HardwareSprites = hardwareSprites;
        SpriteSizeModes = spriteSizeModes;
        HardwareSpritesByScanline = hardwareSpritesByScanline;
        this.scanlineSpans = scanlineSpans;
        this.sizeModeSpans = sizeModeSpans;
        WidestSingleDraw = widestSingleDraw;
    }

    private readonly Dictionary<int, SourceSpan> scanlineSpans;
    private readonly Dictionary<SpriteSizeMode, SourceSpan> sizeModeSpans;

    /// <summary>
    /// The draw call that completed the sprite total: the last draw added, or of two joined budgets the one that needs
    /// more sprites. Each limit is reported at the draw that caused it, so scanlines and size modes keep their own
    /// spans (<see cref="ScanlineSpan"/>, <see cref="SizeModeSpan"/>).
    /// </summary>
    public SourceSpan Span { get; }

    public int HardwareSprites { get; }

    public SpriteSizeMode SpriteSizeModes { get; }

    public IReadOnlyDictionary<int, int> HardwareSpritesByScanline { get; }

    /// <summary>The single draw that puts the most non-optional hardware sprites on one scanline, or null when none does.</summary>
    public Sdk2DSingleDrawScanline? WidestSingleDraw { get; }

    /// <summary>The last draw that put sprites on the scanline.</summary>
    public SourceSpan ScanlineSpan(int scanline) => scanlineSpans.GetValueOrDefault(scanline);

    /// <summary>The first draw that brought the size mode.</summary>
    public SourceSpan SizeModeSpan(SpriteSizeMode mode) => sizeModeSpans.GetValueOrDefault(mode);

    public static IEnumerable<SpriteSizeMode> SizeModeList(SpriteSizeMode modes) =>
        new[] { SpriteSizeMode.Sprite8x8, SpriteSizeMode.Sprite8x16, SpriteSizeMode.Sprite16x16 }.Where(mode => modes.HasFlag(mode));

    public bool IsEmpty => HardwareSprites == 0 && SpriteSizeModes == SpriteSizeMode.None && HardwareSpritesByScanline.Count == 0 && WidestSingleDraw is null;

    public Sdk2DFrameBudget At(SourceSpan span) =>
        IsEmpty
            ? this
            : new Sdk2DFrameBudget(
                HardwareSprites,
                SpriteSizeModes,
                HardwareSpritesByScanline,
                span,
                WidestSingleDraw is null ? null : WidestSingleDraw with { Span = span });

    /// <summary>Updates the single-draw scanline entry with the sprite's authored display name and enclosing actor, if any.</summary>
    public Sdk2DFrameBudget WithSingleDrawContext(string spriteName, string? actor) =>
        WidestSingleDraw is null
            ? this
            : new Sdk2DFrameBudget(
                HardwareSprites,
                SpriteSizeModes,
                HardwareSpritesByScanline.ToDictionary(),
                Span,
                scanlineSpans.ToDictionary(),
                sizeModeSpans.ToDictionary(),
                WidestSingleDraw with { SpriteId = spriteName, Actor = actor });

    public Sdk2DFrameBudget Add(Sdk2DFrameBudget other)
    {
        var scanlineCounts = HardwareSpritesByScanline.ToDictionary();
        var lineSpans = scanlineSpans.ToDictionary();
        foreach (var (scanline, count) in other.HardwareSpritesByScanline)
        {
            scanlineCounts[scanline] = SaturatingAdd(scanlineCounts.GetValueOrDefault(scanline), count);
            lineSpans[scanline] = other.scanlineSpans[scanline];
        }

        return new Sdk2DFrameBudget(
            SaturatingAdd(HardwareSprites, other.HardwareSprites),
            SpriteSizeModes | other.SpriteSizeModes,
            scanlineCounts,
            other.IsEmpty ? Span : other.Span,
            lineSpans,
            other.sizeModeSpans.Concat(sizeModeSpans).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value),
            Wider(WidestSingleDraw, other.WidestSingleDraw));
    }

    private static int SaturatingAdd(int a, int b) =>
        a == int.MaxValue || b == int.MaxValue || a > int.MaxValue - b ? int.MaxValue : a + b;

    // The pointwise upper bound: what fails for either budget fails for the join, and Add distributes over it.
    public Sdk2DFrameBudget Join(Sdk2DFrameBudget other)
    {
        var scanlineCounts = HardwareSpritesByScanline.ToDictionary();
        var lineSpans = scanlineSpans.ToDictionary();
        foreach (var (scanline, count) in other.HardwareSpritesByScanline)
        {
            if (count > scanlineCounts.GetValueOrDefault(scanline))
            {
                scanlineCounts[scanline] = count;
                lineSpans[scanline] = other.scanlineSpans[scanline];
            }
        }

        return new Sdk2DFrameBudget(
            Math.Max(HardwareSprites, other.HardwareSprites),
            SpriteSizeModes | other.SpriteSizeModes,
            scanlineCounts,
            other.HardwareSprites > HardwareSprites ? other.Span : Span,
            lineSpans,
            other.sizeModeSpans.Concat(sizeModeSpans).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value),
            Wider(WidestSingleDraw, other.WidestSingleDraw));
    }

    private static Sdk2DSingleDrawScanline? Wider(Sdk2DSingleDrawScanline? first, Sdk2DSingleDrawScanline? second) =>
        first is null ? second
        : second is null ? first
        : second.Sprites > first.Sprites ? second
        : first;

    public bool SameAs(Sdk2DFrameBudget other)
    {
        return HardwareSprites == other.HardwareSprites
            && SpriteSizeModes == other.SpriteSizeModes
            && HardwareSpritesByScanline.Count == other.HardwareSpritesByScanline.Count
            && HardwareSpritesByScanline.All(pair => other.HardwareSpritesByScanline.TryGetValue(pair.Key, out var count) && count == pair.Value);
    }
}
