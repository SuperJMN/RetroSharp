#!/usr/bin/env python3
"""Validate and atomically stage the four RetroSharp release packages locally."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import yaml


ROOT = Path(__file__).resolve().parents[2]
EXPECTED = {
    "RetroSharp.Tool": "src/RetroSharp.Cli/RetroSharp.Cli.csproj",
    "RetroSharp.Portable2D": "src/RetroSharp.Sdk.Plugins.Portable2D/RetroSharp.Sdk.Plugins.Portable2D.csproj",
    "RetroSharp.Sdk.Plugin.Abstractions": "src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj",
    "RetroSharp.Templates": "templates/RetroSharp.Templates/RetroSharp.Templates.csproj",
}


def run(*args, cwd=ROOT, env=None):
    print("+", *args, flush=True)
    subprocess.run(args, cwd=cwd, env=env, check=True)


def inventory():
    """Check Fleet's NuGet projects and their declared package IDs before building."""
    try:
        nuget = yaml.safe_load((ROOT / "deployer.yaml").read_text())["nuget"]
        packages = nuget["packages"]
        paths = [entry["project"] for entry in packages]
    except (yaml.YAMLError, KeyError, TypeError) as error:
        raise ValueError("Invalid nuget.packages in deployer.yaml") from error
    if nuget.get("enabled", True) is not True:
        raise ValueError("NuGet release disabled in deployer.yaml")
    if not all(isinstance(path, str) for path in paths) or sorted(paths) != sorted(EXPECTED.values()):
        raise ValueError(f"Release project inventory mismatch in deployer.yaml: {paths}")
    for name, path in EXPECTED.items():
        properties = ET.parse(ROOT / path).getroot()
        package_ids = [element.text for element in properties.findall(".//PropertyGroup/PackageId")]
        if package_ids != [name] or properties.findtext(".//IsPackable", "").strip().lower() == "false":
            raise ValueError(f"Expected packable {name} in {path}, got {package_ids}")
        if properties.findtext(".//Version") is not None or properties.findtext(".//PackageVersion") is not None:
            raise ValueError(f"Release package defines a version outside Directory.Build.props: {path}")


def validate_tool_payload(names, bundled=True):
    """Check the installed tool layout, including hidden template resources."""
    if any(name.startswith(("content/", "contentFiles/", "lib/")) for name in names):
        raise ValueError("Tool package contains generic NuGet content or compile assets")
    root = "tools/net10.0/any/"
    required = {root + name for name in (
        "DotnetToolSettings.xml", "RetroSharp.Cli.dll",
        "RetroSharp.Cli.deps.json", "RetroSharp.Cli.runtimeconfig.json",
    )}
    if bundled:
        required.update(root + f"templates/{template}/{name}"
                        for template in ("minimal", "basic", "platformer")
                        for name in (".template.config/template.json", ".gitignore", "src/main.rcs", "game.retrosharp.json"))
        required.update(root + name for name in (
            "sdk/RetroSharp.Portable2D/retrosharp-library.json",
            "sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll",
        ))
    elif any(name.startswith((root + "templates/", root + "sdk/"))
             or name.endswith("/RetroSharp.Sdk.Plugins.Portable2D.dll") for name in names):
        raise ValueError("Compiler-only tool package contains bundled resources")
    missing = required - names
    if missing:
        raise ValueError(f"Tool package lacks installed resources: {sorted(missing)}")


