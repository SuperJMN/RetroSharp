using System.Diagnostics.CodeAnalysis;
namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

public enum TargetIntrinsicOperation
{
    // Hardware work a target offers a library's source, named as hardware (ADR 0019 D3, #3346).

    // vblank_wait: enter the next vertical blank and publish pending transfers.
    WaitVBlank,

    // vblank_cell_write: a background cell's tile, written in the next vertical blank.
    QueueCellWrite,

    // vblank_cell_room: how many more cell writes the next vertical blank takes before one waits.
    ReadCellWriteRoom,

    // vblank_cell_flush: the cell writes queued for the next vertical blank, written now, while the display is held off.
    FlushCellWrites,

    // pad_read: the buttons held now, bit n for the portable button n.
    ReadPad,

    // battery_ram_out: a storage's bytes, written to the cartridge's battery-backed RAM.
    WriteBatteryRam,

    // battery_ram_in: a storage's bytes, read from the cartridge's battery-backed RAM.
    ReadBatteryRam,

    // battery_ram_read: one byte of the cartridge's battery-backed RAM.
    ReadBatteryRamByte,

    // battery_ram_write: one byte of the cartridge's battery-backed RAM, written.
    WriteBatteryRamByte,

    // battery_ram_bytes: the byte capacity of the cartridge's battery-backed RAM partition for this build.
    ReadBatteryRamBytes,

    // sprite_entry_set: one entry of the shadow sprite table, published at the next frame boundary.
    SetSpriteEntry,

    // Background pattern transfers from a named table, and their queue hold.
    UploadTiles,
    HoldTileUploads,

    // vblank_scroll_set: hardware background scroll (x, y), published at the next frame boundary (or immediately if no frame wait).
    SetScroll,

    // vblank_palette_write: one byte of the machine's palette memory, shown from the next frame boundary.
    WritePalette,

    // vblank_palette_read: the byte of the machine's palette memory that shows from the next frame boundary.
    ReadPalette,

    // bank_read: one byte of a named read-only ROM data table at a 16-bit offset, restoring the caller's flow bank.
    ReadBankByte,
}

// The language type of an intrinsic's result. A U8 result is a byte the target widens as it widens any u8.
public enum TargetIntrinsicReturnKind
{
    Void,
    Bool,
    U8,
    I16,
}

public enum TargetIntrinsicOperandRole
{
    AssetRef,
    ConstPaletteSlot,
    EnumFlags,
    FoldedConstant,

    // A variable, a field or an element at a constant index, of any type: the bytes it holds, where they lie.
    Storage,

    // A compile-time string naming a read-only ROM data table declared by the program, an analyzer, or an asset importer.
    DataName,
}

public enum TargetIntrinsicImplementationStatus
{
    Supported,
    TracerOnlyUnsupported,
}

/// <summary>
/// A compile-time operand. <see cref="ExpectedResourceId"/> is the resource an AssetRef operand of a plugin's operation
/// names, as its plugin declares it; a target's own intrinsic leaves it null, since which resource it takes is the
/// library's: a resource reaches the operand only through a parameter its requirement effect binds to that resource.
/// </summary>
public sealed record TargetIntrinsicCompileTimeOperand(
    int Slot,
    TargetIntrinsicOperandRole Role,
    string? ExpectedResourceId = null);

public sealed record TargetIntrinsicPluginUnsupportedReason(string OperationId, string? MissingCapabilityId)
{
    public static TargetIntrinsicPluginUnsupportedReason MissingHook(string operationId) => new(operationId, null);

    public static TargetIntrinsicPluginUnsupportedReason MissingCapability(string operationId, string capabilityId) =>
        new(operationId, capabilityId);
}

