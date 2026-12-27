namespace RetroSharp.MegaDrive;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public sealed class MegaDriveRomCompiler : ILocalProgram, ICallEffects, IFunctionTarget
{
    public static TargetIntrinsicCatalog Intrinsics { get; } =
        new("md", "Mega Drive", TargetIntrinsicCatalog.PortableIntrinsics);

    public static Target2DCapabilities Capabilities { get; } = new(
        "md", new(256, 224), new(32, 28), new(8, 8), new(32, 32),
        ScrollAxes.Vertical, false, true, 32, 0, 64, SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16 | SpriteSizeMode.Sprite16x16,
        16, 4, 4, SpriteTransform.FlipX | SpriteTransform.FlipY)
    {
        SupportsBackgroundUpdates = false,
        TilemapQueueCapacity = 64,
        ClipsSpritesAtLeftEdge = true,
        PadButtons = 0xFB,
        PaletteBytes = 128,
        Color = new(16, 4, TargetColorSpace.Rgb333, 0, true, 4, 4, 4, false),
    };

    private readonly IFrontendProgram program;
    private readonly Cartridge rom;
    private readonly IMegaDriveGraphics? graphics;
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

    public static MegaDriveImage Compile(IFrontendProgram program, IMegaDriveGraphics? graphics = null) => Compile(program, 0x200, graphics);

    // Tests can put code beyond the first 64 KiB without a filler program.
    internal static MegaDriveImage Compile(IFrontendProgram program, int origin, IMegaDriveGraphics? graphics = null)
    {
        program.ProgramIndex.Require();
        return SharedBodyCompilation.WhereTheyFit(room => new MegaDriveRomCompiler(program, room, origin, graphics).Build());
    }

    private MegaDriveRomCompiler(IFrontendProgram program, SharedBodyRoom room, int origin, IMegaDriveGraphics? graphics)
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
        this.graphics = graphics;
        if (graphics != null) program.PrepareExtensions([graphics]);
        Video = new Vdp(rom, graphics?.Build(program, SharedBodyPlan));
        var spell = LanguageFrontend.FunctionSpelling(Functions.Values, Structs.Values, Declarations);
        calls = new(rom, spell);
        var recorder = new CompilerStorageRecorder(calls, Functions.IsAuthored, spell);
        // No recursion. Each nested JSR takes four bytes, even if every
        // detached body is on the stack. Leave room for the publication call and an exception frame.
        int start = Video.FirstFree;
        if (start > Cartridge.Fault + 1)
            recorder.Record(start - Cartridge.Fault - 1, Cartridge.Fault + 1, "VDP", "pending VDP publication", Index.Main!.Span);
        int available = Cartridge.Stack - start - 20 - 4 * SharedBodyPlan.Bodies.Count;
        if (available <= 0) throw CapacityExceededException.Stack("Mega Drive", 4 * SharedBodyPlan.Bodies.Count, Cartridge.Stack - start - 20, "");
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
        Video.Routines();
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
            SharedBodyCompilation.ReportSection(choices), tables.Values);
    }

    private void Emit(BlockSyntax block)
    {
        var code = new FunctionLowering(this, locals.Access, this, this).Lower(block);
        new M68kSelector(code, locals, this, calls, rom).EmitRegion();
    }

    internal static Exception Unsupported(SourceSpan span, string operation) =>
        Diagnostics.Error(span, DiagnosticCodes.TargetConstructUnsupported,
            $"Mega Drive does not yet support '{operation}'. Select another target.");

    internal bool TryHardware(Instruction.Primitive primitive, Action<int, int> load)
    {
        var call = primitive.Site;
        if (!Functions.TryGetValue(call.Name, out var function)) return false;
        if (SdkResourceDeclarationResolver.TryResolve(function, out var resource, program.ResourceDeclarations))
            return graphics?.Resource(resource, call, write => Video.WindowWrite(write, load)) == true;
        if (!function.IsExtern) return false;
        var descriptor = TargetIntrinsicResolver.Resolve(function, TargetIntrinsics);
        switch (descriptor.BuiltInOperation)
        {
            case TargetIntrinsicOperation.ReadPad: Video.ReadPad(); return true;
            case TargetIntrinsicOperation.WaitVBlank: Video.Wait(); return true;
        }

        switch (graphics?.Scroll(descriptor))
        {
            case VdpScroll.Init: Video.ResetScroll(); return true;
            case VdpScroll.Position: load(1, 0); Video.Position(); return true;
            case VdpScroll.Apply: Video.Apply(); return true;
        }

        if (graphics?.Width(function, descriptor, call) is int width)
        {
            rom.Word(0x7000 | (byte)width);
            return true;
        }
        if (graphics?.Resolve(function, descriptor, call) is not { } draw) return false;
        Video.Draw(draw, load, locals.VariableAddress);
        return true;
    }

    internal ByteOperation Resolve(Instruction.Primitive primitive)
    {
        var call = primitive.Site;
        if (!Functions.TryGetValue(call.Name, out var function) || !function.IsExtern ||
            primitive.Arguments is not [var input] ||
            program.ResolveByteOperation(function, call, input.Value.ConstantNumber) is not { } operation) throw UnsupportedCall(call);
        if (operation is ByteOperation.Lookup lookup) tables.TryAdd(lookup.Table.Label, lookup.Table);
        return operation;
    }

    private Exception UnsupportedCall(FunctionCall call) =>
        Functions.ContainsKey(call.Name) ? Unsupported(call.Span, TargetIntrinsics.SpellFunction(call.Name))
        : TargetIntrinsics.UnsupportedCall(call.Span, call.Name, calls.InnermostAuthored(Functions.IsAuthored, "Main"));

    IReadOnlyList<int>? ICallEffects.ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.RuntimeOperands(function, program.ResourceDeclarations);
    Instruction.CallSummary ICallEffects.PrimitiveEffects(TargetIntrinsicOperation? operation) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.SharedEffects(SharedBody body) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.TableEffects(string label) => Instruction.CallSummary.Reader(0);
    bool IFunctionTarget.TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit)
    {
        if (graphics == null) return false;
        graphics.EmitSink(call, emit);
        return true;
    }
    void IFunctionTarget.ValidateNarrowing(ExpressionSyntax expression, string destinationType) { }
    void ICallExpansion.EnterForBody(ForSyntax loop) => graphics?.EnterForBody(loop);
    void ICallExpansion.LeaveForBody() => graphics?.LeaveForBody();
    void ICallExpansion.EnterExpandedCall(FunctionCall call, FunctionSyntax function) => graphics?.EnterExpandedCall(call, function);
    void ICallExpansion.LeaveExpandedCall() => graphics?.LeaveExpandedCall();
}
