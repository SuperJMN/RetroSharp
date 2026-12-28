using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// Provides the canonical reconstruction path for the complete syntax tree: it rewrites every child that
/// <see cref="SyntaxWalker"/> visits. Unchanged children preserve their parent node by reference. A type as the parser
/// read it (<see cref="IWrittenType"/>) is the parser's datum for the tree as written: it is returned as is, and a node
/// rebuilt for another child does not keep it.
/// </summary>
public abstract class SyntaxRewriter
{
    public ISyntax Rewrite(ISyntax syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);

        ISyntax rewritten = syntax switch
        {
            ProgramSyntax node => RewriteProgram(node),
            BlockSyntax node => RewriteBlock(node),
            SkippedSyntax or MissingExpressionSyntax => syntax,
            ImportSyntax node => RewriteImport(node),
            TypeAliasSyntax node => RewriteTypeAlias(node),
            ConstDeclarationSyntax node => RewriteConstDeclaration(node),
            EnumSyntax node => RewriteEnum(node),
            EnumMemberSyntax node => RewriteEnumMember(node),
            InterfaceSyntax node => RewriteInterface(node),
            InterfaceMethodSyntax node => RewriteInterfaceMethod(node),
            UnionSyntax node => RewriteUnion(node),
            AggregateSyntax node => RewriteAggregate(node),
            StructSyntax node => RewriteStruct(node),
            StructFieldSyntax node => RewriteStructField(node),
            ArrayInitializerSyntax node => RewriteArrayInitializer(node),
            StructInitializerSyntax node => RewriteStructInitializer(node),
            QualifiedCallSyntax node => RewriteQualifiedCallExpression(node),
            FunctionCall node => RewriteFunctionCallExpression(node),
            NamedArgumentSyntax node => RewriteNamedArgument(node),
            RefArgumentSyntax node => RewriteRefArgument(node),
            IdentifierLValue node => RewriteIdentifierTarget(node),
            PointerDerefLValue node => RewritePointerDerefLValue(node),
            CallLValue node => RewriteCallTarget(node),
            IndexLValue node => RewriteIndexLValue(node),
            MemberAccessLValue node => RewriteMemberAccessTarget(node),
            AssignmentSyntax node => RewriteAssignment(node),
            PostfixMutationSyntax node => RewritePostfixMutation(node),
            ExpressionStatementSyntax node => RewriteExpressionStatement(node),
            FunctionSyntax node => RewriteFunction(node),
            ConstantSyntax node => RewriteConstant(node),
            DeclarationSyntax node => RewriteDeclaration(node),
            ParameterSyntax node => RewriteParameter(node),
            ReturnSyntax node => RewriteReturn(node),
            IdentifierSyntax node => RewriteIdentifierValue(node),
            MemberAccessSyntax node => RewriteMemberAccessValue(node),
            IndexExpressionSyntax node => RewriteIndexExpressionValue(node),
            SizeOfSyntax node => RewriteSizeOf(node),
            OffsetOfSyntax node => RewriteOffsetOf(node),
            CountOfSyntax node => RewriteCountOf(node),
            InterpolatedStringSyntax node => RewriteInterpolatedString(node),
            CastSyntax node => RewriteCast(node),
            TransientCaptureExpressionSyntax node => RewriteTransientCaptureExpression(node),
            BoundArgumentsExpressionSyntax node => RewriteBoundArgumentsExpression(node),
            UnaryExpressionSyntax node => RewriteUnaryExpressionValue(node),
            BinaryExpressionSyntax node => RewriteBinaryExpressionValue(node),
            ConditionalExpressionSyntax node => RewriteConditionalExpressionValue(node),
            SwitchExpressionSyntax node => RewriteSwitchExpressionValue(node),
            IfElseSyntax node => RewriteIfElse(node),
            WhileSyntax node => RewriteWhile(node),
            DoWhileSyntax node => RewriteDoWhile(node),
            RangeForSyntax node => RewriteRangeFor(node),
            ForSyntax node => RewriteFor(node),
            SwitchSyntax node => RewriteSwitch(node),
            SwitchCaseSyntax node => RewriteSwitchCase(node),
            BreakSyntax node => RewriteBreak(node),
            TransientReleaseSyntax node => RewriteTransientRelease(node),
            ContinueSyntax node => RewriteContinue(node),
            TypeSyntax node => node,
            _ => throw new InternalCompilerError($"Unsupported syntax node '{syntax.GetType().FullName}'."),
        };

