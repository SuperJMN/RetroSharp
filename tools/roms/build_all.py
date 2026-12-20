#!/usr/bin/env python3
"""Build every RetroSharp game and sample ROM into an ignored directory.

Build games/manifest.json and samples/manifest.json for their declared targets,
with sidecars supported by this checkout's CLI. RETROSHARP_PRIVATE_DIR adds
games/manifest.json from a separate checkout, replacing games of the same id.
For git bisect run: 0 built, 1 compile failure, 125 no usable CLI or selection.
"""

from __future__ import annotations

import argparse
import contextlib
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
from collections.abc import Iterator
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path

KINDS = ("games", "samples")
BISECT_SKIP = 125
# A one-project build takes seconds, or a few minutes on a loaded machine; one that runs past this has hung.
BUILD_TIMEOUT_SECONDS = 600
# The version of the record of a ROM's inputs whose meaning the tools read (src/RetroSharp.Cli/BuildInputsRecord.cs).
INPUTS_VERSION = 1


class UnknownIds(ValueError):
    """The selection names an id that no manifest of the checkout declares, or a target its CLI does not build for."""


class InvalidPrivateGames(ValueError):
    """The configured private checkout cannot supply its games."""


def private_games(repo: Path, required: bool = False) -> dict[str, dict]:
    directory = os.getenv("RETROSHARP_PRIVATE_DIR")
    if directory is None and not required:
        return {}
    if not directory:
        raise InvalidPrivateGames("Set RETROSHARP_PRIVATE_DIR to the private checkout.")
    root = Path(directory).resolve()
    if root == repo:
        raise InvalidPrivateGames("RETROSHARP_PRIVATE_DIR must point to a separate checkout.")
    path = root / manifest("games")
    games = {}
    try:
        entries = json.loads(path.read_text(encoding="utf-8"))["games"]
        if not isinstance(entries, list) or not entries:
            raise ValueError("expected a nonempty games list")
        for entry in entries:
            name, source, targets = entry["id"], entry["path"], entry["targets"]
            if not isinstance(name, str) or not name or Path(name).name != name or name in games:
                raise ValueError(f"invalid or duplicate game id {name!r}")
            if (not isinstance(targets, list) or not targets or not all(isinstance(t, str) and t for t in targets)
                    or len(set(targets)) != len(targets)):
                raise ValueError(f"invalid targets for {name}")
            for key in ("libraryPaths", "pluginProjects"):
                paths = entry.get(key, [])
                if not isinstance(paths, list) or any(not p or Path(p).is_absolute() or ".." in Path(p).parts for p in paths):
                    raise ValueError(f"expected compiler-relative {key} for {name}")
            if Path(source).is_absolute() or ".." in Path(source).parts or not (root / source).is_file():
                raise ValueError(f"invalid or missing source {source!r} for {name}")
            games[name] = {**entry, "path": root / source}
    except (OSError, KeyError, ValueError, TypeError) as error:
        raise InvalidPrivateGames(f"RETROSHARP_PRIVATE_DIR: cannot load {path}: {error}") from error
    return games


@dataclass(frozen=True)
class Target:
    """A machine the CLI builds for, as `retrosharp targets` lists it (src/RetroSharp.Cli/SupportedTargets.cs)."""
    id: str
    rom_extension: str
    writes_runtime_abi: bool
    writes_symbols: bool


@dataclass(frozen=True)
class RomBuild:
    kind: str
    id: str
    target: Target
    source: Path
    library_paths: tuple[Path, ...] = ()
    plugin_projects: tuple[Path, ...] = ()

    @property
    def name(self) -> str:
        return f"{self.id}{self.target.rom_extension}"

    def rom(self, out: Path) -> Path:
        return out / self.kind / self.name

    def runtime_abi(self, out: Path) -> Path:
        return out / self.kind / f"{self.name}.runtime-abi.json"

    def symbols(self, out: Path) -> Path:
        return out / self.kind / f"{self.name}.sym"

    def build_report(self, out: Path) -> Path:
        return out / self.kind / f"{self.name}.build-report.json"

    def inputs(self, out: Path) -> Path:
        """The record of the files the ROM was built from (the CLI's --inputs-out), by repository path."""
        return out / self.kind / f"{self.name}.inputs.json"


def inputs_read(path: Path) -> list[str] | None:
    """The files a ROM was built from, by its record of inputs at `path`; None when it has none of INPUTS_VERSION."""
    if not path.exists():
        return None
    document = json.loads(path.read_text(encoding="utf-8"))
    return document["inputs"] if document.get("version") == INPUTS_VERSION else None


