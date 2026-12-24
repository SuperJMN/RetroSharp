using RetroSharp.Parser;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    /// <summary>
    /// Classifies one call's arguments for future ABI budgeting: compile-time shape/resource
    /// operands are counted separately from runtime bytes, and aggregates (receivers, struct and
    /// class instances) are counted without a byte claim because no NES user-function ABI exists yet
    /// to decide whether they would be copied or addressed.
    /// </summary>
    private NesUserFunctionArguments ClassifyCallArguments(FunctionSyntax function, FunctionCall call)
    {
        if (!LanguageFrontend.TryBindHelperArguments(function, call, out var bound, out _))
        {
            // Emission binds the same arguments and owns the diagnostic; accounting stays silent.
            return NesUserFunctionArguments.None;
        }

        var runtimeBytes = 0;
        var referenceArguments = 0;
        var compileTimeOperands = 0;
        foreach (var parameter in function.Parameters)
        {
            if (!bound.TryGetValue(parameter.Name, out var argument))
            {
                continue;
            }

            if (IsAggregateParameter(parameter))
            {
                referenceArguments++;
                continue;
            }

            if (parameter.IsCompileTime || operands.TryConstant(argument, out _))
            {
                compileTimeOperands++;
                continue;
            }

            runtimeBytes += ArgumentStorageSize(parameter.Type);
        }

        return new NesUserFunctionArguments(runtimeBytes, referenceArguments, compileTimeOperands);
    }

    private bool IsAggregateParameter(ParameterSyntax parameter) =>
        parameter.IsReceiver || parameter.ArrayLength.HasValue ||
        !(IsByteBackedLocalType(parameter.Type, program.Enums) || IsPointerType(parameter.Type));

    private static bool IsPointerType(string type) =>
        type.StartsWith("ptr<", StringComparison.Ordinal) && type.EndsWith('>');

    private static int ArgumentStorageSize(string type) => IsPointerType(type) || IsWordBackedType(type) ? 2 : 1;
}
