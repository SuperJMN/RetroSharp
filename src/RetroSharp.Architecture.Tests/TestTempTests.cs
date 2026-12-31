namespace RetroSharp.Architecture.Tests;

using RetroSharp.TestSupport;

/// <summary>
/// No test project reaches the temporary directory but through <see cref="TestTemp"/>, whose directories are deleted, nor
/// registers an exit handler of its own (#133): src/RetroSharp.TestSupport/BannedSymbols.txt fails the build on each of
/// these forms, and an entry with a misspelt symbol would ban nothing without saying so.
/// </summary>
public sealed class TestTempTests
{
    [Theory]
    [InlineData("var path = System.IO.Path.GetTempPath();")]
    [InlineData("var path = System.IO.Path.GetTempFileName();")]
    [InlineData("var directory = System.IO.Directory.CreateTempSubdirectory(\"tests-\");")]
    [InlineData("System.AppDomain.CurrentDomain.ProcessExit += (_, _) => { };")]
    public async Task A_temporary_directory_that_nothing_deletes_fails_the_build_of_a_test_project(string statement) =>
        Assert.NotEmpty(await BannedSymbolsProbe.Banned(
            $$"""class C { void M() { {{statement}} } }""", "src/RetroSharp.TestSupport/BannedSymbols.txt"));
}
