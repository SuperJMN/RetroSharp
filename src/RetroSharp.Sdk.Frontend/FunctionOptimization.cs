namespace RetroSharp.Sdk;

using RetroSharp.Core;

// Value numbering is local to a straight-line block. Each read of user storage is a
// distinct definition, even when it follows a store to the same address. Only private
// scalar captures that cannot be named by a callee participate in store forwarding.
internal sealed class FunctionOptimization
{
    private readonly Dictionary<ScalarValue, ScalarValue> replacements = [];
    private readonly Dictionary<(string Type, int Bits), ScalarValue> constants = [];
    private readonly Dictionary<(string Op, string Type, ScalarValue Left, ScalarValue? Right), ScalarValue> computed = [];
    private readonly Dictionary<ScalarValue, Instruction> definitions = [];
    private readonly List<Instruction> result = [];

    public IReadOnlyList<Instruction> Run(IReadOnlyList<Instruction> code)
    {
        var uses = code.SelectMany(instruction => instruction.Inputs).CountBy(value => value).ToDictionary();
        var borrowed = code.OfType<Instruction.Call>().SelectMany(call => call.References).ToHashSet();
        foreach (var block in FunctionBlock.Partition(code))
        {
            computed.Clear();
            definitions.Clear();
            var captures = new Dictionary<ScalarLocation, ScalarValue>();
            var localStores = new Dictionary<ScalarLocation, int>();
            for (var index = block.Start; index < block.End; ++index)
            {
                var instruction = code[index];
                if ((instruction.Effects & InstructionEffects.Call) != 0)
                {
                    computed.Clear();
                    captures.Clear();
                    localStores.Clear();
                }
                switch (instruction)
                {
                    case Instruction.Declare declaration when
                        declaration.Local.CompilerStorage is { WholeProgram: false, Variable: null, SelectsElement: false }
                        && declaration.Locations.TryGetValue(declaration.Local.Name, out var slot)
                        && !borrowed.Contains(slot):
                        localStores.Add(slot, -1);
                        result.Add(declaration);
                        break;
                    case Instruction.Write write:
                        var value = Resolve(write.Value);
                        if (localStores.TryGetValue(write.Destination, out var previous))
                        {
                            if (previous >= 0)
                            {
                                removed.Add(previous);
                            }
                            localStores[write.Destination] = result.Count;
                            captures[write.Destination] = value;
                        }
                        result.Add(new Instruction.Write(write.Destination, value, write.Target));
                        break;
                    case Instruction.Read read when captures.TryGetValue(read.Source, out var assigned):
                        replacements.Add(read.Value, assigned);
                        break;
                    case Instruction.Convert cast:
                        var source = Resolve(cast.Value);
                        if (!cast.To.Word && source.Word && uses.GetValueOrDefault(cast.Value) == 1 &&
                            definitions.GetValueOrDefault(source) is Instruction.Binary { Operator: "+" or "-" or "&" or "|" or "^" } wide)
                        {
                            // The low lane of addition, subtraction and bitwise operations
                            // is independent of the high lane. Keep both operand effects.
                            var left = Convert(wide.Left, new ScalarValue(cast.To.Type));
                            var right = Convert(wide.Right, new ScalarValue(cast.To.Type));
                            replacements.Add(cast.To, Binary(wide.Operator, left, right, cast.To));
                        }
                        else
                        {
                            replacements.Add(cast.To, Convert(source, cast.To));
                        }
                        break;
                    case Instruction.Arithmetic arithmetic:
                        var first = Resolve(arithmetic.Left);
                        var second = Resolve(arithmetic.Right);
                        if (arithmetic.Operator == "*" && first.Constant.HasValue)
                        {
                            (first, second) = (second, first);
                        }
                        result.Add(new Instruction.Arithmetic(arithmetic.Operator, first, second, arithmetic.To));
                        break;
                    case Instruction.Binary binary:
                        replacements.Add(binary.To, Binary(binary.Operator, Resolve(binary.Left), Resolve(binary.Right), binary.To));
                        break;
                    case Instruction.Primitive call:
                        result.Add(new Instruction.Primitive(call.Site, call.Value, call.Arguments.Select(
                            argument => new Instruction.Operand(argument.Slot, Resolve(argument.Value))).ToArray(), call.References));
                        break;
                    case Instruction.LoadElement load:
                        result.Add(new Instruction.LoadElement(
                            load.Source with { Index = Resolve(load.Source.Index) }, load.Value));
                        break;
                    case Instruction.StoreElement store:
                        result.Add(new Instruction.StoreElement(
                            store.Destination with { Index = Resolve(store.Destination.Index) }, Resolve(store.Value), store.Target));
                        break;
                    case Instruction.TableRead table:
                        result.Add(new Instruction.TableRead(table.Table, Resolve(table.Index), table.Value));
                        break;
                    case Instruction.Supply edge:
                        result.Add(new Instruction.Supply(Resolve(edge.Input), edge.Joined));
                        break;
                    case Instruction.Branch branch:
                        result.Add(Compare(branch));
                        break;
                    case Instruction.EndText end:
                        result.Add(new Instruction.EndText(end.Retained.Select(Resolve).ToArray()));
                        break;
                    default:
                        result.Add(instruction);
                        break;
                }
            }
        }

        // Values are defined before use. A single backwards walk drops entire dead chains.
        var live = new HashSet<ScalarValue>();
        for (var i = result.Count - 1; i >= 0; --i)
        {
            var instruction = result[i];
            if (removed.Contains(i) || instruction.Effects == InstructionEffects.None &&
                instruction.Result is { } output && !live.Contains(output))
            {
                removed.Add(i);
                continue;
            }
            live.UnionWith(instruction.Inputs);
        }
        return result.Where((_, i) => !removed.Contains(i)).ToArray();
    }

