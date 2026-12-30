# Contributing to RetroSharp

## Development Setup

1. **Prerequisites**
   - .NET 10 SDK matching [global.json](global.json)
   - Linux with Git and Python 3.12 for the test runner
   - PyYAML for local staging and its tests (`sudo apt install python3-yaml` on Ubuntu)
   - Network access for NuGet restore and the ANTLR build tools, which
     download their Java runtime on a fresh machine

2. **Clone and Build**
   ```bash
   git clone https://github.com/SuperJMN/RetroSharp.git
   cd RetroSharp
   dotnet restore
   dotnet build RetroSharp.sln
   ```

3. **Build a program from the checkout**

   Run the CLI project without installing the tool, from the repository root.
   The checkout supplies its bundled Portable2D source and descriptor.
   ```bash
   dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
     --target gb \
     --out /tmp/camera.gb \
     samples/cross-target-camera/camera.rcs
   ```

4. **Run Tests**
   ```bash
   python3 tools/test/suite.py focus --gate   # what your change affects: the merge gate
   python3 tools/test/suite.py full --gate    # every project
   ```

   Both commands need a Git checkout with `origin/master` and its merge base
   with your branch. If you cloned your fork, sync its `master` with the
   upstream repository and run `git fetch origin` first. Use a full clone.
   [Validation](docs/workflow/Validation.md) describes how the runner selects
   projects and reports failures.

## Validation and Releases

DotnetDeployer.Fleet is the project's CI and release service. It runs the
.NET solution tests before deployment. For the full local check, including
Python tests and asset checks, leave `RETROSHARP_PRIVATE_DIR` unset and run
`python3 tools/test/suite.py full --gate`. No release credentials are needed.

Fleet and local staging both check the four NuGet project paths in
[deployer.yaml](deployer.yaml). DotnetDeployer packs the solution and builds the
[standalone release assets](docs/StandaloneCli.md#local-packages-with-dotnetdeployer).
Fleet supplies `NUGET_API_KEY` and `GITHUB_TOKEN` as project or global secrets.
All four NuGet packages share one GitVersion product version. The SDK plugin
ABI is a separate contract.

The Fleet project must enable `RunTestsBeforeDeploy` and set
`ExpectedPackageIds` to exactly `RetroSharp.Tool`, `RetroSharp.Portable2D`,
`RetroSharp.Sdk.Plugin.Abstractions`, and `RetroSharp.Templates`. Fleet builds
and tests the selected revision, checks the package IDs it actually produced
against those pins, and publishes from that revision. Maintainers can run
`fleet projects check RetroSharp` to check the configuration on the tracked
branch without queuing a release.

Fleet does not build the VS Code extension. After a release, a maintainer
publishes the extension with that release's version through
`tools/vscode/retrosharp/publish.sh`, as described in
[Publishing the extension](docs/LanguageServer.md#publishing-the-extension).

### Versioning

The project uses [GitVersion](https://gitversion.net/) with the GitHubFlow workflow:

- **master**: Production releases (no pre-release suffix)
- **feature branches** (any non-`master` branch, e.g. `feature/*`, `agent/*`): pre-release builds (`-<branch>.X`)

Before the first release from a clean Git history, the release owner must
check that GitVersion produces one unused version newer than all four
published packages. The existing releases include `1.0.0` for
`RetroSharp.Portable2D` and `0.0.1993` for the other three packages.

### Local Validation

```bash
# Build in Release and run the test projects the change affects: the merge
# gate. `suite.py full --gate` runs every project.
python3 tools/test/suite.py focus --gate

# On a clean committed candidate, stage all four packages with the intended
# product version. The output feed path must not exist yet.
python3 tools/sdk_stage/stage_sdk.py --version 0.9.123 --feed /tmp/retrosharp-candidate-feed
```

The staging version above is an example, not the public release version.
Staging builds, runs every .NET test project through `suite.py full --gate`,
verifies the four package identities and versions, and proves a
clean-installed CLI and templates compile GB/NES ROMs
from an isolated local feed. It does not publish to NuGet.

### Branch Strategy

GitHubFlow: `master` is the single long-lived branch and always holds stable, releasable code. All work happens on short-lived branches taken from `master` and merged back into it.

- `master`: stable, releasable at all times
- short-lived branches (e.g. `feature/*`, `agent/*`): all development, merged back into `master`

### Publishing Process

1. **Development**: Create a short-lived branch from `master`, then open a pull request back into `master`.
2. **Review and validate**: Run `python3 tools/test/suite.py focus --gate` on the final code and `python3 tools/test/suite.py full --gate` locally before release.
3. **Release**: Merge the branch into `master`; verify the Fleet Deploy project targets that revision, runs solution tests, and invokes DotnetDeployer for the four NuGet packages and standalone GitHub Release assets.
4. **Verify**: Confirm the four public NuGet packages have the same version, the GitHub Release contains the standalone assets, and a clean external project restores the SDK and compiles GB/NES ROMs. Do not infer publication from a successful local staging run.

## Tool Architecture

RetroSharp shares a target-neutral frontend and then lowers directly through a
cartridge target:

```
Source Code (.rcs) 
    ↓
Parser (ANTLR4) → AST
    ↓
TargetFrontendPreparation
    ↓
Game Boy, NES, Master System / Game Gear or Mega Drive lowerer
    ↓
Cartridge ROM (.gb / .nes / .sms / .gg / .gen)
```

For detailed architecture information, see `docs/SdkArchitecture.md` and `docs/ArchitectureOverview.md`.
