namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// Reports and diagnostics spell the resources an operation names as the program declares them: every world, sprite
// and sprite-width box an operation carries is renamed, and nothing else in it changes.
public sealed class ResourceDisplayNameTests
{
    private static readonly SdkByteExpression Byte = new SdkByteExpression.Constant(0);
    private static readonly SdkWordExpression Word = new SdkWordExpression.Constant(0);
    private static readonly SdkAabbExtent HeroWidth = new SdkAabbExtent.SpriteWidth("hero_symbol");

    // One operation of every kind that names a resource, as collected and as a report spells it.
    public static TheoryData<SpriteDraw, SpriteDraw> Named => new()
    {
        {
            new SpriteDraw("hero_symbol", 1, 2, 3, 0, SpriteTransform.None),
            new SpriteDraw("HERO_SYMBOL", 1, 2, 3, 0, SpriteTransform.None)
        },
    };

    public static TheoryData<SdkCollisionOperation, SdkCollisionOperation> NamedCollision => new()
    {
        { new SdkWorldTileFlagsCall("world_symbol", 1, 2), new SdkWorldTileFlagsCall("WORLD_SYMBOL", 1, 2) },
        { new SdkWorldTileKindScanCall("world_symbol", Word, Word, Byte, Byte), new SdkWorldTileKindScanCall("WORLD_SYMBOL", Word, Word, Byte, Byte) },
        {
            new SdkWorldAabbCall("world_symbol", Word, 1, Word, 2, HeroWidth, 8, WorldTileFlags.Solid, HitTop: false),
            new SdkWorldAabbCall("WORLD_SYMBOL", Word, 1, Word, 2, Renamed, 8, WorldTileFlags.Solid, HitTop: false)
        },
        {
            new SdkWorldAabbCall("world_symbol", Word, 1, Word, 2, HeroWidth, 8, WorldTileFlags.Solid, HitTop: true),
            new SdkWorldAabbCall("WORLD_SYMBOL", Word, 1, Word, 2, Renamed, 8, WorldTileFlags.Solid, HitTop: true)
        },
        {
            new SdkCameraAabbCall("world_symbol", Word, Word, 1, HeroWidth, 8, WorldTileFlags.Solid, HitTop: false),
            new SdkCameraAabbCall("WORLD_SYMBOL", Word, Word, 1, Renamed, 8, WorldTileFlags.Solid, HitTop: false)
        },
        {
            new SdkCameraAabbCall("world_symbol", Word, Word, 1, HeroWidth, 8, WorldTileFlags.Solid, HitTop: true),
            new SdkCameraAabbCall("WORLD_SYMBOL", Word, Word, 1, Renamed, 8, WorldTileFlags.Solid, HitTop: true)
        },
    };

    private static SdkAabbExtent Renamed => new SdkAabbExtent.SpriteWidth("HERO_SYMBOL");

    [Theory]
    [MemberData(nameof(Named))]
    public void An_operation_spells_each_resource_it_names_by_the_given_name(SpriteDraw collected, SpriteDraw reported)
    {
        Assert.Equal(reported, collected.WithResourceNames(symbol => symbol.ToUpperInvariant()));
    }

    [Theory]
    [MemberData(nameof(NamedCollision))]
    public void A_collision_operation_spells_each_resource_it_names_by_the_given_name(SdkCollisionOperation collected, SdkCollisionOperation reported)
    {
        Assert.Equal(reported, collected.WithResourceNames(symbol => symbol.ToUpperInvariant()));
    }
}
