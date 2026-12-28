using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// A name a lowering writes where a node of the source names another, such as the internal name of a namespaced
/// declaration (<c>Game_Level_Board</c> for <c>Board</c>). <paramref name="Path"/> says the node is a path through
/// namespaces that the name replaces whole, from its first name, where <paramref name="NameSpan"/> places the name.
/// </summary>
public sealed record WrittenName(Syntax Node, string Name, SourceSpan NameSpan, bool Path);

/// <summary>
/// Writes names into a program the parser has just built, giving the program the parser builds from its text with those
/// names written there: what each node read stays as read (its spans, written types and the rest), except the names.
/// Only the program's own builder calls it, on nodes nothing else holds yet, since it changes them in place:
/// <list type="bullet">
/// <item>an identifier, an assignment target, a call or a type is renamed where it is, so a type shared
/// by several nodes, as a generic struct's constraint is by the copies of its parameters in its methods, is renamed for
/// all of them;</item>
/// <item>every node that keeps a type as text beside the type as written then spells it as the written type does
/// (<see cref="TypeSyntax.Text"/>);</item>
/// <item>a path through namespaces that becomes one name changes its node's kind, a member access becoming an
/// identifier and a call on the path a plain call, so the nodes above it are rebuilt, keeping what the parser read.</item>
/// </list>
/// </summary>
public static class WrittenNames
{
    public static ProgramSyntax Write(ProgramSyntax program, IReadOnlyCollection<WrittenName> names)
    {
        var types = names.Select(name => name.Node).OfType<TypeSyntax>().ToHashSet<TypeSyntax>(ReferenceEqualityComparer.Instance);
        var texts = new TypeTexts(types);
        texts.Visit(program);
        foreach (var name in names)
        {
            Rename(name);
        }

        texts.Respell();
        var paths = names.Where(name => name.Node is MemberAccessSyntax or QualifiedCallSyntax)
            .ToDictionary<WrittenName, Syntax>(name => name.Node, ReferenceEqualityComparer.Instance);
        return paths.Count == 0 ? program : (ProgramSyntax)new PathNames(paths).Rewrite(program);
    }

    private static void Rename(WrittenName name)
    {
        switch (name.Node)
        {
            case IdentifierSyntax identifier: identifier.Identifier = name.Name; break;
            case IdentifierLValue target: target.Identifier = name.Name; break;
            case FunctionCall call: call.Name = name.Name; break;
            case TypeSyntax type:
                type.Rename(name.Name, name.Path);
                if (name.Path)
                {
                    type.MarkName<TypeSyntax>(name.NameSpan);
                }

                break;
            case MemberAccessSyntax or QualifiedCallSyntax: break;
            default: throw new InternalCompilerError($"A {name.Node.GetType().Name} names nothing a lowering writes.");
        }
    }

    // The nodes that keep a type as text beside the type as written, where the written type holds a renamed type: each is
    // checked to spell the written type before the renames, and spells it again after them.
    private sealed class TypeTexts(IReadOnlySet<TypeSyntax> renamed) : SyntaxWalker
    {
        private readonly List<Action> respell = [];

        public void Respell()
        {
            foreach (var action in respell)
            {
                action();
            }
        }

