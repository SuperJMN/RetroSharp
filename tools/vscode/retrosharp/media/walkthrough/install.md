# Install RetroSharp

The RetroSharp CLI compiles games and serves this extension's diagnostics, completion and navigation.

**Install RetroSharp** runs `dotnet tool install --global RetroSharp.Tool` and shows its output in the RetroSharp
output. It needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

The extension finds the CLI in `~/.dotnet/tools` even before that folder is on your `PATH`. To use another build, set
`retrosharp.server.path`.
