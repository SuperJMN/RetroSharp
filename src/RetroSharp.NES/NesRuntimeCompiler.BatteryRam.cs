using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

/// <summary>One partitioned sub-region inside the NES cartridge's 8 KiB PRG-RAM (<c>$6000-$7FFF</c>).</summary>
internal sealed record NesPrgRamRegion(string Name, string RuntimeRegionName, ushort Start, int Bytes);

/// <summary>
/// Cartridge PRG-RAM (<c>$6000-$7FFF</c>) allocated by a NES build whose user storage or a library's RAM block overflowed
/// internal 2 KiB RAM (#4234), for the build report's <c>prgRam</c> section; null when internal RAM sufficed.
/// </summary>
internal sealed record NesPrgRamUse(
    string Cartridge,
    int Bytes,
    bool BatteryBacked,
    string Reason,
    IReadOnlyList<NesPrgRamRegion> Regions)
{
    internal BuildReportSection ToSection() => new(
        "prgRam",
        new PrgRamReport(
            Cartridge,
            Bytes,
            BatteryBacked,
            Reason,
            [.. Regions.Select(region => new PrgRamRegionReport(region.Name, region.Start, region.Bytes))]));

    private sealed record PrgRamRegionReport(string Name, ushort Start, int Bytes);

    private sealed record PrgRamReport(
        string Cartridge,
        int Bytes,
        bool BatteryBacked,
        string Reason,
        IReadOnlyList<PrgRamRegionReport> Regions);
}

/// <summary>
/// The MMC3's 8 KiB PRG-RAM at <c>$6000-$7FFF</c>, visible whatever R6 and R7 hold, which <c>$A001</c> enables
/// (bit 7) and write-protects (bit 6). A Save-only program disables the RAM at bootstrap and enables it only inside
/// <see cref="NesRuntimeCompiler.EmitBatteryRamRoutines"/>; a program whose user storage or a library's RAM block spills into
/// PRG-RAM (#4234) enables it at bootstrap (<c>$80</c>) and keeps it enabled, partitioning <c>$6000-$67FF</c> (2 KiB,
/// two 1 KiB Save copies) from <c>$6800-$7FFF</c> (6 KiB volatile work RAM) when both are used.
/// </summary>
internal static class NesBatteryRam
{
    /// <summary>The MMC3's PRG-RAM protect register.</summary>
    internal const ushort ProtectRegister = 0xA001;

    internal const ushort Start = 0x6000;

    internal const int Bytes = 0x2000;

    /// <summary>Per-copy capacity (1 KiB) when 8 KiB PRG-RAM is shared between Save ($6000-$67FF) and volatile work RAM ($6800-$7FFF).</summary>
    internal const int PartitionedSaveCopyBytes = 0x0400;

    /// <summary>Total Save partition (2 KiB: two 1 KiB copies at $6000-$63FF and $6400-$67FF) beside volatile work RAM.</summary>
    internal const int PartitionedSaveBytes = PartitionedSaveCopyBytes * 2;

    /// <summary>First address of volatile PRG-RAM ($6800-$7FFF, 6 KiB) when coexisting with battery-backed Save.</summary>
    internal const ushort PartitionedWorkRamStart = Start + PartitionedSaveBytes;

    // $A001 for a store or volatile work RAM: the RAM enabled and writable.
    internal const byte Writable = 0x80;

    // $A001 for a Save-only load: the RAM enabled and write-protected. A write of 0 disables it.
    internal const byte ReadOnly = 0xC0;

    internal const string CartridgeName = "mmc3+prg-ram";

    internal static BatteryRamCartridge Cartridge { get; } = new(
        "NES",
        CartridgeName,
        "The program calls the cartridge RAM's hardware work, as Save does, so the build selects the MMC3 with 8 KiB of battery-backed PRG-RAM at $6000-$7FFF and sets the header's battery bit, whatever the program's size. " +
        "The target's MMC3 has four-screen nametables, so the header describes no stock Nintendo board: emulators and flash cartridges run it. " +
        "A program that never calls it keeps the cartridge its size selects.",
        Bytes);

