using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{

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
                CompileValues(bodies.TryGetValue(body, out var cached) ? cached.Code : LowerValues(body.Expand(storageRecorder.Spell)));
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
            var placement = program.SharedBodyPlan.PreferExtendedParameters ? StoragePlacement.Extended : StoragePlacement.Scalar;
            return EmitAddress(DeclareVariable(name, type, StorageOrigin.Variable, placement, pinned: true));
        }

        variableOrigins.TryAdd(name, StorageOrigin.Variable);
        return EmitAddress(address);
    }

    private void ReadTableByte(Instruction.TableRead lookup)
    {
        if ((lookup.Effects & InstructionEffects.Bank) != 0)
        {
            targetLowering.EmitPlacedTableByteRead(lookup.Table);
            return;
        }

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(lookup.Table);
        builder.AddHlDe();
        builder.LoadAFromHl();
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
        if (variable.ByteExtension == SdkWordByteExtension.None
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
        if (variable.ByteExtension == SdkWordByteExtension.None
            && IsWordBackedType(VariableStorageType(location)))
        {
            if (location.RuntimeAccess is not null)
            {
                EmitRuntimeIndexedMemberAddressToHl(location, keepDe);
                builder.LoadHlFromMemoryAtHl();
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
        if (location.RuntimeAccess is not null)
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
