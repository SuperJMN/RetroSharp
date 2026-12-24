using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{

    private bool TryEmitUserFunction(FunctionCall call)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        if (function.IsExtern)
        {
            return false;
        }

        if (program.SharedBodyPlan.Of(function, call) is { } body)
        {
            EmitSharedBodyCall(body, call);

            // The body of a result form left its value in the result's slot (#3825), which the call's local takes.
            if (body.Returned(call) is { } store)
            {
                EmitExpressionStatement(store);
            }

            return true;
        }

        userFunctionCallStack.Add(function.Name);

        try
        {
            scopes.PushInlineScope();
            targetLowering.EnterExpandedCall(call, function);
            EmitBlockWithReturnTarget(
                LanguageFrontend.ExpandStatementHelper(
                    function,
                    call,
                    program.Functions,
                    storageRecorder.Spell),
                $"inline_{function.Name}_return");
            targetLowering.LeaveExpandedCall();
        }
        finally
        {
            scopes.PopScope();
            userFunctionCallStack.Remove(function.Name);
        }

        return true;
    }

    // A call of a body the program shares: each value argument, and the index of each element it gives, computed into
    // its slot, at the slot's type, then the body, which is compiled for the storage the call gives. A slot that a
    // later argument's calls may write again (SharedBody.Arguments) waits on the stack until the last argument is in.
    private void EmitSharedBodyCall(SharedBody body, FunctionCall call)
    {
        var arguments = body.Arguments(call).ToList();
        var kept = new Stack<(string Slot, ushort Address)>();
        var keptSlots = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Count; index++)
        {
            var (slot, type, value, isKept) = arguments[index];
            if (kept.Count > 0 && SharedBody.ReadsAnySlot(value, keptSlots))
            {
                var restored = new List<(string Slot, ushort Address)>(kept.Count);
                while (kept.TryPop(out var saved))
                {
                    PopTemporaryAf();
                    builder.StoreA(saved.Address);
                    restored.Add(saved);
                }

                keptSlots.Clear();
                if (arguments.Skip(index).Any(later => body.CallsBody(later.Value)))
                {
                    for (var r = restored.Count - 1; r >= 0; r--)
                    {
                        builder.LoadA(restored[r].Address);
                        PushTemporaryAf();
                        kept.Push(restored[r]);
                        keptSlots.Add(restored[r].Slot);
                    }
                }
            }

            var address = EnsureParameterSlot(slot, type);
            EmitExpressionToStorage(value, address, type);
            for (var offset = 0; isKept && offset < StorageSize(type); offset++)
            {
                var byteAddress = (ushort)(address + offset);
                builder.LoadA(byteAddress);
                PushTemporaryAf();
                kept.Push((slot, byteAddress));
                keptSlots.Add(slot);
            }
        }

        while (kept.TryPop(out var saved))
        {
            PopTemporaryAf();
            builder.StoreA(saved.Address);
        }

        CallSharedBody(body);
    }

    private void CallSharedBody(SharedBody body)
    {
        localStorage.CallDetachedBody(body.Name);
        builder.CallSubroutine(SdkSubroutineBody.Label(body.Name));
    }

    /// <summary>
    /// Emits, once each, the bodies the program shares (<see cref="Z80FamilyLanguageProgram.SharedBodyPlan"/>), which
    /// every call of them enters: after the main program, each with its storage in place and its value parameters in
    /// their slots.
    /// </summary>
    internal void EmitSubroutines()
    {
        foreach (var body in program.SharedBodyPlan.Bodies)
        {
            var name = body.Name;

            // Every call of the body is emitted by now (SharedBodyPlan.Bodies), so its locals go above the bytes live
            // at each of them and overlap none of a caller's (#1433).
            localStorage.BeginDetachedBody(name);
            builder.BeginOwner(name);
            builder.Label(SdkSubroutineBody.Label(name));
            builder.Unit = $"subroutine '{name}'";

            // What the body emits is attributed to the function, as an expansion is to its helper.
            userFunctionCallStack.Add(body.Function.Name);
            try
            {
                // A scope of its own, as a copy of the function has: two bodies of one function declare the same locals.
                scopes.PushInlineScope();
                var block = body.Expand(storageRecorder.Spell);
                if (!TryCompileValues(block))
                {
                    EmitBlockWithReturnTarget(block, $"subroutine_{name}_return");
                }
                builder.Emit(0xC9); // RET
            }
            finally
            {
                scopes.PopScope();
                userFunctionCallStack.Remove(body.Function.Name);
                localStorage.EndDetachedBody();
            }
        }

        RequireUserRamFits();
    }

    // A call at any depth writes a shared body's parameter slots and reads its result's, so they are declared before
    // anything else, outside every scope, where no other local ever shares their bytes (#1433).
    private void DeclareSubroutineParameterSlots()
    {
        foreach (var body in program.SharedBodyPlan.Bodies)
        {
            foreach (var (slot, type) in body.Variables)
            {
                EnsureParameterSlot(slot, type);
            }
        }
    }

    private ushort EnsureParameterSlot(string name, string type)
    {
        // A slot holds a scalar or an enum (SharedBodies). It is a variable of the program's, whether this compile
        // declares it or a storage plan placed it.
        if (!variables.TryGetValue(name, out var address))
        {
            return EmitAddress(DeclarePinnedVariable(name, type, StorageOrigin.Variable));
        }

        variableOrigins.TryAdd(name, StorageOrigin.Variable);
        return EmitAddress(address);
    }

    private bool TryEmitUserValueFunction(FunctionCall call)
    {
        if (TryEmitGeneratedRomTableLookup(call))
        {
            return true;
        }

        if (!program.Functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        if (function.IsExtern)
        {
            return false;
        }

        if (program.SharedBodyPlan.Of(function, call) is { } body)
        {
            EmitExpressionToA(EmitSharedValueCall(body, call));
            return true;
        }

        userFunctionCallStack.Add(function.Name);

        try
        {
            EmitExpressionToA(LanguageFrontend.ExpandValueHelper(
                function,
                call,
                program.Functions,
                storageRecorder.Spell));
        }
        finally
        {
            userFunctionCallStack.Remove(function.Name);
        }

        return true;
    }

    // A call of the shared body of a function that returns a value (#3819): the call, and the slot the body left
    // the value in, which the expression that held the call is then read as.
    private IdentifierSyntax EmitSharedValueCall(SharedBody body, FunctionCall call)
    {
        EmitSharedBodyCall(body, call);
        return new IdentifierSyntax(body.Result!.Value.Name);
    }

    private bool TryEmitGeneratedRomTableLookup(FunctionCall call)
    {
        if (!program.GeneratedRomTables.TryGetValue(call.Name, out var table))
        {
            return false;
        }

        SdkCallReader.RequireArity(call, 1);
        EmitExpressionToA(call.Parameters.Single());
        ReadTableByte(table.Label);
        return true;
    }

    private void ReadTableByte(string label)
    {
        if (targetLowering.TryEmitPlacedTableByteRead(label))
        {
            return;
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(label);
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

    private bool TryEmitWordValueFunctionToStorage(FunctionCall call, ushort address, string targetType)
    {
        if (!program.Functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        // A table holds bytes: its lookup's body only names the element type.
        if (TryEmitGeneratedRomTableLookup(call))
        {
            builder.StoreA(address);
            EmitHighByteFromLowAToStorage(HighAddress(address), function.Type);
            return true;
        }

        if (function.IsExtern)
        {
            if (!IsWordIntrinsicCall(call) || !targetLowering.TryEmitWordValueCall(call))
            {
                return false;
            }

            builder.StoreHlAbsolute(address);
            return true;
        }

        if (program.SharedBodyPlan.Of(function, call) is { } body)
        {
            EmitWordExpressionToStorage(EmitSharedValueCall(body, call), address, targetType);
            return true;
        }

        userFunctionCallStack.Add(function.Name);

        try
        {
            EmitWordExpressionToStorage(
                LanguageFrontend.ExpandValueHelper(
                    function,
                    call,
                    program.Functions,
                    storageRecorder.Spell),
                address,
                targetType);
        }
        finally
        {
            userFunctionCallStack.Remove(function.Name);
        }

        return true;
    }

    internal void EmitSdkByteExpressionToA(SdkByteExpression expression)
    {
        switch (expression)
        {
            case SdkByteExpression.Constant constant:
                builder.LoadAImmediate(constant.Value);
                break;
            case SdkByteExpression.Variable variable:
                EmitSdkStorageLocationToA(variable.Location);
                break;
            default:
                throw new InternalCompilerError($"Unsupported SDK byte expression '{expression.GetType().Name}'.");
        }
    }

    /// <summary>
    /// DE = the word an SDK expression reads plus <paramref name="offset"/>, without touching WordScratch. A runtime-
    /// indexed word variable computes its element address once and leaves HL at its high byte so an adjacent field
    /// read can reuse HL.
    /// </summary>
    internal void EmitSdkWordExpressionToDe(SdkWordExpression expression, int offset = 0)
    {
        switch (expression)
        {
            case SdkWordExpression.Constant constant:
                builder.LoadDe(unchecked((ushort)(constant.Value + offset)));
                return;
            case SdkWordExpression.Variable variable:
                EmitSdkWordVariableToDe(variable, offset);
                return;
            default:
                throw new InternalCompilerError($"Unsupported SDK word expression '{expression.GetType().Name}'.");
        }
    }

    /// <summary>
    /// HL = the word an SDK expression reads plus <paramref name="offset"/>, without touching WordScratch. When
    /// <paramref name="keepDe"/> is true, DE is preserved across the read and offset addition.
    /// </summary>
    internal void EmitSdkWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false)
    {
        switch (expression)
        {
            case SdkWordExpression.Constant constant:
                builder.LoadHl(unchecked((ushort)(constant.Value + offset)));
                return;
            case SdkWordExpression.Variable variable:
                EmitSdkWordVariableToHl(variable, offset, keepDe);
                return;
            default:
                throw new InternalCompilerError($"Unsupported SDK word expression '{expression.GetType().Name}'.");
        }
    }

    private void EmitSdkWordVariableToDe(SdkWordExpression.Variable variable, int offset)
    {
        var location = variable.Location;
        var isTransient = location is SdkStorageLocation.Local local && transientCaptures.Contains(local.Name);
        if (variable.ByteExtension == SdkWordByteExtension.None
            && !isTransient
            && IsWordBackedType(VariableStorageType(location)))
        {
            if (location.RuntimeAccess is not null)
            {
                EmitRuntimeIndexedMemberAddressToHl(location);
                builder.LoadAFromHlIncrement();
                if (offset != 0)
                {
                    builder.AddAImmediate(offset & 0xFF);
                }

                builder.LoadEFromA();
                builder.LoadAFromHl();
                if (offset != 0)
                {
                    builder.AdcAImmediate((offset >> 8) & 0xFF);
                }

                builder.LoadDFromA();
                return;
            }

            if (offset is >= -MaxStepOffset and <= MaxStepOffset)
            {
                builder.LoadDeAbsolute(VariableAddress(location));
                EmitAddOffsetToDe(offset);
                return;
            }

            builder.LoadA(VariableAddress(location));
            builder.AddAImmediate(offset & 0xFF);
            builder.LoadEFromA();
            builder.LoadA(HighAddress(VariableAddress(location)));
            builder.AdcAImmediate((offset >> 8) & 0xFF);
            builder.LoadDFromA();
            return;
        }

        EmitSdkStorageLocationToA(location);
        if (variable.ByteExtension == SdkWordByteExtension.Sign)
        {
            builder.LoadEFromA();
            builder.AddAFromA();
            builder.Emit(0x9F); // SBC A,A: sign bit into every bit
            builder.LoadDFromA();
            EmitAddOffsetToDe(offset);
            return;
        }

        if (offset == 0)
        {
            builder.LoadEFromA();
            builder.LoadDImmediate(0);
            return;
        }

        builder.AddAImmediate(offset & 0xFF);
        builder.LoadEFromA();
        builder.LoadAImmediate(0);
        builder.AdcAImmediate((offset >> 8) & 0xFF);
        builder.LoadDFromA();
    }

    private const int MaxStepOffset = 2;

    private void EmitSdkWordVariableToHl(SdkWordExpression.Variable variable, int offset, bool keepDe)
    {
        var location = variable.Location;
        var isTransient = location is SdkStorageLocation.Local local && transientCaptures.Contains(local.Name);
        if (variable.ByteExtension == SdkWordByteExtension.None
            && !isTransient
            && IsWordBackedType(VariableStorageType(location)))
        {
            if (location.RuntimeAccess is not null)
            {
                EmitRuntimeIndexedMemberAddressToHl(location, keepDe);
                builder.LoadAFromHlIncrement();
                builder.Emit(0x66); // LD H,(HL)
                builder.LoadLFromA();
            }
            else
            {
                builder.LoadHlAbsolute(VariableAddress(location));
            }
        }
        else
        {
            EmitSdkStorageLocationToA(location, keepDe);
            builder.LoadLFromA();
            if (variable.ByteExtension == SdkWordByteExtension.Sign)
            {
                builder.AddAFromA();
                builder.Emit(0x9F); // SBC A,A: sign bit into every bit
                builder.LoadHFromA();
            }
            else
            {
                builder.LoadHImmediate(0);
            }
        }

        EmitAddOffsetToHl(offset, keepDe);
    }

    private void EmitAddOffsetToHl(int offset, bool keepDe)
    {
        if (offset == 0)
        {
            return;
        }

        if (offset is >= 1 and <= MaxStepOffset)
        {
            for (var step = 0; step < offset; step++)
            {
                builder.IncrementHl();
            }

            return;
        }

        if (offset is <= -1 and >= -MaxStepOffset)
        {
            for (var step = 0; step < -offset; step++)
            {
                builder.DecrementHl();
            }

            return;
        }

        if (!keepDe)
        {
            builder.LoadDe(unchecked((ushort)offset));
            builder.AddHlDe();
            return;
        }

        builder.LoadAFromL();
        builder.AddAImmediate(offset & 0xFF);
        builder.LoadLFromA();
        builder.LoadAFromH();
        builder.AdcAImmediate((offset >> 8) & 0xFF);
        builder.LoadHFromA();
    }

    private void EmitAddOffsetToDe(int offset)
    {
        if (offset == 0)
        {
            return;
        }

        if (offset is >= 1 and <= MaxStepOffset)
        {
            for (var step = 0; step < offset; step++)
            {
                builder.IncrementDe();
            }

            return;
        }

        if (offset is <= -1 and >= -MaxStepOffset)
        {
            for (var step = 0; step < -offset; step++)
            {
                builder.DecrementDe();
            }

            return;
        }

        builder.LoadAFromE();
        builder.AddAImmediate(offset & 0xFF);
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.AdcAImmediate((offset >> 8) & 0xFF);
        builder.LoadDFromA();
    }

    internal void EmitSdkWordExpressionToA(SdkWordExpression expression, bool highByte)
    {
        switch (expression)
        {
            case SdkWordExpression.Constant constant:
                builder.LoadAImmediate(highByte ? (constant.Value >> 8) & 0xFF : constant.Value & 0xFF);
                break;
            case SdkWordExpression.Variable { ByteExtension: SdkWordByteExtension.Zero } when highByte:
                builder.LoadAImmediate(0);
                break;
            case SdkWordExpression.Variable { ByteExtension: SdkWordByteExtension.Sign } variable when highByte:
                var nonnegativeLabel = builder.CreateLabel("sdk_i8_nonnegative");
                var endLabel = builder.CreateLabel("sdk_i8_high_end");
                EmitSdkWordStorageLocationToA(variable.Location, highByte: false);
                builder.CompareImmediate(128);
                builder.JumpAbsolute(0xDA, nonnegativeLabel);
                builder.LoadAImmediate(255);
                builder.JumpAbsolute(endLabel);
                builder.Label(nonnegativeLabel);
                builder.LoadAImmediate(0);
                builder.Label(endLabel);
                break;
            case SdkWordExpression.Variable variable:
                EmitSdkWordStorageLocationToA(variable.Location, highByte);
                break;
            default:
                throw new InternalCompilerError($"Unsupported SDK word expression '{expression.GetType().Name}'.");
        }
    }

    private void EmitSdkWordStorageLocationToA(SdkStorageLocation location, bool highByte)
    {
        if (!highByte)
        {
            EmitSdkStorageLocationToA(location);
            return;
        }

        var type = VariableStorageType(location);
        if (!IsWordBackedType(type))
        {
            builder.LoadAImmediate(0);
            return;
        }

        if (location.RuntimeAccess is not null)
        {
            EmitRuntimeIndexedMemberAddressToHl(location);
            builder.IncrementHl();
            builder.LoadAFromHl();
            return;
        }

        builder.LoadA(HighAddress(VariableAddress(location)));
    }

    private void EmitSdkStorageLocationToA(SdkStorageLocation location, bool keepDe = false)
    {
        if (location is SdkStorageLocation.Local local && transientCaptures.Contains(local.Name))
        {
            EmitTransientCaptureToA(local.Name);
        }
        else if (location.RuntimeAccess is not null)
        {
            EmitRuntimeIndexedMemberAddressToHl(location, keepDe);
            builder.LoadAFromHl();
        }
        else
        {
            builder.LoadA(VariableAddress(location));
        }
    }
}
