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
    IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes) : ILocalProgram;

/// <summary>
/// Identifies an SDK array element whose byte offset stays in DE across one emission.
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
internal sealed partial class Z80FamilyLanguageCompiler : ICallEffects
{
    private readonly Z80FamilyBuilder builder;
    private readonly Z80FamilyLanguageProgram program;
    private readonly Z80FamilyStorageLayout storageLayout;
    private readonly IZ80FamilyTargetLowering targetLowering;
    private readonly string targetName;
    private readonly LocalBindings locals;
    private readonly UserFunctionCallStack userFunctionCallStack;
    private readonly RuntimeArithmeticRecorder arithmeticRecorder;
    private readonly CompilerStorageRecorder storageRecorder;
    private Z80FamilyIndexedAddressReuse? runtimeIndexedAddressReuse;
    private readonly ScopedLocalStorage localStorage;

    /// <summary>The language's constants and operand types over this target's storage and casts.</summary>
    internal OperandTypes Operands => locals.Access.Operands;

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
        locals = new(program, targetName, localStorage, storageRecorder, EmitZeroToStorage, EmitZeroBytes, storagePlan is not null);
        if (storagePlan is not null)
        {
            foreach (var variable in storagePlan)
            {
                locals.Variables.Add(variable.Name, variable.Address);
                locals.Types.Add(variable.Name, variable.Type);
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
