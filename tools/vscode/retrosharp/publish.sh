#!/usr/bin/env bash
# Publishes the extension as the version of a RetroSharp release, so each extension version names the CLI it was
# built and tested with. It packages the extension from the release tag, attaches the .vsix to the GitHub release,
# and publishes it to the Visual Studio Marketplace when VSCE_PAT is set and to Open VSX when OVSX_PAT is set.
#
#   tools/vscode/retrosharp/publish.sh 0.0.780                  # tag v0.0.780 must exist
#   tools/vscode/retrosharp/publish.sh 0.0.780 --package-only   # only writes retrosharp-0.0.780.vsix here
set -euo pipefail

usage="usage: publish.sh <version> [--package-only]"
version=${1:?$usage}
package_only=false
case ${2:-} in
    "") ;;
    --package-only) package_only=true ;;
    *) echo "$usage" >&2; exit 2 ;;
esac

repository=SuperJMN/RetroSharp
tag="v$version"
here=$(cd "$(dirname "$0")" && pwd)
root=$(git -C "$here" rev-parse --show-toplevel)

git -C "$root" fetch --quiet --tags origin || echo "Could not fetch tags; using the local ones."
if ! git -C "$root" rev-parse --verify --quiet "$tag^{commit}" >/dev/null; then
    echo "There is no tag $tag. Publish the RetroSharp release first." >&2
    exit 1
fi

if ! $package_only && ! gh release view "$tag" --repo "$repository" >/dev/null; then
    echo "There is no GitHub release $tag." >&2
    exit 1
fi

work=$(mktemp -d)
trap 'git -C "$root" worktree remove --force "$work/checkout" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
git -C "$root" worktree add --quiet --detach "$work/checkout" "$tag"
extension="$work/checkout/tools/vscode/retrosharp"
if [[ ! -f "$extension/package.json" ]]; then
    echo "$tag has no VS Code extension." >&2
    exit 1
fi

cd "$extension"
# Pending changes become this version's entry; the checkout's own changelog is not touched.
sed -i "0,/^## Unreleased\$/s//## $version/" CHANGELOG.md
npm ci --no-audit --no-fund
npm test
vsix="$work/retrosharp-$version.vsix"
npx vsce package "$version" --no-git-tag-version --no-update-package-json --out "$vsix"

if $package_only; then
    cp "$vsix" "$here/"
    echo "Wrote $here/retrosharp-$version.vsix."
    exit 0
fi

gh release upload "$tag" "$vsix" --repo "$repository" --clobber
echo "Attached retrosharp-$version.vsix to the $tag release."

if [[ -n ${VSCE_PAT:-} ]]; then
    npx vsce publish --packagePath "$vsix" --pat "$VSCE_PAT" --skip-duplicate
else
    echo "VSCE_PAT is not set: skipped the Visual Studio Marketplace."
fi

if [[ -n ${OVSX_PAT:-} ]]; then
    npx ovsx publish --packagePath "$vsix" --pat "$OVSX_PAT" --skip-duplicate
else
    echo "OVSX_PAT is not set: skipped Open VSX."
fi
