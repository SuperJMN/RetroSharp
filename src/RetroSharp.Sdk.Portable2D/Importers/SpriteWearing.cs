namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// What a game may read of a character while it wears the variants its files show (<see cref="AsepriteFile.Wearing"/>): the
/// frames of the file a console loads and those of each pair of its animations that plays one over the other.
/// </summary>
internal sealed record SpriteWearing(SpriteWearingFrames Own, IReadOnlyList<(string Over, string Under, SpriteWearingFrames Frames, string? Problem)> Overs)
{
    /// <summary>
    /// That of <paramref name="files"/>, of which <paramref name="loaded"/> is the one read, with the points
    /// <paramref name="named"/>, each with the part whose variant it is of, or null. A point that some game cannot read has no
    /// places.
    /// </summary>
    public static SpriteWearing Of(IReadOnlyList<AsepriteFile> files, AsepriteFile loaded, IReadOnlyList<(string Name, string? Part)> named)
    {
        var problems = SpriteArt.Points(files).ToDictionary(point => point.Name, point => point.Problems.Count > 0 ? point.Problems[0].Message : null, StringComparer.Ordinal);
        return new SpriteWearing(Read(loaded.Frames),
            [.. SpriteArt.Overs(files).Select(pair => (pair.Over, pair.Under, Read(pair.Files.Single(file => file.File.SourcePath == loaded.SourcePath).Over.Frames), pair.Problems.FirstOrDefault()?.Message))]);

        SpriteWearingFrames Read(IReadOnlyList<AsepriteFrame> frames)
        {
            var known = (loaded with { Frames = frames }).ShownPoints.ToDictionary(point => point.Name, point => point.Places, StringComparer.Ordinal);
            return new SpriteWearingFrames(frames, [.. named.Select(point => point.Name).Distinct().Select(name => (problems.TryGetValue(name, out var problem) ? problem : NotWorn(name)) is { } unread
                ? new SpritePoint(name, [], [], unread)
                : new SpritePoint(name, [.. known[name].Select(place => place!.Value.X)], [.. known[name].Select(place => place!.Value.Y)], null))]);
        }

        // Only other variants of the part have the point.
        string NotWorn(string name)
        {
            var part = named.First(point => point.Name == name && point.Part is not null).Part;
            var worn = files.SelectMany(file => file.Variants).First(variant => variant.Visible && variant.Part == part);
            var place = name[(part!.Length + 1)..];
            return $"'{Path.GetFileName(loaded.SourcePath)}': point '{name}' is not marked with variant '{worn.Path}'; add layer 'points/{worn.Path}/{place}', or 'points/{name}' for every variant without one of its own.";
        }
    }
}

/// <summary>Some frames of a character and the places of its points in them.</summary>
internal sealed record SpriteWearingFrames(IReadOnlyList<AsepriteFrame> Frames, IReadOnlyList<SpritePoint> Points)
{
    /// <summary>
    /// Whether <paramref name="other"/>, the same frames with another variant of <paramref name="part"/>, draws the part alike
    /// in <paramref name="frame"/>, between the same layers of the rest, and has the points in the same places. Neither depends
    /// on the variants of the other parts, hidden layers being counted too.
    /// </summary>
    public bool SameAs(SpriteWearingFrames other, int frame, string part)
    {
        if (ReferenceEquals(this, other)) return true;
        return Drawn(this).SequenceEqual(Drawn(other), Drawing.Same)
            && Points.Zip(other.Points).All(point => Place(point.First) == Place(point.Second));

        (int, int)? Place(SpritePoint point) => point.Problem is null ? (point.X[frame], point.Y[frame]) : null;

        IEnumerable<Drawing> Drawn(SpriteWearingFrames wearing)
        {
            var before = 0;
            foreach (var cel in wearing.Frames[frame].Cels)
            {
                if (cel.Layer.Part != part) before++;
                else if (AsepriteOver.Draws(cel)) yield return new Drawing(before, cel);
            }
        }
    }

    // A drawing of the part and how many of the other parts' lie behind it.
    private sealed record Drawing(int Before, AsepriteCel Cel)
    {
        public static readonly IEqualityComparer<Drawing> Same = EqualityComparer<Drawing>.Create(
            (one, two) => (one!.Before, one.Cel.X, one.Cel.Y, one.Cel.Width, one.Cel.Height) == (two!.Before, two.Cel.X, two.Cel.Y, two.Cel.Width, two.Cel.Height)
                && one.Cel.Pixels.SequenceEqual(two.Cel.Pixels));
    }
}
