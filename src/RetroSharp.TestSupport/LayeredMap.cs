namespace RetroSharp.TestSupport;

/// <summary>A layer of a <see cref="LayeredMap"/>: its name, its parallax factors and its tiles.</summary>
internal sealed record MapLayer(string Name, double X, double Y, int[] Gids);

/// <summary>
/// A Tiled map of 8x8 tiles of one color each, whose layers meet where the camera starts, so that one of factor f lies f
/// times the camera further, and the picture that Tiled's rule alone gives of it.
/// </summary>
internal static class LayeredMap
{
    // Three tiles that do not change, one that turns from white to magenta, its second drawing and one without a pixel.
    internal const int Red = 1, Green = 2, Blue = 3, Blinking = 4, Hole = 6;

    private static readonly byte[][] Tones = [[0, 0, 0], [255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 255], [255, 0, 255], [0, 0, 0]];

    /// <summary>Tiles without a pattern, so a cell that stays from another place shows.</summary>
    internal static int[] Mixed(int count, int seed, params int[] gids)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => gids[random.Next(gids.Length)])];
    }

    /// <summary>Rows of tiles in a layer of 40.</summary>
    internal static int[] Strip(int columns, int seed, int first, int rows) =>
        [.. new int[columns * first], .. Mixed(columns * rows, seed, Red, Green, Blue), .. new int[columns * (40 - first - rows)]];

    /// <summary>Four layers on rows of their own above and below the scene, the last one at a given speed.</summary>
    internal static MapLayer[] Landscape(int columns, double near) =>
    [
        new("sky", 0, 1, Strip(columns, 1, 0, 3)),
        new("ridge", -0.5, 1, Strip(columns, 2, 3, 4)),
        new("trees", 0.6, 1, Strip(columns, 3, 7, 5)),
        new("scene", 1, 1, Strip(columns, 4, 12, 9)),
        new("near", near, 1, Strip(columns, 5, 21, 19)),
    ];

    /// <summary>Writes the map at <paramref name="path"/>, for a screen of some pixels, with its tileset beside it.</summary>
    internal static void Write(string path, int columns, (int Width, int Height) screen, MapLayer[] layers, string coin = "", string slice = "", int streamY = 0)
    {
        var rows = layers[0].Gids.Length / columns;
        File.WriteAllText(path, FormattableString.Invariant($$"""
            <map backgroundcolor="#000000" orientation="orthogonal" width="{{columns}}" height="{{rows}}" tilewidth="8" tileheight="8" parallaxoriginx="{{screen.Width / 2}}" parallaxoriginy="{{screen.Height / 2}}">
             <properties><property name="retrosharpStreamY" type="int" value="{{streamY}}"/>{{slice}}</properties>
             <tileset firstgid="1" name="tones" tilewidth="8" tileheight="8" tilecount="6" columns="6">
              <image source="tones.png" width="48" height="8"/>
              <tile id="0"><properties>{{coin}}</properties></tile>
              <tile id="3"><animation><frame tileid="3" duration="17"/><frame tileid="4" duration="17"/></animation></tile>
              <tile id="5"><properties><property name="name" value="hole"/></properties></tile>
             </tileset>
             {{string.Join('\n', layers.Select(layer => FormattableString.Invariant($"""
             <layer name="{layer.Name}" parallaxx="{layer.X}" parallaxy="{layer.Y}" width="{columns}" height="{rows}"><data encoding="csv">{string.Join(',', layer.Gids)}</data></layer>
             """)))}}
            </map>
            """));
        TestPng.Write(
            Path.Combine(Path.GetDirectoryName(path)!, "tones.png"), 48, 8,
            (x, _) => x / 8 + 1 is var tile && tile == Hole ? null : (Tones[tile][0], Tones[tile][1], Tones[tile][2]));
    }

    /// <summary>
    /// The red, green and blue of each pixel the screen shows with the camera at a place, by the front layer with a tile,
    /// with the tile that changes at its second drawing or not.
    /// </summary>
    internal static byte[] Shown((int Width, int Height) screen, int columns, int cameraX, int cameraY, bool second, params MapLayer[] layers)
    {
        var picture = new byte[screen.Width * screen.Height * 3];
        for (var y = 0; y < screen.Height; y++)
        {
            for (var x = 0; x < screen.Width; x++)
            {
                var tile = layers.Reverse().Select(layer =>
                {
                    var (column, row) = (((int)Math.Floor(layer.X * cameraX + 0.5) + x) >> 3, ((int)Math.Floor(layer.Y * cameraY + 0.5) + y) >> 3);
                    var gid = column >= 0 && column < columns && row >= 0 && row < layer.Gids.Length / columns ? layer.Gids[row * columns + column] : 0;
                    return gid == Hole ? 0 : gid;
                }).FirstOrDefault(gid => gid != 0);
                Tones[tile == Blinking && second ? Blinking + 1 : tile].CopyTo(picture, (y * screen.Width + x) * 3);
            }
        }

        return picture;
    }
}
