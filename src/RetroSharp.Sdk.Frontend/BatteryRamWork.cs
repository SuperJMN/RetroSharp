namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The battery-backed RAM of the cartridge a program that calls the cartridge RAM's hardware work gets on a target: the
/// target's name, the cartridge the build selects and why, and how many bytes the RAM holds.
/// </summary>
public sealed record BatteryRamCartridge(string TargetName, string Cartridge, string Reason, int Bytes, int TotalBytes = 0);

/// <summary>A storage of <paramref name="Bytes"/> bytes the program copies to or from byte <paramref name="At"/> of the cartridge RAM, by the hardware work <paramref name="Work"/>.</summary>
public sealed record BatteryRamTransfer(string Work, int At, int Bytes);

/// <summary>One loop of a copy of the hardware work: <paramref name="Length"/> bytes between the RAM's address <paramref name="InRam"/> and the storage's <paramref name="InStorage"/>.</summary>
public sealed record BatteryRamChunk(int InRam, int InStorage, int Length);

/// <summary>
/// What every target with battery-backed RAM decides the same way about the cartridge RAM's hardware work
/// (<see cref="TargetIntrinsicCatalog.BatteryRam"/>): whether a program calls it (<see cref="IsCalledBy"/>), where each
/// copy of a storage goes and whether it fits the RAM (<see cref="Place"/>), and what the build reports. Each target keeps
/// only its hardware: how the RAM opens, where it appears and the routines that copy.
/// </summary>
public sealed class BatteryRamWork(BatteryRamCartridge cartridge, bool isUsed)
{
    private readonly List<BatteryRamTransfer> transfers = [];

    public BatteryRamCartridge Cartridge { get; } = cartridge;

    /// <summary>Whether the program calls the hardware work (<see cref="IsCalledBy"/>), which so needs the routines and the cartridge.</summary>
    public bool IsUsed { get; } = isUsed;

    /// <summary>
    /// The cartridge RAM of a program that calls its hardware work, with the storages it copies to and from it, each once,
    /// by its place; null for any other program.
    /// </summary>
    public BatteryRamUse? Use => IsUsed
        ? new BatteryRamUse(
            Cartridge,
            transfers.Distinct().OrderBy(transfer => transfer.At).ThenBy(transfer => transfer.Bytes).ThenBy(transfer => transfer.Work, StringComparer.Ordinal).ToArray())
        : null;

    /// <summary>
    /// battery_ram_out(at, storage) and battery_ram_in(at, ref storage): the loops that copy the storage's bytes, in the
    /// order its type declares them, to or from the RAM's bytes from at on, each run of the storage's adjacent addresses
    /// (<paramref name="storageRuns"/>, <see cref="LocalDeclarations.StorageRuns"/>) cut into loops of at most
    /// <paramref name="longestCopy"/> bytes, the RAM's bytes counted from the address <paramref name="ramStart"/> it
    /// appears at. The copy is recorded for the build report. Bytes that would pass the RAM's end are RS3302 at the
    /// storage's span.
    /// </summary>
    public IReadOnlyList<BatteryRamChunk> Place(
        FunctionSyntax function,
        FunctionCall call,
        TargetIntrinsicCatalog intrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        Func<ExpressionSyntax, string, IReadOnlyList<(int Address, int Length)>> storageRuns,
        int ramStart,
        int longestCopy)
    {
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, intrinsics, resourceDeclarations);
        var place = resolved.CompileTimeOperands.Single(operand => operand.Role == TargetIntrinsicOperandRole.FoldedConstant);
        var at = place.Constant
                 ?? throw SdkCallReader.NotConstant(resolved.Argument(place.Slot).Expression, $"The place in the cartridge's RAM that intrinsic '{resolved.Descriptor.IntrinsicId}' copies at", "integer");
        var operand = resolved.CompileTimeOperands.Single(operand => operand.Role == TargetIntrinsicOperandRole.Storage);
        var storage = operand.Storage!;
        var runs = storageRuns(storage, function.Parameters[operand.Slot].Type);
        var bytes = runs.Sum(run => run.Length);
        if (at < 0)
            throw Diagnostics.Error(place.Span, DiagnosticCodes.ResourceLimitExceeded,
                $"Byte {at} precedes the cartridge's RAM. Choose a starting byte from 0 to {Cartridge.Bytes - 1}.");
        if (at + bytes > Cartridge.Bytes)
        {
            var limit = Cartridge.TotalBytes > Cartridge.Bytes
                ? $"of a {Cartridge.TargetName} cartridge's {Cartridge.TotalBytes} bytes of PRG-RAM, this build keeps {Cartridge.Bytes} bytes for the save ({Cartridge.Reason})."
                : $"a {Cartridge.TargetName} cartridge's battery-backed RAM holds {Cartridge.Bytes} bytes.";
            throw Diagnostics.Error(
                storage.Span,
                DiagnosticCodes.ResourceLimitExceeded,
                $"These {bytes} bytes at byte {at} of the cartridge's RAM pass its end: {limit} Keep fewer bytes there.");
        }

