namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MusicEnvelopeTests
{
    [Fact]
    public void Gives_the_logs_of_the_platforms_it_declares_in_the_order_asked_resolved_beside_the_envelope()
    {
        var path = WriteEnvelope("""
            {
              "format": "retrosharp.music.v1",
              "platforms": {
                "gb": { "format": "vgm", "path": "music/theme.gb.vgz" },
                "sms": { "format": "VGM", "path": "theme.sms.vgm" }
              }
            }
            """);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(Path.Combine(directory, "music"));
        File.WriteAllBytes(Path.Combine(directory, "music", "theme.gb.vgz"), []);
        File.WriteAllBytes(Path.Combine(directory, "theme.sms.vgm"), []);

        var logs = MusicEnvelope.Read(path, ["sms", "nes", "gb"], "Master System", logs => logs);

        Assert.Equal(
            [Path.Combine(directory, "theme.sms.vgm"), Path.Combine(directory, "music", "theme.gb.vgz")],
            logs);
    }

    [Fact]
    public void A_variant_whose_log_does_not_exist_is_refused_in_the_envelope_file()
    {
        var path = WriteEnvelope("""
            {
              "format": "retrosharp.music.v1",
              "platforms": {
                "gb": { "format": "vgm", "path": "music/missing.gb.vgz" }
              }
            }
            """);

        var error = DiagnosticAssert.ThrowsInFile(
            () => MusicEnvelope.Read(path, ["nes", "gb", "sms"], "NES", _ => true),
            DiagnosticCodes.ResourceContentInvalid,
            path);

        Assert.Equal("Music asset 'theme.music.json' platform variant 'gb' names 'music/missing.gb.vgz', which does not exist.", error.Diagnostics[0].Message);
    }

    [Theory]
    [InlineData("[1]", "Music asset 'theme.music.json' must declare string property 'format'.")]
    [InlineData("""{ "format": "retrosharp.music.v2" }""", "Music asset 'theme.music.json' has unsupported format 'retrosharp.music.v2'.")]
    [InlineData("""{ "format": "retrosharp.music.v1" }""", "Music asset 'theme.music.json' declares no platform variant the NES plays ('nes').")]
    [InlineData("""{ "format": "retrosharp.music.v1", "platforms": 5 }""", "Music asset 'theme.music.json' declares no platform variant the NES plays ('nes').")]
    [InlineData("""{ "format": "retrosharp.music.v1", "platforms": { "nes": { "format": "vgm", "path": "theme.vgm" }, "gb": 5 } }""", "Music asset 'theme.music.json' must declare string property 'format'.")]
    [InlineData("""{ "format": "retrosharp.music.v1", "platforms": { "nes": { "format": "vgm", "path": "theme.vgm" }, "gb": { "format": "vgm" } } }""", "Music asset 'theme.music.json' must declare string property 'path'.")]
    [InlineData("""{ "format": "retrosharp.music.v1", "platforms": { "nes": { "format": "vgm", "path": " " } } }""", "Music asset 'theme.music.json' must declare string property 'path'.")]
    [InlineData("""{ "format": "retrosharp.music.v1", "platforms": { "nes": { "format": "vgm", "path": "theme.vgm" }, "gb": { "format": "uge", "path": "theme.uge" } } }""", "Music asset 'theme.music.json' platform variant 'gb' must use format 'vgm' (a VGM/VGZ log of the machine's sound chip, for example recorded from an emulator); got 'uge'.")]
    public void An_envelope_a_target_cannot_play_is_refused_in_its_file_before_any_log_is_read(string json, string message)
    {
        var path = WriteEnvelope(json);
        var compiled = false;

        var error = DiagnosticAssert.ThrowsInFile(
            () => MusicEnvelope.Read(path, ["nes"], "NES", _ => compiled = true),
            DiagnosticCodes.ResourceContentInvalid,
            path);

        Assert.Equal(message, error.Diagnostics[0].Message);
        Assert.False(compiled);
    }

    private static string WriteEnvelope(string json)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-music-envelope-").FullName;
        var path = Path.Combine(directory, "theme.music.json");
        File.WriteAllText(path, json);
        return path;
    }
}
