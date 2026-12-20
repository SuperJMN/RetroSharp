# ADR 0002: NuGet Distribution Layout and Resolution for SDK Plugins and Source Libraries

- Status: Accepted
- Date: 2026-09-21

## Context

RetroSharp currently loads SDK plugins exclusively from explicit local assembly
paths via `--sdk-plugin-path <dll>`, and source libraries via directory or
manifest paths via `--lib-path <path>`. The host verifies the nominal ABI
identifier `sdk-plugin-static-v1` at runtime after constructing the plugin entry
point.

Issue #907 identified that plugin distribution and ABI compatibility were
conflated. In particular, distribution requires a unified package model for both
source-only libraries and SDKs with managed plugins. The current packaging
configuration for Portable2D in
`src/RetroSharp.Sdk.Plugins.Portable2D/RetroSharp.Sdk.Plugins.Portable2D.csproj`
only packages `README.md` and the compiled DLL into `lib/net10.0/`, omitting the
source tree (`sdk/RetroSharp.Portable2D/retrosharp-library.json` and
`sdk/RetroSharp.Portable2D/src/**`). Consequently, consumers cannot currently
consume an SDK product as a unified versioned package.

Furthermore, introducing package resolution must never couple network access,
remote package feeds, or package-manager mechanics into the compiler frontend,
language pipeline, or target code generators.

## Decision

### 1. Unified Package Model and Exact `.nupkg` Layout

Both source-only libraries and SDKs with plugins share a common NuGet package
structure (`.nupkg`). Source files and descriptors belonging to the same product
travel as a single versioned artifact. Source facades and descriptors must not
be duplicated on disk.

#### A. SDK Package with Plugin (e.g., `RetroSharp.Portable2D.nupkg`)

```
/
├── retrosharp-package.json          # Root package manifest (schema version, kind, entry point, contract)
├── README.md                        # Package documentation
├── [PackageId].nuspec               # Standard NuGet manifest
├── retrosharp/                      # Source library payload
│   ├── retrosharp-library.json      # Existing source library manifest (import, rootNamespace, sourceRoot, namespaceMode, targets, sources)
│   └── src/                         # RetroSharp source files (.rcs) and declared assets
│       ├── runtime.rcs
│       ├── camera.rcs
│       └── ...
└── plugin/net10.0/                  # Isolated managed plugin assembly (NOT in lib/net10.0/)
    ├── <PluginAssembly>.dll         # Managed plugin entry point assembly
    └── <PluginAssembly>.pdb         # Debug symbols (optional)
```

Placing plugin assemblies under `plugin/net10.0/` rather than `lib/net10.0/`
ensures standard .NET C# projects do not mistakenly consume the compiler plugin
as a runtime or compile-time assembly reference.

#### B. Source-Only Library Package (e.g., `RetroSharp.AcmeTiming.nupkg`)

```
/
├── retrosharp-package.json          # kind="source-library", references retrosharp/retrosharp-library.json
├── README.md
├── [PackageId].nuspec
└── retrosharp/
    ├── retrosharp-library.json
    └── src/
        └── ...
```

Source-only packages contain no `plugin/` directory, no managed DLLs, no entry points, and require no plugin ABI checks.

#### C. Package Descriptor Schema (`retrosharp-package.json`)

The root manifest provides declarative preflight metadata without executing managed code:

```json
{
  "schemaVersion": 1,
  "packageId": "RetroSharp.Portable2D",
  "version": "0.1.0",
  "kind": "sdk-plugin",
  "libraryManifest": "retrosharp/retrosharp-library.json",
  "plugin": {
    "assembly": "plugin/net10.0/RetroSharp.Sdk.Plugins.Portable2D.dll",
    "requiredContractVersion": "0.5.0-preview.1",
    "requiredCompilerAbi": "sdk-plugin-static-v2",
    "targetFramework": "net10.0",
    "entryPoint": "RetroSharp.Sdk.Plugins.Portable2D.Portable2DPluginEntryPoint",
    "dependencies": ["plugin/net10.0/Acme.Helper.dll"]
  }
}
```

