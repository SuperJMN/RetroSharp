# RetroSharp.AI.Mcp

Universal .NET 10 Model Context Protocol (MCP) server (`retrosharp-ai-mcp`) for `RetroSharp.AI` cartridges: over stdio for one console, and over HTTP, behind a bearer token, as a service of several (`retrosharp-ai-mcp serve <config.json>`).

Loads a catalog of game bundles (each a cartridge's manifest with the prompts and maps it names, which the build of a game with `RetroSharp.AI` writes beside each ROM in the catalog `<rom-file-name>.ai-catalog`) via `RetroSharp.AI.Host`, serves the one whose mailbox header the console's ROM writes, maintains the emulator heartbeat and dialogue `ViewSwap` in the background, blanks the HUD bark row on a new game or a reloaded state, and dynamically exposes the cartridge's live state, Tiled maps, prompts, episodic memory, events, dialogue/bark UI, and `IAIActor` actions as standard MCP Resources and Tools.

## Quick start

The package is not on NuGet yet: until then, run it from a checkout of the RetroSharp repository with
`dotnet run --project src/RetroSharp.AI.Mcp -- <options>` in place of `dnx RetroSharp.AI.Mcp --yes -- <options>`.

```sh
dnx RetroSharp.AI.Mcp --yes -- --catalog path/to/out/game.gb.ai-catalog
```

## Deploy a game to a handheld

After building a `RetroSharp.AI` game with `retrosharp` (which writes `<rom>.ai-catalog` beside the
ROM), `retrosharp-ai-mcp deploy` registers its bundle with the service at `$RETROSHARP_AI_SERVICE`
(using your token in `$RETROSHARP_AI_MCP_TOKEN`) and sends the ROM to an Android handheld over adb
(or copies it to a folder):

```sh
export RETROSHARP_AI_SERVICE=http://192.168.1.10:8080
export RETROSHARP_AI_MCP_TOKEN=$(cat owner.token)
retrosharp-ai-mcp deploy --adb /sdcard/ROMs MyGame/bin/game.gb
```

`--copy-to <folder>` copies the ROM to a folder instead; with neither, `deploy` registers the bundle
only. It stops at the first step that fails, the registration or the device, and says why.

See `docs/AIMcpServer.md` in the RetroSharp repository for game bundles and catalogs, full CLI options, MCP client configuration (Claude Code, Codex, Cursor), and the service's configuration file, users, tokens, endpoints and the calls that register a game.
