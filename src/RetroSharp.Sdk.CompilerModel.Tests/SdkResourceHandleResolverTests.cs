namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkResourceHandleResolverTests
{
    [Fact]
    public void Homonymous_handles_resolve_only_by_canonical_symbol()
    {
        var first = new SdkResourceHandle(
            "marker",
            "sprite_asset",
            "SpriteAsset",
            "RetroSharp.Portable2D",
            "function:Main/block/statement:1/block");
        var second = new SdkResourceHandle(
            "marker",
            "sprite_asset",
            "SpriteAsset",
            "RetroSharp.Portable2D",
            "function:Main/block/statement:2/block");
        var resolver = new SdkResourceHandleResolver([first, second]);

        Assert.NotEqual(first.Symbol, second.Symbol);
        Assert.False(resolver.TryResolve("marker", out _));
        Assert.True(resolver.TryResolve(first.Symbol, out var resolvedFirst));
        Assert.True(resolver.TryResolve(second.Symbol, out var resolvedSecond));
        Assert.Same(first, resolvedFirst);
        Assert.Same(second, resolvedSecond);

        var moved = first with { LexicalOwnerPath = "function:Main/block/statement:3/block" };
        Assert.NotEqual(first.Symbol, moved.Symbol);
    }

    // An unknown resource is named by the declaration type its plugin gives the factory, whatever its id spells, and
    // by its id when it has no factory or no plugin declares it.
    [Fact]
    public void An_unknown_resource_is_named_by_its_factory_declaration_type()
    {
        var lamp = new SdkResourceHandle("Lamp", "acme.light", "Light", "Acme");
        var registry = new SdkResourceDeclarationRegistry(
            [
                new SdkResourceDeclarationDescriptor("Acme", new SdkPluginResourceDeclarationDescriptor("acme.gadget", "Gadget.Load", "Gadget")),
                new SdkResourceDeclarationDescriptor("Acme", new SdkPluginResourceDeclarationDescriptor("acme.print")),
            ])
            .WithResourceHandles([lamp]);

        var undeclared = Assert.Throws<CompilerDiagnosticException>(() => registry.ResolveHandle("Missing", "acme.gadget", default));
        var otherResource = Assert.Throws<CompilerDiagnosticException>(() => registry.ResolveHandle(lamp.Symbol, "acme.gadget", default));
        var withoutFactory = Assert.Throws<CompilerDiagnosticException>(() => registry.ResolveHandle("Missing", "acme.print", default));
        var undeclaredResource = Assert.Throws<CompilerDiagnosticException>(() => registry.ResolveHandle("Missing", "acme.sound", default));

        Assert.Equal("Unknown Gadget resource 'Missing'.", undeclared.Message);
        Assert.Equal("Unknown Gadget resource 'Lamp'.", otherResource.Message);
        Assert.Equal("Unknown acme.print resource 'Missing'.", withoutFactory.Message);
        Assert.Equal("Unknown acme.sound resource 'Missing'.", undeclaredResource.Message);
    }

    // A factory two imported packages declare is refused at the author's call that names it.
    [Fact]
    public void A_factory_declared_by_two_packages_is_refused_at_the_call()
    {
        SdkResourceFactoryContract Contract(string package) => new("sprite_asset", "Asset", "SpriteAsset", [], package);
        var registry = new SdkResourceDeclarationRegistry([], [Contract("A"), Contract("B")]);
        const string Source = "SpriteAsset Hero = Asset(\"hero.png\");";
        var call = new SourceSpan(new SourceFile("game.rcs", Source), 0, Source.Length);

        var error = Assert.Throws<CompilerDiagnosticException>(() => registry.TryResolveFactory("Asset", call, out _));

        Assert.Equal(DiagnosticCodes.ResourceDeclaration, error.Diagnostics[0].Code);
        Assert.Equal(call, error.Diagnostics[0].Location);
    }
}
