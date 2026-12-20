namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;
using Xunit;

public sealed class SdkApiLeakGuardTests
{
    // The layers whose source may not spell a facade call. The SDK host's texts are SdkHostVocabularyTests', which
    // reads the calls from the library's declarations.
    private static readonly string[] FacadeScanRoots =
    [
        "src/RetroSharp.Parser",
        "src/RetroSharp.Sdk.Portable2D",
        "src/RetroSharp.GameBoy",
        "src/RetroSharp.NES",
    ];

    // The layers whose source may not spell a plugin operation id: those and the SDK host.
    private static readonly string[] ScanRoots =
    [
        .. FacadeScanRoots,
        "src/RetroSharp.Sdk.Frontend",
        "src/RetroSharp.Sdk.CompilerModel/Sdk",
    ];

    // Diagnostics that name a public call: on a line of the file that holds the pattern, the names given are allowed.
    private static readonly (string Path, string Pattern, string[] Names)[] AllowedDiagnosticExceptions =
    [
        // The names the camera's set-up refusals give, in the constants every target's messages read (#1850).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkCameraInit.cs", "private const string VerticalScrollMaxQuery = \"Camera.VerticalScrollMax()\";", ["Camera.VerticalScrollMax"]),
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkCameraInit.cs", "internal const string InitCall = \"Camera.Init\";", ["Camera.Init"]),
        // The camera calls a program that never sets the camera up names, the same on every target (#1859).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkCameraInit.cs", "public const string SetPositionCall = \"Camera.SetPosition\";", ["Camera.SetPosition"]),
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkCameraInit.cs", "public const string ApplyCall = \"Camera.Apply\";", ["Camera.Apply"]),
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkCameraInit.cs", "private const string NoWorldText =", ["Scene.Load"]),
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SdkVerticalRepeat.cs", "Camera.VerticalScrollMax()", ["Camera.VerticalScrollMax"]),
        // The names Scene.SetTile's diagnostics give, in the constants every target's messages read (#1502).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/WorldTileChanges.cs", "public const string Call = \"Scene.SetTile\";", ["Scene.SetTile"]),
        // The name a run-time tilemap_set's diagnostics give, in the constant every target's messages read (#1806).
        ("src/RetroSharp.Sdk.Portable2D/SdkRuntimeTilemapSets.cs", "public const string Call = \"Tilemap.Set\";", ["Tilemap.Set"]),
        // The names a scene's tile table refusals give, in the constant every target's messages read (#2368).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/TilemapPlacedTiles.cs", "public const string Calls = \"Tilemap.Set or Tilemap.Fill\";", ["Tilemap.Set", "Tilemap.Fill"]),
        // The name a sprite draw's diagnostics give, in the constant every target's messages read (#1646).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SpriteDrawPlan.cs", "public const string Call = \"Sprite.Draw\";", ["Sprite.Draw"]),
        // The declaration an unknown sprite's refusal names, the same on every target (#1687).
        ("src/RetroSharp.Sdk.Portable2D/OperationModel/SpriteDrawPlan.cs", "public const string Declaration = \"Sprite.Asset\";", ["Sprite.Asset"]),
        // The loaded world a tile animation warning names, the same on every target (#1652).
        ("src/RetroSharp.Sdk.Portable2D/Importers/Tiled/SdkTileAnimationPlan.cs", "public const string LoadedWorld = \"Scene.Load\";", ["Scene.Load"]),
    ];

    private static readonly Regex DottedFacadePattern = new(
        @"\b(?<module>Video|Input|Audio|Camera|Sprite|Scene|Music|Palette|Tilemap|Hud|BackgroundAnimation)\.(?<method>WaitVBlank|Poll|IsDown|WasPressed|WasReleased|HoldTicks|Init|Update|SetPosition|Apply|AabbTiles|AabbHitTop|VerticalScrollMax|Draw|Width|Load|Asset|Play|Stop|Background|Sprite|Set|Fill|SetTile|SetEnabled)\b",
        RegexOptions.Compiled);

    private static readonly Regex FacadePairPattern = new(
        "\"(?<module>Video|Input|Audio|Camera|Sprite|Scene|Music|Palette|Tilemap|Hud|BackgroundAnimation)\"\\s*,\\s*\"(?<method>WaitVBlank|Poll|IsDown|WasPressed|WasReleased|HoldTicks|Init|Update|SetPosition|Apply|AabbTiles|AabbHitTop|VerticalScrollMax|Draw|Width|Load|Asset|Play|Stop|Background|Sprite|Set|Fill|SetTile|SetEnabled)\"",
        RegexOptions.Compiled);

    private static readonly Regex PluginOperationIdPattern = new(
        @"RetroSharp\.Platformer2D\.[A-Za-z0-9_]+",
        RegexOptions.Compiled);

    [Fact]
    public void Compiler_layers_do_not_reference_public_sdk_facade_names()
    {
        var leaks = ScanRepository(FacadeScanRoots).ToArray();

        Assert.True(leaks.Length == 0, "Forbidden public SDK facade references:" + Environment.NewLine + string.Join(Environment.NewLine, leaks));
    }

    [Fact]
    public void Compiler_layers_do_not_hardcode_sdk_plugin_operation_ids()
    {
        var leaks = ScanRepository(ScanRoots)
            .Where(leak => leak.Contains("RetroSharp.Platformer2D.", StringComparison.Ordinal))
            .ToArray();

        Assert.True(
            leaks.Length == 0,
            "Compiler layers must reach SDK plugin operations through descriptors, not hard-coded ids:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, leaks));
    }

    [Fact]
    public void Portable2d_public_facade_source_is_not_embedded_in_csharp()
    {
        var source = File.ReadAllText(Path.Combine(TestRepository.Root(), "src/RetroSharp.Sdk.Frontend/SdkLibrarySource.cs"));

        Assert.DoesNotContain("class Video", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Input", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Audio", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Camera", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Sprite", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Scene", source, StringComparison.Ordinal);
        Assert.DoesNotContain("class Music", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Scanner_reports_synthetic_sdk_plugin_operation_id_leaks()
    {
        var leaks = ScanText(
            "src/RetroSharp.GameBoy/Fake.cs",
            """
            if (intrinsic.Name == "RetroSharp.Platformer2D.GroundProbe")
            {
            }
            """).ToArray();

        Assert.Contains(leaks, leak => leak.Contains("RetroSharp.Platformer2D.GroundProbe", StringComparison.Ordinal));
    }

    [Fact]
    public void Scanner_reports_synthetic_public_sdk_facade_leaks()
    {
        var leaks = ScanText(
            "src/RetroSharp.Parser/Fake.cs",
            """
            // Direct dotted call.
            Sprite.Draw(hero, 0, 0, 0, false, 0);
            var pair = ("Camera", "AabbTiles");
            Camera.VerticalScrollMax();
            """).ToArray();

        Assert.Contains(leaks, leak => leak.Contains("Sprite.Draw", StringComparison.Ordinal));
        Assert.Contains(leaks, leak => leak.Contains("Camera.AabbTiles", StringComparison.Ordinal));
        Assert.Contains(leaks, leak => leak.Contains("Camera.VerticalScrollMax", StringComparison.Ordinal));
    }

    private static IEnumerable<string> ScanRepository(IEnumerable<string> roots)
    {
        var root = TestRepository.Root();
        foreach (var file in roots
            .Select(rootPath => Path.Combine(root, rootPath))
            .SelectMany(rootPath => Directory.EnumerateFiles(rootPath, "*.cs", SearchOption.AllDirectories))
            .Select(path => RelativePath(root, path))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal))
            .Where(path => !path.Contains("/obj/", StringComparison.Ordinal))
            .Where(path => !path.Contains(".Tests/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            foreach (var leak in ScanText(file, File.ReadAllText(Path.Combine(root, file))))
            {
                yield return leak;
            }
        }
    }

    private static IEnumerable<string> ScanText(string path, string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var allowedNames = AllowedDiagnosticExceptions
                .Where(allowed => string.Equals(path, allowed.Path, StringComparison.Ordinal) && line.Contains(allowed.Pattern, StringComparison.Ordinal))
                .SelectMany(allowed => allowed.Names)
                .ToHashSet(StringComparer.Ordinal);

            foreach (Match match in DottedFacadePattern.Matches(line))
            {
                if (allowedNames.Contains(match.Value))
                {
                    continue;
                }

                yield return Leak(path, i + 1, match.Groups["module"].Value, match.Groups["method"].Value);
            }

            foreach (Match match in FacadePairPattern.Matches(line))
            {
                yield return Leak(path, i + 1, match.Groups["module"].Value, match.Groups["method"].Value);
            }

            foreach (Match match in PluginOperationIdPattern.Matches(line))
            {
                yield return $"{path}:{i + 1}: {match.Value}";
            }
        }
    }

    private static string Leak(string path, int line, string module, string method)
    {
        return $"{path}:{line}: {module}.{method}";
    }

    private static string RelativePath(string root, string absolutePath)
    {
        return Path.GetRelativePath(root, absolutePath).Replace(Path.DirectorySeparatorChar, '/');
    }
}
