# Bring your own brain

A console of [the RetroSharp.AI service](AIMcpServer.md#the-service) serves its game at an MCP
endpoint, `http://<listen>/consoles/<name>/mcp`, to any client that carries the token of the
console's [user](AIMcpServer.md#users-and-tokens). Its companion is the [runner](AIRunner.md), on
your own Claude or ChatGPT subscription through Claude Code or Codex, or on an API key. Claude Code
or Codex can also join a console as an MCP client of your own session, to look at the game or
play it by hand. Switching from one companion to another touches nothing of the service: stop one
and start the other. Never let two companions play one console at once: both would answer the
player. To try a game you are building on your own machine, no service is needed: the runner starts
the host itself ([Try a game you are building](AIMcpServer.md#try-a-game-you-are-building)).

Here the service runs on `192.168.1.10:8080`, the console is `handheld`, and the shell holds the
token of its user in `RETROSHARP_AI_MCP_TOKEN`. `?role=CompanionActions` scopes a client to the
companion's tools; leave it out for every actor's.

## The companion on your subscription

The runner makes each model call of the companion as one run of Claude Code or Codex, signed in
with your subscription ([Your subscription](AIRunner.md#your-subscription-claude-code-or-codex)):

```sh
# Claude Pro or Max, through Claude Code
retrosharp-ai-runner --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" --provider claude-code

# ChatGPT Plus or Pro, through Codex
retrosharp-ai-runner --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" --provider codex
```

With an API key instead, `--provider anthropic`, `gemini`, `openai` or `ollama` ([AIRunner.md](AIRunner.md)).

## Add a console to Claude Code

```sh
claude mcp add --transport http lyra "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" --header "Authorization: Bearer $RETROSHARP_AI_MCP_TOKEN"
```

`claude mcp list` then shows `lyra` connected, and a session lists the game's tools
(`/mcp`), with `game_wait_event` and the resources (`game://state`, `game://world`, `game://prompts`,
`game://memory`).

## Add a console to Codex

```sh
codex mcp add lyra --url "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" --bearer-token-env-var RETROSHARP_AI_MCP_TOKEN
```

Codex reads the token from the variable each time it starts, so the shell that starts Codex needs it.