For source-only packages, `"kind": "source-library"` and the `"plugin"` object is omitted.

The #946 local preflight implementation requires `targetFramework`, the full
`entryPoint` type name and an explicit private `dependencies` list (empty when
there are no private assemblies). Each entry is a package-relative path to an
IL-only managed DLL in the complete runtime closure, including transitives. Optional
compiler bounds also live in `plugin`.
`requiredContractVersion` must use the actual host contract version (currently
`0.5.0-preview.1`, with PE assembly version `0.5.0.0`). Every external plugin
requires metadata; bare DLL loading has no compatibility fallback. See the
[local preflight contract](../SdkPluginBoundary.md#local-packaged-plugin-preflight).

#### D. Library Manifest Schema (`retrosharp-library.json`) and Namespaces/Imports/Targets

The internal `retrosharp-library.json` defines the source compilation contract consumed by `SdkLibraryRegistry`:

```json
{
  "import": "Acme.Timing",
  "rootNamespace": "Acme.Timing",
  "sourceRoot": "src",
  "namespaceMode": "physical",
  "targets": [ "gb", "nes" ],
  "sources": [
    "src/frame/rules.rcs",
    "src/api.rcs"
  ]
}
```

The manifest contract and default behaviors verified against `SdkLibraryRegistry` are:
- `import` (or `importPath`): Module import identifier used in consumer source (e.g., `import RetroSharp.Portable2D;`, `import Acme.Timing;`). Required.
- `sources`: Array of source file paths relative to `retrosharp-library.json` (e.g., `["src/frame/rules.rcs", "src/api.rcs"]`). Required (must list at least one source file).
- `targets`: Optional array of supported target identifiers (e.g.,
  `["gb", "nes"]`). If omitted or empty, all targets are supported; if
  specified, compilation halts before lowering when targeting an unlisted
  platform.
- `namespaceMode`: For physical namespace composition, must be explicitly
  declared as `"physical"`. When omitted or whitespace, sources are treated as
  flat concatenation without physical namespace restructuring.
- `sourceRoot`: Source root directory relative to `retrosharp-library.json` for
  physical namespaces (e.g., `"src"`). When `namespaceMode` is `"physical"`,
  defaults to `"src"` in `SdkLibraryRegistry` if omitted.
- `rootNamespace`: Root namespace prefix used for physical namespace composition (e.g., `"Acme.Timing"`). When `namespaceMode` is `"physical"`, defaults to `import` in `SdkLibraryRegistry` if omitted.

### 2. Exclusive Restore and Resolution Ownership by CLI/Host

- The CLI / Host (`RetroSharp.Cli`) is the **sole owner** of package configuration, feeds, credentials, restore, lockfiles, resolution, and local package extraction.
- The host uses maintained
  [`NuGet.Client`](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files)
  libraries (`NuGet.Commands`, `NuGet.Protocol`, `NuGet.Packaging`) for standard
  version rules, dependency graph traversal, downloading, and cache extraction.
  RetroSharp will not implement a custom version solver or invoke
  `dotnet restore` to consume packages.
- The compiler layers (`RetroSharp.Language.Frontend`,
  `RetroSharp.Sdk.Frontend`, `RetroSharp.Sdk.CompilerModel`,
  `RetroSharp.GameBoy`, `RetroSharp.NES`) remain completely **feed-agnostic and
  network-agnostic**.
- After local resolution and verification, the host constructs and passes standard, existing in-memory registries to the compiler:
  - `SdkLibraryRegistry` for source libraries.
  - `SdkPluginRegistry` for loaded `SdkPluginDescriptor` instances.
- Targets (`GameBoyRomCompiler`, `NesRomCompiler`, lowerers, linkers) never interact with packages, network, or file paths.

### 3. Deterministic Flow: Isolated Feeds, Empty Cache, and Locked Mode

To guarantee reproducibility and build integrity:

1. **Deterministic Resolution**: Direct dependencies are declared in
   `retrosharp.json`. Transitive dependencies are resolved deterministically and
   recorded in a project-level lockfile (`retrosharp.lock.json`).
2. **Lockfile Contract**: The lockfile records package identities, exact
   resolved versions, and NuGet content hashes. For a signed package, that
   content hash can differ from the SHA-512 of the distributed archive in
   `.nupkg.sha512`. The CLI recomputes NuGet's content hash from the archive and
   compares it with the lock, then checks the full archive bytes against
   `.nupkg.sha512`. The lock contains no user paths, cache paths, or
   credentials.
3. **Locked Mode**: In CI and production builds, `--locked-mode` verifies that
   the resolved graph exactly matches `retrosharp.lock.json` ([Microsoft Locked
   Mode](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies)).
   If dependencies drift or the lockfile is absent, the build fails.
4. **Offline Compilation**: With `--no-restore` or `--offline`, the CLI uses already extracted packages from the local cache without network or feed access.
5. **No Code Execution During Restore**: Package restore only downloads,
   unpacks, and validates file hashes. No plugin assemblies are loaded into the
   runtime, no constructors are run, and no entry points are invoked during
   restore.
6. **Explicit Plugin Activation**: A package providing a plugin is activated
   only if explicitly declared in the consumer's project file or CLI arguments.
   A transitive dependency containing an undeclared plugin cannot execute code.

### 4. Preservation of `--sdk-plugin-path` and Resolution Precedence

`--sdk-plugin-path <dll>` and `--lib-path <path>` remain fully supported first-class inputs for local development, debugging, and compiler-only testing.

When resolving dependencies for a product, the host applies strict precedence:
1. **Explicit local path override**: `--sdk-plugin-path` and `--lib-path`.
2. **Explicit package dependency**: declared in `retrosharp.json` and resolved via lockfile.
3. **CLI bundled default**: bundled Portable2D (`sdk/RetroSharp.Portable2D` and `sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll`) when `--no-default-libraries` is absent.

**Whole-Product Replacement Rule**: A product must be replaced as an atomic
unit. If a consumer provides an explicit local path for Portable2D source via
`--lib-path`, it must also provide the matching plugin via `--sdk-plugin-path`
(or run with `--no-default-libraries`). Mixing source from a package with a
plugin DLL from a local path (or vice versa) for the same product identity is
strictly prohibited and fails with an actionable diagnostic.

### 5. Security Boundaries

- **Network Boundary**: Only the CLI / host restore process can access the
  network or parse remote feed configurations. The compiler core
  (`RetroSharp.Language.Frontend`, `RetroSharp.Sdk.Frontend`,
  `RetroSharp.Sdk.CompilerModel`, `RetroSharp.GameBoy`, `RetroSharp.NES`)
  remains strictly network-agnostic, offline, and feed-agnostic.
- **Trusted In-Process Code**: Plugins execute in-process. They are trusted
  development-time code; preflight inspection provides early compatibility and
  coherence diagnostics, not an OS sandbox. The CLI retains its warning whenever
  the command line passes `--sdk-plugin-path`; plugins of declared SDK
  dependencies and local overrides load without it:
  `warning: --sdk-plugin-path loads trusted code into the compiler process; plugins can execute arbitrary code.`
- **No Package Build Scripts**: MSBuild `.targets` or `.props` files shipped inside NuGet packages are deliberately ignored and never evaluated.
- **Package Source Mapping and No Silent Fallback**: Feeds must be configured
  with [Package Source
  Mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping)
  to deterministically map package prefixes (e.g., `RetroSharp.*`) to designated
  feeds. If a feed is unreachable, offline, or returns an error, restore halts
  with an actionable error. There is no silent fallback to secondary or public
  feeds.
- **Safe Extraction and Path Traversal Guards**: Package decompression validates
  every archive entry. Any entry containing directory traversal sequences
  (`..`), leading slashes, or rooted paths is rejected prior to extraction,
  guaranteeing files cannot escape the designated package cache directory.
- **Secrets Management**: Authentication tokens and feed credentials must never
  be written into package files, package manifests (`retrosharp-package.json`),
  project manifests (`retrosharp.json`), or lockfiles (`retrosharp.lock.json`).
  Credentials reside solely in host-level secure configuration (e.g. NuGet
  secure credential providers, system keychain, or host environment variables)
  accessed exclusively during host restore.

## Evidence and Validation

An isolated research suite was executed outside the repository in a temporary environment to validate the distribution model:

### 1. Reproducible Procedure
1. Built a sample managed plugin assembly `RetroSharp.Sdk.Plugins.Portable2D.dll` containing static and instance constructors that write to a sentinel file `sentinel_restore.txt` upon execution.
2. Packed two packages using the decided layout:
   - `RetroSharp.AcmeTiming.1.0.0.nupkg` (source-only, `kind: source-library`).
   - `RetroSharp.Portable2D.1.0.0.nupkg` (source+plugin, `kind: sdk-plugin`, DLL in `plugin/net10.0/`).
   Also packed `RetroSharp.AcmeTiming.2.0.0.nupkg` to validate locked-mode drift detection.
3. Staged an isolated local feed directory (`local_feed`) and an empty package cache directory (`empty_cache`).
4. **Test 1 (Inaccessible Feed with Empty Cache)**: Configured `DeadApp.csproj`
   pointing to an inaccessible nonexistent feed path with an isolated empty
   cache directory (`truly_empty_cache`). Executed restore without public
   fallback.
5. **Test 2 (Initial Restore & Lock Generation with Exact Versions)**:
   Configured consumer project with `NuGet.Config` enforcing
   `packageSourceMapping` for `RetroSharp.*` to `local_feed` (with `<clear />`
   to disable default public feeds), exact version ranges `Version="[1.0.0]"`,
   and `<RestoreLockedMode>true</RestoreLockedMode>`. Executed restore with
   `--use-lock-file`.
6. **Test 3 (Offline / Locked Repetition with Inaccessible Feed)**: Moved `local_feed` away to simulate an unreachable feed, then executed `dotnet restore --locked-mode` against `empty_cache`.
7. **Test 4 (Outdated Lockfile Detection on Version Drift)**: Drifted `RetroSharp.AcmeTiming` reference from `[1.0.0]` to `[2.0.0]` without updating lockfile, and executed restore in locked mode.
8. **Test 5 (Extraction Guard, Normalization Containment & Traversal
   Rejection)**: Built a resolver validating normalized path containment
   (`IsPathSafe`) across archive extraction and manifest resolution:
   - Subtest 5A: Tested malicious package archive with `../../outside_escape.txt` traversal entry.
   - Subtest 5B: Tested malicious package manifest declaring traversal path `../../escaped_manifest.json`.
   - Subtest 5C: Verified positive resolution of valid package manifests and local inventories.

### 2. Observed Results
- **Feed Inaccessible with Genuinely Empty Cache (No Fallback)**: In Test 1,
  restore failed with exit code 1
  (`error NU1301: The local source ... doesn't exist`). The cache directory
  remained completely empty (0 files), verifying no silent fallback to secondary
  or public feeds.
- **Zero Execution During Restore (Sentinel Absent)**: Restoring both packages
  into `empty_cache` completed successfully (Test 2). The sentinel file
  `sentinel_restore.txt` did NOT exist, demonstrating that neither static
  constructors, instance constructors, nor entry points were executed during
  package restore.
- **Offline / Locked Repetition with Cache**: With the feed physically hidden/offline, locked-mode restore succeeded without errors using exclusively cached exact-range packages `[1.0.0]` (Test 3).
- **Outdated Lockfile Detection on Dependency Drift**: When project references
  drifted from `[1.0.0]` to `[2.0.0]`, locked-mode restore halted with exit code
  1 and error `NU1004`
  (`The package reference RetroSharp.AcmeTiming version has changed from
  [1.0.0, 1.0.0] to [2.0.0, 2.0.0]. The packages lock file is inconsistent with
  the project dependencies so restore can't be run in locked mode.`)
  (Test 4).
- **Negative Traversal Rejection via Normalized Containment**:
  - Archive entry traversal (`../../outside_escape.txt`) was detected and
    rejected with exit code 20 before writing any files outside the extraction
    root; the canary file outside was not created (Subtest 5A).
  - Manifest path traversal (`../../escaped_manifest.json`) was detected and rejected with exit code 21 before access (Subtest 5B).
- **Bounded Local Inventory Resolution**: Valid packages resolved successfully
  to local file paths (`retrosharp-library.json`,
  `RetroSharp.Sdk.Plugins.Portable2D.dll`) in local inventory without invoking
  compiler internals or targets (Subtest 5C).

### 3. Boundaries and Limitations
- The research suite validated the layout, NuGet.Client extraction, locked mode behavior, and non-execution invariant in an isolated environment.
- The CLI now restores source-only libraries and SDK packages through the same
  locked inventory. `packageDependencies` declares source-only products, while
  `sdkDependencies` declares a complete source+plugin product and explicitly
  activates its descriptor. A transitive SDK stays passive until directly
  declared. The compiler-only host can restore and consume external SDKs; it
  contains no bundled Portable2D implementation.
- `RetroSharp.Sdk.Plugin.Abstractions` is now packaged for experimental plugin
  authoring in the local #950 staging flow. Public release remains in #451.

## Consequences

- This unified layout and restore contract enables distributing SDK packages via
  standard NuGet feeds and restoring them deterministically. The host accepts
  package dependencies as well as the local `--lib-path` and `--sdk-plugin-path`
  workflows.
- `RetroSharp.Sdk.Plugins.Portable2D.csproj` packages the source manifest,
  sources, descriptor and isolated plugin assembly in the same product.
- The compiler remains completely decoupled from NuGet and network dependencies; only host restore accesses the network.
- Existing local path workflows and compiler-only test fixtures remain 100% functional.

## Implementation Sequence

The implementation is tracked in the following dependent sequence:
- **#944** (this research): Common distribution for source libraries and SDK plugins outside the compiler.
- **#945**: CLI: restore a NuGet source library and compile offline with lock (blocked by #944; blocking #947).
- **#946**: Plugins: check declarative compatibility before running an entry point (blocked by #943, #944; blocking #947).
- **#947**: CLI: consume source and plugin of an SDK as a single dependency (blocked by #945, #946; blocking #948).
- **#948**: Plugins: resolve private managed dependencies without host pollution (blocked by #947; blocking #949).
- **#949**: SDK authoring: complete local editing, diagnostics and reproducible external integration (blocked by #948; blocking #950).
- **#950**: Stage the independent contract and SDK packages locally with a validated inventory and clean consumer (after #949).
- **#451**: Authorize and verify public publication with the release gate; independent of local #950 closeout.

## Considered Alternatives

- **Custom in-compiler package manager**: Rejected. Implementing a custom
  solver, HTTP client, and cache in the compiler introduces significant
  maintenance overhead and duplicates proven NuGet capabilities.
- **Executing package MSBuild targets**: Rejected. Running arbitrary MSBuild targets from downloaded packages represents a massive security risk and breaks deterministic compilation.
- **Separate packages for source and plugin**: Rejected. Splitting
  `Portable2D.Source` and `Portable2D.Plugin` would lead to version
  desynchronization, double-declaration friction for users, and potential
  runtime mismatch.
- **Direct extraction into compiler directories**: Rejected. Packages must extract to isolated user or local caches, never mutating compiler installation directories.
