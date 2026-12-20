#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
fixture="$root/validation/fixtures/kinematic-controller-v1"
mkdir -p "$fixture/bin"
for target in gb nes; do
  dotnet run --project "$root/src/RetroSharp.Cli/RetroSharp.Cli.csproj" --no-launch-profile -- \
    --lib-path "$root/sdk/RetroSharp.Kinematics" --target "$target" \
    --out "$fixture/bin/kinematics.$target" \
    --runtime-abi-out "$fixture/bin/kinematics.$target.runtime-abi.json" \
    --symbols-out "$fixture/bin/kinematics.$target.sym" "$fixture/main.rcs"
done
