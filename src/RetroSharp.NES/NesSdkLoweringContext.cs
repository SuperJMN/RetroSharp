namespace RetroSharp.NES;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed class NesSdkLoweringContext(
    Action<ExpressionSyntax> emitExpressionToA,
    TryNesSourceConstant trySourceConstant,
    Func<SdkStorageLocation, string> variableStorageType,
    Func<SdkStorageLocation, ushort> variableAddress,
    Action<string, SdkByteExpression> emitRuntimeMemberIndexToX)
{
    public void EmitExpressionToA(ExpressionSyntax expression) => emitExpressionToA(expression);

    public bool TrySourceConstant(ExpressionSyntax expression, out int value) =>
        trySourceConstant(expression, out value);

    public string VariableStorageType(SdkStorageLocation location) => variableStorageType(location);

    public ushort VariableAddress(SdkStorageLocation location) => variableAddress(location);

    public void EmitRuntimeMemberIndexToX(string baseName, SdkByteExpression index) =>
        emitRuntimeMemberIndexToX(baseName, index);
}

internal delegate bool TryNesSourceConstant(ExpressionSyntax expression, out int value);
