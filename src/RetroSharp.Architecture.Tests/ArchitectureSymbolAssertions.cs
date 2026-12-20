using System.Reflection;
using System.Reflection.Emit;

namespace RetroSharp.Architecture.Tests;

internal static class ArchitectureSymbolAssertions
{
    private const BindingFlags DeclaredMethods =
        BindingFlags.Public |
        BindingFlags.NonPublic |
        BindingFlags.Instance |
        BindingFlags.Static |
        BindingFlags.DeclaredOnly;

    private static readonly IReadOnlyDictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    public static void AssertRuntimeMemoryOwnership(
        Assembly assembly,
        string layoutTypeName,
        params string[] allowedByteConstants)
    {
        var layout = RequiredType(assembly, layoutTypeName);
        var allowedByteConstantSet = allowedByteConstants.ToHashSet(StringComparer.Ordinal);
        var reservedRanges = RequiredEnumerableProperty(layout, "ReservedRanges")
            .Cast<object>()
            .Select(RangeBounds)
            .ToList();
        var aliasRanges = layout
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(property => property.Name.StartsWith("Intentional", StringComparison.Ordinal))
            .SelectMany(property => property.GetValue(null) is System.Collections.IEnumerable values
                ? values.Cast<object>()
                : [])
            .Select(alias => alias.GetType().GetProperty("Alias")?.GetValue(alias))
            .Where(alias => alias is not null)
            .Select(alias => RangeBounds(alias!))
            .ToHashSet();
        var canonicalRanges = reservedRanges
            .Where(range => !aliasRanges.Contains(range))
            .ToList();
        var namedAddressValues = layout
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(type => type.GetFields(DeclaredMethods))
            .Where(field => field.IsLiteral && (field.FieldType == typeof(byte) || field.FieldType == typeof(ushort)))
            .Select(field => Convert.ToInt64(field.GetRawConstantValue()))
            .ToHashSet();
        var byteAddressRanges = canonicalRanges
            .Where(range => namedAddressValues.Any(address => address >= range.Start && address < range.EndExclusive))
            .ToList();

        var leakedFields = assembly
            .GetTypes()
            .Where(type => !IsOwnedBy(type, layout))
            .SelectMany(type => type.GetFields(DeclaredMethods))
            .Where(field => field.IsLiteral && !field.IsSpecialName)
            .Select(field => (Field: field, Value: NumericConstant(field)))
            .Where(candidate => candidate.Value.HasValue)
            .Where(candidate =>
                candidate.Field.FieldType != typeof(byte) ||
                !allowedByteConstantSet.Contains(FieldId(candidate.Field)))
            .Where(candidate =>
                candidate.Field.FieldType == typeof(ushort) &&
                canonicalRanges.Any(range => candidate.Value >= range.Start && candidate.Value < range.EndExclusive) ||
                candidate.Field.FieldType == typeof(byte) &&
                byteAddressRanges.Any(range => candidate.Value >= range.Start && candidate.Value < range.EndExclusive))
            .ToList();

        Assert.True(
            leakedFields.Count == 0,
            $"Runtime-memory constants escaped '{layout.FullName}':{Environment.NewLine}" +
            string.Join(Environment.NewLine, leakedFields.Select(candidate =>
                $"{FieldId(candidate.Field)}=0x{candidate.Value:X4}")));
    }

    public static void AssertExclusiveFrontendPreparation(
        Type preparation,
        IReadOnlyCollection<Type> preparationStages,
        params Type[] targetCompilers)
    {
        var stageSet = preparationStages.ToHashSet();
        var preparationCalls = CalledMethods(preparation);
        Assert.All(
            preparationStages,
            stage => Assert.Contains(preparationCalls, call => call.DeclaringType == stage));
        Assert.All(
            targetCompilers,
            targetCompiler => Assert.DoesNotContain(
                CalledMethods(targetCompiler),
                call => call.DeclaringType is not null && stageSet.Contains(call.DeclaringType)));
    }

    /// <summary>Whether <paramref name="candidate"/> is <paramref name="owner"/> or a type nested in it.</summary>
    public static bool IsOwnedBy(Type candidate, Type owner)
    {
        for (var current = candidate; current is not null; current = current.DeclaringType)
        {
            if (current == owner)
            {
                return true;
            }
        }

        return false;
    }

