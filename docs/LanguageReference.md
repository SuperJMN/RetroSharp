# RetroSharp language reference

[Getting started](GettingStarted.md) ·
[Portable2D SDK reference](Portable2DSdk.md)

This is the everyday programming reference for the language shared by every
target. Exact layout, type propagation, lowering, and advanced
generic or union rules are not covered here.

RetroSharp deliberately exposes fixed storage and predictable work. It has no
heap allocation, garbage collector, exceptions, reflection, boxing, delegates,
closures, virtual dispatch, or hidden object identity.

## Program shape

A program contains optional imports or namespace `using` directives followed
by declarations. Execution begins in `void Main()`, which takes no parameters
and returns nothing, whether the program uses an SDK or not. `Main` below
writes its own frame loop; a game normally calls the Portable2D SDK's
`Game.Run` instead, which owns that loop
([Getting started](GettingStarted.md#understand-the-managed-game-cycle)).

```csharp
import RetroSharp.Portable2D;

const u8 StartX = 72;

void Main()
{
    u8 x = StartX;
    Video.Init();

    while (true)
    {
        Video.WaitVBlank();
        Input.Poll();
        if (Input.IsDown(Button.Right))
        {
            x += 1;
        }
    }
}
```

Imports load a source library for a standalone source file. Project manifests
normally declare their SDKs and libraries centrally; see
[source organization](#source-organization).

## Types and declarations

### Primitive types

| Type | Meaning | Size |
| --- | --- | --- |
| `u8` | Unsigned byte | 1 byte |
| `i8` | Signed byte | 1 byte |
| `u16` | Unsigned 16-bit integer | 2 bytes |
| `i16` | Signed 16-bit integer | 2 bytes |
| `bool` | `true` or `false` | 1 byte |
| `string` | Compile-time text, such as `"triggers"` | None: never stored |
| `void` | No value | — |

The aliases `byte`, `sbyte`, `ushort`, and `short` normalize to `u8`, `i8`,
`u16`, and `i16` wherever a type is written, and no type the program declares
may take one of their names. Prefer the fixed-width names in shared game code. General
`int`, `uint`, and `long` values are not supported.

### Common declarations

| Form | Purpose |
| --- | --- |
| `u8 lives = 3;` | Mutable fixed-width storage. |
| `let screenX = Camera.ScreenX(worldX);` | Immutable local with compile-time width inference. |
| `const u8 MaxLives = 5;` | Compile-time constant with an explicit type, which computes as a variable of that type holding its value. |
| `const MaxLives = 5;` | Compile-time constant of the type its value gives, as a `let` of it. |
| `type Pixel = i16;` | Zero-cost alias; creates no new runtime type. |

An unsuffixed integer literal takes its type from where it stands. An untyped `let` or
`const` takes the smallest type that holds its constant value: `const Big = 40000;`
is a `u16` and `let n = -1;` an `i16`. The same holds for any untyped constant
expression, whatever constants it reads: `let n = sizeof(Enemy) * 100;` and
`let m = countof(scores) * 100;` are `u16` when their values need it. A typed
constant, such as a cast, an enum member or an element of a typed const array,
keeps its type. Add a suffix such as `300u16` or declare
the type to choose another. `let` never narrows an expression already proven to be
`i16` or `u16`.

A value goes into a narrower or differently signed integer without a cast only
when the function shows that it fits: a constant that fits, a `for` variable over
a constant range, `e & K`, `e % K`, or a local checked against constants in an
enclosing `if`. `K` is any constant that is no bool, such as `0x0F`, `Mask | 1`,
`(u8)-1` or a member of an enum stored in a byte, and an `i8` masked by a byte
constant is a `u8`. Anything else, such as a global, a call's result or `x + 1` over
an `i16 x`, needs a cast such as `(u8)value`, which keeps the low bits, that
check, or a wider type; error RS1144 says which.

### Literals and comments

```csharp
u8 decimal = 42;
u8 hex = 0x2A;
u8 binary = 0b0010_1010;
u16 wide = 0x1234u16;
i8 negative = -12i8;
bool ready = true;
```

RetroSharp accepts `//` line comments and non-nesting `/* ... */` block
comments. A string literal is text between double quotes, whose only escapes are
`\"` and `\\`.

### Strings

Strings are compile-time only for now: they select code and name resources, and
no string is ever stored or reaches emitted code.

```csharp
const string Doors = "doors";

void Update(string layer)
{
    if (layer == "triggers") { /* compiled only for "triggers" */ }
    switch (layer) { case Doors { /* only for "doors" */ } default { } }
}

void Main() { Update("triggers"); }
```

A `const string` folds where it is named. A function takes a `string`
parameter, and each call substitutes the string it passes, so `==` and `!=`
between strings, `switch` over one and a `?:` that chooses one fold to the code
the string selects. The compiler expands such a function at each call, as if it
were `inline`, and so a function whose parameter chooses a string
(`void Pick(u8 scene) { Update(scene == 1 ? "triggers" : "doors"); }`) and one
that passes its parameter on to such a function: each call decides its string.
A string that would exist at run time is an error at it that says what to write
instead: a local, field, array element, `ref` parameter or return value of type
`string`, a string stored in another type, arithmetic on strings, or a choice of
strings made at run time, such as `Take(flag ? "a" : "b")` over a field or a
local `flag`, which is written as a branch per string instead. That choice is
reported in every function, called or not, since no call can decide it.

### Interpolated text

Text that mixes fixed words and numbers is written as C# writes it, and passed
to a call that takes text, such as the SDK's printing calls:

```csharp
Show(Ui, 0, 0, $"SCORE {score:D6}");
Show(Ui, 0, 1, $"HP {hp,3}  LV {level}");
Show(Ui, 0, 2, "PAUSE");               // a plain string is text too
```

No string is built. Each fixed segment and each hole becomes, in order, a call
of the SDK's code that writes it (a *text sink*), and the
numbers are formatted there, so the cost is that code. A hole holds a `u8`,
`i8`, `u16`, `i16` or a `string`, and takes the formats:

| Hole | Shows |
| --- | --- |
| `{x}` | The number in decimal; a negative one with its sign. |
| `{x,5}`, `{x,-5}` | Right-aligned, or left-aligned, in at least 5 characters (up to 127). |
| `{x:D4}` | At least 4 digits, padded with zeros (up to 99). |
| `{x:X2}` | Hexadecimal, at least 2 digits; a signed value shows the bits of its width, as `-1` in an `i8` shows `FF`. |
| `{x,6:D3}` | A width and a format together. |

`{{` and `}}` write a brace, and `\"` and `\\` escape as in a string. A hole
holds no string literal (write the text outside it) and a `?:` goes in
parentheses, as in C#. Interpolated text makes no string: storing it, returning
it, comparing it or passing it to anything but a parameter that takes text is an
error at it, as is any other format or a hole of another type (a `bool` or an
enum: cast it to show its number). A hole that calls a function is evaluated
once, before the text is written; the compiler holds its value in a local the
build report lists (`compilerStorage`).

## Enums, structs, static classes, and arrays

Enums provide named compile-time values:

```csharp
enum Facing
{
    Left,
    Right,
    Up,
    Down,
}
```

An enum is stored in a byte when its values fit 0..255, otherwise in `u16` or,
with a negative value, in `i16`.

Structs are fixed-layout values. A struct can declare
methods alongside its fields, including methods that satisfy an interface.
A method can read and write fields by name. Calls use the same fixed storage
as a receiver helper.

```csharp
struct Point
{
    i16 x;
    i16 y;
}

Point origin = { x: 8, y: 16 };
origin.x += 1;
```

A struct initializer can also be assigned in a statement of its own to a
variable, a field or an element, `origin = Point { x: 8 };`. It replaces the
whole value: the fields left out are set to zero, not kept, and the stores cost
what the same stores written by hand cost. For a fixed union,
`phase = Walking {};` assigns that case, and `Phase phase = Walking {};`
declares the union in it. A declaration may name the type too,
`Point origin = Point { x: 8 };`, which must be the declared type or, for a
union, one of its cases. The form is not an expression: it cannot be an
argument, a returned value or the right side of `+=`.

Structs may group mutable fields and statically resolved instance methods:

```csharp
struct PlayerState
{
    i16 x;
    i16 y;

    inline void Move(i16 dx, i16 dy)
    {
        x += dx;
        y += dy;
    }
}
```

Use `static class` for constants and helpers that need no instance storage.
A bare `class` declaration is a syntax error. Use `struct` even for a value
that implements an interface without storing any fields.
A `static` field is one variable for the whole program, at a fixed address the
compiler reserves; it starts at zero or at a constant, and code outside the
type names it through the type:

```csharp
static class Stats
{
    static u8 lives = 3;
}

void LoseLife() { Stats.lives -= 1; }
```

Fixed-size local arrays support declared or initializer-inferred lengths,
constant or runtime indexes, and aggregate elements:

```csharp
u8 scores[4] = [10, 20, 30, 40];
u8 checkpoints[] = [2, 8, 16];

for (u8 i = 0; i < countof(scores); i++)
{
    scores[i] += 1;
}
```

A `const` array is a read-only table in ROM, declared at the top level, in a
block, struct or static class, with `u8`, `i8`, `bool` elements or those of an enum stored
in a byte, 1 to 256 of them.
A constant index folds to the element, also in another constant's value; a
runtime index is one load from the table, unchecked as for any array. Writing an
element is a compile error.

```csharp
static class Pieces
{
    const u8 Shapes[] = [4, 5, 6, 7, 1, 2, 5, 6];
}

u8 code = Pieces.Shapes[shapeBase + cell];
```

`sizeof(type)`, `offsetof(type, field)`, and `countof(array)` are folded at
compile time.

## Expressions and operators

| Category | Operators or forms |
| --- | --- |
| Arithmetic | `+`, `-`, `*`, `/`, `%` |
| Comparison | `==`, `!=`, `<`, `<=`, `>`, `>=` |
| Logical | `&&`, `||`, `!` |
| Bitwise | `&`, `|`, `^`, `~`, `<<`, `>>` |
| Assignment | `=`, `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`, `>>=` |
| Statement-only mutation | `++`, `--` |
| Conditional value | `condition ? whenTrue : whenFalse` |
| Half-open membership | `value in start..end` |
| Explicit cast | `(u16)value`, `(i8)value` |

Half-open ranges include `start` and exclude `end`. Logical `&&` and `||`
short-circuit. Relational comparisons are signed when either operand has signed
storage or is arithmetic over a signed operand (a `?:` with a signed arm
included), and unsigned otherwise; equality compares the values. A signed byte,
such as an `i8` or `m + 0` over an `i8 m`, or a negative constant, compared
with a `u8` or a constant `128..255` compares at 16 bits and signed, so
`-1 < 200` holds, and so do `b200 > -1` and `b200 > -300` over a `u8 b200` of
200; a cast decides by its own type, so `b200 > (u8)-1` compares with 255. Byte
arithmetic compares as the byte it gives, as a variable holding it would, unless
the other operand is a word: with `i8 p = 100`, `p + p` is -56 against a `u8` or
a constant alike. A `?:` or `switch` whose arms are an `i8` and a `u8` that may
exceed 127 holds each arm's own value as an `i16`, so `c ? m : big` is -1 or
200 for an `i8 m` of -1 and a `u8 big` of 200.

Arithmetic computes at the destination's width: 16 bits for an `i16`/`u16`
destination, 8 bits (wrapping) for a byte one. Unary `-x` and `~x` compute as
the subtractions `0 - x` and `-1 - x`, also over runtime values.
A typed constant (declared with its type, cast, suffixed, an element of a
typed array, or an enum member, whose type is the one that stores its enum)
computes as a variable of its type holding its value: with
`const u8 Two = 2;`, `Two - 3 > 0` holds and `const u8 Below = Two - 3;` is 255,
as for a `u8` of 2, and `i16 p = Two * 200;` is 400. Only arithmetic over
untyped constants computes exactly, and an overflow of 32 bits there is an
error. A byte constant whose value would depend on that width, such as
`const u8 Half = (Two - 3) / 2;`, is an error that asks for a cast. A function's
result is a value of its return type: its `return` is a store into that type,
so a call computes as a variable of that type holding the result. With
`inline u8 Sum(u8 a, u8 b) => a + b;`, `i16 w = Sum(200, 100);` is 44 and
`Sum(200, 100) / 2` is 22, as for a `u8` holding the sum, and an enum result is
a value of its enum. An argument is stored in its parameter the same way: with
`inline i16 Twice(u8 v) => v * 2;`, `Twice(lead + 100)` with `lead` at 200
is 88, as for a `u8` holding 44. `/`, `%`, and
`>>` compute at 16 bits whenever an operand is a word. Signed `/` truncates
toward zero and `%` takes the dividend's sign; `>>` is arithmetic on a signed
left operand.
Constant multipliers, shift counts, and power-of-two divisors lower to shifts,
adds, and masks; other multiplications and divisions emit a fixed-cost loop at
each use.

A `switch` expression returns a value without fallthrough:

```csharp
u8 score = state switch
{
    0 => 10,
    1, 2 => 20,
    _ => 0,
};
```

Use this form only when it clarifies the same bounded work you would write
with branches.

## Control flow

RetroSharp supports `if`/`else if`/`else`, `while`, `do while`, C-style `for`,
half-open range `for`, `switch`, `break`, `continue`, and `return`.

```csharp
for (u8 i = 0; i < 4; i++)
{
    UpdateSlot(i);
}

for (u8 i in 0..4)
{
    DrawSlot(i);
}

switch (tile)
{
    case 1, 2 { HandleSolid(); }
    case 3..6 { HandleHazard(); }
    default { HandleEmpty(); }
}
```

`switch` cases do not fall through and do not use C-style `break` markers.
Ranges are half-open here as well.

## Functions and methods

Functions may use positional arguments, named arguments, default values,
expression bodies, and explicit `return` statements:

```csharp
inline i16 Add(i16 left, i16 right = 1) => left + right;

let first = Add(10);
let second = Add(right: 4, left: 2);
```

A function that returns a value may return anywhere in its body, early, in a
branch or from inside a loop, and returns one on every path, as in C#:

```csharp
u8 Clamp(u8 v) { if (v > 200) { return 200; } return v; }
```

`inline` is a hard promise that the helper is substituted at each call site and
has no shared callable body. A program never needs it to compile: without it,
the target, or for a function whose parameter each call must give as a constant
the compiler, chooses where the helper's code goes, and none refuses it.

A function is pure when it writes nothing outside its own locals and its
by-value parameters: no field, global or element, nothing through a `ref`,
receiver or aggregate parameter, and no call that does, such as an extern that
is not `pure`. The compiler reads that from the body and the functions it calls,
statements, loops and early returns included, so `Clamp` above is pure, and a
pure function is treated as one wherever the compiler asks, whether or not it
says so. `pure` is optional: it is a promise the compiler checks, reporting the
first write a caller could see (RS1122). Write it where there is no body to
read, on an interface member or an `extern`, or where you want the guarantee. A
struct meets an interface's `pure` member when its method writes nothing,
without writing `pure` itself.

An argument with effects, such as `Scene.SetTile(...)` or `counter.Next()`, is
evaluated exactly once and in source order, however many times the helper
reads it, none included: the compiler evaluates it just before its statement,
into a fixed local the build report shows, and stores there first whatever the
statement evaluates before it and the argument could change, so
`Pair(counter.calls, Twice(counter.Next()))` passes the count from before the
call. Compilation fails, naming the argument and asking for it to be stored in
a local first, where evaluating it before the statement would change how often
it runs or what it sees: in a `do`-`while` condition, a `for` increment or a
range end (a `while` or `for` condition evaluates it at the top of each pass), in the one expression of a value
helper, or after a struct passed by value that the argument could change and the
compiler cannot copy, one with an array or another struct inside. A field a
method reads through its receiver, or a helper through a parameter, is one the
argument could change when it writes the same field of a variable that is or
holds a value of the same type: in `Cell`, `value < Store.Replace()` compares
the value from before the call though `Replace` writes that cell, and costs
nothing more when `Replace` writes another field. A receiver, an array and a `ref`
argument name storage, so only their index is evaluated before the call. The
index an assignment writes at, and what `+=` and its kind read of their target,
are evaluated before the value assigned. On the right of `&&` or `||`, in a
branch of `?:` or in a switch arm it is evaluated only when that side, branch
or arm is: the `&&`, `||`, `?:` or `switch` becomes a fixed local that an `if`
or a `switch` statement assigns in each branch. A default value a call leaves out
is evaluated the same way, as if the call wrote it after its other arguments:
`void Twice(u8 n = Count())` called as `Twice()` runs `Count` once, whether
the body reads `n` never, once or twice. If a default writes an earlier value
parameter, later defaults and the function body see the updated value. For
example, `u8 Sum(u8 x, u8 y = (x = x + 1)) => x + y;` called as `Sum(n)` with
`n` equal to 2 returns 6 and leaves `n` equal to 2.

A parameter is the value at the call, not the argument's expression. An
argument without effects that reads a variable some function writes, such as a
field the helper's loop changes, or the target's state, such as
`Input.IsDown(Button.A)`, is held in the same fixed local when the body reads
the parameter after something that can change what the argument reads; a read in
a loop counts as after when anything in that loop can change it. So
`WaitFor(Input.IsDown(Button.A))` waits on the press that was there. Constants,
variables nothing writes, a local of the caller or a by-value scalar parameter
of its function that the helper writes through none of its other parameters (a
`ref` or a receiver), an argument read once before anything
changes it and one whose loop changes nothing it reads are still substituted by
name, at no cost. A `ref` or aggregate parameter of the caller's function may
alias what the helper writes, so it counts as a variable. The body's writes to
the parameter itself are no change to what it reads. A by-value parameter is a
copy, as in C#: a helper that writes it (`n = 5`, `n += 1`, `n++`, or a
receiver call that writes its receiver, `n.Grow()`) never changes
the caller's variable, because the argument, a constant or an expression
included, and an omitted default, is held in one fixed local per call; a helper
that does not write its parameter pays nothing. To give a new value back, a
scalar or a struct, the helper returns it: `Box made = Boxes.Make(13, 20);`
builds the box the helper returns from a local of its body right in `made`.
`ref` changes the caller's storage for aggregates.
Where the call
cannot store a local (see above), an argument that must be held is an error, as
one with effects is.

On an `extern` declaration, as the SDK's scene queries are
(`pure extern bool portable2d_world_is_active(i16 scene);`), `pure` is the only
way to say that calling it writes nothing, and means only that: it may read state that changes
between statements, such as the controller or the scene. Within one statement
a pure call may be evaluated zero, one or several times, so a helper may read a
pure argument as often as it likes; it is never cached, folded or hoisted across
statements, loop iterations or a frame wait, so
`while (!Input.IsDown(Button.A)) { Video.WaitVBlank(); Input.Poll(); }` reads
the button on each pass.

Use `ref` when a helper may mutate caller-owned aggregate storage:

```csharp
inline void MoveRight(ref PlayerState player)
{
    player.x += 1;
}

MoveRight(ref player);
```

You can pass a writable element directly, as in
`total += Contacts(ref slots[i]);`, or through a `ref` local. The helper uses
the element selected when the call starts, even if it changes `i`. The index
runs once and the slot stays in place.

A method declared `ref T` returns storage, not a value: its body names a
variable, a field or an element with `ref`, and each call is that storage,
written where the call is, so it is read, written, called on, passed with `ref`
and aliased as the storage is, at the cost of writing it by hand. An interface
requirement may return `ref T`, so its member bodies reach each type's state
through one accessor:

```csharp
struct Pool
{
    Bolt bolts[3];
    ref Bolt At(u8 slot) => ref bolts[slot];
}

pool.At(i).x += 2;
pool.At(i).Move(1);
```

A free helper whose first parameter starts with `this` can be called with
receiver syntax. The call is resolved statically; it adds no vtable or object
identity. Such a helper is a member of its receiver's type under the name its
author wrote, wherever its namespace is: `plain.Touch(1)` reaches a `Touch`
that a library in physical namespace mode declares, without a `using` of its
namespace. When two namespaces each declare one of that name for the same
type, a call through a value is ambiguous and the error names both; call the
one you mean directly, as `First.Touch(plain)`, or `global::Touch(plain)` for
the game's own in the global namespace.

## Source organization

A project manifest lists source files in compilation order and may build one or more targets:

```json
{
  "targets": ["gb", "nes"],
  "outputs": {
    "gb": "bin/game.gb",
    "nes": "bin/game.nes"
  },
  "packageSources": ["https://api.nuget.org/v3/index.json"],
  "sources": [
    "src/main.rcs",
    "src/player/State.rcs",
    "src/player/Rules.rcs"
  ],
  "sdkDependencies": {
    "RetroSharp.Portable2D": "0.1.0"
  }
}
```

Use the SDK version generated for your installed tool or template. Projects can
also declare `rootNamespace`, `sourceRoot`, and `namespaceMode: "physical"`.
By default all files share top-level declarations in the global namespace.
A library `import` makes the library available to the project. A `using`
directive opens a namespace only in the file that contains it, in either mode.

In physical namespace mode, folders below `sourceRoot` become namespace
segments. Top-of-file `using Root.Player;` directives open those namespaces
without creating runtime namespace objects. Top-level types, functions and
constants belong to their file's namespace and are named directly within it or
from a file that opens it.

Local reusable source packages use `libraryPaths` plus `libraries`. Versioned
source packages use `packageDependencies`; source-plus-plugin SDKs use
`sdkDependencies`.

## Advanced zero-cost abstractions

The language also supports static interfaces, closed generics, and
nominal fixed-layout unions. They are specialized and erased before SDK or
target lowering:

- Interfaces are compile-time conformance contracts, not runtime values.
- Generics must close over known concrete fixed-layout types. A `const`
  parameter takes a byte constant instead, such as the capacity in
  `Pool<Crawler, 4>`.
- A union stores a byte tag plus one overlapping payload large enough for its
  largest declared case.
- Union `switch` patterns are exhaustive and provide zero-copy views of the
  selected payload.

These features are useful for fixed state machines and reusable game logic, but
their constraints are stricter than managed C#.

## Coming from C#

The syntax is C#-like; the machine has no heap, so what needs one is missing.

| In C# | In RetroSharp |
| --- | --- |
| `new Player()`, a reference to an object | Declare a struct value with `Player p;` or `Point o = { x: 8, y: 16 };`. Storage is fixed and has no identity. To copy a struct, declare it with an initializer and assign it afterwards. |
| `string`, `char` | No run-time text. A `string` is compile-time only: it selects code or names a resource (see [Strings](#strings)); show digits as tiles (see [text and numbers on screen](Portable2DText.md#text-and-numbers-on-screen)). |
| `$"..."` | Passed to a call that takes text, it writes its parts in order with no string built (see [Interpolated text](#interpolated-text)); it cannot be stored. |
| `int`, `long`, `uint`, `float`, `double` | `u8`, `i8`, `u16`, `i16`, `bool`. Wider or fractional values are not supported. |
| `var` | `let` (immutable local) or an explicit type. |
| `null`, `T?` | No null. Use a flag or a sentinel value. |
| `List<T>`, `T[]` of runtime length, jagged arrays | A fixed array `u8 a[4]`, or a fixed collection such as `ActorSlots`. The length is a compile-time constant. |
| `foreach` | `for (u8 i in 0..4)` or a C-style `for`. |
| `try`/`catch`/`throw` | No exceptions. Return a value or test a condition. |
| Lambdas, `delegate`, events, `async` | None. Call a named helper directly. |
| `virtual`, `abstract`, `override`, inheritance | A struct cannot inherit another struct. It may list static interfaces, which are resolved at compile time. |
| `interface` as a value, `is`, `as`, `typeof` | An interface is only a conformance contract for generics. No type tests. |
| Constructors, properties, `readonly`, `public`/`private`, `operator` | Initialize fields with `{ x: 1 }` or in `Start`; use plain fields and `inline` methods; no access modifiers or operator overloads. |
| A static field initialized from a computed value | A static field starts at zero or at a constant; assign a computed value in a function. |
| Recursion | Rejected: locals live in fixed storage. Write a loop. A default value runs where a call leaves its argument out, so a call it makes counts as that caller's, and a default that needs itself is rejected too. |
| `ref`/`out` on any variable | `ref` only on aggregates (structs). Return a scalar instead of `out`. |
| `x++` inside an expression | `++` and `--` are statements. |
| `(a, b)` tuples, the `default` literal and `default(T)`, `goto`, `params` | None. Use a struct. |
| `namespace Name { }` blocks | The project manifest's `namespaceMode: "physical"` makes folders the namespaces. `using` opens them. |
| Reflection, boxing, GC, LINQ | None, by design. |

Raw pointers and `ptr<T>` remain internal; public game code uses SDK resources
and fixed aggregates. SDK and target capability checks can also reject valid
syntax when a game exceeds a hardware budget or asks for an unsupported
operation.

For target-independent game operations, continue with the
[Portable2D SDK reference](Portable2DSdk.md).