        protected override void Enter(ISyntax syntax)
        {
            switch (syntax)
            {
                case DeclarationSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case ParameterSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case StructFieldSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case InterfaceMethodSyntax node:
                    Slot(node.WrittenType, node.Type, text => node.Type = text);
                    if (node.Body is { } body)
                    {
                        Slot(body.WrittenType, body.Type, text => body.Type = text);
                    }

                    break;
                case TypeAliasSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case CastSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case RangeForSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case SizeOfSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case OffsetOfSyntax node: Slot(node.WrittenType, node.Type, text => node.Type = text); break;
                case StructInitializerSyntax node when node.Type is { } type: Slot(node.WrittenType, type, text => node.Type = text); break;
                case ConstDeclarationSyntax node when node.TypeAnnotation.HasValue:
                    Slot(node.WrittenType, node.TypeAnnotation.Value, text => node.TypeAnnotation = Maybe.From(text));
                    break;
                case FunctionSyntax node:
                    Slot(node.WrittenType, node.Type, text => node.Type = text);
                    Parameters(node.TypeParameters, parameters => node.TypeParameters = parameters);
                    break;
                case AggregateSyntax node:
                    List(node.WrittenConformances, node.Conformances.ToList(), texts => node.Respell(node.TypeParameters, texts));
                    Parameters(node.TypeParameters, parameters => node.Respell(parameters, node.Conformances));
                    break;
                case StructSyntax node:
                    List(node.WrittenConformances, node.Conformances.ToList(), texts => node.Conformances = texts);
                    Parameters(node.TypeParameters, parameters => node.TypeParameters = parameters);
                    break;
                case InterfaceSyntax node:
                    List(node.WrittenComposedInterfaces, node.ComposedInterfaces.ToList(), texts => node.ComposedInterfaces = texts);
                    break;
                case UnionSyntax node:
                    List(node.WrittenCaseTypes, node.CaseTypes, texts => node.CaseTypes = texts);
                    List(node.WrittenConformances, node.Conformances, texts => node.Conformances = texts);
                    Parameters(node.TypeParameters, parameters => node.TypeParameters = parameters);
                    break;
            }
        }

        // A case pattern is no node of its own: the walker reaches it only from its switch.
        protected override void VisitSwitchCasePattern(SwitchCasePatternSyntax node)
        {
            if (node.TypePattern.HasValue)
            {
                var pattern = node.TypePattern.Value;
                Slot(pattern.WrittenType, pattern.Type, text =>
                {
                    node.TypePattern = Maybe.From(pattern with { Type = text });
                    if (node.Start is IdentifierSyntax start)
                    {
                        start.Identifier = text;
                    }
                });
            }

            base.VisitSwitchCasePattern(node);
        }

        private bool Holds(TypeSyntax? type) =>
            type is not null
            && (renamed.Contains(type) || Holds(type.Qualifier) || type.Arguments.Any(argument => Holds(argument.Type)));

        private void Slot(TypeSyntax? written, string text, Action<string> set)
        {
            if (!Holds(written))
            {
                return;
            }

            Spelled(written!, text);
            respell.Add(() => set(written!.Text));
        }

        private void List(IReadOnlyList<TypeSyntax> written, IReadOnlyList<string> texts, Action<List<string>> set)
        {
            if (!written.Any(Holds))
            {
                return;
            }

            if (written.Count != texts.Count)
            {
                throw new InternalCompilerError("A list of types as text does not match the types as written.");
            }

            foreach (var (type, text) in written.Zip(texts))
            {
                Spelled(type, text);
            }

            respell.Add(() => set(written.Select(type => type.Text).ToList()));
        }

        // A generic declaration's parameters, a method's copies of its type's included, whose constraints name a renamed type.
        private void Parameters(IReadOnlyList<TypeParameterSyntax> parameters, Action<IReadOnlyList<TypeParameterSyntax>> set)
        {
            if (!parameters.Any(parameter => parameter.WrittenConstraints.Any(Holds)))
            {
                return;
            }

            foreach (var parameter in parameters.Where(parameter => parameter.WrittenConstraints.Any(Holds)))
            {
                if (parameter.WrittenConstraints.Count != parameter.Constraints.Count)
                {
                    throw new InternalCompilerError($"The constraints of '{parameter.Name}' as text do not match those written.");
                }

                foreach (var (type, text) in parameter.WrittenConstraints.Zip(parameter.Constraints))
                {
                    Spelled(type, text);
                }
            }

            respell.Add(() => set(parameters
                .Select(parameter => parameter.WrittenConstraints.Any(Holds)
                    ? parameter with { Constraints = parameter.WrittenConstraints.Select(type => type.Text).ToList() }
                    : parameter)
                .ToList()));
        }

