namespace RetroSharp.NES.Lowering;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Read-only view of <see cref="NesRuntimeMemoryLayout"/> exposed to library-owned NES machine
/// extensions without duplicating any address literal outside the layout.
/// </summary>
public static class NesLoweringMemory
{
    public static class Banking
    {
        public static ushort Mmc3R6Shadow => NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow;

        public static ushort Mmc3R7Shadow => NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow;

        /// <summary>The MMC3 R0 shadow: the sprite CHR page the frame boundary selects.</summary>
        public static ushort Mmc3R0Shadow => NesRuntimeMemoryLayout.Banking.Mmc3R0Shadow;
    }

    public static class Sprite
    {
        /// <summary>The OAM shadow page the frame boundary copies to the PPU.</summary>
        public static ushort OamShadow => NesRuntimeMemoryLayout.Sprite.OamShadow;
    }

    public static class Runtime
    {
        public static ushort GameplayTickCount => NesRuntimeMemoryLayout.Runtime.GameplayTickCount;

        public static byte ByteScratch => NesRuntimeMemoryLayout.Runtime.ByteScratch;

        public static byte TransferLow => NesRuntimeMemoryLayout.Runtime.TransferLow;

        public static byte TransferHigh => NesRuntimeMemoryLayout.Runtime.TransferHigh;

        public static byte IndexScratch => NesRuntimeMemoryLayout.Runtime.IndexScratch;

        public static byte ExpressionScratch => NesRuntimeMemoryLayout.Runtime.ExpressionScratch;
    }

    public static class ScrollSplit
    {
        public static ushort Control => NesRuntimeMemoryLayout.ScrollSplit.Control;

        public static ushort ScrollX => NesRuntimeMemoryLayout.ScrollSplit.ScrollX;

        public static ushort ScrollY => NesRuntimeMemoryLayout.ScrollSplit.ScrollY;
    }

    public static class TransferScratch
    {
        public static ushort PendingCommit => NesRuntimeMemoryLayout.TransferScratch.PendingCommit;

        public static ushort SelectedTilesBase => NesRuntimeMemoryLayout.TransferScratch.SelectedTilesBase;

        public const int SelectedTilesCapacityBesideTilemapWrites = NesRuntimeMemoryLayout.TransferScratch.SelectedTilesCapacityBesideTilemapWrites;

        public const int SelectedTilesCapacity = NesRuntimeMemoryLayout.TransferScratch.SelectedTilesCapacity;
    }

    public static class VBlankScroll
    {
        public static ushort Control => NesRuntimeMemoryLayout.VBlankScroll.Control;

        public static ushort X => NesRuntimeMemoryLayout.VBlankScroll.X;

        public static ushort Y => NesRuntimeMemoryLayout.VBlankScroll.Y;
    }
}