public sealed record TargetIntrinsicDescriptor
{
    public TargetIntrinsicDescriptor(
        string intrinsicId,
        TargetIntrinsicOperation operation,
        TargetIntrinsicReturnKind returnKind,
        int runtimeArity,
        IEnumerable<TargetIntrinsicCompileTimeOperand>? compileTimeOperands = null,
        TargetIntrinsicImplementationStatus implementationStatus = TargetIntrinsicImplementationStatus.Supported)
    {
        if (runtimeArity < 0)
        {
            throw new InternalCompilerError("Runtime arity cannot be negative.");
        }

        IntrinsicId = intrinsicId;
        Name = intrinsicId;
        BuiltInOperation = operation;
        ReturnKind = returnKind;
        RuntimeArity = runtimeArity;
        CompileTimeOperands = (compileTimeOperands ?? []).OrderBy(operand => operand.Slot).ToArray();
        RequiredPluginCapabilities = [];
        PluginValidators = [];
        ImplementationStatus = implementationStatus;

        var duplicate = CompileTimeOperands
            .GroupBy(operand => operand.Slot)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InternalCompilerError($"Intrinsic '{intrinsicId}' declares compile-time operand slot {duplicate.Key + 1} more than once.");
        }
    }

    private TargetIntrinsicDescriptor(
        string pluginId,
        SdkPluginOperationDescriptor operation,
        SdkPluginTargetLoweringDescriptor loweringHook,
        IEnumerable<SdkPluginValidatorDescriptor> validators)
    {
        PluginId = pluginId;
        IntrinsicId = operation.OperationId;
        Name = operation.OperationId;
        ReturnKind = SdkPluginAdapter.ToTargetReturnKind(operation.ReturnKind);
        RuntimeArity = operation.RuntimeArity;
        CompileTimeOperands = operation.CompileTimeOperands.Select(SdkPluginAdapter.ToTargetOperand).ToArray();
        RequiredPluginCapabilities = operation.RequiredCapabilities;
        PluginOperation = operation;
        PluginTargetLowering = loweringHook;
        PluginValidators = validators.ToArray();
        ImplementationStatus = TargetIntrinsicImplementationStatus.Supported;
    }

    public string IntrinsicId { get; }
    public string Name { get; }
    public TargetIntrinsicOperation Operation =>
        BuiltInOperation ?? throw new InternalCompilerError($"SDK plugin intrinsic '{IntrinsicId}' has no built-in target intrinsic operation.");

    public TargetIntrinsicOperation? BuiltInOperation { get; }
    public TargetIntrinsicReturnKind ReturnKind { get; }
    public int RuntimeArity { get; }
    public IReadOnlyList<TargetIntrinsicCompileTimeOperand> CompileTimeOperands { get; }
    public IReadOnlyList<string> RequiredPluginCapabilities { get; }
    // The plugin that owns a plugin operation, for the errors of its hooks.
    public string PluginId { get; } = null!;
    public SdkPluginOperationDescriptor PluginOperation { get; } = null!;
    public SdkPluginTargetLoweringDescriptor PluginTargetLowering { get; } = null!;
    public IReadOnlyList<SdkPluginValidatorDescriptor> PluginValidators { get; }
    public TargetIntrinsicImplementationStatus ImplementationStatus { get; }
    /// <summary>
    /// Estimated bytes this target emits inline at a call site, beyond a plain call, for shared-body sizing (#3486);
    /// zero when the target lowers the intrinsic to a small call or a few instructions.
    /// </summary>
    public int InlineBytes { get; init; }
    public bool IsPluginOperation => PluginOperation is not null;
    public int Arity => RuntimeArity + CompileTimeOperands.Count;

    /// <summary>Whether operand <paramref name="slot"/> takes storage (<see cref="TargetIntrinsicOperandRole.Storage"/>).</summary>
    public bool TakesStorageAt(int slot) =>
        CompileTimeOperands.Any(operand => operand.Slot == slot && operand.Role == TargetIntrinsicOperandRole.Storage);

    /// <summary>Whether operand <paramref name="slot"/> takes a compile-time ROM data table name (<see cref="TargetIntrinsicOperandRole.DataName"/>).</summary>
    public bool TakesDataNameAt(int slot) =>
        CompileTimeOperands.Any(operand => operand.Slot == slot && operand.Role == TargetIntrinsicOperandRole.DataName);

    public static TargetIntrinsicDescriptor FromPluginOperation(
        string pluginId,
        SdkPluginOperationDescriptor operation,
        SdkPluginTargetLoweringDescriptor loweringHook,
        IEnumerable<SdkPluginValidatorDescriptor> validators)
    {
        return new TargetIntrinsicDescriptor(pluginId, operation, loweringHook, validators);
    }
}

