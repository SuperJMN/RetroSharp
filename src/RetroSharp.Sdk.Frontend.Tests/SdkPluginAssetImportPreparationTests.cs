namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Parser;
using RetroSharp.Sdk;
using Xunit;

/// <summary>The one rule of the ROM tables every source declares (stages, analyzers, asset importers, project data).</summary>
public sealed class SdkPluginAssetImportPreparationTests
{
    [Fact]
    public void A_table_lookup_does_not_collide_with_a_same_named_receiver_method()
    {
        var parsed = new RetroSharpParser().Parse(
            """
            struct Hero { u8 health; }
            pure i16 Read(this Hero hero) => 1;
            void Main() { }
            """);
        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error.Message : null);

        var exception = Record.Exception(() =>
            CompilerGeneratedRomTable.RequireOwnNames([new CompilerGeneratedRomTable("Read", [1])], parsed.Value));

        Assert.Null(exception);
    }

    [Fact]
    public void A_table_name_two_sources_declare_names_both()
    {
        var exception = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => CompilerGeneratedRomTable.Merge(
        [
            new CompilerGeneratedRomTable("lookup", [1]) { Owner = "SDK plugin asset 'levels'" },
            new CompilerGeneratedRomTable("lookup", [2]) { Owner = "SDK plugin 'P' program analyzer 'S'" },
        ]));

        Assert.Equal(
            "ROM table 'lookup' is declared by both SDK plugin asset 'levels' and SDK plugin 'P' program analyzer 'S'.",
            exception.Message);
    }
}
