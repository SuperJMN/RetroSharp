# AcmeSdk

Start in `Entry.cs`: `CreateDescriptor` declares the source operation and maps
it to one named lowering method per target. The example emitters are deliberately
small; replace them with target code that preserves the documented machine state.
The game-facing wrapper lives in `retrosharp/src/api.rcs`.

Restore the exact `RetroSharp.Sdk.Plugin.Abstractions` package from the same
local feed as the host, then build and pack:

```sh
dotnet build AcmeSdk.csproj -c Release
dotnet pack AcmeSdk.csproj -c Release --no-build -o feed
```

The consumer declares `sdkDependencies`, imports `AcmeSdk`, and may set
`localOverrides: { "AcmeSdk": "../AcmeSdk" }`. A local plugin edit needs a
new build and a new `retrosharp` process. The build stages the DLL into the
local product automatically. Changing only the game needs neither.
The example hook increments a dedicated demonstration RAM byte (`$CFFE` on
Game Boy, `$07FE` on NES). Reserve and document any physical storage your own
plugin uses before making it part of a real game SDK.
