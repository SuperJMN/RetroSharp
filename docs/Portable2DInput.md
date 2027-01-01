# Input, audio, random numbers and saved progress

[Portable2D SDK reference](Portable2DSdk.md)

Reading the pad, playing music and sound effects, random numbers, and progress kept in the cartridge.

## Frame and input

| Signature | Semantics |
| --- | --- |
| `Video.Init()` | Start the screen from the colors the setup loaded; the target sets its display up at boot. |
| `Video.WaitVBlank()` | Wait for the next frame boundary. |
| `Input.Poll()` | Snapshot controller state for the current tick: the previous snapshot, the buttons held now (the target's `pad_read`) and each button's hold count. Call it once before reading tick helpers. |
| `Input.IsDown(button)` | Whether the button is down in the current snapshot. It neither polls nor changes input state. |
| `Input.WasPressed(button)` | Up-to-down edge in the current snapshot. It neither polls nor changes input state. |
| `Input.WasReleased(button)` | Down-to-up edge in the current snapshot. It neither polls nor changes input state. |
| `Input.HoldTicks(button)` | Consecutive polls held, saturating at `255`, as a `u8`, without changing input state. |

Buttons are qualified `Button` members: `A`, `B`, `Select`, `Start`, `Right`,
`Left`, `Up`, and `Down`, as constants or values.
`Input` is source in the library (`input.rcs`) over the target's `pad_read`. The
Master System, Game Gear and Mega Drive pads have no `Select`, which reads there
as never held with a compile warning. The Master System maps `Start` to its
Pause button and reports a Pause press as `Start` held for one poll.

## Audio

| Signature | Semantics |
| --- | --- |
| `Audio.Init()` | Initialize portable audio state. |
| `MusicAsset Name = Music.Asset(path)` | Declare compile-time BGM from an SPC snapshot, a VGM/VGZ log or a music envelope. A target plays its own chip's variant of the log (`.gb.vgz`, `.nes.vgz`, `.sms.vgz`) or an unsuffixed log of its own chip natively; otherwise `SoulConverter` converts another supported variant on the fly (`gb` tries `.gb`, unsuffixed, `.nes`, `.sms`; `nes` tries `.nes`, unsuffixed, `.gb`, `.sms`; `sms`/`gg`/`md` try `.sms`, unsuffixed, `.nes`, `.gb`) and surfaces conversion losses and skipped silent logs as `RS2007` warnings. A build fails at the declaration only when none of those logs exists, naming the accepted files and any unplayed variants found. The envelope is a JSON file `{ "format": "retrosharp.music.v1", "platforms": { "gb": { "format": "vgm", "path": "theme.gb.vgz" }, ... } }` whose `gb`, `nes`, and `sms` entries are tried in the same per-target order. Every variant is checked on every target, and an error lies in the envelope's file. |
| `Music.Play(asset)` | Start declared BGM. |
| `Music.Stop()` | Stop BGM. |
| `SfxAsset Name = Sfx.Asset(path)` | Declare a top-level compile-time one-shot effect from one non-empty literal path. The handle and path erase before runtime storage; generic resource binding owns identity. Each target selects or converts its log among the `.gb`/`.nes`/`.sms`/unsuffixed VGM/VGZ variants through `SoulConverter` as `Music.Asset` does (keeping only the channels the effect actually sounds on so unaffected BGM channels keep playing) and compiles its physical trace, so this declaration defines no portable audio envelope. |
| `Sfx.Play(asset)` | Start or restart the effect through the canonical compile-time `SfxAsset` handle. The handle selects an already declared asset; it adds no portable audio envelope or runtime operand. |
| `Sfx.Stop()` | Explicitly end the current effect; stopping while inactive is a no-op. The Portable2D product supplies the parser-free `RetroSharp.Portable2D.SfxStop` statement contract and requires its `RetroSharp.Portable2D.AudioStop` target capability. |
| `Audio.Update()` | Advance the target audio runtime once per game tick. |

A single Super NES snapshot works as music on all five targets. Declare
`MusicAsset Theme = Music.Asset("theme.spc");` and call `Music.Play(Theme);`.
SoulConverter executes its SPC700 driver during compilation, estimates the
pitches and envelopes of its sampled instruments and arranges them for the
target chip. Mega Drive uses the YM2612, Master System and Game Gear share
the PSG, and NES and Game Boy use their APUs. The build reports conversion
losses as RS2007. An xid6 loop repeats after its intro. Without a loop the
music repeats from the beginning. No SPC player or separate sample files
ship in the ROM. On Mega Drive, sampled percussion shares the YM2612 DAC,
leaving five FM channels for the arrangement. Tracks without sampled drums
can use all six. The Z80 plays the samples at 16 kHz when the game updates
audio 60 times per second.

VGM/VGZ remains available for music and effects on every target. A file a
target cannot play stops the build with a message saying why.

`Sfx.Play` plays one sound effect at a time. A later play replaces the current
effect; `Sfx.Stop` ends it and never resumes an earlier one.

On Master System, Game Gear and Mega Drive, an effect takes priority on
the PSG channels it uses. Music continues to advance on all channels.
When the effect stops, ends or releases a channel to a replacement, any
channel left free resumes the current music or falls silent if music stopped.

### Managed audio

With `Game.Run`, reachable Music/Sfx Play or Stop operations select audio
initialization before Start and maintenance after Draw, before input and Update.
Imports and unreachable helpers do not select this service. Extra managed follow
waits keep audio moving without additional gameplay callbacks; existing target
streaming/audio ownership remains. Explicit manual Audio.Init/Update are
incompatible with the managed cycle.

## Random numbers

`Random` is a source struct over two bytes of state that the game owns, like any
other fixed local or field. It draws the 16-bit xorshift
`x ^= x << 7; x ^= x >> 9; x ^= x << 8`, which visits every non-zero state once
in 65,535 draws. The same seed and the same mixed bytes draw the same sequence
on the Game Boy, NES and Master System, so a functional test can replay a game
from its seed. There is no hidden global generator: declare one `Random` per
independent stream and pass it by `ref` to helpers that draw from it.

```csharp
void Main()
{
    Random rng;
    rng.Seed(0x2A5D);
    u8 frames = 0;

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        frames++;
        if (Input.WasPressed(Button.Start)) { rng.Mix(frames); }

        u8 column = rng.Next(10);
        // ...
    }
}
```

| Signature | Semantics |
| --- | --- |
| `Random rng;` | Two bytes of fixed state. Seed it before drawing; a zero state, such as zero-initialized storage never seeded, draws the default sequence of `Seed(0)` instead of getting stuck. |
| `rng.Seed(u16 seed)` | Restarts the sequence. Zero selects the default sequence, because the xorshift cannot leave a zero state. |
| `rng.Mix(u8 entropy)` | XORs a byte the game already has into both bytes of the state: a frame counter, the frame a button was pressed on, or a value derived from input timing. The game decides when and what to mix, so a replay that mixes the same bytes draws the same values. |
| `rng.Advance()` | Advances one draw without reading it. |
| `rng.NextByte()` | The next value in `0..256`. |
| `rng.NextWord()` | The next value in `0..65536`; never 0 after a draw. |
| `rng.Next(u8 bound)` | A value in `0..bound`, bound excluded; `0` when `bound` is `0`. |

`Next(bound)` scales a byte draw, `(value * bound) >> 8`, instead of reducing it
modulo `bound`. Each result is reached by either the floor or the ceiling of
`256 / bound` of the 256 byte values, and the values that get the extra share
are spread across the range instead of piling up at its start, as they would
with `% bound`. A power-of-two bound is exact; for any other bound below 16 each
value's share stays within one part in 16 of an even split.

The draws are statement-bodied `inline` helpers, so a draw runs before the
statement that uses it: `enemyX = Enemy.MinX + rng.Next(10);` or
`walkers[i].y = rng.NextByte();` hold the draw in a compiler-owned local, as a
local declared by hand would, and `while (rng.Next(4) != 0)` draws at the top
of each pass. A draw on the right of `&&` or `||` or in a branch runs only
when its condition lets it. A draw that a statement evaluates on each pass of
a `do`-`while` condition is reported: draw it into a local first.

Each call expands inline to byte shifts, XORs and stores over the state, with
no call, table or heap; `Next` adds one multiplication. A literal bound
multiplies by shifts and adds, and a runtime bound runs the 16-bit
multiplication loop. The cost is bounded and varies only slightly with the
state. Upper bounds per call, measured on each target's test machine with the
slowest inputs (the first draw after a zero seed, a bound of 255) and including
one byte store, are:

| Call | Game Boy (T-cycles) | Master System (T-states) | NES (CPU cycles) |
| --- | ---: | ---: | ---: |
| `Seed` | 90 | 80 | 25 |
| `Mix` | 120 | 100 | 30 |
| `NextByte` | 560 | 480 | 130 |
| `NextWord` | 880 | 760 | 210 |
| `Next(literal)` | 900 | 840 | 440 |
| `Next(runtime)` | 1,800 | 1,760 | 950 |

A `NextByte` costs under 1% of a frame on every target (70,224 T-cycles on the
Game Boy, 59,736 T-states on an NTSC Master System, 29,780 cycles on the NES);
a `Next` with a runtime bound costs about 3%. Each expansion adds roughly 80 to
160 bytes of code, depending on the call and the target. The generator keeps
two bytes of state. On NES, the sequence of byte, word and bounded draws in
the storage test also uses six bytes of reusable expression slots, whether
it runs once or is repeated four times. The build report lists fixed slots
under `compilerStorage`. Its CPU estimate charges only work whose multiplicity
the compiler owns, and a source
helper is ordinary user code once it expands. The `GameBoyRandomTests`,
`NesRandomTests` and `MasterSystemRandomTests` suites keep every call within
this table.

## Saved progress

`Save` keeps one value of the game's own, a struct it declares, in
the cartridge's battery-backed RAM, where it stays while the console is off.
The game never names a cartridge, a mapper or an address: because it calls
`Save`, the build selects a cartridge that has the RAM, and the build report
says which and why (`batteryRam`); a program that never calls `Save` builds
the cartridge it built before.

```csharp
struct Progress
{
    u8 hearts;
    u16 gems;
    bool cleared[4];
    Item item;
}

void Main()
{
    Video.Init();
    Progress progress;
    if (!Save.Load(ref progress))
    {
        progress.hearts = 3;        // no save, or a damaged one: a new game
    }

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        if (Input.WasPressed(Button.Start))
        {
            Save.Store(progress);
        }
    }
}
```

| Call | Result |
| --- | --- |
| `Save.Load(ref value)` | Copies the last value stored into `value`, puts back what the scenes remembered when it was stored, and answers `true`. With no save it leaves both as they are and answers `false`. |
| `Save.Store(value)` | Stores `value` and what the scenes remember, which the next `Save.Load` gives back, on this run or after the console was off. The game chooses the moment. |
| `Save.Erase()` | Forgets what was stored: the next `Save.Load` answers `false`. |

The value is a variable, a field or an element at a constant index of a struct type, with any fields the language stores: integers, bools, enums,
nested structs, unions and fixed arrays of them. The save is its bytes, so a
build whose value has another size reads an older save as no save; a build
that keeps the size and changes what a field means reads the old bytes.

A save also holds what the scenes remember (see
[Remembered cells](Portable2DScenes.md#remembered-cells)): the chest the game opened and the gem
it took are in the same store as the gems it counts, with no line of the
game's, so a save never holds a count from one moment beside a world from
another. A store holds the cells as they are at that moment, the collectibles
taken in the scene the game is in included. A load puts the scenes' memory
back, not the picture: the scene on screen stays as it was drawn, so the game
activates the scene it continues in after a load, and that activation shows
the saved cells. A game that loads before its first `Scene.Activate`, as one
that continues at power-on does, needs nothing else. `Scene.Forget()` after a
load starts the world new and keeps the value. The scenes' memory adds one
byte to the save for each remembered cell the build keeps, at most 64, and one
for each 8 remembered spawns ([Remembered spawns](Portable2DActors.md#remembered-spawns)), after
the value's bytes, which costs a store and a load what a byte of the value
costs; a program whose scenes remember nothing stores the value alone. A
build whose maps mark another number of remembered cells, or of bytes of remembered spawns, reads an older save
as no save, as a build whose value has another size does, also when the value
grew by the bytes the cells shrank by; a build that moves a remembered cell
and keeps their number reads the old bytes.

A load never gives a value that was not stored whole. The RAM holds two copies
of the value, each with a mark, the value's size and a checksum. A store
writes the copy that is not the newest and sets its mark last, so a console
switched off in the middle of a store keeps the save before it. A cartridge
never saved to, whatever its RAM holds, and a save with a damaged byte load as
no save. The cartridge RAM is closed outside a `Save` call except on Mega
Drive, where it has its own address range, and on
a NES build whose volatile work storage shares the cartridge's 8 KiB PRG-RAM
(`$6800-$7FFF`), where `$A001` stays enabled from bootstrap (#4234).

A store reads back every byte it writes to compute the checksum, in library
source. On Game Boy a store of 41 bytes takes up to 27,550 T-cycles, under half a frame. Allow more than a frame for 120 bytes. Save at a moment that can lose a frame, such as a door or a
menu, not every frame. The program's first `Save.Load` or `Save.Store` also
checks both copies, twice that; a load after it only copies the value.
`GameBoySaveTests` keeps a store within this bound; on the Master System, the
Game Gear and the NES a store of 41 bytes keeps the game's step on every frame
(`MasterSystemSaveTests`, `NesSaveTests`). `Save` adds about 1.1 KiB
of code and 6 bytes of RAM to a program that calls it.

A value that does not fit a copy is an error at the value the game stores,
with its size: each copy takes half of the cartridge RAM less 6 bytes — 4,090
bytes on Game Boy, Master System, Game Gear, Mega Drive and Save-only NES builds (8 KiB
cartridge RAM), or 1,018 bytes on a NES build whose volatile work storage
shares the 8 KiB PRG-RAM (2 KiB `Save` partition at `$6000-$67FF`, #4234). The scenes' memory takes its bytes of the
copy after the value, one for each remembered cell and one for each 8
remembered spawns, so in a program whose scenes remember cells or spawns a value that leaves no room for them is an error at the
`Save` call, which names the bytes that pass the RAM's end.

`Save` is source in the library (`save.rcs`) over the target's cartridge RAM
hardware work (`battery_ram_out`, `battery_ram_in`, `battery_ram_read`,
`battery_ram_write`, `battery_ram_bytes`). On Mega Drive
the cartridge maps 8 KiB of SRAM at odd addresses starting at `$200001`.
The Game Boy has it, with an MBC1 cartridge of 8 KiB of battery-backed RAM,
and so do the Master System and the Game Gear, whose program that saves gets
the Sega mapper whatever its size and uses 8 KiB of its cartridge RAM
as its build report says, and the NES, whose program that saves gets the MMC3
with 8 KiB of battery-backed PRG-RAM whatever its size: with the target's
four-screen nametables that is no stock Nintendo board, though emulators and
flash cartridges run it.

The value's place must be known when the game is compiled: an element chosen
by an index that is not a constant (`Save.Store(bolts[i])`) is an error that
says to copy the element to a local first. `Save.Erase` clears the first copy
and then the second, so a console switched off between the two writes can
leave the save stored before the last one.
