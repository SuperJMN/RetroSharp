# RetroSharp examples

These programs need only the installed CLI and use no art. `retrosharp guide
examples` prints their full source. Save a program as a `.rcs` file and build
it for a target it supports:

```bash
retrosharp --target gb --out game.gb game.rcs
retrosharp --target nes --out game.nes game.rcs
```

`--target` also takes `sms` and `gg`. Open the ROM in an emulator. Check a
program without writing a ROM with `retrosharp check --target gb game.rcs`.

## Examples

The [language reference](LanguageReference.md) and the
[SDK reference](Portable2DSdk.md) say what else you can call.

### input-response

The smallest complete program: it starts the screen, waits for each frame,
polls the pad and counts what it reads. Copy it and replace the body of the
loop. It builds for Game Boy, NES, Master System and Game Gear. In the
repository: `samples/input-response/`.

### source-free-scroll

A background that scrolls on both axes with `Camera.SetPosition(x, y)`, over a
map written in the source with `Scene.Column`. It builds for Game Boy, NES
and Master System. In the repository: `samples/source-free-scroll/`.

### Screen effects

A game run by `Game.Run` fades the screen out with A, in with B and flashes it
white with Start, while Update keeps running; see
[Screen effects](Portable2DSdk.md#screen-effects). It builds for Game Boy,
NES, Master System and Game Gear:

```csharp
import RetroSharp.Portable2D;

struct FadeGame : IGame
{
    void Start() { }

    void Update()
    {
        if (Screen.IsPlaying()) { return; }
        if (Input.WasPressed(Button.A)) { Screen.Play(Effect.FadeOut, 30); }
        if (Input.WasPressed(Button.B)) { Screen.Play(Effect.FadeIn, 30); }
        if (Input.WasPressed(Button.Start)) { Screen.Play(Effect.Flash, 6); }
    }

    void Draw() { }
}

void Main()
{
    FadeGame game;
    Game.Run(ref game);
}
```

Examples with sprites, maps, music and a full game cycle need art. The
templates are those: `retrosharp templates create minimal --name MyGame
--output MyGame`; see [getting started](GettingStarted.md).