    internal static BatteryRamCartridge SharedCartridge { get; } = new(
        "NES",
        CartridgeName,
        "The program both saves and overflows internal 2 KiB RAM, so the build selects the MMC3 with 8 KiB of battery-backed PRG-RAM at $6000-$7FFF (NES 2.0 header, battery bit set), partitioning $6000-$67FF (2 KiB, two 1 KiB copies) for Save and $6800-$7FFF (6 KiB, zeroed at boot) for volatile work storage, leaving $A001 enabled ($80) from bootstrap.",
        PartitionedSaveBytes,
        TotalBytes: Bytes);
}

internal sealed partial class NesRuntimeCompiler
{
    private const string BatteryRamReadLabel = "battery_ram_read_byte";
    private const string BatteryRamWriteLabel = "battery_ram_write_byte";
    private const string BatteryRamCopyOutLabel = "battery_ram_copy_out";
    private const string BatteryRamCopyInLabel = "battery_ram_copy_in";

    // The copy loop counts in X, where 0 stands for 256.
    private const int LongestBatteryRamCopy = 256;

    private BatteryRamWork? batteryRamWork;

    private BatteryRamWork BatteryRamWork => batteryRamWork ??= new BatteryRamWork(
        usesVolatilePrgRam ? NesBatteryRam.SharedCartridge : NesBatteryRam.Cartridge,
        program.SavesProgress);

    /// <summary>
    /// The cartridge RAM of a program that calls its hardware work, with the storages it copies to and from it; null for
    /// any other program.
    /// </summary>
    internal BatteryRamUse? BatteryRam => BatteryRamWork.Use;

    /// <summary>
    /// The routines a call of the hardware work enters, when the program saves. The byte read: the place in
    /// <see cref="NesRuntimeMemoryLayout.BatteryRam.PlaceLow"/>, A = its byte. The byte write: the
    /// place there, X = the byte. The copies: X bytes (0 for 256) from the address in
    /// <see cref="NesRuntimeMemoryLayout.BatteryRam.FromLow"/> to the one in the place's
    /// pair, out to the RAM or in from it. Each clobbers A, X, Y and the place.
    /// </summary>
    internal void EmitBatteryRamRoutines()
    {
        if (!BatteryRamWork.IsUsed)
        {
            return;
        }

        // When volatile work RAM shares PRG-RAM ($6800-$7FFF), $A001 stays enabled ($80) from bootstrap so
        // main-thread code, NMI handlers, and Save.Load into PRG-RAM storage never race or hit write-protection.
        builder.Label(BatteryRamReadLabel);
        EmitBatteryRamPlace();
        if (!usesVolatilePrgRam)
        {
            builder.LoadAImmediate(NesBatteryRam.ReadOnly);
            builder.StoreAAbsolute(NesBatteryRam.ProtectRegister);
        }

        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(NesRuntimeMemoryLayout.BatteryRam.PlaceLow);
        if (!usesVolatilePrgRam)
        {
            builder.StoreYAbsolute(NesBatteryRam.ProtectRegister); // Y is 0: disabled.
        }

        builder.Return();

        builder.Label(BatteryRamWriteLabel);
        EmitBatteryRamPlace();
        if (!usesVolatilePrgRam)
        {
            builder.LoadAImmediate(NesBatteryRam.Writable);
            builder.StoreAAbsolute(NesBatteryRam.ProtectRegister);
        }

        builder.TransferXToA();
        builder.LoadYImmediate(0);
        builder.StoreAIndirectY(NesRuntimeMemoryLayout.BatteryRam.PlaceLow);
        if (!usesVolatilePrgRam)
        {
            builder.StoreYAbsolute(NesBatteryRam.ProtectRegister); // Y is 0: disabled.
        }

        builder.Return();

        var loop = builder.CreateLabel("battery_ram_copy_loop");
        if (!usesVolatilePrgRam)
        {
            var copy = builder.CreateLabel("battery_ram_copy");
            builder.Label(BatteryRamCopyInLabel);
            builder.LoadAImmediate(NesBatteryRam.ReadOnly);
            builder.BranchRelative(0xD0, copy); // BNE: always, A is not 0.
            builder.Label(BatteryRamCopyOutLabel);
            builder.LoadAImmediate(NesBatteryRam.Writable);
            builder.Label(copy);
            builder.StoreAAbsolute(NesBatteryRam.ProtectRegister);
        }
        else
        {
            builder.Label(BatteryRamCopyInLabel);
            builder.Label(BatteryRamCopyOutLabel);
        }

        builder.LoadYImmediate(0);
        builder.Label(loop);
        builder.LoadAIndirectY(NesRuntimeMemoryLayout.BatteryRam.FromLow);
        builder.StoreAIndirectY(NesRuntimeMemoryLayout.BatteryRam.PlaceLow);
        builder.IncrementY();
        builder.DecrementX();
        builder.BranchRelative(0xD0, loop); // BNE
        if (!usesVolatilePrgRam)
        {
            builder.StoreXAbsolute(NesBatteryRam.ProtectRegister); // X is 0: disabled.
        }

        builder.Return();
    }

