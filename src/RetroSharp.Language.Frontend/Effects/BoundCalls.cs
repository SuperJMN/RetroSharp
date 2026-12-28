namespace RetroSharp.Language.Frontend;

/// <summary>
/// The functions each call of a program runs before the static interface lowering names one function in each call, as
/// the bind chose them (<see cref="NameBinding.FunctionOf(Syntax)"/>): each function of the program among the declarations
/// the call names, the <c>[target]</c> variants of every target included. A call the bind names no function of the
/// program for, such as a member of an interface its receiver's type parameter conforms to, runs none. A qualified call's
/// receiver takes its function's receiver parameter, written or a struct method's implicit one.
/// </summary>
internal sealed class BoundCalls
{
    private readonly NameBinding binding;
    private readonly ProgramSyntax program;
    private readonly Dictionary<Syntax, List<FunctionSyntax>> functions = new(ReferenceEqualityComparer.Instance);
    private FunctionEffects? effects;

    public BoundCalls(ProgramSyntax program, NameBinding binding)
    {
        this.program = program;
        this.binding = binding;
        foreach (var function in program.Functions)
        {
            if (binding.BoundNodeOf(function) is not { } bound)
            {
                continue;
            }

            if (!functions.TryGetValue(bound, out var list))
            {
                functions[bound] = list = [];
            }

            list.Add(function);
        }
    }

    /// <summary>
    /// What the program's code reads and writes, each call running the functions it runs here, so a local a call writes
    /// through its receiver is written however the call is spelled (#4662), and one a call only reads through it is not.
    /// A pass over the lowered program asks <see cref="ProgramFunctions.Effects"/>.
    /// </summary>
    public FunctionEffects Effects => effects ??= ProgramEffects.Of(
        new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal),
        program.Enums.Select(enumeration => enumeration.Name),
        binding,
        Targets);

    // The functions of the program the call runs; empty for a call the bind names none of them for.
    private IReadOnlyList<FunctionSyntax> FunctionsOf(Syntax call) =>
        binding.BoundNodeOf(call) is { } bound
            ? binding.FunctionOf(bound).SelectMany(declaration => functions.GetValueOrDefault(declaration) ?? []).Distinct().ToList()
            : [];

    /// <summary>
    /// The slot among <paramref name="callee"/>'s parameters the call's first argument binds: 1 after the receiver a
    /// qualified call passes to a function that takes one, written or a struct method's implicit one, else 0.
    /// </summary>
    public static int FirstArgumentSlot(Syntax call, FunctionSyntax callee) =>
        call is QualifiedCallSyntax && callee.Parameters.FirstOrDefault() is { IsReceiver: true } or { IsImplicitReceiver: true } ? 1 : 0;

    private IReadOnlyList<CallTarget> Targets(Syntax call, Func<string, NameType?> names)
    {
        var (receiver, arguments) = call switch
        {
            QualifiedCallSyntax qualified => (qualified.Receiver, qualified.Parameters.ToList()),
            FunctionCall named => (null, named.Parameters.ToList()),
            _ => ((ExpressionSyntax?)null, new List<ExpressionSyntax>()),
        };

        return FunctionsOf(call).Select(callee => Target(call, callee, receiver, arguments)).ToList();
    }

    // The argument each parameter of the callee takes, by the language's one rule, after the receiver a qualified call
    // passes to a function that takes one.
    private static CallTarget Target(Syntax call, FunctionSyntax callee, ExpressionSyntax? receiver, IReadOnlyList<ExpressionSyntax> arguments)
    {
        var first = FirstArgumentSlot(call, callee);
        var bound = ArgumentBinding.Slots(callee.Parameters.Skip(first).Select(parameter => parameter.Name).ToArray(), arguments)
            .Select(argument => (argument.Slot + first, argument.Value));
        return new CallTarget(callee, first == 1 ? [(0, receiver!), .. bound] : bound.ToList());
    }
}
