# Adding a target, an assembly, a sample or a game

Tests that cover every target or every compiler assembly take the list from
the source, not from a literal, so most of them follow a new entry on their
own. What they cannot derive, they ask for by name when they fail.

## Adding a target

1. Reference its target project from `src/RetroSharp.Cli/RetroSharp.Cli.csproj`,
   add it to `SupportedTargets` (`src/RetroSharp.Cli/SupportedTargets.cs`)
   with its ROM extension, display name and whether it writes runtime ABI and
   symbol sidecars or a capacity report, and dispatch it in
   `TargetBuildExecutor.Execute`. The language compiler stays target-neutral.
2. Update the explicit contract
   `TargetBuildExecutorTests.The_supported_target_list_is_an_explicit_contract`
   (the target list, the sidecar targets and the messages that list them).
3. Give each Portable2D operation it implements one lowering hook and
   record partial support in the architecture tests. SDK semantics stay out of the
   target (ADR 0016): `SdkSemanticsBrakeArchitectureTests` reads every
   target's assembly, so add the new one to its `Targets`. Each family of
   `SdkOperationFamilyLedger` is per machine or migrated. A per-machine
   family (audio, scene activation, frame boundary, camera commit and
   streaming, raw registers) emits for that machine over the plans the
   ledger names for it. Portable2D lowering lives in its own assembly for
   the machine. Add the target project and assembly to the checks in
   `CompilerModelArchitectureTests` and `SdkHostVocabularyTests` (ADR 0019).
   For a migrated family, a Z80-family target implements its D3.2 primitives
   port and its lowering only calls the family emitter, as the brake's rules
   R2 to R6 require; a 6502 target calls its 6502 emitter.
4. `CompileCostBudgetTests`, `ManifestSampleBuildTests` and
   `RomBuildDeterminismTests` take every supported target, and
   `tools/roms/build_all.py` and the tools built on it take them from
   `retrosharp targets`; exclude it from the determinism test's targets when
   it builds through another target's backend, as the Game Gear is.
5. Fill the per-target tables that a failing test names, such as
   `RuntimeArithmeticPricing`, and declare the target in the sample and game
   manifests that build for it.

## Adding a compiler assembly

Reference its project from `RetroSharp.Cli`,
directly or through another project. The compiler-only build, its cache key
and its artifact inventory follow that project graph (`CompilerProjectGraph`).
The CLI assembly itself may use only the projects `RetroSharp.Cli.csproj`
references directly, plus `RetroSharp.Sdk.Frontend` by name. A
`ProjectReference` under a condition other than the bundled-only one fails
until the graph learns to evaluate it, and a new NuGet dependency belongs in
the dependency list of `FrozenSdkConsumerFixture.CompilerArtifactFiles`.

## Adding a sample or a game

A new sample or game belongs in its manifest (`samples/manifest.json` or
`games/manifest.json`), so that `tools/roms/build_all.py` and
`tools/roms/diff_roms.py` cover it. The determinism test
(`RomBuildDeterminismTests`) builds the frozen copies and, for each build
input none of them has (a single source file instead of a project, a project
key, a library path or an SDK plugin of its manifest entry), the first sample
or validation fixture that has it. A game
enters no test; its frozen copy, if it has one, does
(`docs/workflow/Gameplay.md`).

A sample's manifest entry gives its `path`, `readme`,
`layer` and the targets it builds for. It lives under a directory named after
the feature, not the target, and uses assets from `samples/shared/`, never
`games/<game>/assets`. Its README
starts with a title that names the feature, not a machine, and contains the
line ``Sample Layer: `<layer>` `` (`SampleApiQuarantineTests` checks all of
this). `ManifestSampleBuildTests` builds it for each declared target but the
NES, whose samples `NesSampleVideoSafeBudgetTests` builds.
