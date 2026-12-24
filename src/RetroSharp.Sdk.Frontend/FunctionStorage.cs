namespace RetroSharp.Sdk;

using RetroSharp.Sdk.CompilerModel;

// Both selectors allocate fixed values after the initial scalars and before
// walking the scopes. Bind every field of a declaration to the same owner.
internal sealed class FunctionStorage
{
    private readonly Dictionary<ScalarLocation, int> addresses = [];
    private readonly Dictionary<int, int> owners = [];
    private readonly ILocalDeclarationPort port;
    private readonly LocalDeclarations declarations;
    private readonly LocalScopes scopes;
    private readonly ScopedLocalStorage localStorage;
    private readonly LocationLifetimes lifetimes;

    public FunctionStorage(IReadOnlyList<Instruction> code, IReadOnlyList<FunctionBlock> blocks,
        ILocalDeclarationPort port, LocalDeclarations declarations, LocalScopes scopes, ScopedLocalStorage localStorage)
    {
        this.port = port;
        this.declarations = declarations;
        this.scopes = scopes;
        this.localStorage = localStorage;
        lifetimes = new LocationLifetimes(code, blocks);
        if (!scopes.IsInsideScope)
        {
            // The program's initial scalar variables precede compiler scratch.
            // Stop at the first other allocation. In particular a scoped array
            // can fill the local region and move later scalars to extended RAM.
            var depth = 0;
            foreach (var instruction in code)
            {
                if (instruction is Instruction.OpenScope or Instruction.Enter or Instruction.EnterBranch or Instruction.TextSink)
                {
                    ++depth;
                }
                else if (instruction is Instruction.Leave or Instruction.EndText)
                {
                    --depth;
                }
                else if (instruction is Instruction.Declare declaration)
                {
                    if (depth != 0 || declaration.Local.IsTransient ||
                        !declaration.Locations.TryGetValue(declaration.Local.Name, out var scalar))
                    {
                        break;
                    }
                    addresses.Add(scalar, declarations.ReserveScalar(declaration.Local));
                }
            }
        }
    }

    public int Address(ScalarLocation location) => location.Address ?? addresses[location];

    public int OffsetSlot(string name)
    {
        var address = port.DeclareVariable(scopes.DeclareScopedVariableName(name), "u8", StorageOrigin.CompilerTemporary,
            scopes.IsInsideScope ? StoragePlacement.Temporary : StoragePlacement.Scalar);
        port.StorageRecorder.Record(1, address, "element offset", "repeated indexed access", default);
        return address;
    }

    public void Enter(int index)
    {
        if (lifetimes.LiveAtEntry(index) is { } live)
        {
            foreach (var (binding, owner) in owners)
            {
                localStorage.SetOwnerLive(owner, live.Contains(binding));
            }
        }
    }

    public void Finish(int index)
    {
        foreach (var local in lifetimes.EndingAt(index))
        {
            if (!owners.TryGetValue(local, out var owner))
            {
                continue;
            }
            if (lifetimes.CanRelease(local, index))
            {
                owners.Remove(local);
                localStorage.ReleaseOwner(owner);
            }
            else
            {
                localStorage.SetOwnerLive(owner, false);
            }
        }
    }

    public void Declare(int index, Instruction.Declare declaration)
    {
        var local = declaration.Local;
        var scoped = scopes.IsInsideScope;
        if (scoped)
        {
            var owner = scopes.NewOwner();
            owners.Add(index, owner);
            localStorage.BeginOwner(owner);
        }
        try
        {
            if (declaration.Locations.TryGetValue(local.Name, out var scalar))
            {
                if (local.IsTransient)
                {
                    // The layout pass and emission must agree on each slot's
                    // identity, even when it has no user-visible name.
                    var name = scopes.DeclareScopedVariableName($"$capture{index}");
                    scopes.MapScopedVariableName(local.Name, name);
                    var slot = port.DeclareVariable(name, local.Type, StorageOrigin.CompilerTemporary,
                        scoped ? StoragePlacement.Temporary : StoragePlacement.Scalar);
                    port.StorageRecorder.Record(LocalStorageTypes.StorageSize(local.Type), slot,
                        "captured value", "needed across statements", local.Span);
                    addresses.Add(scalar, slot);
                }
                else if (!addresses.ContainsKey(scalar))
                {
                    addresses.Add(scalar, declarations.ReserveScalar(local));
                }
                return;
            }
            // A fixed aggregate has no initializer expression. The layout owner binds
            // its fields and clears each physical byte once, even for overlapping fields.
            declarations.ReserveAggregate(local);
            foreach (var (name, location) in declaration.Locations)
            {
                addresses.Add(location, port.VariableAddress(name));
            }
        }
        finally
        {
            if (scoped)
            {
                localStorage.EndOwner();
            }
        }
    }
}
