# RetroSharp.AI.Runner

The automatic companion (`retrosharp-ai-runner`) of a game compiled with the
`RetroSharp.AI` SDK: a model, on your own Claude or ChatGPT subscription through
Claude Code or Codex, or on an API key, that plays one console's game through
MCP: a local `retrosharp-ai-mcp` it starts itself over stdio, or a console's
endpoint of the RetroSharp.AI service (`retrosharp-ai-mcp serve`).

## Quick Start

The package is not on NuGet yet: until then, run it from a checkout of the RetroSharp repository with
`dotnet run --project src/RetroSharp.AI.Runner -- <options>` in place of `retrosharp-ai-runner <options>`
or `dnx RetroSharp.AI.Runner --yes -- <options>`.

The same goes for `retrosharp-ai-mcp`, in `src/RetroSharp.AI.Mcp`.

```sh
# A game you are building, on this machine, on your Claude subscription through Claude Code
# (signed in with `claude`): everything after -- is the local server's command line
retrosharp-ai-runner --provider claude-code -- \
  retrosharp-ai-mcp --catalog bin/game.gb.ai-catalog --role CompanionActions

# The same on the Game Boy debugging server (the port of its get_command_endpoint), on your
# ChatGPT subscription through Codex (sign the runner's Codex in once, as docs/AIRunner.md says)
retrosharp-ai-runner --provider codex -- \
  retrosharp-ai-mcp --catalog bin/game.gb.ai-catalog --role CompanionActions --port <port> --addressing bus

# A handheld's console of the service, with the token of the console's user, on an API key
export RETROSHARP_AI_MCP_TOKEN=...
export GEMINI_API_KEY=...
dnx RetroSharp.AI.Runner --yes -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider gemini

# Local Ollama
retrosharp-ai-runner --mcp "http://127.0.0.1:8080/consoles/pc/mcp" --provider ollama --model llama3.2
```

See `docs/AIRunner.md` in the RetroSharp repository for the full CLI options,
and `docs/AICompanionClients.md` to add a console to your own Claude Code or Codex session.