public sealed class TargetIntrinsicCatalog
{
    private readonly Dictionary<string, TargetIntrinsicDescriptor> intrinsics;
    private readonly IReadOnlyDictionary<string, TargetIntrinsicPluginUnsupportedReason> unsupportedPluginOperations;
    private Func<string, string>? spellFunction;
    private IReadOnlyDictionary<string, string>? aggregateTypes;

    /// <summary>
    /// The intrinsics of the portable SDK surface, which every target declares; a target adds its
    /// own beside them.
    /// </summary>
    public static IReadOnlyList<TargetIntrinsicDescriptor> PortableIntrinsics { get; } =
    [
        // Wait for a fresh vertical blank, publish the hardware shadows and drain pending transfers.
        new TargetIntrinsicDescriptor("vblank_wait", TargetIntrinsicOperation.WaitVBlank,
            TargetIntrinsicReturnKind.Void, runtimeArity: 0),
        // Cell column (wrapping at 32), row (past the map: dropped) and tile of the background map, written in the
        // next vertical blank through the target's queue of cell writes; a full queue waits for a vertical blank.
        new TargetIntrinsicDescriptor("vblank_cell_write", TargetIntrinsicOperation.QueueCellWrite,
            TargetIntrinsicReturnKind.Void, runtimeArity: 3),
        // The queue's capacity less the writes it holds.
        new TargetIntrinsicDescriptor("vblank_cell_room", TargetIntrinsicOperation.ReadCellWriteRoom,
            TargetIntrinsicReturnKind.U8, runtimeArity: 0),
        // Every cell write the target has queued for the next vertical blank, written to the background map before it
        // returns. Only while a commit holds the display off, whose video memory is open on every target.
        new TargetIntrinsicDescriptor("vblank_cell_flush", TargetIntrinsicOperation.FlushCellWrites,
            TargetIntrinsicReturnKind.Void, runtimeArity: 0),
        // The buttons held now, bit n for the button n of A, B, Select, Start, Right, Left, Up, Down; a button the pad
        // lacks is never held. No video access, so safe anywhere.
        new TargetIntrinsicDescriptor("pad_read", TargetIntrinsicOperation.ReadPad,
            TargetIntrinsicReturnKind.U8, runtimeArity: 0),
        // One entry of the RAM shadow sprite table (index, x, y, tile, attrs), published at the next frame boundary
        // (#3346, #4823). Coordinates, tile and attrs are the machine's own hardware bytes (attrs is ignored on Master
        // System and Game Gear); an index past the machine's sprite table is dropped.
        new TargetIntrinsicDescriptor("sprite_entry_set", TargetIntrinsicOperation.SetSpriteEntry,
            TargetIntrinsicReturnKind.Void, runtimeArity: 5),
        // Hardware background scroll (x, y), published at the next frame boundary with the sprites, or safely at once
        // in a program that never waits for a frame (#3346, #4818). Hardware background surfaces differ by machine:
        // GB wraps 256x256, SMS/GG wraps 256x224, and NES wraps y mod 240 over a 512 px-wide horizontal pair of
        // nametables under 2-screen vertical mirroring.
        new TargetIntrinsicDescriptor("vblank_scroll_set", TargetIntrinsicOperation.SetScroll,
            TargetIntrinsicReturnKind.Void, runtimeArity: 2),
        // One byte of the machine's palette memory (entry, color), shown from the next frame boundary, or from the next
        // vertical blank in a program that never waits for a frame (#3346, #4825). The entry wraps at the palette's
        // size and the color is the machine's own byte: on the Game Boy entries 0-2 are BGP, OBP0 and OBP1 (3 is
        // dropped); on the NES the 32 entries at $3F00; on the Master System the 32 CRAM entries; on the Game Gear the
        // 64 CRAM bytes, two to an entry (GGGGRRRR, then ----BBBB).
        new TargetIntrinsicDescriptor("vblank_palette_write", TargetIntrinsicOperation.WritePalette,
            TargetIntrinsicReturnKind.Void, runtimeArity: 2),
        // The byte of the machine's palette memory (entry) that shows from the next frame boundary: what the boot or the
        // last scene activation loaded, or what a vblank_palette_write left since (#4952). The entry wraps as the
        // write's; on the Game Boy entry 3 answers 0. Library source reads a scene's colors with it.
        new TargetIntrinsicDescriptor("vblank_palette_read", TargetIntrinsicOperation.ReadPalette,
            TargetIntrinsicReturnKind.U8, runtimeArity: 1),
        // One byte of a named read-only ROM data table at a 16-bit offset (table, offset), placed in a switchable ROM
        // bank when banked; restores the caller's flow bank on return (#3346, #4821). Safe anywhere; no video access.
        new TargetIntrinsicDescriptor("bank_read", TargetIntrinsicOperation.ReadBankByte,
            TargetIntrinsicReturnKind.U8, runtimeArity: 1,
            [new TargetIntrinsicCompileTimeOperand(0, TargetIntrinsicOperandRole.DataName)]),
    ];

