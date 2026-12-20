#!/usr/bin/env bash
set -euo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$DIR/../.." && pwd)"
ROM="$DIR/bin/emberwick-ai.gb"
CATALOG="$ROM.ai-catalog"
CFG="$DIR/retroarch-ai.cfg"
CORE="${RETROARCH_GB_CORE:-$HOME/.var/app/org.libretro.RetroArch/config/retroarch/cores/gambatte_libretro.so}"

if [[ ! -f "$ROM" || ! -d "$CATALOG" ]]; then
  echo "ROM or catalog not found at $ROM — build Emberwick AI first:" >&2
  echo "  dotnet build \"$REPO/src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj\" -c Release" >&2
  echo "  dotnet run --project \"$REPO/src/RetroSharp.Cli/RetroSharp.Cli.csproj\" -- \\" >&2
  echo "    --target gb --lib-path \"$REPO/sdk/RetroSharp.AI\" \\" >&2
  echo "    --sdk-plugin-path \"$REPO/src/RetroSharp.Sdk.Plugins.AI/bin/Release/net10.0/package/retrosharp-package.json\" \\" >&2
  echo "    --out \"$ROM\" \"$DIR/emberwick-ai.retrosharp.json\"" >&2
  exit 1
fi

echo "Launching RetroArch with UDP commands enabled on 127.0.0.1:55355."
echo "Attach an AI host in another terminal, on the catalog the build wrote beside the ROM:"
echo "  # MCP server (Claude Code / Codex / Cursor):"
echo "  dotnet run --project \"$REPO/src/RetroSharp.AI.Mcp\" -- --catalog \"$CATALOG\" --memory \"$DIR/bin/memory\""
echo "  # Or the service, and the runner (claude-code | codex | gemini | anthropic | openai | ollama) as Lyra (samples/emberwick-ai/README.md):"
echo "  dotnet run --project \"$REPO/src/RetroSharp.AI.Mcp\" -- serve \"$DIR/bin/service.json\""
echo "  dotnet run --project \"$REPO/src/RetroSharp.AI.Runner\" -- --mcp \"http://127.0.0.1:8080/consoles/pc/mcp?role=CompanionActions\" --provider claude-code"

if command -v flatpak >/dev/null 2>&1 && flatpak info org.libretro.RetroArch >/dev/null 2>&1; then
  exec flatpak run --filesystem="$DIR" org.libretro.RetroArch \
    --appendconfig "$CFG" \
    -L "$CORE" \
    "$ROM"
fi

exec retroarch --appendconfig "$CFG" -L "$CORE" "$ROM"
