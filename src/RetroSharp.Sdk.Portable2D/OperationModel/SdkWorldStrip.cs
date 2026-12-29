namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>One world column of a strip: the image tile column it shows, and whether it is a border.</summary>
/// <param name="SourceColumn">The tile column of the image, or of its mirror when <paramref name="Mirrored"/>.</param>
/// <param name="Mirrored">Whether the column comes from the image mirrored left to right.</param>
/// <param name="Border">Whether the column belongs to a border, which is solid.</param>
public readonly record struct SdkWorldStripColumn(int SourceColumn, bool Mirrored, bool Border);

/// <summary>
/// Target-neutral rules of <c>Scene.Strip(path, border, fill, end)</c>: a world composed from one
/// image for the screen it shows. Across the visible columns it lays the start border, the fill
/// repeated over the rest, and the end border, which is the start border mirrored unless the image
/// gives its own. The strip repeats vertically, so it lowers to an ordinary world the width of the
/// screen that repeats every image height.
/// </summary>
/// <remarks>
/// The start border is the image's left <c>border</c> pixels and the fill the next <c>fill</c>
/// pixels; an explicit end border is the image's right <c>end</c> pixels. A fill that does not
/// divide the columns between the borders is centred: whole copies sit in the middle and the
/// leftover columns split between both sides, so the borders stay at the screen edges. Columns
/// left of the first visible one, under a blank the target keeps while it scrolls, repeat the
/// start border's outer column.
/// </remarks>
public static class SdkWorldStrip
{
    /// <summary>The source spelling of the declaration.</summary>
    public const string Declaration = "Scene.Strip";

    private const int TilePixels = 8;

    public static string ResolveImage(string path, string platform, SourceSpan at)
    {
        var imagePath = PlatformAssetPathResolver.ResolveImageVariant(path, platform);
        if (!File.Exists(imagePath))
        {
            var image = Path.GetFileName(imagePath);
            throw Diagnostics.Error(at, DiagnosticCodes.ResourceFileInvalid,
                $"{Declaration} image '{image}' does not exist. Correct the path or add a PNG there.")
                .WithNotes([new DiagnosticNote(ResourceFiles.Whole(imagePath), $"image '{image}' expected here")]);
        }

        return imagePath;
    }

