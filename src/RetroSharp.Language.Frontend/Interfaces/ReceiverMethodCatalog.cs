using System.Text;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <param name="SourceName">The name its author wrote, which a call through a value writes.</param>
internal readonly record struct ReceiverMethodIdentity(string ReceiverType, string SourceName)
{
    /// <summary>
    /// A receiver function's identity as a member of its receiver's type: that type and the name its author wrote
    /// (<see cref="StaticMethodSpellings.WrittenNames"/>), <c>Touch</c> for the <c>Boxes_Touch</c> composition placed in a
    /// namespace, which a call through a value finds it by, as C# finds an extension method; null for any other function.
    /// </summary>
    public static ReceiverMethodIdentity? Of(FunctionSyntax function, IReadOnlyDictionary<string, string> writtenNames) =>
        function.Parameters.FirstOrDefault() is { IsReceiver: true } self
            ? new ReceiverMethodIdentity(self.Type, writtenNames.GetValueOrDefault(function.Name) ?? function.Name)
            : null;

    /// <summary>
    /// A function's identity as a declaration: its receiver's type, null for a function without one, and its own name, as
    /// composition resolved it. The [target] variants of one share it, and two functions that share it are declared twice,
    /// but for a specialization of a template, which is its own (<see cref="ReceiverMethodCatalog.Build"/>).
    /// </summary>
    public static (string? ReceiverType, string Name) Declared(FunctionSyntax function) =>
        (function.Parameters.FirstOrDefault() is { IsReceiver: true } self ? self.Type : null, function.Name);

    /// <summary>
    /// Of the methods one identity names, those that answer it: a class's instance method, whose receiver the class
    /// lowering made implicit, before any receiver function of its name, as C# reads an instance member before an
    /// extension method (and as the bind's tiers read them); else every one.
    /// </summary>
    public static IReadOnlyList<T> Answering<T>(IEnumerable<T> methods, Func<T, FunctionSyntax> function)
    {
        var all = methods.ToList();
        var instanceMethods = all.Where(method => IsInstanceMethod(function(method))).ToList();
        return instanceMethods.Count != 0 ? instanceMethods : all;
    }

    /// <summary>Whether a function is a class's instance method, whose receiver the class lowering made implicit.</summary>
    public static bool IsInstanceMethod(FunctionSyntax function) =>
        function.Parameters.FirstOrDefault() is { IsImplicitReceiver: true };

    public override string ToString() => $"{ReceiverType}.{SourceName}";
}

/// <param name="Identity">The method as a member of its receiver's type (<see cref="ReceiverMethodIdentity.Of"/>).</param>
internal sealed record ReceiverMethodDescriptor(
    ReceiverMethodIdentity Identity,
    FunctionSyntax Function,
    int DeclarationOrder,
    string LoweredName);

/// <summary>
/// The program's receiver methods, each with the name the lowered program calls it by. Which one a call runs is the bind's
/// choice (<see cref="StaticInterfaceLowerer"/>), never a lookup here by its receiver type's name.
/// </summary>
internal sealed class ReceiverMethodCatalog
{
    private readonly IReadOnlyList<ReceiverMethodDescriptor> methods;
    private readonly IReadOnlyDictionary<FunctionSyntax, ReceiverMethodDescriptor> byFunction;

    private ReceiverMethodCatalog(IReadOnlyList<ReceiverMethodDescriptor> methods, IReadOnlyList<Diagnostic> errors)
    {
        this.methods = methods;
        byFunction = methods.ToDictionary(descriptor => descriptor.Function);
        Errors = errors;
    }

    public IReadOnlyList<Diagnostic> Errors { get; }

    public IEnumerable<ReceiverMethodDescriptor> Methods => methods;

    /// <summary>Each receiver method as a declaration: the receiver's type as owner, the author's name and the lowered name.</summary>
    public IEnumerable<DeclarationSymbol> Declarations => Methods.Select(descriptor => new DeclarationSymbol(
        DeclarationKind.InstanceMethod, descriptor.LoweredName, descriptor.Identity.ReceiverType, descriptor.Identity.SourceName));

    public bool TryGet(FunctionSyntax function, out ReceiverMethodDescriptor descriptor) =>
        byFunction.TryGetValue(function, out descriptor!);

    public string LoweredName(FunctionSyntax function) =>
        byFunction.TryGetValue(function, out var descriptor) ? descriptor.LoweredName : function.Name;

