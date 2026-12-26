namespace RetroSharp.Sdk;

using RetroSharp.Core;

// Keep source reads as allocation points. A reaching value is a choice for
// the selector, not a requirement to spill it throughout a long live range.
internal sealed class FunctionOptimization
{
    private readonly Dictionary<ScalarValue, ScalarValue> replacements = [];
    private readonly Dictionary<(string Type, int Bits), ScalarValue> constants = [];
    private readonly Dictionary<(string Op, string Type, ScalarValue Left, ScalarValue? Right), ScalarValue> computed = [];
    private readonly Dictionary<ScalarValue, Instruction> definitions = [];
    private readonly List<Instruction> result = [];

    public IReadOnlyList<Instruction> Run(IReadOnlyList<Instruction> code)
    {
        // A lexical end with no incoming jump is not a join. It can
        // otherwise force a temporary to memory just before its sole read.
        var targets = new HashSet<BlockLabel>();
        foreach (var op in code)
        {
            if (op is Instruction.Branch test) targets.Add(test.Target);
            if (op is Instruction.Jump jump) targets.Add(jump.Target);
        }
        code = code.Where(op => op is not Instruction.Start { Label: { OpensLoop: false, ClosesLoop: false } label } ||
            targets.Contains(label)).ToArray();
        var uses = code.SelectMany(instruction => instruction.Inputs).CountBy(value => value).ToDictionary();
        var borrowed = code.OfType<Instruction.Call>().SelectMany(call => call.References).ToHashSet();
        // Preserve the fixed input of a primitive so UseStableArguments
        // can bind its existing slot instead of needing another snapshot.
        var arguments = code.OfType<Instruction.Primitive>().SelectMany(call => call.Inputs).ToHashSet();
        var temporaries = new HashSet<ScalarLocation>();
        var forwarded = new HashSet<ScalarLocation>();
        var exits = new Dictionary<FunctionBlock, Dictionary<ScalarLocation, ScalarValue>>();
        foreach (var block in FunctionBlock.Partition(code))
        {
            computed.Clear();
            definitions.Clear();
            var known = block.Incoming(exits);
            exits.Add(block, known);
            var localStores = new HashSet<ScalarLocation>();
            for (var index = block.Start; index < block.End; ++index)
            {
                var instruction = code[index];
                if (instruction.InvalidatesMemory ||
                    instruction is Instruction.TextSink or Instruction.EndText)
                {
                    computed.Clear();
                    known.Clear();
                    // An unborrowed compiler slot cannot be named by
                    // a call. Its unread initializer can still be killed
                    // by a subsequent write in the same block.
                }
                switch (instruction)
                {
                    case Instruction.Declare declaration when
                        declaration.Locations.TryGetValue(declaration.Local.Name, out var slot):
                        if (declaration.Local.CompilerStorage is { WholeProgram: false, Variable: null, SelectsElement: false }
                            && slot.Independent && !borrowed.Contains(slot))
                        {
                            temporaries.Add(slot);
                            localStores.Add(slot);
                        }
                        result.Add(declaration);
                        break;
                    case Instruction.Write write:
                        var value = Resolve(write.Value);
                        if (write.Destination.Independent)
                        {
                            known[write.Destination] = value;
                        }
                        result.Add(new Instruction.Write(write.Destination, value, write.Target));
                        break;
                    case Instruction.Read read when localStores.Contains(read.Source) && !arguments.Contains(read.Value) &&
                        known.TryGetValue(read.Source, out var assigned):
                        forwarded.Add(read.Source);
                        replacements.Add(read.Value, assigned);
                        break;
                    case Instruction.Read read when read.Source.Independent:
                        localStores.Remove(read.Source);
                        var current = read with { Available = known.GetValueOrDefault(read.Source) };
                        result.Add(current);
                        if (current.Available?.Constant is 0 or 1)
                        {
                            definitions.Add(read.Value, current);
                        }
                        break;
                    case Instruction.Convert cast:
                        var source = Resolve(cast.Value);
                        if (!cast.To.Word && source.Word && uses.GetValueOrDefault(cast.Value) == 1 &&
                            result.LastOrDefault() is Instruction.Binary { Operator: "+" or "-" or "&" or "|" or "^" } wide && wide.To == source)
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
                        var calculation = new Instruction.Arithmetic(arithmetic.Operator, first, second, arithmetic.To);
                        result.Add(calculation);
                        definitions.Add(arithmetic.To, calculation);
                        break;
                    case Instruction.Binary binary:
                        replacements.Add(binary.To, Binary(binary.Operator, Resolve(binary.Left), Resolve(binary.Right), binary.To));
                        break;
                    case Instruction.Primitive call:
                        result.Add(new Instruction.Primitive(call.Site, call.Value, call.Arguments.Select(
                            argument => new Instruction.Operand(argument.Slot, Resolve(argument.Value))).ToArray(), call.References, call.Contract));
                        break;
                    case Instruction.LoadElement load:
                        result.Add(new Instruction.LoadElement(
                            load.Source.WithIndex(Resolve(load.Source.Index)), load.Value));
                        break;
                    case Instruction.StoreElement store:
                        result.Add(new Instruction.StoreElement(
                            store.Destination.WithIndex(Resolve(store.Destination.Index)), Resolve(store.Value), store.Target));
                        break;
                    case Instruction.TableRead table:
                        result.Add(new Instruction.TableRead(table.Table, Resolve(table.Index), table.Value, table.Contract));
                        break;
                    case Instruction.Supply edge:
                        result.Add(new Instruction.Supply(Resolve(edge.Input), edge.Joined));
                        break;
                    case Instruction.Predicate test:
                        var a = Resolve(test.Left);
                        var b = Resolve(test.Right);
                        // A bool read through overlapping storage may contain any
                        // byte. The comparison itself must normalize the result.
                        if (test.Test == Relation.Equal && IsBit(a) && IsBit(b))
                        {
                            var different = Binary("^", a, b, new ScalarValue(test.To.Type));
                            replacements.Add(test.To, test.Invert ? different :
                                Binary("^", different, Constant(test.To, 1), test.To));
                        }
                        else if (test.Test == Relation.Less && a.Constant is int limit && limit < 255 && b.Constant is null)
                        {
                            result.Add(new Instruction.Predicate(b, test.Test, Constant(a, limit + 1), !test.Invert, test.To));
                        }
                        else
                        {
                            var predicate = new Instruction.Predicate(a, test.Test, b, test.Invert, test.To);
                            definitions.Add(test.To, predicate);
                            result.Add(predicate);
                        }
                        break;
                    case Instruction.Branch branch:
                        var comparison = Compare(branch);
                        if (comparison.Target.ClosesLoop && result.LastOrDefault() is Instruction.Read
                            { Source.Independent: true, Available.Constant: not null } initial &&
                            uses.GetValueOrDefault(initial.Value) == 1 && FallsThrough(comparison, initial))
                        {
                            result.RemoveAt(result.Count - 1);
                            break;
                        }
                        result.Add(comparison);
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

        // The temporary still has a source name for diagnostics. If every
        // read was forwarded and no call borrows it, the consumer owns
        // the only copy. Check across blocks before dropping any write.
        forwarded.ExceptWith(result.OfType<Instruction.Read>().Select(read => read.Source));
        RemoveOverwritten(temporaries);
        UseStableArguments();

        // Values are defined before use. A single backwards walk drops entire dead chains.
        var live = new HashSet<ScalarValue>();
        for (var i = result.Count - 1; i >= 0; --i)
        {
            var instruction = result[i];
            if (removed.Contains(i) || instruction is Instruction.Write write && forwarded.Contains(write.Destination) ||
                instruction.Effects == InstructionEffects.None &&
                instruction.Result is { } output && !live.Contains(output))
            {
                removed.Add(i);
                continue;
            }
            live.UnionWith(instruction.Inputs);
        }
        return AddressValues.SelectUpdates(AddressValues.Number(result.Where((_, i) => !removed.Contains(i)).ToArray()));
    }

    // A compiler temporary is private unless passed by reference. An
    // initializer is dead when every path replaces it before a read,
    // including the separate returns from an expanded helper.
    private void RemoveOverwritten(HashSet<ScalarLocation> temporaries)
    {
        if (temporaries.Count == 0)
        {
            return;
        }
        var blocks = FunctionBlock.Partition(result);
        var entries = new Dictionary<FunctionBlock, HashSet<ScalarLocation>>();
        for (var b = blocks.Count - 1; b >= 0; --b)
        {
            var block = blocks[b];
            // A back edge has no proof yet.
            var changed = new HashSet<ScalarLocation>();
            if (block.Successors.Count > 0 && entries.TryGetValue(block.Successors[0], out var first))
            {
                changed.UnionWith(first);
                if (block.Successors.Count == 2)
                {
                    if (entries.TryGetValue(block.Successors[1], out var second))
                    {
                        changed.IntersectWith(second);
                    }
                    else
                    {
                        changed.Clear();
                    }
                }
            }
            for (var i = block.End - 1; i >= block.Start; --i)
            {
                if (result[i] is Instruction.Read read)
                {
                    changed.Remove(read.Source);
                }
                if (result[i] is Instruction.Write write && temporaries.Contains(write.Destination) &&
                    !changed.Add(write.Destination))
                {
                    removed.Add(i);
                }
                if (result[i] is Instruction.Declare declaration)
                {
                    changed.ExceptWith(declaration.Locations.Values);
                }
            }
            entries.Add(block, changed);
        }
    }

    // A runtime argument normally needs a snapshot. A single-use read
    // of local RAM already has a fixed home if nothing can change it
    // before the call and the call takes no storage by reference.
    private void UseStableArguments()
    {
        var uses = result.SelectMany(op => op.Inputs).CountBy(value => value).ToDictionary();
        var candidates = new Dictionary<ScalarValue, int>();
        for (var i = result.Count - 1; i >= 0; --i)
        {
            var op = result[i];
            if ((op.Effects & ~InstructionEffects.Read) != 0)
            {
                candidates.Clear();
            }
            if (op is Instruction.Primitive { References.Count: 0 } call)
            {
                foreach (var argument in call.Arguments)
                {
                    if (uses[argument.Value] == 1)
                    {
                        candidates[argument.Value] = i;
                    }
                }
            }
            // The SDK already knows how to extend a byte in storage.
            // Keep the conversion at its single word consumer, and only
            // bypass a read under the same lifetime proof as other arguments.
            if (op is Instruction.Convert { Value.Word: false, To.Word: true } cast &&
                candidates.TryGetValue(cast.To, out var callIndex) && uses[cast.Value] == 1)
            {
                var primitive = (Instruction.Primitive)result[callIndex];
                result[callIndex] = new Instruction.Primitive(primitive.Site, primitive.Value,
                    primitive.Arguments.Select(a => a.Value == cast.To ? a with { Value = cast.Value } : a).ToArray(),
                    primitive.References, primitive.Contract);
                candidates[cast.Value] = callIndex;
                removed.Add(i);
                continue;
            }
            if (op is Instruction.Read { Source.Address: null } read &&
                candidates.TryGetValue(read.Value, out var at))
            {
                var consumer = (Instruction.Primitive)result[at];
                var arguments = consumer.Arguments.Select(a =>
                    a.Value == read.Value ? a with { Storage = read.Source } : a).ToArray();
                result[at] = new Instruction.Primitive(consumer.Site, consumer.Value, arguments,
                    [.. consumer.References, read.Source], consumer.Contract);
                removed.Add(i);
            }
        }
    }

    private readonly HashSet<int> removed = [];

    // Drop a guard only if the local's reaching constant proves that it
    // cannot take the exit. Interpret both bit patterns in their own type.
    private static bool FallsThrough(Instruction.Branch branch, Instruction.Read initial)
    {
        int? Number(ScalarValue operand)
        {
            var bits = operand == initial.Value ? initial.Available!.Constant : operand.Constant;
            return !operand.Signed ? bits : operand.Word ? (short?)bits : (sbyte?)bits;
        }

        return (branch.Left == initial.Value || branch.Right == initial.Value) &&
            Number(branch.Left) is int left && Number(branch.Right) is int right &&
            (branch.Test == Relation.Equal ? left == right : left < right) != branch.When;
    }

    private Instruction.Branch Compare(Instruction.Branch branch)
    {
        var left = Resolve(branch.Left);
        var right = Resolve(branch.Right);
        if (branch.Test == Relation.Equal && right.Constant is 0 or 1 &&
            definitions.GetValueOrDefault(left) is Instruction.Predicate predicate)
        {
            bool positive = branch.When == (right.Constant == 1);
            return new Instruction.Branch(predicate.Left, predicate.Test, predicate.Right,
                positive != predicate.Invert, branch.Target);
        }

        // k < x is the complement of x < k + 1 in the same integer domain.
        // Keep the original direction at the maximum and for mixed signs.
        if (branch.Test == Relation.Less && left.Constant is { } bits && right.Constant is null &&
            left.Signed == right.Signed && bits != (left.Word ? 65535 : 255) >> (left.Signed ? 1 : 0))
        {
            return new Instruction.Branch(right, Relation.Less, Constant(left, bits + 1), !branch.When, branch.Target);
        }
        return new Instruction.Branch(left, branch.Test, right, branch.When, branch.Target);
    }

    private bool IsBit(ScalarValue value) => value.Constant is 0 or 1 ||
        definitions.GetValueOrDefault(value) is Instruction.Read { Available.Constant: 0 or 1 };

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
        if (source.Type == to.Type || source.Type == "bool" && to.Type == "u8")
        {
            return source;
        }
        if (source.Constant is { } number)
        {
            return Constant(to, source.Signed && !source.Word ? unchecked((sbyte)number) : number);
        }
        if (!to.Word && definitions.GetValueOrDefault(source) is Instruction.Arithmetic
            { Operator: ">>", Left.Word: true, Right.Constant: 8 } shift)
        {
            var word = shift.Left;
            if (definitions.GetValueOrDefault(word) is Instruction.Convert { Value.Word: true } bits)
            {
                word = bits.Value;
            }
            return word.Constant is int n ? Constant(to, n >> 8) : Compute("high", word, null, to);
        }
        if (definitions.GetValueOrDefault(source) is Instruction.Convert { HighByte: false } earlier &&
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
        // A chain in one fixed-width domain wraps modulo the same
        // power of two whether its constant offsets are added once or twice.
        if (op is "+" or "-" && right.Constant is int increment &&
            definitions.GetValueOrDefault(left) is Instruction.Binary
                { Operator: "+" or "-", Right.Constant: int offset } prior && prior.To.Type == to.Type)
        {
            left = prior.Left;
            right = Constant(to, (prior.Operator == "+" ? offset : -offset) + (op == "+" ? increment : -increment));
            op = "+";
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
        Instruction definition = right is null ? new Instruction.Convert(left, to, op == "high") : new Instruction.Binary(op, left, right, to);
        result.Add(definition);
        definitions.Add(to, definition);
        computed.Add(key, to);
        return to;
    }
}
