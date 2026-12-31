# ADR 0003: SDK Plugin ABI Compatibility Policy and Binary Surface

- Status: Accepted
- Date: 2026-09-21

## Context

RetroSharp SDK plugins provide compile-time extensions (asset importers, syntax
transformations, resource descriptors, and target-lowering hooks) loaded into
the compiler process. At the time of the decision, before the #946
implementation:
- The host verifies the nominal ABI identifier
  `RequiredCompilerAbi == "sdk-plugin-static-v1"`, but only **after** loading
  the assembly, locating the type, instantiating `ISdkPluginEntryPoint`, and
  invoking `CreateDescriptor()`.
- Managed plugin code executes before verifying whether the plugin assembly was built against a compatible contract.
- If a plugin was compiled against an incompatible version of
  `RetroSharp.Sdk.Plugin.Abstractions`, assembly loading or type instantiation
  fails with opaque runtime exceptions (`TypeLoadException`,
  `MissingMethodException`).
- At the time of this decision, `RetroSharp.Sdk.Plugin.Abstractions` was a
  non-packable `net10.0` project containing both generic plugin mechanisms and
  tightly coupled Portable2D contracts. #950 packages it as an experimental
  authoring contract.
- Compatibility fields in `SdkPluginCompatibilityDescriptor`
  (`MinimumCompilerVersion`, `MaximumCompilerVersion`, `MigrationAliases`) are
  stored but not systematically enforced as a preflight validation gate.
- Plugins are trusted development-time code executing in-process; preflight is a declarative compatibility and coherence check, not an OS sandbox.

Issue #907 mandates establishing an explicit binary surface inventory and selecting a rigorous compatibility policy between exact ABI, SemVer, or mandatory recompilation.

## Decision

### 1. Explicit Binary Surface Inventory of `RetroSharp.Sdk.Plugin.Abstractions`

The binary contract exposed by `RetroSharp.Sdk.Plugin.Abstractions` consisted, when this ADR was accepted, of 107 public exported types under namespace `RetroSharp.Sdk.Plugin`.

#### A. Deterministic Command to Regenerate the Inventory

The surface inventory is deterministically regenerable from a clean checkout using standard .NET 10 tooling and a self-contained temporary script outside the repository:

```bash
dotnet build src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj -c Release

# Inspect exported types using an autonomous temporary script outside the repository:
TMP_DIR=$(mktemp -d)
cat << 'EOF' > "$TMP_DIR/Program.cs"
#pragma warning disable IL2026, IL2070, IL2075
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

var assemblyPath = Path.GetFullPath(args[0]);
var assembly = Assembly.LoadFrom(assemblyPath);
var exportedTypes = assembly.GetExportedTypes().OrderBy(TypeName, StringComparer.Ordinal).ToArray();
Console.WriteLine($"Total exported types: {exportedTypes.Length}");
foreach (var type in exportedTypes)
{
    var interfaces = type.GetInterfaces().Select(TypeName).OrderBy(name => name, StringComparer.Ordinal);
    Console.WriteLine($"TYPE {TypeName(type)} | kind={TypeKind(type)} | base={TypeName(type.BaseType)} | interfaces=[{string.Join(", ", interfaces)}]");

    foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                 .OrderBy(ConstructorSignature, StringComparer.Ordinal))
    {
        Console.WriteLine($"  CTOR {ConstructorSignature(constructor)}");
    }

    foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                 .OrderBy(PropertySignature, StringComparer.Ordinal))
    {
        Console.WriteLine($"  PROPERTY {PropertySignature(property)}");
    }

    foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                 .OrderBy(FieldSignature, StringComparer.Ordinal))
    {
        Console.WriteLine($"  FIELD {FieldSignature(field)}");
    }

    foreach (var @event in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                 .OrderBy(EventSignature, StringComparer.Ordinal))
    {
        Console.WriteLine($"  EVENT {EventSignature(@event)}");
    }

    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                 .Where(method => !method.IsSpecialName)
                 .OrderBy(MethodSignature, StringComparer.Ordinal))
    {
        Console.WriteLine($"  METHOD {MethodSignature(method)}");
    }

    if (type.IsEnum)
    {
        var underlyingType = Enum.GetUnderlyingType(type);
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                     .OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            Console.WriteLine($"  ENUM {field.Name} = {ValueText(field.GetRawConstantValue(), underlyingType)}");
        }
    }

    if (IsDelegate(type))
    {
        var invoke = type.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
        Console.WriteLine($"  DELEGATE Invoke {MethodSignature(invoke)}");
    }
}

static bool IsDelegate(Type type) => type.BaseType == typeof(MulticastDelegate);

static string TypeKind(Type type)
{
    if (type.IsEnum) return "enum";
    if (IsDelegate(type)) return "delegate";
    if (type.IsInterface) return "interface";
    if (type.IsValueType) return IsRecordStruct(type) ? "record struct" : "struct";
    return IsRecordClass(type) ? "record class" : "class";
}

static bool IsRecordClass(Type type) =>
    type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is not null;

static bool IsRecordStruct(Type type) =>
    type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly) is not null;

static string TypeName(Type? type)
{
    if (type is null) return "<none>";
    if (type.IsByRef) return $"{TypeName(type.GetElementType())}&";
    if (type.IsPointer) return $"{TypeName(type.GetElementType())}*";
    if (type.IsArray) return $"{TypeName(type.GetElementType())}[{new string(',', type.GetArrayRank() - 1)}]";
    if (type.IsGenericParameter) return type.Name;

    var name = type.Name;
    var tick = name.IndexOf('`');
    if (tick >= 0) name = name[..tick];
    var prefix = type.IsNested ? $"{TypeName(type.DeclaringType)}." : string.IsNullOrEmpty(type.Namespace) ? string.Empty : $"{type.Namespace}.";
    if (!type.IsGenericType) return prefix + name;

    var arguments = type.GetGenericArguments();
    if (type.IsNested)
    {
        var declaringArguments = type.DeclaringType!.GetGenericArguments().Length;
        arguments = arguments.Skip(declaringArguments).ToArray();
    }

    return $"{prefix}{name}<{string.Join(", ", arguments.Select(TypeName))}>";
}

static string ConstructorSignature(ConstructorInfo constructor) =>
    $"{TypeName(constructor.DeclaringType)}({ParametersText(constructor.GetParameters())})";

static string PropertySignature(PropertyInfo property) =>
    $"{TypeName(property.PropertyType)} {property.Name}{(property.GetIndexParameters().Length == 0 ? string.Empty : $"[{ParametersText(property.GetIndexParameters())}]")} {{ {(property.GetMethod is null ? string.Empty : "get; ")}{(property.SetMethod is null ? string.Empty : "set; ")} }}";

static string FieldSignature(FieldInfo field) =>
    $"{TypeName(field.FieldType)} {field.Name}{(field.IsLiteral ? $" = {ValueText(field.GetRawConstantValue(), field.FieldType)}" : string.Empty)}";

static string EventSignature(EventInfo @event) =>
    $"{TypeName(@event.EventHandlerType)} {@event.Name}";

