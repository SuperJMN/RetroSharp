namespace RetroSharp.Sdk.CompilerModel.Tests;

using Xunit;

public sealed class TargetIntrinsicCatalogTests
{
    [Fact]
    public void Target_intrinsic_catalog_exposes_declared_intrinsics()
    {
        var catalog = new TargetIntrinsicCatalog(
            "gb",
            "Game Boy",
            TargetIntrinsicCatalog.PortableIntrinsics);

        Assert.True(catalog.TryResolve("vblank_wait", out var waitFrame));
        Assert.Equal("vblank_wait", waitFrame.IntrinsicId);
        Assert.Equal(TargetIntrinsicOperation.WaitVBlank, waitFrame.Operation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, waitFrame.ReturnKind);
        Assert.Equal(0, waitFrame.Arity);

        Assert.True(catalog.TryResolve("vblank_cell_flush", out var flush));
        Assert.Equal(TargetIntrinsicOperation.FlushCellWrites, flush.Operation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, flush.ReturnKind);
        Assert.Equal(0, flush.Arity);
    }

    [Fact]
    public void Portable_input_value_intrinsics_are_not_part_of_the_central_catalog()
    {
        var operations = Enum.GetNames<TargetIntrinsicOperation>();
        var factories = typeof(TargetIntrinsicDescriptor).GetMethods().Select(method => method.Name);
        Assert.DoesNotContain("ButtonJustPressed", operations);
        Assert.DoesNotContain("ButtonJustReleased", operations);
        Assert.DoesNotContain("ButtonHoldTicks", operations);
        Assert.DoesNotContain("ButtonJustPressed", factories);
        Assert.DoesNotContain("ButtonJustReleased", factories);
        Assert.DoesNotContain("ButtonHoldTicks", factories);
    }

    [Fact]
    public void Background_animation_toggle_is_not_part_of_the_central_catalog()
    {
        Assert.DoesNotContain("SetBackgroundAnimationEnabled", Enum.GetNames<TargetIntrinsicOperation>());
        Assert.DoesNotContain("SetBackgroundAnimationEnabled", typeof(TargetIntrinsicDescriptor).GetMethods().Select(method => method.Name));
    }

    [Fact]
    public void WithInlineBytes_attaches_inline_sizes_to_matching_operations_and_leaves_others_zero()
    {
        var catalog = new TargetIntrinsicCatalog(
            "gb",
            "Game Boy",
            TargetIntrinsicCatalog.PortableIntrinsics).WithInlineBytes(new Dictionary<TargetIntrinsicOperation, int>
            {
                [TargetIntrinsicOperation.WaitVBlank] = 150,
            });

        Assert.True(catalog.TryResolve("vblank_wait", out var waitFrame));
        Assert.Equal(150, waitFrame.InlineBytes);
        Assert.True(catalog.TryResolve("vblank_cell_flush", out var flush));
        Assert.Equal(0, flush.InlineBytes);
    }

    [Fact]
    public void WithInlineBytes_by_name_attaches_sizes_and_preserves_aggregate_types()
    {
        var baseCatalog = new TargetIntrinsicCatalog(
            "gb",
            "Game Boy",
            TargetIntrinsicCatalog.PortableIntrinsics).WithAggregateTypes(new Dictionary<string, string> { ["s_hero"] = "Hero" });

        Assert.Same(baseCatalog, baseCatalog.WithInlineBytes(new Dictionary<string, int>()));

        var sized = baseCatalog.WithInlineBytes(new Dictionary<string, int> { ["vblank_wait"] = 1500 });

        Assert.True(sized.TryResolve("vblank_wait", out var waitFrame));
        Assert.Equal(1500, waitFrame.InlineBytes);
        Assert.True(sized.TryResolve("vblank_cell_flush", out var flush));
        Assert.Equal(0, flush.InlineBytes);
        Assert.True(sized.TrySpellAggregateType("s_hero", out var spelled));
        Assert.Equal("Hero", spelled);
    }
}
