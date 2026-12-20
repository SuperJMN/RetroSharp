namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class MachineExtensionSetTests
{
    [Fact]
    public void Empty_set_is_empty_and_with_appends_in_registration_order()
    {
        var first = new StubExtension("ext.first");
        var second = new StubExtension("ext.second");

        var set = MachineExtensionSet<StubExtension>.Empty.With(first).With(second);

        Assert.True(MachineExtensionSet<StubExtension>.Empty.IsEmpty);
        Assert.False(set.IsEmpty);
        Assert.Equal([first, second], set.Extensions);
    }

    [Fact]
    public void Duplicate_extension_id_is_rejected()
    {
        var a = new StubExtension("dup.ext");
        var b = new StubExtension("dup.ext");

        Assert.Throws<ArgumentException>(() => new MachineExtensionSet<StubExtension>([a, b]));
        Assert.Throws<ArgumentException>(() => MachineExtensionSet<StubExtension>.Empty.With(a).With(b));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_extension_id_is_rejected(string id)
    {
        Assert.Throws<ArgumentException>(() => new MachineExtensionSet<StubExtension>([new StubExtension(id)]));
    }

    [Fact]
    public void Inline_intrinsic_bytes_merges_across_extensions_keeping_the_largest_estimate()
    {
        Assert.Empty(MachineExtensionSet<StubExtension>.Empty.InlineIntrinsicBytes());

        var first = new StubExtension("ext.first", new Dictionary<string, int>
        {
            ["op.a"] = 40,
            ["op.shared"] = 120,
        });
        var second = new StubExtension("ext.second", new Dictionary<string, int>
        {
            ["op.shared"] = 600,
            ["op.b"] = 1500,
        });
        var third = new StubExtension("ext.third", new Dictionary<string, int>
        {
            ["op.shared"] = 200,
        });

        var merged = MachineExtensionSet<StubExtension>.Empty.With(first).With(second).With(third).InlineIntrinsicBytes();

        Assert.Equal(3, merged.Count);
        Assert.Equal(40, merged["op.a"]);
        Assert.Equal(600, merged["op.shared"]);
        Assert.Equal(1500, merged["op.b"]);
    }

    [Fact]
    public void Select_single_or_default_returns_the_sole_answer_and_rejects_multiple_providers()
    {
        var none = new StubExtension("ext.none");
        var first = new StubExtension("ext.first", providerValue: "alpha");
        var second = new StubExtension("ext.second", providerValue: "beta");

        Assert.Null(MachineExtensionSet<StubExtension>.Empty.SelectSingleOrDefault(ext => ext.ProviderValue, "test capability"));
        Assert.Null(new MachineExtensionSet<StubExtension>([none]).SelectSingleOrDefault(ext => ext.ProviderValue, "test capability"));
        Assert.Equal("alpha", new MachineExtensionSet<StubExtension>([none, first]).SelectSingleOrDefault(ext => ext.ProviderValue, "test capability"));

        var conflict = Assert.Throws<InternalCompilerError>(() =>
            new MachineExtensionSet<StubExtension>([first, none, second]).SelectSingleOrDefault(ext => ext.ProviderValue, "test capability"));
        Assert.Contains("test capability", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("ext.first", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("ext.second", conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Publish_storage_merges_extensions_and_extra_storage_and_rejects_duplicate_keys()
    {
        var alpha = SdkPluginLinkedStorage.Constant("u8", 1);
        var beta = SdkPluginLinkedStorage.Constant("u8", 2);
        var extra = SdkPluginLinkedStorage.Constant("u8", 3);
        var first = new StubExtension("ext.first", publishedStorage: new Dictionary<string, SdkPluginLinkedStorage> { ["alpha"] = alpha });
        var second = new StubExtension("ext.second", publishedStorage: new Dictionary<string, SdkPluginLinkedStorage> { ["beta"] = beta });

        var merged = new MachineExtensionSet<StubExtension>([first, second]).PublishStorage(
            ext => ext.PublishedStorage,
            [new KeyValuePair<string, SdkPluginLinkedStorage>("extra", extra)]);
        Assert.Equal(3, merged.Count);
        Assert.Same(alpha, merged["alpha"]);
        Assert.Same(beta, merged["beta"]);
        Assert.Same(extra, merged["extra"]);

        var dupExtension = new StubExtension("ext.dup", publishedStorage: new Dictionary<string, SdkPluginLinkedStorage> { ["alpha"] = beta });
        var extensionConflict = Assert.Throws<InternalCompilerError>(() =>
            new MachineExtensionSet<StubExtension>([first, dupExtension]).PublishStorage(ext => ext.PublishedStorage));
        Assert.Contains("alpha", extensionConflict.Message, StringComparison.Ordinal);

        var extraConflict = Assert.Throws<InternalCompilerError>(() =>
            new MachineExtensionSet<StubExtension>([first]).PublishStorage(
                ext => ext.PublishedStorage,
                [new KeyValuePair<string, SdkPluginLinkedStorage>("alpha", extra)]));
        Assert.Contains("alpha", extraConflict.Message, StringComparison.Ordinal);
    }

    private sealed class StubExtension(
        string id,
        IReadOnlyDictionary<string, int>? inlineIntrinsicBytes = null,
        string? providerValue = null,
        IReadOnlyDictionary<string, SdkPluginLinkedStorage>? publishedStorage = null) : IMachineExtension
    {
        public string Id { get; } = id;

        public string? ProviderValue { get; } = providerValue;

        public IReadOnlyDictionary<string, int> InlineIntrinsicBytes { get; } =
            inlineIntrinsicBytes ?? new Dictionary<string, int>(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishedStorage { get; } =
            publishedStorage ?? new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);
    }
}
