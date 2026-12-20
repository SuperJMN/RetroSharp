namespace RetroSharp.AI.Host.Tests;

/// <summary>
/// A frame as RetroArch 1.22.2 posts it to its AI Service's URL on <c>AI_SERVICE</c> (#4465): the <c>image</c> of the
/// post's JSON, an 8-bit RGB PNG its own encoder wrote (rows filtered Sub, Up and Paeth), captured from PicoDrive
/// running the Game Gear ROM of <c>samples/emberwick-ai</c> at its first scene: 160 by 144 pixels in 17 colours.
/// </summary>
internal static class RetroArchPostedFrame
{
    public const int Width = 160;
    public const int Height = 144;
    public const int Colors = 17;

    /// <summary>The grass at the screen's corners, the hero's skin and his tunic, at (0, 0), (159, 143), (80, 72) and (84, 66).</summary>
    public static readonly uint[] Sampled = [0x429A42, 0x429A42, 0xFFDF9C, 0x10AA42];

    public static readonly string ImageBase64 = string.Concat(
        """
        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
        """.Split('\n', StringSplitOptions.TrimEntries));

    /// <summary>The post's body: the image, and the label and the pad's state RetroArch sends with it.</summary>
    public static string Body(string imageBase64) =>
        "{\"image\":\"" + imageBase64 + "\",\"label\":\"mega_drive__emberwick-ai\",\"state\":{\"paused\":0,\"b\":0,\"y\":0,\"select\":0,\"start\":0,\"up\":0,\"down\":0,\"left\":0,\"right\":0,\"a\":0,\"x\":0,\"l\":0,\"r\":0,\"l2\":0,\"r2\":0,\"l3\":0,\"r3\":0}}";
}
