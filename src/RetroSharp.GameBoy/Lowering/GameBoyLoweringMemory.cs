namespace RetroSharp.GameBoy.Lowering;

/// <summary>
/// Read-only view of target-owned hardware RAM in <see cref="GameBoyRuntimeMemoryLayout"/> exposed to
/// library-owned Game Boy machine extensions. Library-owned state lives in blocks reserved through
/// <see cref="RetroSharp.Z80Family.Lowering.IZ80FamilyRamAllocator"/>, never here.
/// </summary>
public static class GameBoyLoweringMemory
{
    public static class Banking
    {
        public static ushort ActualVisibleBank => GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank;
    }

    public static class VBlankScroll
    {
        public static ushort X => GameBoyRuntimeMemoryLayout.VBlankScroll.X;

        public static ushort Y => GameBoyRuntimeMemoryLayout.VBlankScroll.Y;
    }

    /// <summary>The OAM shadow at <c>$C200</c>, which each frame wait's DMA publishes.</summary>
    public static class Sprites
    {
        public static ushort OamShadowStart => GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart;

        public static byte OamShadowPage => GameBoyRuntimeMemoryLayout.Sprites.OamShadowPage;

        public static int HardwareSpriteCount => GameBoyRuntimeMemoryLayout.Sprites.HardwareSpriteCount;
    }

    public static class Runtime
    {
        public static ushort WordScratchHigh => GameBoyRuntimeMemoryLayout.Runtime.WordScratchHigh;
    }
}
