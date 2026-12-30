namespace RetroSharp.Sdk.Portable2D;

// The facts of Portable2D's resources its binders (Portable2DResources) check and the targets read: palettes, animation
// clips, fonts, icons, music and sprites.

/// <summary>
/// Parser-free raw palette facts. Targets retain their distinct ranges, physical
/// encoding, upload scheduling, and write-safety policy.
/// </summary>
public sealed record SdkPluginRawPaletteDescriptor(
    string InvocationName,
    IReadOnlyList<int> Values)
{
    public IReadOnlyList<int> Values { get; } = Array.AsReadOnly(Values.ToArray());
}

/// <summary>
/// Parser-free portable palette facts. Targets retain capability checks, encoding,
/// palette-RAM/register writes, scheduling, ABI, and physical safety.
/// </summary>
public sealed record SdkPluginPaletteDescriptor(
    string InvocationName,
    PaletteKind Kind,
    int Slot,
    IReadOnlyList<int> Tones)
{
    public IReadOnlyList<int> Tones { get; } = Array.AsReadOnly(Tones.ToArray());
}

/// <summary>How an AnimationClip goes on once its frames have all been shown, as its tag says.</summary>
public enum SdkPluginAnimationRepeat
{
    Loop,
    PingPong,
    Once,
    PingPongOnce,
}

/// <summary>The one rule for the timeline a clip plays: the forward frames, a ping-pong clip's way back and a PingPongOnce clip's hold.</summary>
public static class SdkPluginAnimationTimeline
{
    /// <summary>Whether a clip starts over after its last tick, instead of holding it.</summary>
    public static bool Loops(SdkPluginAnimationRepeat repeat) => repeat is SdkPluginAnimationRepeat.Loop or SdkPluginAnimationRepeat.PingPong;

    /// <summary>What a message about a clip's total duration adds of one that also plays its way back.</summary>
    public static string WayBack(SdkPluginAnimationRepeat repeat) =>
        repeat is SdkPluginAnimationRepeat.PingPong or SdkPluginAnimationRepeat.PingPongOnce ? ", the way back included" : "";

    /// <summary>
    /// The (frame offset from the first frame, duration) entries <paramref name="repeat"/> plays for a clip with
    /// <paramref name="frameDurations"/>, in any unit of time: the frames forward, then for a ping-pong clip the way back
    /// without repeating the endpoints.
    /// </summary>
    public static IReadOnlyList<(int Frame, int Duration)> Walk(IReadOnlyList<int> frameDurations, SdkPluginAnimationRepeat repeat)
    {
        var count = frameDurations.Count;
        var steps = Enumerable.Range(0, count).ToList();
        if (repeat is SdkPluginAnimationRepeat.PingPong or SdkPluginAnimationRepeat.PingPongOnce)
        {
            steps.AddRange(Enumerable.Range(1, Math.Max(count - 2, 0)).Reverse());
        }

        return [.. steps.Select(step => (step, frameDurations[step]))];
    }

    /// <summary><paramref name="walk"/>, in ticks, and the tick a PingPongOnce clip holds its first frame for.</summary>
    public static IReadOnlyList<(int Frame, int Duration)> WithHold(IReadOnlyList<(int Frame, int Duration)> walk, SdkPluginAnimationRepeat repeat) =>
        repeat == SdkPluginAnimationRepeat.PingPongOnce ? [.. walk, (walk[0].Frame, 1)] : walk;
}

/// <summary>A checked icon: an image of one 8x8 picture.</summary>
public sealed record SdkPluginIconAssetDescriptor(string HandleSymbol, string DisplayName);

/// <summary>A checked font: one 8x8 glyph of its image for each of its characters, in reading order.</summary>
public sealed record SdkPluginFontAssetDescriptor(
    string HandleSymbol,
    string DisplayName,
    string Characters);

/// <summary>A music asset's file: a VGM/VGZ log, or a <c>retrosharp.music.v1</c> envelope naming each platform's log.</summary>
public enum SdkPluginMusicSourceForm { DirectTrace, PortableEnvelope }

/// <summary>Portable facts only; no target bytes, variants, banks, or runtime state cross this boundary.</summary>
public sealed record SdkPluginMusicAssetInterpretation(
    string HandleSymbol,
    string DisplayName,
    SdkPluginMusicSourceForm SourceForm);

/// <summary>Authored SpriteAsset facts. Its file gives its frames and its box.</summary>
public sealed record SdkPluginSpriteAssetDescriptor(
    string HandleSymbol,
    string DisplayName,
    string DeclaredPath,
    int MaxPaletteSlots);
