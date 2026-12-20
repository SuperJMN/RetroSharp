namespace RetroSharp.Language.Frontend;

/// <summary>
/// The texts of the errors of a call that no candidate takes, or that several take alike: the bind gives them to a call
/// it judges, and generic specialization and the static interfaces' lowering to one that depends on a type parameter,
/// which they judge per instantiation. One text each; the call, its candidates and the types are spelled by the caller as
/// their author wrote them.
/// </summary>
internal static class CallMessages
{
    public static string AmbiguousTemplates(string call, int count) =>
        $"Generic helper call '{call}' is ambiguous between {count} applicable declarations.";

    public static string AmbiguousHelperAndReceiver(string call, string helper, string receiver) =>
        $"Call '{call}' is ambiguous between {helper} and {receiver}. Use receiver syntax to select the receiver method.";

    /// <summary>A call through a value, or through a static qualifier, that names no method of the receiver's type: <c>w.Twice</c>.</summary>
    public static string UnknownMember(string receiver, string member) => $"Unknown static or receiver method '{receiver}.{member}'.";

    /// <summary>
    /// A call through a value that several receiver methods of its member name answer, as C#'s CS0121, each written in the
    /// namespace given (empty for the global one). Candidates each of its own namespace are each named qualified by it,
    /// <c>global::</c> for the global namespace, and a direct call so qualified names one; two of one namespace, whose
    /// receiver types both take the value, can only be told apart by renaming one or narrowing a receiver type.
    /// </summary>
    public static string AmbiguousCall(string member, IReadOnlyList<string> namespaces)
    {
        var call = $"A call of '{member}' through a value is ambiguous between";
        if (namespaces.Distinct(StringComparer.Ordinal).Count() < namespaces.Count)
        {
            return $"{call} {namespaces.Count} receiver methods '{member}' whose receiver types each take its value; rename one, or write their receiver types so that only one takes it.";
        }

        var spelled = namespaces.Select(name => name.Length > 0 ? $"{name}.{member}" : $"global::{member}").ToList();
        return $"{call} receiver methods '{string.Join("', '", spelled.SkipLast(1))}' and '{spelled[^1]}'; call the one you mean directly, as {spelled[0]}(...).";
    }

    public static string NoneMatches(string call, int count) => $"Call '{call}' does not match any of the {count} declarations of '{call}'.";

    /// <summary>
    /// A call whose candidate does not take an argument, at that argument: <paramref name="candidate"/> as the phrases
    /// below name it (<c>global helper 'Twice'</c>) and both types as the author spells them. When a whole array is
    /// passed where one element of its type is expected, the message advises indexing one element instead.
    /// </summary>
    public static string DoesNotApply(string call, string candidate, RefusedArgument refused, Func<ResolvedType, string> spell)
    {
        var message = $"Call '{call}' does not match {candidate}: parameter '{refused.Parameter.Name}' of type '{spell(refused.ParameterType)}' does not take an argument of type '{spell(refused.Type)}'.";
        if (refused.WholeArrayOfElement)
        {
            var isRef = refused.Value is RefArgumentSyntax;
            var target = ExpressionSourceText.Write(refused.Value is RefArgumentSyntax reference ? reference.Target : refused.Value);
            return $"{message} '{target}' is a whole array; pass one element with '{(isRef ? "ref " : string.Empty)}{target}[index]' instead.";
        }

        return message;
    }

    public static string ExplicitTypeArgumentCount(string call, int count, IEnumerable<int> expected) =>
        $"Explicit generic helper call '{call}' supplies {count} type argument(s); the complete list must contain {string.Join(" or ", expected)}.";

    public static string UnknownGenericHelper(string call) =>
        $"Generic helper '{call}' is unknown; explicit type arguments require a generic declaration.";

    public static string CannotInfer(string helper) =>
        $"Cannot infer a unique complete generic type vector for helper '{helper}' from its arguments; inference does not use the result type.";

    public static string CannotInferReceiver(string method) => $"Cannot infer a complete generic type vector for receiver method '{method}'.";

    public static string OpenOwner(string method) =>
        $"Illegal open use of generic owner for static method '{method}'; close the owner before the method name.";

    public static string OwnerArity(string method, int count, int expected) =>
        $"Closed generic owner for static method '{method}' supplies {count} type argument(s); expected {expected}.";

    public static string ConstantOutOfRange(string argument, string parameter, string owner, string value) =>
        $"Constant argument '{argument}' for '{parameter}' in {owner} is {value}; a constant parameter takes a value from 1 to 255.";

    public static string ConstantTypeArgument(string argument, string parameter, string owner) =>
        $"Constant argument '{argument}' cannot fill type parameter '{parameter}' in {owner}; it expects a concrete closed class, struct, or named closed union.";

    public static string NotConcrete(string argument, string parameter, string owner) =>
        $"Type argument '{argument}' for '{parameter}' in {owner} must be a concrete closed class, struct, or named closed union; scalar and open type arguments are unsupported.";

    public static string UnmetConstraints(string argument, string parameter, string owner, IEnumerable<string> missing) =>
        $"Type argument '{argument}' for '{parameter}' in {owner} does not satisfy the full transitive constraint set: {string.Join(", ", missing)}.";

    public static string NotImplemented(string helper, string type, string contract, string parameter) =>
        $"Cannot specialize helper '{helper}': type '{type}' does not implement interface '{contract}' for parameter '{parameter}'.";

    public static string NoConcreteAggregate(string helper, string parameter) =>
        $"Cannot specialize helper '{helper}': argument for interface parameter '{parameter}' has unresolved concrete aggregate type.";

    /// <summary>A function without a receiver as a candidate of a call: a class's static method.</summary>
    public static string StaticMethod(string method) => $"static method '{method}'";

    /// <summary>A function without a receiver, not a class's, that takes no value of an interface type.</summary>
    public static string GlobalHelper(string helper) => $"global helper '{helper}'";

    /// <summary>A function that takes a value of an interface type, which the static interfaces' lowering specializes.</summary>
    public static string InterfaceHelper(string helper) => $"static interface helper '{helper}'";

    /// <summary>A member taking a receiver, as its receiver's type and its name: <c>Mark.Bump</c>.</summary>
    public static string ReceiverMethod(string method) => $"receiver method '{method}'";
}
