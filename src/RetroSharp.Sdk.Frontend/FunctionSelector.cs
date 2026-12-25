namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal interface IFunctionTarget : ICallExpansion
{
    bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit);
    void ValidateNarrowing(ExpressionSyntax expression, string destinationType);
}

// Walk lexical regions in emission order. Only machine operations and register
// bookkeeping depend on the CPU. Labels are resolved before emitting forward edges.
internal abstract class FunctionSelector
{
    protected readonly IReadOnlyList<Instruction> code;
    protected readonly IReadOnlyList<FunctionBlock> blocks;
    protected readonly FunctionStorage storage;
    protected int Index { get; private set; }
    private readonly LocalBindings locals;
    private readonly IFunctionTarget target;
    private readonly UserFunctionCallStack calls;
    private readonly Dictionary<BlockLabel, string> labels;
    private int position;
    private bool copied;

    protected FunctionSelector(IReadOnlyList<Instruction> code, LocalBindings locals, IFunctionTarget target,
        UserFunctionCallStack calls, Func<string, string> createLabel)
    {
        this.code = code;
        this.locals = locals;
        this.target = target;
        this.calls = calls;
        blocks = FunctionBlock.Partition(code);
        storage = new(code, blocks, locals);
        labels = code.Select(op => op switch
        {
            Instruction.Jump jump => jump.Target,
            Instruction.Branch branch => branch.Target,
            _ => null
        }).OfType<BlockLabel>().Distinct().ToDictionary(label => label, label => createLabel(label.Name));
    }

    protected virtual void Before(Instruction instruction) { }
    protected virtual void After(Instruction instruction) { }
    protected virtual IDisposable? Record(Instruction.Enter enter) => null;
    protected abstract CopyLoop.Costs? CopyCosts { get; }
    protected abstract void Emit(CopyLoop copy, string fallback);
    protected abstract void Start(BlockLabel block, string? label);
    protected abstract void Jump(string label);
    protected abstract void Branch(Instruction.Branch branch, string target);
    protected abstract void Emit(Instruction.Primitive primitive);
    protected abstract void Emit(Instruction.TableRead lookup);
    protected abstract void Emit(Instruction.Supply edge);
    protected abstract void Emit(Instruction.LoadElement load);
    protected abstract void Emit(Instruction.StoreElement store);
    protected abstract void Emit(Instruction.Read read);
    protected abstract void Emit(Instruction.Write write);
    protected abstract void Emit(Instruction.Invoke call);
    protected abstract void Emit(Instruction.Convert cast);
    protected abstract void Emit(Instruction.Arithmetic arithmetic);
    protected abstract void Emit(Instruction.Predicate predicate);
    protected abstract void Emit(Instruction.Binary binary);

    public void EmitRegion()
    {
        while (position < code.Count)
        {
            var index = Index = position++;
            storage.Enter(index);
            var instruction = code[index];
            Before(instruction);
            switch (instruction)
            {
                case Instruction.TextSink sink:
                    if (!target.TryEmitTextSinkCall(sink.Site, EmitRegion)) EmitRegion();
                    break;
                case Instruction.Alias alias:
                    locals.Scopes.MapScopedVariableName(alias.Name, locals.Scopes.ScopedVariableName(alias.Source));
                    break;
                case Instruction.Declare declare:
                    storage.Declare(index, declare);
                    break;
                case Instruction.OpenScope scope:
                    Block(scope.Loop);
                    break;
                case Instruction.Enter enter:
                    Expand(enter);
                    break;
                case Instruction.Leave:
                case Instruction.EndText:
                    return;
                case Instruction.EnterBranch:
                    ++locals.DynamicDepth;
                    try { EmitRegion(); }
                    finally { --locals.DynamicDepth; }
                    break;
                case Instruction.ValidateNarrowing check:
                    target.ValidateNarrowing(check.Expression, check.DestinationType);
                    break;
                case Instruction.Start start:
                    copied = false;
                    if (start.Label.OpensLoop && index > 0 && code[index - 1] is Instruction.Branch guard &&
                        labels.TryGetValue(start.Label, out var loop) && CopyCosts is { } costs &&
                        CopyLoop.Select(code, blocks.Single(b => b.Start == index), storage, costs) is { } copy)
                    {
                        Emit(copy, loop);
                        // If every endpoint is safe there is no fallback block.
                        // Walk its scopes and validations without emitting the body.
                        if (copy.Guarded) Jump(labels[guard.Target]);
                        else copied = true;
                    }
                    Start(start.Label, labels.GetValueOrDefault(start.Label));
                    break;
                case Instruction.Write write:
                    if (write.Target is { } destination) RequireMutable(destination);
                    if (!copied) Emit(write);
                    break;
                case Instruction.StoreElement store:
                    RequireMutable(store.Target);
                    if (!copied) Emit(store);
                    break;
                case Instruction when copied: break;
                case Instruction.Jump jump: Jump(labels[jump.Target]); break;
                case Instruction.Branch branch: Branch(branch, labels[branch.Target]); break;
                case Instruction.Join: break;
                case Instruction.Primitive primitive: Emit(primitive); break;
                case Instruction.TableRead lookup: Emit(lookup); break;
                case Instruction.Supply edge: Emit(edge); break;
                case Instruction.LoadElement load: Emit(load); break;
                case Instruction.Read read: Emit(read); break;
                case Instruction.Invoke call:
                    locals.Storage.CallDetachedBody(call.Body.Name);
                    Emit(call);
                    break;
                case Instruction.Convert cast: Emit(cast); break;
                case Instruction.Arithmetic arithmetic: Emit(arithmetic); break;
                case Instruction.Predicate predicate: Emit(predicate); break;
                case Instruction.Binary binary: Emit(binary); break;
                default: throw new InternalCompilerError($"Missing instruction selection for {instruction}.");
            }
            After(instruction);
            storage.Finish(index);
        }
    }

    private void RequireMutable(LValue destination)
    {
        if (LocalStorageAccess.AssignedRoot(destination) is { } name)
        {
            locals.Scopes.RequireMutable(name, destination.Span);
        }
    }

    private void Block(ForSyntax? loop)
    {
        locals.Scopes.PushBlockScope();
        try
        {
            if (loop is not null) target.EnterForBody(loop);
            EmitRegion();
        }
        finally
        {
            if (loop is not null) target.LeaveForBody();
            locals.Scopes.PopScope();
        }
    }

    private void Expand(Instruction.Enter enter)
    {
        using var recording = Record(enter);
        calls.Add(enter.Function.Name);
        try
        {
            if (!enter.Statement)
            {
                EmitRegion();
                return;
            }

            locals.Scopes.PushInlineScope();
            try
            {
                target.EnterExpandedCall(enter.Site, enter.Function);
                try { EmitRegion(); }
                finally { target.LeaveExpandedCall(); }
            }
            finally { locals.Scopes.PopScope(); }
        }
        finally { calls.Remove(enter.Function.Name); }
    }
}
