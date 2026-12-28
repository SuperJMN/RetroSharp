#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
version=${1:-0.1.0}
artifact_dir=${2:-"$root/artifacts/standalone"}
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT
mkdir -p "$workspace/feed" "$workspace/home" "$workspace/template-feed" "$workspace/dotnet-home"

dotnet pack "$root/src/RetroSharp.Sdk.Plugins.Portable2D/RetroSharp.Sdk.Plugins.Portable2D.csproj" \
  -c Release -p:Version="$version" -o "$workspace/feed" --nologo
dotnet pack "$root/templates/RetroSharp.Templates/RetroSharp.Templates.csproj" \
  -c Release -p:Version="$version" -o "$workspace/template-feed" --nologo
DOTNET_CLI_HOME="$workspace/dotnet-home" dotnet new install "$workspace/template-feed/RetroSharp.Templates.$version.nupkg" >/dev/null
archive=$(bash "$root/tools/standalone/package_cli.sh" "$version" "$artifact_dir" | tail -1)
tar -C "$workspace" -xzf "$archive"
cli="$workspace/retrosharp/retrosharp"
run_cli() {
  env -i PATH="$workspace/absent-path" HOME="$workspace/home" DOTNET_ROOT="$workspace/absent-runtime" "$cli" "$@"
}

test "$(run_cli --version)" = "$version"
run_cli --help >/dev/null
run_cli templates list | grep -q minimal
run_cli templates list | grep -q platformer
run_cli templates show basic | grep -q "$version"

printf 'void Main() { }\n' > "$workspace/neutral.rcs"
run_cli --target gb --no-default-libraries --out "$workspace/neutral.gb" "$workspace/neutral.rcs"
run_cli --target nes --no-default-libraries --out "$workspace/neutral.nes" "$workspace/neutral.rcs"

for template in platformer basic minimal; do
  game="$workspace/$template"
  run_cli templates create "$template" --name "CleanGame" --output "$game"
  case "$template" in
    platformer) dotnet_template=retrosharp-platformer ;;
    basic) dotnet_template=retrosharp-scrolling ;;
    minimal) dotnet_template=retrosharp-minimal ;;
  esac
  DOTNET_CLI_HOME="$workspace/dotnet-home" dotnet new "$dotnet_template" --name CleanGame --output "$workspace/dotnet-$template" >/dev/null
  python3 - "$game" "$workspace/dotnet-$template" <<'PY'
import sys
from pathlib import Path
cli, dotnet = map(Path, sys.argv[1:])
cli_files = {str(path.relative_to(cli)): path.read_bytes() for path in cli.rglob('*') if path.is_file()}
dotnet_files = {str(path.relative_to(dotnet)): path.read_bytes() for path in dotnet.rglob('*') if path.is_file()}
assert cli_files == dotnet_files, f'CLI and dotnet new template output differ: {set(cli_files) ^ set(dotnet_files)}'
PY
  python3 - "$game/game.retrosharp.json" "$workspace/feed" "$version" <<'PY'
import json, sys
from pathlib import Path
path = Path(sys.argv[1])
manifest = json.loads(path.read_text())
assert manifest['targets'] == ['gb', 'nes']
assert manifest['sdkDependencies'] == {'RetroSharp.Portable2D': sys.argv[3]}
assert manifest['packageSources'] == ['https://api.nuget.org/v3/index.json']
manifest['packageSources'] = [sys.argv[2]]
path.write_text(json.dumps(manifest, indent=2) + '\n')
PY
  test ! -e "$game/retrosharp.lock.json"
  test ! -d "$game/.retrosharp/packages"
  run_cli "$game/game.retrosharp.json"
  test -f "$game/retrosharp.lock.json"
  test -f "$game/.retrosharp/packages/retrosharp.portable2d/$version/retrosharp.portable2d.$version.nupkg"
done

