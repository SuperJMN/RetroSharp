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
        0, false, false, 0, 0, 0, 0, 0, 0, 0, 0)
    {
        SupportsGraphics = false,
        Color = new(0, 0, default, 0, true, 0, 0, 0, false),
    };

    private readonly IFrontendProgram program;
    private readonly Cartridge rom;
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

    public static MegaDriveImage Compile(IFrontendProgram program) => Compile(program, 0x200);

    // Tests can put code beyond the first 64 KiB without a filler program.
    internal static MegaDriveImage Compile(IFrontendProgram program, int origin)
    {
        program.ProgramIndex.Require();
        return SharedBodyCompilation.WhereTheyFit(room => new MegaDriveRomCompiler(program, room, origin).Build());
    }

    private MegaDriveRomCompiler(IFrontendProgram program, SharedBodyRoom room, int origin)
    {
        this.program = program;
        rom = new(origin);
        (SharedBodyPlan, choices) = program.PlanSharedBodies(Index, 36, room, GeneratedRomTables.Keys);
        var spell = LanguageFrontend.FunctionSpelling(Functions.Values, Structs.Values, Declarations);
        calls = new(rom, spell);
        var recorder = new CompilerStorageRecorder(calls, Functions.IsAuthored, spell);
        // No recursion. Each nested JSR takes four bytes, even if every
        // detached body is on the stack. Leave room for an exception frame.
        int start = Cartridge.Fault + 1;
        int available = Cartridge.Stack - start - 16 - 4 * SharedBodyPlan.Bodies.Count;
        if (available <= 0) throw CapacityExceededException.Stack("Mega Drive", 4 * SharedBodyPlan.Bodies.Count, Cartridge.Stack - start - 16, "");
        locals = new(this, "Mega Drive", new(start, available), recorder,
            (address, _) => Clear(address), bytes => { foreach (int address in bytes) Clear(address); });
        void Clear(int address) => rom.Instruction(0x4238, address); // CLR.B abs.W
    }

    private MegaDriveImage Build()
    {
        var main = Index.Main!;
        locals.DeclareSharedSlots();
        rom.Boot();
        rom.Begin(BuildReportOwners.Main);
        rom.Label("Main()");
        Emit(main.Block);
        rom.Word(0x60FE); // stop here when Main returns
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
        if (locals.Storage.HasOverflowed)
        {
            throw CapacityExceededException.UserRamExhausted("Mega Drive", "work RAM", locals.Storage,
                locals.Variables.Select(pair => new UserStorageVariable(pair.Key, pair.Value, 1)), locals.Origins);
        }
        if (program.Sidecars.Count != 0)
            throw Unsupported(main.Span, program.Sidecars[0].Owner + " sidecar");
        var variable = LanguageFrontend.VariableSpelling(Functions.Values, Structs.Values, Declarations);
        return rom.Link(locals.Variables.Select(pair => new BuildReportSymbol(variable(pair.Key), null, 0xFF0000 | pair.Value)),
            [.. locals.StorageRecorder.Slots.Select(slot => slot with { Address = 0xFF0000 | slot.Address })],
            SharedBodyCompilation.ReportSection(choices), GeneratedRomTables.Values);
    }

    private void Emit(BlockSyntax block)
    {
        var code = new FunctionLowering(this, locals.Access, this, RequireScalar).Lower(block);
        new M68kSelector(code, locals, this, calls, rom, block.Span).EmitRegion();
    }

    private static void RequireScalar(SourceSpan span, string type)
    {
        if (LocalStorageTypes.IsWordBackedType(type)) throw Unsupported(span, type);
    }

    internal static Exception Unsupported(SourceSpan span, string operation) =>
        Diagnostics.Error(span, DiagnosticCodes.TargetConstructUnsupported,
            $"Mega Drive does not yet support '{operation}'. Use byte operations or select another target.");

    internal Exception UnsupportedCall(FunctionCall call) =>
        Functions.ContainsKey(call.Name) ? Unsupported(call.Span, TargetIntrinsics.SpellFunction(call.Name))
        : TargetIntrinsics.UnsupportedCall(call.Span, call.Name, calls.InnermostAuthored(Functions.IsAuthored, "Main"));

    IReadOnlyList<int>? ICallEffects.ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.RuntimeOperands(function, program.ResourceDeclarations);
    Instruction.CallSummary ICallEffects.PrimitiveEffects(TargetIntrinsicOperation? operation) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.SharedEffects(SharedBody body) => Instruction.CallSummary.Unknown;
    Instruction.CallSummary ICallEffects.TableEffects(string label) => Instruction.CallSummary.Reader(0);
    bool IFunctionTarget.TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit) => false;
    void IFunctionTarget.ValidateNarrowing(ExpressionSyntax expression, string destinationType) { }
    void ICallExpansion.EnterForBody(ForSyntax loop) { }
    void ICallExpansion.LeaveForBody() { }
    void ICallExpansion.EnterExpandedCall(FunctionCall call, FunctionSyntax function) { }
    void ICallExpansion.LeaveExpandedCall() { }
}