def package_files(feed, release_version):
    packages = sorted(feed.glob("*.nupkg"))
    if len(packages) != len(EXPECTED):
        raise ValueError(f"Expected exactly four nupkg files, got {packages}")
    found = {}
    versions = {}
    product_contract = None
    for package in packages:
        with ZipFile(package) as archive:
            nuspecs = [name for name in archive.namelist() if name.endswith(".nuspec")]
            if len(nuspecs) != 1:
                raise ValueError(f"Invalid nuspec count in {package}")
            nuspec = ET.fromstring(archive.read(nuspecs[0]))
            identity = nuspec.findtext(".//{*}id")
            if identity in found or identity not in EXPECTED:
                raise ValueError(f"Unexpected or duplicate package ID: {identity}")
            found[identity] = package
            versions[identity] = nuspec.findtext(".//{*}version")
            names = set(archive.namelist())
            if identity == "RetroSharp.Tool":
                validate_tool_payload(names)
            if identity == "RetroSharp.Portable2D":
                descriptor = json.loads(archive.read("retrosharp-package.json"))
                version = nuspec.findtext(".//{*}version")
                if descriptor["packageId"] != identity or descriptor["version"] != version:
                    raise ValueError("Portable2D descriptor and NuGet identity disagree")
                manifest = json.loads(archive.read(descriptor["libraryManifest"]))
                if descriptor["plugin"]["assembly"] not in names:
                    raise ValueError("Portable2D plugin assembly missing")
                product_contract = descriptor["plugin"]["requiredContractVersion"]
                if not all("retrosharp/" + source in names for source in manifest["sources"]):
                    raise ValueError("Portable2D source payload incomplete")
                if any(name.startswith("lib/") or name.endswith("RetroSharp.Sdk.Plugin.Abstractions.dll") for name in names):
                    raise ValueError("Portable2D contains managed compile assets or private contract")
                if {name for name in names if name.startswith("plugin/") and name.endswith(".dll")} != {descriptor["plugin"]["assembly"]}:
                    raise ValueError("Portable2D plugin closure differs from its descriptor")
            if identity == "RetroSharp.Templates":
                for template in ("platformer", "basic", "minimal"):
                    manifest_path = f"content/{template}/game.retrosharp.json"
                    if manifest_path not in names:
                        raise ValueError(f"Template package lacks {manifest_path}")
                    manifest = json.loads(archive.read(manifest_path))
                    if manifest.get("sdkDependencies") != {"RetroSharp.Portable2D": release_version}:
                        raise ValueError(f"Template {template} does not pin the Portable2D SDK")
                    if manifest.get("packageSources") != ["https://api.nuget.org/v3/index.json"] or "libraries" in manifest:
                        raise ValueError(f"Template {template} does not restore exclusively from the declared SDK feed")
                author_project = archive.read("content/retrosharp-sdk-plugin/AcmeSdk.csproj").decode()
                if f'PackageReference Include="RetroSharp.Sdk.Plugin.Abstractions" Version="[{release_version}]"' not in author_project:
                    raise ValueError("SDK authoring template does not reference the release train contract package")
            if identity == "RetroSharp.Sdk.Plugin.Abstractions":
                if "lib/net10.0/RetroSharp.Sdk.Plugin.Abstractions.dll" not in names or "README.md" not in names:
                    raise ValueError("Plugin authoring package lacks compile asset or documentation")
    if set(found) != set(EXPECTED):
        raise ValueError(f"Missing release packages: {set(EXPECTED) - set(found)}")
    if set(versions.values()) != {release_version}:
        raise ValueError(f"Release package versions differ from '{release_version}': {versions}")
    contract_version = ET.parse(ROOT / EXPECTED["RetroSharp.Sdk.Plugin.Abstractions"]).getroot().findtext(".//ContractVersion")
    if product_contract != contract_version:
        raise ValueError("Portable2D required ABI contract differs from the authoring assembly contract")
    return found


