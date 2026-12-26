using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Parser;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    internal void LoadByteArgument(ExpressionSyntax expression)
    {
        if (expression is EvaluatedArgument argument)
        {
            builder.LoadA(VariableAddress(argument.Location));
        }
        else if (Operands.TryConstant(expression, out var number))
        {
            builder.LoadAImmediate(number & 255);
        }
        else
        {
            throw new InternalCompilerError("Expected an evaluated byte argument.");
        }
    }

    internal void LoadWordArgument(ExpressionSyntax expression)
    {
        if (expression is EvaluatedArgument argument)
        {
            EmitSdkWordExpressionToDe(argument.Word);
        }
        else if (Operands.TryConstant(expression, out var number))
        {
            builder.LoadDe(unchecked((ushort)number));
        }
        else
        {
            throw new InternalCompilerError("Expected an evaluated word argument.");
        }
    }

    internal ushort VariableAddress(SdkStorageLocation location) => EmitAddress(
        location is ArgumentStorage argument ? argument.Address : locals.Declarations.ResolveSdkStorage(location).Address);

    /// <summary>Where the bytes of the storage a value names lie (<see cref="LocalDeclarations.StorageRuns"/>).</summary>
    internal IReadOnlyList<(int Address, int Length)> StorageRuns(RetroSharp.Parser.ExpressionSyntax storage, string type) =>
        locals.Declarations.StorageRuns(storage, type);

    private string VariableStorageType(SdkStorageLocation location) =>
        location is ArgumentStorage argument ? argument.Type : locals.Declarations.ResolveSdkStorage(location).Type;

    /// <summary>Whether the storage <paramref name="location"/> names holds a word.</summary>
    internal bool IsSdkWordStorage(SdkStorageLocation location) => RetroSharp.Sdk.LocalStorageTypes.IsWordBackedType(VariableStorageType(location));
}