    /// <summary>Background pattern transfers in the next vertical blanks, on targets with writable patterns.</summary>
    public static IReadOnlyList<TargetIntrinsicDescriptor> TileUploads { get; } =
    [
        // A hardware transfer record at a byte offset in a named ROM table.
        new TargetIntrinsicDescriptor("vblank_tile_upload", TargetIntrinsicOperation.UploadTiles,
            TargetIntrinsicReturnKind.Void, runtimeArity: 1,
            [new TargetIntrinsicCompileTimeOperand(0, TargetIntrinsicOperandRole.DataName)]),
        // Hold the queue without losing the waiting writes, or resume it.
        new TargetIntrinsicDescriptor("vblank_tile_upload_hold", TargetIntrinsicOperation.HoldTileUploads,
            TargetIntrinsicReturnKind.Void, runtimeArity: 1),
    ];

    /// <summary>
    /// Hardware work of the targets whose cartridge holds battery-backed RAM, which keeps its bytes while the console is
    /// off; each such target adds it to its catalog, and on any other the declaration is an error. A program that calls
    /// any of it gets that cartridge. The RAM is open only while a call runs. A place is a byte of the RAM, counted from
    /// its first. <c>battery_ram_out(at, storage)</c> writes the bytes the storage holds, a variable, a field or an element
    /// at a constant index of any type, from the place on, in the order its type declares them, and
    /// <c>battery_ram_in(at, ref storage)</c> reads them back into it; their place is a constant, and bytes that would pass
    /// the RAM's end are an error. <c>battery_ram_read(at)</c> answers the byte at a place and <c>battery_ram_write(at, value)</c>
    /// writes it; their place is a run-time value, which wraps at the RAM's size.
    /// </summary>
    public static IReadOnlyList<TargetIntrinsicDescriptor> BatteryRam { get; } =
    [
        new("battery_ram_out", TargetIntrinsicOperation.WriteBatteryRam, TargetIntrinsicReturnKind.Void, runtimeArity: 0,
        [
            new TargetIntrinsicCompileTimeOperand(0, TargetIntrinsicOperandRole.FoldedConstant),
            new TargetIntrinsicCompileTimeOperand(1, TargetIntrinsicOperandRole.Storage),
        ]),
        new("battery_ram_in", TargetIntrinsicOperation.ReadBatteryRam, TargetIntrinsicReturnKind.Void, runtimeArity: 0,
        [
            new TargetIntrinsicCompileTimeOperand(0, TargetIntrinsicOperandRole.FoldedConstant),
            new TargetIntrinsicCompileTimeOperand(1, TargetIntrinsicOperandRole.Storage),
        ]),
        new("battery_ram_read", TargetIntrinsicOperation.ReadBatteryRamByte, TargetIntrinsicReturnKind.U8, runtimeArity: 1),
        new("battery_ram_write", TargetIntrinsicOperation.WriteBatteryRamByte, TargetIntrinsicReturnKind.Void, runtimeArity: 2),
        new("battery_ram_bytes", TargetIntrinsicOperation.ReadBatteryRamBytes, TargetIntrinsicReturnKind.I16, runtimeArity: 0),
    ];

