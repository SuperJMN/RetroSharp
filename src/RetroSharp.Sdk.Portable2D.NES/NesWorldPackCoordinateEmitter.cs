namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

internal sealed class NesWorldPackCoordinateEmitter(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    private Portable2DNesRam.CellQueryBlock Query => worldPack.Query.Required();

    /// <summary>The fast coordinates' entry for a cell known to lie inside the pack, past the bounds checks.</summary>
    internal const string FastCoordinatesInsideLabel = "worldpack_fast_lookup_coordinates_inside";

    public void EmitCoordinates(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string entry,
        string fastCoordinatesEntry)
    {
        if (plan.UsesFastLookup)
        {
            EmitFastLookupCoordinates(builder, plan, fastCoordinatesEntry);
        }
        else
        {
            EmitStandardCoordinates(builder, plan, entry);
        }
    }

    private void EmitStandardCoordinates(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string entry)
    {
        var descriptor = plan.Pack.Descriptor;
        var coordinateBounds = builder.CreateLabel("worldpack_lookup_coordinate_bounds");
        var coordinateSuccess = builder.CreateLabel("worldpack_lookup_coordinate_success");

        builder.Label(entry);
        NesWorldPackPrgHelpers.EmitUnsigned16BoundsCheck(
            builder,
            Query.HardwareXLow,
            descriptor.HardwareWidth,
            coordinateBounds);
        NesWorldPackPrgHelpers.EmitUnsigned16BoundsCheck(
            builder,
            Query.HardwareYLow,
            descriptor.HardwareHeight,
            coordinateBounds);
        new NesWorldPackPrgHelpers(worldPack).EmitDivide16ByConstant(
            builder,
            Query.HardwareXLow,
            Wp.MetatileXLow,
            Wp.SubcellX,
            descriptor.MetatileWidth);
        new NesWorldPackPrgHelpers(worldPack).EmitDivide16ByConstant(
            builder,
            Query.HardwareYLow,
            Wp.MetatileYLow,
            Wp.SubcellY,
            descriptor.MetatileHeight);
        NesWorldPackPrgHelpers.EmitDivide16By8(
            builder,
            Wp.MetatileXLow,
            Wp.ChunkXLow,
            Wp.LocalX);
        NesWorldPackPrgHelpers.EmitDivide16By8(
            builder,
            Wp.MetatileYLow,
            Wp.ChunkYLow,
            Wp.LocalY);

        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.ChunkXLow, Wp.MathResultLow, count: 2);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.ChunkYLow, Wp.MathCountLow, count: 2);
        new NesWorldPackPrgHelpers(worldPack).EmitAddConstantForCount(builder, descriptor.ChunkColumns);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.MathResultLow, Wp.ChunkIndexLow, count: 2);

        var regularWidth = builder.CreateLabel("worldpack_lookup_regular_width");
        var widthReady = builder.CreateLabel("worldpack_lookup_width_ready");
        builder.LoadAAbsolute(Wp.ChunkXHigh);
        builder.CompareImmediate((descriptor.ChunkColumns - 1) >> 8);
        builder.BranchRelative(0xD0, regularWidth);
        builder.LoadAAbsolute(Wp.ChunkXLow);
        builder.CompareImmediate((descriptor.ChunkColumns - 1) & 0xFF);
        builder.BranchRelative(0xD0, regularWidth);
        builder.LoadAImmediate(plan.Geometry.LastChunkWidth);
        builder.JumpAbsolute(widthReady);
        builder.Label(regularWidth);
        builder.LoadAImmediate(8);
        builder.Label(widthReady);
        builder.StoreAAbsolute(Wp.ValidWidth);

        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.LocalX, Wp.MathResultLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.LocalY, Wp.MathCountLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.MathCountHigh);
        new NesWorldPackPrgHelpers(worldPack).EmitAddAbsoluteForCount(builder, Wp.ValidWidth);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.MathResultLow, Wp.CellIndex);

        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.SubcellX, Wp.MathResultLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.SubcellY, Wp.MathCountLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.MathCountHigh);
        new NesWorldPackPrgHelpers(worldPack).EmitAddConstantForCount(builder, descriptor.MetatileWidth);
        NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.MathResultLow, Wp.SubcellIndexLow, count: 2);

        builder.Label(coordinateSuccess);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
        builder.Label(coordinateBounds);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.BoundsError);
        builder.Return();
    }

    private void EmitFastLookupCoordinates(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string entry)
    {
        var descriptor = plan.Pack.Descriptor;
        var bounds = builder.CreateLabel("worldpack_fast_coordinate_bounds");
        var regularWidth = builder.CreateLabel("worldpack_fast_coordinate_regular_width");
        var cellReady = builder.CreateLabel("worldpack_fast_coordinate_cell_ready");

        builder.Label(entry);
        NesWorldPackPrgHelpers.EmitUnsigned16BoundsCheck(
            builder,
            Query.HardwareXLow,
            descriptor.HardwareWidth,
            bounds);

        NesWorldPackPrgHelpers.EmitUnsigned16BoundsCheck(
            builder,
            Query.HardwareYLow,
            descriptor.HardwareHeight,
            bounds);

        builder.Label(FastCoordinatesInsideLabel);
        builder.LoadAAbsolute(Query.HardwareXLow);
        builder.AndImmediate(1);
        builder.StoreAAbsolute(Wp.SubcellIndexLow);
        builder.LoadAAbsolute(Query.HardwareYLow);
        builder.AndImmediate(1);
        builder.ShiftLeftA();
        builder.OrAbsolute(Wp.SubcellIndexLow);
        builder.StoreAAbsolute(Wp.SubcellIndexLow);

        builder.LoadAAbsolute(Query.HardwareXHigh);
        for (var shift = 0; shift < 4; shift++)
        {
            builder.ShiftLeftA();
        }
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Query.HardwareXLow);
        for (var shift = 0; shift < 4; shift++)
        {
            builder.ShiftRightA();
        }
        builder.OrAbsolute(Wp.MathResultLow);
        builder.StoreAAbsolute(Wp.ChunkXLow);

        builder.LoadAAbsolute(Query.HardwareXLow);
        builder.ShiftRightA();
        builder.AndImmediate(7);
        builder.StoreAAbsolute(Wp.LocalX);
        builder.LoadAAbsolute(Query.HardwareYLow);
        builder.ShiftRightA();
        builder.AndImmediate(7);
        builder.StoreAAbsolute(Wp.LocalY);
        builder.LoadAAbsolute(Query.HardwareYLow);
        for (var shift = 0; shift < 4; shift++)
        {
            builder.ShiftRightA();
        }
        builder.StoreAAbsolute(Wp.ChunkYLow);

        // A chunk's index is its row times the chunk columns plus its column, under 256 chunks. One chunk column
        // multiplies by nothing, and leaves the carry the shifts of the row above left.
        NesWorldPackPrgHelpers.EmitMultiplyByteByConstant(builder, Wp.ChunkYLow, descriptor.ChunkColumns);
        builder.ClearCarry();
        builder.AddAbsolute(Wp.ChunkXLow);
        builder.StoreAAbsolute(Wp.ChunkIndexLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.ChunkIndexHigh);
        builder.StoreAAbsolute(Wp.SubcellIndexHigh);

        var lastWidth = plan.Geometry.LastChunkWidth;
        builder.LoadAAbsolute(Wp.ChunkXLow);
        builder.CompareImmediate(descriptor.ChunkColumns - 1);
        builder.BranchRelative(0xD0, regularWidth);
        // LocalY is at most seven, so its product by the last chunk's width fits in the accumulator.
        builder.LoadAAbsolute(Wp.LocalY);
        NesWorldPackPrgHelpers.EmitMultiplyByteByConstant(builder, Wp.LocalY, lastWidth);

        builder.JumpAbsolute(cellReady);
        builder.Label(regularWidth);
        builder.LoadAAbsolute(Wp.LocalY);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.Label(cellReady);
        builder.ClearCarry();
        builder.AddAbsolute(Wp.LocalX);
        builder.StoreAAbsolute(Wp.CellIndex);

        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
        builder.Label(bounds);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.BoundsError);
        builder.Return();
    }
}