mkdir -p "$workspace/contracts"
cp -a "$root/validation/fixtures/portable2d-managed-game-v1/." "$workspace/contracts/"
find "$workspace/contracts" -type d -name bin -prune -exec rm -rf '{}' +
python3 - "$workspace/contracts" "$workspace/feed" "$version" <<'PY'
import json, sys
from pathlib import Path
contracts, feed = map(Path, sys.argv[1:3])
version = sys.argv[3]
for folder, original, source in (('screen', 'game', 'manual.rcs'), ('audio', 'audio', 'manual.rcs')):
    path = contracts / folder / f'{original}.retrosharp.json'
    manual = json.loads(path.read_text())
    manual['sources'] = [source]
    manual['outputs'] = {target: f'bin/{folder}-manual.{target}' for target in ('gb', 'nes')}
    (contracts / folder / 'manual.retrosharp.json').write_text(json.dumps(manual, indent=2) + '\n')
for path in contracts.glob('*/*.retrosharp.json'):
    manifest = json.loads(path.read_text())
    assert manifest.pop('libraries') == ['RetroSharp.Portable2D']
    manifest['sdkDependencies'] = {'RetroSharp.Portable2D': version}
    manifest['packageSources'] = [str(feed)]
    path.write_text(json.dumps(manifest, indent=2) + '\n')
PY
for project in "$workspace"/contracts/*/*.retrosharp.json; do
  run_cli "$project"
  test -f "$(dirname "$project")/retrosharp.lock.json"
done

mkdir -p "$workspace/source-game"
python3 - "$workspace/feed" "$workspace/source-game" <<'PY'
import json, sys, zipfile
from pathlib import Path
feed, game = map(Path, sys.argv[1:])
for name, source, dependencies in (
    ('Acme.Core', 'static class Core { static inline void Tick() { } }', ''),
    ('Acme.App', 'import Acme.Core; static class App { static inline void Tick() { Core.Tick(); } }',
     '<dependencies><dependency id="Acme.Core" version="[1.0.0]" /></dependencies>'),
):
    with zipfile.ZipFile(feed / f'{name}.1.0.0.nupkg', 'w') as package:
        package.writestr(f'{name}.nuspec', f'<package><metadata><id>{name}</id><version>1.0.0</version><authors>test</authors><description>test</description>{dependencies}</metadata></package>')
        package.writestr('retrosharp-package.json', json.dumps({'schemaVersion': 1, 'packageId': name, 'version': '1.0.0', 'kind': 'source-library', 'libraryManifest': 'retrosharp/retrosharp-library.json'}))
        package.writestr('retrosharp/retrosharp-library.json', json.dumps({'import': name, 'sources': ['src/api.rcs'], 'targets': ['gb', 'nes']}))
        package.writestr('retrosharp/src/api.rcs', source)
(game / 'main.rcs').write_text('import Acme.App; void Main() { App.Tick(); }\n')
(game / 'game.retrosharp.json').write_text(json.dumps({'targets': ['gb', 'nes'], 'sources': ['main.rcs'], 'outputs': {'gb': 'game.gb', 'nes': 'game.nes'}, 'packageSources': [str(feed)], 'packageDependencies': {'Acme.App': '1.0.0'}}, indent=2) + '\n')
PY
run_cli "$workspace/source-game/game.retrosharp.json"
python3 - "$workspace/source-game/retrosharp.lock.json" <<'PY'
import json, sys
with open(sys.argv[1]) as file: lock = json.load(file)
assert set(next(iter(lock['dependencies'].values()))) == {'Acme.App', 'Acme.Core'}
PY

python3 "$root/tools/kinematics/package_source.py" "$workspace/feed"
kinematics_version="$(tr -d '[:space:]' < "$root/sdk/RetroSharp.Kinematics/VERSION")"
mkdir -p "$workspace/kinematics"
cp -a "$root/validation/fixtures/kinematic-controller-v1/assets" "$workspace/kinematics/assets"
cp "$root/validation/fixtures/kinematic-controller-v1/main.rcs" "$workspace/kinematics/main.rcs"
python3 - "$workspace/kinematics" "$workspace/feed" "$version" "$kinematics_version" <<'PYKIN'
import json, sys
from pathlib import Path
game, feed = map(Path, sys.argv[1:3])
(game / 'game.retrosharp.json').write_text(json.dumps({
    'targets': ['gb', 'nes'], 'sources': ['main.rcs'],
    'outputs': {'gb': 'game.gb', 'nes': 'game.nes'},
    'packageSources': [str(feed)],
    'sdkDependencies': {'RetroSharp.Portable2D': sys.argv[3]},
    'packageDependencies': {'RetroSharp.Kinematics': sys.argv[4]}}, indent=2) + '\n')
PYKIN
run_cli "$workspace/kinematics/game.retrosharp.json"
test -f "$workspace/kinematics/.retrosharp/packages/retrosharp.kinematics/$kinematics_version/retrosharp.kinematics.$kinematics_version.nupkg"

mv "$workspace/feed" "$workspace/feed-offline"
for template in platformer basic minimal; do
  run_cli --offline --locked-mode "$workspace/$template/game.retrosharp.json"
done
for project in "$workspace"/contracts/*/*.retrosharp.json; do
  run_cli --offline --locked-mode "$project"
