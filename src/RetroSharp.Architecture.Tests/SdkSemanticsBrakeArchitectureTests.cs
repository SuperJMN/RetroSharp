namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Platformer2D;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using static ArchitectureSymbolAssertions;
using static SdkOperationFamilyLedger;

/// <summary>
/// The brake of ADR 0016 (D8): a change that adds SDK semantics to a target lowerer fails here. R1 places every
/// entry point in one family of <see cref="SdkOperationFamilyLedger"/>.
/// R2 to R5 check each migrated family over the roots, emitters and ports the ledger names for it, and R6 the span of
/// runtime memory each of its plans keeps state in.
/// </summary>
public sealed class SdkSemanticsBrakeArchitectureTests
{
    private const string Adr = "ADR 0016 (docs/adr/0016-sdk-semantics-once-emission-per-cpu-family.md)";

    // Every target and the assembly that lowers it; the Master System's builds the Game Gear too.
    private static readonly (string Target, Assembly Assembly)[] Targets =
    [
        ("gb", typeof(GameBoySdkOperationLowerer).Assembly),
        ("nes", typeof(NesSdkOperationLowerer).Assembly),
        ("sms", typeof(MasterSystemRomCompiler).Assembly),
        ("gg", typeof(MasterSystemRomCompiler).Assembly),
        ("md", typeof(MegaDrive.MegaDriveRomCompiler).Assembly),
    ];

    // The target assemblies, each named by the first target it builds.
    private static IEnumerable<(string Target, Assembly Assembly)> TargetAssemblies => Targets.DistinctBy(target => target.Assembly);

    // Mega Drive currently supports the sprite family only.
    private static IEnumerable<(string Target, Assembly Assembly)> GraphicsTargets(string family) =>
        TargetAssemblies.Where(target => target.Target != "md" || family == "Sprites");

    // A call name a target routes by: lower-case words joined by underscores.
    private static readonly Regex CallName = new("^[a-z0-9]+(_[a-z0-9]+)+$", RegexOptions.CultureInvariant);

    [Fact]
    public void The_brake_reads_the_lowering_of_every_supported_target()
    {
        RegisteredTargets.AssertEveryTargetHas(Targets.Select(target => target.Target), "The SDK semantics brake's target assembly (Targets in SdkSemanticsBrakeArchitectureTests)");
    }

    [Fact]
    public void Every_sdk_entry_point_sits_in_exactly_one_family_of_the_ledger()
    {
        var entryPoints = EntryPoints(TargetAssemblies.Select(target => target.Assembly));
        var placed = Families.SelectMany(family => family.Entries.Select(entry => (Entry: entry, Family: family.Name))).ToArray();
        var violations = entryPoints
            .Where(entry => placed.All(item => item.Entry != entry))
            .Select(entry =>
                $"{entry} belongs to no SDK operation family. A new SDK operation starts migrated ({Adr}, R1): write its "
                + "rules once in a layer-1 plan (RetroSharp.Sdk.Portable2D), its code in the CPU-family emitters and the "
                + $"hardware primitives they call, and list it in a migrated family of {nameof(SdkOperationFamilyLedger)}; "
                + "never write its semantics in a target lowerer. If it belongs to an area that D5 keeps per machine "
                + "(audio, scene activation, the frame boundary, the camera's set-up, its commit and streaming, the raw scroll and sprite "
                + "registers), list it in that per-machine family instead: its emission is the target's own, over the plans "
                + "the ledger names for it.")
            .Concat(placed
                .GroupBy(item => item.Entry, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => $"{group.Key} sits in families {string.Join(" and ", group.Select(item => item.Family))}; each entry point belongs to exactly one family."))
            .Concat(placed
                .Where(item => !entryPoints.Contains(item.Entry))
                .Select(item => $"{item.Entry}, listed in family {item.Family}, no longer exists; remove it from {nameof(SdkOperationFamilyLedger)}."))
            .Concat(Families
                .GroupBy(family => family.Name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => $"The ledger names two families {group.Key}; give each family one entry."));

        AssertNoViolations(violations);
    }