        transfers.Add(new BatteryRamTransfer(resolved.Descriptor.IntrinsicId, at, bytes));
        var chunks = new List<BatteryRamChunk>();
        var next = ramStart + at;
        foreach (var run in runs)
        {
            for (var done = 0; done < run.Length; done += longestCopy)
            {
                chunks.Add(new BatteryRamChunk(next + done, run.Address + done, Math.Min(longestCopy, run.Length - done)));
            }

            next += run.Length;
        }

        return chunks;
    }

    /// <summary>
    /// Whether the code the program compiles (<see cref="CompiledCodeWalker"/>) calls the cartridge RAM's hardware work: an
    /// extern that resolves to an entry of <see cref="TargetIntrinsicCatalog.BatteryRam"/> in the program's catalog. A
    /// target asks before it selects its cartridge and emits its fixed routines.
    /// </summary>
    public static bool IsCalledBy(IReadOnlyDictionary<string, FunctionSyntax> functions, TargetIntrinsicCatalog intrinsics) =>
        TargetIntrinsicResolver.CallsAny(
            functions,
            intrinsics,
            intrinsic => intrinsic.BuiltInOperation != TargetIntrinsicOperation.ReadBatteryRamBytes
                         && TargetIntrinsicCatalog.BatteryRam.Any(work => work.IntrinsicId == intrinsic.IntrinsicId));

    /// <summary>
    /// Resolves calls to the target's <c>battery_ram_bytes</c> hardware intrinsic to <paramref name="bytes"/> and
    /// folds enclosing constant expressions, returning <paramref name="program"/> unchanged when none are called.
    /// </summary>
    public static ProgramSyntax SubstituteSize(ProgramSyntax program, TargetIntrinsicCatalog intrinsics, int bytes) =>
        TargetIntrinsicResolver.SubstituteValues(program, intrinsics, intrinsic => Size(intrinsic, bytes));

    /// <summary><paramref name="bytes"/> for the target's <c>battery_ram_bytes</c> hardware intrinsic; null for any other.</summary>
    public static int? Size(TargetIntrinsicDescriptor intrinsic, int bytes) =>
        intrinsic.BuiltInOperation == TargetIntrinsicOperation.ReadBatteryRamBytes ? bytes : null;
}

/// <summary>The battery-backed RAM of the cartridge a program that calls its hardware work gets, and what the program copies to and from it.</summary>
public sealed record BatteryRamUse(BatteryRamCartridge Cartridge, IReadOnlyList<BatteryRamTransfer> Transfers)
{
    /// <summary>The bytes of the RAM the program's storages take, each byte once.</summary>
    public int StorageBytes => Transfers.SelectMany(transfer => Enumerable.Range(transfer.At, transfer.Bytes)).Distinct().Count();

    /// <summary>The build report's section: the cartridge selected, why, and the bytes of each storage the program keeps there.</summary>
    public BuildReportSection ToSection() => new(
        "batteryRam",
        new BatteryRamReport(
            Cartridge.Cartridge,
            Cartridge.Bytes,
            Cartridge.Reason,
            [.. Transfers.Select(transfer => new BatteryRamReportTransfer(transfer.Work, transfer.At, transfer.Bytes))]));

    private sealed record BatteryRamReport(string Cartridge, int Bytes, string Reason, IReadOnlyList<BatteryRamReportTransfer> Storages);

    private sealed record BatteryRamReportTransfer(string Work, int At, int Bytes);
}
