#!/usr/bin/env bash
set -euo pipefail

if (($# < 1)); then
  printf 'Usage: %s <version> [dotnetdeployer package options]\n' "$0" >&2
  exit 2
fi

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
version=$1
shift

cd "$root"
exec dotnetdeployer --config deployer.yaml --package-only \
  --release-version "$version" "$@"
