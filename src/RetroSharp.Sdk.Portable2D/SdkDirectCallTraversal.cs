namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The calls setup position reaches from a block, in order, through blocks, scopes, the arm a constant condition takes
/// (#2391) and statement helpers' expansions: each a call of a resource declaration or of a function no declaration
/// names. A print's call, met inside the call that passes its text (<see cref="TextSinkCallSyntax"/>), comes with what it
/// prints (<see cref="SdkTextPrint"/>, #3404). Without <paramref name="texts"/>, as when a text's own calls are read,
/// the calls that pass text inside the root are left out and a print comes without what it prints. Each call comes
/// with its site (<see cref="Sdk2DCallSite"/>), the statement helpers expanded around it as a target expands them.
/// </summary>
internal static class SdkDirectCallTraversal
{
    internal static IEnumerable<(FunctionCall Call, SdkResourceDeclarationDescriptor? Resource, SdkTextPrint? Print, Sdk2DCallSite Site)> Enumerate(
        BlockSyntax root,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources,
        bool texts = true)
    {
        return EnumerateCore(
            root,
            functions,
            resources,
            [],
            new Sdk2DCallSites(),
            null,
            texts);
    }

    private static IEnumerable<(FunctionCall Call, SdkResourceDeclarationDescriptor? Resource, SdkTextPrint? Print, Sdk2DCallSite Site)> EnumerateCore(
        BlockSyntax block,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources,
        HashSet<string> callStack,
        Sdk2DCallSites sites,
        TextSinkCallSyntax? text,
        bool texts)
    {
        foreach (var statement in block.Statements.Where(statement => texts || statement is not TextSinkCallSyntax))
        {
            var nestedBlock = statement switch
            {
                BlockSyntax lexicalBlock => lexicalBlock,
                IfElseSyntax branch when LanguageFrontend.ConstantCondition(branch.Condition) is { } taken => taken ? branch.ThenBlock : branch.ElseBlock.GetValueOrDefault(),
                _ => null,
            };
            if (nestedBlock is not null)
            {
                foreach (var item in EnumerateCore(
                             nestedBlock,
                             functions,
                             resources,
                             callStack,
                             sites,
                             statement as TextSinkCallSyntax ?? text,
                             texts))
                {
                    yield return item;
                }

                continue;
            }

            if (statement is not ExpressionStatementSyntax { Expression: FunctionCall call })
            {
                continue;
            }

            if (functions.TryGetValue(call.Name, out var function)
                && SdkResourceDeclarationResolver.TryResolve(function, out var descriptor, resources))
            {
                yield return (call, descriptor, texts && SdkTextPrint.IsPrint(call, functions, resources) ? SdkTextPrint.Read(text, call, functions, resources) : null, sites.Of(call));
                continue;
            }

            if (function is null)
            {
                yield return (call, null, null, sites.Of(call));
                continue;
            }

            if (function.IsExtern)
            {
                continue;
            }

            // The resource binder walks the program before the language frontend refuses recursion, so a recursive
            // call is skipped here rather than walked forever.
            if (!callStack.Add(function.Name))
            {
                continue;
            }

            sites.EnterExpandedCall(call);
            try
            {
                foreach (var item in EnumerateCore(
                             LanguageFrontend.ExpandStatementHelper(function, call, functions: functions),
                             functions,
                             resources,
                             callStack,
                             sites,
                             text,
                             texts))
                {
                    yield return item;
                }
            }
            finally
            {
                sites.Leave();
                callStack.Remove(function.Name);
            }
        }
    }
}
