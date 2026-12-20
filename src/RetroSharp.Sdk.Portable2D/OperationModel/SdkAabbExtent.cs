namespace RetroSharp.Sdk.Portable2D;

public abstract record SdkAabbExtent
{
    /// <summary>This extent with the sprite it names, if any, spelled by <paramref name="displayName"/>.</summary>
    internal SdkAabbExtent WithResourceNames(Func<string, string> displayName) =>
        this is SpriteWidth spriteWidth ? spriteWidth with { SpriteId = displayName(spriteWidth.SpriteId) } : this;

    public sealed record Constant(int Value) : SdkAabbExtent;

    public sealed record SpriteWidth(string SpriteId) : SdkAabbExtent;
}
