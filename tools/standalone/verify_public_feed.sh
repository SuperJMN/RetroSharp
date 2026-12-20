#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 1 || $# -gt 2 ]]; then
  echo "Usage: $0 <standalone-linux-x64-archive> [published-sdk-version]" >&2
  exit 2
fi
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
archive=$(realpath "$1")
sdk_version=${2:-0.0.653}
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT
mkdir -p "$workspace/home" "$workspace/game"
tar -C "$workspace" -xzf "$archive"
cli="$workspace/retrosharp/retrosharp"
run_cli() {
  env -i PATH="$workspace/absent-path" HOME="$workspace/home" DOTNET_ROOT="$workspace/absent-runtime" "$cli" "$@"
}

printf 'import RetroSharp.Portable2D; void Main() { Video.Init(); }\n' > "$workspace/game/main.rcs"
python3 - "$workspace/game/retrosharp.json" "$sdk_version" <<'PY'
import json, sys
from pathlib import Path
Path(sys.argv[1]).write_text(json.dumps({
    'targets': ['gb', 'nes'], 'sources': ['main.rcs'],
    'outputs': {'gb': 'game.gb', 'nes': 'game.nes'},
    'packageSources': ['https://api.nuget.org/v3/index.json'],
    'sdkDependencies': {'RetroSharp.Portable2D': sys.argv[2]},
}, indent=2) + '\n')
PY
run_cli "$workspace/game/retrosharp.json"
package="$workspace/game/.retrosharp/packages/retrosharp.portable2d/$sdk_version/retrosharp.portable2d.$sdk_version.nupkg"
python3 - "$package" "$workspace/game/retrosharp.lock.json" <<'PY'
import base64, hashlib, json, sys, zipfile
from pathlib import Path
archive, lock = map(Path, sys.argv[1:])
with zipfile.ZipFile(archive) as package:
    assert '.signature.p7s' in package.namelist(), 'Expected a signed public SDK package'
locked = next(iter(next(iter(json.loads(lock.read_text())['dependencies'].values())).values()))['contentHash']
full_hash = base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
assert locked != full_hash, 'Signed NuGet content hash should differ from the whole archive hash'
PY
run_cli --offline --locked-mode "$workspace/game/retrosharp.json"
dotnet run --project "$root/tools/standalone/RomSmoke/RomSmoke.csproj" -c Release -- \
  gb "$workspace/game/game.gb" nes "$workspace/game/game.nes"

# A changed archive plus a matching mutable sidecar cannot replace the locked signed content.
printf '\0' >> "$package"
python3 - "$package" <<'PY'
import base64, hashlib, sys
from pathlib import Path
archive = Path(sys.argv[1])
Path(str(archive) + '.sha512').write_text(base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode())
PY
rm "$workspace/game/game.gb" "$workspace/game/game.nes"
if run_cli --offline --locked-mode "$workspace/game/retrosharp.json" >"$workspace/tamper.log" 2>&1; then
  echo "Changed signed package and sidecar were accepted" >&2; exit 1
fi
test ! -e "$workspace/game/game.gb"
test ! -e "$workspace/game/game.nes"
printf 'NuGet.org SDK %s consumed and signed hash tampering rejected.\n' "$sdk_version"