    private readonly HashSet<int> removed = [];

    private Instruction.Branch Compare(Instruction.Branch branch)
    {
        var left = Resolve(branch.Left);
        var right = Resolve(branch.Right);
        // k < x is the complement of x < k + 1 in the same integer domain.
        // Keep the original direction at the maximum and for mixed signs.
        if (branch.Test == Relation.Less && left.Constant is { } bits && right.Constant is null &&
            left.Signed == right.Signed && bits != (left.Word ? 65535 : 255) >> (left.Signed ? 1 : 0))
        {
            return new Instruction.Branch(right, Relation.Less, Constant(left, bits + 1), !branch.When, branch.Target);
        }
        return new Instruction.Branch(left, branch.Test, right, branch.When, branch.Target);
    }

    private ScalarValue Resolve(ScalarValue value) => value.Constant is { } number
        ? Constant(value, number)
        : replacements.GetValueOrDefault(value, value);

    private ScalarValue Constant(ScalarValue type, int number)
    {
        var bits = number & (type.Word ? 65535 : 255);
        var key = (type.Type, bits);
        if (!constants.TryGetValue(key, out var value))
        {
            value = new ScalarValue(type.Type, bits);
            constants.Add(key, value);
        }
        return value;
    }

    private ScalarValue Convert(ScalarValue source, ScalarValue to)
    {
        if (source.Type == to.Type)
        {
            return source;
        }
        if (source.Constant is { } number)
        {
            return Constant(to, source.Signed && !source.Word ? unchecked((sbyte)number) : number);
        }
        if (definitions.GetValueOrDefault(source) is Instruction.Convert earlier &&
            earlier.Value.Type == to.Type && (!to.Word || source.Word))
        {
            return earlier.Value;
        }
        return Compute("convert", source, null, to);
    }

    private ScalarValue Binary(string op, ScalarValue left, ScalarValue right, ScalarValue to)
    {
        if (left.Constant is { } a && right.Constant is { } b)
        {
            return Constant(to, op switch
            {
                "+" => a + b,
                "-" => a - b,
                "&" => a & b,
                "|" => a | b,
                "^" => a ^ b,
                _ => throw new InternalCompilerError($"Unknown scalar operator '{op}' during constant folding."),
            });
        }
        if (op is "+" or "&" or "|" or "^" && left.Constant.HasValue)
        {
            (left, right) = (right, left);
        }
        if (right.Constant == 0 && op is "+" or "-" or "|" or "^")
        {
            return left;
        }
        if (right.Constant == 0 && op == "&" || left == right && op is "-" or "^")
        {
            return Constant(to, 0);
        }
        return Compute(op, left, right, to);
    }

    private ScalarValue Compute(string op, ScalarValue left, ScalarValue? right, ScalarValue to)
    {
        var key = (op, to.Type, left, right);
        if (computed.TryGetValue(key, out var existing))
        {
            return existing;
        }
        Instruction definition = right is null ? new Instruction.Convert(left, to) : new Instruction.Binary(op, left, right, to);
        result.Add(definition);
        definitions.Add(to, definition);
        computed.Add(key, to);
        return to;
    }
}
