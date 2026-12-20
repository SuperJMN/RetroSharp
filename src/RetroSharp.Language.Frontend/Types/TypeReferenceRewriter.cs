namespace RetroSharp.Language.Frontend;

/// <summary>
/// Puts, wherever a type is named (a declaration's type, a parameter's, a field's, a cast's, a type argument, a
/// constraint, an alias's target and the rest), the type <see cref="Resolve"/> gives for it.
/// </summary>
internal abstract class TypeReferenceRewriter : SyntaxRewriter
{
    /// <summary>
    /// The type to name in place of <paramref name="type"/>, or <paramref name="type"/> itself; <paramref name="written"/>
    /// is the type as the parser read it on the node being rewritten (<see cref="IWrittenType"/>), null where it has none.
    /// </summary>
    protected abstract string Resolve(string type, TypeSyntax? written);

    protected override TypeAliasSyntax RewriteTypeAlias(TypeAliasSyntax node)
    {
        var type = Resolve(node.Type, node.WrittenType);
        return type == node.Type ? node : new TypeAliasSyntax(node.Name, type);
    }

    protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
    {
        var rewritten = base.RewriteConstDeclaration(node);
        var type = rewritten.TypeAnnotation.Map(annotation => Resolve(annotation, node.WrittenType));
        return type.Equals(rewritten.TypeAnnotation)
            ? rewritten
            : new ConstDeclarationSyntax(type, rewritten.Name, rewritten.Value);
    }

    protected override InterfaceSyntax RewriteInterface(InterfaceSyntax node)
    {
        var rewritten = base.RewriteInterface(node);
        var compositions = ResolveTypes(rewritten.ComposedInterfaces, node.WrittenComposedInterfaces);
        return ReferenceEquals(compositions, rewritten.ComposedInterfaces)
            ? rewritten
            : new InterfaceSyntax(rewritten.Name, compositions.ToList(), rewritten.Methods);
    }

