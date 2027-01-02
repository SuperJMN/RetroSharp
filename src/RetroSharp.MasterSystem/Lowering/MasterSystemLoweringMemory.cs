namespace RetroSharp.MasterSystem.Lowering;

/// <summary>
/// Read-only view of <see cref="MasterSystemRuntimeMemoryLayout"/> exposed to library-owned
/// Master System / Game Gear machine extensions without duplicating any address
/// literal outside the layout.
/// </summary>
public static class MasterSystemLoweringMemory
{
    public static class VBlankScroll
    {
        public static ushort Register8 => MasterSystemRuntimeMemoryLayout.VBlankScroll.Register8;

        public static ushort Register9 => MasterSystemRuntimeMemoryLayout.VBlankScroll.Register9;
    }

    /// <summary>The RAM the target takes to change register 8 at <paramref name="splits"/> lines of a frame.</summary>
    public static int ScrollSplitBytes(int splits) => MasterSystemVBlankScroll.SplitBytes(splits);

    public static class Sprites
    {
        public static int HardwareSpriteCount => MasterSystemRuntimeMemoryLayout.Sprites.HardwareSpriteCount;

        public static byte ShadowPage => MasterSystemRuntimeMemoryLayout.Sprites.ShadowPage;

        public static ushort YTableStart => MasterSystemRuntimeMemoryLayout.Sprites.YTableStart;

        public static ushort XPatternTableStart => MasterSystemRuntimeMemoryLayout.Sprites.XPatternTableStart;
    }
}
