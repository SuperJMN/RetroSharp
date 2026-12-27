namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Where calls are emitted as the compiler enters loops and expands helpers at their call sites.</summary>
internal interface ICallExpansion
{
    void EnterForBody(ForSyntax loop);

    void LeaveForBody();

    void EnterExpandedCall(FunctionCall call, FunctionSyntax function);

    void LeaveExpandedCall();
}

/// <summary>
/// Library-neutral call-lowering base class shared by all target machine-lowering extensions.
/// </summary>
public abstract class MachineCallLoweringExtension<TContext> : IMachineExtension, ICallExpansion
{
    private static readonly IReadOnlyDictionary<string, int> EmptyInlineIntrinsicBytes =
        new Dictionary<string, int>(StringComparer.Ordinal);

    public abstract string Id { get; }

    public virtual IReadOnlyDictionary<string, int> InlineIntrinsicBytes => EmptyInlineIntrinsicBytes;

    public virtual void EnterForBody(ForSyntax loop) { }

    public virtual void LeaveForBody() { }

    public virtual void EnterExpandedCall(FunctionCall call, FunctionSyntax function) { }

    public virtual void LeaveExpandedCall() { }

    public virtual bool TryEmitCall(FunctionCall call, TContext context) => false;

    public virtual bool TryEmitValueCall(FunctionCall call, TContext context) => false;

    public virtual bool TryEmitWordValueCall(FunctionCall call, TContext context) => false;

    /// <summary>Checks a source expression during function lowering, before emission scopes or local storage exist.</summary>
    public virtual void ValidateNarrowing(ExpressionSyntax expression, string destinationType, TContext context) { }

    /// <summary>Lowers a call of a resource declaration the extension owns at run time, returning true when handled.</summary>
    public virtual bool TryEmitResourceDeclarationCall(FunctionCall call, TContext context) => false;

    /// <summary>Wraps a <c>[text_sink]</c> call. Invoke emit once for its ordered children, or return false without emitting.</summary>
    public virtual bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit, TContext context) => false;

    /// <summary>
    /// Emits the extension's work at a gameplay frame boundary before it waits for the vertical blank, such as its moves
    /// of cells into the target's cell-write queue or the end of its sprites' period.
    /// </summary>
    public virtual void EmitFrameWaitPreparation(TContext context) { }

    /// <summary>Emits what the extension does right before a checked cell write joins the target's cell-write queue.</summary>
    public virtual void EmitBeforeCellQueueWrite(TContext context) { }
}

/// <summary>Keep the libraries in step with the loops and calls a target expands.</summary>
internal static class MachineCallLoweringDispatch
{
    public static void EnterForBody(IReadOnlyList<ICallExpansion> extensions, ForSyntax loop)
    {
        foreach (var extension in extensions)
        {
            extension.EnterForBody(loop);
        }
    }

    public static void LeaveForBody(IReadOnlyList<ICallExpansion> extensions)
    {
        foreach (var extension in extensions)
        {
            extension.LeaveForBody();
        }
    }

    public static void EnterExpandedCall(
        IReadOnlyList<ICallExpansion> extensions,
        FunctionCall call,
        FunctionSyntax function)
    {
        foreach (var extension in extensions)
        {
            extension.EnterExpandedCall(call, function);
        }
    }

    public static void LeaveExpandedCall(IReadOnlyList<ICallExpansion> extensions)
    {
        foreach (var extension in extensions)
        {
            extension.LeaveExpandedCall();
        }
    }
}
