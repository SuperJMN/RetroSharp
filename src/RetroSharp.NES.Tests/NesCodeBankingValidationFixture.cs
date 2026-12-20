namespace RetroSharp.NES.Tests;

internal static class NesCodeBankingValidationFixture
{
    public static string Directory => TestRepository.Directory("validation/fixtures/nes-code-banking-v1");

    public static string ProjectPath => Path.Combine(Directory, "nes-code-banking-v1.retrosharp.json");

    public static string Source => File.ReadAllText(Path.Combine(Directory, "src", "main.rcs"));
}