    public TargetIntrinsicCatalog(string targetId, string targetName, IEnumerable<TargetIntrinsicDescriptor> intrinsics)
        : this(targetId, targetName, intrinsics, new Dictionary<string, TargetIntrinsicPluginUnsupportedReason>(StringComparer.Ordinal))
    {
    }

    private TargetIntrinsicCatalog(
        string targetId,
        string targetName,
        IEnumerable<TargetIntrinsicDescriptor> intrinsics,
        IReadOnlyDictionary<string, TargetIntrinsicPluginUnsupportedReason> unsupportedPluginOperations,
        TargetFunctionSelection? functionSelection = null)
    {
        FunctionSelection = functionSelection;
        TargetId = targetId;
        TargetName = targetName;
        this.intrinsics = intrinsics.ToDictionary(intrinsic => intrinsic.Name, StringComparer.Ordinal);
        this.unsupportedPluginOperations = unsupportedPluginOperations;
    }

    public string TargetId { get; }
    public string TargetName { get; }

    /// <summary>The functions target selection removed from the program; null for a catalog that selected none.</summary>
    public TargetFunctionSelection? FunctionSelection { get; }

    public IReadOnlyCollection<TargetIntrinsicDescriptor> Intrinsics => intrinsics.Values;

    public TargetIntrinsicCatalog WithSdkPlugins(SdkPluginRegistry registry)
    {
        var support = registry.TargetSupportFor(TargetId);
        return new TargetIntrinsicCatalog(
            TargetId,
            TargetName,
            intrinsics.Values.Concat(support.SupportedDescriptors),
            support.UnsupportedOperations) { spellFunction = spellFunction, aggregateTypes = aggregateTypes };
    }

    /// <summary>
    /// A function's name as its author calls it, for a message: a specialization of an extern with type parameters by
    /// the extern's name. Its lowered name in a catalog that was given no spelling.
    /// </summary>
    public string SpellFunction(string function) => spellFunction?.Invoke(function) ?? function;

    /// <summary>The catalog that spells functions, from their lowered names, as <paramref name="spell"/> does.</summary>
    public TargetIntrinsicCatalog WithFunctionSpelling(Func<string, string> spell) =>
        new(TargetId, TargetName, intrinsics.Values, unsupportedPluginOperations, FunctionSelection) { spellFunction = spell, aggregateTypes = aggregateTypes };

    /// <summary>
    /// Whether <paramref name="type"/> is an aggregate type (a struct, class or union) of the program, with its name as
    /// its author spells it. False in a catalog that was given no program types.
    /// </summary>
    public bool TrySpellAggregateType(string type, [NotNullWhen(true)] out string? spelled)
    {
        if (aggregateTypes is not null && aggregateTypes.TryGetValue(type, out spelled))
        {
            return true;
        }

        spelled = null;
        return false;
    }

    /// <summary>The catalog that recognizes the program's aggregate types by their lowered names, with their authored spellings.</summary>
    public TargetIntrinsicCatalog WithAggregateTypes(IReadOnlyDictionary<string, string> types) =>
        new(TargetId, TargetName, intrinsics.Values, unsupportedPluginOperations, FunctionSelection) { spellFunction = spellFunction, aggregateTypes = types };