        private static void Spelled(TypeSyntax written, string text)
        {
            if (written.Text != text)
            {
                throw new InternalCompilerError($"The type '{text}' is not spelled as written, '{written.Text}'.");
            }
        }
    }

    // Each path through namespaces that becomes one name, rebuilt as the node the parser builds for that name; the nodes
    // above it are rebuilt too, and keep what the parser read, which a rebuild leaves out.
    private sealed class PathNames(IReadOnlyDictionary<Syntax, WrittenName> paths) : SyntaxRewriter
    {
        protected override ExpressionSyntax RewriteMemberAccessValue(MemberAccessSyntax node) =>
            paths.TryGetValue(node, out var name) ? new IdentifierSyntax(name.Name) : base.RewriteMemberAccessValue(node);

        protected override LValue RewriteMemberAccessTarget(MemberAccessLValue node) =>
            paths.TryGetValue(node.MemberAccess, out var name)
                ? new IdentifierLValue(name.Name).From(node.MemberAccess)
                : base.RewriteMemberAccessTarget(node);

        protected override ExpressionSyntax RewriteQualifiedCallExpression(QualifiedCallSyntax node)
        {
            if (!paths.TryGetValue(node, out var name))
            {
                return base.RewriteQualifiedCallExpression(node);
            }

            var rewritten = RewriteQualifiedCall(node);
            return new FunctionCall(name.Name, rewritten.Parameters)
            {
                IsUnclosed = node.IsUnclosed,
                WrittenTypeArguments = node.WrittenTypeArguments,
            }.MarkName<FunctionCall>(name.NameSpan);
        }

        protected override ISyntax Place(ISyntax rewritten, ISyntax original)
        {
            var placed = base.Place(rewritten, original);
            if (!ReferenceEquals(rewritten, original) && !paths.ContainsKey((Syntax)original))
            {
                KeepRead((Syntax)original, (Syntax)rewritten);
            }

            return placed;
        }

        // What the parser read of a node that a rebuild for another child leaves out.
        private static void KeepRead(Syntax read, Syntax rebuilt)
        {
            if (rebuilt.NameSpan.Document is null && read.NameSpan.Document is not null)
            {
                rebuilt.MarkName<Syntax>(read.NameSpan);
            }

            switch ((read, rebuilt))
            {
                case (FunctionSyntax from, FunctionSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (DeclarationSyntax from, DeclarationSyntax to):
                    to.WrittenType ??= from.WrittenType;
                    to.IsRefDeclaration |= from.IsRefDeclaration;
                    break;
                case (ParameterSyntax from, ParameterSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (StructFieldSyntax from, StructFieldSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (InterfaceMethodSyntax from, InterfaceMethodSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (CastSyntax from, CastSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (RangeForSyntax from, RangeForSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (StructInitializerSyntax from, StructInitializerSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (ConstDeclarationSyntax from, ConstDeclarationSyntax to): to.WrittenType ??= from.WrittenType; break;
                case (FunctionCall from, FunctionCall to):
                    to.WrittenTypeArguments = from.WrittenTypeArguments;
                    to.IsUnclosed |= from.IsUnclosed;
                    break;
                case (QualifiedCallSyntax from, QualifiedCallSyntax to):
                    to.WrittenTypeArguments = from.WrittenTypeArguments;
                    to.WrittenOwnerTypeArguments = from.WrittenOwnerTypeArguments;
                    to.IsUnclosed |= from.IsUnclosed;
                    break;
                case (SwitchExpressionSyntax from, SwitchExpressionSyntax to): to.RepeatedDefaults = from.RepeatedDefaults; break;
                case (AggregateSyntax from, AggregateSyntax to): to.WrittenConformances = from.WrittenConformances; break;
                case (StructSyntax from, StructSyntax to): to.WrittenConformances = from.WrittenConformances; break;
                case (InterfaceSyntax from, InterfaceSyntax to): to.WrittenComposedInterfaces = from.WrittenComposedInterfaces; break;
            }
        }
    }
}
