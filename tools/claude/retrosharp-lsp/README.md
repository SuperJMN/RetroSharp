# retrosharp-lsp

Claude Code plugin that starts the RetroSharp language server (`retrosharp lsp`)
for `.rcs` sources. Claude gets syntax and compiler diagnostics after each edit,
plus go to definition, references, hover and symbols.

Requires the `retrosharp` CLI on `PATH`. Install from Claude Code:

```text
/plugin marketplace add SuperJMN/RetroSharp
/plugin install retrosharp-lsp@retrosharp
```

See [docs/LanguageServer.md](../../../docs/LanguageServer.md)
for how diagnostics and navigation work and how to configure default targets.

The plugin works on the source. To see and debug the running game, Claude needs
the debugging MCP servers: run `retrosharp guide debug`.