def main(argv: list[str], *, private_only: bool = False) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repo", type=Path, help="checkout to build (default: the git checkout of the current directory)")
    parser.add_argument("--out", type=Path, help="output directory (default: <repo>/out/roms)")
    parser.add_argument("--target", help="build only this target, one the CLI lists (`retrosharp targets`)")
    parser.add_argument("--jobs", type=int, default=default_jobs(), help="ROMs compiled in parallel (default: %(default)s)")
    parser.add_argument("--dry-run", action="store_true", help="print the selected ROMs without building them (the CLI still builds)")
    parser.add_argument("ids", nargs="*", help="game or sample ids to build (default: all)")
    args = parser.parse_args(argv)

    repo = (args.repo or checkout_root()).resolve()
    out = (args.out or repo / "out" / "roms").resolve()
    try:
        private = private_games(repo, private_only)
    except InvalidPrivateGames as error:
        print(error, file=sys.stderr)
        return 2
    cli = build_cli(repo)
    targets = None if cli is None else list_targets(repo, cli)
    if targets is None:
        return BISECT_SKIP
    # A selection this checkout cannot build says nothing about the commit: git bisect skips it.
    try:
        builds = select_builds(repo, args.ids, args.target, targets, private, private_only)
    except UnknownIds as error:
        print(error, file=sys.stderr)
        return BISECT_SKIP
    if not builds:
        print("No ROMs selected.", file=sys.stderr)
        return BISECT_SKIP

    if args.dry_run:
        for build in builds:
            source = build.source.relative_to(repo) if build.source.is_relative_to(repo) else build.source
            print(f"{build.kind}/{build.name} <- {source.as_posix()}")
        return 0

    plugin_manifests = build_plugins(repo, builds)
    if plugin_manifests is None:
        return BISECT_SKIP

    if not args.ids and args.target is None:
        for kind in KINDS:
            shutil.rmtree(out / kind, ignore_errors=True)
    for kind in KINDS:
        (out / kind).mkdir(parents=True, exist_ok=True)

    options = supported_options(repo)
    with ThreadPoolExecutor(max_workers=max(1, args.jobs)) as pool:
        failures = [
            failure
            for failure in pool.map(
                lambda build: compile_rom(repo, cli, out, build, options, plugin_manifests=plugin_manifests),
                builds,
            )
            if failure is not None
        ]

    print(f"Built {len(builds) - len(failures)} of {len(builds)} ROM(s) into {out}.")
    for failure in failures:
        print(failure, file=sys.stderr)
    return 1 if failures else 0