    // The names the brake walks from and stops at exist: each migrated family's roots, and the NES expression
    // compiler's entry points.
    [Fact]
    public void A_migrated_family_names_each_targets_roots()
    {
        var violations = new List<string>();
        foreach (var family in MigratedFamilies)
        {
            violations.AddRange(GraphicsTargets(family.Name)
                .Where(target => family.Roots.All(root => !BelongsToTarget(root.Type.Assembly, target.Assembly)))
                .Select(target => $"Migrated family {family.Name} names no root on {target.Target}; name the target methods that handle it, so R2 and R3 check them ({Adr}, D8)."));
            violations.AddRange(family.Roots
                .Where(root => RootMethods(root).Length == 0)
                .Select(root => $"Root {TypeName(root.Type)}.{root.Method} of migrated family {family.Name} no longer exists; name the method that now handles the family."));
            if (family.Emitters.Length == 0 || family.Ports.Length == 0)
            {
                violations.Add($"Migrated family {family.Name} names no emitter or no primitives port; its code lives in CPU-family emitters that reach the target through D3.2 ports ({Adr}, D3).");
            }
        }

        violations.AddRange(NesExpressionCompilerEntryPoints
            .Where(name => typeof(NesRuntimeCompiler).GetMethods(DeclaredMembers).All(method => method.Name != name))
            .Select(name =>
                $"{nameof(NesRuntimeCompiler)}.{name}, where the brake's walk stops as the NES expression compiler, no longer exists; "
                + $"name the method that now evaluates an expression in {nameof(NesExpressionCompilerEntryPoints)} ({Adr}, D8)."));

        AssertNoViolations(violations);
    }

    // The target methods that handle the family and every method of its emitters, which hold the family's semantics
    // once for each CPU family (D3.1) and so throw the plans' refusals as well.
    [Fact]
    public void Target_code_that_handles_a_migrated_family_throws_the_plans_refusals()
    {
        var violations = MigratedFamilies.SelectMany(family => HandlingMethods(family)
            .Concat(family.Emitters.SelectMany(WithNestedTypes).SelectMany(ExecutableMembers))
            .Select(method => (Method: method, Text: ConstructedExceptions(method).Select(OwnText).OfType<string>().FirstOrDefault()))
            .Where(item => item.Text is not null)
            .Select(item =>
                $"{MethodId(item.Method)} handles migrated family {family.Name} and refuses with text of its own (\"{item.Text}\"). Put the "
                + $"check and its text in the plan ({string.Join(", ", family.Plans.Select(TypeName))}) and throw the plan's refusal; an invariant "
                + $"that reports a compiler defect throws InternalCompilerError ({Adr}, D2.5, R2)."));

        AssertNoViolations(violations);
    }

