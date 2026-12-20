# AcmeSource

Start in `retrosharp/src/api.rcs`. Its `Min` helper demonstrates a pure,
zero-cost source operation; replace it with the game-facing helpers your library
owns. Then run `dotnet pack -c Release -o feed`.

The consumer uses `packageDependencies`, imports `AcmeSource`, and calls
`AcmeSourceApi.Min(left, right)`. To try an edit immediately, set
`localOverrides: { "AcmeSource": "../AcmeSource" }` in the consumer project.
Source-only edits require no .NET build.