    protected override InterfaceMethodSyntax RewriteInterfaceMethod(InterfaceMethodSyntax node)
    {
        var rewritten = base.RewriteInterfaceMethod(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type
            ? rewritten
            : new InterfaceMethodSyntax(type, rewritten.Name, rewritten.Parameters, rewritten.IsPure, rewritten.Body, rewritten.IsInline, rewritten.ReturnsRef).Rebuilt(rewritten);
    }

    protected override StructSyntax RewriteStruct(StructSyntax node)
    {
        var rewritten = base.RewriteStruct(node);
        var conformances = ResolveTypes(rewritten.Conformances, node.WrittenConformances);
        var typeParameters = ResolveTypeParameters(rewritten.TypeParameters);
        return ReferenceEquals(conformances, rewritten.Conformances)
               && ReferenceEquals(typeParameters, rewritten.TypeParameters)
            ? rewritten
            : new StructSyntax(
                rewritten.Name,
                rewritten.Fields,
                conformances.ToList(),
                rewritten.DeclarationKind,
                typeParameters,
                rewritten.ExplicitSize);
    }

    protected override StructFieldSyntax RewriteStructField(StructFieldSyntax node)
    {
        var rewritten = base.RewriteStructField(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type ? rewritten : rewritten.With(type, rewritten.ArrayLength);
    }

    protected override UnionSyntax RewriteUnion(UnionSyntax node)
    {
        var cases = ResolveTypes(node.CaseTypes, node.WrittenCaseTypes);
        var conformances = ResolveTypes(node.Conformances, node.WrittenConformances);
        var typeParameters = ResolveTypeParameters(node.TypeParameters);
        return ReferenceEquals(cases, node.CaseTypes)
               && ReferenceEquals(conformances, node.Conformances)
               && ReferenceEquals(typeParameters, node.TypeParameters)
            ? node
            : new UnionSyntax(node.Name, cases, typeParameters, conformances);
    }

    protected override FunctionSyntax RewriteFunction(FunctionSyntax node)
    {
        var rewritten = base.RewriteFunction(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        var typeParameters = ResolveTypeParameters(rewritten.TypeParameters);
        return type == rewritten.Type && ReferenceEquals(typeParameters, rewritten.TypeParameters)
            ? rewritten
            : new FunctionSyntax(
                type,
                rewritten.Name,
                rewritten.Parameters,
                rewritten.Block,
                rewritten.IsExpressionBodied,
                rewritten.IsInline,
                rewritten.IsPure,
                rewritten.IsExtern,
                rewritten.Attributes,
                rewritten.IsCompilerGenerated,
                typeParameters,
                rewritten.ReturnsRef).Rebuilt(rewritten);
    }

    protected override ParameterSyntax RewriteParameter(ParameterSyntax node)
    {
        var rewritten = base.RewriteParameter(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type
            ? rewritten
            : new ParameterSyntax(type, rewritten.Name, rewritten.DefaultValue, rewritten.IsReceiver, rewritten.IsRef, rewritten.IsImplicitReceiver) { ArrayLength = rewritten.ArrayLength, Attributes = rewritten.Attributes };
    }

    protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
    {
        var rewritten = base.RewriteDeclaration(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type
            ? rewritten
            : rewritten.With(type: type);
    }

    protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node)
    {
        var rewritten = base.RewriteRangeFor(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type
            ? rewritten
            : rewritten.With(type: type);
    }

    protected override StructInitializerSyntax RewriteStructInitializer(StructInitializerSyntax node)
    {
        var rewritten = base.RewriteStructInitializer(node);
        var type = rewritten.Type is null ? null : Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type
            ? rewritten
            : new StructInitializerSyntax(rewritten.Fields, type);
    }

    protected override CastSyntax RewriteCast(CastSyntax node)
    {
        var rewritten = base.RewriteCast(node);
        var type = Resolve(rewritten.Type, node.WrittenType);
        return type == rewritten.Type ? rewritten : new CastSyntax(type, rewritten.Expression);
    }

    protected override SizeOfSyntax RewriteSizeOf(SizeOfSyntax node)
    {
        var type = Resolve(node.Type, node.WrittenType);
        return type == node.Type ? node : node.WithType(type);
    }

    protected override OffsetOfSyntax RewriteOffsetOf(OffsetOfSyntax node)
    {
        var type = Resolve(node.Type, node.WrittenType);
        return type == node.Type ? node : node.WithType(type);
    }

    protected override SwitchCasePatternSyntax RewriteSwitchCasePattern(SwitchCasePatternSyntax node)
    {
        if (!node.TypePattern.HasValue)
        {
            return base.RewriteSwitchCasePattern(node);
        }

        var pattern = node.TypePattern.Value;
        var type = Resolve(pattern.Type, pattern.WrittenType);
        if (type == pattern.Type)
        {
            return node;
        }

        var resolved = new SwitchCasePatternSyntax(type, pattern.Designation);
        resolved.Start.From(node.Start);
        return resolved;
    }

    // Each type of a list with the one the parser read in its place, where the node has them all.
    protected IList<string> ResolveTypes(IList<string> types, IReadOnlyList<TypeSyntax>? written = null)
    {
        var rewritten = types.Select((type, index) => Resolve(type, written?.Count == types.Count ? written[index] : null)).ToList();
        return rewritten.SequenceEqual(types, StringComparer.Ordinal) ? types : rewritten;
    }

    protected IReadOnlyList<string> ResolveTypes(IReadOnlyList<string> types, IReadOnlyList<TypeSyntax>? written = null)
    {
        var rewritten = types.Select((type, index) => Resolve(type, written?.Count == types.Count ? written[index] : null)).ToList();
        return rewritten.SequenceEqual(types, StringComparer.Ordinal) ? types : rewritten;
    }

    protected IReadOnlyList<TypeParameterSyntax> ResolveTypeParameters(IReadOnlyList<TypeParameterSyntax> parameters)
    {
        var changed = false;
        var rewritten = parameters.Select(parameter =>
        {
            var constraints = ResolveTypes(parameter.Constraints);
            if (ReferenceEquals(constraints, parameter.Constraints))
            {
                return parameter;
            }

            changed = true;
            return new TypeParameterSyntax(
                parameter.Name,
                constraints,
                parameter.IsInherited,
                parameter.IsDeclared);
        }).ToList();
        return changed ? rewritten : parameters;
    }
}
