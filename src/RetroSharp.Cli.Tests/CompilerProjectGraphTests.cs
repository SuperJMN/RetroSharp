namespace RetroSharp.Cli.Tests;

using Xunit;

public sealed class CompilerProjectGraphTests
{
    [Fact]
    public void Compiler_only_graph_follows_references_transitively_and_leaves_out_the_bundled_plugin()
    {
        // Z80Family is reached only through the Game Boy and Master System projects; a hand-written list once missed it.
        Assert.Contains("RetroSharp.Z80Family", CompilerProjectGraph.CompilerOnly);
        Assert.Contains("RetroSharp.Cli", CompilerProjectGraph.CompilerOnly);
        Assert.DoesNotContain(CompilerProjectGraph.CompilerOnly, project => project.StartsWith("RetroSharp.Sdk.Plugins.", StringComparison.Ordinal));
        Assert.DoesNotContain(CompilerProjectGraph.CompilerOnly, project => project.EndsWith(".Tests", StringComparison.Ordinal));
        Assert.Equal(
            CompilerProjectGraph.CompilerOnly.Append("RetroSharp.Sdk.Plugins.Portable2D").Order(StringComparer.Ordinal),
            CompilerProjectGraph.Bundled.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_bundled_only_item_group_is_left_out_of_a_compiler_only_build_and_update_items_add_nothing()
    {
        var checkout = Directory.CreateTempSubdirectory("retrosharp-project-graph-");
        try
        {
            var cli = Path.Combine(checkout.FullName, "src", "RetroSharp.Cli");
            var plugin = Path.Combine(checkout.FullName, "src", "RetroSharp.Probe");
            Directory.CreateDirectory(cli);
            Directory.CreateDirectory(plugin);
            File.WriteAllText(Path.Combine(plugin, "RetroSharp.Probe.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
            File.WriteAllText(Path.Combine(cli, "RetroSharp.Cli.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <ProjectReference Update="..\RetroSharp.Probe\RetroSharp.Probe.csproj" PrivateAssets="all" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(RetroSharpCompilerOnly)' != 'true'">
                    <ProjectReference Include="..\RetroSharp.Probe\RetroSharp.Probe.csproj" />
                  </ItemGroup>
                </Project>
                """);

            Assert.Equal(["RetroSharp.Cli"], CompilerProjectGraph.Read(checkout.FullName, bundled: false));
            Assert.Equal(["RetroSharp.Cli", "RetroSharp.Probe"], CompilerProjectGraph.Read(checkout.FullName, bundled: true));
        }
        finally
        {
            checkout.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_reference_condition_the_graph_cannot_evaluate_fails_instead_of_guessing()
    {
        var checkout = Directory.CreateTempSubdirectory("retrosharp-project-graph-");
        try
        {
            var cli = Path.Combine(checkout.FullName, "src", "RetroSharp.Cli");
            Directory.CreateDirectory(cli);
            File.WriteAllText(Path.Combine(cli, "RetroSharp.Cli.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup Condition="'$(Configuration)' == 'Debug'">
                    <ProjectReference Include="..\RetroSharp.Probe\RetroSharp.Probe.csproj" />
                  </ItemGroup>
                </Project>
                """);

            var error = Assert.Throws<InvalidOperationException>(() => CompilerProjectGraph.Read(checkout.FullName, bundled: false));

            Assert.Contains("'$(Configuration)' == 'Debug'", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            checkout.Delete(recursive: true);
        }
    }
}
