# RetroSharp.Art

`retrosharp-art` tells an agent, or a person, what a RetroSharp build reads in a character's Aseprite file, without a
game and without Aseprite. Answers are JSON; pictures are PNG or GIF.

```sh
retrosharp-art info hero.aseprite                        # box, animations, layers, drawings, colors, each console's file
retrosharp-art check hero.aseprite                       # what stops a build, and hints; exits with 1 on a problem
retrosharp-art compare before.aseprite after.aseprite    # the frames that look different; exits with 1 if any does
retrosharp-art draw hero.aseprite --tag walk --out walk.png
```

The package is not on NuGet yet: until then, run it from a checkout of the RetroSharp repository with
`dotnet run --project src/RetroSharp.Art -- <command>`.

See `docs/CharacterArtTool.md` in the RetroSharp repository for the filters, the hints and more examples.