def clean_consumer(stage, packages, tool_feed, variant):
    feed = stage / "feed"
    consumer = stage / ("consumer-" + variant)
    consumer.mkdir()
    config = consumer / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/><add key="staged" value="' + str(tool_feed) + '"/></packageSources></configuration>')
    environment = os.environ.copy()
    environment["DOTNET_CLI_HOME"] = str(stage / "dotnet-home")
    environment["NUGET_PACKAGES"] = str(stage / "nuget-cache")
    environment["NUGET_HTTP_CACHE_PATH"] = str(stage / "http-cache")
    environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    environment["DOTNET_NOLOGO"] = "1"
    environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1"
    tool = consumer / "tool"
    tool.mkdir()
    with ZipFile(packages["RetroSharp.Tool"]) as archive:
        nuspec = next(name for name in archive.namelist() if name.endswith(".nuspec"))
        tool_version = ET.fromstring(archive.read(nuspec)).findtext(".//{*}version")
    run("dotnet", "tool", "install", "RetroSharp.Tool", "--version", tool_version, "--tool-path", str(tool), "--configfile", str(config), cwd=consumer, env=environment)
    product = json.loads(ZipFile(packages["RetroSharp.Portable2D"]).read("retrosharp-package.json"))
    (consumer / "main.rcs").write_text("import RetroSharp.Portable2D; void Main() { }\n")
    (consumer / "game.retrosharp.json").write_text(json.dumps({
        "targets": ["gb", "nes"], "sources": ["main.rcs"],
        "packageSources": [str(feed)],
        "sdkDependencies": {"RetroSharp.Portable2D": product["version"]},
    }))
    run(str(tool / "retrosharp"), "--no-default-libraries", "game.retrosharp.json", cwd=consumer, env=environment)
    for suffix in ("gb", "nes"):
        if not list(consumer.glob("*." + suffix)):
            raise ValueError(f"Clean package consumer produced no {suffix} ROM")
    if variant == "bundled":
        (consumer / "bundled.retrosharp.json").write_text(json.dumps({
            "targets": ["gb", "nes"], "sources": ["main.rcs"],
            "outputs": {"gb": "bundled.gb", "nes": "bundled.nes"},
        }))
        run(str(tool / "retrosharp"), "bundled.retrosharp.json", cwd=consumer, env=environment)
        if not (consumer / "bundled.gb").is_file() or not (consumer / "bundled.nes").is_file():
            raise ValueError("Bundled tool did not compile both targets")
    author = consumer / "author"
    author.mkdir()
    (author / "Author.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="RetroSharp.Sdk.Plugin.Abstractions" Version="[' + tool_version + ']" /></ItemGroup></Project>')
    (author / "Probe.cs").write_text("using RetroSharp.Sdk.Plugin; public static class Probe { public static string Abi => SdkPluginDescriptor.StaticCompilerAbi; }\n")
    (author / "NuGet.Config").write_text('<configuration><packageSources><clear/><add key="staged" value="' + str(feed) + '"/></packageSources></configuration>')
    run("dotnet", "build", "Author.csproj", "-c", "Release", cwd=author, env=environment)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, required=True, help="new local feed directory; must not exist")
    parser.add_argument("--version", help="release train version; defaults to Directory.Build.props")
    args = parser.parse_args()
    release_version = args.version or ET.parse(ROOT / "Directory.Build.props").getroot().findtext(".//Version")
    if not release_version or not re.fullmatch(r"\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?", release_version):
        raise ValueError(f"Invalid release version: {release_version!r}")
    feed = args.feed.resolve()
    if feed.exists():
        raise ValueError(f"Feed already exists: {feed}")
    if feed.is_relative_to(ROOT):
        raise ValueError("Place the local feed outside the checkout")
    inventory()
    if subprocess.run(["git", "status", "--porcelain"], cwd=ROOT, capture_output=True, text=True, check=True).stdout:
        raise ValueError("Commit the candidate first; staging requires a clean revision")
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    feed.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".retrosharp-stage-", dir=feed.parent) as temporary:
        stage = Path(temporary)
        candidate = stage / "feed"
        candidate.mkdir()
        version_property = f"-p:Version={release_version}"
        run("dotnet", "build", "RetroSharp.sln", "-c", "Release", version_property)
        # The Python tests are left out: some build the CLI into bin/Release without the version, over what is packed.
        run(sys.executable, "tools/test/suite.py", "full", "--gate", "--no-build", "--no-python")
        for path in EXPECTED.values():
            run("dotnet", "pack", path, "-c", "Release", "--no-build", "--no-restore", version_property, "-o", str(candidate))
        packages = package_files(candidate, release_version)
        clean_consumer(stage, packages, candidate, "bundled")
        compiler_feed = stage / "compiler-only-feed"
        compiler_feed.mkdir()
        compiler_project = EXPECTED["RetroSharp.Tool"]
        run("dotnet", "build", compiler_project, "-c", "Release", "--no-restore", version_property, "-p:RetroSharpCompilerOnly=true")
        run("dotnet", "pack", compiler_project, "-c", "Release", "--no-build", "--no-restore", version_property, "-p:RetroSharpCompilerOnly=true", "-o", str(compiler_feed))
        compiler_packages = dict(packages)
        compiler_packages["RetroSharp.Tool"] = compiler_feed / packages["RetroSharp.Tool"].name
        if not compiler_packages["RetroSharp.Tool"].is_file():
            raise ValueError("Compiler-only tool package missing")
        with ZipFile(compiler_packages["RetroSharp.Tool"]) as archive:
            validate_tool_payload(set(archive.namelist()), bundled=False)
        clean_consumer(stage, compiler_packages, compiler_feed, "compiler-only")
        run("bash", "tools/templates/verify_clean_install.sh", "--feed", str(candidate),
            "--tool-feed", str(compiler_feed))
        if subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip() != revision:
            raise ValueError("Revision changed during staging")
        if subprocess.run(["git", "status", "--porcelain"], cwd=ROOT, capture_output=True, text=True, check=True).stdout:
            raise ValueError("Working tree changed during staging")
        if feed.exists():
            raise ValueError(f"Feed appeared during staging: {feed}")
        candidate.rename(feed)
    print(f"Staged exactly {', '.join(sorted(EXPECTED))} in {feed}")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        print(f"staging failed: {error}", file=sys.stderr)
        sys.exit(1)
