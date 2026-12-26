namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The bodies a target emits once and calls (<see cref="LanguageFrontend.SharedBodies"/>, #3485), with what only the SDK knows
/// about a function kept out: a function that draws sprites, one that writes the tilemap, one with no run-time work,
/// one a parameter of which an SDK operation reads at compile time and one whose value a table in ROM gives stay
/// expanded at each call, each with its reason.
/// </summary>
public static class SdkSharedBodies
{
    public const string DrawsSprites = "it draws sprites, and each draw owns the sprites it reserves";
    public const string WritesTilemap = "it writes the tilemap, which a call in setup position does before the screen is on";
    public const string NoRuntimeWork = "it has no run-time work";
    public const string ReadFromRomTable = "its value is read from a table in ROM, which stands for its body";

    /// <summary>The reason of a function whose <paramref name="parameters"/> reach an operand an SDK operation reads at compile time.</summary>
    public static string ReadsAtCompileTime(IEnumerable<string> parameters) =>
        $"an SDK operation reads at compile time what each call gives for {string.Join(", ", parameters.Order(StringComparer.Ordinal).Select(name => $"'{name}'"))}";

    /// <summary>
    /// What a target takes of the decision for the program it compiles: the bodies it emits once and the calls that
    /// enter them, and the choice for each body of a function the program would emit two copies or more of, the
    /// function and its storage named as their author spells them, for the build report
    /// (<see cref="SharedBodyCompilation.ReportSection"/>). <paramref name="romTables"/> are the functions whose calls the target reads from
    /// a table in ROM (<see cref="CompilerGeneratedRomTable"/>).
    /// </summary>
    internal static (SharedBodyPlan Plan, IReadOnlyList<SharedBodyChoice> Report) Plan(
        SdkProgramIndex program,
        Target2DCapabilities capabilities,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        SharedBodyCosts prices,
        SharedBodyRoom room,
        IEnumerable<string> romTables, int minimumSaving)
    {
        var options = new Sdk2DCollectionOptions(targetIntrinsics, resourceDeclarations) { Declarations = program.Declarations };
        var plan = Decide(program.Main!.Block, program.Functions, capabilities, options, prices, room, romTables, minimumSaving);
        var spell = LanguageFrontend.FunctionSpelling(program.Functions.Values, program.Structs.Values, program.Declarations);
        var spellVariable = LanguageFrontend.VariableSpelling(program.Functions.Values, program.Structs.Values, program.Declarations);
        return (plan, plan.Choices
            .Select(choice => choice with
            {
                Function = spell(choice.Function),
                Storage = choice.Storage?.Select(spellVariable).ToList(),
            })
            .ToList());
    }

    /// <summary>
    /// Functions a target can emit once as a shared body: the decision at zero call-cycle penalty and full room, an
    /// upper bound over every target's choice (#2880, #3486).
    /// </summary>
    internal static IReadOnlySet<string> MayShare(
        ProgramFunctions functions,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        var (expanded, externBytes) = BasePolicy(functions, targetIntrinsics, resourceDeclarations, []);
        return LanguageFrontend.SharedBodies(functions, expanded, new(0), SharedBodyRoom.All, externBytes)
            .Bodies.Select(body => body.Function.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    // The decision, with the SDK's reasons.
    private static SharedBodyPlan Decide(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options,
        SharedBodyCosts prices,
        SharedBodyRoom room,
        IEnumerable<string> romTables, int minimumSaving)
    {
        var (expanded, externBytes) = BasePolicy(functions, options.TargetIntrinsics, options.ResourceDeclarations, romTables);

        // Which bodies draw is read from the streams of the functions chosen so far; keeping one expanded gives the
        // functions it calls its copies, which can share them in turn, so the choice is taken again until none draws.
        while (true)
        {
            var plan = LanguageFrontend.SharedBodies(functions, expanded, prices, room, externBytes, minimumSaving);
            var drawing = SpriteDrawers(mainBlock, functions, plan, capabilities, options);
            if (drawing.Count == 0)
            {
                return plan;
            }

            foreach (var name in drawing)
            {
                expanded[name] = DrawsSprites;
            }
        }
    }

    // The target-independent expansion reasons and target-supplied inline intrinsic byte estimates shared by Decide
    // and MayShare.
    private static (Dictionary<string, string> Expanded, Func<FunctionSyntax, int> ExternBytes) BasePolicy(
        ProgramFunctions functions,
        TargetIntrinsicCatalog? targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IEnumerable<string> romTables)
    {
        var expanded = new Dictionary<string, string>(StringComparer.Ordinal);

        // A call of such a function is a read of its table, never a call of a body.
        foreach (var name in romTables)
        {
            expanded[name] = ReadFromRomTable;
        }

        foreach (var name in TilemapWriters(functions, resourceDeclarations))
        {
            expanded[name] = WritesTilemap;
        }

        // A shared body reads its parameters from their slots, so a function a parameter of which is decided at compile
        // time, as one that reaches an operand an SDK operation reads so, stays expanded, and each call gives the operand
        // its constant (#3760). It is a reason before the first choice: the sprite draws below are found by collecting
        // the chosen bodies' operations, which refuses such a body.
        foreach (var function in functions.Values.Where(function => function.Parameters.Any(parameter => parameter.IsCompileTime)))
        {
            expanded.TryAdd(function.Name, ReadsAtCompileTime(function.Parameters.Where(parameter => parameter.IsCompileTime).Select(parameter => parameter.Name)));
        }

        foreach (var function in functions.Values.Where(function => function is { Type: "void", IsExtern: false }))
        {
            if (!HasRuntimeWork(function.Block, functions, resourceDeclarations))
            {
                expanded.TryAdd(function.Name, NoRuntimeWork);
            }
        }

        // Inline byte estimates for target intrinsics and machine-extension operations emitted inline at each call site (#3486).
        Func<FunctionSyntax, int> externBytes = targetIntrinsics is { } intrinsics
            ? function => TargetIntrinsicResolver.TryResolve(function, intrinsics, out var descriptor, out _)
                ? descriptor.InlineBytes
                : 0
            : _ => 0;

        return (expanded, externBytes);
    }

    // The functions that set or fill tilemap cells, directly or through another function. A shared body is never in
    // setup position, so such a function stays expanded and its writes keep the position of the call.
    private static HashSet<string> TilemapWriters(
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations) =>
        CompiledCodeWalker.Callers(
            functions.Values,
            call => SdkRuntimeTilemapSets.IsTilemapWrite(call, functions, resourceDeclarations)
                || SdkTextPrint.PartOf(call, functions, resourceDeclarations) is not null);

    // Each emitted sprite draw owns the sprites it reserves, so a body emitted once would make every call draw into
    // the same ones and show only the last (#1293): the functions a shared body of which draws, directly or through
    // another.
    private static HashSet<string> SpriteDrawers(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        SharedBodyPlan shared,
        Target2DCapabilities capabilities,
        Sdk2DCollectionOptions options)
    {
        var drawing = new HashSet<string>(StringComparer.Ordinal);
        if (shared.Bodies.Count == 0)
        {
            return drawing;
        }

        var streams = Portable2DAnalysis.CollectSubroutineStreams(mainBlock, functions, capabilities, shared, options);
        bool grew;
        do
        {
            grew = false;
            foreach (var (name, items) in streams)
            {
                if (!drawing.Contains(name)
                    && items.Any(item => item switch
                    {
                        SpriteStreamItem.Op => true,
                        SpriteStreamItem.CallSubroutine call => drawing.Contains(call.Name),
                        _ => false,
                    }))
                {
                    grew |= drawing.Add(name);
                }
            }
        }
        while (grew);

        return shared.Bodies.Where(body => drawing.Contains(body.Name)).Select(body => body.Function.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static bool HasRuntimeWork(
        BlockSyntax block,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        return block.Statements.Any(statement => HasRuntimeWork(statement, functions, resourceDeclarations));
    }

    private static bool HasRuntimeWork(
        StatementSyntax statement,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        return statement switch
        {
            BlockSyntax nestedBlock => HasRuntimeWork(nestedBlock, functions, resourceDeclarations),
            DeclarationSyntax => true,
            ExpressionStatementSyntax { Expression: AssignmentSyntax } => true,
            ExpressionStatementSyntax { Expression: FunctionCall call } => HasRuntimeCall(call, functions, resourceDeclarations),
            WhileSyntax loop => HasRuntimeWork(loop.Body, functions, resourceDeclarations),
            DoWhileSyntax loop => HasRuntimeWork(loop.Body, functions, resourceDeclarations),
            RangeForSyntax loop => HasRuntimeWork(loop.Body, functions, resourceDeclarations),
            ForSyntax loop => HasRuntimeWork(loop.Body, functions, resourceDeclarations),
            IfElseSyntax branch => HasRuntimeWork(branch.ThenBlock, functions, resourceDeclarations)
                                   || (branch.ElseBlock.HasValue && HasRuntimeWork(branch.ElseBlock.Value, functions, resourceDeclarations)),
            SwitchSyntax switchSyntax => switchSyntax.Cases.Any(switchCase => HasRuntimeWork(switchCase.Block, functions, resourceDeclarations))
                                         || (switchSyntax.DefaultBlock.HasValue && HasRuntimeWork(switchSyntax.DefaultBlock.Value, functions, resourceDeclarations)),
            ReturnSyntax { Expression.HasValue: true } => true,
            _ => false,
        };
    }

    private static bool HasRuntimeCall(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        if (!functions.TryGetValue(call.Name, out var function))
        {
            return true;
        }

        return !SdkResourceDeclarationResolver.TryResolve(function, out _, resourceDeclarations)
               && (function.IsExtern || HasRuntimeWork(function.Block, functions, resourceDeclarations));
    }
}
