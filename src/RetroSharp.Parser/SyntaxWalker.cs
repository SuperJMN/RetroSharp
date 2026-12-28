using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// The one enumeration of the children of every syntax node, as Roslyn's walker over <c>ChildNodes</c>: the base
/// method of each form visits every child it has, in source order. Override only the syntax forms a consumer owns
/// and call the base method to keep visiting their children; a consumer that skips a child says so where it skips it.
/// </summary>
public abstract class SyntaxWalker
{
    public void Visit(ISyntax syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);

        Enter(syntax);
        switch (syntax)
        {
            case ProgramSyntax node: VisitProgram(node); break;
            case BlockSyntax node: VisitBlock(node); break;
            case SkippedSyntax or MissingExpressionSyntax: break;
            case ImportSyntax node: VisitImport(node); break;
            case TypeAliasSyntax node: VisitTypeAlias(node); break;
            case ConstDeclarationSyntax node: VisitConstDeclaration(node); break;
            case EnumSyntax node: VisitEnum(node); break;
            case EnumMemberSyntax node: VisitEnumMember(node); break;
            case InterfaceSyntax node: VisitInterface(node); break;
            case InterfaceMethodSyntax node: VisitInterfaceMethod(node); break;
            case UnionSyntax node: VisitUnion(node); break;
            case AggregateSyntax node: VisitAggregate(node); break;
            case StructSyntax node: VisitStruct(node); break;
            case StructFieldSyntax node: VisitStructField(node); break;
            case ArrayInitializerSyntax node: VisitArrayInitializer(node); break;
            case StructInitializerSyntax node: VisitStructInitializer(node); break;
            case QualifiedCallSyntax node: VisitQualifiedCall(node); break;
            case FunctionCall node: VisitFunctionCall(node); break;
            case NamedArgumentSyntax node: VisitNamedArgument(node); break;
            case RefArgumentSyntax node: VisitRefArgument(node); break;
            case IdentifierLValue node: VisitIdentifierLValue(node); break;
            case PointerDerefLValue node: VisitPointerDerefLValue(node); break;
            case CallLValue node: VisitCallLValue(node); break;
            case IndexLValue node: VisitIndexLValue(node); break;
            case MemberAccessLValue node: VisitMemberAccessLValue(node); break;
            case AssignmentSyntax node: VisitAssignment(node); break;
            case PostfixMutationSyntax node: VisitPostfixMutation(node); break;
            case ExpressionStatementSyntax node: VisitExpressionStatement(node); break;
            case FunctionSyntax node: VisitFunction(node); break;
            case ConstantSyntax node: VisitConstant(node); break;
            case DeclarationSyntax node: VisitDeclaration(node); break;
            case ParameterSyntax node: VisitParameter(node); break;
            case ReturnSyntax node: VisitReturn(node); break;
            case IdentifierSyntax node: VisitIdentifier(node); break;
            case MemberAccessSyntax node: VisitMemberAccess(node); break;
            case IndexExpressionSyntax node: VisitIndexExpression(node); break;
            case SizeOfSyntax node: VisitSizeOf(node); break;
            case OffsetOfSyntax node: VisitOffsetOf(node); break;
            case CountOfSyntax node: VisitCountOf(node); break;
            case InterpolatedStringSyntax node: VisitInterpolatedString(node); break;
            case CastSyntax node: VisitCast(node); break;
            case TransientCaptureExpressionSyntax node: VisitTransientCaptureExpression(node); break;
            case BoundArgumentsExpressionSyntax node: VisitBoundArgumentsExpression(node); break;
            case UnaryExpressionSyntax node: VisitUnaryExpression(node); break;
            case BinaryExpressionSyntax node: VisitBinaryExpression(node); break;
            case ConditionalExpressionSyntax node: VisitConditionalExpression(node); break;
            case SwitchExpressionSyntax node: VisitSwitchExpression(node); break;
            case IfElseSyntax node: VisitIfElse(node); break;
            case WhileSyntax node: VisitWhile(node); break;
            case DoWhileSyntax node: VisitDoWhile(node); break;
            case RangeForSyntax node: VisitRangeFor(node); break;
            case ForSyntax node: VisitFor(node); break;
            case SwitchSyntax node: VisitSwitch(node); break;
            case SwitchCaseSyntax node: VisitSwitchCase(node); break;
            case BreakSyntax node: VisitBreak(node); break;
            case TransientReleaseSyntax node: VisitTransientRelease(node); break;
            case ContinueSyntax node: VisitContinue(node); break;
            case TypeSyntax node: VisitType(node); break;
            default: throw new InternalCompilerError($"Unsupported syntax node '{syntax.GetType().FullName}'.");
        }

