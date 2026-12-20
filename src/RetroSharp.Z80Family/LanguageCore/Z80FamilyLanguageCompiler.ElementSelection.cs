using RetroSharp.Parser;
using RetroSharp.Sdk;

namespace RetroSharp.Z80Family;

// A method call on a runtime-indexed element (#1272). LocalDeclarations.EmitElementIndexCapture owns
// the capture rule; this file only decides that an index read in place must be fixed storage outside
// an array.
internal sealed partial class Z80FamilyLanguageCompiler
{
    bool ILocalDeclarationPort.ReadsIndexInPlace(ExpressionSyntax index) =>
        TryIndexStorage(index, out _);
}