    private static long? NumericConstant(FieldInfo field)
    {
        if (field.FieldType != typeof(byte) && field.FieldType != typeof(ushort))
        {
            return null;
        }

        return Convert.ToInt64(field.GetRawConstantValue());
    }

    private static string FieldId(FieldInfo field) => $"{field.DeclaringType?.FullName}.{field.Name}";

    private static System.Collections.IEnumerable RequiredEnumerableProperty(Type owner, string name)
    {
        var property = owner.GetProperty(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(property);
        return Assert.IsAssignableFrom<System.Collections.IEnumerable>(property.GetValue(null));
    }

    private static (long Start, long EndExclusive) RangeBounds(object range)
    {
        var type = range.GetType();
        return (
            Convert.ToInt64(type.GetProperty("Start")?.GetValue(range)),
            Convert.ToInt64(type.GetProperty("EndExclusive")?.GetValue(range)));
    }

    public static void AssertDomainStateOwnership(
        Type root,
        Type rootState,
        IReadOnlyCollection<Type> domainStates)
    {
        var rootFields = rootState.GetFields(DeclaredMethods);
        Assert.DoesNotContain(rootFields, field => IsMutableCollection(field.FieldType));
        Assert.All(
            domainStates,
            domainState => Assert.Contains(rootFields, field => field.FieldType == domainState));

        var domainFactTypes = domainStates
            .SelectMany(domainState => domainState.GetFields(DeclaredMethods))
            .Where(field => IsMutableCollection(field.FieldType))
            .SelectMany(field => field.FieldType.GetGenericArguments())
            .Where(type => type.Assembly == root.Assembly && type != rootState && !domainStates.Contains(type))
            .ToHashSet();

        Assert.All(
            domainStates,
            domainState => Assert.Contains(
                domainState.GetFields(DeclaredMethods),
                field => IsMutableCollection(field.FieldType)));
        Assert.DoesNotContain(
            root.GetMethods(DeclaredMethods),
            method => SignatureTypes(method).Any(domainFactTypes.Contains));
        Assert.DoesNotContain(
            CalledMethods(root),
            method => method.DeclaringType is not null && domainStates.Contains(method.DeclaringType));
        Assert.DoesNotContain(
            ReferencedFields(root),
            field => field.DeclaringType is not null && domainStates.Contains(field.DeclaringType));
    }

    public static void AssertCallsToTypesHaveDeclaredTestOwnership(
        Type testSuite,
        IReadOnlyCollection<Type> calledTypes,
        string ownership)
    {
        var calledTypeSet = calledTypes.ToHashSet();
        var undeclaredCallers = ExecutableMembers(testSuite)
            .SelectMany(source => CalledMethods(source).Select(target => (Source: source, Target: target)))
            .Where(edge => edge.Target.DeclaringType is not null && calledTypeSet.Contains(edge.Target.DeclaringType))
            .Where(edge => !HasTrait(edge.Source, "RetroSharp.TestOwnership", ownership))
            .ToList();

        Assert.True(
            undeclaredCallers.Count == 0,
            $"Test methods call guarded symbols without '{ownership}' ownership:{Environment.NewLine}" +
            string.Join(Environment.NewLine, undeclaredCallers.Select(edge =>
                $"{edge.Source.DeclaringType?.FullName}.{edge.Source.Name} -> {edge.Target.DeclaringType?.FullName}.{edge.Target.Name}")));
    }

    public static Type RequiredNestedType(Type owner, string name)
    {
        return owner.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new Xunit.Sdk.XunitException($"Type '{owner.FullName}' must declare nested type '{name}'.");
    }

    public static IReadOnlyList<MethodBase> CalledMethods(Type source)
    {
        return ExecutableMembers(source)
            .SelectMany(CalledMethods)
            .ToList();
    }

    public static IReadOnlyList<FieldInfo> ReferencedFields(Type source)
    {
        return ExecutableMembers(source)
            .SelectMany(ReferencedFields)
            .ToList();
    }

    public static bool IsMutableCollection(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(Dictionary<,>) ||
               definition == typeof(List<>) ||
               definition == typeof(HashSet<>) ||
               definition == typeof(IDictionary<,>) ||
               definition == typeof(IList<>) ||
               definition == typeof(ISet<>);
    }

    private static IEnumerable<Type> SignatureTypes(MethodInfo method)
    {
        yield return Unwrap(method.ReturnType);
        foreach (var parameter in method.GetParameters())
        {
            yield return Unwrap(parameter.ParameterType);
        }
    }

    private static Type Unwrap(Type type)
    {
        return type.IsByRef || type.IsPointer || type.IsArray
            ? type.GetElementType()!
            : type;
    }

    public static Type RequiredType(Assembly assembly, string name)
    {
        return assembly.GetType(name, throwOnError: false)
            ?? throw new Xunit.Sdk.XunitException($"Assembly '{assembly.GetName().Name}' must declare type '{name}'.");
    }

    public static IEnumerable<MethodBase> CalledMethods(MethodBase source)
    {
        foreach (var instruction in Instructions(source))
        {
            if (instruction.OpCode.OperandType == OperandType.InlineMethod)
            {
                var token = BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset);
                MethodBase? called = null;
                try
                {
                    called = source.Module.ResolveMethod(
                        token,
                        source.DeclaringType?.GetGenericArguments(),
                        MethodGenericArguments(source));
                }
                catch (ArgumentException)
                {
                    // A malformed or unavailable generic instantiation is irrelevant to the
                    // ownership edge; the rest of the method body can still be inspected.
                }

                if (called is not null)
                {
                    yield return called;
                }
            }
        }
    }

