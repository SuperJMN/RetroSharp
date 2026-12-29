namespace RetroSharp.MegaDrive;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public sealed class MegaDriveRomCompiler : ILocalProgram, ICallEffects, IFunctionTarget
{
    public static TargetIntrinsicCatalog Intrinsics { get; } =
        new("md", "Mega Drive", [.. TargetIntrinsicCatalog.PortableIntrinsics, .. TargetIntrinsicCatalog.BatteryRam]);

    public static Target2DCapabilities Capabilities { get; } = new(
        "md", new(256, 224), new(32, 28), new(8, 8), new(64, 32),
        ScrollAxes.Horizontal | ScrollAxes.Vertical, true, true, 62, 0, 64, SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16 | SpriteSizeMode.Sprite16x16,
        16, 4, 4, SpriteTransform.FlipX | SpriteTransform.FlipY)
    {
        HasFixedTextWindow = true,
        QueuesBoardText = true,
        SpriteColumnsFirst = true,
        SupportsMappedBackgroundWrites = false,
        BatteryRamBytes = Cartridge.Battery.Bytes,
        TilemapQueueCapacity = 64,
        ClipsSpritesAtLeftEdge = true,
        PadButtons = 0xFB,
        ScreenFadeLevels = 7,
        PaletteBytes = 128,
        Color = new(16, 4, TargetColorSpace.Rgb333, 0, true, 4, 4, 4, false),
    };

    private readonly IFrontendProgram program;
    private readonly Cartridge rom;
    // A flat cartridge needs no mapper decision before emission. Inlining can remove the last access.
    private BatteryRamWork? battery;
    private BatteryRamWork Battery => battery ??= new(Cartridge.Battery, isUsed: true);
    private readonly MegaDriveMachineExtension? extension;
    private readonly MegaDriveRuntime? runtime;
    private Vdp Video { get; }

    private readonly Dictionary<string, CompilerGeneratedRomTable> tables;
    private readonly UserFunctionCallStack calls;
    private readonly LocalBindings locals;
    private readonly IReadOnlyList<SharedBodyChoice> choices;
    private SdkProgramIndex Index => program.ProgramIndex;
    public ProgramFunctions Functions => Index.Functions;
    public IReadOnlyDictionary<string, StructSyntax> Structs => Index.Structs;
    public IReadOnlyDictionary<string, EnumSyntax> Enums => Index.Enums;
    public IReadOnlyList<DeclarationSymbol> Declarations => Index.Declarations;
    public IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes => Index.StorageGroupTypes;
    public SharedBodyPlan SharedBodyPlan { get; }
    public TargetIntrinsicCatalog TargetIntrinsics => program.TargetIntrinsics;
    public IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables => program.GeneratedRomTables;

    public static MegaDriveImage Compile(IFrontendProgram program, MegaDriveMachineExtension? extension = null) => Compile(program, 0x200, extension);

    // Tests can put code beyond the first 64 KiB without a filler program.
    internal static MegaDriveImage Compile(IFrontendProgram program, int origin, MegaDriveMachineExtension? extension = null)
    {
        program = program.WithBatteryRamBytes(Capabilities.BatteryRamBytes);
        program.ProgramIndex.Require();
        return SharedBodyCompilation.WhereTheyFit(room => new MegaDriveRomCompiler(program, room, origin, extension).Build());
    }

    private MegaDriveRomCompiler(IFrontendProgram program, SharedBodyRoom room, int origin, MegaDriveMachineExtension? extension)
    {
        this.program = program;
        tables = GeneratedRomTables.Values.ToDictionary(table => table.Label);
        rom = new(origin);
        // JSR abs.L + RTS. A packed word transfer takes two MOVE.B abs.W
        // and a shift by eight. Both literal and variable shifts use D1.
        var prices = new SharedBodyCosts(CallCycles: 20 + 16, FrameCycles: 488 * 262, CallBytes: 6, ReturnBytes: 2,
            ByteMoveBytes: 4, ByteCycles: 12, WordMoveBytes: 10, WordCycles: 46, NodeBytes: 6, NodeCycles: 20,
            IndexBytes: 10, IndexCycles: 28, ShiftBytes: 0, ShiftCycles: 0);
        (SharedBodyPlan, choices) = program.PlanSharedBodies(Index, prices, room, GeneratedRomTables.Keys);
        this.extension = extension;
        if (extension != null) program.PrepareExtensions([extension]);
        Video = new Vdp(rom, program, SharedBodyPlan, extension);
        var spell = LanguageFrontend.FunctionSpelling(Functions.Values, Structs.Values, Declarations);
        calls = new(rom, spell);
        var recorder = new CompilerStorageRecorder(calls, Functions.IsAuthored, spell);
        // No recursion. Each nested JSR takes four bytes, even if every
        // detached body is on the stack. Leave room for two nested runtime calls and an exception frame.
        int start = Video.FirstFree;
        if (start > Cartridge.Fault + 1)
            recorder.Record(start - Cartridge.Fault - 1, Cartridge.Fault + 1, "VDP", "pending VDP publication", Index.Main!.Span);
        runtime = extension?.Runtime;
        if (runtime != null)
        {
            Video.Reserve(runtime.Storage);
            recorder.Record(Video.FirstFree - start, start, runtime.Name, "library runtime", Index.Main!.Span);
            start = Video.FirstFree;
        }
        int stackRoom = Cartridge.Stack - start - (runtime == null ? 20 : 22) - (extension?.ExtraStackBytes ?? 0);
        int available = stackRoom - 4 * SharedBodyPlan.Bodies.Count;
        if (available <= 0) throw CapacityExceededException.Stack("Mega Drive", 4 * SharedBodyPlan.Bodies.Count, stackRoom, "");
        locals = new(this, "Mega Drive", new(start, available), recorder,
            (address, type) =>
            {
                Clear(address);
                if (LocalStorageTypes.IsWordBackedType(type)) Clear(address + 1);
            }, bytes => { foreach (int address in bytes) Clear(address); });
        void Clear(int address) => rom.Instruction(0x4238, address); // CLR.B abs.W
    }

    private MegaDriveImage Build()
    {
        var main = Index.Main!;
        locals.DeclareSharedSlots();
        rom.Boot();
        runtime?.Initialize();
        Video.Boot();
        rom.Begin(BuildReportOwners.Main);
        rom.Label("Main()");
        Emit(main.Block);
        rom.Stop(); // stop here when Main returns
        foreach (var body in SharedBodyPlan.Bodies)
        {
            rom.Begin(locals.StorageRecorder.Spell(body.Function.Name));
            rom.Label(Cartridge.BodyLabel(body.Name));
            locals.EmitSharedBody(body, calls, () =>
            {
                Emit(body.Expand(locals.StorageRecorder.Spell));
                rom.Word(0x4E75); // RTS
            });
        }
        Video.EmitRuntime = routine => locals.EmitRoutine(routine.Scratch, frame =>
        {
            var code = new FunctionLowering(this, frame.Access, this, this).Lower(routine.Body, routine.Bytes);
            new M68kSelector(code, frame, this, calls, rom).EmitRegion();
        });
        Video.Routines(Address);
        if (runtime != null)
        {
            rom.Begin(BuildReportOwners.Runtime);
            runtime.Emit();
        }
        if (locals.Storage.HasOverflowed)
        {
            throw CapacityExceededException.UserRamExhausted("Mega Drive", "work RAM", locals.Storage,
                locals.Variables.Select(pair => new UserStorageVariable(pair.Key, pair.Value,
                    LocalStorageTypes.StorageSize(locals.Types[pair.Key]))), locals.Origins);
        }
        if (program.Sidecars.Count != 0)
            throw Unsupported(main.Span, program.Sidecars[0].Owner + " sidecar");
        var variable = LanguageFrontend.VariableSpelling(Functions.Values, Structs.Values, Declarations);
        return rom.Link(locals.Variables.Select(pair => new MegaDriveVariable(variable(pair.Key), locals.Types[pair.Key], 0xFF0000 | pair.Value)).ToArray(),
            [.. locals.StorageRecorder.Slots.Select(slot => slot with { Address = 0xFF0000 | slot.Address })],
            SharedBodyCompilation.ReportSection(choices), tables.Values, battery?.Use);
    }

    private void Emit(BlockSyntax block)
    {
        var code = new FunctionLowering(this, locals.Access, this, this).Lower(block);
        new M68kSelector(code, locals, this, calls, rom).EmitRegion();
    }

    internal static Exception Unsupported(SourceSpan span, string operation) =>
        Diagnostics.Error(span, DiagnosticCodes.TargetConstructUnsupported,
            $"Mega Drive does not yet support '{operation}'. Select another target.");

    internal void Register(CompilerGeneratedRomTable table) => tables.TryAdd(table.Label, table);

    internal void EmitPrimitive(FunctionCall call, M68kOperands operands)
    {
        if (!Functions.TryGetValue(call.Name, out var function)) throw UnsupportedCall(call);
        if (SdkResourceDeclarationResolver.TryResolve(function, out _, program.ResourceDeclarations))
        {
            if (extension?.TryEmitResourceDeclarationCall(call, operands) == true) return;
            throw UnsupportedCall(call);
        }
        if (!function.IsExtern) throw UnsupportedCall(call);
        var descriptor = TargetIntrinsicResolver.Resolve(function, TargetIntrinsics);
        switch (descriptor.BuiltInOperation)
        {
            case TargetIntrinsicOperation.FlushCellWrites: Video.Flush(); return;
            case TargetIntrinsicOperation.QueueCellWrite: Video.QueueCell(operands); return;
            case TargetIntrinsicOperation.SetSpriteEntry: Video.SetEntry(operands); return;
            case TargetIntrinsicOperation.WritePalette: Video.WriteColor(operands); return;
            case TargetIntrinsicOperation.ReadPad: Video.ReadPad(); return;
            case TargetIntrinsicOperation.WaitVBlank: Video.Publish(); return;
            case TargetIntrinsicOperation.ReadBatteryRamByte:
            case TargetIntrinsicOperation.WriteBatteryRamByte:
                bool write = descriptor.BuiltInOperation == TargetIntrinsicOperation.WriteBatteryRamByte;
                operands.Word(0, 0);
                if (write) operands.Byte(1, 1);
                rom.Instruction(0x0240, Battery.Cartridge.Bytes - 1); // ANDI.W
                rom.Word(0xD040); // ADD.W D0,D0
                RamAddress(0);
                rom.Instruction(write ? 0x1181 : 0x1030, 0); // MOVE.B D1,(A0,D0.W) or (A0,D0.W),D0
                return;
            case TargetIntrinsicOperation.ReadBatteryRam:
            case TargetIntrinsicOperation.WriteBatteryRam:
                foreach (var chunk in Battery.Place(function, call, TargetIntrinsics, program.ResourceDeclarations,
                    locals.Declarations.StorageRuns, 0, Battery.Cartridge.Bytes))
                {
                    RamAddress(chunk.InRam);
                    rom.Instruction(0x43F8, chunk.InStorage); // LEA storage.W,A1
                    rom.Instruction(0x303C, chunk.Length - 1);
                    var loop = rom.Here();
                    rom.Word(descriptor.BuiltInOperation == TargetIntrinsicOperation.WriteBatteryRam
                        ? 0x1099 : 0x12D0); // MOVE.B (A1)+,(A0) or (A0),(A1)+
                    rom.Word(0x5488); // ADDQ.L #2,A0
                    rom.Dbcc(0x51C8, loop);
                }
                return;
            case TargetIntrinsicOperation.ReadBankByte:
                var (table, _) = BankReadWork.ResolveCall(function, call, TargetIntrinsics, program.ResourceDeclarations,
                    GeneratedRomTables, program.ImportedRomTables);
                operands.Lookup(1, table);
                return;
        }

        if (extension == null || !(descriptor.ReturnKind == TargetIntrinsicReturnKind.Void
            ? extension.TryEmitCall(call, operands) : extension.TryEmitValueCall(call, operands)))
            throw UnsupportedCall(call);
    }

    internal int Address(string name) => locals.VariableAddress(name);

    private void RamAddress(int offset)
    {
        int address = Cartridge.RamStart + 2 * offset;
        rom.Instruction(0x41F9, address >> 16); rom.Word(address); // LEA addr.L,A0
    }

    private Exception UnsupportedCall(FunctionCall call) =>
        Functions.ContainsKey(call.Name) ? Unsupported(call.Span, TargetIntrinsics.SpellFunction(call.Name))
        : TargetIntrinsics.UnsupportedCall(call.Span, call.Name, calls.InnermostAuthored(Functions.IsAuthored, "Main"));

    IReadOnlyList<int>? ICallEffects.ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.RuntimeOperands(function, program.ResourceDeclarations);
    Instruction.CallSummary ICallEffects.PrimitiveEffects(TargetIntrinsicOperation? operation) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.SharedEffects(SharedBody body) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.TableEffects(string label) => Instruction.CallSummary.Reader(0);
    bool IFunctionTarget.TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit) =>
        extension?.TryEmitTextSinkCall(call, emit, new M68kOperands(rom)) == true;
    void IFunctionTarget.ValidateNarrowing(ExpressionSyntax expression, string destinationType) { }
    void ICallExpansion.EnterForBody(ForSyntax loop) => extension?.EnterForBody(loop);
    void ICallExpansion.LeaveForBody() => extension?.LeaveForBody();
    void ICallExpansion.EnterExpandedCall(FunctionCall call, FunctionSyntax function) => extension?.EnterExpandedCall(call, function);
    void ICallExpansion.LeaveExpandedCall() => extension?.LeaveExpandedCall();
}
