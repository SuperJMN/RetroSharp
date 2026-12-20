namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Reflection.Emit;
using RetroSharp.NES;
using RetroSharp.Z80Family;

/// <summary>
/// The program capacity that lets tests cross banks whatever their code size (#1298) does not
/// exist in the compiler that builds games. Only tests make a capacity other than the cartridge's:
/// no production method constructs or copies one, so production code can only pass on
/// <c>Cartridge</c> or null, whoever calls the internal entry points that take it (the command line
/// sees the targets' internals). No public member takes one, and no production project outside the
/// targets names the capacity or its entry points.
/// </summary>
public sealed class ProgramCapacityArchitectureTests
{
    private static readonly Type[] CapacityTypes = [typeof(Z80FamilyProgramCapacity), typeof(NesProgramCapacity)];

    // The projects that own a capacity: its definition, the ROM builders that honour it and the
    // internal compile entry points that pass it on.
    private static readonly string[] OwnerProjects =
    [
        "RetroSharp.Z80Family",
        "RetroSharp.GameBoy",
        "RetroSharp.MasterSystem",
        "RetroSharp.NES",
    ];

    // What production code outside the owners must never name.
    private static readonly string[] ForbiddenMentions =
    [
        nameof(Z80FamilyProgramCapacity),
        nameof(NesProgramCapacity),
        "WithProgramCapacity(",
        "programCapacity:",
    ];

    private static readonly IReadOnlyDictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    [Fact]
    public void No_public_api_takes_or_exposes_a_program_capacity()
    {
        Assert.All(CapacityTypes, type => Assert.False(type.IsPublic, $"{type.Name} is public."));
        var exposed = ProductionAssemblies()
            .SelectMany(assembly => assembly.GetExportedTypes())
            .SelectMany(type => type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(MentionsCapacity)
            .Select(member => $"{member.DeclaringType!.FullName}.{member.Name}")
            .ToArray();

        Assert.True(exposed.Length == 0, "Public members that take or expose a program capacity: " + string.Join(", ", exposed));
    }

    [Fact]
    public void Production_code_never_makes_a_capacity_other_than_the_cartridge()
    {
        var makers = ProductionAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !CapacityTypes.Contains(type))
            .SelectMany(type => type.GetMethods(AllDeclared).Cast<MethodBase>().Concat(type.GetConstructors(AllDeclared)))
            .Where(MakesCapacity)
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            makers.Length == 0,
            "Production methods that construct or copy a program capacity, which only tests may: " + string.Join(", ", makers));
    }

    [Fact]
    public void Only_the_targets_mention_a_program_capacity_in_production_code()
    {
        var root = TestRepository.Root();
        var mentions = Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .Where(directory => !Path.GetFileName(directory).EndsWith(".Tests", StringComparison.Ordinal)
                                && Path.GetFileName(directory) != "RetroSharp.TestSupport"
                                && !OwnerProjects.Contains(Path.GetFileName(directory)))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => ForbiddenMentions.Any(File.ReadAllText(path).Contains))
            .Select(path => Path.GetRelativePath(root, path))
            .ToArray();

        Assert.True(mentions.Length == 0, "Production code outside the targets mentions a program capacity: " + string.Join(", ", mentions));
    }

    [Fact]
    public void The_maker_check_sees_a_construction_and_a_copy()
    {
        Assert.True(MakesCapacity(typeof(ProgramCapacityArchitectureTests).GetMethod(nameof(MakeOne), AllDeclared)!));
        Assert.True(MakesCapacity(typeof(ProgramCapacityArchitectureTests).GetMethod(nameof(CopyOne), AllDeclared)!));
        Assert.False(MakesCapacity(typeof(ProgramCapacityArchitectureTests).GetMethod(nameof(PassOnTheCartridge), AllDeclared)!));
    }

    private const BindingFlags AllDeclared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static NesProgramCapacity MakeOne() => new() { R6BankProgramBytes = 64 };

    private static Z80FamilyProgramCapacity CopyOne() => Z80FamilyProgramCapacity.Cartridge with { UnbankedProgramBytes = 0 };

    private static Z80FamilyProgramCapacity PassOnTheCartridge() => Z80FamilyProgramCapacity.Cartridge;

    // The command line and every RetroSharp assembly it uses, the targets among them.
    private static IEnumerable<Assembly> ProductionAssemblies()
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Stack<AssemblyName>([new AssemblyName("RetroSharp.Cli")]);
        while (pending.TryPop(out var name))
        {
            if (name.Name is not { } simpleName
                || !simpleName.StartsWith("RetroSharp.", StringComparison.Ordinal)
                || found.ContainsKey(simpleName))
            {
                continue;
            }

            var assembly = Assembly.Load(name);
            found[simpleName] = assembly;
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                pending.Push(reference);
            }
        }

        Assert.Contains("RetroSharp.Z80Family", found.Keys);
        Assert.Contains("RetroSharp.NES", found.Keys);
        return found.Values;
    }

    private static bool MentionsCapacity(MemberInfo member) => member switch
    {
        MethodBase method => method.GetParameters().Any(parameter => IsCapacity(parameter.ParameterType))
                             || (method is MethodInfo info && IsCapacity(info.ReturnType)),
        PropertyInfo property => IsCapacity(property.PropertyType),
        FieldInfo field => IsCapacity(field.FieldType),
        _ => false,
    };

    private static bool IsCapacity(Type type) =>
        CapacityTypes.Contains(Nullable.GetUnderlyingType(type) ?? type);

    // Whether the method's IL constructs a capacity, copies one (a with expression clones it), or
    // sets one of its init properties.
    private static bool MakesCapacity(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return false;
        }

        var position = 0;
        while (position < il.Length)
        {
            var value = il[position] == 0xFE ? (short)(0xFE00 | il[position + 1]) : il[position];
            position += il[position] == 0xFE ? 2 : 1;
            var opCode = OpCodesByValue[value];
            if (opCode.OperandType == OperandType.InlineMethod
                && ResolveMethod(method, BitConverter.ToInt32(il, position)) is { } called
                && CapacityTypes.Contains(called.DeclaringType)
                && (called is ConstructorInfo || called.Name == "<Clone>$" || called.Name.StartsWith("set_", StringComparison.Ordinal)))
            {
                return true;
            }

            position += OperandSize(opCode, il, position);
        }

        return false;
    }

    private static MethodBase? ResolveMethod(MethodBase method, int token)
    {
        try
        {
            return method.Module.ResolveMethod(
                token,
                method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null,
                method.IsGenericMethod ? method.GetGenericArguments() : null);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static int OperandSize(OpCode opCode, byte[] il, int position) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (BitConverter.ToInt32(il, position) * 4),
        _ => 4,
    };
}