    [Fact]
    public void Z80_family_roots_of_a_migrated_family_call_its_emitter_and_only_primitives_emit()
    {
        var violations = new List<string>();
        foreach (var family in MigratedFamilies)
        {
            foreach (var root in family.Roots.Where(root => IsZ80Target(root.Type)))
            {
                var calls = RootMethods(root).SelectMany(OwnCalls).ToArray();
                if (!calls.Any(call => IsEmitter(family, call)))
                {
                    violations.Add(
                        $"{TypeName(root.Type)}.{root.Method} handles migrated family {family.Name} without calling its emitters "
                        + $"({string.Join(", ", family.Emitters.Select(TypeName))}); it calls them and plumbs their arguments ({Adr}, D3.1, R3).");
                }

                violations.AddRange(calls
                    .Where(call => call.DeclaringType!.Assembly == root.Type.Assembly && !IsPlumbing(family, call))
                    .DistinctBy(MethodId)
                    .Select(call =>
                        $"{TypeName(root.Type)}.{root.Method} handles migrated family {family.Name} and calls {MethodId(call)}, which is neither "
                        + "its emitter nor a D4 primitive: the root calls the emitter and plumbs its arguments (primitives, constructors, property "
                        + $"getters and auto-property setters), so move that code into the emitter, or into a primitive if it is hardware ({Adr}, D3.1, R3)."));
            }

            violations.AddRange(HandlingMethods(family)
                .Where(method => IsZ80Target(method.DeclaringType!))
                .Select(method => (Method: method, Helper: CalledMethods(method).FirstOrDefault(call =>
                    typeof(Z80FamilyBuilder).IsAssignableFrom(call.DeclaringType)
                    || typeof(IZ80FamilyCodeBuilder).IsAssignableFrom(call.DeclaringType))))
                .Where(item => item.Helper is not null)
                .Select(item =>
                    $"{MethodId(item.Method)} emits instructions ({item.Helper!.Name}) for migrated family {family.Name}. On the Z80 family only the "
                    + $"family emitters and the D4 primitives (types implementing {string.Join(", ", family.Ports.Select(TypeName))}, or another migrated family's port) call "
                    + $"{nameof(Z80FamilyBuilder)}; move the code into the emitter, or into a primitive if it is hardware ({Adr}, D3.1, D4, R3)."));
            violations.AddRange(family.Ports
                .SelectMany(port => port.GetMethods())
                .Select(method => (Method: method, Plan: ParameterTypes(method).FirstOrDefault(type => family.Plans.Any(plan => IsOwnedBy(type, plan)))))
                .Where(item => item.Plan is not null)
                .Select(item =>
                    $"{MethodId(item.Method)}, a primitive of {family.Name}, takes the layer-1 plan {TypeName(item.Plan!)}. A primitive does what the "
                    + $"hardware needs and decides no SDK behaviour; pass it what the emitter computed from the plan ({Adr}, D4, R3)."));
        }

        AssertNoViolations(violations);
    }

    [Fact]
    public void Family_emitters_live_in_a_cpu_family_home_and_reach_targets_only_through_their_ports()
    {
        var violations = new List<string>();
        foreach (var family in MigratedFamilies)
        {
            violations.AddRange(family.Ports
                .Where(port => !port.IsInterface)
                .Select(port => $"{TypeName(port)}, a primitives port of {family.Name}, is not an interface; emitters reach the targets through D3.2 interfaces ({Adr}, D3.2, R4)."));
            foreach (var emitter in family.Emitters)
            {
                if (emitter.Assembly != typeof(Z80FamilyBuilder).Assembly
                    && emitter.Assembly != typeof(Portable2DZ80FamilyLowering).Assembly
                    && emitter.Assembly != typeof(NesSdkOperationLowerer).Assembly)
                {
                    violations.Add($"{TypeName(emitter)}, an emitter of {family.Name}, lives in {emitter.Assembly.GetName().Name}; a family emitter lives in RetroSharp.Z80Family, RetroSharp.Sdk.Portable2D.Z80Family or RetroSharp.NES ({Adr}, D3.1, R4).");
                }

                violations.AddRange(WithNestedTypes(emitter)
                    .SelectMany(ExecutableMembers)
                    .SelectMany(CalledMethods)
                    .Where(call => call.DeclaringType is { IsInterface: false } type && family.Ports.Any(port => port.IsAssignableFrom(type)))
                    .Select(call =>
                        $"{TypeName(emitter)}, an emitter of {family.Name}, calls {MethodId(call)}, an implementation of its primitives port; "
                        + $"call the primitive through the D3.2 interface ({Adr}, D3.2, R4).")
                    .Distinct(StringComparer.Ordinal));
            }
        }

        AssertNoViolations(violations);
    }