static string MethodSignature(MethodInfo method)
{
    var genericArguments = method.IsGenericMethod
        ? $"<{string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name))}>"
        : string.Empty;
    return $"{TypeName(method.ReturnType)} {method.Name}{genericArguments}({ParametersText(method.GetParameters())})";
}

static string ParametersText(IEnumerable<ParameterInfo> parameters) =>
    string.Join(", ", parameters.Select(ParameterText));

static string ParameterText(ParameterInfo parameter)
{
    var modifier = parameter.ParameterType.IsByRef
        ? parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref "
        : string.Empty;
    var optional = parameter.IsOptional ? $" optional = {ValueText(parameter.DefaultValue, parameter.ParameterType)}" : string.Empty;
    return $"{modifier}{TypeName(parameter.ParameterType)} {parameter.Name}{optional}";
}

static string ValueText(object? value, Type declaredType)
{
    if (value is null) return "null";
    if (value == Missing.Value || value == DBNull.Value) return "<missing>";
    if (value is string text) return $"\"{Escape(text)}\"";
    if (value is char character) return $"'{Escape(character.ToString())}'";
    if (value is bool boolean) return boolean ? "true" : "false";
    if (value is float single && float.IsNaN(single)) return "NaN";
    if (value is float positiveSingle && float.IsPositiveInfinity(positiveSingle)) return "Infinity";
    if (value is float negativeSingle && float.IsNegativeInfinity(negativeSingle)) return "-Infinity";
    if (value is double number && double.IsNaN(number)) return "NaN";
    if (value is double positiveNumber && double.IsPositiveInfinity(positiveNumber)) return "Infinity";
    if (value is double negativeNumber && double.IsNegativeInfinity(negativeNumber)) return "-Infinity";
    return value is IFormattable formattable
        ? formattable.ToString(null, CultureInfo.InvariantCulture) ?? "<null>"
        : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "<null>";
}

