using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Materializes a closed union's static-interface surface as ordinary receiver helpers.
/// Fixed-union lowering subsequently erases each exhaustive type switch to tag branches. A <c>ref</c> requirement has no
/// projection: each case keeps the storage it returns at a place of its own, so the union has no one storage to name
/// (#3039); a call of it on the union is the static interface lowering's error.
/// It records what it generates as the bind's terms give it (#2853): each projection as the union's function of the
/// interface member the bind declares (<see cref="NameBinding.MethodsNamed"/> on the union's type), and each case call it
/// writes as a call of that member, which the lowering resolves for the case's type as any call of an interface member.
/// </summary>
internal static class UnionInterfaceProjectionLowerer
{
    /// <param name="Members">Each projection by the bound declaration of the member it projects and its union's type.</param>
    /// <param name="CaseCalls">The member each generated case call names, by the call.</param>
    public sealed record Projections(
        ProgramSyntax Program,
        IReadOnlyDictionary<(Syntax Member, string Union), FunctionSyntax> Members,
        IReadOnlyDictionary<Syntax, InterfaceMethodSyntax> CaseCalls);

    public static Projections AddOrThrow(ProgramSyntax program, StaticInterfaceCatalog catalog, NameBinding binding, LoweredTypes types)
    {
        var projections = new List<FunctionSyntax>();
        var members = new Dictionary<(Syntax Member, string Union), FunctionSyntax>();
        var caseCalls = new Dictionary<Syntax, InterfaceMethodSyntax>(ReferenceEqualityComparer.Instance);
        var writtenNames = StaticMethodSpellings.WrittenNames(program.Declarations);
        foreach (var union in program.Unions.Where(union => union.Conformances.Count > 0))
        {
            foreach (var item in catalog.RequirementsForUnion(union.Name).Where(item => !item.Requirement.ReturnsRef))
            {
                var requirement = item.Requirement;
                if (program.Functions.FirstOrDefault(function =>
                        ReceiverMethodIdentity.Of(function, writtenNames) == new ReceiverMethodIdentity(union.Name, requirement.Name)) is { } authored)
                {
                    throw Diagnostics.Error(
                        authored.Span,
                        DiagnosticCodes.UnionProjectionViolation,
                        $"Union '{union.Name}' projected member '{requirement.Name}' conflicts with an authored receiver method; union interface members are generated exhaustively from their cases.");
                }

                var member = MemberOf(binding, types.Of(union.Name), requirement.Name);
                var projection = CreateProjection(union, requirement, call => caseCalls.Add(call, member));
                members.Add((member, union.Name), projection);
                projections.Add(projection);
            }
        }

        return new Projections(
            projections.Count == 0 ? program : program.With(functions: program.Functions.Concat(projections).ToList()),
            members,
            caseCalls);
    }

    // The interface member of the name a value of the union's type reaches, as the bind declares it, past the receiver
    // templates over a type parameter that the union's constraints meet (LoweredCallees.Implementing).
    private static InterfaceMethodSyntax MemberOf(NameBinding binding, ResolvedType union, string name) =>
        union.Symbol is { } type
        && binding.MethodsNamed(type, name, node => LoweredCallees.Implementing(binding, node)) is [var symbol]
        && symbol.Declarations is [{ Node: InterfaceMethodSyntax member }]
            ? member
            : throw new InternalCompilerError($"The bind declares no one interface member '{name}' of union '{union.Name}'.");

    private static FunctionSyntax CreateProjection(
        UnionSyntax union,
        StaticInterfaceRequirement requirement,
        Action<Syntax> generated)
    {
        var receiverName = "$__rs_union_receiver";
        var parameters = new List<ParameterSyntax>
        {
            new(union.Name, receiverName, Maybe<ExpressionSyntax>.None, isReceiver: true),
        };
        parameters.AddRange(requirement.Parameters.Select(parameter => new ParameterSyntax(
            parameter.Type,
            parameter.Name,
            Maybe<ExpressionSyntax>.None,
            isReceiver: false,
            isRef: parameter.IsRef)
        {
            ArrayLength = parameter.ArrayLength,
        }));

        var subject = new IdentifierSyntax(receiverName);
        var arguments = requirement.Parameters.Select(parameter =>
            parameter.IsRef
                ? (ExpressionSyntax)new RefArgumentSyntax(new IdentifierSyntax(parameter.Name))
                : new IdentifierSyntax(parameter.Name)).ToList();

        QualifiedCallSyntax CaseCall(string designation)
        {
            var call = new QualifiedCallSyntax(new IdentifierSyntax(designation), requirement.Name, arguments);
            generated(call);
            return call;
        }

        BlockSyntax body;
        if (requirement.Type == "void")
        {
            var cases = union.CaseTypes.Select((caseType, ordinal) =>
            {
                var designation = $"$__rs_union_case_{ordinal}";
                return new SwitchCaseSyntax(
                    [new SwitchCasePatternSyntax(caseType, designation)],
                    new BlockSyntax([
                        new ExpressionStatementSyntax(CaseCall(designation)),
                    ]));
            }).ToList();
            body = new BlockSyntax([
                new SwitchSyntax(subject, cases, Maybe<BlockSyntax>.None),
            ]);
        }
        else
        {
            var arms = union.CaseTypes.Select((caseType, ordinal) =>
            {
                var designation = $"$__rs_union_case_{ordinal}";
                return new SwitchExpressionArmSyntax(
                    [new SwitchCasePatternSyntax(caseType, designation)],
                    CaseCall(designation));
            }).ToList();
            body = new BlockSyntax([
                new ReturnSyntax(Maybe.From<ExpressionSyntax>(
                    new SwitchExpressionSyntax(subject, arms, Maybe<ExpressionSyntax>.None))),
            ]);
        }

        return new FunctionSyntax(
            requirement.Type,
            requirement.Name,
            parameters,
            body,
            isExpressionBodied: requirement.Type != "void",
            isInline: false,
            isPure: requirement.IsPure,
            isCompilerGenerated: true).From(union);
    }
}
