# Agents

This is a RetroSharp game. Read the README for what to change where.
Run `retrosharp guide` to list topics and `retrosharp guide <topic>` to read one.

Use `retrodebug` to play and inspect the game. Start with `retrodebug --help`
and `retrodebug capabilities --system <id>`. Build one target with
`--symbols-out game.sym` and run `retrodebug open <rom> --symbols game.sym`.
Prefer `retrodebug script <file.rdbg> --json` for repeatable checks. Use the
CLI directly without registering debugger servers. See `retrosharp guide debug`
for setup, input, screenshots and breakpoints.