static string Escape(string value)
{
    var builder = new StringBuilder(value.Length);
    foreach (var character in value)
    {
        builder.Append(character switch
        {
            '\\' => "\\\\",
            '\"' => "\\\"",
            '\'' => "\\'",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            _ when char.IsControl(character) => $"\\u{(int)character:x4}",
            _ => character.ToString()
        });
    }
    return builder.ToString();
}
EOF
dotnet run "$TMP_DIR/Program.cs" -- src/RetroSharp.Sdk.Plugin.Abstractions/bin/Release/net10.0/RetroSharp.Sdk.Plugin.Abstractions.dll
rm -rf "$TMP_DIR"
```

The command writes the full regenerated binary-surface inventory to standard output.

#### B. Explicit Rules of Change

- **Breaking Contract Changes**: Any addition, deletion, or modification of any
  public type, constructor parameter, property, method signature, record
  positional parameter, enum member, or delegate hook in
  `RetroSharp.Sdk.Plugin.Abstractions` constitutes a breaking ABI change and
  requires incrementing `ContractVersion` (e.g., from `0.1.0-preview.1` to
  `0.2.0-preview.1`).
- **Internal Compiler Independence**: Internal compiler changes, refactorings,
  optimizations, and bug fixes across `RetroSharp.Cli`,
  `RetroSharp.Language.Frontend`, `RetroSharp.Sdk.Frontend`,
  `RetroSharp.Sdk.CompilerModel`, `RetroSharp.GameBoy`, or `RetroSharp.NES` that
  do not modify `RetroSharp.Sdk.Plugin.Abstractions` do **not** increment
  `ContractVersion`.
- **Experimental Status in V1**: The entire surface remains
  **experimental**. In V1, RetroSharp does not guarantee binary compatibility
  across minor or patch versions of `ContractVersion`. Loose SemVer matching is
  rejected. Exact contract version match is enforced.
- **Future ABI Intervals**: Broadening compatibility to ABI intervals requires a subsequent explicit decision supported by historic binary test fixtures.
- **Historical Fields Policy**:
  - `MinimumCompilerVersion` and `MaximumCompilerVersion`: When declared in `retrosharp-package.json` or descriptor metadata, the host validates them as additional constraints during preflight.
  - `MigrationAliases`: Stored strictly as informative metadata. It does not automatically rewrite imports or activate aliases.

#### C. Surface Categories

1. **Entry Point and Descriptor Model**:
   - `ISdkPluginEntryPoint`: Root interface requiring `SdkPluginDescriptor CreateDescriptor()`.
   - `SdkPluginDescriptor`: Primary descriptor record exposing constructors (one
     constructor since #1438), properties (`Id`, `Version`,
     `RequiredCompilerAbi`, `SourcePackage`, `ResourceDeclarations`,
     `Operations`, `Capabilities`, `AssetImporters`,
     `Validators`, `TargetLoweringHooks`, `Compatibility`,
     `ProgramAnalyzers`, `StorageGroups`), resolution helpers
     (`TryResolveOperation`, `ValidatorsFor`, `Owns`), and the constant
     `StaticCompilerAbi = "sdk-plugin-static-v2"`.
   - `SdkPluginSourcePackageDescriptor`: Record (`ImportPath`, `Source`).
   - `SdkPluginCompatibilityDescriptor`: Record (`MinimumCompilerVersion`, `MaximumCompilerVersion`, `MigrationAliases`, `Unspecified`).
   - `SdkPluginCapabilityDescriptor`: Record (`CapabilityId`).
   - `SdkPluginStorageGroupDescriptor`: Record (`Type`, `Name`, `SlotsField`):
     a type of the library's source, by namespace and name, the name the
     storage report and a build error give a variable of it, and, for a pool,
     the array field whose elements are its slots (null: shown whole).

2. **Resource Declarations**:
   - `SdkPluginResourceDeclarationDescriptor`: Resource record (`ResourceId`,
     `Factory`, `DeclarationType`, `Forms`, `ConsumedResources`, `Statement`,
     `BlockLocal`). A library's compile-time assembly binds a named resource
     (#3424).
   - Resource Metadata Types: `SdkPluginResourceOperandDescriptor`,
     `SdkPluginResourceOperandRole` (`AssetPath`, `CompileTimeConstant`,
     `PaletteLimit`, `Text`, `Resource`), `SdkPluginResourceFormDescriptor`.

3. **Operations, Effects, and Validators**:
   - `SdkPluginOperationDescriptor`: Operation contract record (`OperationId`,
     `ReturnKind`, `RuntimeArity`, `CallKind`, `CompileTimeOperands`,
     `RequiredCapabilities`, `Effect`, `Arity`).
   - Operation Enums: `SdkPluginOperationCallKind` (`Statement`, `Value`),
     `SdkPluginReturnKind` (`Void`, `U8`, `I16`), `SdkPluginOperandRole`
     (`AssetRef`, `ConstPaletteSlot`, `EnumFlags`, `FoldedConstant`).
   - Effects: `SdkPluginRequirementEffectKind`
     (`CompileTimeOnly`, `FrameLocal`, `ImmutableAffinity`),
     `SdkPluginRequirementBinding`, `SdkPluginRequirementEffect`,
     `SdkPluginOperationEffect`.
   - Operands: `SdkPluginCompileTimeOperandDescriptor`, `SdkPluginCompileTimeOperand`, `SdkPluginRuntimeOperand`.
   - Validation: `SdkPluginValidationContext`, `SdkPluginValidatorDescriptor`.

4. **Target Ports and Lowering Contexts**:
   - `SdkPluginIntegerResultTargetPort` (`EmitByte`, `EmitWord`, `For`, `Require`).
   - `SdkPluginTargetEmitter` (`Emit`).
   - Lowering Contexts: `SdkPluginIntegerLoweringContext`, `SdkPluginTargetLoweringContext`.
   - `SdkPluginTargetLoweringDescriptor`: the statement constructor and the `Integer` factory link a plugin's
     lowering delegate to a target id and its capabilities; the `LibraryEmitter` factory (`ByLibraryEmitter`)
     declares that the target lowers the operation with the library's own compile-time emitter instead.

5. **Program Analyzers and Product Generators**:
   - Source transformations (`SdkPluginSourceToken`, the context, descriptor,
     edits, map and result, and `SdkPluginSourceException`) were removed in
     #2630: no plugin reads or returns the program's text.
   - Program analyzers (#2625, since #2716 the only reader of the program):
     `SdkPluginProgramAnalyzer`, `SdkPluginProgramAnalysis`, and the program view (#2623): `SdkPluginProgramView`,
     `SdkPluginSymbol`, `SdkPluginSymbolFacts`, `SdkPluginSymbolKind`, `SdkPluginTypeKind`,
     `SdkPluginTypeReference`, `SdkPluginFlow`, `SdkPluginFlowKind`, `SdkPluginCall`,
     `SdkPluginArgument`, `SdkPluginFieldPath`, `SdkPluginSourceSpan`.
   - The product-owned lifecycle transformations of the V1 effect, projectile
     and actor pools (36 types: `SdkPluginEffectPool*`, `SdkPluginProjectile*`,
     `SdkPluginActorPool*`, `SdkPluginEnemyDefinition` and their lifecycle,
     storage and spawn records) were removed with the V1 actor pool in #1438
     (ADR 0014, decision 9).

6. **Asset Importers**:
   - `SdkPluginAssetImportContext`, `SdkPluginAssetImportTable`, `SdkPluginAssetImportResult`, `SdkPluginAssetImporterDescriptor`.

### 2. Chosen Policy: Experimental Exact ABI per Contract Version (`ContractVersion`)

We adopt an **experimental exact ABI policy** governed by an independent `ContractVersion` on `RetroSharp.Sdk.Plugin.Abstractions`:

1. **Independent Contract Versioning**:
   - `RetroSharp.Sdk.Plugin.Abstractions` carries its own version (e.g., `0.1.0-preview.1`), independent of the compiler version and independent of the consuming SDK product package version.
2. **Exact ABI Match Required in V1**:
   - In V1, any modification, addition, or deletion to the public binary surface of `RetroSharp.Sdk.Plugin.Abstractions` constitutes a breaking ABI change and increments `ContractVersion`.
   - A plugin built against a specific `ContractVersion` is compatible **only** with a host providing that exact `ContractVersion`.
3. **Compiler Upgrades Without Recompilation**:
   - If a new version of the RetroSharp compiler is released without modifying
     `RetroSharp.Sdk.Plugin.Abstractions`, previously compiled plugin binaries
     built against that contract version continue to load and execute without
     recompilation.
4. **Declarative Preflight Verification**:
   - Before instantiating the plugin's entry point type or calling
     `CreateDescriptor()`, the host reads the assembly's PE metadata
     (`AssemblyName` reference to `RetroSharp.Sdk.Plugin.Abstractions`) or the
     package manifest `retrosharp-package.json`.
   - If the contract version does not match the host's contract version, the host halts with an actionable diagnostic before executing any code.

*Update (2026-10-12, #1438):* removing the V1 actor pool deleted the three pool
transformation properties of `SdkPluginDescriptor`, its compatibility constructor
for compiled descriptors, and the 36 public types of their contexts and results;
`SdkPluginSourceTransformationContext` gained `ReadLibraryTypeNames`, which the
removed-name stage uses to leave a library's own names alone.
As the rules of change above require, `ContractVersion` moved from
`0.1.0-preview.1` to `0.2.0-preview.1` and the PE assembly version from
`0.1.0.0` to `0.2.0.0`, so preflight rejects a plugin built against the old
contract before it loads. The nominal ABI moved from `sdk-plugin-static-v1` to
`sdk-plugin-static-v2` as well: the host names both when a plugin asks for the
old one. `RetroSharp.Portable2D` and the plugin template declare the new
contract and ABI.

*Update (2026-10-12, #1442, #1445, #1444 and #1502):* one contract change covers four
features. Game-defined tile kinds (#1442) gave
`SdkPluginSourceTransformationContext` two host services: `ReadTiledTileKinds`,
the tile kinds a map's scene cells name, and `DeclareWorldTileKinds`, which
hands the host the program's kinds for its scene import. Tiled triggers (#1445)
gave `SdkPluginTiledObject` four fields: `Width` and `Height`, the size of the
object as Tiled authors it, `IsTile`, whether it is a tile object, whose y is
its bottom edge, and `Rotation`, which the Portable2D trigger stage reads to find
each trigger's box. Collectibles (#1444) gave the context a third host
service, `DeclareWorldCollectibleKinds`, which hands the host the kinds the
program collects with `Scene.Collect`, so its scene import builds their tables.
Tile changes (#1502) gave it a fourth, `DeclareWorldSetTileNames`, which hands
the host the names of the tiles the program draws with `Scene.SetTile`.
No release was tagged between these changes, so they share one version:
`ContractVersion` moved from `0.2.0-preview.1` to
`0.3.0-preview.1` and the PE assembly version from `0.2.0.0` to `0.3.0.0`; the
nominal ABI stays `sdk-plugin-static-v2`, since the host's descriptor protocol
did not change.

*Update (2026-10-31, #2448):* `SdkPluginTilemapSetupTargetPort` was removed: it
lost its only user when plugin tilemap setups began to reach every target as the
plan's `SetTile` and `FillTiles` steps (#2426). `ContractVersion` moved from
`0.3.0-preview.1` to `0.4.0-preview.1` and the PE assembly version from
`0.3.0.0` to `0.4.0.0`; the nominal ABI stays `sdk-plugin-static-v2`, since the
host's descriptor protocol did not change. The exported type count, regenerated
with the command above, is 89.

*Update (2026-10-31, #2474):* the source transformation descriptor's `Transform`
now returns `SdkPluginSourceResult` (the text and a `SdkPluginSourceMap` to the
source the stage received), built with `SdkPluginSourceEdits.Apply` from
`SdkPluginSourceEdit`s; a stage that leaves its source alone returns
`SdkPluginSourceResult.Unmapped`. The string constructor #2474 kept for the stages
not yet migrated was removed in #2475. No release was tagged
since the bump of #2448, so this shares `0.4.0-preview.1` and `0.4.0.0`; the
nominal ABI stays `sdk-plugin-static-v2`. The exported type count is 93.

*Update (2026-11-01, #2485):* `SdkPluginSourceTransformationContext.Warn` now takes
the offset of `Source` the warning is about, `Action<int, string>`: the host places
it in the file the author wrote, through the maps of the stages before it (text an
earlier stage inserted or replaced maps to the range it replaced), and only where
the maps give no origin at the program's entry point, `Main`. No release was tagged since the bump of #2448, so this
shares `0.4.0-preview.1` and `0.4.0.0`; the nominal ABI stays `sdk-plugin-static-v2`
and the exported type count is 93.

*Update (2026-11-01, #2483):* `SdkPluginSourceException(message, offset, length)` is added: a source
stage throws it for an error about the author's code, with the range of `Source` it is
about, and the host reports it as an `RS1900` diagnostic where that range is in the
files the author wrote (the program's entry point where the maps give no origin). It
derives from `InvalidOperationException`, so a stage that calls another stage's helper
still catches it. The change is additive; no release was tagged since the bump of
#2448, so this shares `0.4.0-preview.1` and `0.4.0.0`; the nominal ABI stays
`sdk-plugin-static-v2` and the exported type count is 94.

*Update (2026-11-01, #2531):* `SdkPluginSourceTransformationContext.DeclareSpriteEffectLines`
(a list of source lines) is replaced by `DeclareSpriteEffectDraws`, an
`Action<IReadOnlyList<(int Offset, int Length)>>`: the range of `Source` of each draw whose
effect can be Flash or Glow, which the host places in the files the author wrote, so the
build warns at the draw that blinks. The old member is removed, as nothing else used it. No
release was tagged since the bump of #2448, so this shares `0.4.0-preview.1` and `0.4.0.0`;
the nominal ABI stays `sdk-plugin-static-v2` and the exported type count is 94.

*Update (2026-11-01, #2535):* `SdkPluginAuthorException(message)` is added: the error of a
plugin hook (resource binding, interpretation, intrinsic validation) about the author's
code that has no range of its own. The host reports it as an `RS1900` diagnostic at the
node it is processing when it calls the hook (the factory call or the intrinsic call). It
derives from `InvalidOperationException`. The change is additive; no release was tagged
since the bump of #2448, so this shares `0.4.0-preview.1` and `0.4.0.0`; the nominal ABI
stays `sdk-plugin-static-v2` and the exported type count is 95.

*Update (2026-11-01, #2536):* `SdkPluginContractException(message)` is added: a plugin broke the
plugin API's contract or an invariant of its own (a malformed registration, an operand shape
its validator should have rejected, a stage that ignored the host's rules). No game code
reaches it. The host presents it as an `InternalCompilerError` naming the plugin: at the
descriptor creation, a source stage, a validator, a resource hook (bind, interpret, validate,
tilemap setup, raw palette) and a lowering hook. It derives from
`InvalidOperationException`, and the registration contracts of the Abstractions that threw a
plain `InvalidOperationException` throw it now. The change is additive; no release was tagged
since the bump of #2448, so this shares `0.4.0-preview.1` and `0.4.0.0`; the nominal ABI stays
`sdk-plugin-static-v2` and the exported type count is 96.

*Update (2026-11-02, #2615):* `SdkPluginSourceTransformationContext.ReadLibraryTypeNames` and its
constructor parameter are removed: the removed-name stage that used them is gone, and nothing else
used them. No release was tagged since the bump of #2448, so this shares `0.4.0-preview.1` and
`0.4.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type count is 96.