        return Place(rewritten, syntax);
    }

    /// <summary>
    /// Where the node the rewrite returns for <paramref name="original"/> is written: a node built in place of another
    /// is written where that one was. A rewriter that writes a tree again somewhere else, such as an expansion located
    /// at its call, places it there instead.
    /// </summary>
    protected virtual ISyntax Place(ISyntax rewritten, ISyntax original)
    {
        if (!ReferenceEquals(rewritten, original) && rewritten is Syntax replacement)
        {
            replacement.From(original);
        }

        return rewritten;
    }

    protected virtual ProgramSyntax RewriteProgram(ProgramSyntax node)
    {
        var imports = RewriteList(node.Imports, RewriteNode, out var importsChanged);
        var aliases = RewriteList(node.TypeAliases, RewriteNode, out var aliasesChanged);
        var constants = RewriteList(node.Constants, RewriteNode, out var constantsChanged);
        var enums = RewriteList(node.Enums, RewriteNode, out var enumsChanged);
        var interfaces = RewriteList(node.Interfaces, RewriteNode, out var interfacesChanged);
        var unions = RewriteList(node.Unions, RewriteNode, out var unionsChanged);
        var aggregates = RewriteList(node.Aggregates, RewriteNode, out var classesChanged);
        var structs = RewriteList(node.Structs, RewriteNode, out var structsChanged);
        var declarations = RewriteList(node.TopLevelDeclarations, RewriteNode, out var declarationsChanged);
        var functions = RewriteList(node.Functions, RewriteNode, out var functionsChanged);
        if (!(importsChanged || aliasesChanged || constantsChanged || enumsChanged || interfacesChanged
              || unionsChanged || classesChanged || structsChanged || declarationsChanged || functionsChanged))
        {
            return node;
        }

        return new ProgramSyntax(imports, aliases, constants, enums, interfaces, unions, structs, declarations, functions)
        {
            Declarations = node.Declarations,
            Aggregates = aggregates,
            Skipped = node.Skipped,
            Namespaces = node.Namespaces,
        };
    }

    protected virtual BlockSyntax RewriteBlock(BlockSyntax node)
    {
        var statements = RewriteList(node.Statements, RewriteNode, out var changed);
        return changed ? node.WithStatements(statements) : node;
    }

    protected virtual ImportSyntax RewriteImport(ImportSyntax node) => node;
    protected virtual TypeAliasSyntax RewriteTypeAlias(TypeAliasSyntax node) => node;

    protected virtual ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
    {
        var value = RewriteNode(node.Value);
        return ReferenceEquals(value, node.Value)
            ? node
            : new ConstDeclarationSyntax(node.TypeAnnotation, node.Name, value);
    }

    protected virtual EnumSyntax RewriteEnum(EnumSyntax node)
    {
        var members = RewriteList(node.Members, RewriteNode, out var changed);
        return changed ? new EnumSyntax(node.Name, members) : node;
    }

    protected virtual EnumMemberSyntax RewriteEnumMember(EnumMemberSyntax node)
    {
        var value = RewriteOptional(node.Value, out var changed);
        return changed ? new EnumMemberSyntax(node.Name, value) : node;
    }

    protected virtual InterfaceSyntax RewriteInterface(InterfaceSyntax node)
    {
        var methods = RewriteList(node.Methods, RewriteNode, out var changed);
        return changed ? new InterfaceSyntax(node.Name, node.ComposedInterfaces, methods) : node;
    }

    protected virtual InterfaceMethodSyntax RewriteInterfaceMethod(InterfaceMethodSyntax node)
    {
        var parameters = RewriteList(node.Parameters, RewriteNode, out var changed);
        var body = node.Body is null ? null : RewriteNode(node.Body);
        return changed || !ReferenceEquals(body, node.Body)
            ? new InterfaceMethodSyntax(node.Type, node.Name, parameters, node.IsPure, body, node.IsInline, node.ReturnsRef).Rebuilt(node)
            : node;
    }

    protected virtual UnionSyntax RewriteUnion(UnionSyntax node) => node;

    protected virtual AggregateSyntax RewriteAggregate(AggregateSyntax node)
    {
        var fields = RewriteList(node.Fields, RewriteNode, out var fieldsChanged);
        var constants = RewriteList(node.Constants, RewriteNode, out var constantsChanged);
        var constArrays = RewriteList(node.ConstArrays, RewriteNode, out var constArraysChanged);
        var staticFields = RewriteList(node.StaticFields, RewriteNode, out var staticFieldsChanged);
        var instanceMethods = RewriteList(node.InstanceMethods, RewriteNode, out var instanceChanged);
        var staticMethods = RewriteList(node.StaticMethods, RewriteNode, out var staticChanged);
        return fieldsChanged || constantsChanged || constArraysChanged || staticFieldsChanged || instanceChanged || staticChanged
            ? new AggregateSyntax
            {
                Name = node.Name, DeclarationKind = node.DeclarationKind, Attributes = node.Attributes,
                TypeParameters = node.TypeParameters, Conformances = node.Conformances,
                Fields = fields, Constants = constants, ConstArrays = constArrays, StaticFields = staticFields,
                InstanceMethods = instanceMethods, StaticMethods = staticMethods,
            }.From(node)
            : node;
    }

    protected virtual StructSyntax RewriteStruct(StructSyntax node)
    {
        var fields = RewriteList(node.Fields, RewriteNode, out var changed);
        return changed
            ? new StructSyntax(node.Name, fields, node.Conformances, node.DeclarationKind, node.TypeParameters, node.ExplicitSize)
            : node;
    }

    protected virtual StructFieldSyntax RewriteStructField(StructFieldSyntax node)
    {
        var length = RewriteOptional(node.ArrayLength, out var changed);
        return changed ? node.With(node.Type, length) : node;
    }

    protected virtual ArrayInitializerSyntax RewriteArrayInitializer(ArrayInitializerSyntax node)
    {
        var elements = RewriteList(node.Elements, RewriteNode, out var changed);
        return changed ? new ArrayInitializerSyntax(elements) : node;
    }

    protected virtual StructInitializerSyntax RewriteStructInitializer(StructInitializerSyntax node)
    {
        var fields = RewriteList(node.Fields, RewriteStructFieldInitializer, out var changed);
        return changed ? new StructInitializerSyntax(fields, node.Type) : node;
    }

    protected virtual StructFieldInitializerSyntax RewriteStructFieldInitializer(StructFieldInitializerSyntax node)
    {
        var expression = RewriteNode(node.Expression);
        return ReferenceEquals(expression, node.Expression)
            ? node
            : node.With(expression);
    }

    // Lets a rewriter replace a qualified call with a different expression.
    protected virtual ExpressionSyntax RewriteQualifiedCallExpression(QualifiedCallSyntax node) => RewriteQualifiedCall(node);

    protected virtual QualifiedCallSyntax RewriteQualifiedCall(QualifiedCallSyntax node)
    {
        var receiver = RewriteNode(node.Receiver);
        var parameters = RewriteList(node.Parameters, RewriteNode, out var changed);
        return changed || !ReferenceEquals(receiver, node.Receiver) ? node.With(receiver, parameters) : node;
    }

    // Lets a rewriter replace a call with a different expression.
    protected virtual ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node) => RewriteFunctionCall(node);

    protected virtual FunctionCall RewriteFunctionCall(FunctionCall node)
    {
        var parameters = RewriteList(node.Parameters, RewriteNode, out var changed);
        return changed ? node.WithParameters(parameters) : node;
    }

    protected virtual NamedArgumentSyntax RewriteNamedArgument(NamedArgumentSyntax node)
    {
        var expression = RewriteNode(node.Expression);
        return ReferenceEquals(expression, node.Expression) ? node : new NamedArgumentSyntax(node.Name, expression);
    }

    protected virtual RefArgumentSyntax RewriteRefArgument(RefArgumentSyntax node)
    {
        var target = RewriteNode(node.Target);
        return ReferenceEquals(target, node.Target) ? node : new RefArgumentSyntax(target);
    }

    // Lets a rewriter replace a target with a different kind of target.
    protected virtual LValue RewriteIdentifierTarget(IdentifierLValue node) => RewriteIdentifierLValue(node);

    protected virtual IdentifierLValue RewriteIdentifierLValue(IdentifierLValue node) => node;

    protected virtual PointerDerefLValue RewritePointerDerefLValue(PointerDerefLValue node)
    {
        var expression = RewriteNode(node.Expression);
        return ReferenceEquals(expression, node.Expression) ? node : new PointerDerefLValue(expression);
    }

    // Lets a rewriter replace a call target with the storage it names (#3039).
    protected virtual LValue RewriteCallTarget(CallLValue node)
    {
        var call = RewriteNode(node.Call);
        return ReferenceEquals(call, node.Call) ? node : new CallLValue(call);
    }

    protected virtual IndexLValue RewriteIndexLValue(IndexLValue node)
    {
        var array = RewriteNode(node.Base);
        var index = RewriteNode(node.Index);
        return ReferenceEquals(array, node.Base) && ReferenceEquals(index, node.Index) ? node : node.With(array, index);
    }

    // Lets a rewriter replace a target with a different kind of target.
    protected virtual LValue RewriteMemberAccessTarget(MemberAccessLValue node) => RewriteMemberAccessLValue(node);

    protected virtual MemberAccessLValue RewriteMemberAccessLValue(MemberAccessLValue node)
    {
        var memberAccess = RewriteNode(node.MemberAccess);
        return ReferenceEquals(memberAccess, node.MemberAccess) ? node : new MemberAccessLValue(memberAccess);
    }

    protected virtual AssignmentSyntax RewriteAssignment(AssignmentSyntax node)
    {
        var left = RewriteNode(node.Left);
        var right = RewriteNode(node.Right);
        return ReferenceEquals(left, node.Left) && ReferenceEquals(right, node.Right)
            ? node
            : new AssignmentSyntax(left, node.OperatorSymbol, right);
    }

    protected virtual PostfixMutationSyntax RewritePostfixMutation(PostfixMutationSyntax node)
    {
        var target = RewriteNode(node.Target);
        return ReferenceEquals(target, node.Target) ? node : new PostfixMutationSyntax(target, node.OperatorSymbol);
    }

    protected virtual ExpressionStatementSyntax RewriteExpressionStatement(ExpressionStatementSyntax node)
    {
        var expression = RewriteNode(node.Expression);
        return ReferenceEquals(expression, node.Expression) ? node : new ExpressionStatementSyntax(expression);
    }

    protected virtual FunctionSyntax RewriteFunction(FunctionSyntax node)
    {
        var parameters = RewriteList(node.Parameters, RewriteNode, out var parametersChanged);
        var attributes = RewriteList(node.Attributes, RewriteAttribute, out var attributesChanged);
        var block = RewriteNode(node.Block);
        if (!parametersChanged && !attributesChanged && ReferenceEquals(block, node.Block))
        {
            return node;
        }

        return new FunctionSyntax(
            node.Type,
            node.Name,
            parameters,
            block,
            node.IsExpressionBodied,
            node.IsInline,
            node.IsPure,
            node.IsExtern,
            attributes,
            node.IsCompilerGenerated,
            node.TypeParameters,
            node.ReturnsRef).Rebuilt(node);
    }

    protected virtual AttributeSyntax RewriteAttribute(AttributeSyntax node)
    {
        var arguments = RewriteList(node.Arguments, RewriteNode, out var changed);
        return changed ? new AttributeSyntax(node.Name, arguments) : node;
    }

    protected virtual ConstantSyntax RewriteConstant(ConstantSyntax node) => node;

    protected virtual DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
    {
        var length = RewriteOptional(node.ArrayLength, out var lengthChanged);
        var initialization = RewriteOptional(node.Initialization, out var initializationChanged);
        return lengthChanged || initializationChanged
            ? node.With(arrayLength: length, initialization: initialization)
            : node;
    }

    protected virtual ParameterSyntax RewriteParameter(ParameterSyntax node)
    {
        var attributes = RewriteList(node.Attributes, RewriteAttribute, out var attributesChanged);
        var arrayLength = RewriteOptional(node.ArrayLength, out var lengthChanged);
        var defaultValue = RewriteOptional(node.DefaultValue, out var defaultChanged);
        if (!attributesChanged && !lengthChanged && !defaultChanged)
        {
            return node;
        }

        return new ParameterSyntax(node.Type, node.Name, defaultValue, node.IsReceiver, node.IsRef, node.IsImplicitReceiver)
        {
            ArrayLength = arrayLength,
            Attributes = attributes,
            ResultOf = node.ResultOf,
            IsCompileTime = node.IsCompileTime,
        }.From(node);
    }

    protected virtual ReturnSyntax RewriteReturn(ReturnSyntax node)
    {
        var expression = RewriteOptional(node.Expression, out var changed);
        return changed ? new ReturnSyntax(expression) : node;
    }

    protected virtual ExpressionSyntax RewriteIdentifierValue(IdentifierSyntax node) => RewriteIdentifier(node);

    protected virtual IdentifierSyntax RewriteIdentifier(IdentifierSyntax node) => node;

    // Lets a rewriter replace a member access with a different expression.
    protected virtual ExpressionSyntax RewriteMemberAccessValue(MemberAccessSyntax node) => RewriteMemberAccess(node);

    protected virtual MemberAccessSyntax RewriteMemberAccess(MemberAccessSyntax node)
    {
        var target = RewriteNode(node.Target);
        return ReferenceEquals(target, node.Target) ? node : node.With(target).From(node);
    }

    protected virtual ExpressionSyntax RewriteIndexExpressionValue(IndexExpressionSyntax node) => RewriteIndexExpression(node);

    protected virtual IndexExpressionSyntax RewriteIndexExpression(IndexExpressionSyntax node)
    {
        var array = RewriteNode(node.Base);
        var index = RewriteNode(node.Index);
        return ReferenceEquals(array, node.Base) && ReferenceEquals(index, node.Index) ? node : node.With(array, index);
    }

    protected virtual SizeOfSyntax RewriteSizeOf(SizeOfSyntax node) => node;
    protected virtual OffsetOfSyntax RewriteOffsetOf(OffsetOfSyntax node) => node;
    protected virtual CountOfSyntax RewriteCountOf(CountOfSyntax node)
    {
        var array = RewriteNode(node.Base);
        return ReferenceEquals(array, node.Base) ? node : new CountOfSyntax(array).Rebuilt(node);
    }

    protected virtual InterpolatedStringSyntax RewriteInterpolatedString(InterpolatedStringSyntax node)
    {
        var parts = RewriteList(node.Parts, part => part.Hole is { } hole && RewriteNode(hole) is var rewritten && !ReferenceEquals(rewritten, hole)
            ? part with { Hole = rewritten }
            : part, out var changed);
        return changed ? new InterpolatedStringSyntax(parts).Rebuilt(node) : node;
    }

    protected virtual CastSyntax RewriteCast(CastSyntax node)
    {
        var expression = RewriteNode(node.Expression);
        return ReferenceEquals(expression, node.Expression) ? node : node.With(expression);
    }

    protected virtual TransientCaptureExpressionSyntax RewriteTransientCaptureExpression(TransientCaptureExpressionSyntax node)
    {
        var captures = RewriteList(node.Captures, RewriteNode, out var capturesChanged);
        var expression = RewriteNode(node.Expression);
        return !capturesChanged && ReferenceEquals(expression, node.Expression)
            ? node
            : new TransientCaptureExpressionSyntax(captures, expression);
    }

    protected virtual BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
    {
        var bindings = RewriteList(node.Bindings, RewriteNode, out var bindingsChanged);
        var expression = RewriteNode(node.Expression);
        return !bindingsChanged && ReferenceEquals(expression, node.Expression)
            ? node
            : new BoundArgumentsExpressionSyntax(bindings, expression);
    }

    // Lets a rewriter replace a unary expression with a different expression.
    protected virtual ExpressionSyntax RewriteUnaryExpressionValue(UnaryExpressionSyntax node) => RewriteUnaryExpression(node);

    protected virtual UnaryExpressionSyntax RewriteUnaryExpression(UnaryExpressionSyntax node)
    {
        var operand = RewriteNode(node.Operand);
        return ReferenceEquals(operand, node.Operand) ? node : new UnaryExpressionSyntax(node.OperatorSymbol, operand);
    }

    // Lets a rewriter replace a binary expression with a different expression.
    protected virtual ExpressionSyntax RewriteBinaryExpressionValue(BinaryExpressionSyntax node) => RewriteBinaryExpression(node);

    protected virtual BinaryExpressionSyntax RewriteBinaryExpression(BinaryExpressionSyntax node)
    {
        var left = RewriteNode(node.Left);
        var right = RewriteNode(node.Right);
        return ReferenceEquals(left, node.Left) && ReferenceEquals(right, node.Right)
            ? node
            : node.With(left, right);
    }

    // Lets a rewriter replace a conditional expression with a different expression.
    protected virtual ExpressionSyntax RewriteConditionalExpressionValue(ConditionalExpressionSyntax node) => RewriteConditionalExpression(node);

    protected virtual ConditionalExpressionSyntax RewriteConditionalExpression(ConditionalExpressionSyntax node)
    {
        var condition = RewriteNode(node.Condition);
        var whenTrue = RewriteNode(node.WhenTrue);
        var whenFalse = RewriteNode(node.WhenFalse);
        return ReferenceEquals(condition, node.Condition)
               && ReferenceEquals(whenTrue, node.WhenTrue)
               && ReferenceEquals(whenFalse, node.WhenFalse)
            ? node
            : node.With(condition, whenTrue, whenFalse);
    }

    // Lets a rewriter replace a switch expression with a different expression.
    protected virtual ExpressionSyntax RewriteSwitchExpressionValue(SwitchExpressionSyntax node) => RewriteSwitchExpression(node);

    protected virtual SwitchExpressionSyntax RewriteSwitchExpression(SwitchExpressionSyntax node)
    {
        var subject = RewriteNode(node.Subject);
        var arms = RewriteList(node.Arms, RewriteSwitchExpressionArm, out var armsChanged);
        var defaultValue = RewriteOptional(node.DefaultValue, out var defaultChanged);
        return ReferenceEquals(subject, node.Subject) && !armsChanged && !defaultChanged
            ? node
            : node.With(subject, arms, defaultValue);
    }

    protected virtual SwitchExpressionArmSyntax RewriteSwitchExpressionArm(SwitchExpressionArmSyntax node)
    {
        var patterns = RewriteList(node.Patterns, RewriteSwitchCasePattern, out var patternsChanged);
        var value = RewriteNode(node.Value);
        return !patternsChanged && ReferenceEquals(value, node.Value)
            ? node
            : node.With(patterns, value);
    }

    protected virtual IfElseSyntax RewriteIfElse(IfElseSyntax node)
    {
        var condition = RewriteNode(node.Condition);
        var thenBlock = RewriteNode(node.ThenBlock);
        var elseBlock = RewriteOptional(node.ElseBlock, out var elseChanged);
        return ReferenceEquals(condition, node.Condition) && ReferenceEquals(thenBlock, node.ThenBlock) && !elseChanged
            ? node
            : new IfElseSyntax(condition, thenBlock, elseBlock);
    }

    protected virtual WhileSyntax RewriteWhile(WhileSyntax node)
    {
        var condition = RewriteNode(node.Condition);
        var body = RewriteNode(node.Body);
        return ReferenceEquals(condition, node.Condition) && ReferenceEquals(body, node.Body)
            ? node
            : new WhileSyntax(condition, body);
    }

    protected virtual DoWhileSyntax RewriteDoWhile(DoWhileSyntax node)
    {
        var body = RewriteNode(node.Body);
        var condition = RewriteNode(node.Condition);
        return ReferenceEquals(body, node.Body) && ReferenceEquals(condition, node.Condition)
            ? node
            : new DoWhileSyntax(body, condition);
    }

    protected virtual RangeForSyntax RewriteRangeFor(RangeForSyntax node)
    {
        var start = RewriteNode(node.Start);
        var end = RewriteNode(node.End);
        var body = RewriteNode(node.Body);
        return ReferenceEquals(start, node.Start) && ReferenceEquals(end, node.End) && ReferenceEquals(body, node.Body)
            ? node
            : node.With(start: start, end: end, body: body);
    }

    protected virtual ForSyntax RewriteFor(ForSyntax node)
    {
        var initializer = RewriteOptional(node.Initializer, out var initializerChanged);
        var condition = RewriteOptional(node.Condition, out var conditionChanged);
        var increment = RewriteOptional(node.Increment, out var incrementChanged);
        var body = RewriteNode(node.Body);
        return !initializerChanged && !conditionChanged && !incrementChanged && ReferenceEquals(body, node.Body)
            ? node
            : new ForSyntax(initializer, condition, increment, body);
    }

    protected virtual SwitchSyntax RewriteSwitch(SwitchSyntax node)
    {
        var subject = RewriteNode(node.Subject);
        var cases = RewriteList(node.Cases, RewriteNode, out var casesChanged);
        var defaultBlock = RewriteOptional(node.DefaultBlock, out var defaultChanged);
        return ReferenceEquals(subject, node.Subject) && !casesChanged && !defaultChanged
            ? node
            : new SwitchSyntax(subject, cases, defaultBlock);
    }

    protected virtual SwitchCaseSyntax RewriteSwitchCase(SwitchCaseSyntax node)
    {
        var patterns = RewriteList(node.Patterns, RewriteSwitchCasePattern, out var patternsChanged);
        var block = RewriteNode(node.Block);
        return !patternsChanged && ReferenceEquals(block, node.Block)
            ? node
            : new SwitchCaseSyntax(patterns, block);
    }

    protected virtual SwitchCasePatternSyntax RewriteSwitchCasePattern(SwitchCasePatternSyntax node)
    {
        if (node.TypePattern.HasValue)
        {
            return node;
        }

        var start = RewriteNode(node.Start);
        var end = RewriteOptional(node.End, out var endChanged);
        if (ReferenceEquals(start, node.Start) && !endChanged)
        {
            return node;
        }

        return end.HasValue ? new SwitchCasePatternSyntax(start, end.Value) : new SwitchCasePatternSyntax(start);
    }

    protected virtual BreakSyntax RewriteBreak(BreakSyntax node) => node;
    protected virtual TransientReleaseSyntax RewriteTransientRelease(TransientReleaseSyntax node) => node;
    protected virtual ContinueSyntax RewriteContinue(ContinueSyntax node) => node;

    private T RewriteNode<T>(T node) where T : ISyntax => (T)Rewrite(node);

    private Maybe<T> RewriteOptional<T>(Maybe<T> node, out bool changed) where T : ISyntax
    {
        if (node.HasNoValue)
        {
            changed = false;
            return node;
        }

        var rewritten = RewriteNode(node.Value);
        changed = !ReferenceEquals(rewritten, node.Value);
        return changed ? Maybe.From(rewritten) : node;
    }

    private static List<T> RewriteList<T>(
        IEnumerable<T> nodes,
        Func<T, T> rewrite,
        out bool changed)
        where T : class
    {
        changed = false;
        var result = new List<T>();
        foreach (var node in nodes)
        {
            var rewritten = rewrite(node);
            changed |= !ReferenceEquals(rewritten, node);
            result.Add(rewritten);
        }

        return result;
    }
}