    [Fact]
    public void The_z80_language_core_references_no_family_emitter()
    {
        Type[] core = [typeof(Z80FamilyLanguageCompiler), typeof(IZ80FamilyTargetLowering)];
        var violations = MigratedFamilies.SelectMany(family => core
            .SelectMany(WithNestedTypes)
            .SelectMany(type => ReferencedTypes(type).Select(referenced => (Type: type, Referenced: referenced)))
            .Where(item => family.Emitters.Any(emitter => IsOwnedBy(item.Referenced, emitter)))
            .Select(item =>
                $"{TypeName(item.Type)}, of the Z80 language core, references {TypeName(item.Referenced)}, an emitter of {family.Name}. A call "
                + $"goes from the core through {nameof(IZ80FamilyTargetLowering)} to the target, which calls the emitter ({Adr}, D3.6, R5).")
            .Distinct(StringComparer.Ordinal));

        AssertNoViolations(violations);
    }

    [Fact]
    public void Each_target_places_a_migrated_plans_state_first_in_its_block_and_its_scratch_right_after()
    {
        var violations = new List<string>();
        foreach (var family in MigratedFamilies)
        {
            foreach (var span in family.Spans)
            {
                var plan = TypeName(span.Plan);
                if (span.Fields.Sum(field => field.Bytes) != span.StateBytes)
                {
                    violations.Add($"The span of {plan} in {nameof(SdkOperationFamilyLedger)} names fields of {span.Fields.Sum(field => field.Bytes)} bytes, and the plan keeps {span.StateBytes}; name the fields that hold the plan's state ({Adr}, D2.4, R6).");
                }

                violations.AddRange(GraphicsTargets(family.Name)
                    .Where(target => span.Blocks.All(block => !BelongsToTarget(block.Assembly, target.Assembly)))
                    .Select(target => $"Migrated family {family.Name} names no layout block of {target.Target} for the span of {plan}; name the block that places it ({Adr}, D2.4, R6)."));
                violations.AddRange(span.Blocks.SelectMany(block => SpanViolations(span, block)));
            }
        }

        AssertNoViolations(violations);
    }

    [Fact]
    public void An_own_error_text_is_a_sentence_that_reports_no_compiler_defect()
    {
        var sentences = ExecutableMembers(typeof(ErrorTexts))
            .SelectMany(ConstructedExceptions)
            .Select(OwnText)
            .OfType<string>();
        Assert.Equal("Scene.SetTile draws tile number past the tile set.", Assert.Single(sentences));
    }

