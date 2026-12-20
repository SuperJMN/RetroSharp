#!/usr/bin/env bash
set -euo pipefail

# Distribution smoke test. With --feed, use packages already staged by the
# release gate. Otherwise package this checkout into an isolated local feed.
repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
workspace="$(mktemp -d "${TMPDIR:-/tmp}/retrosharp-clean-install.XXXXXX")"
trap 'rm -rf "$workspace"' EXIT

feed="$workspace/feed"
tool_feed="$feed"
if [[ "${1:-}" == "--feed" && "${3:-}" == "--tool-feed" && $# -eq 4 ]]; then
    feed="$2"
    tool_feed="$4"
elif [[ $# -ne 0 ]]; then
    printf 'Usage: %s [--feed <staged-feed> --tool-feed <compiler-only-feed>]\n' "$0" >&2
    exit 2
fi
tool_home="$workspace/dotnet-home"
nuget_packages="$workspace/nuget-packages"
tool_path="$workspace/tools"
basic_project_path="$workspace/basic-project"
minimal_project_path="$workspace/minimal-project"
platformer_project_path="$workspace/platformer-project"
source_library_path="$workspace/source-library"
sdk_plugin_path="$workspace/sdk-plugin"
mkdir -p "$feed" "$tool_home" "$nuget_packages" "$tool_path"

export DOTNET_CLI_HOME="$tool_home"
export NUGET_PACKAGES="$nuget_packages"
export NUGET_HTTP_CACHE_PATH="$workspace/nuget-http-cache"
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

if [[ $# -eq 0 ]]; then
    dotnet pack "$repository_root/src/RetroSharp.Cli/RetroSharp.Cli.csproj" \
        --configuration Release -p:RetroSharpCompilerOnly=true --output "$feed" --nologo
    dotnet pack "$repository_root/src/RetroSharp.Sdk.Plugins.Portable2D/RetroSharp.Sdk.Plugins.Portable2D.csproj" \
        --configuration Release --output "$feed" --nologo
    dotnet pack "$repository_root/templates/RetroSharp.Templates/RetroSharp.Templates.csproj" \
        --configuration Release --output "$feed" --nologo
fi

tool_package="$(find "$tool_feed" -maxdepth 1 -name 'RetroSharp.Tool.*.nupkg' -print -quit)"
template_package="$(find "$feed" -maxdepth 1 -name 'RetroSharp.Templates.*.nupkg' -print -quit)"
sdk_package="$(find "$feed" -maxdepth 1 -name 'RetroSharp.Portable2D.*.nupkg' -print -quit)"
test -n "$tool_package"
test -n "$template_package"
test -n "$sdk_package"

# Inspect the actual packages consumed below, including the SDK descriptor.
release_version="$(python3 - "$tool_package" "$sdk_package" "$template_package" <<'PY'
import json
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

versions = {}
for path, expected in zip(sys.argv[1:], ("RetroSharp.Tool", "RetroSharp.Portable2D", "RetroSharp.Templates")):
    with ZipFile(path) as archive:
        names = set(archive.namelist())
        nuspec = next(name for name in names if name.endswith(".nuspec"))
        metadata = ET.fromstring(archive.read(nuspec))
        identity = metadata.findtext(".//{*}id")
        version = metadata.findtext(".//{*}version")
        assert identity == expected, (path, identity)
        versions[identity] = version
        if expected == "RetroSharp.Tool":
            assert not any("RetroSharp.Sdk.Plugins.Portable2D.dll" in name for name in names), path
        elif expected == "RetroSharp.Portable2D":
            descriptor = json.loads(archive.read("retrosharp-package.json"))
            assert descriptor["packageId"] == identity and descriptor["version"] == version, path
            assert descriptor["plugin"]["assembly"] in names, path
            library = json.loads(archive.read(descriptor["libraryManifest"]))
            assert all("retrosharp/" + source in names for source in library["sources"]), path
        else:
            assert all(f"content/{template}/game.retrosharp.json" in names for template in
                       ("platformer", "basic", "minimal")), path
            for template in ("platformer", "basic", "minimal"):
                project = json.loads(archive.read(f"content/{template}/game.retrosharp.json"))
                assert project["sdkDependencies"] == {"RetroSharp.Portable2D": version}, path
            author = archive.read("content/retrosharp-sdk-plugin/AcmeSdk.csproj").decode()
            assert f'PackageReference Include="RetroSharp.Sdk.Plugin.Abstractions" Version="[{version}]"' in author, path
assert len(set(versions.values())) == 1, versions
print(next(iter(versions.values())))
PY
 )"

printf '<configuration><packageSources><clear/><add key="staged" value="%s"/></packageSources></configuration>\n' "$tool_feed" > "$workspace/NuGet.Config"

dotnet tool install RetroSharp.Tool --version "$release_version" --tool-path "$tool_path" --configfile "$workspace/NuGet.Config"
dotnet new install "$template_package"
dotnet new retrosharp-minimal --name CleanInstallMinimal --output "$minimal_project_path"
dotnet new retrosharp-scrolling --name CleanInstallBasic --output "$basic_project_path"
dotnet new retrosharp-platformer --name CleanInstallPlatformer --output "$platformer_project_path"
dotnet new retrosharp-source-library --name CleanInstallSource --output "$source_library_path"
dotnet new retrosharp-sdk-plugin --name CleanInstallSdk --output "$sdk_plugin_path"
test -f "$source_library_path/retrosharp-package.json"
test -f "$source_library_path/retrosharp/src/api.rcs"
test -f "$sdk_plugin_path/Entry.cs"
test -f "$sdk_plugin_path/retrosharp-package.json"

# Check camera registration in the installed scrolling examples. The minimal
# template uses a fixed screen. Compilation below validates all three games
# and their SDK frame integration on both targets.
verify_sdk_camera() {
    local project="$1"
    local sources=("$project"/src/*.rcs)
    if ! grep -Eq '^[[:space:]]*class[[:space:]].*:[[:space:]]*ICameraTarget' "${sources[@]}"; then
        printf 'Missing ICameraTarget implementation: %s\n' "$project/src" >&2
        return 1
    fi
    if ! awk '/Camera[.]Follow[[:space:]]*\(/ { count++ } END { exit count != 1 }' "${sources[@]}"; then
        printf 'Expected one Camera.Follow registration: %s\n' "$project/src" >&2
        return 1
    fi
    if grep -Eq 'Camera[.](Init|SetPosition|Apply|VerticalScrollMax|StopFollow|ResumeFollow)[[:space:]]*\(' "${sources[@]}"; then
        printf 'Manual camera management in generated template: %s\n' "$project/src" >&2
        return 1
    fi
}

verify_sdk_camera "$basic_project_path"
verify_sdk_camera "$platformer_project_path"

# Confirm the installed template declares the published SDK version and feed.
# The smoke then substitutes only the source URL, keeping the shipped dependency
# untouched, so restore is forced through the isolated staged feed.
python3 - "$basic_project_path" "$minimal_project_path" "$platformer_project_path" "$feed" "$release_version" <<'PY'
import json
import pathlib
import sys

for directory in map(pathlib.Path, sys.argv[1:4]):
    path = directory / "game.retrosharp.json"
    project = json.loads(path.read_text())
    assert project.get("sdkDependencies") == {"RetroSharp.Portable2D": sys.argv[5]}, path
    assert project.get("packageSources") == ["https://api.nuget.org/v3/index.json"], path
    assert "libraries" not in project and "libraryPaths" not in project, path
    project["packageSources"] = [sys.argv[4]]
    path.write_text(json.dumps(project, indent=2) + "\n")
PY

(
    cd "$minimal_project_path"
    "$tool_path/retrosharp" game.retrosharp.json
)
(
    cd "$basic_project_path"
    "$tool_path/retrosharp" game.retrosharp.json
)
(
    cd "$platformer_project_path"
    "$tool_path/retrosharp" game.retrosharp.json
)

test -s "$minimal_project_path/bin/minimal.gb"
test -s "$minimal_project_path/bin/minimal.nes"
test -s "$basic_project_path/bin/basic.gb"
test -s "$basic_project_path/bin/basic.nes"
test -s "$platformer_project_path/bin/platformer.gb"
test -s "$platformer_project_path/bin/platformer.nes"
python3 - "$basic_project_path" "$minimal_project_path" "$platformer_project_path" <<'PY'
import json
import pathlib
import sys

for directory in map(pathlib.Path, sys.argv[1:]):
    lock = directory / "retrosharp.lock.json"
    assert lock.is_file(), f"Missing dependency lock: {lock}"
    assert "RetroSharp.Portable2D" in lock.read_text(), f"SDK absent from lock: {lock}"
PY
printf 'Clean-install template smoke test passed: %s, %s, and %s\n' "$minimal_project_path" "$basic_project_path" "$platformer_project_path"
