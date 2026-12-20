namespace RetroSharp.Cli.Tests;

using Xunit;

/// <summary>
/// A <c>Music.Asset</c> or <c>Sfx.Asset</c> declaration of a VGM/VGZ log with no log the target plays fails at its
/// factory call (#3958): the error names the asset, the target, the files the target accepts and the variants found
/// that it does not play. Every target plays its own chip's log or converts another supported chip's log through
/// SoulConverter (ADR 0006), so only an asset with none of <c>.gb</c>, <c>.nes</c>, <c>.sms</c> or an unsuffixed log
/// fails here.
/// </summary>
public sealed class AudioAssetDiagnosticsTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-audio-asset-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Theory]
    [InlineData("gb", "Music", null,
        "Music asset 'Overworld' has no log the Game Boy plays; add 'audio/overworld.gb.vgz', 'audio/overworld.nes.vgz', 'audio/overworld.sms.vgz' or 'audio/overworld.vgz'.")]
    [InlineData("gb", "Sfx", "overworld.gg.vgz",
        "SFX asset 'Overworld' has no log the Game Boy plays; add 'audio/overworld.gb.vgz', 'audio/overworld.nes.vgz', 'audio/overworld.sms.vgz' or 'audio/overworld.vgz'. Found 'audio/overworld.gg.vgz', which the Game Boy does not play.")]
    [InlineData("nes", "Music", null,
        "Music asset 'Overworld' has no log the NES plays; add 'audio/overworld.nes.vgz', 'audio/overworld.gb.vgz', 'audio/overworld.sms.vgz' or 'audio/overworld.vgz'.")]
    [InlineData("nes", "Sfx", "overworld.gg.vgz",
        "SFX asset 'Overworld' has no log the NES plays; add 'audio/overworld.nes.vgz', 'audio/overworld.gb.vgz', 'audio/overworld.sms.vgz' or 'audio/overworld.vgz'. Found 'audio/overworld.gg.vgz', which the NES does not play.")]
    [InlineData("sms", "Music", null,
        "Music asset 'Overworld' has no log the Master System plays; add 'audio/overworld.sms.vgz', 'audio/overworld.nes.vgz', 'audio/overworld.gb.vgz' or 'audio/overworld.vgz'.")]
    [InlineData("gg", "Sfx", "overworld.gg.vgz",
        "SFX asset 'Overworld' has no log the Game Gear plays; add 'audio/overworld.sms.vgz', 'audio/overworld.nes.vgz', 'audio/overworld.gb.vgz' or 'audio/overworld.vgz'. Found 'audio/overworld.gg.vgz', which the Game Gear does not play.")]
    public void An_audio_asset_with_no_log_the_target_plays_fails_at_its_declaration(string target, string factory, string? present, string message)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "audio"));
        if (present is not null)
        {
            File.WriteAllBytes(Path.Combine(workspace.FullName, "audio", present), []);
        }

        var type = factory == "Music" ? "MusicAsset" : "SfxAsset";
        File.WriteAllText(Source, $"import RetroSharp.Portable2D;\n\n{type} Overworld = {factory}.Asset(\"audio/overworld.vgz\");\nvoid Main() {{ Video.Init(); }}\n");
        var column = type.Length + " Overworld = ".Length + 1;
        var expected = $"{Source}:3:{column}: error RS1900: {message}{Environment.NewLine}";

        var build = Run("--target", target, "--out", Path.Combine(workspace.FullName, $"game.{target}"), Source);
        var check = Run("check", "--target", target, Source);

        Assert.Equal((1, expected), (build.ExitCode, build.Stderr));
        Assert.Equal((1, expected), (check.ExitCode, check.Stderr));
    }

    private string Source => Path.Combine(workspace.FullName, "main.rcs");

    private static (int ExitCode, string Stderr) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliRunner.Run(args, stdout, stderr);
        DiagnosticLocationGuard.AssertLocated(stderr.ToString());
        return (exitCode, stderr.ToString());
    }
}