        Leave(syntax);
    }

    /// <summary>Called before the children of a node reached through <see cref="Visit"/> are visited.</summary>
    protected virtual void Enter(ISyntax syntax) { }

    /// <summary>Called after the children of a node reached through <see cref="Visit"/> are visited.</summary>
    protected virtual void Leave(ISyntax syntax) { }

    protected virtual void VisitProgram(ProgramSyntax node)
    {
        VisitAll(node.Imports);
        VisitAll(node.TypeAliases);
        VisitAll(node.Constants);
        VisitAll(node.Enums);
        VisitAll(node.Interfaces);
        VisitAll(node.Unions);
        VisitAll(node.Aggregates);
        VisitAll(node.Structs);
        VisitAll(node.Skipped);
        VisitAll(node.TopLevelDeclarations);
        VisitAll(node.Functions);
    }

    protected virtual void VisitBlock(BlockSyntax node) => VisitAll(node.Statements);
    protected virtual void VisitImport(ImportSyntax node) { }
    protected virtual void VisitTypeAlias(TypeAliasSyntax node) => VisitWritten(node.WrittenType);

    protected virtual void VisitConstDeclaration(ConstDeclarationSyntax node)
    {
        VisitWritten(node.WrittenType);
        Visit(node.Value);
    }

    protected virtual void VisitEnum(EnumSyntax node) => VisitAll(node.Members);
    protected virtual void VisitEnumMember(EnumMemberSyntax node) => VisitOptional(node.Value);
    protected virtual void VisitInterface(InterfaceSyntax node)
    {
        VisitAll(node.WrittenComposedInterfaces);
        VisitAll(node.Methods);
    }

    // A body's type and parameters are the member's, so only its block is visited.
    protected virtual void VisitInterfaceMethod(InterfaceMethodSyntax node)
    {
        VisitWritten(node.WrittenType);
        VisitAll(node.Parameters);
        if (node.Body is { } body)
        {
            Visit(body.Block);
        }
    }

    protected virtual void VisitUnion(UnionSyntax node)
    {
        VisitConstraints(node.TypeParameters);
        VisitAll(node.WrittenCaseTypes);
        VisitAll(node.WrittenConformances);
    }

    protected virtual void VisitAggregate(AggregateSyntax node)
    {
        VisitConstraints(node.TypeParameters);
        VisitAll(node.WrittenConformances);
        VisitAll(node.Fields); VisitAll(node.Constants); VisitAll(node.ConstArrays);
        VisitAll(node.StaticFields); VisitAll(node.InstanceMethods); VisitAll(node.StaticMethods);
    }

    protected virtual void VisitStruct(StructSyntax node)
    {
        VisitConstraints(node.TypeParameters);
        VisitAll(node.WrittenConformances);
        VisitAll(node.Fields);
    }

    protected virtual void VisitStructField(StructFieldSyntax node)
    {
        VisitWritten(node.WrittenType);
        VisitOptional(node.ArrayLength);
    }

    protected virtual void VisitArrayInitializer(ArrayInitializerSyntax node) => VisitAll(node.Elements);

    protected virtual void VisitStructInitializer(StructInitializerSyntax node)
    {
        VisitWritten(node.WrittenType);
        foreach (var field in node.Fields)
        {
            VisitStructFieldInitializer(field);
        }
    }

    protected virtual void VisitStructFieldInitializer(StructFieldInitializerSyntax node) => Visit(node.Expression);
    protected virtual void VisitQualifiedCall(QualifiedCallSyntax node)
    {
        VisitWritten(node.WrittenOwnerTypeArguments);
        Visit(node.Receiver);
        VisitWritten(node.WrittenTypeArguments);
        VisitAll(node.Parameters);
    }

    protected virtual void VisitFunctionCall(FunctionCall node)
    {
        VisitWritten(node.WrittenTypeArguments);
        VisitAll(node.Parameters);
    }

    protected virtual void VisitNamedArgument(NamedArgumentSyntax node) => Visit(node.Expression);
    protected virtual void VisitRefArgument(RefArgumentSyntax node) => Visit(node.Target);
    protected virtual void VisitIdentifierLValue(IdentifierLValue node) { }
    protected virtual void VisitPointerDerefLValue(PointerDerefLValue node) => Visit(node.Expression);

    protected virtual void VisitCallLValue(CallLValue node) => Visit(node.Call);
    protected virtual void VisitIndexLValue(IndexLValue node)
    {
        Visit(node.Base);
        Visit(node.Index);
    }
    protected virtual void VisitMemberAccessLValue(MemberAccessLValue node) => Visit(node.MemberAccess);

    protected virtual void VisitAssignment(AssignmentSyntax node)
    {
        Visit(node.Left);
        Visit(node.Right);
    }

    protected virtual void VisitPostfixMutation(PostfixMutationSyntax node) => Visit(node.Target);
    protected virtual void VisitExpressionStatement(ExpressionStatementSyntax node) => Visit(node.Expression);

    // A method's copy of its type's type parameter is the type's, whose constraints the type visits.
    protected virtual void VisitFunction(FunctionSyntax node)
    {
        VisitWritten(node.WrittenType);
        VisitConstraints(node.TypeParameters.Where(parameter => !parameter.IsInherited));
        VisitAll(node.Parameters);
        VisitAttributes(node.Attributes);
        Visit(node.Block);
    }

    protected virtual void VisitAttribute(AttributeSyntax node) => VisitAll(node.Arguments);
    protected virtual void VisitConstant(ConstantSyntax node) { }

    protected virtual void VisitDeclaration(DeclarationSyntax node)
    {
        VisitWritten(node.WrittenType);
        VisitOptional(node.ArrayLength);
        VisitOptional(node.Initialization);
    }

    protected virtual void VisitParameter(ParameterSyntax node)
    {
        VisitAttributes(node.Attributes);
        VisitWritten(node.WrittenType);
        VisitOptional(node.ArrayLength);
        VisitOptional(node.DefaultValue);
    }
    protected virtual void VisitReturn(ReturnSyntax node) => VisitOptional(node.Expression);
    protected virtual void VisitIdentifier(IdentifierSyntax node) { }
    protected virtual void VisitMemberAccess(MemberAccessSyntax node) => Visit(node.Target);
    protected virtual void VisitIndexExpression(IndexExpressionSyntax node)
    {
        Visit(node.Base);
        Visit(node.Index);
    }

    protected virtual void VisitSizeOf(SizeOfSyntax node) => VisitWritten(node.WrittenType);
    protected virtual void VisitOffsetOf(OffsetOfSyntax node) => VisitWritten(node.WrittenType);
    protected virtual void VisitCountOf(CountOfSyntax node) => Visit(node.Base);

    protected virtual void VisitInterpolatedString(InterpolatedStringSyntax node)
    {
        foreach (var hole in node.Parts.Select(part => part.Hole).OfType<ExpressionSyntax>())
        {
            Visit(hole);
        }
    }

    protected virtual void VisitCast(CastSyntax node)
    {
        VisitWritten(node.WrittenType);
        Visit(node.Expression);
    }

    protected virtual void VisitTransientCaptureExpression(TransientCaptureExpressionSyntax node)
    {
        VisitAll(node.Captures);
        Visit(node.Expression);
    }

    protected virtual void VisitBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
    {
        VisitAll(node.Bindings);
        Visit(node.Expression);
    }

    protected virtual void VisitUnaryExpression(UnaryExpressionSyntax node) => Visit(node.Operand);

    protected virtual void VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        Visit(node.Left);
        Visit(node.Right);
    }

    protected virtual void VisitConditionalExpression(ConditionalExpressionSyntax node)
    {
        Visit(node.Condition);
        Visit(node.WhenTrue);
        Visit(node.WhenFalse);
    }

    protected virtual void VisitSwitchExpression(SwitchExpressionSyntax node)
    {
        Visit(node.Subject);
        foreach (var arm in node.Arms)
        {
            VisitSwitchExpressionArm(arm);
        }

        VisitOptional(node.DefaultValue);
        foreach (var repeated in node.RepeatedDefaults)
        {
            Visit(repeated.Value);
        }
    }

    protected virtual void VisitSwitchExpressionArm(SwitchExpressionArmSyntax node)
    {
        foreach (var pattern in node.Patterns)
        {
            VisitSwitchCasePattern(pattern);
        }

        Visit(node.Value);
    }

    protected virtual void VisitIfElse(IfElseSyntax node)
    {
        Visit(node.Condition);
        Visit(node.ThenBlock);
        VisitOptional(node.ElseBlock);
    }

    protected virtual void VisitWhile(WhileSyntax node)
    {
        Visit(node.Condition);
        Visit(node.Body);
    }

    protected virtual void VisitDoWhile(DoWhileSyntax node)
    {
        Visit(node.Body);
        Visit(node.Condition);
    }

    protected virtual void VisitRangeFor(RangeForSyntax node)
    {
        VisitWritten(node.WrittenType);
        Visit(node.Start);
        Visit(node.End);
        Visit(node.Body);
    }

    protected virtual void VisitFor(ForSyntax node)
    {
        VisitOptional(node.Initializer);
        VisitOptional(node.Condition);
        VisitOptional(node.Increment);
        Visit(node.Body);
    }

    protected virtual void VisitSwitch(SwitchSyntax node)
    {
        Visit(node.Subject);
        VisitAll(node.Cases);
        VisitOptional(node.DefaultBlock);
    }

    protected virtual void VisitSwitchCase(SwitchCaseSyntax node)
    {
        foreach (var pattern in node.Patterns)
        {
            VisitSwitchCasePattern(pattern);
        }

        Visit(node.Block);
    }

    protected virtual void VisitSwitchCasePattern(SwitchCasePatternSyntax node)
    {
        Visit(node.Start);
        VisitOptional(node.End);
        VisitWritten(node.TypePattern.GetValueOrDefault()?.WrittenType);
    }

    // A type's path before its name, then its type arguments.
    protected virtual void VisitType(TypeSyntax node)
    {
        VisitWritten(node.Qualifier);
        VisitWritten(node.Arguments);
    }

    protected void VisitWritten(TypeSyntax? type)
    {
        if (type is not null)
        {
            Visit(type);
        }
    }

    protected void VisitWritten(IEnumerable<TypeArgumentSyntax> arguments)
    {
        foreach (var argument in arguments)
        {
            if (argument.Type is { } type)
            {
                VisitTypeArgument(type);
            }
        }
    }

    /// <summary>A type argument, of a type or of a call, which may also name a value, such as a constant.</summary>
    protected virtual void VisitTypeArgument(TypeSyntax node) => Visit(node);

    protected void VisitConstraints(IEnumerable<TypeParameterSyntax> parameters)
    {
        foreach (var parameter in parameters)
        {
            VisitAll(parameter.WrittenConstraints);
        }
    }

    protected virtual void VisitBreak(BreakSyntax node) { }
    protected virtual void VisitTransientRelease(TransientReleaseSyntax node) { }
    protected virtual void VisitContinue(ContinueSyntax node) { }

    private void VisitAttributes(IEnumerable<AttributeSyntax> attributes)
    {
        foreach (var attribute in attributes)
        {
            VisitAttribute(attribute);
        }
    }

    protected void VisitAll<T>(IEnumerable<T> nodes) where T : ISyntax
    {
        foreach (var node in nodes)
        {
            Visit(node);
        }
    }

    private void VisitOptional<T>(Maybe<T> node) where T : ISyntax
    {
        if (node.HasValue)
        {
            Visit(node.Value);
        }
    }
}