    /// <summary>
    /// Each exception <paramref name="source"/> creates, with the string literals it loads after the previous one,
    /// which hold the new exception's message when the method builds it in place.
    /// </summary>
    public static IReadOnlyList<(Type Exception, IReadOnlyList<string> Literals)> ConstructedExceptions(MethodBase source)
    {
        var exceptions = new List<(Type, IReadOnlyList<string>)>();
        var literals = new List<string>();
        foreach (var instruction in Instructions(source))
        {
            if (instruction.OpCode == OpCodes.Ldstr)
            {
                literals.Add(Literal(source, instruction));
            }
            else if (ConstructedType(source, instruction) is { } type && typeof(Exception).IsAssignableFrom(type))
            {
                exceptions.Add((type, literals.ToArray()));
                literals.Clear();
            }
        }

        return exceptions;
    }

    /// <summary>Each string literal <paramref name="source"/> loads (<c>ldstr</c>).</summary>
    public static IEnumerable<string> LoadedStrings(MethodBase source) =>
        Instructions(source)
            .Where(instruction => instruction.OpCode == OpCodes.Ldstr)
            .Select(instruction => Literal(source, instruction));

    /// <summary>
    /// The string literals <paramref name="source"/> compares a string with: each literal it loads (<c>ldstr</c>)
    /// right before calling <c>string.op_Equality</c> or <c>string.Equals</c>, as <c>name == "..."</c>,
    /// <c>name is "..."</c> and each case of a <c>switch</c> on a string compile to.
    /// </summary>
    public static IEnumerable<string> ComparedStrings(MethodBase source)
    {
        string? literal = null;
        foreach (var instruction in Instructions(source))
        {
            if (literal is not null && ComparesStrings(source, instruction))
            {
                yield return literal;
            }

            literal = instruction.OpCode == OpCodes.Ldstr
                ? Literal(source, instruction)
                : null;
        }
    }