    /// <summary>
    /// Every entry point a catalog lists: each target intrinsic, lowering hook of
    /// the bundled plugins, Portable2D resource declaration and each call a Z80-family target routes
    /// by name: the call names its <c>IZ80FamilyTargetLowering.TryEmit...Call</c> methods compare a string with.
    /// A literal they only pass on, such as a label, is no call.
    /// </summary>
    private static IReadOnlyCollection<string> EntryPoints(IEnumerable<Assembly> targets) =>
        Intrinsics(Enum.GetValues<TargetIntrinsicOperation>())
            .Concat(Resources(Portable2DPlugin.Create().ResourceDeclarations.Select(resource => resource.ResourceId).ToArray()))
            .Concat(Hooks(Portable2DPlugin.Create().TargetLoweringHooks
                .Concat(Platformer2DPlugin.Create().TargetLoweringHooks)
                .Select(hook => hook.OperationId)
                .Distinct(StringComparer.Ordinal)
                .ToArray()))
            .Concat(Calls(targets
                .SelectMany(assembly => assembly.GetTypes())
                .Where(type => type is { IsInterface: false, IsAbstract: false } && typeof(IZ80FamilyTargetLowering).IsAssignableFrom(type))
                .Select(type => type.GetInterfaceMap(typeof(IZ80FamilyTargetLowering)))
                .SelectMany(map => map.TargetMethods.Where((_, index) =>
                    map.InterfaceMethods[index].Name is var name && name.StartsWith("TryEmit", StringComparison.Ordinal) && name.EndsWith("Call", StringComparison.Ordinal)))
                .SelectMany(ComparedStrings)
                .Where(name => CallName.IsMatch(name))
                .Distinct(StringComparer.Ordinal)
                .ToArray()))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// How a target's layout <paramref name="block"/> breaks R6 for <paramref name="span"/>: the span's fields follow each
    /// other from its first, no other address of the block lies in the span or before it, and the block's first address
    /// past the span starts the scratch right after it. An address outside the span that the block shares with another
    /// block of its layout is scratch it borrows from that block, such as the NES change scratch in Scene.Collect's
    /// bytes, and is not its own; inside the span no address but the span's fields is allowed, borrowed or not.
    /// </summary>
    private static IEnumerable<string> SpanViolations(SdkPlanSpan span, Type block)
    {
        var name = $"{TypeName(block)} ({TypeName(span.Plan)}, {Adr}, D2.4, R6)";
        var addresses = Addresses(block);
        if (span.Fields.FirstOrDefault(field => !addresses.ContainsKey(field.Field)) is { Field: { } missing })
        {
            yield return $"{name} has no address {missing}; place the plan's state in the fields the ledger names.";
            yield break;
        }

        var start = addresses[span.Fields[0].Field];
        var next = start;
        foreach (var (field, bytes) in span.Fields)
        {
            if (addresses[field] != next)
            {
                yield return $"{name} places {field} at {addresses[field]:X4}, and the span puts it at {next:X4}, right after the field before it.";
            }

            next += bytes;
        }

        var borrowed = IsDynamicRamBlock(block)
            ? []
            : block.DeclaringType!.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
                .Where(other => other != block)
                .SelectMany(other => Addresses(other).Values)
                .ToHashSet();
        var own = addresses
            .Where(address => span.Fields.All(field => field.Field != address.Key))
            .Where(address => !borrowed.Contains(address.Value) || (address.Value >= start && address.Value < next))
            .ToArray();
        foreach (var (field, address) in own.Where(address => address.Value < next).OrderBy(address => address.Value))
        {
            yield return $"{name} places {field} at {address:X4}, {(address < start ? "before" : "inside")} the plan's span {start:X4}-{next - 1:X4}; the span comes first and holds only the plan's state.";
        }

        if (own.Where(address => address.Value >= next).Select(address => address.Value).DefaultIfEmpty(next).Min() is var scratch && scratch != next)
        {
            yield return $"{name} starts its scratch at {scratch:X4}, past the end of the plan's span at {next:X4}; the scratch follows the span right after it.";
        }
    }

    private static bool IsDynamicRamBlock(Type block) => typeof(RamBlock).IsAssignableFrom(block);

    // The addresses a layout block names: its static byte/word constants, or (for library-reserved dynamic RAM blocks)
    // those of its fields in a block placed at zero.
    private static Dictionary<string, int> Addresses(Type block)
    {
        if (IsDynamicRamBlock(block))
        {
            var fields = new RamBlockFields("test");
            var instance = Activator.CreateInstance(block, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, binder: null, [fields], culture: null);
            fields.Place(0);
            return block.GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.PropertyType == typeof(RamField))
                .ToDictionary(property => property.Name, property => (int)(ushort)(RamField)property.GetValue(instance)!, StringComparer.Ordinal);
        }

