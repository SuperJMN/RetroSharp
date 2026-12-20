namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// The one rule of the transient captures of every backend: a <c>transient</c> declaration holds a
/// byte value on the CPU stack, last in, first out, until the release (<see cref="TransientReleaseSyntax"/>) a lowering writes after
/// its last read. A return, break or continue pops the captures it jumps out of, and a return target
/// forgets them when it closes. The backend lends, through its <see cref="ILocalDeclarationPort"/>,
/// the code that pushes a value and pops one, and the code that evaluates a value to A and keeps A across pops.
/// </summary>
internal sealed class TransientCaptures(ILocalDeclarationPort port)
{
    private readonly List<string> names = [];

    /// <summary>How many captures the stack holds now.</summary>
    public int Count => names.Count;

    public bool Contains(string name) => names.Contains(name);

    public void Capture(DeclarationSyntax declaration)
    {
        if (!LocalStorageTypes.IsByteBackedLocalType(declaration.Type, port.Enums) || declaration.Initialization.HasNoValue)
        {
            throw new InternalCompilerError($"Transient capture '{declaration.Name}' must have a byte-backed initializer.");
        }

        port.EmitTransientPush(declaration.Initialization.Value);
        names.Add(declaration.Name);
    }

    public void Release(string name)
    {
        if (names.Count == 0 || names[^1] != name)
        {
            throw new InternalCompilerError(
                $"Transient capture '{name}' is not the active stack capture; active captures: [{string.Join(", ", names)}].");
        }

        names.RemoveAt(names.Count - 1);
        port.EmitTransientPop();
    }

    /// <summary>
    /// Evaluates a capture expression to A: it pushes the captures, evaluates the expression and
    /// releases the captures in reverse, keeping the value across their pops.
    /// </summary>
    public void EmitExpressionToA(TransientCaptureExpressionSyntax capture)
    {
        foreach (var declaration in capture.Captures)
        {
            Capture(declaration);
        }

        port.EmitExpressionToA(capture.Expression);
        port.EmitSaveA();
        for (var index = capture.Captures.Count - 1; index >= 0; index--)
        {
            Release(capture.Captures[index].Name);
        }

        port.EmitRestoreA();
    }

    /// <summary>
    /// Pops the captures above <paramref name="depth"/> before a jump out of them, and keeps them
    /// active for the code that falls through.
    /// </summary>
    public void EmitCleanup(int depth)
    {
        for (var index = names.Count; index > depth; index--)
        {
            port.EmitTransientPop();
        }
    }

    /// <summary>Forgets the captures above the depth a closing return target started at.</summary>
    public void RestoreDepth(int depth)
    {
        if (names.Count < depth)
        {
            throw new InternalCompilerError($"{port.TargetName} transient capture state escaped below its return target depth.");
        }
        if (names.Count > depth)
        {
            names.RemoveRange(depth, names.Count - depth);
        }
    }

    /// <summary>How many captures the stack holds above the latest one named <paramref name="name"/>.</summary>
    public int CapturesAbove(string name)
    {
        var index = names.LastIndexOf(name);
        if (index < 0)
        {
            throw new InternalCompilerError($"Transient capture '{name}' is not active.");
        }

        return names.Count - 1 - index;
    }
}
