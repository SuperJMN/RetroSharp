namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

internal interface ILocalProgram : IFunctionProgram
{
    IReadOnlyDictionary<string, StructSyntax> Structs { get; }
    IReadOnlyDictionary<string, EnumSyntax> Enums { get; }
    IReadOnlyList<DeclarationSymbol> Declarations { get; }
    IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes { get; }
}

// Each independently allocated region has its own names, types and lifetime plan.
internal sealed class LocalBindings
{
    public ILocalProgram Program { get; }
    public string TargetName { get; }
    public ScopedLocalStorage Storage { get; }
    public CompilerStorageRecorder StorageRecorder { get; }
    public Action<int, string> EmitZeroToStorage { get; }
    public Action<IReadOnlyList<int>> EmitZeroBytes { get; }
    public IReadOnlyDictionary<string, StructSyntax> Structs => Program.Structs;
    public IReadOnlyDictionary<string, EnumSyntax> Enums => Program.Enums;
    public Dictionary<string, int> Variables { get; } = [];
    public Dictionary<string, string> Types { get; } = [];
    public Dictionary<string, StorageOrigin> Origins { get; } = [];
    public LocalScopes Scopes { get; }
    public LocalDeclarations Declarations { get; }
    public LocalStorageAccess Access { get; }
    public int DynamicDepth { get; set; }
    public bool IsSetupPosition => DynamicDepth == 0;
    private readonly bool planned;

    public LocalBindings(ILocalProgram program, string target, ScopedLocalStorage storage, CompilerStorageRecorder recorder,
        Action<int, string> zero, Action<IReadOnlyList<int>> zeroBytes, bool planned = false)
    {
        Program = program;
        TargetName = target;
        Storage = storage;
        StorageRecorder = recorder;
        EmitZeroToStorage = zero;
        EmitZeroBytes = zeroBytes;
        this.planned = planned;
        Scopes = new(storage, Types, program.Declarations, program.StorageGroupTypes);
        Declarations = new(this);
        Access = new(this);
    }

    // A call at any depth writes these parameters and reads the result.
    // Bind their fixed slots before the first local, even in a precomputed plan.
    public void DeclareSharedSlots()
    {
        var placement = Program.SharedBodyPlan.PreferExtendedParameters ? StoragePlacement.Extended : StoragePlacement.Scalar;
        foreach (var body in Program.SharedBodyPlan.Bodies)
        {
            foreach (var (slot, type) in body.Variables)
            {
                DeclareVariable(slot, type, StorageOrigin.Variable, placement, pinned: true);
            }
        }
    }

    // All callers have been emitted. Avoid every byte live at any call (#1433).
    public void EmitSharedBody(SharedBody body, UserFunctionCallStack calls, Action emit)
    {
        Storage.BeginDetachedBody(body.Name);
        calls.Add(body.Function.Name);
        Scopes.PushInlineScope();
        try { emit(); }
        finally
        {
            Scopes.PopScope();
            calls.Remove(body.Function.Name);
            Storage.EndDetachedBody();
        }
    }

    public void EmitRoutine(RuntimeRamRange range, Action<LocalBindings> emit)
    {
        var frame = new LocalBindings(Program, TargetName, new(range.Start, range.Length), StorageRecorder, EmitZeroToStorage, EmitZeroBytes);
        frame.Scopes.PushInlineScope();
        try { emit(frame); }
        finally { frame.Scopes.PopScope(); }
        if (frame.Storage.HasOverflowed)
        {
            throw new InternalCompilerError($"{range.Name} requires {frame.Storage.UsedBytes} bytes of scratch.");
        }
    }

    public int VariableAddress(string name) => Variables.TryGetValue(Scopes.ScopedVariableName(name), out var address)
        ? address : throw LocalScopes.NoStorage(name);

    public int ReserveStorage(int size, UserStorageRequest request, StoragePlacement placement) =>
        planned ? 0 : Storage.Allocate(size, placement, request, pinned: false);

    public int BindExplicitVariable(string name, string type, int expectedAddress, StorageOrigin origin) =>
        DeclareVariable(name, type, origin, StoragePlacement.Temporary, expected: expectedAddress);

    public int DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement,
        bool pinned = false, int? expected = null)
    {
        if (!Scopes.MarkDeclared(name))
        {
            throw new InternalCompilerError($"Variable '{name}' is already declared.");
        }
        if (pinned) Storage.DeclarePinned(name);
        else Storage.Declare(name);

        var size = StorageSize(type);
        if (Variables.TryGetValue(name, out var address))
        {
            if (!planned || !Types.TryGetValue(name, out var declared) || declared != type)
            {
                throw new InternalCompilerError($"Variable '{name}' is already declared.");
            }
            Storage.RequirePlannedAddressFree(name, address, size, pinned);
        }
        else
        {
            address = expected ?? Storage.Allocate(size, placement, UserStorageRequest.Variable(name, size, origin), pinned);
            Variables.Add(name, address);
            Types.Add(name, type);
        }
        Origins.Add(name, origin);
        return address;
    }
}