def default_jobs() -> int:
    """One ROM at a time per two of the cores this process may run on: a ROM's compile keeps about one core busy, and
    every ROM of the manifests builds hardly faster with more (on 32 cores: 48 s at 16 at once, 44 s at 24)."""
    return max(1, len(os.sched_getaffinity(0)) // 2)


def checkout_root() -> Path:
    try:
        result = subprocess.run(
            ["git", "rev-parse", "--show-toplevel"],
            check=True,
            capture_output=True,
            text=True,
        )
        return Path(result.stdout.strip())
    except (FileNotFoundError, subprocess.CalledProcessError):
        return Path(__file__).resolve().parents[2]


def merge_base(repo: Path, ref: str) -> str | None:
    """The merge base of HEAD with `ref`, or None, with the reason on stderr, when there is none."""
    result = subprocess.run(["git", "merge-base", "HEAD", ref], cwd=repo, capture_output=True, text=True)
    if result.returncode != 0 or not result.stdout.strip():
        reason = result.stderr.strip() or "no common ancestor"
        print(f"Cannot compare with '{ref}': it has no merge base with HEAD ({reason}).", file=sys.stderr)
        return None
    return result.stdout.strip()


@contextlib.contextmanager
def detached_checkout(repo: Path, commit: str) -> Iterator[Path]:
    """A temporary detached git worktree of `commit`, removed on exit, so a tool can build another commit's compiler."""
    with tempfile.TemporaryDirectory(prefix="retrosharp-checkout-") as temporary:
        checkout = Path(temporary) / "checkout"
        subprocess.run(["git", "worktree", "add", "--detach", str(checkout), commit], cwd=repo, check=True, capture_output=True)
        try:
            yield checkout
        finally:
            subprocess.run(["git", "worktree", "remove", "--force", str(checkout)], cwd=repo, check=True, capture_output=True)


def entries(repo: Path, private: dict[str, dict], private_only: bool = False) -> Iterator[tuple[str, dict]]:
    if not private_only:
        for kind in KINDS:
            for entry in load_manifest(repo, kind):
                if kind != "games" or entry["id"] not in private:
                    yield kind, entry
    for entry in private.values():
        yield "games", entry


def select_builds(repo: Path, ids: list[str], target: str | None, targets: dict[str, Target],
                  private: dict[str, dict] | None = None, private_only: bool = False) -> list[RomBuild]:
    """The ROMs of the checkout's manifests for the `targets` its CLI builds for: those of `ids` (every one when none)
    for `target` (every target when None)."""
    if target is not None and target not in targets:
        raise UnknownIds(f"Unknown target: {target}\nKnown targets: {', '.join(targets)}")
    for name, game in (private or {}).items():
        unknown = set(game["targets"]) - targets.keys()
        if unknown:
            raise UnknownIds(f"RETROSHARP_PRIVATE_DIR: unknown target(s) for {name}: {', '.join(sorted(unknown))}")
    builds = [
        RomBuild(
            kind=kind,
            id=entry["id"],
            target=targets[entry_target],
            source=repo / entry["path"],
            library_paths=tuple(repo / path for path in entry.get("libraryPaths", [])),
            plugin_projects=tuple(repo / path for path in entry.get("pluginProjects", [])),
        )
        for kind, entry in entries(repo, private or {}, private_only)
        for entry_target in entry.get("targets", [])
        if entry_target in targets and (target is None or entry_target == target)
    ]
    if not ids:
        return builds

    known = {build.id for build in builds}
    unknown = sorted(set(ids) - known)
    if unknown:
        raise UnknownIds(f"Unknown id(s): {', '.join(unknown)}\nKnown ids: {', '.join(sorted(known))}")
    return [build for build in builds if build.id in ids]


def manifest(kind: str) -> str:
    """The repository path of the manifest of a kind of ROM."""
    return f"{kind}/manifest.json"


def load_manifest(repo: Path, kind: str) -> list[dict]:
    path = repo / manifest(kind)
    if not path.exists():
        return []
    with path.open(encoding="utf-8") as stream:
        return json.load(stream).get(kind, [])


def build_cli(repo: Path) -> list[str] | None:
    return build_assembly(repo, "src/RetroSharp.Cli/RetroSharp.Cli.csproj", "RetroSharp.Cli", "The RetroSharp CLI")


def checkout_targets(repo: Path) -> dict[str, Target] | None:
    """The targets of the checkout's CLI, which this builds; None, with the reason on stderr, when it does not build or
    lists none."""
    cli = build_cli(repo)
    return None if cli is None else list_targets(repo, cli)


def list_targets(repo: Path, cli: list[str]) -> dict[str, Target] | None:
    """The targets, by id, that `cli`, the CLI of the checkout at `repo`, lists with `retrosharp targets`; for a CLI
    that predates that command, those of the checkout's tools/roms/build_all.py (checkout_tables). None, with the reason
    on stderr, when neither lists them."""
    result = subprocess.run([*cli, "targets"], cwd=repo, capture_output=True, text=True)
    if result.returncode == 0:
        return {
            entry["id"]: Target(entry["id"], entry["romExtension"], entry["writesRuntimeAbi"], entry["writesSymbols"])
            for entry in json.loads(result.stdout)
        }
    targets = checkout_tables(repo)
    if targets is None:
        print(f"The CLI of {repo} lists no targets (`retrosharp targets` exited {result.returncode}), nor does its "
              "tools/roms/build_all.py.", file=sys.stderr)
    return targets


def checkout_tables(repo: Path) -> dict[str, Target] | None:
    """The targets of a checkout from before `retrosharp targets`, from the tables its own tools/roms/build_all.py kept
    then: TARGET_EXTENSIONS, with the runtime ABI targets of RUNTIME_ABI_TARGETS (SIDECAR_TARGETS before #4212, none
    without either) and the symbol targets of SYMBOL_TARGETS (the runtime ABI targets without it). None when it keeps
    no TARGET_EXTENSIONS."""
    path = repo / "tools" / "roms" / "build_all.py"
    if not path.is_file():
        return None
    name = "retrosharp_checkout_build_all"
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    # Its dataclasses look their module up while it runs.
    sys.modules[name] = module
    try:
        spec.loader.exec_module(module)
    finally:
        del sys.modules[name]
    extensions = getattr(module, "TARGET_EXTENSIONS", None)
    if extensions is None:
        return None
    runtime_abi = getattr(module, "RUNTIME_ABI_TARGETS", getattr(module, "SIDECAR_TARGETS", set()))
    symbols = getattr(module, "SYMBOL_TARGETS", runtime_abi)
    return {target: Target(target, extension, target in runtime_abi, target in symbols)
            for target, extension in extensions.items()}


def build_plugins(repo: Path, builds: list[RomBuild]) -> dict[Path, Path] | None:
    """Builds each unique SDK plugin project named by the selected manifests and returns its staged package manifest."""
    manifests: dict[Path, Path] = {}
    unique_projects = sorted({project for build in builds for project in build.plugin_projects})
    for project in unique_projects:
        relative = project.relative_to(repo).as_posix()
        built = build_assembly(repo, relative, project.stem, f"SDK plugin {project.stem}")
        if built is None:
            return None
        assembly = Path(built[1])
        manifest = assembly.parent / "package" / "retrosharp-package.json"
        if not manifest.is_file():
            print(f"SDK plugin {project.stem} did not stage {manifest}.", file=sys.stderr)
            return None
        manifests[project] = manifest
    return manifests


def build_assembly(repo: Path, relative: str, assembly: str, what: str) -> list[str] | None:
    """Builds the project at `relative` in `repo` in Release and returns the command that runs its newest
    `assembly`.dll, or None, with the reason on stderr, when it does not build, or does not finish within
    BUILD_TIMEOUT_SECONDS and is stopped; `what` names the build in that reason. The build uses no reusable MSBuild
    node: those nodes, shared by every build on the machine, have hung builds for an hour. suite.py's
    dotnet_environment disables node reuse too, but this script also runs alone, from a copy git bisect makes, so it does not
    import suite."""
    project = repo / relative
    command = ["dotnet", "build", str(project), "-c", "Release", "-nologo", "-v", "quiet", "-clp:NoSummary"]
    try:
        # Its progress goes to stderr: stdout carries the script's result, such as a dry run's list.
        result = subprocess.run(command, cwd=repo, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
                                stdout=sys.__stderr__.fileno(), timeout=BUILD_TIMEOUT_SECONDS)
    except subprocess.TimeoutExpired:
        print(f"{what} build (dotnet build {project}) did not finish within {BUILD_TIMEOUT_SECONDS} s "
              "and was stopped.", file=sys.stderr)
        return None
    if result.returncode != 0:
        print(f"{what} does not build in this checkout.", file=sys.stderr)
        return None

    assemblies = sorted(
        (project.parent / "bin" / "Release").glob(f"*/{assembly}.dll"),
        key=lambda path: path.stat().st_mtime,
    )
    if not assemblies:
        print(f"{what} build produced no {assembly}.dll.", file=sys.stderr)
        return None
    return ["dotnet", str(assemblies[-1])]


# The sidecar options this checkout's CLI accepts; an older commit may predate some of them.
def supported_options(repo: Path) -> set[str]:
    text = _cli_source_text(repo)
    return {
        option
        for option in ("--runtime-abi-out", "--symbols-out", "--build-report-out", "--inputs-out")
        if f'"{option}"' in text
    }


def _cli_source_text(repo: Path) -> str:
    sources = (repo / "src" / "RetroSharp.Cli").glob("*.cs")
    return "".join(source.read_text(encoding="utf-8") for source in sources)


def compile_rom(
    repo: Path,
    cli: list[str],
    out: Path,
    build: RomBuild,
    options: set[str],
    plugin_manifests: dict[Path, Path] | None = None,
    timeout_seconds: int | None = None,
    announce: bool = True,
) -> str | None:
    command = [*cli, "--target", build.target.id, "--out", str(build.rom(out))]
    for library_path in build.library_paths:
        command.extend(["--lib-path", str(library_path)])
    for plugin_project in build.plugin_projects:
        manifest = (plugin_manifests or {}).get(plugin_project)
        if manifest is None:
            return f"FAILED {build.kind}/{build.name}:\nMissing staged package manifest for plugin project {plugin_project}."
        command.extend(["--sdk-plugin-path", str(manifest)])
    if build.target.writes_runtime_abi and "--runtime-abi-out" in options:
        command.extend(["--runtime-abi-out", str(build.runtime_abi(out))])
    if build.target.writes_symbols and "--symbols-out" in options:
        command.extend(["--symbols-out", str(build.symbols(out))])
    if "--build-report-out" in options:
        command.extend(["--build-report-out", str(build.build_report(out))])
    # The CLI runs from the checkout's root, so the record names the checkout's files by their repository paths.
    if "--inputs-out" in options:
        command.extend(["--inputs-out", str(build.inputs(out))])
    command.append(str(build.source))

    try:
        result = subprocess.run(command, cwd=repo, capture_output=True, text=True, timeout=timeout_seconds)
    except subprocess.TimeoutExpired:
        return f"FAILED {build.kind}/{build.name}:\ntimed out after {timeout_seconds} s"
    if result.returncode == 0:
        if announce:
            print(f"built {build.kind}/{build.name}", flush=True)
        return None
    return f"FAILED {build.kind}/{build.name}:\n{result.stdout}{result.stderr}"


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