    public static ReceiverMethodCatalog Build(ProgramSyntax program, NameBinding binding)
    {
        var errors = new List<Diagnostic>();
        var spellings = StaticMethodSpellings.Build(program);
        var indexed = program.Functions.Select((function, index) => (Function: function, Index: index)).ToList();

        // A declaration is judged by its own name: two namespaces may each declare a method of one name for one type, as
        // C# extension methods may, which only a call through a value that reaches both finds ambiguous. A specialization
        // of a template is its own, as the bind counts a template (BoundTypes.HoldsDeclarationTwice): two templates of one
        // name, or one closed for two type arguments, may each give the same receiver a method of that name (#2766).
        var receiverGroups = indexed
            .Where(item => item.Function.Parameters.FirstOrDefault() is { IsReceiver: true })
            .GroupBy(item => (Declared: ReceiverMethodIdentity.Declared(item.Function),
                Specialization: binding.BoundNodeOf(item.Function) is { } declaration
                    && (BoundTypes.IsTemplate(declaration) || binding.IsTextSinkValueOverload(declaration))
                        ? item.Function
                        : null))
            .ToList();
        foreach (var duplicate in receiverGroups.Where(group => group.Count() > 1))
        {
            // Named as its author spells it, Foo.Draw, at the second declaration.
            errors.Add(Declaration(
                duplicate.ElementAt(1).Function,
                $"Receiver method '{spellings.TypeName(duplicate.Key.Declared.ReceiverType!)}.{spellings.WrittenName(duplicate.Key.Declared.Name)}' is declared more than once; {RepeatedAdvice}"));
        }

        var receiverFunctions = receiverGroups.Select(group => group.First()).ToList();
        var receiverFunctionSet = receiverFunctions.Select(item => item.Function).ToHashSet();
        var nonReceiverGroups = indexed
            .Where(item => !receiverFunctionSet.Contains(item.Function)
                           && item.Function.Parameters.FirstOrDefault() is not { IsReceiver: true })
            .GroupBy(item => item.Function.Name, StringComparer.Ordinal)
            .ToList();
        foreach (var duplicate in nonReceiverGroups.Where(group => group.Count() > 1))
        {
            // Named as its author spells it, C.Apply for a static method; the span places it at the second declaration.
            errors.Add(Declaration(
                duplicate.ElementAt(1).Function,
                $"Function '{spellings.Spell(duplicate.Key)}' is declared more than once; {RepeatedAdvice}"));
        }

        // A receiver method keeps its declaration's name only when no other function takes it. The entry point's name is
        // always taken, so an instance method named Main is never the entry point, as in C#.
        var nonReceiverNames = nonReceiverGroups
            .Select(group => group.Key)
            .Append("Main")
            .ToHashSet(StringComparer.Ordinal);
        // A name several receiver types share is lowered with its type, and one a type has several methods of with its
        // place in the program too.
        var receiverNameCounts = receiverFunctions
            .GroupBy(item => item.Function.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var declaredCounts = receiverFunctions
            .GroupBy(item => ReceiverMethodIdentity.Declared(item.Function))
            .ToDictionary(group => group.Key, group => group.Count());
        var descriptors = new List<ReceiverMethodDescriptor>();
        foreach (var item in receiverFunctions.OrderBy(item => item.Index))
        {
            var identity = ReceiverMethodIdentity.Of(item.Function, spellings.FunctionWrittenNames)!.Value;
            var name = item.Function.Name;
            var needsUniqueName = receiverNameCounts[name] > 1 || nonReceiverNames.Contains(name);
            var loweredName = !needsUniqueName ? name
                : declaredCounts[ReceiverMethodIdentity.Declared(item.Function)] > 1 ? $"{GeneratedLoweredName(identity.ReceiverType, name)}_{item.Index}"
                : GeneratedLoweredName(identity.ReceiverType, name);
            descriptors.Add(new ReceiverMethodDescriptor(identity, item.Function, item.Index, loweredName));
        }

        return new ReceiverMethodCatalog(descriptors, errors);
    }

    private const string RepeatedAdvice =
        "callable helpers do not support runtime overload resolution. Rename one, or give each a different [target(\"...\")] so that one remains for each target.";

    private static Diagnostic Declaration(FunctionSyntax function, string message) =>
        Diagnostics.At(function.Span, DiagnosticCodes.ReceiverMethodDeclaration, message);

    private static string GeneratedLoweredName(string receiverType, string name) =>
        $"__rs_recv_{Hex(receiverType)}_{Hex(name)}";

    internal static string Hex(string value) =>
        Convert.ToHexString(Encoding.UTF8.GetBytes(value)).ToLowerInvariant();
}
