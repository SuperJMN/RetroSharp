using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Z80Family;

/// <summary>
/// The parts of a program the Z80-family language core compiles: functions, types, intrinsics,
/// subroutines and compiler-generated tables.
/// </summary>
internal sealed record Z80FamilyLanguageProgram(
    ProgramFunctions Functions,
    IReadOnlyDictionary<string, EnumSyntax> Enums,
    IReadOnlyDictionary<string, StructSyntax> Structs,
    IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables,
    TargetIntrinsicCatalog TargetIntrinsics,
    SharedBodyPlan SharedBodyPlan,
    IReadOnlyList<DeclarationSymbol> Declarations,
    IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes);

/// <summary>
/// An indexed address the SDK lowerers reuse across one emission, by base and index name. The
/// language core's own reuse between accesses, on the Z80, is <see cref="Z80FamilyElementAddresses"/>.
/// </summary>
internal readonly record struct Z80FamilyIndexedAddressReuse(string BaseName, string IndexName);

/// <summary>A user variable the core placed in the storage layout.</summary>
internal sealed record Z80FamilyUserVariable(string Name, string Type, ushort Address, int Size);

/// <summary>
/// The Z80-family language core (ADR 0004): expressions, control flow, calls and storage. It emits
/// through a <see cref="Z80FamilyBuilder"/>, keeps locals and scratch in a
/// <see cref="Z80FamilyStorageLayout"/>, and reaches target hardware only through
/// <see cref="IZ80FamilyTargetLowering"/>.
/// </summary>
internal sealed partial class Z80FamilyLanguageCompiler : IStatementPort<Z80FamilyLanguageCompiler.WordComparand, Z80FamilyLoopAssumption?>
{
    private readonly Z80FamilyBuilder builder;
    private readonly ConditionJumps<WordComparand> conditionJumps;
    private readonly Expressions<WordComparand> expressions;
    private readonly Statements<WordComparand, Z80FamilyLoopAssumption?> statementEmitter;
    private readonly Z80FamilyLanguageProgram program;
    private readonly Z80FamilyStorageLayout storageLayout;
    private readonly IZ80FamilyTargetLowering targetLowering;
    private readonly string targetName;
    private readonly Dictionary<string, int> variables = [];
    private readonly Dictionary<string, string> variableTypes = [];
    private readonly Dictionary<string, StorageOrigin> variableOrigins = [];
    private readonly LocalScopes scopes;
    private readonly LocalDeclarations declarations;
    private readonly LocalStorageAccess storageAccess;
    private readonly UserFunctionCallStack userFunctionCallStack;
    private readonly RuntimeArithmeticRecorder arithmeticRecorder;
    private readonly CompilerStorageRecorder storageRecorder;
    private readonly TransientCaptures transientCaptures;
    private readonly bool usesPreallocatedStorage;
    private Z80FamilyIndexedAddressReuse? runtimeIndexedAddressReuse;
    private int transientStackByteBias;
    // Depth of active indexed stores whose target address sits in HL (even when ElementAddresses.Hl is null).
    private int liveHlStoreDepth;
    // Depth of active byte expressions keeping a saved value in C across sub-expression evaluation.
    private int savedCDepth;
    private readonly ScopedLocalStorage localStorage;

    // HL is free for 16-bit word operations only when no indexed store holds its target in HL and no tracked element address would be evicted.
    private bool CanUseHlForWordOp => liveHlStoreDepth == 0 && builder.ElementAddresses.Hl is null;

    // BC is free for 16-bit word operations only when no enclosing byte expression saved a value in C.
    private bool CanUseBcForWordOp => savedCDepth == 0;

    /// <summary>The language's constants and operand types over this target's storage and casts.</summary>
    internal OperandTypes Operands { get; }

    public Z80FamilyLanguageCompiler(
        Z80FamilyBuilder builder,
        Z80FamilyLanguageProgram program,
        Z80FamilyStorageLayout storageLayout,
        IZ80FamilyTargetLowering targetLowering,
        string targetName,
        IReadOnlyList<Z80FamilyUserVariable>? storagePlan = null)
    {
        this.builder = builder;
        this.program = program;
        this.storageLayout = storageLayout;
        this.targetName = targetName;
        this.targetLowering = targetLowering;
        var spell = LanguageFrontend.FunctionSpelling(program.Functions.Values, program.Structs.Values, program.Declarations);
        userFunctionCallStack = new UserFunctionCallStack(builder, spell);
        arithmeticRecorder = new RuntimeArithmeticRecorder(userFunctionCallStack, IsAuthored, spell);
        storageRecorder = new CompilerStorageRecorder(userFunctionCallStack, IsAuthored, spell);
        localStorage = new ScopedLocalStorage(storageLayout.UserLocals, storageLayout.UserStorage, storageLayout.UserFastLocals);
        scopes = new LocalScopes(localStorage, variableTypes, program.Declarations, program.StorageGroupTypes);
        declarations = new LocalDeclarations(this, scopes);
        Operands = new OperandTypes(OperandLeafType, declarations.RequireByteBackedCast, program.Enums.Values);
        storageAccess = new LocalStorageAccess(this, scopes, declarations, Operands);
        transientCaptures = new TransientCaptures(this);
        conditionJumps = new ConditionJumps<WordComparand>(this, storageAccess);
        expressions = new Expressions<WordComparand>(this, storageAccess, declarations, transientCaptures, conditionJumps);
        statementEmitter = new Statements<WordComparand, Z80FamilyLoopAssumption?>(this, scopes, declarations, transientCaptures, conditionJumps);
        if (storagePlan is not null)
        {
            usesPreallocatedStorage = true;
            foreach (var variable in storagePlan)
            {
                variables.Add(variable.Name, variable.Address);
                variableTypes.Add(variable.Name, variable.Type);
                localStorage.ReserveThrough(variable.Address, variable.Size);
            }
        }

        DeclareSubroutineParameterSlots();
    }

    private bool IsAuthored(string name) => !program.Functions.TryGetValue(name, out var function) || !function.IsCompilerGenerated;

    // A call no target lowering or function of the program takes.
    private Exception UnsupportedCall(FunctionCall call) =>
        program.TargetIntrinsics.UnsupportedCall(call.Span, call.Name, userFunctionCallStack.InnermostAuthored(IsAuthored, "Main"));
}
