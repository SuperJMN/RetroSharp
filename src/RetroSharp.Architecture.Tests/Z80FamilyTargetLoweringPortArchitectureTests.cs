namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using RetroSharp.GameBoy;
using RetroSharp.Z80Family;

// ADR 0004: the Z80-family language core reaches target hardware only through the target lowering
// port and its memory only through the core storage layout, so it can move into the Z80-family
// library unchanged.
public sealed class Z80FamilyTargetLoweringPortArchitectureTests
{
    private static readonly string[] CoreFiles =
    [
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.Calls.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.ControlFlow.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.Expressions.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.Functions.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.Storage.cs",
        "src/RetroSharp.Z80Family/LanguageCore/Z80FamilyLanguageCompiler.SdkStorage.cs",
        "src/RetroSharp.Z80Family/LanguageCore/IZ80FamilyTargetLowering.cs",
    ];

    private static readonly string[] HardwareTokens =
    [
        "GameBoy",
        "Game Boy",
        "GbBuilder",
        "ProgramCurrentBank",
        "ActualVisibleBank",
        "SelectRomBank",
        "sdkOperationLowerer",
        "SpriteDraw",
        "SdkAudioOperation",
        "sdkOperations",
        "sdkAudioOperations",
        "romLayout",
        "Banked",
        "Trampoline",
        "HelperLabel",
        "SpriteAssets",
        "WorldMap",
        "HitTop",
    ];

    [Fact]
    public void Language_core_reaches_target_hardware_only_through_the_port()
    {
        var root = TestRepository.Root();
        var leaks = CoreFiles
            .SelectMany(path =>
            {
                var source = File.ReadAllText(Path.Combine(root, path));
                return HardwareTokens
                    .Where(token => source.Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{path}: {token}");
            })
            .ToArray();

        Assert.Empty(leaks);
    }

    [Fact]
    public void Language_core_takes_locals_and_scratch_from_the_core_storage_layout()
    {
        var root = TestRepository.Root();

        Assert.All(CoreFiles, path =>
        {
            var source = File.ReadAllText(Path.Combine(root, path));
            Assert.DoesNotContain("MemoryLayout", source, StringComparison.Ordinal);
            // No literal work-RAM address ($C000-$DFFF) or Game Boy I/O register ($FF00-$FF7F) either.
            Assert.DoesNotMatch(@"0x[CD][0-9A-Fa-f]{3}\b", source);
            Assert.DoesNotMatch(@"0x[Ff][Ff][0-7][0-9A-Fa-f]\b", source);
        });
    }

    [Fact]
    public void Language_core_depends_only_on_neutral_types()
    {
        var core = typeof(Z80FamilyLanguageCompiler);
        var members = core.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => field.FieldType)
            .Concat(core.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => parameter.ParameterType));

        Assert.All(members.SelectMany(TypeAndArguments), type => Assert.NotEqual("RetroSharp.GameBoy", type.Namespace));
        Assert.Contains(core.GetFields(BindingFlags.Instance | BindingFlags.NonPublic), field => field.FieldType == typeof(Z80FamilyBuilder));
    }

    private static IEnumerable<Type> TypeAndArguments(Type type) =>
        type.IsGenericType
            ? type.GetGenericArguments().SelectMany(TypeAndArguments).Prepend(type)
            : type.IsArray ? TypeAndArguments(type.GetElementType()!).Prepend(type) : [type];

    [Fact]
    public void Target_lowering_port_speaks_only_language_types()
    {
        var port = typeof(IZ80FamilyTargetLowering);
        var types = port.GetMethods()
            .SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType))
            .Select(type => type.IsByRef ? type.GetElementType()! : type)
            .SelectMany(TypeAndArguments)
            .Distinct()
            .ToArray();

        Assert.All(types, type => Assert.True(
            type.Namespace is "System" or "RetroSharp.Parser" ||
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>),
            $"{port.Name} exposes {type.FullName}."));
        Assert.True(port.IsAssignableFrom(typeof(GameBoyRuntimeCompiler)));
    }
}
