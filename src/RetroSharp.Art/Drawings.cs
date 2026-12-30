namespace RetroSharp.Art;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The drawings of a file: each cel without its empty border, numbered so that the same pixels, as they are or flipped, have
/// one number in every frame and layer. The mark of a point is no drawing.
/// </summary>
internal sealed class Drawings
{
    /// <summary>
    /// A drawing where a cel shows it: its flips from the first cel that has it, and its corner from the box's. A cel with no
    /// visible pixel is none.
    /// </summary>
    public sealed record Placed(AsepriteCel Cel, int Number, bool FlipX, bool FlipY, int X, int Y, int Width, int Height);

    public Drawings(AsepriteFile file)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var origin = file.Box is { } box ? (X: box.OriginX, Y: box.OriginY) : (X: 0, Y: 0);
        Frames = [.. file.Frames.Select(frame => (IReadOnlyList<Placed>)[.. frame.Cels.Where(cel => !cel.Layer.IsPoint).Select(Place).OfType<Placed>()])];

        Placed? Place(AsepriteCel cel)
        {
            var visible = Enumerable.Range(0, cel.Pixels.Count).Where(index => cel.Pixels[index].A > 0).ToArray();
            if (visible.Length == 0) return null;
            var (left, right) = (visible.Min(index => index % cel.Width), visible.Max(index => index % cel.Width));
            var (top, bottom) = (visible[0] / cel.Width, visible[^1] / cel.Width);
            var (width, height) = (right - left + 1, bottom - top + 1);
            Placed As(int number, bool flipX, bool flipY) =>
                new(cel, number, flipX, flipY, cel.X + left - origin.X, cel.Y + top - origin.Y, width, height);

            foreach (var (flipX, flipY) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                if (numbers.TryGetValue(Key(flipX, flipY), out var known)) return As(known, flipX, flipY);
            }

            numbers[Key(false, false)] = numbers.Count + 1;
            return As(numbers.Count, false, false);

            string Key(bool flipX, bool flipY)
            {
                var bytes = new List<byte>(width * height * 4);
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var pixel = cel.Pixels[((flipY ? bottom - y : top + y) * cel.Width) + (flipX ? right - x : left + x)];
                        bytes.AddRange(pixel.A == 0 ? [0, 0, 0, 0] : [pixel.R, pixel.G, pixel.B, pixel.A]);
                    }
                }

                return $"{width} {Convert.ToBase64String([.. bytes])}";
            }
        }
    }

    /// <summary>What each frame shows, from back to front, hidden layers included.</summary>
    public IReadOnlyList<IReadOnlyList<Placed>> Frames { get; }
}