    /// <summary>The error for a call of <paramref name="callee"/>, in <paramref name="caller"/>, that the target cannot emit.</summary>
    public Exception UnsupportedCall(SourceSpan at, string callee, string caller) =>
        FunctionSelection?.UnsupportedCall(at, callee, caller) ?? TargetFunctionSelection.InternalError(TargetId, callee);

    public TargetIntrinsicCatalog WithFunctionSelection(TargetFunctionSelection selection) =>
        new(TargetId, TargetName, intrinsics.Values, unsupportedPluginOperations, selection) { spellFunction = spellFunction, aggregateTypes = aggregateTypes };

    /// <summary>
    /// The catalog with each built-in intrinsic whose <see cref="TargetIntrinsicOperation"/> is in
    /// <paramref name="inlineBytes"/> carrying that target's inline byte estimate for shared-body sizing (#3486).
    /// </summary>
    public TargetIntrinsicCatalog WithInlineBytes(IReadOnlyDictionary<TargetIntrinsicOperation, int> inlineBytes) =>
        new(
            TargetId,
            TargetName,
            intrinsics.Values.Select(descriptor =>
                descriptor.BuiltInOperation is { } operation && inlineBytes.TryGetValue(operation, out var bytes)
                    ? descriptor with { InlineBytes = bytes }
                    : descriptor),
            unsupportedPluginOperations,
            FunctionSelection) { spellFunction = spellFunction, aggregateTypes = aggregateTypes };

    /// <summary>
    /// The catalog with each intrinsic or plugin operation whose name is in <paramref name="inlineBytes"/> carrying
    /// that inline byte estimate for shared-body sizing (#3486).
    /// </summary>
    public TargetIntrinsicCatalog WithInlineBytes(IReadOnlyDictionary<string, int> inlineBytes) =>
        inlineBytes.Count == 0
            ? this
            : new(
                TargetId,
                TargetName,
                intrinsics.Values.Select(descriptor =>
                    inlineBytes.TryGetValue(descriptor.Name, out var bytes)
                        ? descriptor with { InlineBytes = bytes }
                        : descriptor),
                unsupportedPluginOperations,
                FunctionSelection) { spellFunction = spellFunction, aggregateTypes = aggregateTypes };

    public bool TryResolve(string name, out TargetIntrinsicDescriptor descriptor)
    {
        return intrinsics.TryGetValue(name, out descriptor!);
    }

    public TargetIntrinsicDescriptor Resolve(string name, string functionName, SourceSpan span) =>
        TryResolve(name, functionName, span, out var descriptor, out var rejection)
            ? descriptor
            : throw new CompilerDiagnosticException(rejection);

    /// <summary>The intrinsic <paramref name="name"/>, or false with the diagnostic that says why this target has none.</summary>
    public bool TryResolve(
        string name,
        string functionName,
        SourceSpan span,
        [NotNullWhen(true)] out TargetIntrinsicDescriptor? descriptor,
        [NotNullWhen(false)] out Diagnostic? rejection)
    {
        rejection = null;
        if (TryResolve(name, out descriptor))
        {
            return true;
        }

        var message = unsupportedPluginOperations.TryGetValue(name, out var reason)
            ? reason.MissingCapabilityId is not null
                ? $"Target '{TargetId}' does not provide SDK plugin capability '{reason.MissingCapabilityId}' required by feature '{name}' on extern function '{functionName}'."
                : $"Target '{TargetId}' does not support SDK plugin feature '{name}' on extern function '{functionName}'."
            : $"Target '{TargetId}' does not support intrinsic '{name}' on extern function '{functionName}'.";
        rejection = Diagnostics.At(span, DiagnosticCodes.ExternIntrinsicDeclaration, message);
        return false;
    }
}