    /// <summary>
    /// battery_ram_out(at, storage) and battery_ram_in(at, ref storage): the storage's bytes, in the order its type declares
    /// them, to or from the RAM's bytes from at on, each run in copies of up to 256 bytes.
    /// </summary>
    private void EmitBatteryRamCopy(FunctionSyntax function, FunctionCall call, bool writes)
    {
        var chunks = BatteryRamWork.Place(
            function,
            call,
            program.TargetIntrinsics,
            program.ResourceDeclarations,
            declarations.StorageRuns,
            NesBatteryRam.Start,
            LongestBatteryRamCopy);
        foreach (var chunk in chunks)
        {
            EmitStoreWordImmediate(NesRuntimeMemoryLayout.BatteryRam.FromLow, writes ? chunk.InStorage : chunk.InRam);
            EmitStoreWordImmediate(NesRuntimeMemoryLayout.BatteryRam.PlaceLow, writes ? chunk.InRam : chunk.InStorage);
            builder.LoadXImmediate(chunk.Length & 0xFF);
            builder.CallSubroutine(writes ? BatteryRamCopyOutLabel : BatteryRamCopyInLabel);
        }
    }

    /// <summary>battery_ram_read(at): A = the byte at at.</summary>
    private void EmitBatteryRamRead(FunctionCall call)
    {
        EmitWordExpressionToStorage(call.Parameters.Single(), NesRuntimeMemoryLayout.BatteryRam.PlaceLow, "u16");
        builder.CallSubroutine(BatteryRamReadLabel);
    }

    /// <summary>battery_ram_write(at, value): the byte at at holds value; at is evaluated first, and kept on the stack while value is.</summary>
    private void EmitBatteryRamWrite(FunctionCall call)
    {
        var args = call.Parameters.ToList();
        EmitWordExpressionToStorage(args[0], NesRuntimeMemoryLayout.BatteryRam.PlaceLow, "u16");
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceLow);
        PushTemporaryA();
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceHigh);
        PushTemporaryA();
        EmitExpressionToA(args[1]);
        builder.TransferAToX();
        PopTemporaryA();
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceHigh);
        PopTemporaryA();
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceLow);
        builder.CallSubroutine(BatteryRamWriteLabel);
    }

    // The place's address in the battery-backed RAM: wrapped at its size (8 KiB alone, 2 KiB beside volatile PRG-RAM),
    // from $6000, so no place lies outside the Save partition.
    private void EmitBatteryRamPlace()
    {
        var ramBytes = usesVolatilePrgRam ? NesBatteryRam.PartitionedSaveBytes : NesBatteryRam.Bytes;
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceHigh);
        builder.AndImmediate((ramBytes - 1) >> 8);
        builder.OrImmediate(NesBatteryRam.Start >> 8);
        builder.StoreAZeroPage(NesRuntimeMemoryLayout.BatteryRam.PlaceHigh);
    }
}
