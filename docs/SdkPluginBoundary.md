# SDK Plugin Boundary

Status: static in-process descriptor boundary, compile-time asset-importer
seam, explicit packaged plugin loading with private managed dependency closure,
declarative local package preflight, and the production camera AABB
query family through `Camera.AabbHitTop`, four-tone palette declaration,
and program analyzers that read the bound program and add generated documents
are implemented. The
CLI owns the paired bundled Portable2D source package and descriptor; there is
no implicit discovery, arbitrary build hook, or stable public binary compatibility
promise.

Portable2D implements `Input.Poll` and the input queries in `input.rcs`.
It reads the physical pad through `pad_read`. Targets own controller sampling
and the register layout.

## Layer Decision

Use the smallest extension level that can express the feature:

| Level | Owns | Can provide | Cannot provide |
| --- | --- | --- | --- |
| Source-only library | Package manifest and RetroSharp source files | Public facades, inline helpers, physical namespaces, target-gated source variants, wrappers over known `[intrinsic(...)]` and `[resource(...)]` metadata | New compiler semantics, new resource kinds, new asset importers, new target capabilities, validators, or backend lowering |
| Library planning and emission | Portable2D's own assemblies | Typed plans, resource binders, validators, importers and machine emitters | A public ABI for machine extensions |
| SDK plugin | Host-registered descriptor from an explicit local assembly | Source package files, deterministic compile-time asset importers, namespaced operation descriptors, resource descriptors under their library's resource ids, validators, per-target-enforced capability metadata, and explicit per-target lowering hooks | New language syntax, managed object semantics, automatic discovery, arbitrary scripts, package-feed resolution, stable binary compatibility, or hidden target runtime services |

The language remains target-neutral in all three levels. A plugin may define
SDK semantics consumed by the SDK frontend, internal SDK model, and target
compilers, but it must not require grammar changes, AST types, classic IR
concepts, heap allocation, GC, RTTI, boxing, delegates, closures, virtual
dispatch, or hidden object identity in RetroSharp source or emitted target code.

The SDK host owns generic descriptor binding. Machine projects expose
hardware work and extension services. Portable2D owns its source, plugin,
compile-time analysis and per-machine extensions. The bundle chooses the
implementations. A source-only library can use the named hardware calls
without importing Portable2D or loading its plugin, as [Tiny.Board](../samples/hardware-board/README.md)
does on all four profiles.

## Extension Points

A real SDK plugin needs these extension points. The static C# API covers the
descriptor, registry, compile-time asset importer, resource, operation,
validator, capability, and target-lowering-hook pieces:

| Extension point | Purpose | Current built-in analogue |
| --- | --- | --- |
| Source package files and facades | Provide the public source API through the same manifest/source-package path as `RetroSharp.Portable2D`. | `retrosharp-library.json`, `SdkLibraryRegistry`, physical namespace source rewriting |
| Intrinsic and operation descriptors | Declare namespaced operations, runtime arity, return kind, compile-time operand roles, required capabilities, and whether a call is a statement or value fact. | `TargetIntrinsicDescriptor`, `SdkPluginOperationDescriptor` |
| Resource declarations | Declare a `[resource("...")]` id: its factory and declaration type, its forms, whether it is a set-up statement or may be declared block-local in `Main`, and the resources it consumes. A library's compile-time assembly binds a named one to its typed declaration. | `SdkPluginResourceDeclarationDescriptor`, `SdkResourceDeclarationBinder` (Portable2D's in `Portable2DResources`) |
| Asset importers | Convert explicitly declared project resources into generated source and deterministic target-neutral immutable byte tables. | Tiled, PNG sprite, palette, animation, music, and SFX import paths. Static plugin importers produce no target-ready addresses or banks. |
| Capability declarations | Let targets opt into plugin features and expose limits used by diagnostics. A plugin operation's `RequiredCapabilities` must be granted by the target lowering hook's `ProvidedCapabilities`, or the compiler fails before lowering with a capability-specific diagnostic. | `Target2DCapabilities`, target intrinsic required capabilities |
| Validators | Check resource shape, target support, compile-time operands, operation streams, and cross-operation budgets before lowering. | `Portable2DChecks`, frame-budget validation |
| Program analyzers | Read the program as its author wrote it, as the language's bind resolves it (`SdkPluginProgramAnalysis.View`, see "Program view"), right after the bind, with a value for each of the target's constants. An analyzer reports an error with `SdkPluginProgramAnalysis.Report` (RS1900) or a warning with `SdkPluginProgramAnalysis.Warn` (RS2001), which lets the build go on, at an element of the view, and declares the facts the build takes of the program, such as the draws of the sprite effects, and the values of the target's constants it decides (see "Constants the analyses decide"). Analyzers are the contract's one way to read the view. | `SdkPluginProgramAnalyzer`, `Portable2DSpriteEffects`, `Portable2DManagedGameAnalyzer` |
| Extension points and generated documents | A function of SDK library source marked `[extension]` has a default body that an implementation replaces; an analyzer adds documents that implement them (`SdkPluginProgramAnalysis.AddSource`). See "Extension points and generated documents". | `SdkExtensionPoints`, Game.Run's `__rs_game_*` services |
| Per-target lowering hooks | Select how a plugin operation runs on a supported target. A plugin can supply a raw statement emitter or an integer result. A library with a machine extension registers the operation for its own emitter. | `SdkPluginTargetLoweringDescriptor`, `PluginCallLowering`, Portable2D's machine extensions |
| Compatibility and version metadata | State plugin id, descriptor ABI version, supported compiler range and supported target ids. | Package `targets` |

Plugin operations use namespaced descriptors. Portable2D checks those
descriptors against `Portable2DOperationContracts` before its machine
extensions emit them. The generic host keeps one integer result port.
The built-in catalog contains hardware work only.

### What the host takes of the program