        return block.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && (field.FieldType == typeof(ushort) || field.FieldType == typeof(byte)))
            .ToDictionary(field => field.Name, field => Convert.ToInt32(field.GetRawConstantValue()), StringComparer.Ordinal);
    }

    private static IEnumerable<SdkOperationFamily> MigratedFamilies => Families.Where(family => family.Status == SdkFamilyStatus.Migrated);

    private static bool BelongsToTarget(Assembly candidate, Assembly targetAssembly) =>
        candidate == targetAssembly
        || (targetAssembly == typeof(GameBoySdkOperationLowerer).Assembly && candidate == typeof(Portable2DGameBoyExtension).Assembly)
        || (targetAssembly == typeof(MasterSystemRomCompiler).Assembly && candidate == typeof(Portable2DMasterSystemExtension).Assembly)
        || (targetAssembly == typeof(MegaDrive.MegaDriveRomCompiler).Assembly && candidate == typeof(Sdk.Portable2D.MegaDrive.MegaDriveSprites).Assembly)
        || (targetAssembly == typeof(NesSdkOperationLowerer).Assembly && candidate == typeof(Portable2DNesExtension).Assembly);

    private static bool IsZ80Target(Type type) =>
        type.Assembly == typeof(GameBoySdkOperationLowerer).Assembly
        || type.Assembly == typeof(Portable2DGameBoyExtension).Assembly
        || type.Assembly == typeof(MasterSystemRomCompiler).Assembly
        || type.Assembly == typeof(Portable2DMasterSystemExtension).Assembly;

    private static MethodBase[] RootMethods(SdkFamilyRoot root) =>
        root.Type.GetMethods(DeclaredMembers).Where(method => method.Name == root.Method).ToArray<MethodBase>();

    /// <summary>
    /// The target methods that handle a migrated family (ADR 0016, D8): its roots and every method of their target they
    /// reach. The walk stops at the D4 primitives, every method of a type that implements a port of any migrated family;
    /// at the CPU's instruction builder, which encodes instructions and keeps no SDK semantics; and at the expression
    /// compiler a root evaluates the family's arguments with. The Z80 family's lives in the language core, outside the
    /// target, which the root passes to the emitter; the NES's is reached through the entry points that
    /// <see cref="NesExpressionCompilerEntryPoints"/> names, and any other method of <see cref="NesRuntimeCompiler"/> is
    /// walked.
    /// </summary>
    private static IReadOnlyCollection<MethodBase> HandlingMethods(SdkOperationFamily family)
    {
        var reached = new Dictionary<(Module, int), MethodBase>();
        var pending = new Stack<(MethodBase Method, Assembly Target)>(family.Roots.SelectMany(root => RootMethods(root).Select(method => (method, root.Type.Assembly))));
        while (pending.TryPop(out var item))
        {
            var method = Definition(item.Method);
            if (method.DeclaringType is not { } type
                || type.Assembly != item.Target
                || MigratedFamilies.Any(migrated => IsPrimitive(migrated, type))
                || typeof(Z80FamilyBuilder).IsAssignableFrom(type)
                || typeof(IZ80FamilyCodeBuilder).IsAssignableFrom(type)
                || type == typeof(PrgBuilder)
                || !reached.TryAdd((method.Module, method.MetadataToken), method))
            {
                continue;
            }

            foreach (var called in CalledMethods(method).Where(call => !IsNesExpressionCompiler(call)))
            {
                pending.Push((called, item.Target));
            }
        }

        return reached.Values;
    }

    // The methods of NesRuntimeCompiler that evaluate an expression, where the walk stops. Only these: another method
    // that takes an expression, such as an SDK call's own check, is walked.
    private static readonly string[] NesExpressionCompilerEntryPoints = ["LoadByteArgument", "LoadWordArgument"];

    private static bool IsNesExpressionCompiler(MethodBase method) =>
        method.DeclaringType == typeof(NesRuntimeCompiler) && NesExpressionCompilerEntryPoints.Contains(method.Name, StringComparer.Ordinal);

    // What a root calls itself, its lambdas and local functions included.
    private static IEnumerable<MethodBase> OwnCalls(MethodBase method) =>
        CalledMethods(method).SelectMany(call => call.DeclaringType is { } type && type.Assembly == method.DeclaringType!.Assembly && IsCompilerGenerated(call)
            ? OwnCalls(call)
            : [call]);

    private static bool IsEmitter(SdkOperationFamily family, MethodBase call) =>
        call.DeclaringType is { } type && family.Emitters.Any(emitter => IsOwnedBy(type, emitter));

    // Argument plumbing of a root (R3): a D4 primitive, a constructor, a property getter, an auto-property setter, or a
    // factory that returns one of the family's emitters or ports. A setter with a body of its own could hide logic.
    private static bool IsPlumbing(SdkOperationFamily family, MethodBase call) =>
        IsPrimitive(family, call.DeclaringType!)
        || call.IsConstructor
        || (call.IsSpecialName && call.Name.StartsWith("get_", StringComparison.Ordinal))
        || (call.IsSpecialName && call.Name.StartsWith("set_", StringComparison.Ordinal) && IsCompilerGenerated(call))
        || (call is MethodInfo { ReturnType: var returned } && (family.Emitters.Contains(returned) || family.Ports.Any(port => port.IsAssignableFrom(returned))));

    private static bool IsPrimitive(SdkOperationFamily family, Type type) =>
        family.Ports.Any(port => port.IsAssignableFrom(type)) || (IsCompilerGenerated(type) && type.DeclaringType is { } outer && IsPrimitive(family, outer));

    private static MethodBase Definition(MethodBase method) =>
        method is MethodInfo { IsGenericMethod: true, IsGenericMethodDefinition: false } generic ? generic.GetGenericMethodDefinition() : method;

    private static IEnumerable<Type> ReferencedTypes(Type type) =>
        ExecutableMembers(type)
            .SelectMany(member => CalledMethods(member).Select(call => call.DeclaringType)
                .Concat(ReferencedFields(member).Select(field => field.DeclaringType))
                .Concat(member is MethodInfo method ? method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType) : []))
            .Concat(type.GetFields(DeclaredMembers).Select(field => field.FieldType))
            .OfType<Type>()
            .SelectMany(MentionedTypes);

    // An InternalCompilerError reports a compiler defect, not a refusal of the program, so it never has text of its own.
    private static string? OwnText((Type Exception, IReadOnlyList<string> Literals) exception) =>
        !typeof(InternalCompilerError).IsAssignableFrom(exception.Exception)
        && exception.Literals.FirstOrDefault(text => text.Contains(' ', StringComparison.Ordinal)) is { } text
            ? text
            : null;

    private static IEnumerable<Type> ParameterTypes(MethodBase method) =>
        method.GetParameters().SelectMany(parameter => MentionedTypes(parameter.ParameterType));

    /// <summary>The type and the types it is built from: array, pointer and reference elements and generic arguments.</summary>
    private static IEnumerable<Type> MentionedTypes(Type type) =>
        (type.HasElementType ? MentionedTypes(type.GetElementType()!) : [])
            .Concat(type.IsGenericType ? type.GetGenericArguments().SelectMany(MentionedTypes) : [])
            .Prepend(type);

    private static IEnumerable<Type> WithNestedTypes(Type type) =>
        type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(WithNestedTypes).Prepend(type);

    private static bool IsCompilerGenerated(MemberInfo member) =>
        member.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || member.Name.StartsWith('<');

    /// <summary>
    /// A method named by its declaring type, without namespace, and its name; partial classes share it, and a local
    /// function or lambda counts as the method the compiler moved it out of.
    /// </summary>
    private static string MethodId(MethodBase method)
    {
        var name = method.Name;
        var type = method.DeclaringType!;
        while (IsCompilerGenerated(type) && type.DeclaringType is { } outer)
        {
            type = outer;
        }

        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var end)
        {
            name = name[1..end];
        }

        return $"{TypeName(type)}.{name}";
    }

    private static string TypeName(Type type) => type.DeclaringType is { } outer ? $"{TypeName(outer)}.{type.Name}" : type.Name;

    private static void AssertNoViolations(IEnumerable<string> violations)
    {
        var list = violations.ToArray();
        Assert.True(list.Length == 0, string.Join(Environment.NewLine, list));
    }

    private const BindingFlags DeclaredMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // A sentence counts; a label, a plan's refusal and an InternalCompilerError invariant do not.
    private static class ErrorTexts
    {
        public static Exception Refuse(int tile, string label) => tile switch
        {
            0 => new InvalidOperationException("Scene.SetTile draws tile number past the tile set."),
            1 => new InvalidOperationException(label + "_overflow"),
            2 => new InvalidOperationException(WorldTileChanges.WorldlessRefusal(label)),
            _ => new InternalCompilerError($"Tile {tile} passed the plan's check."),
        };
    }
}
