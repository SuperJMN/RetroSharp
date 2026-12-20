namespace RetroSharp.Sdk.CompilerModel;

using System.Text.Json.Serialization;
using RetroSharp.Core;

/// <summary>
/// One local the compiler declared and gave fixed storage: the function where the construct it holds is
/// written, its size and address, the construct as the author wrote it and why it needs storage of its own.
/// Slots whose lifetimes do not overlap may share an address, so their sizes add up to more than the RAM they
/// take. A build that has the program's source places the construct there, as <c>path:line:column</c> counted
/// from 1, from the span of the node the storage is reserved for, which the report does not carry.
/// </summary>
public sealed record CompilerStorageSlot(string Function, int Bytes, string Construct, string Reason, int Address)
{
    public string? Position { get; init; }

    [JsonIgnore]
    public SourceSpan Span { get; init; }
}

/// <summary>
/// Records the locals a compiler allocates for constructs that have no cheaper lowering, such as an argument a
/// call reads in place. A slot belongs to the innermost authored function on the
/// <see cref="UserFunctionCallStack"/>, as a runtime arithmetic loop does (<see cref="RuntimeArithmeticRecorder"/>),
/// except the helper whose expansion declares a local for its caller's argument: that local belongs to the caller.
/// A helper expanded at two call sites allocates, and records, two slots. Functions are named as
/// <paramref name="spell"/> spells them, as their author does.
/// </summary>
public sealed class CompilerStorageRecorder(
    UserFunctionCallStack functions,
    Func<string, bool> isAuthored,
    Func<string, string>? spell = null,
    string entryPoint = "Main")
{
    private readonly List<CompilerStorageSlot> slots = [];

    public IReadOnlyList<CompilerStorageSlot> Slots => slots;

    public void Record(
        int bytes,
        int address,
        string construct,
        string reason,
        SourceSpan span,
        string? expandedHelper = null)
    {
        var function = functions.InnermostAuthored(isAuthored, entryPoint, expandedHelper);
        slots.Add(new CompilerStorageSlot(Spell(function), bytes, construct, reason, address) { Span = span });
    }

    /// <summary>A function as its author spells it.</summary>
    public string Spell(string function) => spell?.Invoke(function) ?? function;
}
