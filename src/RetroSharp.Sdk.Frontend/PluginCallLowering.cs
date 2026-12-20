namespace RetroSharp.Sdk;

using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The host's last call handler, after the library extensions. Plugins that provide their own lowering
/// need only a byte emitter for statements and the target's integer result registers for values.
/// </summary>
public sealed class PluginCallLowering : MachineCallLoweringExtension<FunctionSyntax>
{
    private readonly TargetIntrinsicCatalog catalog;
    private readonly SdkResourceDeclarationRegistry resources;
    private readonly SdkPluginIntegerResultTargetPort integerResult;
    private readonly SdkPluginTargetEmitter? emitter;

    public override string Id => "RetroSharp.Sdk";

    public PluginCallLowering(
        BlockSyntax main,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog,
        SdkResourceDeclarationRegistry resources,
        SdkPluginIntegerResultTargetPort integerResult,
        SdkPluginTargetEmitter? emitter)
    {
        this.catalog = catalog;
        this.resources = resources;
        this.integerResult = integerResult;
        this.emitter = emitter;
        Preflight(main, functions, catalog, resources, integerResult);
    }

    /// <summary>
    /// Checks, before anything is emitted, that each plugin operation the program reaches finds its port and its result
    /// contract.
    /// </summary>
    public static void Preflight(
        BlockSyntax main,
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog,
        SdkResourceDeclarationRegistry resources,
        SdkPluginIntegerResultTargetPort? integerResult = null) => new PreflightWalker(functions, catalog, resources, integerResult ?? new SdkPluginIntegerResultTargetPort()).Visit(main);

    public override bool TryEmitCall(FunctionCall call, FunctionSyntax function)
    {
        var resolved = Resolve(call, function);
        var descriptor = resolved.Descriptor;
        if (descriptor.PluginOperation.CallKind != SdkPluginOperationCallKind.Statement)
        {
            throw new InternalCompilerError($"SDK plugin feature '{descriptor.PluginOperation.OperationId}' cannot be emitted as a statement.");
        }

        // Storage planning resolves operands without running the plugin's byte emitter.
        if (emitter is not null)
        {
            SdkPluginHooks.Contract(SdkPluginHooks.Named(descriptor.PluginId), () =>
                descriptor.PluginTargetLowering.Lower(new SdkPluginTargetLoweringContext(
                    catalog.TargetId, descriptor.PluginOperation, Runtime(resolved), CompileTimeOperands(resolved), emitter)));
        }

        return true;
    }

    public override bool TryEmitValueCall(FunctionCall call, FunctionSyntax function)
    {
        var resolved = Resolve(call, function);
        EmitValue(resolved, catalog.TargetId, integerResult);
        return true;
    }

    public override bool TryEmitWordValueCall(FunctionCall call, FunctionSyntax function) => TryEmitValueCall(call, function);

    private ResolvedTargetIntrinsicCall Resolve(FunctionCall call, FunctionSyntax function)
    {
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, catalog, resourceDeclarations: resources);
        if (resolved.Descriptor.PluginTargetLowering.ByLibraryEmitter)
        {
            throw new InternalCompilerError($"{SdkPluginHooks.Named(resolved.Descriptor.PluginId)} declares that its library's emitter lowers '{resolved.Descriptor.PluginOperation.OperationId}', and no machine extension lowered it.");
        }

        return resolved;
    }

    private static void EmitValue(ResolvedTargetIntrinsicCall call, string targetId, SdkPluginIntegerResultTargetPort integerResult)
    {
        SdkPluginHooks.Contract(SdkPluginHooks.Named(call.Descriptor.PluginId), () =>
        {
            ValidateContract(call.Descriptor, integerResult);
            call.Descriptor.PluginTargetLowering.LowerInteger!(new SdkPluginIntegerLoweringContext(
                targetId, call.Descriptor.PluginOperation, CompileTimeOperands(call), Runtime(call), integerResult));
        });
    }

    private static SdkPluginRuntimeOperand[] Runtime(ResolvedTargetIntrinsicCall call) =>
        call.RuntimeOperands.Select(operand => new SdkPluginRuntimeOperand(operand.Slot)).ToArray();

    private static SdkPluginCompileTimeOperand[] CompileTimeOperands(ResolvedTargetIntrinsicCall call) =>
        call.CompileTimeOperands.Select(operand => SdkPluginAdapter.ToPluginOperand(
            operand.Slot, operand.Role, operand.Identifier, operand.Constant)).ToArray();

    private static void ValidateContract(TargetIntrinsicDescriptor descriptor, SdkPluginIntegerResultTargetPort integerResult)
    {
        var operation = descriptor.PluginOperation;
        if (operation.CallKind != SdkPluginOperationCallKind.Value ||
            operation.ReturnKind is not (SdkPluginReturnKind.Bool or SdkPluginReturnKind.U8 or SdkPluginReturnKind.I16) ||
            operation.RuntimeArity != 0 || descriptor.PluginTargetLowering.LowerInteger is null)
        {
            throw new InternalCompilerError($"SDK plugin feature '{operation.OperationId}' has an unsupported value result contract.");
        }

        integerResult.Require(operation.ReturnKind);
    }

    private sealed class PreflightWalker(
        ProgramFunctions functions,
        TargetIntrinsicCatalog catalog,
        SdkResourceDeclarationRegistry resources,
        SdkPluginIntegerResultTargetPort integerResult) : SyntaxWalker
    {
        private FunctionCall? statementCall;

        private void ValidateHostContract(TargetIntrinsicDescriptor descriptor, bool isStatement)
        {
            var operation = descriptor.PluginOperation;
            if (!isStatement || operation.CallKind == SdkPluginOperationCallKind.Value)
            {
                ValidateContract(descriptor, integerResult);
            }
            else if (operation.ReturnKind != SdkPluginReturnKind.Void || descriptor.PluginTargetLowering.LowerInteger is not null)
            {
                throw new InternalCompilerError($"SDK plugin feature '{operation.OperationId}' has an unsupported statement result contract.");
            }
        }

        protected override void VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            var previous = statementCall;
            statementCall = node.Expression as FunctionCall;
            base.VisitExpressionStatement(node);
            statementCall = previous;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            var isStatement = ReferenceEquals(statementCall, node);
            var previous = statementCall;
            statementCall = null;
            base.VisitFunctionCall(node);
            if (functions.TryGetValue(node.Name, out var function))
            {
                if (function.IsExtern)
                {
                    var descriptor = TargetIntrinsicResolver.Resolve(function, catalog);
                    if (descriptor.IsPluginOperation)
                    {
                        _ = TargetIntrinsicResolver.ResolveCall(function, node, catalog, resourceDeclarations: resources);
                        if (!descriptor.PluginTargetLowering.ByLibraryEmitter)
                        {
                            ValidateHostContract(descriptor, isStatement);
                        }
                    }
                }
                else if (!SdkResourceDeclarationResolver.TryResolve(function, out _, resources))
                {
                    if (isStatement)
                    {
                        Visit(LanguageFrontend.ExpandStatementHelper(function, node, functions: functions));
                    }
                    else
                    {
                        Visit(LanguageFrontend.ExpandValueHelper(function, node, functions));
                    }
                }
            }

            statementCall = previous;
        }
    }
}
