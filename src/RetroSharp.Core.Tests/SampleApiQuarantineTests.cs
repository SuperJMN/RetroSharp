namespace RetroSharp.Core.Tests;

using System.Text.Json;
using Xunit;

public sealed class SampleApiQuarantineTests
{
    private static readonly string[] PortableForbiddenCalls =
    [
        "Tilemap.SetScroll(",
        "Palette.Set(",
        "Sprite.Set(",
        "Scroll.Set(",
        "Tilemap.Set(",
        "Tilemap.Fill(",
    ];

    [Fact]
    public void Sample_manifest_classifies_every_source_sample()
    {
        var manifest = LoadManifest();
        var librarySources = SampleLibrarySources(manifest).ToHashSet(StringComparer.Ordinal);
        var sampleSources = Directory.GetFiles(TestRepository.Directory("samples"), "*.rcs", SearchOption.AllDirectories)
            .Select(path => RelativePath(path))
            .Where(path => !librarySources.Contains(path))
            .Order(StringComparer.Ordinal)
            .ToArray();

        // A candidate/control sample pair may share one physical source file across its two project
        // manifests, so classification is a set relation rather than a one-to-one listing.
        var manifestSources = manifest.Samples.SelectMany(SampleSourcePaths)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(sampleSources, manifestSources);
    }

