# RetroSharp for Visual Studio Code

Language support for [RetroSharp](https://github.com/SuperJMN/RetroSharp), the C#-like language for Game Boy, NES,
Master System, Game Gear and Mega Drive games.

- Syntax highlighting, refined by the language server: types, functions, fields, constants and locals each get
  their own colour.
- Syntax errors as you type, and compiler errors and warnings for every target of the project when you save.
- Completion of names and members, and the parameters of the call being typed.
- Go to definition, find references and hover, across the project and the SDK library sources.
- Outline of the file (Ctrl+Shift+O) and symbol search across the workspace (Ctrl+T).
- Build tasks for every project in the workspace (Ctrl+Shift+B).
- F5 builds the game and runs it in your emulator.
- Installs and updates the RetroSharp CLI, and creates games from its templates.

The features other than highlighting come from the `retrosharp lsp` language server, which ships with the
RetroSharp CLI. See [Language server](https://github.com/SuperJMN/RetroSharp/blob/master/docs/LanguageServer.md)
for what it reports and how it resolves names.

## Requirements

The extension runs the RetroSharp CLI. When it cannot find one, **Install RetroSharp** (also the command
**RetroSharp: Install CLI**) installs it, showing what runs in the RetroSharp output:

- With the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) it runs
  `dotnet tool install --global RetroSharp.Tool`. The extension finds the tool in `~/.dotnet/tools` even before that
  folder is on `PATH`.
- Without .NET, on Linux and Windows, it downloads the standalone CLI of the latest RetroSharp release into the
  extension's storage (no administrator rights, `PATH` untouched), when that release can be downloaded publicly.
  Otherwise it points to the .NET download.

A CLI on `PATH` is used first. To use another build, set `retrosharp.server.path` to its executable; the extension never
replaces it.

The extension updates on its own, the CLI does not. When the installed CLI is too old to provide completion, signature
help or semantic highlighting, a warning names its version and what it lacks. **Update** (also **RetroSharp: Update
CLI**) updates a CLI installed by .NET's tool or by the extension; one installed another way is left to you.
Everything the CLI does provide keeps working meanwhile. **Don't Show Again** silences the warning for that CLI
version; the RetroSharp output always logs it.

**RetroSharp: New Game from Template** creates a game from one of the CLI's templates in a folder you pick and opens
it. The **Get started with RetroSharp** walkthrough goes through installing, creating, building and running.

## Building

Every RetroSharp project in the workspace gets a **build** task that builds all its targets, and one task per target
when it declares several. Ctrl+Shift+B lists them; **Configure Default Build Task** picks the one it runs without
asking. The build runs the configured CLI in the terminal, which shows where each ROM was written. Errors reach the
Problems panel through the language server.

A task can also be written in `.vscode/tasks.json`, for a standalone source or a single target:

```json
{
  "version": "2.0.0",
  "tasks": [
    {
      "type": "retrosharp",
      "project": "${workspaceFolder}/game.retrosharp.json",
      "target": "nes",
      "label": "build for NES",
      "group": { "kind": "build", "isDefault": true }
    }
  ]
}
```

## Running

F5 builds the project of the active file, or the workspace's only project, and opens the ROM in an emulator. When the
project declares several targets, it asks which one. The build's output appears in the Debug Console. There is no
stepping or breakpoints yet.

The emulator is, in order:

1. the command in `retrosharp.emulators.<target>`, with `${rom}` where the ROM goes (otherwise the ROM goes last);
2. the application your system opens the ROM with, as a double click would (`xdg-open`, `open` or `start`);
3. the first known emulator found on `PATH`.

With an emulator the extension starts, the session lasts while it runs and Stop closes it. A ROM the system opens ends
the session at once, since the system's application is not the extension's to follow. Known emulators:

| Target | Emulators tried |
| --- | --- |
| `gb` | `mgba-qt`, `mgba`, `sameboy`, `ares`, `mednafen` |
| `nes` | `mesen`, `fceux`, `nestopia`, `ares`, `mednafen` |
| `sms`, `gg` | `ares`, `mednafen`, `emulicious` |

To keep a run in `.vscode/launch.json`, add **RetroSharp: Run** from the configuration snippets:

```json
{
  "type": "retrosharp",
  "request": "launch",
  "name": "Run on NES",
  "project": "${workspaceFolder}/game.retrosharp.json",
  "target": "nes",
  "emulator": "mesen ${rom}"
}
```

`emulator` is optional and overrides the setting for that configuration.

## `.rcs` files

`.rcs` is the RetroSharp extension, so every `.rcs` file opens as RetroSharp, standalone files included.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `retrosharp.server.path` | `retrosharp` | The command that serves the language server, as a name on `PATH` or a path. |
| `retrosharp.defaultTargets` | `["gb", "nes"]` | The targets a source outside any project is checked for. |
| `retrosharp.trace.server` | `off` | Traces the language server messages in the RetroSharp output. |
| `retrosharp.emulators.gb`, `.nes`, `.sms`, `.gg` | empty | The command that runs a ROM of that target; empty finds a known emulator on `PATH`. |

**RetroSharp: Restart Language Server** restarts the server, for example after installing a new CLI.

## Icon

The [MIT license](LICENSE) covers the original RetroSharp icon. With Pillow
installed, run `python3 images/icon.py` from the extension directory to redraw it.