The program's text and tokens never reach a plugin (#2630): it reads the
program as its analyzers' semantic view (see "Program view"). It adds source as
its package, its asset importers' generated source and its analyzers' generated
documents (see "Extension points and generated documents").
`SdkPluginProgramAnalysis.DeclareRomTable(name, bytes)` declares an immutable
table of 1..256 bytes and its lookup `u8 name(u8 index)`, which a generated
document calls but does not declare, placed in ROM by the existing
generated-table path of each target; the table is read only as the whole value
of a local declaration or assignment.
`SdkPluginProgramAnalysis.DeclareBankedData(name, bytes)` declares a banked
read-only ROM data table of 1..65,536 bytes without a `u8 name(u8)` lookup,
read by library source through the `bank_read(string table, u16 offset)`
hardware work (#3346, #4821).
`SdkPluginProgramAnalysis.DeclareImportedRomTable(name, resource)` names a
banked table of the same limits whose bytes the analyzer cannot know: they
come from the target's import of the top-level resource declaration
`resource`, the one the compiler writes for a `Scene.Load("level.tmj");`
statement included, and the machine extension of the plugin's library on that target
writes them (#4941). The Game Boy hands an extension its library's tables in
`GameBoyMachineExtension.FillImportedRomTables`, once it has imported the
program's maps, with the tile numbers each map's animated tiles got.
The Master System and Game Gear call `MasterSystemMachineExtension.FillImportedRomTable`
once per table after static setup on each build attempt. Returning `null` leaves
the table unfilled. An empty byte array breaks the extension contract.
A reachable read of an unfilled table fails with a diagnostic naming
the table and the declaration.

Portable2D takes the program's tile kinds from the bound program's `enum
TileKind`, the members in order, the first standing for no kind, and the kinds
it collects from the kind each `Scene.Collect` operation reads, the constant the
language folded its argument to (#2717). Every scene import then writes each
cell's kind position into bits 3..7 of its flags, stops the build on a name the
kinds do not hold (Portable2D's tile kinds, #1442), numbers its cells of the
collected kinds, reads the tile each turns into from the tileset's `collected`
and `name` properties, and stops the build on a scene that cannot hold them
(Portable2D's collectibles, #1444). The tiles the program draws with
`Scene.SetTile` are the arguments of its `[tile_name]` parameter, which the
SDK's binder numbers before type checking and hands to every scene import,
which finds its tileset tile of each name; the program keeps one table of their
flags, and the build stops at the call on a name no scene holds (Portable2D's
tile changes, #1502, #2616).

A program analyzer declares a fact of the program for its own library with
`DeclareFact(name, value, at)`, its name under the plugin's id as every
descriptor id's, at an element of the view: the host keeps the facts of the
run the build keeps, in order, and reads none; the library's compile-time
assembly reads back those it names and judges them (#3425).
Portable2D declares each draw whose effect can be
`Flash` or `Glow`: its compile-time assembly shows those effects in colors of
their own where the target has room for them, and otherwise
warns at each of those draws that it blinks, with the reason that
fits the target (Portable2D's sprite effects, #2403, #2404, #2625); and it
declares the HUD's rows, at most once, at the `Hud.Print` that names the last
(#3236).

### Constants the analyses decide

The target gives each of its constants a value, which an analyzer reads with
`SdkPluginProgramAnalysis.TargetConstant(owner, name)` (the screen's height for
`Viewport.Height`), each but whether the HUD is drawn with sprites, which
Portable2D decides after the analyses, from the program's camera (#3375). An
analyzer declares the value a constant takes in this program with
`DeclareConstant(owner, name, value, at)`, at the element of the
view that decides it. Only the constants a program decides may be declared; the
rest, such as the cells the targets lay out, are the target's alone. The host
binds the program with the target's values first.
When a run of the analyzers declares other values, the host binds the program
with them and runs the analyzers again, until a run declares the values it was
bound with, which the build keeps (#3370). Values that come back to those of an
earlier round never hold. So do values still changing after one round for each
constant and one more. Either is an error at the last declaration of the
constant that changed last. It names that constant, the values the runs gave it,
and the constants whose values changed between the last two runs, each in words
the game's author reads (`Viewport.Height`, or what a reserved constant
decides). A program whose analyzers
declare no other value binds and runs them once. Roslyn's generators cannot
change a compilation's constants. Here a fact of the program, such as the
playfield's height under a HUD, is a constant that a game reads at no run-time
cost, and every such constant settles through this one fixed point. Portable2D
declares three of them. `Portable2DHud` declares `Viewport.Height` under the HUD,
and the rows below it a television may crop (the target's `__rs_cropped_rows`,
1 on the NES), and its rows give the HUD's first screen row, both to SDK source
and to the targets. `Portable2DSpriteEffects` declares `__rs_sprite_palette_effects`, 1
where a draw can ask for Flash or Glow. SDK source steps the effects by it, and
the targets look for their colors by it. It also declares `__rs_screen_effects`, 1
where the program plays a screen effect (`Screen.Play`), by which each target's
source keeps and darkens the palettes' colors (#4954, #4955, #4956).

Portable2D's tile kinds are SDK source: `Scene.TouchTiles`
that answers a walk (`TileTouch`) over the tiles of the box with a kind, and the
game dispatches on each kind itself (#2627).

Portable2D's managed game is SDK source: `Game.Run`
(`game.rcs`) whose loop calls the services, extension points the game analyzer
implements for what the program uses. The analyzer finds the one call by its
symbol in the program view and reports another call, or one outside Main's
statements, at that call (#2617).

Portable2D's camera follow is SDK source with its
state in static fields (`follow.rcs`). The game analyzer finds the registration,
the policy calls and the finite Tiled bounds in the program view, and its
`camera` document implements the follow's extension points with literals and
specializes `__rs_game_Frame`, the frame boundary of Game.Run's loop, for the
game type. The host neither identifies these calls nor owns their meaning.

A value operation uses `SdkPluginIntegerLoweringContext`, which exposes
immutable compile-time operands and the bounded result terminal, with no raw
emitter or runtime evaluator. An integer operation's return kind is its
result's language type: `U8` or `I16`, which its extern declares as `u8` or
`i16`. The preflight requires the matching bounded result terminal before a
hook can run. A `U8` result is a byte in `A`, which the target widens where a
word is needed as it widens any `u8`; an `I16` result is a complete word in
`HL` on Game Boy and `A:X` on NES. Portable2D's `Input` is no plugin
operation: it is the library's source over the target's `pad_read` hardware
work (#3347).

`RetroSharp.Portable2D.CameraAabbHitTop` illustrates a library operation
with runtime operands. The plugin declares their roles, the folded flags
and the library emitter hook. Portable2D reads the query, checks the
geometry and chooses a collision plan. Its machine extensions resolve the
active map and emit the query using the machine's word convention. Neither
a camera port nor a catalog entry is needed.

An operand range error names the source call, its argument number and the
allowed range on the selected target. A library helper that forwards an
argument keeps the caller's location and spelling through expansion. This
distinguishes calls such as `Camera.AabbTiles` and `Camera.AabbOverlaps` even
when they use the same intrinsic. An operation's `DisplayName` can name a
library operation without a source call.

Each runtime pass preflights reachable bound calls, including returned helpers
and branch expressions, before startup or storage-planning emission. A
plugin's own value hooks are supported only with zero runtime operands,
returning `U8` or `I16` through `LowerInteger`; Portable2D's emitters take the
runtime operands their entry declares. Other value contracts fail before
emission. `FoldedConstant` preserves binding failure as
a nullable immutable constant so the SDK can issue its existing diagnostic;
the resolver rejects any unbound operand remaining after validation.

`Palette.Background` and `Palette.Sprite` declare a `BackgroundPalette` or
`SpritePalette`. Portable2D binds the resource to an `SdkPluginPaletteDescriptor`
with a kind, a nonnegative slot and four tones in `0..3`. For `Palette.Set`,
Portable2D reads two constants into an `SdkPluginRawPaletteDescriptor`.
Both descriptors live in the library. Each machine extension checks the
supported ranges and encodes the colors. The target schedules safe writes
to palette registers or RAM.

`Input` and its queries were a plugin operation family with an input port;
since #3347 they are the library's source over `pad_read`, and the plugin has
no input operation, port or hook. The
[historical qualification](history/portable2d-extraction/Portable2DInputIsDownQualification.md)
and the [migration evidence](history/portable2d-extraction/Portable2DInputIsDownMigration.md)
record the seam it replaced.

### Program view

A program analyzer reads `SdkPluginProgramAnalysis.View` (`SdkPluginProgramView`), a narrow view of facts,
not the syntax tree.
`Sdk.Frontend` builds it, the first time a plugin reads it, from the bind the lowering of aggregate declarations
reads, on the merged program as written, for the build's target:

- **Symbols.** `SdkPluginSymbol` is one object per declared thing: a type, function, field,
  constant, enum member, global, parameter or local. It has its authored `Name` and `Namespace`,
  its `Container`, the `Package` (library import path) that declares it, null for the author's,
  its `IntrinsicId`, where its name is written, its members, conformances, type (for an enum symbol,
  its compiler-decided storage integer type: `u8`, `u16`, or `i16`), parameters, an
  instance method's implicit receiver first, `TypeParameters` (for a generic struct or union,
  its own declared type parameters including `const` parameters; for a function, its declaring type's
  first, each a `TypeParameter` symbol, then one for each parameter of an interface type, named
  after it, as the language specializes such a function for each argument's type; an interface member's body has one,
  for its receiver, as the language compiles the body for each type that takes it), its constant value and its `Body`,
  and whether a member is `IsStatic`, a field or variable `IsArray` (with `ArrayLength` when its length
  is a compile-time constant integer), a `union` type's authored `CaseTypes` in declaration order,
  a function `IsExtensionPoint`, and a top-level variable the `Arguments` its declaration passes its
  factory, as `Hero` and `"walk"` for `Animation.Clip(Hero, "walk")`. Each overload has its
  own symbol. Its `[target]` variants share that symbol and the view shows the parameters and
  body for the build's target. `View.Find` gives the declarations of a
  namespace-qualified name, such as `RetroSharp.Portable2D.Screen.Play`; an analyzer recognizes a
  call by that symbol, so an author's own `Screen.Play` in another namespace is not the SDK's.
- **Types.** Each view gives one `SdkPluginTypeReference` per resolved type, including its type
  arguments. Compare references from the same view with `ReferenceEquals` across declarations,
  union cases, call arguments and runs. An alias gives its target's reference. For example,
  `ActorSlots<Enemy, MaxEnemies>` and `ActorSlots<Enemy, 4>` share a reference when the program
  declares `MaxEnemies` as `4`. A constant argument gives its value with no symbol when known.
  Each implicit type parameter has its own reference, distinct from its interface and from the
  other parameters of that interface.
- **Lookup.** `View.RunsNamed(type, name)` gives the runs a call `value.name(...)` through a value
  of the type enters, by the language's own lookup: the type's method (a struct's method or a
  struct's receiver function, with a receiver function over a type parameter whose constraints
  the type meets, such as `void Bump<T>(this T self) where T : IKind`), else the body it takes from
  an interface it conforms to, whose `Container` is that interface. Each run has the type
  arguments such a call gives: the type, for an interface body's receiver or the type parameter a
  receiver function over one takes its receiver as, so the run's calls through the receiver enter
  the type's own functions. It gives several where one step of the lookup does, such as two
  interfaces' bodies, which the language reports at the type, and none where the type has no such
  method. A member the type writes for another target only does not count. An analyzer that calls
  a method of the author's type from a generated document asks this instead of filtering
  functions by name, and walks or dispatches to the runs it gives.
- **Flow.** A body is an `SdkPluginFlow` tree in evaluation order: calls, stores, branches,
  loops, `switch`, exits, `!`, `&&`, `||`, and conditions whose value is known on the build's
  target, the target's constants included (`Viewport.Height == 240`). `Viewport.Height` is the
  playfield's, which the analyzers declare under the HUD they find (see "Constants the analyses
  decide"). A branch whose condition is
  known keeps both arms, so an analyzer sees a call in either, and `IsReachable` says which nodes
  folding keeps: it is false in the arm a known condition does not take (`if`, `?:`) and in the
  body and step of a loop whose condition is known false, and true elsewhere. A condition is known
  only when it folds whole (`&&` and `||` only when both sides do); a `switch` is never decided;
  exits are not considered (a call after `return` stays reachable). Each condition, known or not,
  is a sequence with the condition's span, where an analyzer can report about it. A call is an unconditional
  statement of a function when it is reached from its top sequence through sequences and the arm
  a known condition takes.
- **Calls.** `SdkPluginCall` has the target the bind resolves (the function it chooses among a
  name's declarations by the arguments' types, for the build's target) and its arguments as written,
  the value a call passes first (its receiver) first. Each argument has the
  parameter of the chosen function that takes it, as the bind took it when it chose the function
  (`NameBinding.ParameterOf`; a method's receiver is the method's `this`, `NameBinding.ReceiverValueOf`),
  or none when the bind chooses no function. Each argument also has
  its constant value, the constant values it can take (each branch of a conditional or arm of a
  switch expression, when every one is constant), the declaration it names and its field path.
  A value over the target's constants is constant (`Viewport.Width / 2 - 16`, an author's
  `const i16 Lead = Viewport.Height == 144 ? 12 : 40`), and so are `countof`, an element of a
  const array at a constant index, and `sizeof` and `offsetof` of a type whose layout is the same
  on every target (a scalar, an enum or a struct of those, a generic struct's through its type
  arguments; not a union or a struct), each read from
  its declaration, though not yet through a constant they initialize (#2837); a call is not folded, so the value of an
  `inline pure` function's call is not constant in the view (#2879 folds it later).
  A call through a value of a type parameter
  or an interface targets the interface's method; `Runs` gives the functions it may run, each
  case's for a value of a union. A generic call has its `TypeArguments`, those of the declaration
  the view shows of its target, written or inferred, then the
  type of the argument of each interface-typed parameter (a forwarded one gives its own implicit type
  parameter); a call of an interface member's body gives its receiver's type parameter the type of the
  value it passes as the receiver (in the body's own flow, its receiver gives its own), in the terms of the function it is written in (`T` stands for that function's `T`); empty for a
  call that is not generic, null for one whose type arguments are known only once the generic is
  specialized, such as an argument through a member of a type parameter's value.
- **Runs.** What the program runs is given as the language compiles it, one specialization at a
  time (#2957). `View.Main` is the run (`SdkPluginRun`) of the program's entry, `Main` with no
  parameters by the language's rule, of its declarations the one for the build's target; a run is a
  function and the type arguments of its `TypeParameters`, a type for each type parameter and the
  type of the value of each interface-typed parameter or, for an interface member's body, of its
  receiver, so a body runs once for each type that takes it, a call on its receiver running that
  type's member (`Count()` in `IWaiter.Hold` runs `Waiter.Count`). A run's `Body` is its function's flow as
  the bind gives it under those type arguments: each call's target looked up again through a value
  (a struct's method, a struct's receiver function), its `Runs`, each argument's parameter and field
  path, its type arguments, those the call's own view leaves null included when they are known
  there (`Take(a.pos)` in a run whose `T` is a `Bat`), and the conditions they decide, a `const`
  type parameter's (`if (N > 1)`) included, with what those leave out (`IsReachable`); a run with
  no type arguments has its function's `Body` itself. Its `Calls` give each call node of that body,
  every arm, with the runs it enters: its target with the call's type arguments, or, through a
  value of a union, each case's function with the type arguments the language takes it with for
  that case (`Box<Fader>.Step` and `Box<Calm>.Step` are two runs). The host gives one run per
  function and type arguments, so a plugin compares runs by reference: constant arguments are one
  run by their value however written (`2`, `0x02`, a constant `Two`). A call that would enter a run
  whose type arguments grow out of those of a run of the same function that led to it
  (`Grow<Wrap<T>>` inside `Grow<T>`), which the language refuses (RS1304), enters none, so every
  walk of the runs ends. `View.Run(function, typeArguments)` gives the run of a function a
  generated document calls; it takes only type references the view handed out.
- **Defaults.** A default value runs where a call leaves its argument out (#3184), so a call's
  node holds, after the flow of its written arguments, the flow of each default it leaves out, in
  parameter order: the defaults of the function the bind chooses for the call (none when it chooses
  none, nor through an interface or union value, whose members' parameters have none). Each is
  walked as written in its function, under the type arguments the call enters it with
  (`Show<Bat>()` with a default `Size<T>()` runs `Size<Bat>`), and a bare read of a parameter before
  it is the argument the call binds to that parameter, or that parameter's own default: its
  constant, values, declaration and field path in the caller's terms (`Tint(e)` in the default of
  `Show(Effect e, ...)` called as `Show(Effect.Flash)` passes `Flash`); a read inside an expression
  (`e + 1`) has no facts, and a condition reading it is not known. A walk reaches a default's calls
  once per call that leaves its parameter out, even where the function never reads it. A default
  that needs itself, which the language rejects later, holds no flow where it repeats. A
  parameter whose default is a constant has it as its `Value`, which a call that leaves it out
  passes (Portable2D's input analyzer follows a button there, #3347). A top-level resource handle
  (`SceneAsset Hall = Scene.Load("hall.tmj")`) has as its `Value` the one a field of its type holds
  when it names it, as the selector lowering stores it (the AI plugin's `assets.scenes`, #4266).
- **Stores.** A write's `SdkPluginFieldPath` is its root (a parameter, the receiver, a local, a
  static field or a global) and the fields after it, up to the first element index. A `ref`
  local is the place its declaration binds. A `Return` node has such a path as its `Read` when
  the value it returns is a place (`return body.x;`, the body of `=> body.x`), and none when it
  computes its value, a call's result included: the AI plugin reads there which field an actor's
  `X()`, `Y()` and `IsActive()` return (#4463).
- **Diagnostics.** `Report(span, message)` takes a span the view handed out; the host reports
  every reported error together, each where its element is written, as RS1900. An analyzer's
  `Warn(span, message)` takes such a span as well; the host reports it as RS2001 with the build's
  warnings, and the build goes on. A span the view did not give is a contract error. As a source
  generator's input in Roslyn, the view may come from a bind that holds errors, such as a name the
  program does not declare or an extension point named outside its library, so an element may be
  missing from it; the host reports those errors first, before an analyzer's errors or a failure
  of an analyzer.

### Extension points and generated documents

An extension point is a top-level function of SDK library source, a plugin's source package or a
file of a library, marked `[extension]`: its body is its default, which an implementation replaces,
as a weak definition a strong one overrides. It is its library's, as an internal member is its
assembly's: only the files of that library, its source package and its generated documents
included, call it, and a name elsewhere that the bind resolves to one, by any spelling, is RS1900
at the name. `Sdk.Frontend` reads the attribute, and the view gives it as
`SdkPluginSymbol.IsExtensionPoint`; the language does not know it. A generic point has one default body, which the
language specializes as any generic function, and a document may give a specialization its own. Each of these is RS1900 at the function: `[extension]` in the
author's source, on an instance method, a receiver function or an extern, or on a function with
`[target]` variants.

- **Generated documents.** A program analyzer adds a document with
  `SdkPluginProgramAnalysis.AddSource(name, text)`, as Roslyn's generators add source. The
  document, `<generated {analyzer id}/{name}>`, is a file of the library of its plugin's source
  package, which the program must import, in its root namespace. Each of its top-level
  declarations is a function with the name and the signature of a point of that library (return
  type, type parameters, parameters with their types, names and `ref`, `inline`, `pure`), its
  parameters without defaults, which the point's declaration gives: the point takes its body, and
  keeps its own declaration. At most one document implements a point; a document writes no
  `import` or `using` and declares no point. Each broken rule is RS1900 where the document writes
  it. The analyzers do not see the documents: when one is added, the host composes the program
  again from the files it read, with each document in its library, and binds it, so an error in a
  document's body is reported in the document. A build with no document binds once.
- **Specializations.** For a generic point, a document's function of its name with no type
  parameters, concrete types in place of the point's type parameters and the rest of its signature
  (parameter names and `ref`, without defaults, `inline`, `pure`) specializes the point for those
  types, as C++'s explicit specialization: a call that closes the point to them runs its body, any
  other the default. `Sdk.Frontend` checks only that shape (RS1900 when it is not the point's) and
  passes the function to the language under a name of the compiler's, `__rs_spec_<n>_<point>`, which
  no declaration may take (RS1900 at the declaration). The language unifies its types with the
  point's: types that close no declaration of the point (RS1300), a vector another specialization
  gives (RS1300) or one that breaks the point's constraints (RS1302) is an error at the document's
  function. The function is not emitted itself, and one no call reaches is checked no further than the bind, as the
  body of a generic no call specializes. A point that takes a value of a game's type, as
  Portable2D's `__rs_triggers_Update<P>(ref P player, ...)`, which `Triggers.Update` forwards to, declares its
  type parameter without a constraint, and a document specializes it for each game type (#2966, #2626).
- **Names.** A document writes literals, the names of its library and the names the view gives,
  never the author's text. It names a declaration of the program, the author's or a library's, by
  `SdkPluginSymbol.GlobalName` (`global::Game.Player`), and a type by
  `SdkPluginTypeReference.GlobalName` (`global::Game.Slots<global::Game.Bat, 4>`): a `global::` path
  starts at the global namespace, so it names that declaration from any file, past what the
  library's namespace, the document or a local declares. A declaration of a physical game is named
  by its author's path, as a library's is (`global::Game.Player` for `Player` in `src/main.rcs` of
  a game rooted at `Game`); `GlobalName` is for a document's text, and a message names a
  declaration by its `QualifiedName`.
- **Own declarations.** Besides its implementations, a document may declare functions, types,
  constants and const arrays of its own, which its implementations use; it declares no other
  top-level variable, and `[extension]` on none of them. A function with a point's name but not
  its signature is RS1900 there. The author never names them: the second bind must bind every name
  outside the documents and the replaced default bodies to what the first bind bound it to. A name
  of author code that a document's declaration would take, by shadowing it or by making it
  ambiguous, is RS1900 at that name, which asks to qualify it; the same in a library file is an
  internal compiler error naming the analyzer.
- **Generator context.** `SdkPluginProgramAnalysis.ReadResource(resource)` gives what the library
  that prepares the build makes of the file a top-level resource of the view loads, read by the
  reader that loads it for the build, given the resource's id: a `JsonElement` of the library's own
  shape, which its analyzer deserializes, so the host holds no type of the format. Unlike a Roslyn
  analyzer, which parses an additional file (`AdditionalText`) itself, the analyzer gets the reading
  of the library's own reader: the plugin and the library's compile-time assembly share no type but
  the contract's and the shared framework's, so the reading crosses as JSON. Portable2D's reader
  reads a scene's Tiled map (by the importer that loads the world) and a font's path and character
  set (`{ Path, Characters, PrintableCharacters }` for `FontAsset`, where `PrintableCharacters` is
  the authored characters plus a space when the font lacks one, because a space prints as the blank
  cell), and a sprite's file for the console being built (`SpriteArt.ReadForGame`: its box, the frames
  of its tags, each point's place in every frame and the pairs of tags of which one plays over the
  other, with the points of their frames, or what keeps each from being used; null for a file the
  build refuses), and the file of no other resource, a contract error; its plugin reads the map as `Portable2DTiledMap`:
  the path the resource names it by, its scene size in tiles, its stream row, its object layers by
  layer name, each with its objects in authored order (id, kind, rounded position and size, 0 by 0
  for a point, whether it is a tile object, whose y is its bottom edge, its rotation, every other
  custom property as authored text, its Name field, empty when it has none, and its own type or
  class, empty when it has none, which unlike the kind does not fall back to the Name, and a rotation
  that is not a number, which a `.tmx` map may write, as `NaN`), its tile size, its remembered
  cells and its animated tiles (`Animations`: each animation of the plan the targets import, in
  its order, as its frames' durations in 60 Hz ticks, the tiles the program draws included, those
  it names to `Scene.SetTile` or another `[tile_name]` parameter and the tiles collected items
  leave; the preparation decides those names after the analyses, so a run whose names animate a
  tile no map places runs again with them, #4945); a field the reader and the
  plugin do not both name fails the first map a build reads.
  The importer refuses an infinite map and two object layers of one name.
  The file is the asset path of the resource factory that initializes the declaration, found by
  the bind; an error in it carries a note at the declaration (#2584). A top-level variable that no
  factory call initializes is the author's error at its declaration, after the bind's errors, as
  every top-level variable is a resource. A symbol that is no top-level variable of the view, or a
  resource whose factory takes no path, is a contract error.
  A block-local resource reaches no plugin: the bind leaves the arguments of the calls that take
  one to the resource binder, so the view gives them no symbol. A resource a statement loads,
  `Scene.Load("level.tmj");`, is a top-level variable of the view as a declared one is: as C#
  writes the declaration its top-level statements run in, the compiler writes one for it, of the
  resource's declaration type, named by the call with its file (`Scene.Load("level.tmj")`, a name
  no source can declare or name), initialized by the author's call, and the targets' imports carry
  it as the scene's declaration (#4946). The view gives it for a statement the run from `Main`
  reaches where the constant conditions let it run, one of each type no top-level declaration has:
  the first such statements load, as the functions are written; the static setup refuses a program
  with more where they cannot stand together. `DeclareRomTable(name, bytes)`
  declares a table and its lookup, which the documents call; `DeclareBankedData(name, bytes)`
  declares a 1..65,536-byte banked ROM data table for `bank_read`; `DeclareImportedRomTable(name,
  resource)` names one whose bytes the library's machine extension writes from the target's import
  of `resource`.
- **Game.Run's services and the triggers.** Portable2D's game analyzer (`Portable2DManagedGameAnalyzer`,
  `RetroSharp.Portable2D.Game`) first writes the `triggers` document (`Portable2DTriggers`): for each
  player type a specialization of `__rs_triggers_Update`, the point `Triggers.Update` forwards to, with
  a block per scene `Scene.Load` loads that has objects whose class names a trigger type whose handlers take that
  player, the ROM columns of those objects and the static class `__rs_triggers_State` that keeps
  whether the player is inside each one. Once the spawns are read, it warns about an object whose
  class names no trigger type in a layer no spawn call reads. Then it walks the
  calls from `Main` under their type arguments, reports a manual operation a managed game
  reaches, an operation that depends on the active scene after `Scene.Activate` and a manual
  game's managed-only call at the call written outside the plugin's library, and implements in a
  generated document the services of Game.Run's loop the program needs. The view holds no
  document, so the walk and the active-scene check enter, at each `Triggers.Update` call, the
  handlers the triggers document runs from it, from the dispatch the analyzer wrote: a departure
  from Roslyn, whose analyzers see the generated code, until the view holds the documents.

## Descriptor Shape

The contract is descriptor-first and host-registered. Its physical owner is
`RetroSharp.Sdk.Plugin.Abstractions`, a packable `net10.0` leaf module with
no RetroSharp project references. Authoring types use the
`RetroSharp.Sdk.Plugin` namespace. The Platformer2D reference plugin references only
this module from RetroSharp; compiled-reference and exported-signature guards
enforce the boundary.

The module owns immutable descriptors, runtime and compile-time operand values,
validator/lowering contexts, asset-importer context/results and immutable tables,
and the minimal target emitter. Return kinds and operand descriptions belong to
the plugin contract. Source packages supply immutable target-neutral text, with
target-specific selection handled by the existing source-language mechanisms.
No author-facing signature contains a compiler catalog or internal intrinsic type.

A resource declaration is library-neutral (#3424): the plugin declares its id,
its factory and declaration type, its forms, whether it is a set-up statement
(`Statement`) or may be declared block-local in `Main` (`BlockLocal`), and the
resources it consumes. List scalar parameters evaluated at run time by zero-based
slot in `RuntimeOperands`. The typed function path evaluates them once in source order
and binds each value to its parameter slot. Other arguments retain their source
form for the resource binder. What a named resource means in C# is its library's: the
compile-time assembly hands `SdkResourceBinder.Bind` a `SdkResourceDeclarationBinder`
per id, which builds the typed declaration from the `SdkResourceDeclaration` the
host reads (its handle, operands, asset paths and text). Portable2D's binders
and typed declarations
live in `RetroSharp.Sdk.Portable2D` (`Portable2DResources`,
`SdkTypedResourceDeclarations.cs`), and a named resource no binder binds is an
error at its factory. Its target
ports and lowering contexts are no longer in the contract (#3423): it keeps the
generic statement and value contexts, the raw emitter and the integer result
port, and a hook declared with `SdkPluginTargetLoweringDescriptor.LibraryEmitter`
says that a target lowers the operation with the library's own compile-time
emitter (ADR 0019 D4), which the target reaches and the plugin does not.
Portable2D declares its operations this way. It checks their contracts
in `Portable2DOperationContracts` during frontend preparation and lowers the calls
in its machine extensions. The SDK host preflights plugins that provide
their own raw or integer lowering and invokes them through
`PluginCallLowering` after the library extensions.

`RetroSharp.Sdk.CompilerModel` references Plugin.Abstractions and retains
`SdkPluginRegistry`, host asset requests, resource routing, target-support and
capability calculations, and effective intrinsic catalogs. A single compiler-side
adapter translates plugin return kinds and operand descriptions into the
intrinsic model and resolved operands back into plugin values. The SDK frontend
and targets use that adapter; physical lowering and emission remain target-owned.

Descriptor invariants (required text, namespaced ids, duplicate importers,
declared capabilities, and operation/hook consistency) and their tests belong to
Plugin.Abstractions. Compiler compatibility enforcement and registration tests
remain with CompilerModel.

The descriptor shape is:

```csharp
SdkPluginDescriptor
  Id: "RetroSharp.Platformer2D"
  Version: "0.1.0"
  RequiredCompilerAbi: "sdk-plugin-static-v2"
  SourcePackage: SdkPluginSourcePackageDescriptor  // import path + source text
  ResourceDeclarations: SdkPluginResourceDeclarationDescriptor[]
  Operations: SdkPluginOperationDescriptor[]
  Capabilities: SdkPluginCapabilityDescriptor[]
  AssetImporters: SdkPluginAssetImporterDescriptor[]
  Validators: SdkPluginValidatorDescriptor[]
  TargetLoweringHooks: SdkPluginTargetLoweringDescriptor[]  // a hook, or LibraryEmitter; each declares ProvidedCapabilities
  Compatibility: SdkPluginCompatibilityDescriptor
```

Important constraints:

- The host registers descriptors explicitly when constructing the compiler or
  target compilation pipeline.
- Descriptor ids are namespaced by plugin id, for example
  `RetroSharp.Platformer2D.CameraAabbTiles`. The descriptor constructor rejects
  ids that are not namespaced and rejects operations that require a capability
  the plugin does not declare. A resource declaration's id is the exception: it
  is the name the library's source gives the resource
  (`[resource("world_load")]`), which the plugin declares and does not choose.
  `SdkResourceDeclarationRegistry` holds only what the registered plugins
  declare, and refuses two plugins that declare one id.
- Capabilities are enforced per target. An operation is only lowerable on a
  target when a lowering hook for that `(target, operation)` exists **and** the
  hook's `ProvidedCapabilities` cover the operation's `RequiredCapabilities`.
  Missing hook and missing capability produce distinct diagnostics:
  - `Target '<t>' does not support SDK plugin feature '<op>' on extern function '<fn>'.`
  - `Target '<t>' does not provide SDK plugin capability '<cap>' required by feature '<op>' on extern function '<fn>'.`
- A descriptor may point at host-side importer, validator, or lowering hook
  implementations, but those hooks are compiler services, not target runtime
  features.
- Asset importers receive a resolved identity, declared and absolute source
  paths, and an immutable view of the bytes read by the project host. Their
  result is generated source plus named byte tables; they do not receive a
  target id, address, bank, pointer, or command-execution service.
- Source packages remain the public source surface. The compiler should not
  learn plugin facade names as hard-coded public API strings.
- The host passes `SdkPluginRegistry` explicitly to the target compiler. The
  compiler builds an effective target intrinsic catalog through
  `TargetIntrinsicCatalog.WithSdkPlugins(...)` and an effective source library
  registry through `SdkLibraryRegistry.WithSdkPlugins(...)`.
- Resource ids resolve through `SdkResourceDeclarationRegistry`, so plugin ids
  such as `RetroSharp.Platformer2D.CollisionProfile` need no central table entry.

## First Slice

The first implementation slice after #252 is deliberately small and is now
represented by focused tests:

1. Add a static `SdkPluginDescriptor` model and a host-provided registry.
2. Allow the host to register one plugin descriptor directly in-process; do not
   scan assemblies, load binaries, or read package feeds.
3. Prove one plugin can register:
   - one source package;
   - one resource declaration kind;
   - one validator for that resource or operation;
   - one capability declaration;
   - one per-target lowering hook for a single target.
4. Keep all existing GB/NES output unchanged unless the proof sample opts into
   the plugin.

The current proof is the experimental `RetroSharp.Sdk.Plugins.Platformer2D`
project. Its public `Platformer2DPluginEntryPoint` exposes the descriptor from
`Platformer2DPlugin.Create()` to an explicitly selected host assembly path. It
supplies a source package with `Platformer.GroundProbe()`, a namespaced plugin operation descriptor, a
validator, a `RetroSharp.Platformer2D.CollisionProbe` capability, and a Game Boy
lowering hook that grants that capability and emits a single target byte
(`nop`) through the static hook emitter. Game Boy compiles through the hook when
the registry is provided; NES fails before lowering because it does not opt into
that hook. Focused tests still exercise the descriptor/registry/catalog paths in
isolation, including capability-gap and validator-rejection diagnostics.

`RetroSharp.Sdk.Plugins.Portable2D` is the production bounded-resource proof.
Its `SpriteAsset` registration declares immutable factory forms and that a
sprite may be declared block-local, which Portable2D's compile-time assembly
binds, interprets and validates; it owns the namespaced Sprite
query/draw descriptors and their requirement effects. CompilerModel continues
to own generic lexical handles, erasure and ordered static setup, but has no
`SpriteAssetDeclaration`, built-in `sprite_asset` factory, or Sprite-specific
binding/interpretation switch. On every target, Portable2D's lowering for it
(`RetroSharp.Sdk.Portable2D.GameBoy`, `.MasterSystem` and `.NES`) lowers the
sprite draw, `Sprite.Width` and animation clips over the target's memory and
code builder. The targets retain all VRAM/CHR, OAM, DMA, rebasing and
resource-before-world policy. This does not establish a
generic resource IR or a mutable compiler callback surface.

## Compile-Time Asset Importers

Issue #595 introduced the asset-importer acceptance scaffold. A project resource is resolved
and read once by the host before its target builds are created. The shared
frontend then invokes the registered importer with the same target-neutral
identity and bytes for each selected target. The importer returns:

- generated RetroSharp source for reusable imported resource semantics;
- named immutable byte tables, each containing 1 through 256 bytes.

Every ROM table, of an importer, an analyzer, project immutable
data or a `const` array, follows one rule (`CompilerGeneratedRomTable`): its name
is an identifier that is not a keyword, declared once in a build and by no other
function, and it holds 1 through 256 bytes; an error names who declared it. The
frontend declares one `u8 <name>(u8 index)` lookup per table and merges the tables.
Importer source calls those lookups but does not declare them itself.

An importer reports a problem of the asset with `SdkPluginAuthorException`: the
build fails with an `RS3301` error with its message in the asset's file. A
`SdkPluginContractException`, a missing result or a table that breaks the rule
above is an internal compiler error naming the plugin, its importer and the
asset; any other exception propagates as thrown.

The importer's `<generated assets>` source stays plain source, not a generated
document: it is the asset's API, which author code calls, written from the
asset's bytes before any bind, while a generated document is written from the
program view after the first bind and author code never names what it declares.
Making it one would either let author code name generated declarations or end
what an importer is for. Both backends already
emit these tables in ordinal name order and lower each call to a bounded direct
ROM lookup; the plugin never sees their addresses or placement.

PushBox was the acceptance scaffold for this mechanism and is no longer a
plugin. Its project-owned immutable data declares the 28 byte columns used by
the game from its readable level source. No Sokoban concept is part of the plugin
contract, language, Portable2D, frontend semantics, or either target.

## Project Immutable Data

Ordinary games declare immutable byte tables without a plugin:

```json
{ "immutableData": [{ "name": "signals", "path": "assets/signals.json" }] }
```

Paths resolve relative to the owning project. Each entry has a unique ASCII
identifier `name` and a non-empty `path`. Its artifact contains a non-empty
`tables` array. Every table has an ASCII identifier `name` and exactly one of:

- `values`: an array of 1..256 integer bytes (0..255).
- `select`: one fixed byte projection over each authored text record.

A projection artifact also declares `alphabet` (distinct ASCII characters) and
1..255 `records`. Each record has a unique non-empty string `id` and `rows`:
1..255 equally sized strings of 1..255 characters from the alphabet. Records
stay in declaration order; characters are visited in row order, left to right.
Extra metadata is ignored by compilation and may be checked by game tests.
There is no implicit centering, padding, flood fill, or interpretation of symbols.

Each `select` declares `operation` and `symbols` (distinct alphabet members).
The complete fixed operation set is:

| Operation | Required fields | Result byte per record |
| --- | --- | --- |
| `bits` | `row`, `offset` | Up to eight matching characters from that row, starting at offset, become bits 0..7. Positions after the row end are zero. Row and offset must be inside every record. |
| `count` | none | Number of matching characters; a result above 255 is rejected. |
| `x`, `y` | `occurrence`, `default` | Zero-based coordinate of the selected matching occurrence, or the default byte when absent. |

All numeric selector fields are integer bytes. Unsupported operations or fields,
duplicate JSON properties, record/table identities, invalid values, dimensions,
and resulting function collisions fail deterministically with the artifact path
and relevant record/table identity. Invalid JSON (RS3000) and invalid values
(RS3001) point into the data file. No scripts, expressions, target configuration,
or arbitrary transformations are evaluated. The neutral executable fixture is
`validation/fixtures/immutable-data-neutral`.

The lookup name is the artifact name, underscore, and table name, for example
`signals_bits(u8 index)`. Resulting names must be unique across artifacts and
source functions. The caller must bound the index below the table length; this
surface adds no hidden bounds checking. Tables stay in declaration order while
existing target emission uses ordinal function-name ordering.

The frontend contributes the `inline pure u8` declaration and the existing
`CompilerGeneratedRomTable` model. ROM placement and direct constant-time lookup
remain target-owned. Only projected bytes enter the cartridge: text records and
metadata are not runtime data. A normal project build reads the maintained
artifact directly; no generated payload or freshness command is involved.

## Host Registration

The host, not the compiler, decides which plugins are active. The RetroSharp CLI
loads the bundled Portable2D descriptor from
`sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll` whenever its bundled
Portable2D source library is enabled. Other reusable plugins are loaded only
from explicitly named local assemblies. `--no-default-libraries` removes both
host-owned Portable2D pieces, so an opting-out consumer must explicitly provide
both its selected source library and descriptor. Descriptors are merged into one
`SdkPluginRegistry` before frontend preparation and passed to
the ROM compiler as `sdkPluginRegistry`. The CLI obtains `Portable2DFrontend.Instance`
and the machine extensions selected by that registry from `RetroSharp.Sdk.Bundle`.
With no Portable2D plugin the machine extension set is empty.

- `--sdk-plugin-path <dll-or-retrosharp-package.json>` is repeatable and works for both a single
  source build and a project build. Relative paths use the process's current
  working directory, not the source or project directory; the host resolves
  each path to an absolute path before loading.
- An external plugin requires declarative metadata and must expose exactly one public, concrete
  `ISdkPluginEntryPoint` implementation with a public parameterless
  constructor. The entry point returns one immutable `SdkPluginDescriptor`.
- All requested assemblies are inspected before path-loaded
  descriptors are registered in their command-line order. Missing, unreadable,
  non-managed, ambiguous, construction, and descriptor failures stop before
  source compilation and identify the supplied path without printing an
  internal stack trace.
- When two packages supply the same plugin id, RS3404 points to the second
  manifest's `packageId`. When plugins conflict over an import, operation,
  asset importer, storage group for a type or resource declaration, RS3404
  names both plugins at the second manifest's `plugin.assembly`. Select one
  provider. A plugin that repeats its own declaration breaks the plugin contract.
- A path-loaded descriptor's `RequiredCompilerAbi` must equal
  `sdk-plugin-static-v2`; an incompatible descriptor fails with its plugin id,
  requested ABI, and the supported ABI before registry registration.
- Plugin paths are deliberately not persisted in project manifests.
- Reusable compiler-semantic importers may receive resources declared as
  `{"name":"atlas","importer":"Example.Atlas","path":"assets/atlas.json"}`.
  The importer id must belong to an explicitly registered plugin, names are
  unique per importer, and paths resolve relative to the manifest.

`--sdk-plugin-path` is an explicit trusted-development mechanism. The plugin
constructor, descriptor factory, validators, importers, and lowering hooks run
as arbitrary code inside the compiler process. The CLI prints that trust
warning whenever a path-loaded plugin is requested. Each plugin has a separate,
non-collectible `AssemblyLoadContext` for the process lifetime. The host shares
its framework and `RetroSharp.Sdk.Plugin.Abstractions` identities; managed
dependencies come only from the package's declared private closure.

The bundled Portable2D descriptor is host-composed rather than compiler-owned.
Source that does not use its plugin operation remains subject to the same
zero-cost target lowering; other plugin source packages, resource ids, asset
importers, operations, and lowering hooks are present only when their host
registers them.

### Local packaged plugin preflight

`--sdk-plugin-path /path/to/product/retrosharp-package.json` activates the local
plugin declared by the schema-version 1 manifest. A project declaration such as
`"sdkDependencies": { "Acme.Probe": "1.0.0" }` restores and activates source and
plugin from the same locked package. A transitively restored SDK remains passive
until directly declared. Restore validates package bytes without loading code;
build runs preflight before the entry point. Local path inputs remain available
for development; use `--lib-path` with `--sdk-plugin-path` for a complete local
product override. The
manifest uses the layout from ADR 0002 and requires these plugin fields:

```json
{
  "schemaVersion": 1,
  "packageId": "Acme.Probe",
  "version": "1.0.0",
  "kind": "sdk-plugin",
  "libraryManifest": "retrosharp/retrosharp-library.json",
  "plugin": {
    "assembly": "plugin/net10.0/Acme.Probe.dll",
    "requiredContractVersion": "0.5.0-preview.1",
    "requiredCompilerAbi": "sdk-plugin-static-v2",
    "targetFramework": "net10.0",
    "entryPoint": "Acme.Entry",
    "dependencies": ["plugin/net10.0/Acme.Helper.dll"]
  }
}
```

`packageId` and `version` must equal the returned descriptor's `Id` and `Version`.
The `plugin` object may additionally declare `minimumCompilerVersion`,
and `maximumCompilerVersion`. Bounds are inclusive semantic
versions (`major.minor.patch`, optionally prerelease/build metadata); absent bounds
are unbounded. Prerelease ordering follows SemVer, and build metadata does not
affect ordering. Bounds must exactly match the descriptor's
compatibility metadata. Package paths must be relative and cannot contain traversal.
`libraryManifest` is path-validated here; the host pairs its import with the
activated descriptor and checks package identity/version before target lowering.

Passing a DLL also selects this format if `retrosharp-package.json` is adjacent,
or if the DLL occupies `<package>/plugin/net*/<assembly>.dll`. The latter layout
requires the root manifest even if it is missing or broken. A bare DLL without
metadata is rejected. The declared assembly must match the selected DLL. There
is no arbitrary ancestor search or plugin discovery.

Before loading an assembly, the CLI validates the manifest and reads PE metadata:

1. Require a readable, IL-only managed assembly and exactly one reference to the
   host-supplied `RetroSharp.Sdk.Plugin.Abstractions` contract. The manifest's
   exact `ContractVersion` and PE reference version/culture/public key identity
   must match the host. The current independently versioned contract is
   `0.5.0-preview.1`, with assembly version `0.5.0.0`; it remains experimental.
2. Reject any private copy of the contract anywhere in the package, including a
   renamed DLL with that assembly identity. Reject all other `RetroSharp.*`
   references, including Parser, CompilerModel, CLI, frontends and targets.
   Other PE references must identify assemblies supplied by the host's .NET
   framework or by `plugin.dependencies`. A `System.*` name alone does not
   qualify. `dependencies` is required and lists package-relative paths to
   every private managed runtime DLL, including transitive dependencies. Each
   DLL must be IL-only and its assembly identity must match the PE reference.
   Missing, undeclared, duplicate, native, or compiler-internal DLLs fail
   before plugin code runs. A host assembly with the same name never satisfies
   an undeclared private dependency.
   For restored NuGet SDKs, the locked archive must contain each declared DLL
   exactly once; its extracted bytes must match the archive. Additional DLLs
   and native payloads are rejected. Matching PDBs are optional.
3. Validate nominal ABI, manifest runtime against the PE TargetFrameworkAttribute
   and the host (`net10.0`), then the declared compiler range.
4. Verify exactly one visible, concrete, non-generic `ISdkPluginEntryPoint` with a
   public parameterless constructor. Its full type name must equal `entryPoint`.
   Local base classes and interfaces are inspected without executing code.

Only after preflight succeeds does the CLI load the inspected bytes, construct
the entry point, call its factory and cross-check the descriptor. A descriptor
disagreement is necessarily detected after this code has run and prevents
registration. Effective target capabilities still fail through the existing
checks before lowering. Static registration and the host-composed bundled plugin
remain internal routes. Only the fixed bundled plugin path uses the host's
internal loader; external registrations cannot select this route.

A DLL outside the package layout also requires an adjacent manifest. There is no
legacy or compatibility fallback for external plugins.
Compatibility errors identify the path/package, required and available values,
and a rebuild/version-selection remedy. `--sdk-plugin-diagnostics` opts into
technical exception details and stack traces; normal diagnostics omit them.

Private dependencies are resolved from the inspected package bytes in the
plugin's own context. The context shares only the framework and host contract;
it has no default-context fallback for private names. Plugin unloading and hot
reload are unsupported. Restore and packaging must provide the full managed
runtime closure before load; the loader does not restore packages or access
network feeds.

Plugins remain arbitrary **trusted in-process code**. Preflight checks declared
compatibility, not plugin behavior: it is not a sandbox, does not constrain
dynamic loads or file/network access after activation. Integration tests compile fresh assemblies
and assert that rejected preflight leaves module-initializer, static-constructor,
constructor and factory markers absent, and the assembly unloaded.

## Compiler-Only Build And Publish Mode

By default, building `RetroSharp.Cli` bundles the Portable2D source library under
`sdk/RetroSharp.Portable2D/` and the compiled descriptor under
`sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll`. For independent SDK authoring,
CI isolation, and frozen-consumer verification, the host project supports an explicit
compiler-only build and publish mode controlled by MSBuild property
`-p:RetroSharpCompilerOnly=true`.

This is build independence, not additional semantic extraction. Portable2D's
remaining compiler-owned semantics and target lowerers are unchanged; this mode
does not claim that all Portable2D semantics have moved into the external plugin.

### Build Graph and Output Isolation

Setting `RetroSharpCompilerOnly=true` produces the following effects in
`RetroSharp.Cli.csproj`:

- **Build graph decoupling**: The build-only `<ProjectReference>` to
  `RetroSharp.Sdk.Plugins.Portable2D` (`ReferenceOutputAssembly="false"`) is conditioned
  out, and all bundled SDK source/content items (`sdk/RetroSharp.Portable2D/**`) are
  excluded. The evaluated project graph contains zero concrete plugin project references
  and zero SDK content items. The compiler builds cleanly in an environment where
  `RetroSharp.Sdk.Plugins.Portable2D` does not exist or has not been restored.
- **Dedicated output paths**: To prevent incremental build caching or mode switching
  from leaving stale `sdk/` artifacts, compiler-only mode redirects outputs away from
  `bin/$(Configuration)/`:
  - `OutputPath`: `bin\compiler-only\$(Configuration)\`
  - `IntermediateOutputPath`: `obj\compiler-only\$(Configuration)\`
  Compilation products use separate directories. The acceptance test switches
  bundled → compiler-only → bundled and checks both resulting inventories.

### Local Build and Publish Commands

To build or publish compiler-only artifacts locally:

```bash
# Local build in compiler-only mode (outputs to bin/compiler-only/Debug/net10.0/):
dotnet build src/RetroSharp.Cli/RetroSharp.Cli.csproj -p:RetroSharpCompilerOnly=true

# Local publish in compiler-only mode (outputs to bin/compiler-only/Release/net10.0/publish/):
dotnet publish src/RetroSharp.Cli/RetroSharp.Cli.csproj -p:RetroSharpCompilerOnly=true -c Release
```

### Artifact Inventory

The documented commands produce a framework-dependent `net10.0` artifact without
an explicit runtime identifier. Both the Debug build and Release publish contain
exactly 39 files at their root, with default portable debug symbols:

- Host and compiler assemblies: `RetroSharp.Cli.dll`, `RetroSharp.Core.dll`,
  `RetroSharp.Parser.dll`, `RetroSharp.Language.Frontend.dll`,
  `RetroSharp.Sdk.Plugin.Abstractions.dll`, `RetroSharp.Sdk.CompilerModel.dll`,
  `RetroSharp.Sdk.Frontend.dll`, `RetroSharp.Sdk.Portable2D.dll`, `RetroSharp.Z80Family.dll`, `RetroSharp.GameBoy.dll`,
  `RetroSharp.MasterSystem.dll`,
  `RetroSharp.NES.dll`, `RetroSharp.LanguageServer.dll`.
- Third-party runtime dependencies: `Antlr4.Runtime.Standard.dll`,
  `CSharpFunctionalExtensions.dll`, `DynamicData.dll`, `Microsoft.Bcl.HashCode.dll`,
  `Microsoft.Reactive.Testing.dll`, `MoreLinq.dll`, `NodaTime.dll`,
  `Optional.dll`, `ReactiveUI.dll`, `Serilog.dll`, `Splat.dll`, `System.Reactive.dll`,
  `System.IO.Abstractions.dll`, `Zafiro.Core.dll`.
- Host configuration: `RetroSharp.Cli.runtimeconfig.json`, `RetroSharp.Cli.deps.json`,
  executable apphost `RetroSharp.Cli` (`RetroSharp.Cli.exe` on Windows).
- Debug symbols: one matching `.pdb` for each of the nine host/compiler assemblies
  above, in both configurations. Third-party dependency PDBs are not included.

`RequireCompilerOnlyArtifactInventory` compares the complete relative-path set and
rejects missing files, extra content, assemblies duplicated in subdirectories, and
even empty subdirectories. Fault-injection controls remove dependencies, apphost,
JSON configuration and PDBs, and add unwanted content. These are corruption tests
on copies of an already validated build; the actual build/publish output is
validated without deletion or filtering.

The normal bundled build and publish add exactly the current files below
`sdk/RetroSharp.Portable2D/` and
`sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll`. Their full relative-path
inventories are checked too. This gate does not define the inventory for custom
self-contained, trimmed, RID-specific or symbol-suppressed publishing.

The output strictly omits:
- No `sdk/` directory.
- No bundled source packages (`sdk/RetroSharp.Portable2D/**`).
- No concrete plugin assemblies (`RetroSharp.Sdk.Plugins.*.dll`).
- Compiled PE metadata of all included RetroSharp assemblies references only
  `RetroSharp.Sdk.Plugin.Abstractions` and core compiler assemblies, with zero
  references to any concrete plugin assembly.

### Example CLI Invocations

An unmodified compiler-only CLI can compile language-only programs without any SDK:

```bash
dotnet /path/to/compiler-only/RetroSharp.Cli.dll \
  --target gb \
  --no-default-libraries \
  --out bin/game.gb \
  src/main.rcs
```

When SDK features are required, the consumer supplies the external source library
and descriptor explicitly:

```bash
dotnet /path/to/compiler-only/RetroSharp.Cli.dll \
  --target nes \
  --out bin/game.nes \
  --no-default-libraries \
  --lib-path /path/to/external/RetroSharp.Portable2D \
  --sdk-plugin-path /path/to/external/RetroSharp.Sdk.Plugins.Portable2D.dll \
  src/main.rcs
```

In project builds (`retrosharp.json`), the project manifest declares the external
library path in its `libraryPaths` array, and the command line supplies
`--no-default-libraries --sdk-plugin-path <path-to-plugin.dll>`.

Normal bundled publishing remains available with:

```bash
dotnet publish src/RetroSharp.Cli/RetroSharp.Cli.csproj -c Release
dotnet src/RetroSharp.Cli/bin/Release/net10.0/publish/RetroSharp.Cli.dll \
  --target gb --out bin/game.gb src/main.rcs
```

The bundled publish is tested in child processes outside the checkout on both
targets: default SDK compilation succeeds, opting out rejects an SDK import, and
language-only compilation succeeds with `--no-default-libraries`.

## Frozen Compiler Consumer Gate

The repeatable frozen-consumer acceptance gate builds a minimal SDK authoring
fixture in a fresh temporary workspace. It copies only the same-ABI
`RetroSharp.Sdk.Plugin.Abstractions.dll` into the author workspace, builds the
fixture with a binary `<Reference>` (never a compiler project reference), and
guards the fixture's compiled `RetroSharp.*` references from PE metadata so
that Plugin.Abstractions is its sole RetroSharp dependency. A deliberately
forbidden `RetroSharp.Cli` reference is rejected before consumption.

`CompilerOnlyBuildFixture` first stages the current compiler sources in a fresh
temporary directory, excluding all `bin`/`obj` trees, concrete SDK projects and
SDK source/content. The standalone build and Release publish succeed there;
normal bundled build on the same restricted inputs is a negative control.
The target consumer tests always create a new staged Release publish, rather than
reusing a compiler DLL from an earlier run. Its unmodified, validated output is
copied once into a compiler-only sibling `frozen-compiler` directory: it has
neither an SDK bundle nor concrete plugin assembly, and its complete inventory
is content-checked before and after every step. Outside that
directory, the external author copies the current production Portable2D C#
sources (including descriptor and entry point), builds them under the product
identity `RetroSharp.Sdk.Plugins.Portable2D` against only the copied binary
Plugin.Abstractions contract, and separately copies the Portable2D source
library. Each consumer invocation is a new `dotnet RetroSharp.Cli.dll` process
outside the checkout and its ancestors with `--no-default-libraries`, explicit
`--lib-path`, and explicit `--sdk-plugin-path`; the project route also declares
the external library path in its manifest.

Each target first boots a language-only cartridge from that same frozen compiler:
an ordinary local `u8` marker changes from zero to its authored value in emulated
RAM, using the emitted symbol address and a bounded instruction budget. This
program has no SDK imports or hardware intrinsics. Explicit missing library and
plugin paths fail without a ROM. The fixture builds external variants of the Portable2D plugin against
the frozen compiler. For example, the animation variant changes validation
of the frame declaration and camera variants change a validator, capability
or result type. Each case checks the observed behavior of the external package.

The harness resolves the `dotnet` host first, then clears the child environment
and supplies its temporary home, temporary-directory, required .NET variables,
`PATH`, `JAVA_HOME` when present, the NuGet package cache path and the user's
Antlr download caches (`~/.jre`, `~/.m2`) when they exist, linked into the
temporary home. Its negative control preloads a hostile
`CustomAfterMicrosoftCommonTargets` import that reads the checkout and fails if
MSBuild receives it; the external fixture build succeeds only because that
ambient import is removed. This catches that import channel in the harness; it
is not an OS sandbox or a general proof that arbitrary child processes cannot
reach the checkout.

## Platformer2D Example

Portable2D owns the source facades and contracts for its camera AABB
queries and checks them in its collision plans. Each machine extension
emits the calls over hardware services.

A future `RetroSharp.Platformer2D` plugin could own the next generation of
those helpers:

- Source package: `RetroSharp.Platformer2D` exposes `Platformer.Collision.*`
  facades over plugin operation descriptors.
- Resource kind: optional `platformer_body` or `platformer_collision_profile`
  declarations for named hitbox shapes.
- Asset importer: optional importer for platformer collision metadata, if the
  metadata moves out of Tiled object properties or source constants.
- Capability: `PlatformerAabbCollision` with target limits such as byte-sized
  dimensions, screen-space projection support, and world-page support.
- Validator: rejects hitbox dimensions, flag masks, or projection modes that
  the active target cannot lower.
- Target lowering hook: Game Boy and NES lower the plugin operation to the same
  proven collision routines or to target-specific replacements.

That migration would let platformer-specific collision grow outside the
built-in compiler model without adding more `TargetIntrinsicOperation` cases.

## Relationship To Actor Work

#252 defined the boundary that the actor-pool extraction later adopted. The V1
actor, projectile and effect pools that it carried as descriptor
transformations are gone (ADR 0014, decision 9): the descriptor no longer has
`EffectPoolTransformation`, `ProjectilePoolTransformation` or
`ActorPoolTransformation`, which moved the nominal ABI to
`sdk-plugin-static-v2` (ADR 0003). Game-owned actors (`ActorSlots`) are SDK
source, and their Tiled spawns are a document Portable2D's game analyzer
generates (`Portable2DSpawns`). Actors do not become target intrinsics: the
document holds fixed arrays, direct branches and inline helpers with no heap,
virtual dispatch or actor-specific backend ABI. GB/NES/SMS retain physical
geometry, storage limits, banking, scheduling and OAM safety.

## Non-goals

- No directory scanning for plugin discovery, implicit startup loading, or environment-based discovery.
- No network package restore during plugin loading or version solving in the loader.
- No stable public cross-version binary compatibility promise.
- No implicit plugin-private dependency probing, unloading, or hot reload.
- No heap allocation, GC, delegates, closures, RTTI, boxing, virtual dispatch,
  or managed object identity in RetroSharp source or emitted target code.
- No migration of current `RetroSharp.Portable2D` APIs into plugins in #252.
- No changes to Game Boy or NES lowerers for this issue.
- No externalization of Tiled file I/O or target memory/scheduling policy.

## Compatibility Policy

Plugin.Abstractions is an experimental contract whose distribution model and ABI
compatibility policy are formally established in [ADR 0002](adr/0002-sdk-plugin-distribution-nuget.md)
and [ADR 0003](adr/0003-sdk-plugin-abi-compatibility-policy.md). It is packaged for
experimental authoring by the local staging flow in #950. Public publication
and its release gate remain separate work in #451.
The current production implementation supports explicit trusted local loading via
`--sdk-plugin-path`: all external plugins require declarative exact-contract preflight.
The host restores source libraries and SDK packages into a locked local inventory,
then activates only directly selected package plugins. Each activated plugin's
private managed closure is declared and isolated as described above. Authoring
commands and local staging are covered by #949 and #950, respectively.
Only CLI / host restore can use the network; the frontend, CompilerModel, language, and targets
remain strictly network-agnostic and feed-agnostic. SDK plugins are trusted code executing in-process;
declarative preflight inspection is an early compatibility and coherence check, not an OS sandbox.
Explicit trusted assembly-path loading applies the descriptor ABI check before registration;
the production host has no known-plugin construction path.

The plugin boundary must be opt-in: a project that loads only
`RetroSharp.Portable2D` needs no plugin. A target that does
not register or support a plugin capability should fail before lowering with a
deterministic diagnostic naming the plugin feature and target id.

`RetroSharp.Portable2D.AnimationFrame` is a bounded I16 value operation.
Portable2D's lowering for each target reads the clip and its tick from the call
and emits the frame over the target's clip storage and code builder; the plugin
receives neither syntax nor an evaluator.
