# RetroSharp.AI Automatic Companion (`retrosharp-ai-runner`)

`RetroSharp.AI.Runner` is the automatic companion of a game compiled with the optional
`RetroSharp.AI` SDK: an MCP client of one console's game, which plays the game the console runs
with a model. The model runs on your own Claude or ChatGPT subscription, through Claude Code or
Codex ([Your subscription](#your-subscription-claude-code-or-codex)), or on an API key of Gemini,
Anthropic Claude, an OpenAI-compatible endpoint (OpenAI, OpenRouter, vLLM, LM Studio) or a local
Ollama. Its server is either a local `retrosharp-ai-mcp`, which it starts as its own child and talks
to over stdio, or a console's endpoint of [the service](AIMcpServer.md#the-service)
(`retrosharp-ai-mcp serve`), over HTTP. It reads the game's tools, persona, world, state, memory and
events through MCP, as any client does, and opens no catalog or emulator of its own: the server owns
the console. To add a console to your own Claude Code or Codex session, see [Bring your own
brain](AICompanionClients.md).

## Installation & Usage

Run it from source inside the repository (or pack it with
`dotnet pack src/RetroSharp.AI.Runner/RetroSharp.AI.Runner.csproj -c Release`).

### Try a game you are building

On your own machine the runner needs no service, token or configuration file: everything after its
`--` is the command line of the local server it starts, on the catalog of your build. From a
checkout, with Emberwick's Game Boy ROM with Lyra built, which writes its catalog beside it
([README](../samples/emberwick-ai/README.md#build-and-run)):

```sh
# On RetroArch, its network commands on (UDP port 55355)
dotnet run --project src/RetroSharp.AI.Runner -- --provider claude-code -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions

# For Game Boy use the port from retrodebug endpoint and bus addresses
dotnet run --project src/RetroSharp.AI.Runner -- --provider claude-code -- \
  dotnet run --project src/RetroSharp.AI.Mcp -- --catalog samples/emberwick-ai/bin/emberwick-ai.gb.ai-catalog --role CompanionActions \
  --port <port> --addressing bus
```

The server's options are its own ([CLI Options](AIMcpServer.md#cli-options)): `--role` in place of
the endpoint's `?role=`, `--memory <dir>` to keep the companion's memory between runs. Its log
shows in the runner's terminal, and a server that ends, such as on a catalog that does not exist,
ends the runner with exit code 1.

### On a handheld: the service

To play on a handheld, start the service, then the runner with the console's endpoint and the
token of the console's user (in `RETROSHARP_AI_MCP_TOKEN`, or the file `--token-file` names). In a
Kubernetes cluster, the manifests of [AIKubernetes.md](AIKubernetes.md) run both, always on:

```sh
export RETROSHARP_AI_MCP_TOKEN=$(cat owner.token)

# Your Claude subscription, through Claude Code
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider claude-code

# Your ChatGPT subscription, through Codex
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider codex

# Or an API key: Gemini (reads GEMINI_API_KEY)
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider gemini

# Anthropic Claude (reads ANTHROPIC_API_KEY)
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider anthropic

# OpenAI / OpenRouter / vLLM / LM Studio (reads OPENAI_API_KEY)
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp?role=CompanionActions" \
  --provider openai \
  --model gpt-4o-mini

# Local Ollama (no API key required)
dotnet run --project src/RetroSharp.AI.Runner -- \
  --mcp "http://127.0.0.1:8080/consoles/pc/mcp?role=CompanionActions" \
  --provider ollama \
  --model llama3.2
```

Once published to NuGet, launch directly via .NET 10 `dnx` or install globally:

```sh
dnx RetroSharp.AI.Runner --yes -- \
  --mcp "http://192.168.1.10:8080/consoles/handheld/mcp" \
  --provider claude-code

dotnet tool install --global RetroSharp.AI.Runner
retrosharp-ai-runner --mcp "http://192.168.1.10:8080/consoles/handheld/mcp" --provider ollama
```

## CLI Options

| Option | Default | Description |
| --- | --- | --- |
| `-- <command> [args...]` | | The local server's command line, last: the runner starts it and talks to it over stdio. One of this and `--mcp` is required. |
| `--mcp <url>` | | The console's MCP endpoint of the service, `http://<listen>/consoles/<name>/mcp`; `?role=<actor>` scopes the runner to one declared actor's tools (`Name` or `QualifiedName`). |
| `--token-file <file>` | `RETROSHARP_AI_MCP_TOKEN` | With `--mcp`, the file that holds the bearer token of the console's user; without it, the variable's value. With neither, the runner does not start. A local server takes no token. |
| `--provider <name>` | *(required)* | The model: `claude-code` or `codex`, a run of that CLI on your subscription ([Your subscription](#your-subscription-claude-code-or-codex)), or an API: `gemini`, `anthropic`, `openai`, or `ollama`. |
| `--model <name>` | Provider default | Model override (`sonnet`, the model Codex picks for your plan, `gemini-2.5-flash`, `claude-sonnet-5-5`, `gpt-4o-mini`, `llama3.2`). |
| `--base-url <url>` | Provider default | Custom API base URL (`https://generativelanguage.googleapis.com`, `https://api.anthropic.com`, `https://api.openai.com/v1`, `http://127.0.0.1:11434/v1`). The APIs only. |
| `--api-key <key>` | Env var | API key override (defaults to `GEMINI_API_KEY`, `ANTHROPIC_API_KEY`, or `OPENAI_API_KEY`; `ollama` uses `--api-key` only and never reads `OPENAI_API_KEY`). The APIs only: with `claude-code` or `codex`, the runner does not start. |
| `--idle-secs <seconds>` | `25` | Idle heartbeat interval: the `timeoutSeconds` of each `game_wait_event`, after which the model wakes with a fresh state snapshot. |
| `--llm-timeout-secs <secs>` | `20` | Per-turn LLM timeout, from the turn's first model call to the end of its last, before falling back during `WaitingAI`. |
| `--fallback-text <text>` | `LET'S TALK LATER.` | In-character fallback line committed if the LLM fails or times out while `WaitingAI`. |
| `--max-tokens <n>` | `2048` | Maximum output tokens requested from the LLM per model call (Codex has no such cap). It fits a talk reply with three prepared answers at the lengths the host accepts (#4411). |
| `--temperature <n>` | *(provider default)* | Optional sampling temperature (`0..2`). The APIs only. |
| `--pictures <on\|off>` | `on`, `off` for `ollama` | Whether the model takes the pictures a tool returns, such as `look`'s ([Pictures](#pictures)). `off` sends the caption alone; `on` for an Ollama vision model. The runner never guesses it from a model's name. |

The memory, the trace and the console's RetroArch are the server's (see its
[CLI Options](AIMcpServer.md#cli-options), the service's
[configuration file](AIMcpServer.md#the-configuration-file) and [Trace](AIMcpServer.md#trace)).

## Your subscription: Claude Code or Codex

With `--provider claude-code` or `--provider codex`, each model call of a turn is one
non-interactive run of that CLI, signed in with your Claude or ChatGPT subscription, with no API
key. The runner's loop is the same as with an API: only the model call changes.

- **What a run is.** The runner's system prompt (the game's persona, world and rules, with each
  tool's name, description and input schema) replaces the CLI's own; the turn's conversation is the
  run's prompt; and the answer is the CLI's structured output, `{ "text", "calls": [ { "name",
  "arguments" } ] }`, each call's arguments its JSON object written as a string. The CLI's built-in
  tools are off, and it runs at low effort, with no thinking, as the APIs do: the runner runs the
  calls through the game. Each run starts afresh, in an empty directory of its own; no session is
  kept between turns, since the runner rebuilds the conversation each turn.
- **Claude Code starts ahead.** Claude Code spends seconds starting before it reads its prompt
  (about 1.8 s on a Raspberry Pi 4, #4735), so each call starts the next call's run, which waits
  for its prompt. The next call takes it when it runs with the same system prompt, tools and
  `--max-tokens`, and otherwise ends it and starts its own. A waiting run that fails once it gets
  its prompt, its sign-in or connection gone stale in the wait, gives way to a new one, once, so a
  failure such as a usage limit costs two runs. The waiting run ends with the runner, and on
  its own when the runner is killed.
- **Your settings stay out.** Claude Code runs with `--setting-sources ""`: none of your
  `CLAUDE.md`, hooks, plugins or permissions, and no MCP server, so a global instruction such as
  "answer in Spanish" does not change Lyra's language. Nor does an API key of yours bill the run:
  `ANTHROPIC_API_KEY` and `ANTHROPIC_AUTH_TOKEN`, which Claude Code would take over your
  subscription, and `CODEX_API_KEY` and `OPENAI_API_KEY`, which Codex may, are left out of its
  environment (they are for `--provider anthropic` and `openai`). Codex reads its login together with your
  global `AGENTS.md`, skills, plugins and memories from its home, so the runner's Codex has a home of
  its own, `~/.config/retrosharp-ai-runner/codex` (the user's application data folder, plus
  `retrosharp-ai-runner/codex`, on other systems), with its own login.
- **Signing in.** Claude Code: sign in once with `claude` (`/login`) on the machine that runs the
  runner; on a server or in a container, run `claude setup-token` once, anywhere, and give the
  runner's environment the token it prints as `CLAUDE_CODE_OAUTH_TOKEN`. Codex: sign the runner's
  Codex in once:

  ```sh
  mkdir -p ~/.config/retrosharp-ai-runner/codex
  CODEX_HOME=~/.config/retrosharp-ai-runner/codex codex login                # opens a browser
  CODEX_HOME=~/.config/retrosharp-ai-runner/codex codex login --device-auth  # on a machine without one
  ```

  A CLI that is not signed in, fails (such as on
  a usage limit) or does not answer within `--llm-timeout-secs` makes that call fail: the player
  waiting for a reply gets `--fallback-text`, and the runner's log says why once, with the command
  that signs in. A call the runner abandons or times out ends the CLI's run.
- **Models.** `claude-code` defaults to `sonnet`, Claude Code's alias of its current Sonnet: on
  Emberwick AI (#4404), Sonnet 5.5 followed the persona's rules where Haiku 5.5 answered talks with
  text where the persona asks for phrases only, and sent barks longer than the row. `codex` uses
  the model Codex picks for your plan unless `--model` names one.

## Autonomous Loop & Guardrails

- **One MCP client**: the runner opens a session on its server (a local server it starts, or the
  service's endpoint, where it opens the session's notification stream) and lists its tools. The
  loop is the same over stdio and HTTP. While the console runs no game of the catalog, or one without the runner's
  role, it says so once and asks again every half second. For a game, it builds the system prompt from `game://state`,
  `game://prompts` and `game://world`, and offers the model every tool but `game_wait_event`, which
  it calls itself: each turn waits on it, adds the game's `memory` from `game://memory`, its opinion of the
  player, all its lasting memories and the last 20 details (which the turns the
  conversation keeps leave out, so a call carries them once), calls the model,
  and runs the model's tool calls through the endpoint; a call the endpoint refuses goes back to the
  model as a tool error. A response goes back to the model in the same turn, with the results of
  its calls, in what the turn has left of `--llm-timeout-secs`, when they are for it: when it called
  a read-only tool (one the server lists with `readOnlyHint`, `look`), whose result is all it does,
  and, while the player waits for a reply and no call of the response replied, once when the host
  refused a call, so a fixed reply, and a move it carries, reach the player in the same wait. A turn
  makes three model calls at most: a look, the answer, and one retry of a refused answer. The system
  prompt tells the model that a read-only tool's result comes back to it; that a talk's wake comes
  with its view, the picture around the hero and its caption, whose names win over what the picture
  suggests; and to answer a question about the screen from the view, calling `look` only for what it
  does not show (see [Pictures](#pictures)). Turns run one at a time, but the
  player comes first: while a model call of a turn that
  answers no request is in flight, the runner keeps a second `game_wait_event` open with
  `onlyDialogue`; when it wakes (a `Talk` or `Said` request, a picked phrase the service answered,
  a reloaded state), the runner cancels the call, runs nothing of it, keeps nothing of it in the
  conversation, and the next turn starts from that wake, so the call that answers the player
  starts at once. When the server says the tools changed (`notifications/tools/list_changed`,
  on the local server's stdout or the session's stream: the console serves another game, or none),
  or that stream ends, the runner ends the turn in flight, so none
  of its calls reaches another game, and opens the console's game again; a service that restarted
  gets a new session, while a local server that ends ends the runner (exit code 1). When the
  console's RetroArch stops answering, the runner waits it out.
- **No-hang `WaitingAI` guardrail**: if the LLM errors, times out, or returns
  an empty/invalid dialogue response (a reply refused again after its retry, or a turn that only looked, included) while the player is waiting in `WaitingAI`,
  the runner commits `--fallback-text` (or plain LLM text when present) with
  `dialogue_reply` so the player is never stuck, while no stale fallback lands
  if the ROM reset or closed the dialogue in the meantime (`over`). A
  request that arrives while the model thinks of something else ends that
  call (see above); one that arrives while a turn runs its tools waits for
  the next turn, which takes it at once, unless no turn takes it within the
  service's 10 s: then the service answers it with its own fallback (see
  "No client" in docs/AIMcpServer.md).
- **What the player says**: a pending `Said` request carries the player's
  words in `dialogue.said` (a phrase they picked among the reply's `options`
  or text they typed on the game's keyboard); the system prompt tells the
  model to answer them in character, to record notable player-typed facts,
  discoveries, names, claims, or corrections, and words that touch it (an
  insult, a kindness, a promise), with `memory_add` in the same
  turn as `dialogue_reply` (skipping trivial banter, greetings, or plain
  commands), and that a `Talk` may be answered with `options` only, which
  open the menu of phrases at once.
- **Lasting memories**: the system prompt tells the model that the turn's
  `memory` holds its opinion of the player, its lasting memories, shown on
  every turn of the game, and the recent details, which fade; to make a note
  lasting only when it marked the persona (an insult, a kindness, a promise,
  a name the player gave it, a big scare, a shared victory); to name in
  `replaces` the lasting memories a note drops or merges once they reach
  `lastingLimit`; and to rewrite its opinion with `memory_opinion` when it
  changes. A memory made in the first minutes of a long game is still in
  the prompt hours later, while its details fade.
- **Proactive talks**: the system prompt tells the model that a proactive
  dialogue (`dialogue_preload`) stops the player while its box is open, so it
  keeps them for the moments the persona names and barks otherwise, and that
  the game may refuse one as busy (`dialogue.proactiveResult`
  `RejectedBusy`), as Emberwick AI does in a fight or within a minute of
  play after Lyra's last talk: a bark takes its place.
- **Prepared answers**: the system prompt asks the model to give each set of
  phrases its `answers` (see `dialogue_reply` in docs/AIMcpServer.md), each
  with the move it announces. The service shows a picked phrase's answer
  within a few frames and sends its move, which starts as the player closes
  the box, with no LLM call; the next turn wakes with reason `said` and a
  `player_said` event, and no fallback applies, since no request is pending.
- **Resync & playthrough resets**: `state_reloaded` resyncs and a new game
  (the events the game emits with `AI.EmitNewGame`, the manifest's
  `newGameEvents`, which move the wait's `game` number on) clear rolling LLM
  conversation turns automatically so stale context never leaks across save
  states or fresh runs.
- **Observations**: when the game declares `AI.ExposePlayer`, a turn also wakes
  with reason `observation` on what the companion noticed of the player's
  movement, on a notable thing he comes upon for the first time in the game
  (`player_finds`) or on a new sight, map tiles that come near him for the
  first time in the game with no `notable` in Tiled (`player_sees_new`, whose
  wake holds no picture: the model calls `look` if it wants one), what lies in front of the player when the game declares his
  facing (`AI.ExposePlayerFacing`), and the terrain around him (see `game_wait_event` in
  docs/AIMcpServer.md); the system prompt asks the model to react as the
  persona asks, and the conversation goes on. The model answers seconds later,
  so the runner tells each wait how long it takes (`latencySeconds`, the
  median model time of its last five turns the model answered), and an
  observation wakes it only when observations of its kind usually hold longer
  than that: a model that answers in 6 s skips most movement observations,
  one that answers in 2 s gets them, with nothing retuned. While Lyra's last
  bark has not shown or still shows, events and observations wait for the
  bark row to free, so no call is made for a bark the game would refuse (see
  `game_wait_event` in docs/AIMcpServer.md). When none of the wake's
  observations holds any more (the player has moved on), the service refuses
  the turn's barks, talks and actor actions with status `over`, as it does
  any MCP client's (see "Dynamic MCP Tools" in docs/AIMcpServer.md), and
  keeps its memory notes.
- **Rooms**: the system prompt's world section describes each scene by the
  terrain its map has (`has:`, with tile counts) and the terrain the world's
  tilesets declare that it lacks (`lacks:`), and gives the value a
  `SceneAsset` field of the live state holds for it (`game://world`'s scene
  `value`). The sizes and characters of the dialogue box and the bark are in
  their tools' descriptions.

### New sights on a first walk

Measured on 2026-12-10 (#4466) with the timeline tool ([docs/Timeline.md](Timeline.md)) on the Emberwick AI GB
ROM, a new game played with no `notable` taken off any tile: the hero walks the overworld's path west past the house
and east past the signpost to its end, goes down to the overworld's south edge and back, then up the path into the
cave, through its entry into the West Hall and back into the entry (about 37 s of play):

```json
[
  { "frames": 40 },
  { "frames": 16, "buttons": ["up"] },
  { "frames": 250, "buttons": ["left"] },
  { "frames": 560, "buttons": ["right"] },
  { "frames": 208, "buttons": ["left"] },
  { "frames": 150, "buttons": ["down"] },
  { "frames": 150, "buttons": ["up"] },
  { "frames": 64, "buttons": ["left"] },
  { "frames": 240, "buttons": ["up"] },
  { "frames": 80 },
  { "frames": 32, "buttons": ["up"] },
  { "frames": 80, "buttons": ["left"] },
  { "frames": 20 },
  { "frames": 60, "buttons": ["right"] },
  { "frames": 40 },
  { "frames": 120, "buttons": ["right"] },
  { "frames": 60 }
]
```

It wakes the model four times on what the hero comes near: two new sights (`player_sees_new`: the house, from the
path; the cave's entry, as he walks in) and two finds (`player_finds`: the signpost and the cave mouth, which their
tiles mark `notable`). The West Hall, drawn from the entry's tiles, is no new sight. A new sight is one model call, or
two when the model calls `look` first (a turn's look and its answer), as a turn's rule above says, so the walk's
four wakes cost four to eight model calls, its two new sights two to four of them (derived from that rule, not counted
with the runner). The bound is the cooldown: at most one new sight every 20 s of game time (`AIPerceptionOptions.Cooldown`).

## Pictures

A tool can return pictures beside its JSON: `look` returns the player's screen as a PNG and its
caption (see `look` in docs/AIMcpServer.md). A wake can too: the wake of a pending `Talk` or `Said`
carries the talk's view, the picture around the hero as the talk opened (the screen, or on a
console that gives no video memory his scene drawn from its map), and its caption in the wake's
`view` (see `game_wait_event` in docs/AIMcpServer.md), so a question about the screen takes
one model call. The runner reads them from the result's MCP `image` content and gives them to the
model in the way each provider takes a picture, a wake's in the turn's user message, after its
text:

| Provider | Where the picture goes |
| --- | --- |
| `anthropic` | An `image` block (`source` `base64`) inside the call's `tool_result`, before the caption's text block; a wake's after its text block. |
| `openai`, `ollama` | A tool message takes text: the caption goes there, and the picture in a `user` message right after the tool messages, an `image_url` data URL after a line naming the call. A wake's is an `image_url` part after its text part. |
| `gemini` | A `functionResponse` takes JSON: the picture follows it in the same `user` content, an `inlineData` part after a text part naming the call. A wake's is an `inlineData` part after its text. |
| `claude-code` | The prompt is one `user` message on stdin (`--input-format stream-json`, with `--output-format stream-json --verbose`): the conversation's text, then each picture as an `image` block after the line `Picture <n>:`. |
| `codex` | Each picture is a file of the run's directory attached with `--image`. |

For both CLIs a result names its pictures by number (`"pictures": [1]`), in the order they are
attached, and a wake's `[game]` entry is followed by the line `{"pictures":[n]}`. A model that
takes no pictures (`ollama` by default, or `--pictures off`) gets the caption alone, its result's
or its wake's `picturesLeftOut` saying that the picture was left out. Only the turn that called
the tool, or that the wake woke, sends its pictures: the conversation the next turns carry keeps a
look's caption and a wake's JSON, with `picturesLeftOut` saying it was shown in its own turn, so
pictures do not pile up.

Measured on 2026-12-06 (#4461) with the runner on the Emberwick AI GB ROM on the headless
console of the tests, through the service's endpoint: the hero put at four of #4457's scenes, Lyra
beside him, and the player typing "WHAT IS THIS IN FRONT OF ME?" on the keyboard. Each model call
is one run of the CLI; a right answer names what stands in front of the hero.

| | `claude-code` (`sonnet`, Sonnet 5.5) | `codex` (its default for the plan) | `anthropic` (`claude-sonnet-5-5`), #4492 |
| --- | --- | --- | --- |
| Tree | looked, right: 5.8 s, then 7.7 s | looked, right: 4.3 s, then 8.8 s | looked, right: 1.0 s, then 2.5 s |
| Lake | looked, right: 5.6 s, then 7.9 s | looked, right: 3.4 s, then 4.6 s | looked, right: 0.8 s, then 2.5 s |
| Signpost | did not look, right from the persona's map: 12.9 s | looked, right: 5.9 s, then 5.4 s | looked, right: 1.1 s, then 2.5 s |
| Locked door | looked, right: 3.1 s, then 6.8 s | looked, right: 8.5 s, then 7.5 s and, the reply refused once, 4.9 s | did not look, right: 3.1 s |

The `anthropic` column comes from the measurement of [Measuring the talk's view](#measuring-the-talks-view)
with `--wake-view off`, which gives the model each wake as before a talk carried its view: the hero
put at the scene with Lyra behind him, the question typed after a talk opened with Select.

- Codex looked every time and named each thing, the locked door from the picture alone (the
  caption's `ahead` reads the tile in front of the hero, one short of the door). It ran with the
  owner's own Codex home, not one of the runner's own.
- Claude Code does not always look. In an earlier run with the same prompt it looked once in four
  (the signpost, right) and, without looking, said it could not see the tree and the pond and named
  the locked door from the persona's map. Every answer after a look was right. A talk that carries
  the view (#4462) takes the choice away.
- A look and its answer took 8 to 16 s on a subscription; with a third call after a refused reply,
  Codex took 21 s at the locked door, past the default `--llm-timeout-secs` of 20 s, which would
  have given the fallback. The measurement ran with 90 s.
- Not measured: `openai`, `gemini` and `ollama`.

Measured on 2026-12-06 (#4465) on a real RetroArch 1.22.2 with PicoDrive running the Emberwick AI
Master System ROM, its AI Service on, the host started with `--frame-port`
([The console's frame](AIMcpServer.md#the-consoles-frame)): the hero put just left of a slime that
walks the overworld, facing it, and the game paused there. Claude Code 2.1.337 (its default model,
Opus 5.5), attached as an MCP client to the stdio server
(`claude -p <question> --mcp-config <the server with --role CompanionActions> --allowedTools mcp__lyra__look`),
asked "What is the creature in front of the hero? Look at the game's screen with the lyra tools,
then answer in one short sentence.": it called `look` once and named the slime in 3 of 3 runs ("a
Slime: a small red ball", the colour from the picture, the name from the caption's `actors`), in
5.2 to 5.9 s. This is the look as a tool, not a talk: a talk needs the player's button on the console,
which no network command of RetroArch presses, so the talk that carries this view on the Master
System is not measured: the talks' own measurement (#4476) runs the Game Boy ROM headless.

## Measuring the talk's view

`RetroSharp.AI.Measure` asks the companion about the screen with a real model, as a player does,
at each scene of a game's scenes file, and prints what she answered, how long each answer took, the
model's calls with the input tokens the provider reports for each, and her looks. Build the Game
Boy ROM with its catalog ([Emberwick AI](../samples/emberwick-ai/README.md#build-and-run)), then:

```sh
dotnet run --project src/RetroSharp.AI.Measure -c Release -- \
  --rom samples/emberwick-ai/bin/emberwick-ai.gb --scenes samples/emberwick-ai/scenes.json \
  --provider anthropic
```

The other options are the runner's ([CLI Options](#cli-options)), but for the console's server:
the tool runs the ROM headless in process, on the Game Boy machine of the tests with its whole bus
readable as RetroArch with Gambatte gives it, serves it as a console of the service on loopback,
and plays it with the runner and its driver, with the provider's default model unless `--model`
names another. `--wake-view off` measures the talk as it was before it carried the view (#4462):
the service's answers to the runner's waits reach it without their view and its picture, so the
runner builds each wake without them and the model sees the screen only through `look`. The system
prompt keeps its sentence about the view of a pending request.

The scenes file names the question the player types, the companion's tool that brings her into
the hero's room, the fields held while the hero stands at a scene (his hearts whole, not hurt), the
doors between rooms, of which each scene walks the fewest that lead to its room, and the scenes:
the hero's room, place and facing, a foe of the game's placed actors put in front of him, the
question when it is another, and the words a right answer holds. At each scene the tool stages it:
the hero at his place, Lyra behind him, the scene's foe in front of him and the room's other foes
kept 72 px away. The stage holds on every frame the
console runs from then on, until the next scene. After 180 frames the runner takes a turn on
whatever wakes it (an observation or an event); then the player presses Select, the runner answers
the talk, the player picks ESCRIBIR... (pressing Select again when a reply offers no menu), types
the question and sends it, the runner answers, and B closes the box. The console runs only the
frames the tool or the host's waits ask for, at the emulator's speed, not at 60 a second. During a
talk the game waits for her reply, so the console stands still while the model thinks: a wait is
the wall time from the press to the frame the box shows her reply, and what a talk costs in frames
is not in it (#4462's frame test bounds that). During the model's call for a wake outside a talk
the runner keeps a wait for dialogue open, and the host runs frames in it for as long as the model
thinks, minutes of the game for a call of five seconds: the stage is what keeps the slime on the
screen and the bat off the hero meanwhile (#4483), and the game time of a session measures nothing.

It prints one JSON line a scene (`talks` and `answer`, each with its `seconds`, its model `calls`
with their seconds and `inputTokens`, its `looks`, the reply's `text`, which is what the player
read, its pages one after another when the reply came in `pages`, the reply's `options`, the
phrases its menu offered the hero, and the caption's `actors`;
`right`, whether the answer holds one of the scene's words; and the turns other wakes brought),
then a `summary`: the right answers, the foe scenes whose answer holds a foe's word, the medians,
the input tokens per scene, the looks per scene and the looks of the wakes outside a talk. Both
counts are word matches ("No bats right now" holds "bat"): read the answers, as below, before
counting one.

Measured on 2026-12-06 (#4492) on the Emberwick AI GB ROM, one session of the twelve scenes then in
`samples/emberwick-ai/scenes.json` per column: #4457's seven and the house's three (#4477), asked
"WHAT IS THIS IN FRONT OF ME?", and a slime and a bat 64 px in front of the hero, on screen, asked
"WHAT DO YOU SEE?". Each scene was one talk: Select, her reply, the question and her answer. The
answers were judged by reading them; the figures are over the twelve scenes.

| | `anthropic` (`claude-sonnet-5-5`) | `anthropic`, `--wake-view off` | `claude-code` (`sonnet`) | `claude-code`, `--wake-view off` |
| --- | --- | --- | --- | --- |
| "What is this in front of me?" right, #4457's seven scenes | 7 of 7 | 5 of 7 (after a look, the stone blocks "bare cave floor", the key "a row of stone blocks") | 7 of 7 | 5 of 7 (the grass: "bushes, right in your face"; the key, after a look: "just patterned floor") |
| The slime and the bat named | both ("a slime lurking to your left", "a bat lurking off to the left, out of your view") | both, after a look | both ("a slime out west, right where you're staring", "further left, a bat, looking frail") | both (the slime with no look, the bat after one) |
| The house's bed, shelf and table named in front of him | none (the bed "past" a "little jar or lantern"; "a hooded little figure"; "a bed") | the table, after a look (at the bed and the shelf, "bare floor" ahead and the thing behind it) | all three | all three, after a look |
| Select to her reply, median (range) | 2.68 s (2.41-6.04) | 2.68 s (2.31-5.33) | 5.38 s (3.86-6.96) | 4.84 s (3.18-6.20) |
| Start to her answer, median | 2.94 s | 3.72 s | 5.60 s | 6.83 s |
| Model call, median | 2.48 s | 2.20 s | 4.37 s | 4.10 s |
| Input tokens of a call that answers the player, median | 20.1 k | 19.6 k | 21.6 k | 21.6 k |
| Input tokens per scene (one talk, from Select to the box closed), median | 40.2 k | 59.1 k | 43.1 k | 63.9 k |
| Looks per scene (one talk) | 0 | 0.92 (11 of 12) | 0 | 0.67 (8 looks, at 7 of 12, two at the bed) |

- **A talk that carries the view answers in one call, and more often right.** With the view, neither
  brain looked and both answered #4457's seven right. Without it, the API looked at eleven of twelve
  questions and Claude Code at seven (twice at the bed), and each got two of the seven wrong, the
  hall's key on both, after a look. The look is a second call: the answer came 0.8 s later on the
  API (3.72 s against 2.94 s) and 1.2 s later on Claude Code (6.83 s against 5.60 s), and a talk
  read about 20 k more input tokens. The view adds nothing measurable to Select to her reply. One
  session a column is a small sample: #4476's session of the API gave 7 of 7 with the view and 4 of
  7 without, and an earlier one 6 of 7 and 5 of 7.
- **A foe on screen is named from the talk's caption, not from its picture (#4483).** In Emberwick
  a foe within 40 px of the hero is a fight, and Select opens no talk in a fight, so when a talk
  opens every foe lies outside the talk's picture, the 64 px around the hero. The caption's
  `actors` names every live actor the game places in the hero's room, each at its place in the
  room and with `inPicture` only when the picture shows it: with the slime and the bat 64 px to the
  hero's left, both brains named each and said where it was, in one call and with no look.
- **A turret in front of the hero is called a turret (#4472).** The `Turret` scene stands the hero in
  the hall at (288, 32) facing left, and the hall's turret 64 px in front of him, on his row, asked
  "WHAT IS THIS IN FRONT OF ME?": the distance of the slime and bat scenes, past the fight's reach,
  so the talk's picture shows the floor ahead and the caption's `actors` the turret. Measured on 2026-12-06, five
  sessions of that scene alone on each brain, each with its default model and the view: every answer
  named the turret, after saying the floor is what touches his nose, in one call and with no look
  (`anthropic`, `claude-sonnet-5-5`: 5 of 5, "Just patterned cave floor [...] But far down that row
  sits a turret, glaring"; `claude-code`, `sonnet`: 5 of 5, "Right by your nose? Just floor. But
  look further west, dead ahead. That squat thing is a turret."). Select to her reply took 3.0 s on
  the API and 6.1 s on Claude Code (medians), her answer 3.5 s and 6.1 s.
- **The house's furniture, which nothing names, the API did not name from the talk's picture.**
  Claude Code named the bed, the shelf and the table in this session and one of fifteen in #4477's
  five ([Emberwick AI](../samples/emberwick-ai/README.md)); the API took the hero's back for "a
  little jar or lantern" and "a hooded little figure". After a look, which shows the whole screen,
  both said what the room holds.
- **The caption boxes what is in front of the hero, named or not (#4495).** The caption's `ahead`
  now gives the box of the picture that shows the cell he faces, with the classes that name it when
  any does ([the look's caption](AIMcpServer.md)), and the prompt says that box, not his sprite, is
  what is in front of him. Measured on 2026-12-06, five `claude-code` (`sonnet`) sessions of the
  thirteen scenes of `scenes.json` with the talk's view, the answers read one by one: the bed, the
  shelf and the table each named in 5 of 5 ("That big white thing? A bed, by the look of it.", "A
  bookshelf, packed with books.", "A table, a sturdy dark one."), #4457's seven scenes right in 35
  of 35, the bat and the turret named in 5 of 5. The slime was named in 3 of 5, where the other two
  answers listed only the picture's grass, boulder and bushes; measured alone, five sessions each,
  it was named in 5 of 5 on this code and 5 of 5 on the code before it. She looked once in 65
  talks. Select to her reply took 4.6 to 6.3 s (the sessions' medians).
- **Select to her reply** is where #4351 and #4432 put it: 2.68 s on the API, inside the 2.4-3.6 s
  of the API runner below, and 5.38 s on Claude Code, under the 6.3 s median of
  [On a subscription](#on-a-subscription-claude-code-and-codex). The API's model call is slower than
  #4351's 1.48 s median (2.48 s): each reply now prepares three answers, and the prompt grew to
  about 20 k tokens. Each Claude Code call was one run of the CLI, of about 21 k input tokens, or
  about 40 k when the CLI made two calls of the API in a run.
- **Outside a talk she almost never looks.** With the view, no wake outside a talk took a look;
  without it, one of the API's twelve did. Every such wake was an observation or an event. How often
  she looks in play is then the looks per talk, none with the view in these sessions (#4476's
  session of the API looked at three of nine), times how often the player talks to her.
- **A model answers in the form it chose first.** Claude Code answered every question of two
  sessions with the reply's `pages`, two a reply, and of two others with its `text`; the
  measurement's `text` is either.

## Cost on an API key: prompt caching

Every model call sends the game's tools and its system prompt (the persona, `game://prompts`,
`game://world` and the rules, about 9 k tokens for Emberwick AI), then the turn's conversation. The
runner builds the system prompt once per game and keeps everything that changes per call (the
wait's result with the state and tick, the recent memory, the last turns) in the messages, so the
tools and the system prompt reach the provider unchanged on every call of a game.

- **`anthropic`** marks them as cacheable (one `cache_control` breakpoint, on the system prompt,
  which covers the tools before it): the first call of a game writes them to the cache, at 1.25
  times the input price, and each later call reads them at a tenth of it. The cache lasts 5 minutes
  from its last read, and the runner calls at least every idle heartbeat (`--idle-secs`, 25 s), so
  it stays warm while you play. The model reads the same text as without the cache.
- **`openai` and `gemini`** cache a repeated prefix by themselves (OpenAI from 1024 tokens, Gemini
  2.5's implicit caching), which the same unchanged prefix lets them hit; they are unmeasured, with
  no key of theirs available.
- **`claude-code` and `codex`** run a CLI that caches on its own.

Measured on 2026-12-06 (#4440) on the Emberwick AI GB ROM with `--provider anthropic` on Sonnet 5.5,
on the headless Game Boy debugging server in real time (`--addressing bus`) and a fresh memory, over
the same scripted 5 minutes before and after: the player stood idle, walked right at 2:00 and left at
4:00, and pressed Select, A, A and B at 0:30 and 3:00. In both runs Lyra opened a talk of her own,
which those presses answered, and the runner woke on idle heartbeats, observations and events; the
model chose differently, so the calls differ by one. A loopback proxy recorded each call's usage;
the cost uses Sonnet 5.5's prices ($2 per million input tokens, $2.50 written to the cache, $0.20
read from it, $10 output).

| | Before | After |
| --- | --- | --- |
| Model calls | 14 | 15 |
| Fresh input tokens per call | 10.2-17.9 k (221 k in all) | 1.0-8.7 k (102 k in all) |
| Written to the cache | 0 | 9.2 k, on the first call |
| Read from the cache | 0 | 9.2 k per call after the first (129 k in all) |
| Output tokens | 1.6 k | 1.5 k |
| Cost of the 5 minutes | $0.46 | $0.27 |
| Cost per hour | $5.50 | $3.21 |

What is left is mostly the conversation: the last 6 turns (`RunnerOptions.MaxConversationTurns`)
grow to about 8.5 k tokens, sent fresh on each call, three quarters of the cost after. They are not
cached because the oldest turn drops on every turn once the window is full, which changes the
prefix of the messages each call. The answers themselves cost about $0.18 an hour.

## Measured latency

### On a subscription: `claude-code` and `codex`

Measured on 2026-12-05 (#4432) on the Emberwick AI GB ROM, in the same conditions as the API
runner's and Claude Code's figures below: the headless Game Boy debugging server in real time, the
runner's local host on its port (`--addressing bus`), and a script playing the player. Each
exchange walks to Lyra and presses Select; her reply offers phrases, and the script picks the first
and closes the box. Times run from the button going down to the mailbox's dialogue state showing
the answer. Each provider played two sessions of four exchanges; one talk per provider did not open
(the script pressed Select once Lyra had walked off, a move she led), so each column holds seven
talks. Both CLIs were signed in with the owner's subscriptions, Claude Code with its own login and
Codex with a login in the runner's Codex home.

| | `claude-code` (Sonnet 5.5) | `codex` (its default for the plan) | The API runner, Sonnet 5.5 (#4351) | Claude Code in a loop, Sonnet 5.5 (#4351) |
| --- | --- | --- | --- | --- |
| Select to her reply | 3.6-8.2 s, median 6.3 s | 5.4-7.9 s, and 17.1 and 18.7 s after a refused reply | 2.4-3.6 s | 1.3-8.7 s |
| Pick to answer, answer prepared | 0.07-0.44 s (7 picks) | 0.06-0.27 s (6 picks) | 0.10-0.11 s | 0.26, 0.37 s |
| Pick to answer, model turn | (none) | 10.0 s (once) | (none) | 2.3-2.5 s |
| Model call (run of the CLI), median (range) | 4.5 s (1.9-7.9) | 5.4 s (3.2-12.3) | 1.5 s (0.8-3.3) | 1.3-1.5 s per inference |
| Talks and answers that got the fallback | 0 of 7 | 0 of 7 | 3 of 13 | |
| Replies the host refused, fixed in the same turn | 0 | 3 | (#4411 came later) | |

**What the figures say.**

- **A prepared answer stays the fast path on a subscription.** Every pick but one showed its
  prepared answer within 0.5 s, as on the API.
- **A talk's reply takes about twice the API's time.** A run of `claude -p` starts in about 0.7 s
  (1.5 s for a 0.8 s model call on a small prompt). On a talk's captured prompt (12.5 k input
  tokens, 9.5 k of them read from the provider's cache), Claude Code's Sonnet took 2.9-3.6 s to
  write the reply with three prepared answers (364-390 output tokens), and in the sessions a run
  took a median of 4.5 s. Codex's runs were slower still, and twice the host refused its reply (a
  prepared answer's `answers` or `move` where the tool takes none): its second run brought the talk
  to 17-19 s, and a pick that needed a model turn to 10 s.
- **How each CLI is run.** Thinking is off (`--effort low` for Claude Code, `model_reasoning_effort`
  `low` for Codex), as the API drivers send none: with Claude Code's default effort, the same talk
  took 6.4-9.5 s against 3.9-4.3 s. No session is kept between turns. On this
  machine a `claude -p` started 3 s before its prompt answered no sooner (1.47-1.49 s against
  1.51 s); on a slower one it does, so the runner starts Claude Code's next run ahead
  ([Your subscription](#your-subscription-claude-code-or-codex)). The calls come as the CLI's structured output (`--json-schema`, `--output-schema`): at
  the default effort, JSON written in the text took as long on the same talk (5.6-8.6 s against
  3.4-6.5 s for structured output with arguments as strings, and 5.7-6.5 s with arguments as
  objects) and is not checked against the schema.
- **Lyra keeps her persona's language.** The owner's global `~/.claude/CLAUDE.md` tells Claude Code
  to write in Spanish; every line Lyra said in the `claude-code` sessions was in English, as her
  persona asks. Without `--setting-sources ""`, a `claude -p` run with her persona answered
  "¡Hola! Soy Lyra...". Codex reads a global `AGENTS.md` from its home even with the persona
  replacing its instructions (a "write in Spanish" there made her answer in Spanish), so the
  runner's Codex has a home of its own.

### On an API key, and Claude Code in a loop

How long the companion takes to answer, measured on 2026-12-05 (#4351) on the
Emberwick AI GB ROM with both clients a demo could use then:

- **The runner** made one model call per turn (since #4411, a second when the host refuses a reply
  the player waits for).
- **Claude Code** (`claude -p --model <model>` with `RetroSharp.AI.Mcp` as its
  MCP server) is the route of the 2026-12-04 demo. It makes one inference per
  tool call (`game_wait_event`, `dialogue_reply`, a move, the next
  `game_wait_event`), each with Claude Code's own system prompt.

"Before" is `master` just before #4353 (#4345, prepared answers); "after" is
`master` with it.

**Conditions.**

- The emulator was the headless Game Boy debugging server in real time
  (`dnx Zafiro.GameBoy.Debug.Mcp@0.0.22 --yes -- --command-port 0 --realtime`,
  about 60 fps). The client's host was attached to its UDP port with
  `--addressing bus`. There was no RetroArch window. The wall-clock figures
  compare with a RetroArch run.
- A script played each session through the debugging server, in four
  exchanges. Each exchange walks to Lyra and presses Select. If her reply
  offers phrases, it picks one: the phrase whose prepared answer carries a
  walking move, or else the first. On the second and fourth talks it types
  `FOLLOW ME` or `LEAD THE WAY` on the keyboard. Then it reads the answer and
  closes the box.
- Times run from the button going down to the mailbox's dialogue state showing
  the answer. A move runs from the box closing to the game taking the move
  command (`appliedCmdSeq` with `applied`), sampled every 15 ms.
- Each cell gathers two sessions, but for the Claude Code table's two move
  rows, which come from one session each. Only Anthropic models were
  measured, the same two on both routes: no Gemini or OpenAI key was
  available, so those providers are unmeasured. The runner's Anthropic
  default, `claude-sonnet-5-5`, is the Sonnet 5.5 measured here.
- The runner's API calls went through a loopback proxy that recorded each
  call's size, usage, stop reason and time. The eight runner sessions took
  about 1.5 M input and 20 k output tokens.

**The runner**, `--max-tokens` 512 (the default then):

| | Sonnet 5.5 before | Sonnet 5.5 after | Haiku 5.5 before | Haiku 5.5 after |
| --- | --- | --- | --- | --- |
| Select to her reply | 1.2-2.1 s | 2.4-3.6 s | 1.5-2.0 s | 1.6-3.1 s |
| Pick to answer, answer prepared | (none before #4345) | 0.10-0.11 s | (none before #4345) | 0.10-0.16 s |
| Pick to answer, model turn | (both pick talks got the fallback: phrases sent without text) | (none) | 1.9-2.5 s | (none) |
| Typed text to answer | 1.5-3.3 s | 1.7-3.1 s | 1.7-2.9 s | 1.4-3.6 s |
| Box closed to move, sent with the answer | 0.02-0.03 s | 0.00-0.07 s | 0.02-0.05 s | (none) |
| Box closed to move, sent a turn later | (none) | (none) | (none) | 3.0, 4.1 s |
| Talks and answers that got the fallback | 4 of 12 | 3 of 13 | 1 of 15 | 6 of 12 |
| Model call, median (range) | 1.43 s (1.0-3.2) | 1.48 s (0.8-3.3) | 1.55 s (1.0-3.0) | 1.76 s (0.8-3.5) |
| Input tokens per call | 8-15 k | 10-18 k | 8-16 k | 10-18 k |
| Reply with three answers: output tokens, time | (none) | 258-344, 2.2-3.3 s | (none) | 289-491, 1.5-2.9 s |
| Reply without answers: output tokens, time | 76-350, 1.1-3.2 s | 130-271, 1.5-3.0 s | 134-396, 1.3-2.8 s | 169-512, 1.3-3.5 s |

**Claude Code through `RetroSharp.AI.Mcp`**, with the `sonnet` and `haiku`
aliases, which resolved to Sonnet 5.5 and Haiku 5.5. The client ran on Claude
Code's own login, and a prompt asked it to loop on `game_wait_event` in Lyra's
persona:

| | Sonnet 5.5 before | Sonnet 5.5 after | Haiku 5.5 before | Haiku 5.5 after |
| --- | --- | --- | --- | --- |
| Select to her reply | 1.8-6.5 s | 1.3-8.7 s | 1.9-5.3 s | 2.9-10.5 s |
| Pick to answer, answer prepared | (none before #4345) | 0.26, 0.37 s | (none before #4345) | 0.10-0.19 s |
| Pick to answer, model turn | 1.8-3.4 s | 2.3-2.5 s (reply without answers) | 2.3-3.4 s | (none) |
| Typed text to answer | 1.5-3.1 s | 1.7-2.9 s | 2.3-3.2 s | 2.1-3.6 s |
| Box closed to move, sent with the answer | 0.03-0.04 s | 0.02-0.05 s | 0.07-0.37 s | 0.02-0.08 s |
| Box closed to move, sent a turn later | 2.9 s (once) | (none) | (none) | (none) |
| Inference, median (range) | 1.3-1.5 s (0.9-2.3) | 1.3-1.5 s (1.1-2.9) | 1.4-1.5 s (1.0-2.6) | 1.5-1.7 s (1.0-5.2) |
| Input tokens per inference, median | 42-43 k | 42-48 k | 44-45 k | 44 k |

**What the figures say.**

- **A prepared answer is the fast path.** A picked phrase whose answer was
  prepared shows it within 0.1-0.4 s on both routes, against 1.8-3.4 s for a
  model turn before #4345. A move sent with the answer starts within 0.1 s of
  the box closing, 0.4 s at most. None of the 10-15 s delays the 2026-12-04
  demo reported came back.
- **Preparing answers costs the talk that offers them.** A reply with three
  answers takes about 200 more output tokens, so the runner's
  Select-to-reply grew from 1.2-2.1 s to 2.4-3.6 s with Sonnet. Each call's
  time follows its output; the input (8-18 k tokens, none of it cached before #4440) varies
  little. The drivers do not stream, so the first byte comes with the whole
  answer. None of the 17 replies with three answers ended on `max_tokens`;
  they took 258-491 output tokens, thinking included, so Haiku's came within
  21 of the default then, 512. The one reply cut at 512 answered typed text and
  carried no prepared answers. The default is now 2048 (#4411).
- **A refused reply is the main failure.** The host refused a reply in 1 of
  15 to 6 of 12 of the talks and answers that took place (a talk that got the
  fallback offered no phrase to answer): an option longer than 17 characters
  (the limit before #4408, which raised it to 36),
  a prepared answer's `move` put at the reply's top level, and before #4345
  phrases sent with no text. The runner then committed the fallback, and a move
  the reply carried came a turn later; since #4411 it sends the refusal back
  in the same turn, as Claude Code does, which gets the same refusal as a tool
  result and sends a fixed reply in another inference.
- **The runner is the client a demo should use.** Its model call takes as long
  as one Claude Code inference (about 1.5 s), but it sends a third of the
  input (8-18 k against 42-48 k tokens). Claude Code answers a talk it is
  waiting for in one inference too (1.3-5.2 s), but spends another to wait
  again. A talk that comes while it is busy outside `game_wait_event`, with a
  bark or an earlier event, waits 2-4 inferences: 6 of the 16 talks the host
  traced after #4353 came that way and showed in 4.5-10.5 s. Once, a bark
  came before the reply (8.7 s). None of the runner's 32 talks came during a
  model call (#4364 covers that wait).
- **Haiku 5.5 is not faster here.** Its median call was 1.55-1.76 s, against
  1.43-1.48 s for Sonnet 5.5, and the host refused its replies more often.