    private static bool ComparesStrings(MethodBase source, IlInstruction instruction)
    {
        if (instruction.OpCode.OperandType != OperandType.InlineMethod)
        {
            return false;
        }

        try
        {
            return source.Module.ResolveMethod(
                    BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset),
                    source.DeclaringType?.GetGenericArguments(),
                    MethodGenericArguments(source)) is { Name: "op_Equality" or "Equals" } called
                && called.DeclaringType == typeof(string);
        }
        catch (ArgumentException)
        {
            // An unresolvable generic instantiation is no string comparison.
            return false;
        }
    }

    private static Type? ConstructedType(MethodBase source, IlInstruction instruction)
    {
        if (instruction.OpCode != OpCodes.Newobj)
        {
            return null;
        }

        try
        {
            return source.Module.ResolveMethod(
                BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset),
                source.DeclaringType?.GetGenericArguments(),
                MethodGenericArguments(source))?.DeclaringType;
        }
        catch (ArgumentException)
        {
            // An unresolvable generic instantiation names no concrete type to report.
            return null;
        }
    }

    /// <summary>
    /// The types the executable members of <paramref name="source"/> test or cast to (<c>isinst</c>,
    /// <c>castclass</c>, <c>unbox.any</c>): every type pattern, <c>is</c>, <c>as</c> and cast, and the type
    /// arguments of the generic methods they call, such as <c>OfType&lt;T&gt;</c>.
    /// </summary>
    public static IReadOnlyList<Type> TestedTypes(Type source)
    {
        return ExecutableMembers(source)
            .SelectMany(TestedTypes)
            .ToList();
    }

    private static IEnumerable<Type> TestedTypes(MethodBase source)
    {
        foreach (var instruction in Instructions(source))
        {
            if (instruction.OpCode != OpCodes.Isinst &&
                instruction.OpCode != OpCodes.Castclass &&
                instruction.OpCode != OpCodes.Unbox_Any)
            {
                continue;
            }

            var token = BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset);
            Type? tested = null;
            try
            {
                tested = source.Module.ResolveType(
                    token,
                    source.DeclaringType?.GetGenericArguments(),
                    MethodGenericArguments(source));
            }
            catch (ArgumentException)
            {
                // An unresolvable generic instantiation names no concrete type to report.
            }

            if (tested is not null)
            {
                yield return tested;
            }
        }

        foreach (var called in CalledMethods(source))
        {
            if (called is MethodInfo { IsGenericMethod: true } generic)
            {
                foreach (var argument in generic.GetGenericArguments())
                {
                    yield return argument;
                }
            }
        }
    }

    public static IEnumerable<FieldInfo> ReferencedFields(MethodBase source)
    {
        foreach (var instruction in Instructions(source))
        {
            if (instruction.OpCode.OperandType == OperandType.InlineField)
            {
                var token = BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset);
                FieldInfo? field = null;
                try
                {
                    field = source.Module.ResolveField(
                        token,
                        source.DeclaringType?.GetGenericArguments(),
                        MethodGenericArguments(source));
                }
                catch (ArgumentException)
                {
                    // Continue inspecting the remaining field edges when a generic
                    // instantiation cannot be resolved in this reflection context.
                }

                if (field is not null)
                {
                    yield return field;
                }
            }
        }
    }

    public static IEnumerable<MethodBase> ExecutableMembers(Type source)
    {
        return source
            .GetMethods(DeclaredMethods)
            .Cast<MethodBase>()
            .Concat(source.GetConstructors(DeclaredMethods))
            .Concat(source.TypeInitializer is { } typeInitializer ? [typeInitializer] : [])
            .DistinctBy(member => (member.Module, member.MetadataToken));
    }

    private static string Literal(MethodBase source, IlInstruction instruction) =>
        source.Module.ResolveString(BitConverter.ToInt32(instruction.Bytes, instruction.OperandOffset));

    private static IEnumerable<IlInstruction> Instructions(MethodBase source)
    {
        var bytes = source.GetMethodBody()?.GetILAsByteArray();
        if (bytes is null)
        {
            yield break;
        }

        var index = 0;
        while (index < bytes.Length)
        {
            var opCode = ReadOpCode(bytes, ref index);
            var operandOffset = index;
            index += OperandSize(opCode.OperandType, bytes, index);
            yield return new IlInstruction(bytes, opCode, operandOffset);
        }
    }

    private static bool HasTrait(MemberInfo member, string name, string value)
    {
        return member.CustomAttributes.Any(attribute =>
            attribute.AttributeType.FullName == "Xunit.TraitAttribute" &&
            attribute.ConstructorArguments is [{ Value: string traitName }, { Value: string traitValue }] &&
            traitName == name &&
            traitValue == value);
    }

    private readonly record struct IlInstruction(byte[] Bytes, OpCode OpCode, int OperandOffset);

    private static OpCode ReadOpCode(byte[] bytes, ref int index)
    {
        short value = bytes[index++];
        if (value == 0xFE)
        {
            value = unchecked((short)(0xFE00 | bytes[index++]));
        }

        return OpCodesByValue[value];
    }

    private static Type[] MethodGenericArguments(MethodBase source)
    {
        return source is MethodInfo method ? method.GetGenericArguments() : Type.EmptyTypes;
    }

    private static int OperandSize(OperandType operandType, byte[] bytes, int index)
    {
        return operandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineBrTarget or
            OperandType.InlineField or
            OperandType.InlineI or
            OperandType.InlineMethod or
            OperandType.InlineSig or
            OperandType.InlineString or
            OperandType.InlineTok or
            OperandType.InlineType or
            OperandType.ShortInlineR => 4,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => 4 + (BitConverter.ToInt32(bytes, index) * 4),
            _ => throw new InvalidOperationException($"Unsupported IL operand type '{operandType}'."),
        };
    }
}
