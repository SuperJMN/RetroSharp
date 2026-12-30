namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

[LongRunning]
public partial class GameBoyRomCompilerTests
{
    private static byte HeaderChecksum(byte[] rom)
    {
        var checksum = 0;
        for (var i = 0x0134; i <= 0x014C; i++)
        {
            checksum = checksum - rom[i] - 1;
        }

        return (byte)checksum;
    }

    private static string WriteLibraryPackage(string importPath, string sourceName, string source, params string[] targets)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var targetList = string.Join(", ", targets.Select(target => "\"" + target + "\""));
        File.WriteAllText(
            Path.Combine(directory, "retrosharp-library.json"),
            $$"""
              {
                "import": "{{importPath}}",
                "sources": [ "{{sourceName}}" ],
                "targets": [ {{targetList}} ]
              }
              """);
        File.WriteAllText(Path.Combine(directory, sourceName), source);
        return directory;
    }

    private static string WriteSprite(string fileName, params string[][] frames) => WriteSprite(fileName, frames, box: null);

    private static string WriteSprite(string fileName, string[][] frames, (int X, int Y, int Width, int Height)? box) =>
        WriteSprite(fileName, [(0x00, 0x00, 0x00, 0x00), (0xE0, 0xF8, 0xD0, 0xFF), (0x88, 0xC0, 0x70, 0xFF), (0x34, 0x68, 0x56, 0xFF)], frames, box);

    private static string WriteGrayscaleSprite(string fileName, params string[][] frames) =>
        WriteSprite(fileName, [(0x00, 0x00, 0x00, 0x00), (0xF8, 0xF8, 0xF8, 0xFF), (0xA8, 0xA8, 0xA8, 0xFF), (0x28, 0x28, 0x28, 0xFF)], frames);

    private static string WriteSprite(
        string fileName,
        (byte R, byte G, byte B, byte A)[] palette,
        string[][] frames,
        (int X, int Y, int Width, int Height)? box = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestSprite.Write(Path.Combine(directory, fileName), palette, frames, box);
        return directory;
    }

    private static SdkLibraryRegistry Portable2DRegistry { get; } =
        SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]);

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static GameBoyVideoProgram CompileVideoProgram(string source)
    {
        return CompileVideoProgram(source, null);
    }

    private static GameBoyVideoProgram CompileVideoProgram(string source, string? baseDirectory)
    {
        return ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            baseDirectory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
    }
}
