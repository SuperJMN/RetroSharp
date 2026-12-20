namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// The diagnostics of a sprite asset declaration, the same on every target, with the target's name where a
/// message names it (<see cref="ITargetUnderTest.Name"/>). Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/> and adds what is its own: how its OAM holds a drawn asset.
/// </summary>
public abstract class Portable2DSpriteAssetDiagnosticsTests
{
    internal abstract ITargetUnderTest Target { get; }

    private static string Fixture => TestRepository.Path("validation/fixtures/portable2d-sprite-asset-v1");

    [Theory]
    [InlineData(
        "MusicAsset Song = Music.Asset(\"assets/song.vgz\"); void Main() { Video.Init(); Sprite.Draw(Song, 16, 24, 0); }",
        "Unknown SpriteAsset resource 'Song'.")]
    [InlineData(
        "SpriteAsset marker = Sprite.Asset(\"assets/marker.png\"); void Main() { Video.Init(); }",
        "Resource symbol 'marker' must use PascalCase and contain no underscores.")]
    [InlineData(
        "void Helper() { SpriteAsset Local = Sprite.Asset(\"assets/marker.png\"); } void Main() { Video.Init(); }",
        "Sprite.Asset may only initialize a top-level SpriteAsset resource declaration or a straight-line block-local SpriteAsset in Main.")]
    public void Explicit_portable2d_sprite_asset_rejects_invalid_declarations_with_deterministic_diagnostics(string body, string message) =>
        Assert.Equal(string.Format(message, Target.Name), Rejection("import RetroSharp.Portable2D; " + body, Fixture));

    [Fact]
    public void Sprite_asset_with_a_missing_file_names_the_target_and_the_file()
    {
        var message = Rejection(
            "import RetroSharp.Portable2D; SpriteAsset NonExistent = Sprite.Asset(\"assets/does-not-exist.png\"); void Main() { Video.Init(); Sprite.Draw(NonExistent, 16, 24, 0); }",
            Fixture,
            DiagnosticCodes.PluginSourceError);
        Assert.Contains("does not exist", message);
        Assert.Contains($"{Target.Name} sprite asset file", message);
    }

    [Fact]
    public void Plugin_sprite_asset_interpretation_rejects_malformed_png() =>
        Assert.Equal("PNG sprite asset 'marker.png' is invalid.", Rejection(Draw("marker.png"), DirectoryWith("marker.png", "not a PNG"), DiagnosticCodes.PluginSourceError));

    [Theory]
    [InlineData("marker.json", "{}")]
    [InlineData("marker.txt", "{")]
    public void Plugin_sprite_asset_interpretation_rejects_json_and_other_extensions(string file, string content) =>
        Assert.Equal(
            $"{Target.Name} sprite asset '{file}' must be a .png file.",
            Rejection(Draw(file), DirectoryWith(file, content), DiagnosticCodes.PluginSourceError));

    // The frames are checked against the size a PNG's header gives, before its pixels are read.
    [Theory]
    [InlineData(0, 8, "")]
    [InlineData(8, 0, "")]
    [InlineData(0, 8, ", 8, 8")]
    [InlineData(12, 8, ", 8, 8")]
    [InlineData(8, 8, ", 8, 4")]
    public void Plugin_sprite_asset_frames_must_tile_the_image(int width, int height, string frames) =>
        Assert.Equal(
            "PNG sprite asset 'marker.png' requires matching positive frame width and height; omit both for one full-image frame.",
            Rejection(Draw("marker.png", frames), DirectoryWith("marker.png", PngHeader(width, height)), DiagnosticCodes.PluginSourceError));

    private static string Draw(string file, string frames = "") =>
        $"import RetroSharp.Portable2D; SpriteAsset Marker = Sprite.Asset(\"{file}\"{frames}); void Main() {{ Video.Init(); Sprite.Draw(Marker, 0, 0, 0); }}";

    // A PNG's signature and IHDR header, 24 bytes, with the width and height big-endian.
    private static byte[] PngHeader(int width, int height) =>
    [
        137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height,
    ];

    private static string DirectoryWith(string file, string content) => DirectoryWith(file, System.Text.Encoding.UTF8.GetBytes(content));

    private static string DirectoryWith(string file, byte[] content)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.SpriteAssetDiagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, file), content);
        return directory;
    }

    private string Rejection(string source, string directory, string? code = null) =>
        code is null
            ? Assert.ThrowsAny<InvalidOperationException>(() => Target.Compile(source, directory)).Message
            : DiagnosticAssert.ThrowsCode(() => Target.Compile(source, directory), code).Message;
}