*Update (2026-11-02, #2668):* `SdkPluginCompatibilityDescriptor.MigrationAliases` and its
constructor parameter are removed, with the `migrationAliases` field of `retrosharp-package.json`:
RetroSharp keeps no compatibility with its earlier versions, so a plugin has no old names to
declare. No release was tagged since the bump of #2448, so this shares `0.4.0-preview.1` and
`0.4.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type count is 96.

*Update (2026-11-06, #2623):* the contract gains the program view a bound program policy reads,
`SdkPluginBoundProgram.View` (`SdkPluginProgramView`, `SdkPluginSymbol`, `SdkPluginSymbolFacts`,
`SdkPluginSymbolKind`, `SdkPluginTypeKind`, `SdkPluginTypeReference`, `SdkPluginFlow`,
`SdkPluginFlowKind`, `SdkPluginCall`, `SdkPluginArgument`, `SdkPluginFieldPath`,
`SdkPluginSourceSpan`), and positioned diagnostics, `SdkPluginBoundProgram.Report`.
`SdkPluginBoundProgram` becomes a class, and `SdkPluginBoundLiteralCall` with
`SdkPluginBoundProgram.LiteralCalls`, which nothing read, is removed. `ContractVersion` moves from
`0.4.0-preview.1` to `0.5.0-preview.1` and the PE assembly version from `0.4.0.0` to `0.5.0.0`;
the nominal ABI stays `sdk-plugin-static-v2` and the exported type count is 107.

*Update (2026-11-07, #2625):* the contract gains program analyzers, `SdkPluginDescriptor.ProgramAnalyzers`
(`SdkPluginProgramAnalyzer`, `SdkPluginProgramAnalysis`), which read the program view right after the
bind, before the target's constants, report at its elements and declare the draws of the sprite effects
(`SdkPluginProgramAnalysis.DeclareSpriteEffectDraws`, each by its effect argument). It replaces
`SdkPluginSourceTransformationContext.DeclareSpriteEffectDraws`, which is removed. `SdkPluginArgument`
gains `Parameter`, the parameter it binds, and `Values`, the constant values it can take. No release
was tagged since #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2` and the exported type count is 109.

*Update (2026-11-07, #2939):* the program view gives each call its type arguments, the functions it
may run and the call under a caller's type arguments (`SdkPluginCall.TypeArguments`, `Runs`,
`Under`), and a generic function its type parameters (`SdkPluginSymbol.TypeParameters`,
`SdkPluginSymbolKind.TypeParameter`). `SdkPluginCall` becomes a class. No release was tagged since
the bump of #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2` and the exported type count stays 109.

*Update (2026-11-07, #2624):* extension points and generated documents. An analyzer adds a document
with `SdkPluginProgramAnalysis.AddSource`, a new parameter of its constructor; a policy implements
an extension point late with `SdkPluginBoundProgramPolicy.Implementations`
(`SdkPluginExtensionImplementation`), which replaces `ServiceBodies` and `SdkPluginBoundServiceBody`,
removed. No release was tagged since the bump of #2623, so this shares `0.5.0-preview.1` and
`0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type count stays 109.

*Update (2026-11-07, #2958):* the generator context. `SdkPluginProgramAnalysis` gains
`ReadTiledMap` (`SdkPluginTiledMap`: scene size, stream row, object layers and tile kinds),
`CountOpaquePngColors` and `DeclareRomTable`, three new parameters of its constructor, each reading
a top-level resource of the view; `SdkPluginTiledObject` moves to the file of the analysis. A
generated document may declare helpers, types, constants and const arrays of its own. Every ROM
table holds 1..256 bytes. No release was tagged since the bump of #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported
type count is 110.

*Update (2026-11-07, #2959):* the view reads the target's constants. The bind gives every target
constant but the sprite effects' palette, which the analyzers decide, its value, so a condition or an
argument over `Viewport.Width` is constant in the view on the build's target; `SdkPluginFlow` gains
`IsReachable`, false in the arm a constant condition does not take and in the body of a loop whose
condition is constant false. No release was tagged since the bump of #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported
type count stays 110.

*Update (2026-11-07, #2716):* bound program policies retire: Portable2D's managed-game checks read the
program view in a program analyzer and implement Game.Run's services in a generated document, so
`SdkPluginDescriptor.BoundProgramPolicies`, `SdkPluginBoundProgramPolicy`, `SdkPluginBoundProgram`,
`SdkPluginBoundFunction`, `SdkPluginBoundFlow`, `SdkPluginExtensionImplementation` and
`SdkPluginSourceInvocation` are removed. `SdkPluginDescriptor.ReservedSymbols`, in the place of
`BoundProgramPolicies`, names the SDK-generated service code only the plugin's library calls. The
view gives each parameter of an interface type an implicit type parameter of its function, and each
call the type of the argument it takes. No release was tagged since the bump of #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type
count is 104.

*Update (2026-11-07, #2249):* an analyzer reports warnings. `SdkPluginProgramAnalysis` gains `Warn`,
a new parameter of its constructor, which the host reports as RS2001 where the element of the view
is written, as `Report` reports RS1900, and the build goes on. In the view, a condition of a
`Branch`, `Loop` or `DoLoop` and an operand of `Not`, `And` and `Or` is a sequence with the
condition's span, known value or not. No release was tagged since the bump of #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type
count stays 104.

*Update (2026-11-07, #2627):* Portable2D's tile-kind source stage retires: `Scene.TouchTiles` is SDK
source. `SdkPluginSourceTransformationContext` loses `ReadTiledTileKinds` (its constructor parameter
too), which only that stage read, and `SdkPluginTiledMap` loses `TileKinds`, which no analyzer read.
No release was tagged since the bump of #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the
nominal ABI stays `sdk-plugin-static-v2` and the exported type count stays 104.

*Update (2026-11-09, #2971):* reserved symbols retire: an extension point is its library's, and a
call of one outside the library's files is RS1900 at the call, checked on the bind's references, so
`SdkPluginDescriptor` loses `ReservedSymbols` (its constructor parameter too). `SdkPluginSymbol`
gains `IsExtensionPoint`. No release was tagged since the bump of #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type
count stays 104.

*Update (2026-11-09, #2630):* source transformations retire, since no plugin declared one:
`SdkPluginDescriptor` loses `SourceTransformations` (its constructor parameter too), and
`SdkPluginSourceToken`, `SdkPluginSourceTransformationContext`,
`SdkPluginSourceTransformationDescriptor`, `SdkPluginSourceEdit`, `SdkPluginSourceEdits`,
`SdkPluginSourceMap`, `SdkPluginSourceResult` and `SdkPluginSourceException` are removed. The
program's text and tokens never reach a plugin: it reads the program as its analyzers' view, and adds
source as its package, its asset importers' generated source and its analyzers' documents. No
release was tagged since the bump of #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the
nominal ABI stays `sdk-plugin-static-v2` and the exported type count is 96.

*Update (2026-11-12, #3035):* an operation's return kind is its result's language type:
`SdkPluginReturnKind` gains `U8`, a byte the target widens as it widens any `u8`, and
`SdkPluginI16ResultShape` and `SdkPluginOperationDescriptor.I16ResultShape` (its constructor parameter
too) are removed, since `ZeroExtendedByte` was a `U8` result and `CompleteWord` is every `I16` one. The
integer lowering family serves both kinds under new names: `SdkPluginIntegerLoweringContext`,
`SdkPluginTargetLoweringDescriptor.Integer` and `LowerInteger`, and `SdkPluginIntegerResultTargetPort`
(`EmitByte`, `EmitWord`, `For` and `Require` by return kind). No release was tagged since the bump of
#2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`
and the exported type count is 95, without the removed enum.

*Update (2026-11-14, #2957):* the program view gives what the program runs as the language compiles
it: `SdkPluginRun` (a function and its type arguments, one object per specialization, with its `Body`
under them and its `Calls`, each an `SdkPluginRunCall` with the runs it enters), `SdkPluginProgramView.Main`
and `SdkPluginProgramView.Run`, two new parameters of its constructor. `SdkPluginCall.Under` and its
constructor's `under` parameter are removed: a run's body replaces them. No release was tagged since
the bump of #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2` and the exported type count is 97.

*Update (2026-11-15, #3231):* the font resource: `SdkPluginResourceDeclarationDescriptor` gains the
hook `BindFontAsset` (a new optional constructor parameter), which takes an
`SdkPluginFontAssetBindingContext` (the handle, the declared path, the art its target would load, the
name of that target's variant and the characters) and returns an `SdkPluginFontAssetDescriptor`, and
`SdkPluginResourceOperandRole` gains `Text`, a string literal written in the declaration. No release
was tagged since the bump of #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI
stays `sdk-plugin-static-v2` and the exported type count is 99.

*Update (2026-11-15, #3232):* printing text: `SdkPluginResourceDeclarationDescriptor` gains the hook
`BindTextPrint`, which takes an `SdkPluginTextPrintBindingContext` (the call's name, the font's
descriptor and the text) and returns an `SdkPluginTextPrintDescriptor` (each character's glyph, null
for a space the font lacks), and `ConsumedResources`, the parameters of its calls that name a declared
resource, as an operation's requirement bindings do; both are new optional constructor parameters.
`SdkPluginFontAssetDescriptor` loses `DeclaredPath`, which nothing read. This shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2` and the exported type
count is 101.

*Update (2026-11-18, #3469):* storage groups: `SdkPluginDescriptor` gains `StorageGroups` (a new
optional constructor parameter), a list of `SdkPluginStorageGroupDescriptor` (`Type`, a type of the
library's source by namespace and name, and `Group`, an `SdkPluginStorageGroup`: `ActorPool` or
`SpawnState`), which the compiler's storage report groups that type's storage and its specializations'
by. This shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`, with
two more exported types.

*Update (2026-11-19, #3423):* Portable2D's target ports and lowering contexts leave the contract
(ADR 0019, roadmap #3341). Removed: `SdkPluginSpriteTargetPort`, `SdkPluginAnimationTargetPort`,
`SdkPluginBackgroundAnimationTargetPort`, `SdkPluginCameraAabbTargetPort`,
`SdkPluginCameraLimitTargetPort`, `SdkPluginMusicAssetTargetPort`, `SdkPluginRawPaletteTargetPort`,
`SdkPluginPaletteTargetPort`, `SdkPluginAudioTargetPort`, `SdkPluginMusicTargetPort`,
`SdkPluginSfxPlayTargetPort`, `SdkPluginAudioLoweringContext`, `SdkPluginMusicLoweringContext`,
`SdkPluginSfxPlayLoweringContext`, `SdkPluginBackgroundAnimationLoweringContext`; the `Sprite`,
`Animation`, `CameraAabb` and `CameraLimit` members of `SdkPluginIntegerLoweringContext` (and its
constructor parameters); `Sprite` of `SdkPluginTargetLoweringContext` (and its constructor that took
one); and the `Audio`, `Music`, `SfxPlay` and `BackgroundAnimation` factories and `LowerAudio`,
`LowerMusic`, `LowerSfxPlay` and `LowerBackgroundAnimation` of `SdkPluginTargetLoweringDescriptor`.
Added: `SdkPluginTargetLoweringDescriptor.LibraryEmitter` and `ByLibraryEmitter`. The ports
Portable2D's emitters call live in its compile-time assembly. This shares `0.5.0-preview.1` and
`0.5.0.0`, as every contract change since #2623 did; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-11-19, #3424):* Portable2D's resource binders leave the contract (ADR 0019, roadmap
#3341). `SdkPluginResourceDeclarationDescriptor` keeps the resource's shape: its id, factory,
declaration type, forms and consumed resources, and gains `Statement` (a call the library reads as
set-up where it stands, so it declares no named resource even when a declaration names it) and `BlockLocal` (a declaration `Main` may hold in a straight-line block); its
`Bind`, `Interpret`, `Validate`, `BindAnimationClip`, `BindWorldAsset`, `InterpretMusicAsset`,
`BindTilemapSetup`, `BindPalette`, `BindRawPalette`, `BindFontAsset`, `BindIconAsset` and
`BindTextPrint` hooks and its `TilemapSetupKind`, `TextPart` and `PaletteKind` are removed. Removed: `SdkPluginResourceConstant`,
`SdkPluginResourceBindingContext`, `SdkPluginResourceInterpretationContext`,
`SdkPluginResourceValidationContext`, `SdkPluginTextPart`, and every Portable2D binding context,
setup and descriptor record. A library's compile-time assembly binds a named resource by its id
(`SdkResourceDeclarationBinder`); Portable2D's binders and the records they build
(`SdkPluginSpriteAssetDescriptor`, `SdkPluginSpriteAssetMetadata`, `SdkPluginPaletteKind`,
`SdkPluginPaletteDescriptor`, `SdkPluginRawPaletteDescriptor`, `SdkPluginAnimationRepeat`,
`SdkPluginAnimationTimeline`, `SdkPluginAnimationClipDescriptor`, `SdkPluginFontAssetDescriptor`,
`SdkPluginIconAssetDescriptor`, `SdkPluginMusicSourceForm`, `SdkPluginMusicAssetInterpretation`)
live in its compile-time assembly. This shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

*Update (2026-11-19, #3425):* the contract names no Portable2D concept but those #3567, #3568,
#3569 and #3570 clear (ADR 0019, roadmap #3341). `SdkPluginProgramAnalysis.DeclareHud` and
`DeclareSpriteEffectDraws` are replaced by `DeclareFact(name, value, at)`, a fact the host keeps
and reads none of, its name under the plugin's id, for the plugin's own library to read back in its
compile-time assembly.
`SdkPluginWorldActivationPolicyDescriptor` becomes `SdkPluginActivationPolicyDescriptor`, whose
`WorldBindingParameter` and `WorldResourceId` become `BindingParameter` and `ResourceId`;
`SdkPluginWorldAdvanceTruePolicy` becomes `SdkPluginActivationAdvanceTruePolicy`;
`SdkPluginDescriptor.WorldActivationPolicies` becomes `ActivationPolicies`; and the new
`SdkPluginDescriptor.Owns(id)` says whether an id is namespaced under the plugin's id, the rule its
descriptor ids, analyzers and facts follow. This shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-11-19, #3567):* an analyzer reads a resource file through a generic form (ADR 0019,
roadmap #3341). `SdkPluginProgramAnalysis.ReadTiledMap` becomes `ReadResource(resource)`, a
`JsonElement` of the shape of the library whose reader reads the file, given the resource's id,
which its analyzer deserializes; the constructor's reader parameter takes that form. Removed: `SdkPluginTiledMap`,
`SdkPluginTiledObject` and `SdkPluginTiledCell`, which live in Portable2D's plugin. This shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-11-19, #3569):* a storage group is what the library names (ADR 0019, roadmap #3341).
`SdkPluginStorageGroupDescriptor` becomes (`Type`, `Name`, `SlotsField`): the name the storage report
and a build error give a variable of the type, and, for a pool, the array field whose elements are
its slots, null for a type the report shows whole. Removed: `SdkPluginStorageGroup` (`ActorPool`,
`SpawnState`). This shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

*Update (2026-11-26, #3927):* removed the unused requirement-lifetime policy contracts
(`SdkPluginSingleReplaceableObligationPolicyDescriptor`, `SdkPluginActivationPolicyDescriptor`,
`SdkPluginActivationAdvanceTruePolicy`) and the `SingleReplaceableObligationPolicies` and
`ActivationPolicies` constructor parameters/properties on `SdkPluginDescriptor`. This shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-03, #4212):* added generic post-link sidecar registration and structured
linked-storage resolution for program analyzers: `SdkPluginMemoryRegion`,
`SdkPluginTrackedStorage`, `SdkPluginLinkedStorageKind`, `SdkPluginLinkedField`,
`SdkPluginLinkedUnionCase`, `SdkPluginLinkedStorage`, `SdkPluginLinkedOutput` (`TargetId`,
`RomFileName`, `Regions`, `Symbols`, `Resolve`), and
`SdkPluginProgramAnalysis.TrackStorage` / `DeclareSidecar` (with the corresponding constructor
parameters on `SdkPluginProgramAnalysis`). No release was tagged since #2623, so this shares
`0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-04, #4307):* added `SdkPluginLinkedOutput.LibraryStorage` (#4280), the RAM
SDK libraries publish for tools, and storage an analyzer publishes from its own generated
documents: `SdkPluginProgramAnalysis.PublishStorage` (with the corresponding constructor
parameter on `SdkPluginProgramAnalysis`), `SdkPluginLinkedStorageKind.Constant`,
`SdkPluginLinkedStorage.Constant` and `SdkPluginLinkedStorage.Value`. No release was tagged
since #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

*Update (2026-12-05, #4437):* a sidecar holds text or files: `DeclareSidecar`'s render returns
`SdkPluginSidecar` (`OfText`, `OfFiles`) of `SdkPluginSidecarFile` (`OfText`, `CopyOf`), and
`SdkPluginProgramAnalysis.ProjectFile` (with the corresponding constructor parameter on
`SdkPluginProgramAnalysis`) gives the full path of a file the program names. No release was
tagged since #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

*Update (2026-12-06, #4463):* `SdkPluginFlow` gains `Read`, the place whose value a `Return`
returns when it is one. No release was tagged since #2623, so this shares `0.5.0-preview.1` and
`0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-11, #4605):* added `SdkPluginLinkedStorage.Scalar`, a leaf whose type is its
wire type, which gives its size, and `SdkPluginLinkedStorage.Struct`, a struct of fields at
addresses of their own, which the targets' screen publications build from. No release was
tagged since #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

*Update (2026-12-29, #366):* `SdkPluginProgramAnalysis.CountOpaquePngColors` is removed, with its
parameter of the constructor: no plugin called it, and a sprite's art is no longer always a PNG.
`SdkPluginResourceOperandRole` gains `Resource`, an operand that names another resource, as the
sprite asset of an animation. No release was tagged since #2623, so this shares `0.5.0-preview.1`
and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-30, #346):* `SdkPluginSymbol` gains `Arguments`, those a top-level variable's
declaration passes its factory. No release was tagged since #2623, so this shares `0.5.0-preview.1`
and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-30, #416):* `SdkPluginResourceOperandDescriptor.IsVariadic` and the
`PositiveConstant` role are removed with the forms that used them: the sizes of a sprite and the
durations of an animation, which now come from its Aseprite file. No release was tagged since #2623,
so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays `sdk-plugin-static-v2`.

*Update (2026-12-31, #442):* `SdkPluginReturnKind` gains `Unsigned`, a byte or a word as the
operation's extern declares `u8` or `u16`: the frame of a sprite, whose enum takes the width the
program's sprites need. Only an operation its library's emitter lowers may return it. No release was
tagged since #2623, so this shares `0.5.0-preview.1` and `0.5.0.0`; the nominal ABI stays
`sdk-plugin-static-v2`.

Production implementation in #946 fixed `ContractVersion=0.1.0-preview.1`
independently of the CLI version and used `AssemblyVersion=0.1.0.0` (since #1438,
`0.2.0-preview.1` and `0.2.0.0`; since #1442, #1445, #1444 and #1502, `0.3.0-preview.1` and `0.3.0.0`; since #2448, `0.4.0-preview.1` and `0.4.0.0`;
since #2623, `0.5.0-preview.1` and `0.5.0.0`). The contract
is experimental and external plugins require declarative metadata; no legacy
binary compatibility is promised. Future contract changes must advance both the declared contract version
and its PE assembly version; prerelease labels alone cannot distinguish PE
references. Packaged preflight requires both exact matches and the shared
assembly's culture/public-key identity.

#### Rationale for Rejection of Alternatives
- **Recompilation per compiler build**: Rejected. Coupling plugins to every compiler patch prevents binary distribution and causes unnecessary maintenance friction for SDK authors.
- **Loose SemVer matching (e.g., `^1.0.0`)**: Rejected. In .NET, C# records,
  positional constructor parameters, delegates, and interface changes introduce
  silent binary incompatibilities across minor/patch updates ([Microsoft Library
  Compatibility
  Guidelines](https://learn.microsoft.com/en-us/dotnet/core/compatibility/library-framework)).
  Claiming SemVer compatibility without exact ABI tooling creates false
  stability.
- **Freezing current abstractions as public stable V1**: Rejected. The surface
  then included specialized Portable2D lifecycle generators (EffectPool,
  ProjectilePool, ActorPool), which #1438 later removed. Freezing it would have
  locked the compiler into domain-specific types before general plugin patterns
  stabilized.

### 3. Declarative Preflight Validation and Diagnostics

The host performs preflight inspection in this exact sequence:

1. **File and Managed Header Inspection**: Verify file existence, read permissions, and managed PE header. Non-managed DLLs are rejected without throwing unhandled exceptions.
2. **Contract Reference Check**: Inspect PE assembly references. Verify that the
   plugin references `RetroSharp.Sdk.Plugin.Abstractions` and that its
   referenced version exactly matches the host's `ContractVersion`.
3. **Forbidden References Guard**: Verify that the plugin does NOT reference
   `RetroSharp.Cli`, `RetroSharp.Core`, `RetroSharp.Language.Frontend`,
   `RetroSharp.GameBoy`, or `RetroSharp.NES`. A plugin referencing internal
   compiler assemblies is rejected immediately.
4. **Compiler Version Range Enforcement**: If declared in
   `retrosharp-package.json` or descriptor compatibility metadata
   (`MinimumCompilerVersion`, `MaximumCompilerVersion`), the host validates that
   its own version satisfies the range.
5. **Entry Point Verification**: Verify the presence of exactly one concrete, public `ISdkPluginEntryPoint` type with a public parameterless constructor.
6. **Safe Instantiation**: Instantiate entry point and obtain `SdkPluginDescriptor`.
7. **Nominal ABI Cross-Check**: Verify `descriptor.RequiredCompilerAbi == SdkPluginDescriptor.StaticCompilerAbi` (`sdk-plugin-static-v2`).
8. **Descriptor Coherence**: Verify that metadata declared in `retrosharp-package.json` matches the instantiated descriptor.

#### Diagnostic Format Standards
All diagnostics emitted during plugin loading must:
- Specify the source origin (file path or package ID).
- Clearly state the plugin ID.
- Identify the expected requirement versus the found value.
- Provide concrete remediation instructions.
- Suppress internal .NET runtime stack traces by default.

Example diagnostic:
```
error: SDK plugin 'RetroSharp.Platformer2D' (from 'plugins/Platformer2D.dll') requires contract version '0.1.0-preview.1', but this compiler provides '0.2.0-preview.1'.
Recompile 'RetroSharp.Platformer2D' against RetroSharp.Sdk.Plugin.Abstractions 0.2.0-preview.1.
```

### 4. Compatibility Matrix

| Scenario | Plugin State | Host State | Result | Diagnostic / Behavior |
| :--- | :--- | :--- | :--- | :--- |
| **1. Same contract, different compiler** | Built against Contract 0.1.0-preview.1 | Compiler 0.1.5 with Contract 0.1.0-preview.1 | **Compatible** | Plugin loads successfully; no recompilation needed. |
| **2. Contract version mismatch** | Built against Contract 0.1.0-preview.1 | Compiler 0.2.0 with Contract 0.2.0-preview.1 | **Incompatible** | Fails at preflight before instantiation. Naming required vs provided contract version. |
| **3. Incompatible .NET runtime** | TargetFramework `net11.0` | Host running on `net10.0` | **Incompatible** | Fails at preflight. Reports runtime framework mismatch without crash. |
| **4. Compiler version outside declared range** | `MinimumCompilerVersion="0.2.0"` | Host is Compiler 0.1.5 | **Incompatible** | Fails before registration. Reports compiler version requirement not met. |
| **5. Inconsistent package metadata** | Manifest declares Contract 0.1.0, PE references Contract 0.2.0 | Host has Contract 0.1.0 | **Incompatible** | Fails at preflight. Reports manifest/assembly metadata discrepancy. |
| **6. Target capability missing** | Requires capability `GB.Color` | Active target is `nes` | **Preflight OK; Build Fails** | Plugin loads, but compilation halts before lowering with target capability gap error. |
| **7. Source-only library (no DLL)** | Declares only `retrosharp-library.json` | Host compiler | **Compatible** | Pure source library; plugin assembly checks bypassed completely. |

### 5. Separation of the Five Architecture Axes

To avoid conflating independent versioning concerns:

1. **Package / Product Version** (e.g., `RetroSharp.Portable2D` `1.0.0`): Governs the release cadence of the public SDK or library package. Managed via SemVer for consumer dependencies.
2. **PRODUCT / Source Contract**: Governs RetroSharp language syntax, facades (`Camera.SetPosition`, `Input.IsDown`), and resource declarations in `.rcs` source files and `retrosharp-library.json`.
3. **Binary Contract Version** (`RetroSharp.Sdk.Plugin.Abstractions` version): Governs the exact binary shape of C# types, records, target ports, and lowering delegates.
4. **Nominal ABI Identifier** (`RequiredCompilerAbi` = `"sdk-plugin-static-v2"`): The high-level communication protocol identifier between the host and `ISdkPluginEntryPoint`.
5. **Target Capabilities** (`ProvidedCapabilities` vs `RequiredCapabilities`): Target-specific lowering capabilities implemented in `GameBoySdkOperationLowerer` and `NesSdkOperationLowerer`.
- **Host Runtime Prerequisite**: .NET TargetFramework (`net10.0`), a fundamental prerequisite of the host runtime process.

## Evidence and Validation

An isolated research suite was executed outside the repository in a temporary environment to validate the exact ABI policy:

### 1. Reproducible Procedure
1. Built `Contract_v1` (`RetroSharp.Sdk.Plugin.Abstractions`, Version `0.1.0.0`) defining `ISdkPluginEntryPoint` and `SdkPluginDescriptor`.
2. Built `Contract_v2` (`RetroSharp.Sdk.Plugin.Abstractions`, Version `0.2.0.0`) introducing an explicit breaking binary change in the record constructor.
3. Compiled sample plugin `MyPlugin.dll` **once** against `Contract_v1` (`0.1.0.0`) with an execution sentinel hook (`RETROSHARP_TEST_SENTINEL_PATH`).
4. **Deleted Plugin Source Tree**: Deleted the plugin source project directory
   completely to guarantee the plugin binary could not be recompiled during
   subsequent tests and had to be consumed strictly as a pre-existing binary.
5. **Built Distinguishable Host Compilers**:
   - Host A: RetroSharp Compiler v1.4.0 (`AssemblyVersion=1.4.0.0`, Engine 1.x) providing Contract `0.1.0.0`.
   - Host B: RetroSharp Compiler v2.1.0 (`AssemblyVersion=2.1.0.0`, Engine 2.x) providing Contract `0.1.0.0`.
   - Host C: RetroSharp Compiler v2.1.0 (`AssemblyVersion=2.1.0.0`, Engine 2.x) providing bumped Contract `0.2.0.0`.
6. **Negative Control (Host C: Compiler 2.1.0, Contract 0.2.0.0)**: Executed
   host providing `0.2.0.0` against `MyPlugin.dll` (`0.1.0.0`). Verified
   preflight inspects PE metadata, detects contract mismatch, and halts with
   exit code 10 prior to instantiating entry point or executing plugin code.
   Confirmed execution sentinel was absent (sentinel file was NOT created).
7. **Positive Control 1 (Host A: Compiler 1.4.0, Contract 0.1.0.0)**: Executed
   host loading against the precompiled `MyPlugin.dll`. Verified declarative
   preflight inspection reads PE assembly reference, confirms contract version
   `0.1.0.0`, loads assembly, instantiates entry point, and retrieves
   descriptor. Confirmed execution sentinel was created
   (`EXECUTED_CREATE_DESCRIPTOR`).
8. **Positive Control 2 (Host B: Compiler 2.1.0, Contract 0.1.0.0)**: Executed a
   genuinely distinct host version providing the same contract version
   `0.1.0.0`. Consumed the exact same precompiled `MyPlugin.dll` binary without
   source code present and without recompilation. Verified successful execution,
   descriptor retrieval, and execution sentinel confirmation
   (`EXECUTED_CREATE_DESCRIPTOR`).

### 2. Observed Results
- **Binary Reusability Across Distinct Compilers Without Recompilation**: The
  plugin binary compiled once was successfully consumed across two genuinely
  distinct compiler versions (Compiler v1.4.0 and Compiler v2.1.0) without
  recompilation and with sources deleted.
- **Preflight Rejection of Incompatible Contracts (Fail-Closed & Sentinel Absent)**: Host C halted at preflight with exit code 10 before invoking any plugin code with an actionable diagnostic:
  `error: SDK plugin 'MyPlugin.dll' requires contract version '0.1.0.0', but this compiler provides '0.2.0.0'. Recompile 'MyPlugin.dll' against RetroSharp.Sdk.Plugin.Abstractions 0.2.0.0.`
  The execution sentinel file was absent, proving no static constructor, instance constructor, or entry point executed during negative contract mismatch.
- **Elimination of Runtime Crashes**: Preflight inspection prevented unhandled `MissingMethodException` / `TypeLoadException` crashes by halting prior to code execution.

### 3. Boundaries and Limitations
- Declarative PE inspection was proven in the isolated research fixture.
- Production CLI now implements declarative PE preflight for the local packaged
  format in #946; see [SDK Plugin Boundary](../SdkPluginBoundary.md#local-packaged-plugin-preflight)
  for the complete required metadata, CLI routes, dependency restrictions and
  executable marker tests. External DLLs without metadata are rejected; the
  static registry and fixed host-composed bundle remain internal routes.
- The contract assembly `RetroSharp.Sdk.Plugin.Abstractions` is packaged as an
  experimental authoring reference for local #950 staging. That staging does
  not authorize or verify public publication; the release gate is #451.

## Consequences

- SDK authors have a deterministic rule: any change in `RetroSharp.Sdk.Plugin.Abstractions` requires recompiling the plugin, but ordinary compiler bug fixes do not.
- Declarative preflight in #946 rejects incompatible packaged plugins before
  loading/instantiation and supplies actionable remediation. The metadata and PE
  are checked first; descriptor coherence is necessarily checked after execution.
  External DLLs without metadata are rejected before loading. Technical exception
  detail is opt-in. Static registration and bundled composition remain available.
- The separation between the 5 axes prevents breaking source games when updating internal compiler or plugin contracts.

## Implementation Sequence

The implementation is tracked in the following dependent sequence:
- **#943** (this research): Fix exact experimental contract and verifiable compatibility matrix.
- **#944**: Common distribution for source libraries and SDK plugins outside the compiler.
- **#945**: CLI: restore a NuGet source library and compile offline with lock (blocked by #944; blocking #947).
- **#946**: Plugins: check declarative compatibility before running an entry point (blocked by #943, #944; blocking #947).
- **#947**: CLI: consume source and plugin of an SDK as a single dependency (blocked by #945, #946; blocking #948).
- **#948**: Plugins: resolve private managed dependencies without host pollution (blocked by #947; blocking #949).
- **#949**: SDK authoring: complete local editing, diagnostics and reproducible external integration (blocked by #948; blocking #950).
- **#950**: Stage the independent contract and SDK packages locally with a validated inventory and clean consumer (after #949).
- **#451**: Authorize and verify public publication with the release gate; independent of local #950 closeout.

## Considered Alternatives

- **Recompiling on every compiler release**: Rejected as overly restrictive and detrimental to developer velocity.
- **Loose SemVer matching without exact ABI tooling**: Rejected because .NET runtime binary compatibility cannot be guaranteed across compiler/record changes without Roslyn ABI diffing tools.
- **Freezing the current abstractions as public V1**: Rejected because current abstractions are tightly coupled to Portable2D internals.
