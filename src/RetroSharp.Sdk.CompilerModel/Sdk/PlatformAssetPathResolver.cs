namespace RetroSharp.Sdk.CompilerModel;

public readonly record struct ResolvedAssetPath(string Path, bool IsPlatformVariant);

public static class PlatformAssetPathResolver
{
    /// <summary>The extension of an Aseprite file, an image whose variants a platform picks as it does a PNG's.</summary>
    public const string AsepriteExtension = ".aseprite";

    public static string ResolveImageVariant(string path, string platform) =>
        ResolveImage(path, platform).Path;

    public static ResolvedAssetPath ResolveImage(string path, string platform)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(AsepriteExtension, StringComparison.OrdinalIgnoreCase))
        {
            return new(path, IsPlatformVariant: false);
        }

        if (TryResolveVariant(path, platform, out var variant))
        {
            return new(variant, IsPlatformVariant: true);
        }

        // A profile of another target (Game Gear -> Master System, ADR 0013) shares its family's
        // richer art before falling back to the unsuffixed portable image.
        foreach (var family in FamilyFallbackPlatforms(platform))
        {
            if (TryResolveVariant(path, family, out variant))
            {
                return new(variant, IsPlatformVariant: false);
            }
        }

        if (File.Exists(path))
        {
            return new(path, IsPlatformVariant: false);
        }

        var fallbacks = ArtFallbackPlatforms(platform);
        if (fallbacks.Count == 0)
        {
            return new(path, IsPlatformVariant: false);
        }

        // The unsuffixed file is the art meant for every target, so it comes before another
        // platform's variant.
        var unsuffixed = Unsuffixed(path);
        if (File.Exists(unsuffixed))
        {
            return new(unsuffixed, IsPlatformVariant: false);
        }

        foreach (var fallback in fallbacks)
        {
            if (TryResolveVariant(path, fallback, out variant))
            {
                return new(variant, IsPlatformVariant: false);
            }
        }

        return new(path, IsPlatformVariant: false);
    }

    /// <summary>The platforms that pick a file of their own.</summary>
    public static IReadOnlyList<string> Platforms { get; } = ["gb", "nes", "sms", "gg", "md"];

    /// <summary>
    /// Every file any platform reads for <paramref name="path"/>: the path itself and the variant each platform picks,
    /// since a target may read another platform's variant (Master System draws and plays NES and Game Boy files).
    /// </summary>
    public static IEnumerable<string> FilesRead(string path) =>
        Platforms.SelectMany(platform => new[] { ResolveImageVariant(path, platform), ResolveVariant(path, platform) })
            .Append(path)
            .Distinct();

    /// <summary>
    /// The variant of <paramref name="path"/> that <paramref name="platform"/> looks for first, named as the path names
    /// its directory: a known platform suffix in the path is replaced, not doubled.
    /// </summary>
    public static string VariantPath(string path, string platform) =>
        Candidate(path, PlatformSuffixes(platform)[0], Path.GetExtension(path));

    public static string ResolveVariant(string path, string platform) =>
        TryResolveVariant(path, platform, out var variant) ? variant : path;

    /// <summary>
    /// The platforms whose audio logs a target plays, its own first, in fallback preference order (ADR 0006):
    /// own variant first, then the other supported chips' variants for on-the-fly conversion.
    /// </summary>
    public static IReadOnlyList<string> AudioPlatforms(string platform) =>
        platform.ToLowerInvariant() switch
        {
            "gb" => ["gb", "nes", "sms"],
            "nes" => ["nes", "gb", "sms"],
            "sms" => ["sms", "nes", "gb"],
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown asset platform."),
        };

    /// <summary>
    /// The logs that exist of a target that plays the audio of <paramref name="platforms"/>, its own first, in its order
    /// of preference: the variant of <paramref name="path"/> for its own platform, the path itself, which is the audio
    /// meant for every target and so comes before another platform's variant, then the variants of the others in order.
    /// </summary>
    public static IReadOnlyList<string> Logs(string path, IReadOnlyList<string> platforms) =>
        platforms.Take(1).Select(platform => Variant(path, platform))
            .Append(File.Exists(path) ? path : null)
            .Concat(platforms.Skip(1).Select(platform => Variant(path, platform)))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static string? Variant(string path, string platform) =>
        TryResolveVariant(path, platform, out var variant) ? variant : null;

    /// <summary>The file meant for every platform that <paramref name="path"/>, itself or a platform's variant of it, belongs to.</summary>
    public static string Unsuffixed(string path) => Candidate(path, string.Empty, Path.GetExtension(path));

    /// <summary>The files of one image that exist: the unsuffixed one first, then the variants for every known platform.</summary>
    public static IReadOnlyList<string> ImageFiles(string path) =>
        [.. new[] { Unsuffixed(path) }.Where(File.Exists).Concat(Variants(path))];

    /// <summary>The variants of <paramref name="path"/> that exist, for every known platform.</summary>
    public static IReadOnlyList<string> Variants(string path) =>
        Platforms
            .Select(platform => Variant(path, platform))
            .OfType<string>()
            .ToArray();

    public static bool TryResolveVariant(string path, string platform, out string variant)
    {
        variant = path;
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return false;
        }

        foreach (var suffix in PlatformSuffixes(platform))
        {
            foreach (var extensionVariant in ExtensionVariants(extension))
            {
                var candidate = Candidate(path, suffix, extensionVariant);
                if (File.Exists(candidate))
                {
                    variant = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    // The file a platform suffix and an extension make of a path, its own platform suffix, if any, left out.
    private static string Candidate(string path, string suffix, string extension) =>
        Path.Combine(
            Path.GetDirectoryName(path) ?? string.Empty,
            StripKnownPlatformSuffix(Path.GetFileNameWithoutExtension(path)) + suffix + extension);

    // Hardware-family variants checked right after the platform's own variant and before the
    // unsuffixed file: Game Gear is a profile of the Master System VDP (ADR 0013).
    private static IReadOnlyList<string> FamilyFallbackPlatforms(string platform) =>
        platform.ToLowerInvariant() switch
        {
            "gg" => ["sms"],
            _ => [],
        };

    // The platforms whose art a target draws, in order of preference, when an image has neither its
    // own (or family) variant nor an unsuffixed file. Master System and Game Gear have the color to
    // draw NES art, and Game Boy art after it (ADR 0010, ADR 0013).
    private static IReadOnlyList<string> ArtFallbackPlatforms(string platform) =>
        platform.ToLowerInvariant() switch
        {
            "sms" or "gg" or "md" => ["nes", "gb"],
            _ => [],
        };

    private static string StripKnownPlatformSuffix(string fileName)
    {
        foreach (var suffix in KnownPlatformSuffixes())
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return fileName[..^suffix.Length];
            }
        }

        return fileName;
    }

    private static IReadOnlyList<string> PlatformSuffixes(string platform)
    {
        return platform.ToLowerInvariant() switch
        {
            "gb" or "gameboy" => [".gb", ".GB", ".gameboy", ".GameBoy"],
            "nes" => [".nes", ".NES"],
            "sms" => [".sms", ".SMS"],
            "gg" => [".gg", ".GG"],
            "md" => [".md", ".MD"],
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown asset platform."),
        };
    }

    private static IEnumerable<string> ExtensionVariants(string extension)
    {
        yield return extension;

        var lower = extension.ToLowerInvariant();
        if (!lower.Equals(extension, StringComparison.Ordinal))
        {
            yield return lower;
        }

        var upper = extension.ToUpperInvariant();
        if (!upper.Equals(extension, StringComparison.Ordinal)
            && !upper.Equals(lower, StringComparison.Ordinal))
        {
            yield return upper;
        }
    }

    private static IReadOnlyList<string> KnownPlatformSuffixes()
    {
        return [".gb", ".gameboy", ".nes", ".sms", ".gg", ".md"];
    }
}