    [Fact]
    public void Sample_manifest_uses_unique_neutral_stable_identities()
    {
        var samples = LoadManifest().Samples;

        Assert.All(samples, sample => Assert.False(string.IsNullOrWhiteSpace(sample.Id)));
        Assert.Equal(samples.Length, samples.Select(sample => sample.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (var sample in samples)
        {
            Assert.False(
                HasHardwareAffix(sample.Id),
                $"Sample identity '{sample.Id}' must describe the feature, not the target.");

            var pathParts = sample.Path.Split('/');
            Assert.True(pathParts.Length >= 3, $"Sample path '{sample.Path}' must include a canonical sample directory.");
            Assert.False(
                HasHardwareAffix(pathParts[1]),
                $"Sample directory '{pathParts[1]}' must describe the feature, not the target.");
        }
    }

    [Fact]
    public void Static_drawing_is_one_canonical_cross_target_sample()
    {
        var sample = Assert.Single(LoadManifest().Samples, sample => sample.Id == "static-drawing");

        Assert.Equal("samples/static-drawing/drawing.rcs", sample.Path);
        Assert.Equal("samples/static-drawing/README.md", sample.Readme);
        Assert.Equal("target-intrinsic", sample.Layer);
        Assert.Equal(new[] { "gb", "nes", "sms", "gg", "md" }, sample.Targets);
        Assert.False(Directory.Exists(TestRepository.Path("samples/gameboy-drawing")));
        Assert.False(Directory.Exists(TestRepository.Path("samples/nes-drawing")));
    }

    [Fact]
    public void Platformer_landing_is_a_canonical_cross_target_acceptance_sample()
    {
        var sample = Assert.Single(LoadManifest().Samples, sample => sample.Id == "platformer-landing");

        Assert.Equal("samples/platformer-landing/platformer-landing.retrosharp.json", sample.Path);
        Assert.Equal("samples/platformer-landing/README.md", sample.Readme);
        Assert.Equal("target-acceptance", sample.Layer);
        Assert.Equal(new[] { "gb", "nes", "sms" }, sample.Targets);
    }

    [Fact]
    public void Audio_mixed_load_is_a_canonical_cross_target_acceptance_sample()
    {
        var sample = Assert.Single(LoadManifest().Samples, sample => sample.Id == "audio-mixed-load");

        Assert.Equal("samples/audio-mixed-load/audio-mixed-load.retrosharp.json", sample.Path);
        Assert.Equal("samples/audio-mixed-load/README.md", sample.Readme);
        Assert.Equal("target-acceptance", sample.Layer);
        Assert.Equal(new[] { "gb", "nes" }, sample.Targets);
        var source = File.ReadAllText(TestRepository.File("samples/audio-mixed-load/src/main.rcs"));
        Assert.Contains("Music.Play(LoadTheme);", source, StringComparison.Ordinal);
        Assert.Contains("Sfx.Play(LoadSfx);", source, StringComparison.Ordinal);
        Assert.Contains("Audio.Update();", source, StringComparison.Ordinal);
        Assert.Contains("Input.Poll();", source, StringComparison.Ordinal);
        Assert.Contains("Sprite.Draw(PlayerSprite", source, StringComparison.Ordinal);
        Assert.Contains("Camera.SetPosition(cameraX, cameraY);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("[target(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Portable_samples_do_not_use_transitional_or_target_intrinsic_calls()
    {
        var manifest = LoadManifest();

        foreach (var sample in manifest.Samples.Where(sample => sample.Layer == "portable-sdk"))
        {
            foreach (var sourcePath in SampleSourcePaths(sample))
            {
                var source = File.ReadAllText(TestRepository.File(sourcePath));

                foreach (var forbiddenCall in PortableForbiddenCalls)
                {
                    Assert.DoesNotContain(forbiddenCall, source, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void Portable_quarantine_includes_documented_raw_escape_hatches()
    {
        string[] documentedRawCallPatterns =
        [
            "Scroll.Set(",
            "Sprite.Set(",
            "Tilemap.Set(",
            "Tilemap.Fill(",
            "Tilemap.SetScroll(",
            "Palette.Set(",
        ];

        var missingPatterns = documentedRawCallPatterns
            .Except(PortableForbiddenCalls, StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(missingPatterns);
    }

    [Fact]
    public void Sample_readmes_mark_their_layer()
    {
        var manifest = LoadManifest();

        foreach (var sample in manifest.Samples)
        {
            var readme = File.ReadAllText(TestRepository.File(sample.Readme));

            Assert.Contains($"Sample Layer: `{sample.Layer}`", readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Sample_readmes_use_feature_named_display_titles()
    {
        var readmes = LoadManifest().Samples
            .Select(sample => sample.Readme)
            .Distinct(StringComparer.Ordinal);

        foreach (var readmePath in readmes)
        {
            var title = File.ReadLines(TestRepository.File(readmePath)).First().TrimStart('#', ' ');

            Assert.False(
                HasHardwareAffix(title),
                $"Sample display title '{title}' must describe the feature, not the target.");
        }
    }

    [Fact]
    public void Source_library_package_sample_declares_local_library_path_and_import()
    {
        var manifest = LoadManifest();
        var sample = Assert.Single(
            manifest.Samples,
            sample => sample.Path == "samples/source-library-package/source-library.retrosharp.json");

        Assert.Equal("portable-sdk", sample.Layer);
        Assert.Equal(new[] { "gb", "nes" }, sample.Targets);
        Assert.Equal(new[] { "samples/source-library-package/lib" }, sample.LibraryPaths);

        using var projectJson = JsonDocument.Parse(File.ReadAllText(TestRepository.File(sample.Path)));
        var project = projectJson.RootElement;
        Assert.Equal(new[] { "src/main.rcs" }, project.GetProperty("sources").EnumerateArray().Select(value => value.GetString()).ToArray());
        Assert.Equal(new[] { "lib" }, project.GetProperty("libraryPaths").EnumerateArray().Select(value => value.GetString()).ToArray());
        Assert.Equal(new[] { "Acme.Timing" }, project.GetProperty("libraries").EnumerateArray().Select(value => value.GetString()).ToArray());

        using var libraryJson = JsonDocument.Parse(File.ReadAllText(TestRepository.File("samples/source-library-package/lib/acme-timing/retrosharp-library.json")));
        var library = libraryJson.RootElement;
        Assert.Equal("Acme.Timing", library.GetProperty("import").GetString());
        Assert.Equal("physical", library.GetProperty("namespaceMode").GetString());
        Assert.Equal("Acme.Timing", library.GetProperty("rootNamespace").GetString());
        Assert.Equal("src", library.GetProperty("sourceRoot").GetString());
        Assert.Equal(new[] { "gb", "nes" }, library.GetProperty("targets").EnumerateArray().Select(value => value.GetString()).ToArray());
    }

    private static SampleManifest LoadManifest()
    {
        var json = File.ReadAllText(TestRepository.File("samples/manifest.json"));
        var manifest = JsonSerializer.Deserialize<SampleManifest>(json, JsonOptions);

        return manifest ?? throw new InvalidOperationException("samples/manifest.json is empty.");
    }

    private static IEnumerable<string> SampleLibrarySources(SampleManifest manifest)
    {
        foreach (var libraryPath in manifest.Samples.SelectMany(sample => sample.LibraryPaths ?? []))
        {
            foreach (var libraryManifestPath in SampleLibraryManifestPaths(libraryPath))
            {
                var json = File.ReadAllText(libraryManifestPath);
                var library = JsonSerializer.Deserialize<SampleLibraryManifest>(json, JsonOptions)
                    ?? throw new InvalidOperationException($"{RelativePath(libraryManifestPath)} is empty.");
                var directory = Path.GetDirectoryName(libraryManifestPath)
                    ?? throw new InvalidOperationException($"Could not resolve directory for '{libraryManifestPath}'.");

                foreach (var source in library.Sources)
                {
                    yield return RelativePath(Path.GetFullPath(Path.Combine(directory, source)));
                }
            }
        }
    }

    private static IEnumerable<string> SampleLibraryManifestPaths(string libraryPath)
    {
        var root = TestRepository.Path(libraryPath);
        var directManifest = Path.Combine(root, "retrosharp-library.json");
        if (File.Exists(directManifest))
        {
            yield return directManifest;
            yield break;
        }

        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var childManifest = Path.Combine(directory, "retrosharp-library.json");
            if (File.Exists(childManifest))
            {
                yield return childManifest;
            }
        }
    }

    private static IEnumerable<string> SampleSourcePaths(SampleManifestEntry sample)
    {
        if (!IsProjectFile(sample.Path))
        {
            yield return sample.Path;
            yield break;
        }

        var projectPath = TestRepository.File(sample.Path);
        var json = File.ReadAllText(projectPath);
        var project = JsonSerializer.Deserialize<SampleProjectManifest>(json, JsonOptions)
            ?? throw new InvalidOperationException($"{sample.Path} is empty.");
        var directory = Path.GetDirectoryName(projectPath)
            ?? throw new InvalidOperationException($"Could not resolve directory for '{projectPath}'.");

        foreach (var source in project.Sources)
        {
            yield return RelativePath(Path.GetFullPath(Path.Combine(directory, source)));
        }
    }

    private static bool IsProjectFile(string path)
    {
        var fileName = Path.GetFileName(path);
        return string.Equals(fileName, "retrosharp.json", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".retrosharp.json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasHardwareAffix(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace('-', ' ');
        string[] hardwareAffixes = ["gb", "gameboy", "game boy", "nes"];
        return hardwareAffixes.Any(name =>
            normalized == name ||
            normalized.StartsWith(name + " ", StringComparison.Ordinal) ||
            normalized.EndsWith(" " + name, StringComparison.Ordinal));
    }

    private static string RelativePath(string absolutePath)
    {
        var root = TestRepository.Root();
        return Path.GetRelativePath(root, absolutePath).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed record SampleManifest(SampleManifestEntry[] Samples);

    private sealed record SampleManifestEntry(string Id, string Path, string Readme, string Layer, string[] Targets, string[]? LibraryPaths = null);

    private sealed record SampleLibraryManifest(string[] Sources);

    private sealed record SampleProjectManifest(string[] Sources);
}
