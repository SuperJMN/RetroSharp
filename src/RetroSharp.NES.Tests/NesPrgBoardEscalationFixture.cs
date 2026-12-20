namespace RetroSharp.NES.Tests;

internal static class NesPrgBoardEscalationFixture
{
    public static string Directory => TestRepository.Directory("validation/fixtures/nes-prg-board-escalation-v1");

    public static string Source => File.ReadAllText(Path.Combine(Directory, "src", "main.rcs"));
}
