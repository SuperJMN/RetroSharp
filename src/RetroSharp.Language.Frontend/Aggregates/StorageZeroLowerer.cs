using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Lowers the compiler's internal zero form, the statement <c>__rs_zero(storage);</c>, into one store of
/// the zero value per scalar under that storage, in declaration order: <c>false</c> for a bool,
/// <c>(E)0</c> for an enum <c>E</c> and <c>0</c> for any other integer. The storage is a local, a
/// parameter, a global, a field or an array element, and its type may be any class, struct, union,
/// enum, scalar or fixed-size array the composed program declares, library types included. It runs
/// after generic specialization and union lowering, so a union is cleared through its payload bytes
/// and tag, and after the struct assignment lowering, whose initializers clear the aggregate fields they omit with it.
/// </summary>
/// <remarks>
/// The form is no public syntax: the SDK generates it, as ActorSlots does to empty a slot, in source
/// whose types it cannot see because the libraries are composed after it. Every index in the
/// storage is read again at each store, so it must be a constant or a variable outside the storage.
/// An array nested below an array element cannot be spelled, and the targets refuse such elements
/// anyway, so it is reported.
/// </remarks>
internal sealed class StorageZeroLowerer : SyntaxRewriter
{
    /// <summary>The name of the zero form.</summary>
    internal const string FormName = "__rs_zero";

    /// <summary>
    /// The zero of a scalar: false for a bool, the enum's zero for an enum, 0 otherwise. The zero form cannot
    /// resolve the dotted names of a lowered union's fields, so the initializer assignment writes these stores itself.
    /// </summary>
    internal static ExpressionSyntax ScalarZero(string type, bool isEnum) =>
        type == "bool" ? new ConstantSyntax("false")
        : isEnum ? new CastSyntax(type, new ConstantSyntax("0"))
        : new ConstantSyntax("0");

    private readonly IReadOnlyDictionary<string, StructSyntax> structures;
    private readonly IReadOnlySet<string> enumTypes;
    private readonly NameBinding binding;
    private readonly StaticMethodSpellings spellings;
    private Scope scope = new(null);
    private bool lowered;

    private StorageZeroLowerer(ProgramSyntax program, NameBinding binding)
    {
        structures = program.Structs
            .GroupBy(structure => structure.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        enumTypes = program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal);
        this.binding = binding;
        spellings = StaticMethodSpellings.Build(program);
    }

    // An expression as its author wrote it, a class's constant as Limits.Step.
    private string Quote(ExpressionSyntax expression) => ExpressionSourceText.Write(expression, null, spellings);

    public static ProgramSyntax LowerOrThrow(ProgramSyntax program, NameBinding binding)
    {
        var lowerer = new StorageZeroLowerer(program, binding);
        var rewritten = (ProgramSyntax)lowerer.Rewrite(program);
        return lowerer.lowered ? rewritten : program;
    }

    protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
    {
        var rewritten = base.RewriteConstDeclaration(node);
        scope.Declare(node.Name, new Variable(node.Type, ArrayLength: null));
        return rewritten;
    }

    protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
    {
        var rewritten = base.RewriteDeclaration(node);
        scope.Declare(node.Name, new Variable(node.Type, node.ArrayLength.GetValueOrDefault()));
        return rewritten;
    }

    protected override FunctionSyntax RewriteFunction(FunctionSyntax node) =>
        InChildScope(() =>
        {
            foreach (var parameter in node.Parameters)
            {
                scope.Declare(parameter.Name, new Variable(parameter.Type, parameter.ArrayLength.GetValueOrDefault()));
            }

            return base.RewriteFunction(node);
        });

    protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node) =>
        InChildScope(() =>
        {
            scope.Declare(node.Identifier, new Variable(node.Type, ArrayLength: null));
            return base.RewriteRangeFor(node);
        });

    protected override ForSyntax RewriteFor(ForSyntax node) => InChildScope(() => base.RewriteFor(node));

    protected override BlockSyntax RewriteBlock(BlockSyntax node) =>
        InChildScope(() =>
        {
            var statements = new List<StatementSyntax>();
            var changed = false;
            foreach (var statement in node.Statements)
            {
                if (statement is ExpressionStatementSyntax { Expression: FunctionCall { Name: FormName } call })
                {
                    statements.AddRange(Expand(call).Select(store => store.From(statement)));
                    changed = true;
                    lowered = true;
                    continue;
                }

                var rewritten = (StatementSyntax)Rewrite(statement);
                changed |= !ReferenceEquals(rewritten, statement);
                statements.Add(rewritten);
            }

            return changed ? node.WithStatements(statements) : node;
        });

    protected override FunctionCall RewriteFunctionCall(FunctionCall node) =>
        node.Name == FormName
            ? throw Diagnostics.Error(node.Span, DiagnosticCodes.ZeroFormMisuse, $"'{Quote(node)}' clears storage, so it must be a statement of its own.")
            : base.RewriteFunctionCall(node);

    private T InChildScope<T>(Func<T> rewrite)
    {
        var parent = scope;
        scope = parent.CreateChild();
        try
        {
            return rewrite();
        }
        finally
        {
            scope = parent;
        }
    }

    private List<StatementSyntax> Expand(FunctionCall call)
    {
        var text = Quote(call);
        var arguments = call.Parameters.ToList();
        if (arguments.Count != 1 || arguments[0] is not (IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax))
        {
            throw Diagnostics.Error(call.Span, DiagnosticCodes.ZeroFormMisuse, $"'{text}' takes one variable, field or array element to clear.");
        }

        var storage = arguments[0];
        var root = Root(storage);
        RequireStableIndices(storage, root, text);
        if (!TryResolve(storage, out var type, out var arrayLength))
        {
            throw Diagnostics.Error(call.Span, DiagnosticCodes.ZeroFormMisuse, $"'{text}' names storage whose type cannot be found.");
        }

        var stores = new List<StatementSyntax>();
        Zero(storage, type, arrayLength, null, stores, call.Span);
        return stores;
    }

    // Stores that give storage, of the type and, for an array, the length, its zero value. A message
    // about a field names the field and its aggregate first, where the language server and the CLI
    // place it, and never the form, which no game writes.
    private void Zero(
        ExpressionSyntax storage,
        string type,
        ExpressionSyntax? arrayLength,
        (StructSyntax Owner, string Name)? field,
        List<StatementSyntax> stores,
        SourceSpan at)
    {
        var subject = field is { } named ? $"Field '{named.Name}' of '{named.Owner.Name}'" : $"'{Quote(storage)}'";
        if (arrayLength is not null)
        {
            // The same message the targets give for an array field of an array element.
            if (!NamePath.Is(storage))
            {
                throw Diagnostics.Error(at, DiagnosticCodes.StorageCannotBeCleared, $"{subject} is an array, which an array element cannot hold yet.");
            }

            var length = Length(arrayLength) ?? throw Diagnostics.Error(
                at,
                DiagnosticCodes.StorageCannotBeCleared,
                $"{subject} is an array of length '{Quote(arrayLength)}', which is no integer constant, so it cannot be cleared to zero.");
            for (var index = 0; index < length; index++)
            {
                Zero(new IndexExpressionSyntax(storage, new ConstantSyntax(index.ToString(System.Globalization.CultureInfo.InvariantCulture))).Generated(), type, null, field, stores, at);
            }

            return;
        }

        if (LetTypeInference.IsScalarOrEnumType(type, enumTypes))
        {
            stores.Add(Store(storage, ScalarZero(type, enumTypes.Contains(type))));
        }
        else if (structures.TryGetValue(type, out var structure))
        {
            foreach (var member in structure.Fields.Where(member => !IsUnionCaseView(member)))
            {
                Zero(MemberAccessSyntax.Along(storage, member), member.Type, member.ArrayLength.GetValueOrDefault(), (structure, member.Name), stores, at);
            }
        }
        else
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.StorageCannotBeCleared,
                $"{subject} has type '{type}', which cannot be cleared to zero; integers, bools, enums, classes, structs, unions and fixed-size arrays of them can.");
        }
    }

    private static ExpressionStatementSyntax Store(ExpressionSyntax storage, ExpressionSyntax value) =>
        new(new AssignmentSyntax(
            storage switch
            {
                IdentifierSyntax identifier => new IdentifierLValue(identifier.Identifier),
                IndexExpressionSyntax index => index.Target(),
                MemberAccessSyntax member => new MemberAccessLValue(member),
                _ => throw new InternalCompilerError($"Unsupported zero-form storage '{ExpressionSourceText.Write(storage)}'."),
            },
            value));

    // The type of a local, parameter, global, field or element, and its length when it is a whole array.
    private bool TryResolve(ExpressionSyntax storage, out string type, out ExpressionSyntax? arrayLength)
    {
        arrayLength = null;
        switch (storage)
        {
            case IdentifierSyntax identifier when scope.TryGet(identifier.Identifier, out var variable):
                type = variable.Type;
                arrayLength = variable.ArrayLength;
                return true;
            case IndexExpressionSyntax index:
                return TryResolve(index.Base, out type, out var indexedLength) && indexedLength is not null;
            case MemberAccessSyntax member
                when TryResolve(member.Target, out var ownerType, out var ownerLength)
                     && ownerLength is null
                     && structures.TryGetValue(ownerType, out var owner)
                     && owner.Fields.FirstOrDefault(field => field.Name == member.Member) is { } field:
                type = field.Type;
                arrayLength = field.ArrayLength.GetValueOrDefault();
                return true;
            default:
                type = string.Empty;
                return false;
        }
    }

    // The value of an array length, as the bind's symbols give it, or null.
    private int? Length(ExpressionSyntax length) => binding.ConstantOf(length)?.Integer;

    private static string Root(ExpressionSyntax storage) => storage switch
    {
        IdentifierSyntax identifier => identifier.Identifier,
        IndexExpressionSyntax index => Root(index.Base),
        MemberAccessSyntax member => Root(member.Target),
        _ => string.Empty,
    };

    // Each store reads the indices again, which gives the value they had before the first store only
    // when nothing the stores write can change them.
    private void RequireStableIndices(ExpressionSyntax storage, string root, string text)
    {
        switch (storage)
        {
            case IndexExpressionSyntax index when !IsStable(index.Index, root):
                throw Diagnostics.Error(
                    index.Index.Span,
                    DiagnosticCodes.ZeroIndexNotStable,
                    $"'{text}' reads the index '{Quote(index.Index)}' at each store; use a constant or a local outside the cleared storage.");
            case MemberAccessSyntax member:
                RequireStableIndices(member.Target, root, text);
                break;
        }
    }

    private bool IsStable(ExpressionSyntax index, string root) => index switch
    {
        _ when binding.ConstantOf(index) is not null => true,
        IdentifierSyntax identifier => identifier.Identifier != root,
        CastSyntax cast => IsStable(cast.Expression, root),
        _ => false,
    };

    // A case field of a union's layout shares the payload bytes, which other fields already clear.
    private static bool IsUnionCaseView(StructFieldSyntax field) => field.Union is { IsCaseField: true };

    private sealed record Variable(string Type, ExpressionSyntax? ArrayLength);

    private sealed class Scope(Scope? parent)
    {
        private readonly Dictionary<string, Variable> variables = new(StringComparer.Ordinal);

        public Scope CreateChild() => new(this);

        public void Declare(string name, Variable variable) => variables[name] = variable;

        public bool TryGet(string name, out Variable variable) =>
            variables.TryGetValue(name, out variable!) || parent is not null && parent.TryGet(name, out variable!);
    }
}
