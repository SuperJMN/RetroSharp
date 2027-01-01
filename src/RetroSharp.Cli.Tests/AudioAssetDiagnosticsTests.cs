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
    private readonly DirectoryInfo workspace = TestTemp.NewDirectory("audio-asset");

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

    [Theory]
    [InlineData("gb", "Game Boy DMG")]
    [InlineData("nes", "NES 2A03")]
    [InlineData("sms", "SN76489 PSG")]
    [InlineData("gg", "SN76489 PSG")]
    [InlineData("md", "YM2612")]
    public void One_spc_snapshot_supplies_music_to_every_target(string target, string chip)
    {
        // The SPC700 keys on a single looping BRR square and stops.
        var data = new byte[0x10200];
        "SNES-SPC700 Sound File Data v0.30\x1a\x1a\x1a\x1e"u8.CopyTo(data);
        "001"u8.CopyTo(data.AsSpan(0xa9));
        data[0x26] = 2;
        new byte[] { 0x8f, 0x4c, 0xf2, 0x8f, 1, 0xf3, 0xff }.CopyTo(data, 0x300);
        new byte[] { 0, 4, 0, 4 }.CopyTo(data, 0x400);
        new byte[] { 0xc3, 0x77, 0x77, 0x77, 0x77, 0x99, 0x99, 0x99, 0x99 }.CopyTo(data, 0x500);
        var dsp = data.AsSpan(0x10100);
        dsp[0x5d] = 3;
        dsp[0x0c] = dsp[0x1c] = dsp[0] = dsp[1] = dsp[7] = 127;
        dsp[3] = 4;
        File.WriteAllBytes(Path.Combine(workspace.FullName, "theme.spc"), data);
        File.WriteAllText(Source, """
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("theme.spc");
            void Main() { Video.Init(); Audio.Init(); Music.Play(Theme); while (true) { Video.WaitVBlank(); Audio.Update(); } }
            """);

        var build = Run("--target", target, "--out", Path.Combine(workspace.FullName, $"game.{target}"), Source);

        Assert.True(build.ExitCode == 0, build.Stderr);
        Assert.Contains($"warning RS2007: Theme: no {chip} variant; converted from the SNES SPC trace 'theme.spc'", build.Stderr);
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