done
run_cli --offline --locked-mode "$workspace/source-game/game.retrosharp.json"
run_cli --offline --locked-mode "$workspace/kinematics/game.retrosharp.json"

dotnet run --project "$root/tools/standalone/RomSmoke/RomSmoke.csproj" -c Release -- \
  gb "$workspace/neutral.gb" nes "$workspace/neutral.nes" \
  move-gb "$workspace/minimal/bin/minimal.gb" move-nes "$workspace/minimal/bin/minimal.nes" \
  gb "$workspace/platformer/bin/platformer.gb" nes "$workspace/platformer/bin/platformer.nes" \
  jump-gb "$workspace/basic/bin/basic.gb" jump-nes "$workspace/basic/bin/basic.nes" \
  gb "$workspace/contracts/screen/bin/screen.gb" nes "$workspace/contracts/screen/bin/screen.nes" \
  gb "$workspace/contracts/screen/bin/screen-manual.gb" nes "$workspace/contracts/screen/bin/screen-manual.nes" \
  gb "$workspace/contracts/world/bin/world.gb" nes "$workspace/contracts/world/bin/world.nes" \
  gb "$workspace/contracts/world/bin/world-audio.gb" nes "$workspace/contracts/world/bin/world-audio.nes" \
  gb "$workspace/contracts/audio/bin/audio.gb" nes "$workspace/contracts/audio/bin/audio.nes" \
  gb "$workspace/contracts/audio/bin/audio-manual.gb" nes "$workspace/contracts/audio/bin/audio-manual.nes" \
  gb "$workspace/contracts/transitions/bin/transitions.gb" nes "$workspace/contracts/transitions/bin/transitions.nes" \
  gb "$workspace/contracts/transitions/bin/transitions-audio.gb" nes "$workspace/contracts/transitions/bin/transitions-audio.nes" \
  gb "$workspace/source-game/game.gb" nes "$workspace/source-game/game.nes" \
  kinematics-gb "$workspace/kinematics/game.gb" kinematics-nes "$workspace/kinematics/game.nes"

game="$workspace/platformer"
cp "$game/retrosharp.lock.json" "$workspace/original.lock.json"
python3 - "$game/retrosharp.lock.json" <<'PY'
import json, sys
from pathlib import Path
path = Path(sys.argv[1])
lock = json.loads(path.read_text())
package = next(iter(next(iter(lock['dependencies'].values())).values()))
package['contentHash'] = 'tampered-' + package['contentHash']
path.write_text(json.dumps(lock))
PY
rm "$game/bin/platformer.gb" "$game/bin/platformer.nes"
if run_cli --offline --locked-mode "$game/game.retrosharp.json" >"$workspace/lock-failure.log" 2>&1; then
  echo "Tampered lock was accepted" >&2; exit 1
fi
test ! -e "$game/bin/platformer.gb"
test ! -e "$game/bin/platformer.nes"
cp "$workspace/original.lock.json" "$game/retrosharp.lock.json"
package="$game/.retrosharp/packages/retrosharp.portable2d/$version/retrosharp.portable2d.$version.nupkg"
printf '\0' >> "$package"
if run_cli --offline --locked-mode "$game/game.retrosharp.json" >"$workspace/archive-failure.log" 2>&1; then
  echo "Tampered package archive was accepted" >&2; exit 1
fi
test ! -e "$game/bin/platformer.gb"
test ! -e "$game/bin/platformer.nes"

printf 'Standalone clean-install check passed: %s, %s bytes\n' "$archive" "$(wc -c < "$archive")"
