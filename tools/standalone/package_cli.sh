#!/usr/bin/env bash
set -euo pipefail

# Local release candidate for the documented linux-x64 host. Public release is separate.
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
version=${1:-0.1.0}
destination=${2:-"$root/artifacts/standalone"}
mkdir -p "$destination"
destination=$(cd "$destination" && pwd)
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT

dotnet publish "$root/src/RetroSharp.Cli/RetroSharp.Cli.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:Version="$version" -p:PublishSingleFile=false -p:PublishAot=false \
  -o "$stage/retrosharp" --nologo
ln -s RetroSharp.Cli "$stage/retrosharp/retrosharp"
test "$("$stage/retrosharp/retrosharp" --version)" = "$version"
test -f "$stage/retrosharp/templates/platformer/.template.config/template.json"
test -f "$stage/retrosharp/templates/basic/.template.config/template.json"
test -f "$stage/retrosharp/templates/minimal/.template.config/template.json"
test -f "$stage/retrosharp/sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll"

archive="$destination/retrosharp-linux-x64-$version.tar.gz"
tar -C "$stage" -czf "$archive" retrosharp
printf '%s\n' "$archive"