    /// <summary>
    /// The world columns of a strip, left to right, for a screen <paramref name="columns"/> wide
    /// whose first visible column is <paramref name="firstColumn"/>. Errors are placed <paramref name="at"/>,
    /// the author's <c>Scene.Strip</c> call, noting <paramref name="imagePath"/> when the image's dimensions conflict.
    /// </summary>
    public static IReadOnlyList<SdkWorldStripColumn> Layout(
        string target,
        string imagePath,
        int imageWidth,
        int border,
        int fill,
        int end,
        int columns,
        int firstColumn,
        SourceSpan at)
    {
        var image = Path.GetFileName(imagePath);
        RequireSlice(at, image, "border", border, allowsZero: true);
        RequireSlice(at, image, "fill", fill, allowsZero: false);
        RequireSlice(at, image, "end", end, allowsZero: true);
        if (imageWidth % TilePixels != 0)
        {
            throw ImageError(
                at,
                image,
                imagePath,
                DiagnosticCodes.ResourceContentInvalid,
                $"{Declaration} image '{image}' must be a multiple of {TilePixels} pixels wide, not {imageWidth}.");
        }

        if (border + fill + end > imageWidth)
        {
            throw ImageError(
                at,
                image,
                imagePath,
                DiagnosticCodes.SdkArgumentOutOfRange,
                $"{Declaration} slices of '{image}' take {border + fill + end} pixels, but the image is {imageWidth} pixels wide.");
        }

        var imageColumns = imageWidth / TilePixels;
        var startColumns = border / TilePixels;
        var fillColumns = fill / TilePixels;
        var mirrorsEnd = end == 0;
        var endColumns = mirrorsEnd ? startColumns : end / TilePixels;
        var visible = columns - firstColumn;
        var interior = visible - startColumns - endColumns;
        if (interior < fillColumns)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"Target '{target}' shows {visible} columns, too few for the {Declaration} borders of '{image}' and one fill ({startColumns + fillColumns + endColumns} columns).");
        }

        var leftover = interior % fillColumns;
        var leftPart = leftover / 2;
        var layout = new SdkWorldStripColumn[columns];
        for (var x = 0; x < columns; x++)
        {
            var visibleX = x - firstColumn;
            layout[x] = visibleX switch
            {
                < 0 => new SdkWorldStripColumn(0, Mirrored: false, Border: true),
                _ when visibleX < startColumns => new SdkWorldStripColumn(visibleX, Mirrored: false, Border: true),
                _ when visibleX < startColumns + interior => new SdkWorldStripColumn(
                    startColumns + (((visibleX - startColumns - leftPart) % fillColumns) + fillColumns) % fillColumns,
                    Mirrored: false,
                    Border: false),
                // The end border's column j is the start border's column endColumns - 1 - j mirrored,
                // which the mirrored image holds at imageColumns - endColumns + j; an explicit end
                // border is the image's own right columns.
                _ => new SdkWorldStripColumn(
                    imageColumns - endColumns + (visibleX - startColumns - interior),
                    Mirrored: mirrorsEnd,
                    Border: true),
            };
        }

        return layout;
    }

    /// <summary>
    /// The strip as a logical map: the image as a tileset, its mirror as a second one when the end
    /// border mirrors the start, and a world the screen's width and the image's height.
    /// </summary>
    public static LogicalTiledMap Compose(
        string target,
        string imagePath,
        int imageWidth,
        int imageHeight,
        int border,
        int fill,
        int end,
        int columns,
        int firstColumn,
        SourceSpan at)
    {
        var image = Path.GetFileName(imagePath);
        var layout = Layout(target, imagePath, imageWidth, border, fill, end, columns, firstColumn, at);
        if (imageHeight % TilePixels != 0 || imageHeight == 0)
        {
            throw ImageError(
                at,
                image,
                imagePath,
                DiagnosticCodes.ResourceContentInvalid,
                $"{Declaration} image '{image}' must be a positive multiple of {TilePixels} pixels tall, not {imageHeight}.");
        }

        var imageColumns = imageWidth / TilePixels;
        var rows = imageHeight / TilePixels;
        if (rows > SdkVerticalRepeat.MaximumHeight)
        {
            throw ImageError(
                at,
                image,
                imagePath,
                DiagnosticCodes.ResourceLimitExceeded,
                $"{Declaration} image '{image}' is {rows} rows tall; a scene repeats vertically only up to {SdkVerticalRepeat.MaximumHeight} rows.");
        }

        var tileCount = imageColumns * rows;
        var noFlags = new Dictionary<int, WorldTileFlags>();
        var tilesets = new List<LogicalTileset>
        {
            new(1, image, TilePixels, TilePixels, tileCount, imageColumns, imagePath, noFlags),
        };
        if (end == 0)
        {
            tilesets.Add(new LogicalTileset(1 + tileCount, $"{image} mirrored", TilePixels, TilePixels, tileCount, imageColumns, imagePath, noFlags, mirrorsImageX: true));
        }

        var gids = new uint[columns * rows];
        var flags = new WorldTileFlags[columns * rows];
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
            {
                var column = layout[x];
                var tileset = column.Mirrored ? tilesets[1] : tilesets[0];
                gids[y * columns + x] = checked((uint)(tileset.FirstGid + y * imageColumns + column.SourceColumn));
                flags[y * columns + x] = column.Border ? WorldTileFlags.Solid : WorldTileFlags.Empty;
            }
        }

        var geometry = new LogicalTiledMapGeometry(
            sourceWidth: columns,
            sourceHeight: rows,
            tileScaleX: 1,
            tileScaleY: 1,
            worldY: 0,
            worldHeight: rows,
            streamY: 0,
            width: columns,
            height: rows,
            expandedWorldY: 0,
            backgroundWidth: columns,
            backgroundHeight: rows,
            backgroundOffsetY: 0);
        return new LogicalTiledMap(tilesets, backgroundGids: null, gids, flags, geometry)
        {
            MapAt = at,
            WorldLayerAt = at,
        };
    }

    private static void RequireSlice(SourceSpan at, string image, string name, int pixels, bool allowsZero)
    {
        if (pixels < 0 || (!allowsZero && pixels == 0) || pixels % TilePixels != 0)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkArgumentOutOfRange,
                $"{Declaration} {name} of '{image}' must be a {(allowsZero ? "" : "positive ")}multiple of {TilePixels} pixels, not {pixels}.");
        }
    }

    private static CompilerDiagnosticException ImageError(
        SourceSpan at,
        string image,
        string imagePath,
        string code,
        string message) =>
        Diagnostics.Error(at, code, message)
            .WithNotes([new DiagnosticNote(ResourceFiles.Whole(imagePath), $"image '{image}' read here")]);
}
