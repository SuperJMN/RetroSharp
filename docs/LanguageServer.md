# Language server, VS Code extension and Claude Code plugin

`retrosharp lsp` serves the [Language Server Protocol](https://microsoft.github.io/language-server-protocol/)
over standard input and output. The RetroSharp extension for Visual Studio Code
and the `retrosharp-lsp` Claude Code plugin in this repository start it for
RetroSharp `.rcs` sources. The editor, or Claude, then shows compiler diagnostics
and navigates the code by symbol instead of by text search, and the editor
completes names as they are typed and colours each name by what it declares. Any LSP client can
start the same server. The server reports compile-time diagnostics; to play and
debug the running game, use `retrodebug` as described by
`retrosharp guide debug` ([source](RuntimeDebugging.md)).

## Visual Studio Code

The extension in `tools/vscode/retrosharp` adds highlighting and starts
`retrosharp lsp` from the installed CLI, so the CLI must be on `PATH` (see
[Getting started](GettingStarted.md#install-retrosharp)) or named by the
`retrosharp.server.path` setting. Install it from the Extensions view (search
for RetroSharp) once it is published to the Visual Studio Marketplace and Open
VSX, or from the `.vsix` attached to a
[RetroSharp release](https://github.com/SuperJMN/RetroSharp/releases) with
`code --install-extension retrosharp-<version>.vsix`. To build it from a
checkout:

```sh
cd tools/vscode/retrosharp
npm ci
npm run package                                # writes retrosharp.vsix
code --install-extension retrosharp.vsix
```

The extension also offers a build task for each project in the workspace and
for each of its targets (Ctrl+Shift+B), running the same CLI, and F5 builds the
game for a target and runs the ROM in the emulator of the
`retrosharp.emulators.<target>` setting, the application the system associates
with the ROM, or a known emulator on `PATH`. When no CLI is found, the extension
offers to install one with `dotnet tool install --global RetroSharp.Tool`, and it
updates a CLI it or .NET's tool installed.

The extension checks that the server announces completion, signature help and
semantic tokens, and warns when an older CLI lacks them. The server reports the
CLI version in `serverInfo` for that warning.

Every `.rcs` file opens as RetroSharp, standalone files included. The extension's
[README](../tools/vscode/retrosharp/README.md) lists its settings.

To change the extension, run its tests from the same folder:

```sh
npm test                    # unit tests and highlighting tests
npm run test:integration    # starts VS Code on test/fixtures with the retrosharp on PATH
```

### Publishing the extension

An extension version is the version of the RetroSharp release it was built
from, so it names the CLI it was tested with. Fleet publishes the release but
does not build the extension; a maintainer publishes it afterwards from any
checkout:

```sh
export VSCE_PAT=...    # Visual Studio Marketplace token of the SuperJMN publisher
export OVSX_PAT=...    # Open VSX token of the SuperJMN namespace
tools/vscode/retrosharp/publish.sh 0.0.780
```

The script checks out the tag `v0.0.780` in a temporary worktree, runs the unit
and highlighting tests, packages `retrosharp-0.0.780.vsix`, attaches it to the
GitHub release, and publishes it to each marketplace whose token is set,
skipping a version already there. The `## Unreleased` section of
`CHANGELOG.md` becomes the version's section inside the package; rename it in
the repository afterwards. `--package-only` only writes the `.vsix` next to the
script. Fleet deletes and recreates a release when it deploys the same version
again, which drops the attached `.vsix`; running the script again restores it.
The icon is drawn by `images/icon.py`.

Highlighting tests in `test/grammar` pair source lines with the scopes expected
under them, in the
[textmate-grammar-test](https://github.com/serkonda7/textmate-grammar-test)
format. A syntax change in `RetroSharp.g4` that adds keywords or literal forms
belongs in `syntaxes/retrosharp.tmLanguage.json` and its tests too.

## Claude Code

The plugin starts the `retrosharp` command, so the CLI must be on `PATH` (see
[Getting started](GettingStarted.md#install-retrosharp) or the
[standalone CLI](StandaloneCli.md)). Then, inside Claude Code:

```text
/plugin marketplace add SuperJMN/RetroSharp
/plugin install retrosharp-lsp@retrosharp
```

From a local checkout, `/plugin marketplace add ./path/to/RetroSharp` registers
the same marketplace. To try a change to the plugin without installing it, run
`claude --plugin-dir tools/claude/retrosharp-lsp`.

To use a development build of the CLI, put that build first on `PATH` as
`retrosharp`, for example by linking
`src/RetroSharp.Cli/bin/Release/net10.0/RetroSharp.Cli` as `~/.local/bin/retrosharp`.
Update and rebuild it after a merge that changes the compiler or Portable2D,
then restart the server (in Claude Code, a new session): a running server keeps
the binary it started with, while its checks start the binary on disk, so until
then navigation and diagnostics can come from different builds.

## What the server reports

**Syntax errors** come from parsing each file on its own, so they carry the
exact position of the offending token. They are published as soon as a file
opens or changes.

**Compiler errors and warnings** need the whole program. When every file of the
program parses, the server runs `retrosharp check --json --no-restore` in a child
process. Running it in a separate process means SDK plugin assemblies never pile
up in the long-lived server, and a compiler crash cannot stop it. The check
compiles every target the project declares, each in its own process, and writes
no ROM. It never restores packages: a project whose NuGet dependencies are not
restored yet reports that as a diagnostic until a build or `retrosharp deps
restore` restores them. The compiler reads the files on disk, so while an editor
holds unsaved changes the previous compiler diagnostics stay until the file is
saved; syntax errors those changes fix are cleared at once. Claude Code writes
every edit to disk, so its diagnostics always describe the current text.

A compiler error born as a diagnostic (`Diagnostics.Error`) travels with its code
and the author's exact range, and the server publishes it there without
searching. Some other compiler messages are still plain text with no source
position. The server never guesses one from the names the message quotes: it
publishes such a message at the start of the project manifest, or of the file
when it is a standalone one, and ends the message with
`(the compiler gives no source position for this diagnostic)`. Each such message
is a gap to close by raising the error as a diagnostic with its node
(the `generic-throw` lines of `MechanismBaseline.txt` count them). When only some targets report a
message, it starts with their names: `[nes] ...`.

A check takes a few seconds, most of it process startup. Syntax errors reach
Claude with the edit itself. Compiler diagnostics usually arrive after Claude
has moved on, so Claude Code shows them on its next step. A subagent does not
receive the diagnostics of its own edits: they reach the session that launched
it, if at all.

| Source file | Program the server checks |
| --- | --- |
| Listed in `sources` of the nearest `retrosharp.json` or `*.retrosharp.json` | That project, for each declared target |
| Listed in `sources` of a `retrosharp-library.json` | None: library sources are parsed only |
| Anything else | The file on its own, for each default target |

Standalone files compile for `gb` and `nes` by default. Set
`initializationOptions.defaultTargets` in `tools/claude/retrosharp-lsp/.lsp.json`,
or in another client's configuration, to choose others.

## Navigation

Go to definition, find references and hover answer from the compiler's bind,
without compiling: the server parses the program's files and the source files
of the libraries its build reads (see below), each as its own tree and syntax
errors included, and binds them together as the compilation does. A name goes
to what the language's scoping makes it name, so a local hides a global of the
same name and a static dot call such as `Video.Init()` goes to that class's
member. A member after a value, such as `player.x`, `actors[i].x` or
`actors[i].Hurt()`, goes to the member of the value's type: a field, an
instance method, a receiver function declared with `this T`, or the interface
method a union conforms to or a type parameter is constrained by. So does a
call that takes its receiver as its first argument, such as `Move(actor, 3)`.

A project or library with `"namespaceMode": "physical"`, such as Portable2D,
puts each of its files in the namespace of its folder, and the server binds
the files in those namespaces as the compiler does: two types of one name in
two folders are two symbols, and a name goes to the one its file's namespace,
a `using`, a path such as `Level.Board`, or, for a file in no namespace, the
root namespace of a physical library reaches. Completion offers names as they
are written, never the internal names the compiler gives namespaced
declarations. The server and the compiler compose the author's files and the
physical libraries in one step, with the same scopes, so a name binds to the
same declaration in both.

Definition, references and hover follow the overload the arguments select.
Matching `[target]` variants of that overload share one symbol, so definition
reaches each of them. Matching uses the bound parameter types, receiver and
`ref` modes, and generic parameters by position, kind and constraints. If a
target declares that signature more than once, each declaration keeps its
own symbol because the other targets' variants have no unique counterpart.
When targets choose different overloads, or the bind cannot choose one,
navigation has no single symbol to show. The same applies to a call on an
implicit receiver when only some targets take an interface body. Names introduced
by SDK lowering have no declaration.

Document symbols and workspace symbol search list the declarations of the
parsed files.

A project's libraries are the ones its build reads: the packages of
`packageDependencies` and `sdkDependencies`, transitive ones included, from the
project's `.retrosharp/packages` cache, the `localOverrides` that replace them,
the libraries under `libraryPaths`, and the Portable2D bundled with the CLI
unless the project pins its own version through `sdkDependencies`. The server
never restores packages: until a build or `retrosharp deps restore` restores
them, and while their lock and cache disagree, it falls back to `libraryPaths`
and the bundled Portable2D, and the compiler diagnostic explains what is
missing. So it does when a local override, a package's metadata or a library's
import cannot be read, while a library whose import can be read but whose
manifest is otherwise broken is only left out; the diagnostic is placed in the
file that is broken. It reads the packages again when the manifest,
`retrosharp.lock.json` or the package cache changes, and does not wait for a
restore another process is running. A standalone source or a library sees the
bundled Portable2D, unless the library is Portable2D itself.

The libraries also include the source packages of the SDK plugins the build
loads, such as the static classes `Sprite` and `Input` of the Portable2D plugin, which
no library file holds; a file of an SDK product's library sees the product's
plugin, which replaces the bundled one when the product is Portable2D. The
server never loads a plugin itself: a child process, `retrosharp lsp
plugin-sources`, prints the packages, and the server writes each one,
read-only, to `retrosharp-plugin-sources` in the temporary directory and binds
it as a file of the library of its import, so navigation opens it there. Such
a file is a library file: the server parses it and never checks it alone.

Hover shows a declaration's signature, its kind and the full path of its file,
followed by the line comments directly above it. Claude Code drops definition
locations in git-ignored folders or outside the project, such as the SDK
bundled with an installed CLI, the plugins' source packages or the restored
packages under `.retrosharp`. For those, the path in the hover tells Claude
which file to open.

## Completion and signature help

Completion and signature help answer from the same bind as navigation. They
work without compiling and while the line being typed is cut short: the parser
repairs an expression the text stops in, such as `player.`, `player.Hurt(`,
`Draw(1, `, `actors[i].` or `if (player.`, in a statement, a declaration or a
member, and keeps the rest of the file, also when the next line already holds a
statement (`x = a +` above `y = 2;` reads as two statements). Where it cannot
read the text, such as a condition cut short above statements (`if (x ==` above
`y = 2;`), they offer nothing there.

Completion offers the names that fit at the cursor, nearest scope first: locals
and parameters declared before it, members of the enclosing type, top-level
declarations of the program and its libraries, then keywords and built-in types.
A nearer name hides a farther one with the same name, and a local of a block
that has closed is gone. After a dot it offers the members of what precedes the
dot, also when the next line already holds a statement. A type name such as
`Video.` or `Direction.` gets its static members: enum members, constants,
static fields and static functions. A value such as `player.`, whatever declares
it (a local, a parameter, a `let` or a ref local), gets the members of
its type, as navigation finds them: its fields, the instance functions of its
struct, the receiver functions declared with `this T` and the methods of the
interfaces it conforms to. Each item carries its kind, its signature and the
line comments above it. Nothing is offered inside comments and string literals.

Signature help describes the innermost call whose parentheses hold the cursor,
with every declaration of the function the bind names, or of each function a
call may name when several share its name. For `player.Show(` and `Show(player,`
it includes the overloads available on the player's type. For example, passing
an interface value first offers its member even when only one receiver function
is in scope. Lookup considers each target separately. In function syntax the
server includes ordinary helpers and, when the value offers no such member,
receiver functions that can take the first argument by conversion. Before the
receiver is known, `Show(` offers the functions in scope.
Signature help marks the parameter the current argument fills, or the one a
named argument such as `y:` names, and activates the overload chosen by the bind. When the call is incomplete or ambiguous,
it falls back to the first overload with that parameter. A value written before the
parentheses, as in `player.Hurt(` or `actors[i].Move(`, fills the receiver or
the first parameter, so that parameter is not listed; in `Move(actor, 3)` the
first argument is the receiver of `Move`.

## Semantic tokens

Semantic tokens colour each name by the declaration the bind names, as
navigation finds it: types by their kind (`struct`, `class`, `enum`, `interface`, and
`type` for unions and aliases), `function`, `method`, `property` for fields,
`enumMember`, `parameter` and `variable`. Modifiers mark the name a declaration
introduces (`declaration`), static members (`static`) and constants
(`readonly`, on a `variable`). A name the bind names no declaration for, such as a
namespace segment or a name SDK lowering introduces, gets no token and keeps the
grammar's colour. The VS Code extension turns semantic highlighting on for
RetroSharp files whatever the colour theme.

## `retrosharp check`

`check` is also a command of its own:

```sh
retrosharp check game.retrosharp.json            # every declared target
retrosharp check --target nes main.rcs           # one target of a standalone file
retrosharp check --json game.retrosharp.json     # machine-readable report
```

It takes the build options (`--target`, `--lib-path`, `--sdk-plugin-path`,
restore modes) and rejects output and report options. It writes no ROM or
sidecar, but like a build it restores missing NuGet packages unless
`--no-restore` or `--offline` is given. It exits with 1 when any target fails.

Like a build, the text form prints each error once, in the form terminals and
editor problem matchers recognise: `path:line:column: error RS1234: message`,
`path: error RS1234: message` when the error is about the whole program, and
`error: message` for a compiler message that is plain text with no code and no
place; the position is never guessed from the message. Lines and columns count
from 1. Each source file is parsed on its own first, so syntax errors carry that
file's positions and stop the command before anything compiles. An error that
only some targets report starts with their names, such as `[nes]`. Warnings are
born located, as diagnostics with warning severity: the language's cost warnings
(`RetroSharp.Language.md`, Goals) at their construct, a plugin's at the offset
it gives, one at an SDK call (a button the pad lacks, at each read) or at the
effect of a draw a plugin's analyzer declares (a sprite effect shown as a blink,
at each such draw's effect argument), one about a declared resource (an audio transcoding, a sprite asset's
limitation) on its declaration, and one about the whole program (a capacity
limit) at `Main`. They print as `path:line:column: warning RS1234: message`; a
build prints them after each target's output, and they never fail it. An error
in a resource file the program declares (a map, an image, a VGM) is placed in
that file (the line of a TMX, the JSON path of a TMJ, the whole file of a binary
format, with no `range`) and carries a note at the declaration that names it:
the text form prints `path:line:column: note: resource 'Name' declared here`
under it, the JSON report lists it in `notes` and the language server sends it
as related information. An error in a tileset file a map names also lists where
the map references the tileset and where the tileset names its image, and an
error in a platform's variant of a declared file leads to the same declaration.
An error in a file a music envelope (`.music.json`) names also notes the
envelope ("the file is named here"). A resource a plugin reads while the
source is prepared (a Tiled map read by actor spawns, say) is placed in its file
but does not carry the declaration note yet; #2584 adds it. The JSON report has
one entry per target:

```json
{"targets":[{"target":"gb","errors":[],"diagnostics":[{"code":"RS3106","severity":1,"message":"Use of undeclared variable 'never' in 'Main'; a function sees its parameters, its locals, the members of its class and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it.","path":"/work/main.rcs","range":{"start":{"line":3,"column":4},"end":{"line":3,"column":14}},"notes":[]}]}],"error":null,"diagnostics":[]}
```

`error` holds a failure that happened before any target compiled and is still
text.

`diagnostics` holds the errors and the warnings born as diagnostics, per target and, for those
found before any target compiled (the syntax errors of the sources, the lexer's
and the parser's as code `RS1001`, and a repeated type name while composing a
`physical` namespace project, the errors of the project manifest as codes `RS3000` to `RS3004`, and those
of the SDK libraries and packages it composes as codes `RS3400` to `RS3408`, at the path of the manifest, `retrosharp.lock.json`,
`retrosharp-library.json` or `retrosharp-package.json` that holds the value and its range), at the top of the report. Each has `code`,
`severity` (as serialized, a number: 1 is an error, 2 a warning), `message` and, when the
place is a real file, its full `path` and 0-based `range`
(`{"start":{"line":1,"column":0},"end":{"line":1,"column":4}}`); both are `null`
when there is no such place. Errors for unknown imports (RS3410), unsupported library
targets (RS3402) and import cycles (RS3404) point to the requesting directive when one
is present. `notes` lists the secondary places that explain it, each with `path`,
`range` (`null` for a whole file) and `message`. A diagnostic about the whole program, such as
`RS1010` (no `Main`), target capacity (`RS1801`) or target linking (`RS1802`), has the `path`
of the compiled source or project manifest and a `null` `range`. An error in
`diagnostics` is not repeated in `errors` or `error`. The server publishes each
(a manifest error on the manifest file) at its exact range, one about the whole
program at the start of its file, and puts a message with no place at the start of the manifest
or standalone file, marked as having no position.

## Code map

- `src/RetroSharp.LanguageServer`: protocol, per-file parsing
  (`SourceDocument`), navigation, semantic tokens, completion and signature
  help over the bind of the layout's files (`BoundWorkspace`) and diagnostic
  placement (`DiagnosticPlacement`). It
  depends on the parser and the language frontend.
- `src/RetroSharp.Cli`: `lsp` and `check` commands, and `CliWorkspaceHost`,
  which finds the project or library that owns a file and runs the check
  process.
- `tools/vscode/retrosharp`: the VS Code extension: language configuration,
  TextMate grammar and language client.
- `tools/claude/retrosharp-lsp`: the Claude Code plugin, published through
  `.claude-plugin/marketplace.json` at the repository root.
