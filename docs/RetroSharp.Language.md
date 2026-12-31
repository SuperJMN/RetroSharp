# RetroSharp Language Specification (Preview)

[Documentation home](README.md) · [Getting started](GettingStarted.md) ·
[Everyday language reference](LanguageReference.md) ·
[Portable2D SDK reference](Portable2DSdk.md)

This document captures the current design decisions for RetroSharp, a
C#-inspired language targeting 8-bit systems with zero hidden runtime. It
focuses on explicit cost, portability, and predictable code generation.

Status: preview. Top-level import declarations for built-in compile-time
libraries, type aliases, top-level and block-local numeric constants with
optional type annotations, `const` arrays of byte-sized elements placed in ROM,
`sizeof(type)`, `offsetof(type, field)`, `countof(array)`, top-level enums,
`static class` declarations with `const` members and `static` methods
for zero-cost constant groups, plain local structs with named, shorthand, and
optional type-named initializer lists, `.` member access, fixed-size local
arrays of scalar values or mixed-width structs, initializer lists for scalar
value arrays and mixed-width struct arrays, initializer-inferred lengths for
value arrays, constant or runtime index access, struct-array field access such
as `actors[i].x`, explicit casts, byte and direct 16-bit
arithmetic/compare/assignment, bitwise compound assignment, statement-only
`++`/`--`, `if`/`else if`/`else`, no-fallthrough `switch` with multi-value and
half-open range cases, half-open range membership expressions, `while`,
`do while`, short-circuit logical conditions including unary `!`, byte-backed
conditional value expressions with `condition ? whenTrue : whenFalse`, C-style
`for` loops, half-open range `for` loops, `break`/`continue`, and inline helper
functions with parameters, named arguments, default parameter values, single
return expressions, `=>` expression bodies, or the bounded statement-bodied
result form described below are implemented for the front-end and the current
cartridge targets. Public gameplay source should stay at the
SDK/resource level rather than exposing raw buffers, hardware addresses, or
pointer member access; the remaining ABI work is an internal SDK/backend
addressability policy.

Zero-cost static interfaces, closed generics, and nominal
fixed-layout unions are also implemented for every cartridge target. Interfaces
and generics are compile-time capability contracts specialized to concrete
structs, or conforming nominal unions. Unions lower to a byte tag plus
overlapping fixed payload storage. All three surfaces are completely erased
before SDK or target lowering and introduce no managed runtime values.

---

## 1. Goals and non-goals

- Zero-cost abstractions: no GC, no heap allocation, no exceptions, no reflection.
- Deterministic, explicit semantics suitable for the current targets: LR35902, Z80, 6502 and 68000 processors.
- Portable core + platform intrinsics. Clear ABI per backend.
- C#-inspired surface where it does not hide cost: C# is the model, and the language departs from it where a form of its own is better, for instance clearer, safer or cheaper.
- Cost warnings: a construct that compiles at a significant cost is named in a
  warning that quotes it and gives its cost and a cheaper form. The frontend
  reports it the same way on every target, and `retrosharp build`,
  `retrosharp check` and the editor place it at the construct as they place
  errors (`path:line:column: warning RS1234: message`). A warning never fails
  the build.

Non-goals:
- Managed object features (heap-backed objects, RTTI, implicit object identity) or dynamic features (LINQ/dynamic/reflection).

---

## 2. Canonical primitive types

Canonical types in the core:
- i8, u8, i16, u16, bool
- ptr<T> is reserved for internal/backend-facing addressability policy, not for public gameplay APIs
- struct, enum (plain aggregates)
- `type Name = ExistingType;` aliases for source-level intent without layout changes
- Top-level and block-local `const` declarations for symbolic compile-time values, and `const` arrays for read-only byte tables in ROM (section 3)

Rationale:
- Width and signedness are explicit; maps 1:1 to 8/16-bit registers.
- Simplifies ABI and codegen; avoids surprising promotions.
- Type aliases are normalized to the underlying type before semantic lowering and target codegen. They do not create new runtime types, storage, casts, or dispatch.
- An alias may name another alias declared before or after it. Aliases that name each other, directly or in a type
  argument (`type A = B; type B = A;`, `type A = Box<A>;`), name no type: RS1124 at the first of them names them.
- `union Name(Case1, Case2);` declares a nominal closed alternative over distinct fixed-layout case types. It is not an anonymous `A | B` type and does not create inheritance or a managed wrapper.
- `sizeof(type)` is compile-time only. It currently returns 1 for `i8`, `u8`,
  `bool`, and enums whose values fit 0..255; 2 for `i16`, `u16`, other enums,
  and reserved internal `ptr<T>` types; and the sum of field sizes for plain
  struct types (a struct's instance fields: its constants, static
  fields and methods take none), a value every check reads.
- `offsetof(type, field)` is compile-time only. It returns the byte offset of a direct field in a plain struct using the same layout as `sizeof`; nested field paths remain planned.
  Both stand wherever a constant may, the length of a struct's array field included
  (`struct R { u8 more[sizeof(u16)]; }`).
- `countof(array)` is compile-time only. It returns the declared element count
  of a visible fixed array, including a field such as `game.board` or
  `value.items` where the receiver's concrete type determines the field. A
  same-named field on another type cannot change the result. It may stand
  wherever a constant may, a struct field's length included
  (`u8 cells[countof(Game.board)];`).

Frontend sugar (aliases), optional:
- byte → u8, sbyte → i8, ushort → u16, short → i16
- `int`, `uint` and `long` are not types: naming one is the error of an undeclared type.

Literals:
- Current support: decimal (`42`), hexadecimal (`0x2A`), binary (`0b1010_0000`),
  `_` separators, and width suffixes (`255u8`, `-1i8`, `0x1234u16`,
  `0b1010_0000u8`) in integer literals. These are source-level forms for the
  same integer value and lower to the same constants or immediates as unsuffixed
  decimal.
- Comments are discarded by the lexer before parsing. Both line comments (`// ...`) and non-nesting block comments (`/* ... */`) are zero-cost source documentation and do not affect emitted bytes.
- An unsuffixed literal takes its type from where it stands: an explicit declaration or expression lowering supplies the storage context, and an untyped `let` or `const` follows the rule below.
- An integer value goes without a cast into a type that holds every value of
  its own type (a `u8` into an `i16`). Into any other integer type it goes
  without a cast only when its fit follows from what the reader sees in the same
  function: a constant, an enum member or a const array's element at a constant
  index included (judged by its value, by the rules below); a `for` variable that
  counts up from a constant, by a constant step, while it is below a constant (a
  range `for` included), inside a body that does not write it; a mask `e & K` (0
  to `K`) or a modulo `e % K` (0 to `K - 1`, or from `-(K - 1)` when the
  operation is signed) by a constant `K`; or a local or parameter compared with
  constants in an enclosing `if` (`<`, `<=`, `>`, `>=`, `==`, joined by `&&`)
  that neither the condition nor the guarded block writes. What another function
  does, a global, a `ref` local and a local the function takes by `ref` give no
  such fact. A `?:` or `switch` value is judged arm by arm. A compound assignment
  `x op= v` converts nothing when `x op v` has `x`'s type (`flags &= ~Hazard` or
  `x <<= w` on a `u8`); otherwise it stores `v` into `x`'s type, as C# judges it:
  `speed -= Friction` over a `const i16 Friction = 1` needs nothing; one whose
  `x op v` mixes `i16` and `u16` is that operation's error (below).
  Anything else is error RS1144, which says why and what to write: a cast such as `(u8)value`,
  which keeps the bits `u8` holds, a range check in an enclosing `if`, or a
  wider destination.
- An arithmetic operation or a comparison is 16-bit when an operand is: a value
  of type `i16` or `u16` (a variable, field, element, cast, or the result of a
  helper declared to return one, whether it has a block or an `=>` body; an SDK
  intrinsic declared `extern` is not such a helper, so a direct call to one
  keeps a byte comparison), or an integer constant that fits no byte (outside
  `-128..255`). So `512 - step` over an `i8 step` is the 16-bit value 513 when
  `step` is -1, a byte compared with `300` is compared at 16 bits, and
  `Identity(w) == 0` over an `i16` helper compares both bytes. A comparison of a
  signed byte (an `i8` value, or byte arithmetic over one, such as `m + 0`) with
  an unsigned byte that may exceed 127 (a `u8` value or unsigned byte
  arithmetic, or a constant `128..255`) is also 16-bit and signed, since no byte
  holds both ranges: `m < 200`, `m + 0 < b200` and `m != 255` are true for an
  `i8 m` of -1. A negative constant compares the same way, unless a cast gives
  it its own type: `b200 > -1`, `-1 < b200`, `b200 != -56` and `b200 > -300` are
  true for a `u8 b200` of 200, while `b200 > (u8)-1` compares with 255. No
  16-bit comparison holds a `u16` and a negative value, nor a signed value (`i8`
  or `i16`) and one above 32767, so such a comparison with a constant has a
  fixed answer, decided at compile time from the value the constant's casts
  give it: a `u16` is above every negative constant, so `w > -1`, `-1 < w`,
  `w != -1` and `w > (i16)-1` hold for a `u16 w` of 65535 and `w == -1` does
  not, and a signed value is below every constant above 32767, so `n < 40000`,
  `40000 >= n`, `n != 40000` and `n < (u16)40000` hold for an `i16 n` of -1 or
  32767, and `n == 40000` does not, even for -25536, whose bits are 40000's.
  `w > (u16)-1` compares with 65535 and `n > (i16)40000` with -25536. A
  signed value against a `u16` value compares both values, as in C#: the
  signed one's sign is tested first, so a negative one is below every `u16`,
  and one of 0 or more compares with the `u16` unsigned. So `n < w`,
  `w > m` and `n != w` hold for an `i16 n` or `i8 m` of -1 and a `u16 w` of
  40000 or 65535, `n == w` does not, and `p < w` holds for an `i16 p` of 1000
  (`100i16 < w` too). When
  neither operand is a word, as in
  `m + 0 < b200`, each operand is the byte it gives: arithmetic wraps at 8 bits
  and then extends by its sign, as a byte variable holding it would, so with
  `i8 p = 100` and `u8 b100 = 100`, `p + p` is -56 whether it meets `b100`,
  `200` or another operand, and with `u8 big = 200`, `p > big + 100` is true
  since `big + 100` is 44. When an operand is a word, byte arithmetic in the
  comparison computes at 16 bits instead, so `w < s + 1` over a `u16 w` and a
  `u8 s` of 255 compares with 256. Byte arithmetic with such a constant gives an
  `i16`, or a `u16` when the constant fits only a `u16` (above 32767), whatever
  the sign of the other operand, and means the same written in place as through
  a `let`: `s - 300 < 0` over a `u8 s` is true when `s` is below 300.
- Relational comparisons (`<`, `<=`, `>`, `>=`) on the current cartridge targets
  are **signed** when either operand is signed (an `i8` or `i16` value, or
  arithmetic that computes as signed: one that gives an `i16`, or byte
  arithmetic with a signed operand, so `m + 0 < 5` is true for an `i8 m` of -1,
  as is `(c ? m : 0) < 5`, a `?:` being signed when an arm is), and **unsigned**
  otherwise, including arithmetic of `u8` values. A signed operand against a
  `u16` value tests its sign first, as above, and a signed operand against a
  constant above 32767 has the fixed answer above, so `s - 300 < 40000` is true
  for a `u8 s` below 300, as is `s + 300 < 40000`. Signed lowering
  flips the high/sign byte (`XOR/EOR $80`) before the same unsigned
  compare/branch; equality (`==`, `!=`) needs no flip.
- Explicit casts use `(type)expr`. In the current cartridge targets they are
  validated against supported scalar local types and then lower in the requested
  storage context: byte contexts read the low byte, while 16-bit storage
  contexts zero-extend or sign-extend byte casts according to the cast type.
  Runtime-valued casts are unchecked. A cast to `bool` accepts only a `bool`
  operand or the literal `0` or `1`: `(bool)x` over an integer is a compile
  error that asks for a comparison such as `x != 0`, because a `bool` is always
  0 or 1 (section 5).
- A cast to `u8`/`i8`/`u16`/`i16` is how a bit pattern is written, as in C#: it
  accepts any value of the type's width (allowed `-128..255` for 8-bit,
  `-32768..65535` for 16-bit) and gives the value of its type, so `(i8)0xFF` is
  -1 and `(u8)-1` is 255. A constant that fits no value of the width is a
  semantic error, as in `(u8)300`. A cast of a constant is a constant, so
  `const i8 Mask = (i8)0xFF;` is valid.
- Storing a compile-time constant value in a declared integer destination checks
  the exact range of its type: `u8` `0..255`, `i8` `-128..127`, `u16`
  `0..65535`, `i16` `-32768..32767`. A literal that does not fit is always an
  error (`i8 mask = 0xFF;`, `u8 x = -1;`, `i16 a = 40000;`), and the error names
  the destination and says what to write:
  `Constant 300 does not fit u8 'p.X' (allowed 0..255). Use a value in that range, or store it in a wider type.`,
  or, when the value fits the type's width, the cast:
  `Constant 0xFF does not fit i8 'mask' (allowed -128..127). Write (i8)0xFF to store its bit pattern, or store it in a wider type.`
  The value is any constant the compiler knows at the store, not only a literal:
  a named constant (`const Big = 300u16; u8 x = Big;` is rejected as
  `Constant Big (300) does not fit u8 'x' ...`; a local or parameter that hides
  the constant is not one), arithmetic, a cast or a `?:` over constants. A `?:`
  whose condition is not constant checks each branch as a store of its own
  (`x = c ? 300 : 0;` is rejected); a constant `?:` is checked by its value, and
  the suffix of each of its branches by its own range. A suffixed literal holds
  what its suffix type holds wherever it stands, in a store or in an expression:
  `a == 255i8` and `w + 300u8` are errors, and the message says to write
  `(i8)255` for a bit pattern. A suffix that differs from the destination is
  reported as
  `Integer literal 5u16 has suffix 'u16' but is stored in u8 'a'. Write 5 or 5u8.`
  A suffixed literal gets one message: its own range error when it does not fit
  its suffix type, otherwise the suffix message, whose advice is the bare value
  when the destination holds it, or `Write (u8)-128` for its bit pattern, as in
  `u8 x = -128i8;`. The check covers every store: scalar locals and top-level
  declarations, `const`, default parameter values, fixed-array and struct
  initializers, a plain `=` assignment to a local, a field or an array element
  (also a struct initializer assigned to one, as in `p = Point { X: 300 };`), a
  call argument and a returned value; `u8 a = 0; a = 300;` and `p.X = 300;` are
  rejected like `u8 a = 300;`, and so is `a += 300`, whose operand is stored
  into `a`'s type since `a + 300` leaves it. A `let` is not checked, since its type follows its value.
  An unannotated `let` or `const` initialized with a single width-suffixed
  integer literal (optionally signed), such as `let distance = 300u16;` or
  `const Big = 1000u16;`, infers its type from the suffix; the suffixed value is
  still range-checked against that width. If the destination has an explicit
  integer type, a suffixed literal initializer must use the same type, so
  `u8 value = 5u16;` is rejected instead of silently erasing the suffix. An
  untyped `const` takes the type of its value, as a `let` does, and its name
  then reads as the value it folds to: `const Big = 40000; let w = Big;` makes
  `w` a `u16`, `const F = true` is a `bool` and a local `const K = Tile.Brick` a
  `Tile`. An unannotated `let` initialized with unsuffixed integer constants
  only (a single literal, optionally signed, or arithmetic on such literals,
  which is folded) takes the smallest type that holds its value: `u8` for
  0..255, `u16` for 256..65535 and `i16` for a negative value, so `let v = 300;`
  and `let k = 200 + 100;` are `u16`s and `let n = -1;` an `i16`. A `?:` or
  `switch` expression whose arms are all such constants takes the smallest type
  that holds every arm, so `let z = c ? -1 : 0;` is an `i16`. `~` gives a value
  that depends on the width it is computed at, so it keeps its operand's type
  without its value: `~200` is a `u8`. A constant outside -32768..65535 in the
  arithmetic or the arms is rejected, as in `let a = s + 70000;`, and so is
  arithmetic or a comparison with one written in place, as in `s - 70000 < 0` or
  `s == 65538`. Any other `let` resolves its initializer before storage
  allocation: unambiguous `i16` or `u16` symbols, fields, indexed elements,
  helper results, casts, and arithmetic propagate that same word type, and a
  constant takes it too, so `w + 300` over a `u16 w` is a `u16`. With no such
  word-typed value, arithmetic with a constant outside -128..255 is an `i16`, so
  `let q = 512 + s * 8;` over a `u8 s` of 2 holds 528, or a `u16` when the
  constant is above 32767, which no `i16` holds, as in `let big = s + 40000;`. A
  word type that only constants give yields in turn to a word-typed value it
  meets, so `s + 300 + w` and `w - (s + 300)` are `u16`s. A shift takes its left
  operand's type, and a shifted constant the type it gives arithmetic, so
  `512 >> s` is an `i16` that yields in the same way, and a `?:` or `switch` arm
  counts with its own type, so `c ? -1 : s` is an `i16`. No byte holds both an
  `i8` value and an unsigned byte that may exceed 127 (a `u8` value or a
  constant `128..255`), so a `?:` or `switch` that selects the two is an `i16`
  that holds each arm as it stands, in place as through a `let`: `c ? m : big`
  is -1 or 200 for an `i8 m` of -1 and a `u8 big` of 200, and it yields to a
  word-typed value as a constant's word type does, so `(c ? m : big) + w` over a
  `u16 w` is a `u16`. As in any selection of a word, byte arithmetic in an arm
  then computes at 16 bits, so `c ? m : big + big` can be 400, and a byte
  destination takes its low byte. This is the type the `let` stores; the same
  arithmetic compared in place follows the signedness rule above. Expressions
  with no word-valued operand and no such constant remain byte-backed. Mixing
  `i16` and `u16`, or using an expression whose scalar type cannot be proven,
  produces a deterministic diagnostic and requires an explicit cast; this holds
  written in place as well, so `a + b` and `b + a` over an `i16 a` and a `u16 b`
  are both rejected, and a `?:` over a word compares in place as the `let` of it
  would. A compound assignment is the operation it does: `a += b` gives the
  error of `a = a + b`, and that error alone. A mask has the type of its operand, with no byte special case:
  `(w & 0xFF) * 2` over a `u16 w` of 200 is 400, as through a `let`. This is
  static storage selection only; it adds no runtime type information or implicit
  target-dependent width.

---

## 3. Structs, enums, and memory layout

- struct: plain aggregates with explicit fields. No implicit padding unless requested.
- Names that begin with `__rs_` belong to the compiler and the SDK: the
  compiler names what it generates in the program with them, such as a
  receiver method two types share or a generic specialization, and the SDK's
  library source declares its internal state and services with them. A
  declaration of any kind in the project's source whose name begins with
  `__rs_` (a function, type, field, member, constant, parameter or local) is an
  error (RS1014) at its name, which says to rename it, so a name the compiler
  makes never meets one of the author's. On NES, remove any function attribute
  whose name starts with `__rs_nes_`. The compiler reserves these names and
  reports RS1014 on the attribute.
- The members of a struct share one name space, as in C#: a field,
  constant, const array, static field, method or static method named like a
  member written before it in the same type is an error (RS1011) at the later
  one, which says to rename it. Two instance methods, or two static methods, of
  one name of which one carries `[target(...)]` are variants, checked after
  target selection (section 7); an instance method and a static method of one
  name are an error, variants or not.
- A parameter named like an earlier parameter of the same list, in a
  function, method, receiver function (its `this` parameter included),
  extern or interface member, is an error (RS1015) at the later one, which
  says to rename it, as C#'s CS0100.
- Current cartridge-target support: local structs with scalar fields lower to
  adjacent local storage slots. `u8`, `i8`, `bool`, and enums whose values fit
  0..255 reserve one byte; `u16`, `i16`, and other enums reserve two
  little-endian bytes. Named initializer lists such as
  `Vec2 position = { y: seed + 1, x: 2 };` zero-fill through the same
  declaration path, then emit direct field stores in declaration order; omitted
  fields remain zero. A field shorthand such as `{ x, y: seed + 1 }` is parsed
  as `{ x: x, y: seed + 1 }`. The optional type-named spelling
  `Vec2 position = Vec2 { y: seed + 1, x: 2 };` is a parser alias for the same
  initializer, not a constructor or allocation form.
- Assigning a whole struct value, such as `q = p;`, `holder.pt = p;`,
  `points[i] = p;` or `holder.points[i] = holder.points[j];`, copies it field by
  field in declaration order, a union field as its tag and payload bytes. The
  frontend expands the assignment into the field stores a developer would write
  by hand
  (`holder.points[i].x = p.x; holder.points[i].y = p.y;`), also inside a struct
  method that names the array as an implicit field, so it costs exactly what
  they cost. A copy of 16 bytes or more (4 to 6 bytes of code per byte copied
  on the 8-bit targets) triggers a cost warning at the assignment, quoted as the
  author wrote it (inside a struct method, without the implicit receiver) and
  with the function that holds it, such as
  `'q = p' in function 'Main' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.`
  A method is named as its author writes it: `B.Sync` for a method two structs
  declare, `Geometry.Move` for a static method. The source is a local,
  parameter, field or array element of the same struct type; a value of another
  type is reported at the value (RS1104), as any store is. An index stays where
  it is when no store of the copy can change it: constants, variables,
  arithmetic over them, and fields or elements outside the value being written. Any other index, such as a call
  (`points[rng.NextByte()] = p;`) or a field of the element being written
  (`points[points[0].x] = p;`), is evaluated once, before the stores, into a
  compiler-owned local, which costs that local's RAM and one store, unless it
  is a call whose value is a constant (the call-folding rule), which is that
  constant, with no local; when a
  source index is stored this way, every non-constant target index is stored
  first, so the target is still selected before the source. That local takes the
  declared type of a field or element the index reads, or otherwise the type
  `let` gives the index; an index `let` cannot type, such as arithmetic over an
  element of an array field (`h.points[h.points[3].x + 1]`), is reported at the
  index: store it in a local first or cast it. A struct with a nested
  struct or array field cannot be copied whole yet and is reported at the assignment; copy
  its fields one by one. A declaration initialized from another struct
  (`Point q = p;`) is not copied this way.
- Assigning a struct initializer, `target = T { ... };`, builds the value in the
  target: the target is a variable, a field, or an element at a constant or
  runtime index (also a `ref` parameter or an implicit field in a struct method),
  `T` is the target's struct, and the frontend expands it into the
  stores a developer would write by hand, one per field in declaration order.
  This is not a partial update: a field the initializer omits is set to zero (a
  scalar to 0 or `false`, a nested aggregate or array field cleared), as in a
  declaration `T x = { ... };`, so `enemy = EnemyState { x: spawnX };` also
  resets every other field of `enemy`. A field the initializer sets is stored
  once, and an omitted one once, with the constant zero, so it costs exactly
  what the hand-written stores cost. The initializer sets scalar fields only
  (the rules of a declaration's initializer: an unknown field, one written
  twice, and an array or aggregate field are reported, each with the fields it
  can set); assign an array or aggregate field in a statement of its own after
  it. The stores come one after another, so a value that may read the target is
  evaluated first into a compiler-owned local, in the order written, and listed
  in the build report's `compilerStorage` ("value of field ... read before the
  target changes"), unless it is a call whose value is a constant (the
  call-folding rule), which is stored as that constant, with no local; every
  other value is stored directly, so in
  `p = Point { x: p.y, y: p.x };` both values are those of `p` before the
  statement. The rule is the one the index of a struct copy follows: a value may
  read the target when it calls a function (whose body can read any variable),
  reads a field or element under the target's path (any element of an array
  counts for any other), or reads through another `ref` parameter, or a global
  or static field, while the target is reached through a parameter, since that
  parameter may name the same storage (`Swap(ref g, ref g)`, or `Set(ref g)`
  whose value reads `g.y`). A read of another field of the same variable, such
  as a sibling field of a struct method's receiver, or of a local of the helper
  itself, costs no storage. For a fixed union, `phase = PlayingPhase {};` or
  `phase = Walking { x: 3 };` assigns that case: its fields, the payload bytes
  no field covers cleared, and the tag last. A struct with a union field takes
  the union in its initializer as a declaration does (`s = S { b: 3, u: w };`).
  `T { ... }` is a statement-level form, not an expression: an untyped
  `x = { ... };`, an argument, a returned value and a compound assignment such
  as `+=` are reported with what to write instead (`target = T { ... };` in a
  statement of its own), a type that is neither the target's nor a case of the
  union is reported naming both, and `this = T { ... }` and an initializer as
  the result of an inline helper are not supported. The old form with a
  declaration and a copy (`PlayingPhase playing; phase = playing;`) still works.
- Current cartridge-target support: local fixed-size arrays of scalar element
  types use declarations such as `u8 values[4];` or `u16 distances[4];` and may
  use initializer lists. Initializer declarations can omit the length as
  `u8 values[] = [1, seed, seed + 1];`; the parser infers the fixed length from
  the listed element count before semantic and target lowering. Constant element
  access lowers to direct adjacent storage slots; runtime index access computes
  `base + index * sizeof(element)`. Local fixed-size arrays of structs support
  mixed-width scalar fields, for example
  `struct Actor { u16 worldX; u8 y; } Actor actors[8];`, and so do array fields
  of an aggregate, such as `T slots[N]` in `ActorSlots<T, N>`. An element may
  hold another struct as a field, as
  `struct Shot { SubpixelShot8 flight; u8 age; }` does: its fields are laid out
  in the element in declaration order, where the nested aggregate's own fields
  take its place, so the element has the bytes, stride and cost of one with
  those fields written into it by hand, and `shots[i].flight.x` is a field like
  any other (#1311). Every target shares this one layout. An element cannot yet
  hold an array field, directly or in a nested aggregate, nor a nested aggregate
  that holds a union field. RS1152 points to the field to move into a separate
  array. Runtime field access computes `fieldBase + index * targetStructStride`.
  An assignment to a runtime-indexed element or field takes the same right sides as a field, such
  as `walkers[i].y = walkers[i].x + 3;`, `walkers[i].x += speed;` or
  `walkers[i].y = walkers[i].z + (Input.IsDown(Button.A) ? 1 : 0);`, and 16-bit
  elements and fields take `=`, `+=`, `-=`, `&=`, `|=` and `^=`; so a receiver
  method called on `walkers[i]` behaves as it does on a field. The index is
  evaluated once before the right side. A compound assignment also reads the
  old element value before evaluating the right side. A call on that side can
  change the index variable or the element, and the final store still uses the
  captured index and value. On Game Boy, Master System and Game Gear, the
  compiler computes addresses in HL and keeps live operands in
  registers or fixed storage. An indexed store can compute the address again
  from the saved index. On NES a method call on an element keeps the element's
  offset in a zero-page byte for the whole call when its body accesses the
  element on every path at least twice, so each access loads X with `LDX zp`, 3
  cycles and 2 bytes, instead of the index, its multiply and `TAX`, and a 16-bit
  element or field compared with a word is read at its address,X
  (`NesTarget.md`, Array Element Access). On NES the element is addressed
  through X: a right side that leaves X alone is combined with X loaded, with
  the same 16-bit constant and word-variable forms. When neither a byte right
  side that needs X nor the index has side effects, the value is computed first
  and waits on the stack while X loads, `pha`/`pla`, 2 bytes and 7 cycles. Any
  other right side that needs X, and every 16-bit one, runs after X loads,
  between `txa; pha` and `pla; tax`, 4 bytes and 11 cycles; a byte value crosses
  `pla; tax` in Y, `tay`/`tya`, 2 more bytes and 4 cycles, and a 16-bit value
  goes through the word scratch. A statement-bodied value helper, such
  as `rng.NextByte()`, may be the right side too: its value is computed before
  the statement into a compiler-owned local (§11), so
  `walkers[i].y = rng.NextByte();` costs what storing it in a local by hand
  costs. Per-element initializer lists such as
  `Actor actors[3] = [{ x: 1, active: 1 }, { y: seed + 1 }];` zero-fill the
  whole array, then emit direct field stores for listed fields; omitted fields
  and omitted trailing elements remain zero. `countof(values)` folds to the
  declared or inferred element count before target lowering. There is no heap
  allocation, implicit bounds check, implicit index mask, hidden helper, or
  array object. A constant index outside the array, of any array, variable or
  `const`, is an error at the index (RS1136) that names the array as written,
  the index and the length, as in
  `Index 5 is outside array 'A.arr', whose 3 elements are 0..2.`; inside a
  generic, an index or a length over a `const` parameter is judged in each
  instantiation (`a[N]` with `u8 a[N]`), and an index that is constant only
  once calls fold, such as `a[Size<S>()]` or a value helper's argument, is
  judged by the same rule at the index as written. So is an index a call's
  arguments make constant in a function's body, `Store.arr[i]` in
  `void Put(u8 i)` called as `Put(5)`, whether the target expands the call or
  not, at the function's index with a note at each call on the way to it (at the
  call, for a library's function); an arm or a statement that the call's
  constants leave out, as after `if (i >= 3) { return; }`, is not judged. An array is read and written one
  element at a time: its name, whatever names it (a local, a const array, a
  static field `A.arr`, a field `s.arr`, a field of a type parameter's value in
  an instantiation), is no value, and only an element's base (`a[i]`,
  `s.arr[i]`), `countof(a)`, a fixed-size array parameter (`Sum(a)`,
  `Copy(a, ref b)`), a text-sink `Value` hole that accepts an array
  (`$"{row0}"`), and `ref` take it whole (a `ref` of a whole array for a
  non-array `ref` parameter has its own error, which says to alias one element). Read, stored, compared,
  computed with, passed, returned, written or reached through (`ps.x`,
  `ps.Get()`), it is an error at the name (RS1138), as in
  `Array 'a' can only be read or written one element at a time, as in 'a[index]'.`;
  a const array's is `Const array 'Steps' can only be read one element at a time, ...`,
  and a const array written whole gives the error of a write to its elements
  (RS1139). An array declared with one value instead of an array initializer,
  `u8 a[3] = 5;`, is the same error at the value.
- Current cartridge-target support: top-level enums use qualified member access
  such as `Tile.Brick`. Explicit members use their literal value; implicit
  members start at `0` or continue from the previous member. Enum declarations
  do not reserve storage. An enum is stored in the smallest integer type that
  holds all its values, by the rule `let` follows for constants: `u8` when they
  fit 0..255, otherwise `u16` when they fit 0..65535, or `i16` when one is
  negative and they fit -32768..32767 (#1890). That type is the enum's width
  wherever it is stored, compared, switched on, passed or returned, as in a
  local, a field, an array element or a parameter, and the width of `let` given
  one of its members, so `enum Big { A = 300, B }` keeps 300 and 301 in two
  bytes. An enum whose values no such type holds, such as one from -1 to 40000,
  is a compile error that names its range. The type is chosen before `sizeof`,
  `offsetof`, `countof` and const array elements fold, so an enum whose members
  use them is stored in a byte, and a value of it outside 0..255 is a compile
  error. An integer stored in an enum must fit that type as in any integer
  (section 2): with a `Tile` of one byte, `Tile t = 300;` and `Tile t = word;`
  of an `i16` nothing bounds are errors (RS1134, RS1144).
- An enum converts to and from an integer, so `u8 n = Tile.Brick;`,
  `Tile t = 1;`, `Tile.Brick + 1` and flags combined with `|` compile, but a
  value of one enum is never stored, passed or returned where another enum is
  declared, since the same member name can hold another value in each (#2421).
  The rule holds for each part of a value that keeps its enum: each branch of a
  conditional or `switch` expression and each operand of `|`, `&` and `^`, also
  in `|=`, `&=` and `^=`, so `B v = c ? B.P : A.Y;` and `v |= A.Y;` are errors,
  and a `let` holds the enum of its value (a member, a cast to the enum, a call
  that returns it, or a `?:`, `switch`, `|`, `&` or `^` over values of that one
  enum), while one whose value mixes two enums, as `let a = c ? A.X : B.P;`, is
  an error at its declaration. It holds for a call of a function or a method,
  also one reached through an interface parameter, a type parameter or a union.
  It holds however the enum is stored: one with a value outside 0 to 255 is
  stored as a `u16` or an `i16` and computes as one, but stays its enum (#2438).
  A game `enum Effect { Blink, None }`, which hides the SDK's `Effect`, passed as
  `Sprite.Draw(..., effect: Effect.Blink)` is an error at the argument that
  names both enums, the SDK's with its namespace, and says to write
  `RetroSharp.Portable2D.Effect.Blink`, the SDK's member of the same name. A
  value with no member of that name is told to write a member of the expected
  enum or, to keep its number, cast it, as in `let a = c ? A.X : (A)(B.P);`: an
  explicit cast, `(B)a`, converts a value of one enum to another by its number,
  not by its member's name.
- An `[opaque]` enum is a type whose values are no numbers, such as the SDK's
  `SpriteFrame`. It may have no members, as `[opaque] enum Ticket { }`. A number or a value of
  another plain enum converts to it with no cast, if it fits the type that stores
  it, so `SpriteFrame f = 2;` compiles, and a `?:` or a `switch` expression with
  one of its values beside numbers gives the opaque enum, as
  `let f = hurt ? 2 : walk;` does. A value of it is stored, passed, returned,
  compared with `==` and `!=`, also with a number or a value of another enum,
  and switched on by single values, and does nothing else as it is: arithmetic,
  an order comparison, a range of case values, an index or a condition is an
  error at the value (RS1149), a store in a number or in another enum is RS1104, and a range
  `for` over it is RS1135. A cast gives its number, `(u8)f`. It is stored as any
  enum, and costs nothing over the integer that stores it. C# needs a struct
  with a conversion of its own for this, and RetroSharp has no user-defined
  conversions.
- Current cartridge-target support: a fixed union reserves one `u8` tag at byte
  offset 0 and an alignment-1 payload region beginning at byte offset 1. The
  payload is exactly as large as the largest declared case; case fields overlap
  that region at their ordinary scalar offsets. `sizeof(UnionType)` therefore
  returns `1 + max(sizeof(case))`, a constant every check reads, as
  `sizeof` of a struct is: `u8 b = sizeof(Shape) * 100;` is an error when that
  is over 255. `offsetof(Holder, s)` of a union field `s` is the offset of its
  tag in `Holder`. Case declaration order assigns deterministic
  tags `0..N-1` and forward case references are allowed.
- Current cartridge-target support: locals, `Main`'s variables and the locals of
  inlined calls included, live at fixed addresses in the target's user-local
  reserve, with no stack frame. A declaration writes all of its bytes each time
  it runs, also on every pass of a loop body: a local without an initializer
  starts at zero, as do the fields and elements an initializer omits. Locals
  whose lifetimes do not overlap share bytes (#1433): a block, the body of an
  `if` or a loop, and each inlined call give their bytes back when they end, and
  the next sibling block or call reuses them, so a program needs the bytes of
  its deepest nesting of live locals, not their sum; the capacity report's
  `usedBytes` is that high-water mark. A local that is still live never shares
  its bytes, whatever nested blocks and calls run while it lives. A variable
  declared in `Main` outside every block lives as long as the program and shares
  its bytes with nothing, so the debugger sees its value at any time. A scene
  activation that cannot reach an `ActorSlots` pool it must empty, such as one
  declared in a block the request lies outside, is reported by Portable2D
  (`Portable2DActors.md`, "Spawning from Tiled"). A shared body, which calls from
  any depth reach, takes bytes no caller uses, and its parameter slots come
  before every other local. Using a
  variable after the block that declares it has ended is an error,
  `Use of variable 'x' outside the block that declares it.` Debugger symbol
  files and the runtime ABI list every local by its name, so two names may share
  an address; a local whose declaration reads the variable it hides is listed
  under the name the compiler gives it, such as `x::1`.
- Constant groups use a `static class` with `const` members, the idiomatic C#
  spelling for grouping related compile-time constants, for example
  `static class Level { const i16 Width = 48; const i16 PixelWidth = 384; }`.
  Access stays `Level.Width`, `Player.StartX`. A `static class` may only declare
  `const` members, static fields and `static` methods (instance fields or
  instance methods are rejected), and only its static fields take storage. It
  has no instances, so nothing is of its type: written as the type of a local,
  a parameter, a field or a global, as a type argument, a union's case or a
  pattern, it is an error at the type (RS1151). Its
  `const` members fold into literal expressions exactly like top-level constants
  and `enum` members, so they are zero-cost. As for any name, the innermost
  declaration wins: inside the scope of a parameter or local named like the
  struct, `Level.Width`, `Level.Clamp(x)` and `Level.count` are that variable's
  member, never the type's. Reserve `enum` for genuine enumerations of named
  alternatives of one logical type (`Tile.Brick`, `CollisionFlag.Solid`); do not
  use an `enum` as a grab-bag namespace for unrelated magnitudes.
- A struct or a static class may declare static fields, as in
  `static class Score { static u8 points = 5; static u16 total; static u8 history[4]; }`.
  Each is one variable for the whole program, at a fixed address the compiler
  reserves and shares between every function, as a C# static field is; no
  object, heap or hidden identity holds it. It starts, before `Main`'s first
  statement, at zero or at the constant its initializer gives: a literal, a
  constant or enum member, a constant expression over them, or an array or
  struct initializer of such values. An initializer the program computes, a call
  included, is an error, since no code runs before the field is read: assign the value in a
  function instead. A field takes storage and start-up code only when the code
  the target compiles names it: `Main` and the functions it reaches through
  calls, without the arms a constant condition removes. So a library's static
  fields cost nothing in a program that never calls the code that names them,
  and a field named only under `if (Tuning.Debug)` with a false `Debug` takes no
  byte (#2878). Its declaration is checked all the same (an initializer that
  fits the field's type, a struct array short enough); a type the program does
  not declare is reported only for a field the compiled code names, until #2882.
  Code outside the type names it `Score.points`, the type's own static and
  instance methods `points`, and a path goes on through it to
  members, elements, counts and methods as through a local, as in
  `Pools.shots.slots[i].Fire()` or `countof(Score.history)`. A parameter or
  local named like the type hides it, as in C#: `Score.points` then names a
  member of that local. So does the designation of a type pattern, as `Score` in
  `case Board Score { ... }`, within its case or arm. A static field may have
  any type a local may (a scalar, `bool`, an enum, a struct, a fixed
  union, or a fixed array of them), but not an interface, which has no storage:
  declare a named closed union whose cases implement it. A generic struct cannot
  declare one, since its closed types would share one variable. The build report
  lists each one it keeps in `compilerStorage` with its name and size (one of an
  empty struct, or an array of them, takes no byte and is not listed),
  diagnostics name it `Score.points`, and the symbol file and debugger name its
  storage `Score::points`, a name no local or member path can take (#2618).
- Top-level and block-local `const` declarations name numeric or boolean
  literals, earlier constants and enum members visible at that point
  (top-level and `static class` constants, const arrays and enum members may
  name one another in any order, as in `const i16 Lead = Follow.Lead * 2;`,
  `const Named = Level.Low;` or `enum Level { Low = Base }`, and those that
  name one another in a cycle are an error; inside a struct, in the initializers of
  its constants and const arrays, in the default values and in the bodies of its
  methods, a constant or const array of the type is named without the type, as
  in C#: a parameter or local of the same name wins over the member, a parameter
  or local named like the enclosing type hides the type's constants
  and const arrays where it is seen, as it hides its static fields, so
  `Level.Width` then names a member of that local, and the member wins over a
  top-level constant of the same name), `sizeof(type)`, `offsetof(type, field)`,
  `countof(array)`, simple integer constant expressions using arithmetic, shift,
  bitwise, comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`, yielding `1` or `0`),
  and logical (`!`, `&&`, `||`) operators, or conditional expressions whose
  condition and both branches are constants (the branch the condition does not
  select must be one too, as in C#), for example
  `const i16 Lead = Viewport.Height == 144 ? 12 : 36;`. Integer literals can use
  decimal, `0x` hexadecimal, `0b` binary, `_` digit separators, and `u8`, `i8`,
  `u16`, or `i16` suffixes. Their type annotation is optional because the value
  is folded into literal expressions before target lowering and does not reserve
  RAM or ROM storage by itself.
- A `const` array, such as `const u8 Steps[] = [1, 2, 4, 8];` or
  `const i8 Damped[9] = [-3, -2, -1, 0, 0, 0, 1, 2, 3];`, is a read-only table
  the compiler places in ROM (#1367). It is declared at the top level, in a
  block, or as a member of a type, as in
  `static class Pieces { const u8 Shapes[] = [4, 5, 6, 7]; }` read as
  `Pieces.Shapes[i]`. Its elements are `u8`, `i8`, `bool` or values of an enum
  stored in a byte, from 1 to 256 of them, each a constant expression as for a
  scalar `const`; a declared length longer than the list fills the rest with
  zeros. An element read at a constant index, such as `Steps[2]` or
  `Steps[countof(Steps) - 1]`, folds to its literal and costs what the literal
  costs, also in the value of another constant, as in
  `const u8 Third = Steps[2];`, and an array only read at constant indexes, or
  only in code the program never runs (such as a `[target]` variant of another
  target), takes no ROM. An element read at a runtime index is one indexed load from the table,
  with no call or helper: `ld e,a; ld d,0; ld hl,table; add hl,de; ld a,(hl)` on
  Game Boy, Master System and Game Gear, and `lda table,x` on NES. The index can stay in X
  across columns. Otherwise the compiler loads X directly or transfers A to X. On Game
  Boy the table stays in the fixed bank when other read-only data is banked, so
  no read switches banks. As for an ordinary array, a runtime index is
  unchecked: an index past the end reads the bytes after the table. An `i8`
  element keeps its sign in comparisons and when it is widened to 16 bits.
  Writing an element (`=`, a compound assignment, `++` or `--`; writing a scalar
  `const`, a type constant included, is an error too), using the array whole,
  and a constant index outside it are compile errors that say what to write
  instead. A runtime index that reads the same array, as in `Steps[Steps[j]]`,
  is a compile error for now (#1917): read the inner element into a local first,
  as in `u8 k = Steps[j];` then `Steps[k]`; another const array may appear in
  the index, as in `Bounds[Steps[j]]`. 16-bit elements and tables of more than
  256 entries are planned (#1930); until then, declare an ordinary array.
- Attributes for layout (planned): [packed], [align(n)], [section(".name")], [bank(n)], [zeropage] (6502), etc.
- const data → ROM. Non-const globals and static fields → RAM at fixed addresses for the whole program. Locals → fixed addresses in the user-local reserve, with no stack frame. Volatile for MMIO.

---

## Portable2D input ownership

`Input` is Portable2D source (`sdk/RetroSharp.Portable2D/src/input.rcs`), not
a language feature: `Input.Poll()` reads the pad through the target's
`pad_read` hardware work into static fields, and `Input.IsDown`, `WasPressed`,
`WasReleased` and `HoldTicks` are inline reads of them, which take a `Button`
that is a constant or a value.

## 4. Member access with '.'

You always use '.' to access and mutate fields.

Semantics:
- By value: if s: S, then s.x is an lvalue to the field x of s.
- Arrays of structs: a: S[N] -> a[i].x, and a field of a nested aggregate field of the element -> a[i].motion.x.
- A method of a nested aggregate field is called on it through the element: `pool.slots[i].motion.Step()`, as `holder.motion.Step()` calls it on a field.
- Error if the base is not a known struct value or fixed struct-array element.
- Public gameplay source does not use pointer auto-deref, address-of fields,
  pointer-backed arrays, raw buffers, or hardware addresses. If a library or
  target backend needs addressable storage internally, it must hide that behind
  SDK/resource facades, target intrinsics, or backend lowering.

Codegen notes (current cartridge targets):
- Load s.x or a[i].x from the statically known field offset, using the target's fixed local or fixed array layout.
- Offsets are computed at compile time.

Rationale:
- C#-style member access stays familiar for plain data without making address arithmetic part of the user-facing language.
- User code names gameplay intent through SDK libraries; buffers, DMA, ROM/RAM tables, and registers stay in SDK/backend implementation layers.

---

## 5. Control flow and operators (core)

- if/else if/else, while, do/while, C-style for, half-open range for, break, continue, return.
- Operators: + - * / %  & | ^ ~ << >>  == != < > <= >=  && ||  += -= *= /= %= &= |= ^= <<= >>=
- `x += y`, `x -= y`, `x *= y`, `x /= y`, `x %= y`, `x &= y`, `x |= y`,
  `x ^= y`, `x <<= y`, and `x >>= y` are assignment sugar for reading the target
  once as an expression, applying the operator, and storing the result back to
  the same lvalue. The current cartridge targets lower this to the same direct
  load/operation/store sequences as the expanded assignment. `*=`, `/=`, `%=`,
  `<<=` and `>>=` are written by the parser as `x = x op y`, so they take the
  types, narrowing, bool rules and cost of that long form (`x <<= 3` is the
  direct shifts of `x = x << 3`); every part of the target is evaluated once: an
  index, base or pointer with no calls or writes appears twice in that form,
  which is exact, and one that calls or writes something
  (`arr[counter.Take()] *= 2`) is first stored in a local of its own, so it runs
  once. Written where a statement cannot hold that local (a `for` increment),
  such a target is an error.
- The current cartridge targets support byte-backed subtraction and
  comparison operators (`==`, `!=`, `<`, `>`, `<=`, `>=`) between constants,
  locals, fields, array elements, and nested byte-backed expressions.
  Every target keeps values in registers where possible and
  reports fixed slots for values that outlive the registers holding them.
- Byte-backed `&`, `|`, and `^` lower to direct target bit operations for flag
  masks. Constant masks, including `~Mask`, fold before target lowering;
  byte-backed runtime masks use direct register or zero-page/WRAM operations
  where supported. There is no helper call, hidden local, or materialized
  boolean.
- Unary `-` and `~` fold when their operand is constant. Over a runtime value
  the shared frontend lowers them to the subtractions they are in two's
  complement at any width, `-x` to `0 - x` and `~x` to `-1 - x`, so they compute
  at the destination's width like any subtraction and cost what the written
  subtraction costs on each target. Unary `+x` is `x`.
- `*`, `/`, `%`, `<<`, and `>>` work on runtime values on every cartridge
  target. An expression computes at the width of its destination: 16 bits for an
  `i16`/`u16` destination or a comparison with a word operand, with every leaf
  widened by its own type (`i8` sign-extends); 8 bits otherwise, wrapping like
  `+`, which includes a comparison that is 16-bit only because an `i8` meets an
  unsigned byte: each side is computed as a byte and then extended by its sign.
  `/`, `%`, and `>>` read every bit of their operands, so a byte destination
  still computes them at 16 bits when an operand is a word, or when a constant
  operand does not fit the byte; `&`, `|`, and `^` also compute at 16 bits in a
  word context.
- `/` and `%` are signed when either operand has signed storage (the rule
  relational comparisons use), and unsigned otherwise. Signed division truncates
  toward zero and the remainder takes the dividend's sign, as in C#. `>>` is
  arithmetic when its type is signed and logical otherwise: a shift has its
  left operand's type, and a shifted constant the type it gives arithmetic, so
  `-16 >> n` is an `i16` that gives -4 for an `n` of 2, as `-16 >> 2` does
  folded, while `200 >> n` is a `u8`; `<<` and `*` keep the low bits whatever
  the signedness.
- A shift by the operand's width or more leaves no bits, or only sign bits for
  an arithmetic `>>`; a runtime count is unsigned. Dividing by a runtime zero
  never hangs: an unsigned quotient has every bit set, a signed quotient is `-1`
  for a non-negative dividend and `1` for a negative one, and the remainder is
  the dividend. A constant zero divisor or a negative constant shift count is a
  compile error, whether the operand is a literal, a named constant, or a
  constant expression; the language frontend reports it with the same message on
  every target, quoting the operation as written, for example
  `'a / Level.Nothing' divides by the constant zero in function 'Main'.` or
  `'1 << -1' shifts by the negative constant -1 in constant 'Bit'.`. An error in
  a helper's body is reported once, in that body, not again where a call
  expands it; one that the constant argument of a ref method's call makes in
  the storage it names is reported at that call. A ref method's body is
  judged whether anything calls it or not, and an interface's body is judged
  once, in the interface's member (`IDiv.Div`), not in each type that takes
  it. Arithmetic
  made only of constants whose result fits no integer type, such as
  `50000 * 50000` or `256 << 24`, is a compile error too (a constant shift count
  counts modulo 32, as in C#, so `1 << 40` is 256), placed at the operation and
  naming the constant or function it is in. These errors are reported even
  inside a branch, or an arm of a `?:` or a switch expression, that is never
  taken, as in C#, and a divisor that is zero at 16 bits, such as `65536`,
  counts as zero. A helper parameter is a runtime operand: a zero or negative
  argument that a target substitutes into a helper body gives the runtime
  result, and arguments whose product leaves the destination wrap at its width,
  so `Square(50000)` with `u16 Square(u16 v) => v * v;` gives `0xF900`.
- Mega Drive uses 68000 multiply, divide and shift instructions. A remainder
  uses the high word of the division result. These operations have no software
  loop to price in the build report.
- On the 8-bit targets, constant shifts use shift instructions, `*` by a
  constant uses shifts and adds, and `/` and `%` by a power of two use shifts and
  masks (a signed dividend adds a bias or a sign fix-up). Other multiplications,
  divisions, and runtime shift counts emit a loop inline at each use, with no
  call, heap, or table; the loop runs a fixed number of iterations (8 for bytes,
  16 for words), so its cost varies only slightly with the operand values. On
  NES these loops and 16-bit multiplication by a constant that is not a power of
  two use
  seven zero-page bytes reserved from the user locals the first time a program
  needs them; the Z80-family targets use registers and the stack. Worst-case
  cost per operation over variable operands of the destination's width, measured
  on each target's test CPU as what `r = x op y` costs beyond `r = x` (the loop
  and moving the second operand into place). Widening a narrower or computed
  operand, such as a `u8` in a 16-bit division, is operand work outside the
  price, like loading it. On NES the price also covers one extra cycle for every
  branch the loop takes across a page, so it holds wherever the loop is placed:

  | Operation (build report id) | Game Boy (T-cycles) | Master System (T-states) | NES (CPU cycles) |
  | --- | --- | --- | --- |
  | 8-bit `*` (`multiply-8`) | 380 | 370 | 185 |
  | 8-bit unsigned `/` or `%` (`divide-8`) | 520 | 490 | 255 |
  | 8-bit signed `/` or `%` (`signed-divide-8`) | 640 | 600 | 325 |
  | 16-bit `*` (`multiply-16`) | 976 | 1,032 | 840 |
  | 16-bit unsigned `/` or `%` (`divide-16`) | 2,320 | 2,150 | 1,140 |
  | 16-bit signed `/` or `%` (`signed-divide-16`) | 2,490 | 2,300 | 1,230 |
  | 8-bit `<<` or `>>` by a runtime count (`shift-8`) | 288 | 280 | 165 |
  | 16-bit `<<` or `>>` by a runtime count (`shift-16`) | 650 | 630 | 380 |

  The Game Gear costs what the Master System does. A shift loop runs once per
  bit of its count, up to the width, so its price is the full-width shift and a
  smaller count costs proportionally less. A 16-bit division costs about 3-4% of
  a frame on each target, so code that needs both `value / 10` and `value % 10`
  pays for two divisions. A 16-bit comparison evaluates each computed operand
  once and then compares its bytes, so `if (score / 10 == best)` pays for one
  division; constant and stored operands are read in place.
- The build report (`--build-report-out`) prices these loops in its
  `runtimeArithmetic` section on 8-bit targets. It lists each function and the loops its
  body emits, by operation and operator, with their count, the price above, and
  their total, in the target's unit. A loop belongs to the function written
  around it, not to a source line; a helper expanded at each call site counts
  once per expansion, and a helper the target emits once and calls counts once.
  A total prices each loop once: how often a loop runs per frame depends on the
  control flow around it, so the frame CPU estimate does not include these
  totals (see `GeneratedCodeCpuWorkContract.md`). Forms that lower to direct
  code, such as `x * 10` or `x / 8`, are not listed; `x / 10` is a loop and is.
  The build also prints a one-line summary of the loops per function.
- `x++` and `x--` are statement-only mutation sugar for `x += 1` and `x -= 1`;
  they are also allowed in the increment slot of `for`. They are not value
  expressions, so they introduce no temporary, no unspecified evaluation order,
  and no hidden runtime helper.
- `else if` is source-level conditional nesting. The current cartridge targets
  lower it as an `else` branch containing another `if`, so it adds no
  dispatcher, state machine, or runtime helper beyond the direct branches the
  equivalent nested code would use.
- Constant branch pruning: when an `if` condition is a compile-time constant
  (a `const`, enum or `static class` member, a literal, a call whose value is a
  constant, or a constant expression over them, including comparisons and `!`,
  `&&`, `||`), the targets emit only the taken block; `while (false)` emits
  nothing. The same applies
  after helper argument substitution, so a literal argument such as
  `Step(ref state, true)` selects one arm of `if (fast)` at that call site, and
  locals declared only in the dead arm reserve no storage. The checks still see
  both arms, so an error in the dead arm is reported: the language's (a
  constant index outside its array or a division by the constant zero
  included, also in a generic's instantiation), an SDK
  call's operands, the kind a `Scene.Collect` reads, and a setup call out of
  setup position. Then the arms that a
  condition constant as written removes leave the program, and the runtime
  routines, data and SDK operations the program selects come from what is left;
  a branch decided by one of the SDK's reserved `__rs_` constants leaves it when
  the target's constants are injected, before the checks but after the bind,
  whose own checks (a constant index outside its array) judge it too. An arm
  that only a call's argument decides stays in what the program selects, since
  a target may
  emit the helper once for every call, and is removed where the call is
  inlined. The targets check their capabilities on the operations they emit.
  A constant-selected policy therefore costs only the code it uses.
- `switch (expr) { case Value { ... } default { ... } }` is structured branch
  sugar with no fallthrough. Each case owns a block; `break` is not required
  between cases. Multi-value cases use `case A, B { ... }` and lower to
  `expr == A || expr == B`. Half-open range cases use `case A..B { ... }` and
  lower to `expr >= A && expr < B`. A `switch`, statement or expression,
  computes its subject at one width for every case: 16 bits when the subject
  is an `i16` or a `u16` or a case's value or range bound fits no byte, 8 bits
  otherwise. So for two `u8` of 200 and 101, `(a + b) switch { 45 => 2, 301 =>
  1, _ => 3 }` gives 1 in either order of its cases, as C# does, while
  `(a + b) switch { 45 => 2, _ => 3 }` compares the byte sum, 45, and gives 2.
  The current cartridge targets lower switches to `if`/`else if` compare
  chains using direct comparisons and short-circuit branches, so they add no
  table, dispatcher, helper call, or hidden state.
- `value in start..end` evaluates `value` once, then tests the inclusive lower
  bound and, only if that succeeds, the exclusive upper bound. For example,
  `rng.Next(8) in 2..5` draws once and accepts 2, 3 or 4. A stable local uses
  direct comparisons. A computed subject uses word width if either comparison
  requires it. When the subject must be saved, the build report lists
  its fixed storage.
- In conditions, `&&` and `||` use short-circuit control flow. `a && b` emits a
  false branch after `a` before evaluating `b`; `a || b` emits a true branch
  after `a` and skips `b` when possible. Unary `!` inverts the branch direction.
  When these forms are used as byte-backed value expressions, the current
  cartridge targets materialize `1` or `0` with direct branches and no helper
  call or hidden storage, except for the shorter branchless forms below.
- A `bool` is always exactly 0 (`false`) or 1 (`true`), in storage and as a
  value. The frontend keeps it that way: a `bool` local, field, array element,
  constant or parameter, a `bool` helper's result and a `(bool)` cast accept
  only a value it can prove is a `bool`: `true`, `false`, the literal `0` or
  `1`, a comparison, `!`, `&&`, `||`, `&` / `|` / `^` of two `bool`s, a `? :` or
  `switch` expression whose every arm is one of these, or a variable, field,
  element, helper or SDK call declared `bool`. A `bool` field of a fixed-union
  case reads as `field != false`, because its bytes are shared with the other
  cases and a case view can still write them after the union changed case; in a
  condition that costs nothing. Anything else, an integer or a value whose type
  the frontend cannot read, is a compile error that suggests a comparison such
  as `value != 0`. `&=`, `|=` and `^=` with a `bool` operand are allowed; `+=`,
  `-=`, `++`, `--`, unary `-` and `~` on a `bool`, and a `bool` range-`for`
  variable, are errors. A `bool` converts to an integer as 0 or 1, so a `let`
  over arithmetic or a shift of a `bool` is a `u8`, while `&`, `|` and `^` on
  two `bool`s are a `bool`, also for an inferred `let`. `ref` already takes only
  a fixed aggregate of the exact type, a fixed union clears its payload when it
  changes case, and a declaration without an initializer zero-fills, so no
  storage path leaves a `bool` that is not 0 or 1. The program the SDK generates
  around the authored source is held to the same rule before it reaches a
  target; a violation there is an internal compiler error. This is stricter than
  earlier versions, which accepted any integer in `bool` storage, accepted `+=`
  and `++` on a `bool`, and inferred `let x = a & b;` over two `bool`s as `u8`.
- A boolean expression used as a value produces 0 or 1. Bitwise `&`, `|`
  and `^` on two booleans preserve that invariant. The Z80 family lowers
  comparisons and short-circuit conditions to branches. When a byte
  operation leaves its result in A, a following zero test can use the flags
  it set. Signed comparisons with zero can test the sign bit through carry.
  On NES a zero test drops `CMP #0` after an `LDA`.
- Conditions are strictly `bool`, like C#. Use the `bool` type for genuine flags
  (values that are logically `true`/`false`) and write `if (flag)`,
  `while (running)`, `flag switch { false => ..., _ => ... }`, and `!flag`
  instead of C-style `if (flag != 0)` / `if (flag == 0)`. There is no integer
  truthiness: `if (someByte)` for an arbitrary non-boolean number is not
  accepted. A byte-backed `bool` takes one byte and its condition tests that byte.
  Boolean-returning SDK predicates are tracked separately.
- `condition ? whenTrue : whenFalse` is a byte-backed conditional value
  expression. The current cartridge targets lower it to the same direct branch
  machinery as `if`: evaluate the condition, emit only the selected branch
  expression on each path, and store the selected byte. The branches can
  share a fixed result slot.
- `for (init; condition; increment) { ... }` is structured control-flow sugar.
  The initializer runs once. Each iteration tests the condition before
  entering the body and runs the increment after it. A `continue` also
  reaches the increment. The targets use labels and direct branches.
- `for (u8 i in start..end) { ... }` is half-open range sugar for
  `for (u8 i = start; i < end; i++) { ... }`. The range start initializes the
  loop local once; the end expression is the loop condition's exclusive upper
  bound and is evaluated wherever that condition would be evaluated. There is no
  iterator object, hidden temporary, hidden bounds check, helper call, or
  runtime range value.
- `do { ... } while (condition);` is a post-test loop. The current cartridge
  targets emit the body first, place the `continue` target at the final
  condition check, and branch directly back to the body while the condition is
  true. A call such as `KeepGoing(touch.Next())` advances the iterator once
  each time control reaches the test, including after `continue`. A `break`
  skips the test. The loop itself needs no extra storage.
- `break` and `continue` are direct control-flow jumps. In a `for` loop,
  `continue` jumps to the increment slot before returning to the condition; in a
  `while` loop, it jumps back to the loop condition. Each must stand inside a
  loop of its own function: one outside a loop, or in a helper body that would
  leave its caller's loop, fails the build.
- A function cannot call itself, directly or through other functions: its locals and parameters live in fixed storage, so the build fails and asks for a loop instead.
- Casts are explicit. Overflow is unchecked by default; opt-in checked mode can be added.

---

## 6. Functions and ABI (sketch)

- Signature: RetType Name(params) { ... }
- The program starts at its entry, `void Main()`, which takes no parameters,
  since nothing passes it arguments; a `Main` the build's target keeps that
  takes some is an error (RS1016) at its declaration, which says to declare
  `void Main()`. A receiver function or struct method named `Main` is not the
  entry. A program a target builds, or one that declares static fields, which
  live among the entry's variables, needs an entry: one without it is an error
  (RS1010) about the whole program, which says to declare `void Main()`.
- Names bind lexically, as in C# (#2705): a function, `Main` and a library's
  included, sees its parameters, its type parameters, its locals from their
  declaration to the end of their block, the members of its declaring type (through the
  receiver in an instance method) and the program's top-level names. That
  receiver is no name the author writes, as C#'s `this` is none, so it hides
  none of theirs: in `struct C { u8 c; u8 Get() => c; }`, `c` is the field
  (#3137). A local,
  of a function's body or of a nested block, may hide a local of an enclosing
  block, a parameter or a top-level name of its own name, and what declares
  it, its initializer or a range's bounds, still reads the one it hides:
  `{ i16 x = Bump(x); }` is the outer `x` passed to `Bump` (#2995). Unlike
  C#, which refuses that hiding (CS0136), the language follows Rust's
  `let x = x + 1;` here, since it can work; a ref local is hidden the same
  way. It never sees a variable of a function that calls it, even one it is
  expanded into: a name none of these scopes declares is an error at the name (RS3106), which
  says to pass the value as a parameter or declare it, and so is a use after the
  block that declares the name has ended (RS3101). One block, as C# has it
  (CS0128), declares a name once, whatever declares it (a local, an array, a
  ref local or a `const`): `u8 x = 1; u8 x = 2;` is RS1116 at the second
  declaration, which asks for another name (#3083). A block's locals are gone
  once it ends, so the enclosing block may declare their names again after it:
  in `{ Game g; g.Bump(); } Game g;` the second `g` is a variable of its own,
  of that type or another (#3806), which C# refuses (CS0136). A type or a
  namespace starts a path, as in `Mode.Fast`, `Pace.step`, `Pace.Clamp(x)` or
  `RetroSharp.Portable2D.Effect.Blink`, but is no value: `Take(Rules)` with
  `Rules` a type is RS3106 at `Rules`. A written type that names no type in
  scope, nor a built-in one or one the SDK gives (`SpriteAsset`), or a path
  that names a value (`Mode.Fast x;`), is RS3106 at the type, wherever it is
  written (a local, a parameter, a field, a static field, a constant, an
  alias, a type argument, `sizeof`), also in a function nothing calls and in a
  branch a constant removes, the same on every target (#2882). A member
  written after a value is a field of the value's type: `p.zz` where `p`'s
  struct (generic or not) declares no `zz`, or any member of a scalar
  or an enum, is RS3106 at `p.zz`,
  and a struct's constant or static field written through a value, `a.K`, says to
  write `A.K`, unless the value is named like its own type, as in C#:
  `void Pick(Mode Mode) { let m = Mode.Fast; }` and
  `Store Store; u8 k = Store.K;` read the type's member. The member of a value
  whose type is a type parameter's, or a type over one (`t.zz` in `F<T>(T t)`,
  `slots[0].zz` in a method of `Pool<T, const N>`), is a field of the type
  argument: each instantiation judges the generic's body, and reports RS3106 at
  the member access, naming the argument (`'t' is a 'Crawler', which declares no
  field 'zz'.`). A closed generic struct instantiates each instance method without
  type parameters of its own, called or not, as the bind judges a method of a
  struct that is not generic; a static or generic method is instantiated once it
  is called. A constant or
  static field of the argument is no field of the value either.
- Every call takes each argument it writes by one rule, for a helper, a static
  method, a static interface helper, a generic helper and a receiver method
  alike: an argument of the parameter's type, or a concrete aggregate that
  implements an interface parameter, as it is; a value of a scalar or enum type
  (`u8`, `i8`, `u16`, `i16`, `bool`, an enum) for a parameter of another of
  those types, a word for a byte and a change of sign included, which the store
  then checks as any other store, or a case of the parameter's union, by a
  conversion at the store; nothing else. An argument the function does not take
  is an error (RS1205) at that argument, naming the call, the function, the
  parameter and both types, such as
  `Call 'Twice' does not match global helper 'Twice': parameter 'x' of type 'u8' does not take an argument of type 'Other'.`;
  a call that none of a generic helper's declarations takes is an error at the
  call. Whether a call's arguments fit its function's parameters (no argument
  too many, one for each parameter without a default, named arguments the
  function declares, each once, and no positional one after a named one) is
  judged where names are bound, with the other binding errors, each at its node
  (RS1205, at the argument or, for a missing one, at the call), naming the
  function as its author writes it:
  `Expected argument 2 for 'Math.Twice' because parameter 'b' has no default value.`
  An argument passed by `ref` to a parameter that is not `ref`, or without
  `ref` to one that is, is judged there too, on every kind of call: the
  language's ref error (RS1123) at the argument, such as
  `Helper 'Tools.Fill' parameter 's' requires argument 'ref s'.` or
  `Helper 'Set' parameter 's' does not accept ref; pass 's' without ref.`
  Of a function's `[target]` variants, the call is judged against the one the
  build's target keeps; a call written in a `[target]` variant is judged only
  in its own target's build.
  A call through a value (`h.Add(1)`, `items[i].Add(1)`, `p.F()` of a receiver
  function) is judged against the member the value's type declares, counting no
  receiver and naming it after that type: `Expected argument 2 for 'H.Add' ...`.
  A call written with its receiver first (`Move(player, 1)`) passes the
  receiver as its first argument, and when only members of several types share
  its name, the receiver's type chooses which one it is judged against. A call
  whose name a function that takes no receiver also has, a call through a value
  of a built-in type and a call whose declarations take different parameters
  are judged where their function is chosen, and a call whose arguments the SDK
  binds by rules of its own, such as a factory (`Sprite.Asset("hero.png")`)
  or a variable-length setup call (`Scene.Column`, `Scene.Flags`), is the SDK's
  to judge. Calls such as `Text.Print` and `Tilemap.Set` follow their declared
  parameter lists and report missing or extra arguments before SDK analysis. A
  default is the function's own and is not judged at the call, and a type the
  language does not declare, such as an SDK resource handle (`SpriteAsset`), is
  the SDK's to check.
- A declaration, an assignment and a returned value take their value by that
  rule too where a scalar, enum or struct type is declared, and a typed
  initializer (`Point { ... }`) is a value of the type it names: a value of a
  struct or union type where a scalar or enum type is declared, or a
  value of any other type where a struct is, is one error (RS1104) at
  the value, such as
  `Cannot store 'kept', a value of type 'Cell', in u8 'r': it converts to no number or enum. Store one of its fields instead.`
  or
  `Cannot store 'a', a value of type 'A', in B 'b': only a value of type 'B' stores there. Build one, such as B { ... }, instead.`;
  for a union value, it says to select one of its cases with a type pattern and
  store a field of that case. A union destination takes its own type or one of
  its cases, which the union lowering selects by the same rule.
- Every position that holds a value says what it takes, and one rule of the
  bind judges the value against it, at the value, before any target runs:
  - **A number or a bool**: an operand of a binary or unary operator,
    comparisons included, a compound assignment's target or value, the target
    of `++` or `--`, a cast's operand, a condition (`if`, `while`, `do`, `for`,
    `?:`), an index, a range `for`'s bound, a case value, an array length, an
    enum member's value, a hole of interpolated text, an attribute's argument,
    and a pointer target.
  - **One type across its branches**: each value of a selection (a branch of
    `?:`, an arm of a `switch` expression). Values of one struct or
    union type select a value of that type, assigned in each branch of an
    `if`/`else` or `switch` statement to the destination local (when the
    selection is the whole value of a local declaration or assignment of that
    type) or to a compiler-owned local declared before the statement, which
    the build report lists (#3843); mixing an aggregate with another type is
    an error (RS1149).
  - **The declared type**: the value of `=`, an initializer, an argument, a
    `return`'s value, a field of a struct initializer. The store's conversion
    is the store rule's (RS1104 and the range rules above).
  - **The subject of a `switch`**: a number when a case is a value or a range,
    a union when every case is a type pattern.
  - **A value with members**: the target of `.`, the receiver of a call.
  - **An array by its name**: an element's base, `countof`, `ref`, and an
    array declaration's value, which is an array initializer.
  - **Nothing**: a statement, which is a call, an assignment, `++` or `--`.
    Any other value there is an error (RS1150), a number's too, as
    `'c + 1' is a value, not a statement: ...`.

  A value of a struct or union type, and one of a constrained type
  parameter, which is always one of those, is no number and no bool: where one
  is needed it is one error (RS1149) at the value, such as
  `Cannot apply '==' to 'a', a value of type 'Walker': a struct is no number or bool. Compare its fields instead.`
  or
  `Cannot use 's', a value of type 'Walker', as a condition: a struct is no number or bool. Use one of its fields instead.`;
  for a union value it says to select one of its cases with a type pattern.
  A cast to such a type is one too, since a cast makes a number, an enum or a
  bool. A selection that mixes a struct, union or constrained type
  parameter with another type is one error at the selection:
  `Cannot select 'a', a value of type 'Walker', alongside a value of type 'u8'
  with '?:': every value of a selection of 'Walker' must have type 'Walker'.
  Use values of one type, or assign each value in an 'if'/'else' instead.`
  A struct's value is no subject of a `switch`; a constrained type
  parameter's is one only with type patterns, which select the cases of the
  union it may be (`Cannot switch on 't', a value of type 'T', by a case value: ...`),
  and a union's value has no fields to read (`u.hp`). An array's name is no
  value (RS1138, above), and a value of a type parameter without a constraint
  is only stored and passed (RS1301, section on generics): the same rule
  judges both, with their own words. The rule reads the value's declared type,
  whatever names the value (a local, a parameter, a field, an element, a
  call's result, a case designation) and whatever a helper is called with,
  called or not: a generic's body is judged once as written, and again in each
  instantiation, where a type parameter's value has its argument's fields. A
  value of an interface type is judged by the interface rule (RS1500).
- User helper arguments are bound through capture-avoiding compile-time
  parameter substitution. Statement helpers can expand their block at each call
  site; bindings introduced by the helper are made fresh first, so identifiers
  in caller arguments retain their caller-side lexical binding even when the
  helper declares a same-named local. This freshening only renames the helper's
  existing fixed local storage and adds no hidden temporary, call frame, object,
  or runtime dispatch.
  An expanded call — of an `inline` value helper, an expanded value function
  that is not `inline`, a statement helper, a statement-bodied value helper,
  an omitted default, or a helper called inside another value helper's
  expression — binds each by-value scalar or enum parameter once at the call by
  one rule (#3949). The compiler substitutes the argument at each read, or
  moves its binding to the branch that reads it, when that costs nothing:
  - A constant, a variable, a field path or an element at a constant index (a
    cast of one included) stays written at each read unless the body writes the
    parameter, reads it after something that can change what it reads, or a
    later kept argument writes what it reads.
  - Any other argument without effects (such as `cells[i]`,
    `pool.slots[i].HitLeft()`, or `a + b`) that nothing before a read can
    change stays written where a path reads it once outside loops; where a path
    reads it more than once or inside a loop, it is evaluated once into a
    compiler-owned fixed local of the parameter's type, scoped to the outermost
    guarded region (the whole expression or block, the right side of `&&` or
    `||`, a branch of `?:`, `if`/`else`, or `switch`, never inside a loop) that
    reads it directly, so a branch that does not run skips it and sibling
    statements share its storage.
  - An argument with effects (an assignment, a call that writes, a
    statement-bodied value helper, an extern that is not `pure`) runs once in
    source order: it stays in place only when it is the call's sole effectful
    argument with no writes and the body reads it once unconditionally before
    anything that interacts with it; when the body never reads it, its effects
    still run once; otherwise it is bound once at the call into a
    compiler-owned fixed local of the parameter's type, an assignment
    held as its value.
  - A parameter is the value at the call (#1910): an argument without effects
    that reads storage or target state (such as `Input.IsDown(Button.A)`) is
    bound once at the call when the body reads it after something that can
    change it, a read in a loop counting as after when anything in the loop can
    change it.
  - A by-value scalar or enum parameter is a copy, as in C# (#2031): when the
    body writes its parameter (`n = 5`, `n += 1`, `n++`, or a receiver call
    that writes its receiver, `n.Grow()`, #4663), the argument — a
    constant, expression, or omitted default included — is bound into a local
    of the parameter's type for that call, leaving the caller's variable
    unchanged.
  - Because each expanded call carries its own scoped bindings inside the
    expression or block it expands into, an expanded call works in every
    expression position, including a `do`-`while` condition, a `for` increment,
    a range end (#2987), and the single expression of a value helper
    (`i16 Far(u8 k) => Twice(cells[k] + 1);`,
    `u8 Four(ref Counter c) => Twice(c.calls = c.calls + 1) + 2;`), costing no
    more than declaring the local by hand. A value function that is not
    `inline` remains eligible to be shared as one callable body (`sharedBodies`
    in the build report), whose parameter slots already bind each argument once
    at the call.
  - A statement-bodied value helper used as a subexpression (rather than as the
    whole value of a local of its type or a discarded call statement) is stored
    into a compiler-owned local of its return type before the statement — at
    the top of each pass for a `while` or `for` condition
    (`while (true) { <locals>; if (!condition) { break; } <body> }`), under its
    condition when guarded by `&&`, `||`, `?:` or `switch` (#3793), or scoped
    in place on each pass for a `do`-`while` condition, a `for` increment or a
    range end (#2987) — keeping source order for earlier operands that interact
    with it (spilling each at the width its place computes it at, and reporting
    an operand with no storable value, such as an assignment's target index).
    A value helper whose single expression calls a statement-bodied value
    helper becomes statement-bodied itself. Only a constant-required position
    (such as an array length or a `case` pattern) rejects a run-time
    statement-bodied helper (RS1114).
  The locals further below, of a selected element's index and of an operand an
  extern reads in place, are held for reasons of their own: which storage a
  body names, and the form an operand takes. A helper gives a new scalar value
  back by returning it; `ref` changes the caller's storage for aggregates.
  Value helpers are accepted when the body is exactly one `return expr;` and
  expand to that expression. Expression-bodied helpers use
  `Ret name(args) => expr;` and are normalized to the same single-return helper
  shape before target lowering. Call sites can use named arguments such as
  `step(amount: 5, value: 4)`, which are reordered against the helper signature
  before lowering. Parameters can provide defaults with `type name = expr`;
  they may reference constants or earlier parameters visible at that point. An
  omitted default is bound by the same rule after the written arguments
  (#3199), in parameter order: one that names an earlier parameter reads that
  parameter's bound value without evaluating it again. A default that writes
  an earlier scalar value parameter changes the copy for this invocation.
  Later defaults and the body see the new value. The caller retains its
  original variable. A default may also read
  a static field or call a static method of a type, `u8 a = n` inside the
  type or `u8 b = Box.n` and `u8 b = Box.Twice(2)` anywhere, and an omitted
  one reads its value at the call. A default binds the names its declaration
  sees: the parameters before it, the constants, const arrays and static fields
  of its declaring type, the type parameters of its function and its declaring type, and the
  program's top-level names. Any other name in it is an error (RS3106) at that
  name, naming the parameter and its function, also when no call omits the
  argument.
- One body or a copy at each call is the compiler's choice (#3485), taken by
  one decision for every target from the functions the program reaches. A
  function is emitted once and called, its scalar and enum parameters in
  fixed slots, when the copies that expansion would emit cost more bytes than
  one body and a call at each, and those bytes pay for the cycles the calls can
  add to a frame. Each 1/29,780 of a frame normally has to save two bytes. On Master System
  and Game Gear, when the linked program could fit the next smaller cartridge
  at one byte per cycle, the compiler retries with that price, preferring
  the second RAM region for parameter slots. It keeps the result only if
  the physical ROM shrinks. Both sides are estimates taken before emission,
  expanding the functions called in the body. The 8-bit targets count 3 bytes
  per expression or statement, 4 per call and 4 bytes and 4 cycles per
  parameter byte. On the common 29,780-cycle scale a call and its return cost
  12 on the NES and 50 on the Game Boy, Master System and Game Gear, whose
  banked programs call a shared body through a helper.
  Mega Drive uses 68000 cycles and estimates 488 cycles per line for 262
  lines. It counts 6 bytes for a call, 2 per shared return and
  [36 cycles for the pair](https://wiki.neogeodev.org/index.php/68k_instructions_timings).
  A byte transfer costs 4 bytes and 12 cycles. A packed word transfer costs
  10 bytes and 46 cycles for two byte moves and a shift by eight.
  A call outside every
  loop costs a frame nothing, one in the program's outermost loop, where a
  game's frames run, costs each frame once, and each loop nested in it, through
  the functions that reach the call, multiplies that by its passes: a `for`
  loop that counts with constants (`for (u8 i in 0..4)`, or `i < 20` by
  `i += 5`) and whose body does not write its variable by the passes it
  counts, any other loop by 8. When those calls and their work exceed
  one frame, the price of sharing
  counts only the fraction that fits. The estimate averages the work of
  the general body and each copy with the caller's constants folded. It
  includes loop repetitions. The 8-bit targets count four cycles per expression
  and statement plus run-time indexing and shifting. Mega Drive counts 6 bytes
  and 20 cycles per expression or statement plus 10 bytes and 28 cycles per
  run-time index. Constant and variable shift counts use the same register.
  A function called from a shared body has that body's one copy.
- A function that returns a number, a bool or an enum as one returned
  expression is chosen for as a `void` one is (#3819). Its one body leaves the
  value in a slot of its own, which each call reads, and the choice counts each
  byte of that slot as a parameter's at a call and twice its cycles, since the
  body stores it and the call loads it. A call can stand anywhere in an
  expression, among its own arguments too (`Max(a, Max(b, c))`): each call
  reads its own result. A function that only returns a field, a variable or
  a constant (`bool IsActive() => on;`) stays a copy, which is the read itself,
  and so does any other whose copies cost less than its calls.
- A function that computes such a value by statements is chosen for by the
  same price (#3825). Each call that is the whole value of a local (every other
  use is first stored in one) either enters the one body and then stores the
  slot in that local, or is a copy whose returns write the local directly and
  leave the copy. A shared body takes its arguments at run time, constants
  included, as a shared `void` function does: write `inline` for a function
  whose calls with constants should fold to their value. A call that stands as
  a statement of its own is a copy, and so is every call of a function that
  returns a struct, which the compiler builds in the local the call
  fills.
- A receiver, a `ref` parameter and a parameter that is a struct or an
  array are the caller's storage, so a function with one has a shared body for
  each storage its calls give it (#1479): the calls that give every such
  parameter the same variable of the program enter the body compiled for that
  variable, and a method called on one variable from several places is one
  body. That holds for a variable `Main` declares in its own block (and in no
  block inside it) and for a static field, for a field of one (`game.hero`)
  and a constant element (`slots[0]`), and for the calls a method makes on its
  own receiver once the method is called on such a variable. The elements of
  an array of such a variable are one storage as well (#3805): the calls that
  choose one while the program runs (`slots[i].Update()`,
  `Step(ref slots[i].motion)`) enter the body compiled for the array's
  elements, and each writes the element's index to a slot of the body, a byte
  the choice counts as a parameter's. That body reaches the element as a copy
  at such a call does, through the index, so it costs what the copy costs; a
  call on a constant element keeps the body of that element, which reaches it
  at its address. The choice reads a function that stays expanded once for
  each copy, with the constants that copy's call gives, so a parameter used
  as an index (`inline void At(u8 which) { slots[which].Reset(); }`) is the
  constant element in the copy at `At(1)` and an element chosen at run time
  in the copy at `At(i)`. A call that gives any other storage, such as a local of the
  function that calls, is a copy.
- The SDK keeps expanded a function that draws sprites, one that writes the
  tilemap, one with no run-time work, one whose value a table in ROM gives and
  one that passes a parameter to an
  operand an SDK operation reads when the game is compiled, where each call
  gives its constant. The parameter and result slots of the shared bodies are bytes of
  RAM that no other variable shares, while a shared body's locals take the
  bytes above those live at its calls and above every variable that lives as
  long as the program. If locals overflow and the second RAM region has
  free space, the compiler first tries placing the fixed slots there. If
  the program still does not fit, the compiler expands the functions that
  need slots, then tries expanding all functions.
  The build report's
  `sharedBodies` section lists each function the choice is taken for with two copies or more,
  once for each storage its calls give it (`storage`: `slots[]` for the
  elements of an array chosen at run time, `?` for storage no body is compiled
  for): whether it is shared, its copies, the estimate of one, what
  one body saves and can cost a frame, and the reason when it stays expanded.
  What the choice gave is measured in the report's `functions`: each function
  the program emits, `Main` included, with its copies and their bytes as
  placed, with and without the copies nested in them.
  Every target takes this choice. On the NES a shared body lives in the pinned
  R7 room or fixed PRG on fixed-program builds (priced as a plain call), and in
  switchable R6 program banks on code-banked builds reached through 16-byte call
  veneers (`NesCodeBankingV1.md`); as on Game Boy and Master System, only RAM
  exhaustion drops parameter slots or shared bodies.
- Lowercase `inline` is the hard, target-neutral promise of call-site
  substitution: the annotated helper gains no shared callable body,
  user-function parameter frame/slots, result slot, or helper-call thunk. See
  `InlineCodegenPromise.md` for the exact guarantees and evidence. Game Boy and
  NES both implement this contract.
- A call whose value is a constant is that constant: a helper whose body is one
  return expression, called with constant arguments (literals, constants, enum
  members, or calls of this kind), whose expression with those arguments in
  place folds to a constant, compiles as that constant written at the call
  site, with the helper's type, `inline` or not (`i16 HitWidth() => 8;`,
  `Clamp(Lead, 0, 64)`, `static bool On() => Mode != 0;`). A condition over it
  keeps only the arm it selects, an array index of it follows the rule of a
  constant index (RS1136), and arithmetic over it folds while its value
  fits the helper's type; an operation that leaves that type computes at run
  time, as with a variable of the type. An argument the value does not need is
  dropped only when it has no effect (it writes nothing and calls only pure
  functions, `pure` or not, whose value is one returned expression, and pure
  externs); otherwise the call stays. The value is the constant for the constant operand rules too: a zero
  divisor or a value no integer type holds is the error it is written in place.
  A call is still not a constant expression: a `const` initializer, a static
  field's initializer and an array length do not take one.
- A trivial word accessor costs what its field costs: a call to a value
  helper, `pure` or not, that returns `i16` or `u16` and whose one return
  expression is a field path of the same type, read through a field of an
  aggregate parameter, the receiver included (`i16 HitLeft() => x;`), or a
  static field or a field of one (`Shared.word`), compiles as that field
  written at the call site, with the helper's word width, on every target,
  whether it is reached through a receiver, a closed generic, a
  static-interface requirement or another accessor (`InlineCodegenPromise.md`).
- A function, method, or interface requirement may take a fixed-size array
  parameter using field declarator syntax: `T name[N]` (read-only) or
  `ref T name[N]` (writable), where `N` is a positive constant expression or a
  `<const N>` type parameter (`u8 Sum<const N>(u8 data[N])`,
  `void Copy<T, const N>(T src[N], ref T dst[N])`). Like aggregate parameters,
  array parameters are compile-time storage aliases with no hidden copy, no
  runtime pointer ABI, and no heap metadata: each call aliases the caller's
  fixed array storage directly, and repeated calls over the same fixed RAM array
  share one compiled body with no extra parameter slots. Read-only array
  parameters accept both RAM arrays (locals, globals, static fields,
  struct fields, forwarded array parameters) and `const` ROM arrays
  (top-level, struct `const`, and local `const`), and reject element writes,
  element field writes, mutating element receiver calls, element `ref`
  locals/returns, and `ref` forwarding (RS1123). `ref` array parameters require
  `ref` at call sites and writable RAM storage (rejecting `const` ROM arrays).
  Both `T` and `<const N>` are inferred from whole-array arguments or written
  explicitly; `countof(name)` folds to `N` and constant indices are checked
  against `N` (RS1136). Mismatched element types or lengths report RS1205 naming
  both array types (such as `u8[4]` vs `u8[6]`). Array parameters cannot have
  default values, omitted lengths (`[]`), receiver syntax (`this`), or `string`,
  `void`, interface, or `static class` element types; `extern` intrinsics do not
  take array parameters (RS3103); arguments must name fixed array storage paths
  (not nested array-element fields such as `rows[i].cells`
  or call-result fields such as `Body().arr`).
- A non-receiver helper parameter that may mutate fixed struct storage
  uses C#-style `ref Type parameter`, and its call site uses `ref variable`,
  `ref aggregate.field`, or `ref collection[index]` (including named forms). The
  indexed form works whether the helper returns a value or `void`, including
  in a larger expression. It requires a writable fixed array whose element
  is the exact aggregate type declared by the
  parameter. A non-`ref` fixed aggregate parameter is a read-only promise for
  caller storage: direct, compound, and postfix member writes (also through a
  ref local), forwarding to a `ref` parameter, and direct or transitive calls to
  a mutating receiver/helper are rejected before target lowering. Member reads,
  comparisons, projections, pure helpers, and read-only receiver calls remain
  available without `ref`.
- The lowercase `ref` keyword is compile-time alias/effect syntax: the aggregate
  variable, nested aggregate field (including an `IGame` field), or selected
  array element is substituted into the helper body, so reads and writes address
  the caller's existing fixed storage. For `ref collection[index]`, the runtime
  index is evaluated once at the call boundary into compiler-owned fixed scalar
  storage; reads, mutations, nested `ref` forwarding, and same-slot aliases keep
  using that captured slot. The target must be writable fixed storage of the
  exact aggregate type; unsupported targets receive a source diagnostic. This
  adds no reference object, pointer, address, parameter frame, heap object,
  identity, dispatch, or target ABI. Bounds behavior is unchanged: indexed `ref`
  adds no implicit check or index mask. A `ref` parameter may be forwarded with
  `ref`, and may be used as a receiver. Receiver mutation itself remains
  implicit and never adds `ref` to `this` or to the receiver before `.`.
- A ref local, `ref Bolt shot = ref bolts.slots[i];`,
  `ref u8 speed = ref bolts.slots[i].y;`, is another name for the variable,
  field or array element on its right, for the rest of its block (#1368). It is
  the same compile-time alias as a `ref` argument: it has no storage, address or
  identity, and reads, writes, member access, method calls and `ref` forwarding
  act on the target. A runtime index that nothing after the alias in its block
  can write is read in place, as for `ref collection[index]`, and costs nothing,
  like a constant index, a named constant or a constant expression; otherwise it
  is evaluated once where the alias is declared, into a compiler-owned byte
  listed in the build report, so writing the index afterwards does not move the
  alias. A loop body declares the alias again on each pass. The target must be
  writable storage of exactly the declared type. A target that is read-only (a
  `const` array element), a whole array, a value (a call that returns one
  included; a call of a ref method below is storage), or of another
  type, and a missing `ref` on the right are errors that say what to write
  instead. The alias always means the storage its target named where it was
  declared: a local named like the alias or like a variable of its target,
  declared later in a nested block of the alias's block, is another variable,
  not the target. A helper with an alias compiles as the same helper
  with the target written by hand. Copying or returning the alias copies the
  value; there is no way to rebind it. `foreach` aliases are #1932.
- A method declared `ref T`, `ref Bolt At(u8 slot) => ref bolts[slot];`, returns
  the storage its body names, which is all its body is: one `return ref` of a
  variable, a field or an array element, as a ref local's target (#3039). Each
  call of it is that storage, written where the call is, with the call's
  receiver and arguments in place of its own: `pool.At(i).x = 5`,
  `pool.At(i).x += 2`, `pool.Count()++`, `Word() = 6`, `pool.At(i).Move(1)`,
  `Nudge(ref pool.At(i))`, `ref Bolt last = ref pool.At(2);` and a read compile
  as `pool.bolts[i].x = 5` and the rest written by hand, to the same code. Like
  a ref local, it adds no pointer, address or object: the program cannot keep a
  reference, only name the storage again. The storage is the receiver's, a
  `ref` parameter's, a static field's or another ref method's result, and must
  be writable and of exactly the declared type: a parameter taken by value, a
  `const` element or a field of another type is an error at the method. A runtime
  index the call passes is read once, as a `ref collection[index]` argument's is,
  and the operands of `+=` and the other compound operators run once. A method
  whose storage is a global that the caller declares a local of the same name
  for, an element of an array of a receiver selected at run time
  (`pools[i].First()`), and a cycle of ref methods are errors that say what to
  write. A union that conforms does not project a ref requirement: switch on the
  case and call it there, or call a member whose body uses it.
- The members of a call's result are read and called on as those of a
  variable: `Make().x`, `Make().Read()`, `pool.At(i).motion.dx`. Through a ref
  method's call they are the storage's; through a call that returns a value, they
  are that value's, held in a compiler-owned local as a statement-bodied value
  helper's value is, which is no storage: writing one, passing it with `ref` or
  aliasing it is an error. The struct value of a helper whose body is
  one returned expression is not held yet, as it is not copied into a declared
  local (#1873). A call's result is not indexed (`pool.At(0).items[1]`
  is a syntax error): bind it to a ref local first, as
  `ref Bolt bolt = ref pool.At(0); bolt.items[1] = 2;`.
- A method called on an array element selected at run time, such as
  `walkers[i].Update()`, and a statement helper that takes one whole, as a
  parameter of an aggregate, enum or union type, such as `Draw(walkers[i])`,
  select the element once, and so do a method called on an aggregate field of
  such an element and a field of such an element passed with `ref` or to a
  parameter that takes it whole, of an aggregate, enum or union type
  (`walkers[i].motion.Step()`, `Step(ref walkers[i].motion)`,
  `Show(walkers[i].kind)`), when the call starts, as `ref walkers[i]` does: the
  index is evaluated into compiler-owned fixed storage that the body only reads,
  so a body that writes `i`, directly or through a call it makes, keeps working
  on the element it was called on. This is a language change (#1272): before it,
  such an argument was substituted by name, so the rest of the body moved to the
  element the new `i` selected. The call reads the index in place, at no cost at
  its start, when the body cannot write it and no helper body can name it on its
  own: a local of a calling helper, another such capture, or a variable whose
  root no helper names without declaring it, such as a field of the game the
  entry function declares. An index in a fixed union's case view is read in
  place only when the body writes no part of the union. Otherwise the index
  costs one byte of storage, a load and a store. For statement captures the
  Z80 family lists that byte in the build report as a captured value. A value helper (`=> expr`)
  keeps evaluating the index where its expression reads it, and so does a
  parameter of a built-in scalar type (`i8`, `u8`, `i16`, `u16`, `bool`):
  `Bump(values[i])` substitutes `values[i]` where the body reads the parameter,
  so a body that writes `i` before reading it reads another element (an `inline`
  value helper that reads such a parameter more than once reads the element once,
  where it first does: above). Each access
  the body makes through the element then costs what the target's
  runtime-indexed access costs (see the fixed-array paragraph above); the Z80
  family keeps the element address in HL from one access to the next, and NES
  can reuse a saved offset when the same array and unchanged index reach
  another field access on every incoming path.
- An operand that a call reads where it is stored, such as the position, frame
  and flip of a sprite draw or the box of a camera query, takes the forms the
  SDK names for it: a constant, a variable, a field path or an element with a
  constant index, and for some operands that plus or minus a constant. An
  argument that reaches such an operand, directly or through the parameters of
  the helpers that hand it on, alone, cast or combined with constants, and is in
  none of those forms, is evaluated once into a compiler-owned fixed local
  declared just before the statement that evaluates the call, of the type of the
  `i16` or `u16` parameter it is passed to, so it is computed at that width as
  the call computes it (`step * 100` with a `u8 step` of 3 passed to an `i16`
  holds 300, not its low byte; #1523), or of the enum parameter it is passed to,
  which converts it as the call does, a cast to the enum included
  (`(Effect)(mode + 1)`), or else of the type `let` would give it, an enum
  included, so an expression passed to a byte parameter keeps its width as a
  variable passed there does; the call then passes that local (#1317, #1358).
  Captured arguments are evaluated before the statement, in source order; an
  argument in one of those forms is read where the call reads it. An outer
  `(i8)` or `(u8)` cast stays on the call around the local, which holds what the
  cast converts, of the type `let` gives it or, when `let` gives none, as for an
  `i16` plus a `u16`, of the parameter's type, since the cast reads only its low
  byte, so the operand still sees the cast and its sign extension. This local
  is held for the form the operand takes, not for the value's sake: it costs
  one store, the local the
  developer would otherwise declare, and an argument already in one of those
  forms is passed as it is. A call its statement evaluates once whenever it
  runs is captured before the statement (a `while` or `for` condition at the
  top of each pass, and a guarded operand under its condition); one in a
  `do`-`while` condition, a `for` increment or a range end is captured in a
  scoped local in place on each pass (#2987). An argument whose type `let`
  cannot infer passed without a byte cast to a parameter that is not `i16` or
  `u16`, or one that writes a variable (an assignment, directly or in a value
  helper it calls), is reported at the argument. What the statement
  evaluates before a captured argument keeps source order as it does before an
  argument with effects (above): an earlier argument or operand that writes what
  the argument reads, or reads what it writes, is stored first in a fixed local
  of its own, and one with no value of its own to store, such as the index of
  the element an assignment writes, is reported. The body of a value helper
  stays one expression: an argument there that reads none of the helper's
  parameters is reported, and one that reads them is judged with the arguments
  of each call, constants folded, and reported at the body when the operand
  still does not read it in place. Functions `Main` never calls are left as
  written. A target that cannot read such a local where it compiles the call
  names the argument the local holds. Which operands read in place, and in which
  forms, is the SDK's to say (`Portable2DInternals.md`, "Expression arguments"); the
  language frontend only stores what it is told.
- The build report (`--build-report-out`) lists, in its `compilerStorage`
  section, on every target, each local the compiler declares to hold a
  construct: a captured argument, an argument or default an expanded call binds
  once (because it has effects, is read after a change, is written by the
  callee, or is read more than once), the value of a statement-bodied helper
  used anywhere but as the whole value of a local, and what the statement evaluates
  before such an argument or value, stored first to keep source order, an `&&`,
  `||`, `?:` or `switch` expression one of whose values is stored first, the part
  of a compound assignment's target (`*=`, `/=`, `%=`, `<<=`, `>>=`) that calls
  or writes something, evaluated once, the index of an element passed with `ref`
  or whole or aliased by a ref local, the index of a struct copy or of an
  initializer assignment evaluated once, a value an initializer assignment reads
  before it changes its target, a value converted to a union for a call, and
  each static field of a type that the compiled code names, whole, under
  `Main`, whose variables last for the whole program. Each slot gives the
  function written around the construct, named as written (`Crawler.Draw` for
  a method two structs declare, `Geometry.Move` for a static method; for an
  index or argument a helper's expansion captures, the caller), its size in
  bytes from its type, its `address`, the construct as the source spells it,
  why it needs storage, and its `position` as `path:line:column`, the path
  relative to the directory of the source file or project built. The position
  is where the node the storage is reserved for is written, and the construct
  is quoted as the source spells it there; a slot whose construct is not in
  one of the program's source files, such as one a library's source reserves,
  has no position and keeps the construct as the compiler lowered it. Slots
  whose lifetimes do not overlap share bytes, so two slots may give the same
  address and the sizes add up to more than the RAM they take. Slots are listed
  in the order the compiler allocates them, and a helper expanded at two call
  sites lists two. An index read in place takes no storage and is not listed.
  The report changes no emitted code.
- Keeping actors in an array and calling their methods in a loop still costs a
  little more CPU than one field per actor, because the loop runs its own
  control and selects each element at run time, where unrolled code has neither.
  Measured on the original runner-lift game with `EnemyState enemies[2]` (#1271) against
  the same game with one field per enemy, both built by the same compiler, over
  the two 1,000-frame scenarios `run` and `lift`, the array costs more active
  CPU per frame: Game Boy +1.8–2.4% (600–782 cycles, at most 1.1% of the whole
  frame), NES +1.2–1.9% (161–215 cycles, at most 0.7%), Master System +2.2–2.8%
  (578–746 T-states, at most 1.3%) and Game Gear +2.1–2.8% (554–747 T-states, at
  most 1.3%), while its program is smaller. On Game Boy almost all of it comes
  from three parts of iterating, measured in `run`: the two loops' own control,
  about 250 cycles (initializing the slot, then `INC`, store, compare and branch
  back on each pass); computing the element's address at the start of each pass,
  about 240 cycles (`LD A,(slot)`, the multiply by the 13-byte stride and
  `ADD HL,DE`, where unrolled code names each field's address); and comparing
  the slot with a variable such as `carriedEnemy`, about 80 cycles, where
  unrolled code compares with a constant. The accesses after the first one in a
  pass move HL or reuse X, and cost about what absolute addressing does. Code
  placement no longer adds to it: a loop that would straddle a bank boundary
  starts the next bank when it fits in one (#1277).

```c
struct PlayerState { i16 x; }

void MoveRight(ref PlayerState player)
{
    player.x += 1;
}

i16 ScreenX(PlayerState player) => player.x;

void Main()
{
    PlayerState player;
    MoveRight(ref player);
    i16 screenX = ScreenX(player);
}
```
- Return registers and calling conventions are target-owned; see
  `GameBoyTarget.md` and `NesTarget.md` for the current ABIs.
- Parameters live in fixed storage; there is no stack frame.
- Attributes:
  `[target(...)]` and `[intrinsic(...)]` are implemented (section 7), and
  `inline` is a modifier, not an attribute. A function's attributes go before
  its return type; on a function or a method they may also go before its
  `static`, `inline` or `pure`, as C# writes them, and the attributes written
  before and after those modifiers are one list (an `extern` function's
  attributes come first, section 7). Of the type declarations, a struct takes
  the one attribute `[text_sink]` (section 11, "Interpolated text") and an enum
  the one attribute `[opaque]` (section 3); the others take none.
- A parameter takes attributes before its type, as C# writes them:
  `static bool SetTile(i16 x, i16 y, [tile_name] i16 tile)`. The language gives
  them no meaning of its own, and they do not outlive parsing; an SDK reads them
  before type checking, as Portable2D's `[tile_name]` has the compiler number
  the tile names a program writes in `Scene.SetTile` calls
  (docs/Portable2DScenes.md, "Changing tiles"). A parameter attribute nothing reads
  changes nothing.

### Static interfaces

A static interface declares instance members: requirements, which end in `;`,
and members with a body, which end in a block or `=> expr;` (#3023).
Structs and nominal fixed unions opt in explicitly with the C#-shaped `:`
conformance list; there is no `implements` keyword. The same syntax composes
interfaces:

```c
interface IPosition
{
    pure i16 X();
}

interface IMovable : IPosition
{
    void Move(i16 delta);
}

struct HeroState : IMovable
{
    i16 x;
    i16 X() => x;
    void Move(i16 amount) { x += amount; }
}

i16 ScreenX(IPosition value) => value.X();
void Advance(ref IMovable value, i16 delta = 1) { value.Move(delta); }
```

- Interfaces own no fields, storage, constructors, static state, or runtime
  identity. A conformance entry must name an interface; a struct name is rejected as unsupported inheritance. Unknown and duplicate
  entries, composition cycles, and incompatible inherited requirements fail
  deterministically.
- Conformance is checked after `[target(...)]` selection. A required member
  matches by source method name, ordered parameter types and `ref` modes, and
  return type. A `pure` requirement needs an implementation that writes nothing
  its caller can see, which it meets whether or not it writes `pure`.
  Implementation parameter names and `inline` do not participate in conformance.
  Named arguments at an interface member call bind against the requirement's
  parameter names; defaults remain ordinary scalar parameters of the enclosing
  helper template, not part of an interface requirement.
- Receiver identity is `(concrete type, source method name)`, so unrelated
  aggregates may implement the same vocabulary. Calls are statically rewritten
  to one concrete receiver helper; no declaration order or runtime lookup
  selects an implementation.
- An interface type may appear only as a non-extern helper parameter, including
  `ref Interface parameter`. It cannot be stored in a local, field, static
  field, global, array, collection, resource, ROM/RAM table, or inferred `let`;
  returned; cast; indexed; measured with `sizeof`/`offsetof`; or used to access
  concrete fields. `Character actors[8]` is therefore rejected: declare a named
  closed union such as `CharacterSlot(Hero, Enemy) : Character` and store
  `CharacterSlot actors[8]` so the complete case set and stride remain visible.
  Templates can use only the behavior declared by the constraint.
- Every interface parameter specializes independently from its concrete call
  argument. Specialization is deterministic, reaches nested interface helpers,
  binds positional, named, and `ref` arguments plus defaults on ordinary scalar
  helper parameters, preserves `pure` and `inline`, and rejects unresolved
  concrete types rather than introducing dispatch. A recursive call with the
  same concrete types reuses its in-progress specialization and is then rejected
  as any other recursion is; a default that needs itself to be bound fails
  during specialization. A non-`ref` specialization keeps the existing read-only
  aggregate promise; caller-visible mutation requires `ref` both in the helper
  and at the call site.
- Target-neutral preparation performs conformance, specialization, receiver
  resolution, and erasure after target selection and before resource/SDK
  collection or any target's emission. Targets receive only concrete aggregate
  parameters and concrete calls. No interface table, slot, RTTI record, object
  header, box, hidden reference, thunk, interface parameter frame, heap
  allocation, or dynamic dispatch exists in the generated program.
- Distinct concrete type combinations may produce distinct specialized helper
  bodies. This is an explicit ROM-size tradeoff for zero runtime overhead, not a
  guarantee of minimum code size. An unmarked specialization shares one body
  only when the compiler's one decision shares its concrete shape ("One body or
  a copy at each call"): specializations with a receiver or an aggregate
  parameter remain substituted, and no interface-specific call ABI is added. Explicit `inline` retains its
  call-site substitution guarantee.

#### Member bodies

A member with a body is a trait's default method, as in Rust and in C# 8
default interface members, without dispatch: a struct that conforms to
the interface, directly or through interfaces it composes, and does not write
the member runs the body as a method of its own.

```c
interface ICounter
{
    pure u8 Read();
    void Add(u8 amount);
    pure u8 Twice() => Read() + Read();
    void Bump() { Add(Twice()); }
}

struct Hero : ICounter
{
    u8 value;
    u8 Read() => value;
    void Add(u8 amount) { value += amount; }
    u8 Quad() => Twice() + Twice();
}
```

- A body reaches the type through the interface's members alone: those of its
  interface and of the interfaces it composes, written without a receiver, as a
  struct method calls its own. It names no field, and its other names are those
  of the interface's scope, so a field of a conforming type named like a
  constant the body reads does not change what the body reads.
- A type that writes the member, as a struct method or a receiver function, a
  `[target(...)]` variant for the build's target included, runs its own; the
  member must then match the interface's signature, and be pure where the
  member is `pure`, as for a requirement.
  A type takes each body once, also when two interfaces it conforms to compose
  the one that gives it. Two different interfaces that give it a body for one
  member, also when one composes the other, are an error at the type's
  declaration naming both, unless the type writes the member.
- Members of one name that an interface and those it composes declare, or that
  the interfaces a type conforms to declare, are one member. A call of it
  through a value of an interface, a constrained type parameter, a union or a
  type that takes the body, or inside a body, names one declaration: the one
  that writes the body, else the first in the order the interfaces are written
  and composed.
- A body is specialized for each type that takes it, as a method written on
  that type: `hero.Twice()`, a call through an interface parameter, a generic
  `T : ICounter` and a struct method calling `Twice()` all call Hero's copy, and
  it compiles to the code of the member written by hand. A generic struct takes
  it for each closed type. A union that conforms projects the member to its
  cases, each of which conforms and so has it. No table, slot or dispatch
  exists. `inline` and `pure` mean what they mean on a method; `inline` needs a
  body.
- An error in a body is reported at the body, for each type that takes it when
  its message names the type, else once. A body that no type takes is checked
  only when one does.
- A requirement may return `ref T` (#3039), so the bodies reach a part of each
  type's state through one accessor that each type answers with its own field:

```c
interface IEnemy
{
    ref EnemyBody Body();
    pure i16 X() => Body().x;
    void HoldStill() { Body().stepX = 0; }
    void Throw(bool left) { Body().Throw(left); }
}

struct Crawler : IEnemy
{
    EnemyBody body;
    ref EnemyBody Body() => ref body;
}
```

  A type answers a ref requirement only with a ref method of its type, and a
  body may itself be a ref method over another (`ref i16 PosX() => ref
  Body().x;`).

### Closed generics

Structs, top-level helpers, extern prototypes (section 7), and
receiver methods may declare one or more type parameters, each with static-interface constraints or none; a constant
parameter (below) takes none:

```c
struct Cell<T> where T : IPosition
{
    u8 occupied;
    static u8 X(T value) => value.X();
}

inline i16 Difference<T, U>(T left, U right)
    where T : IPosition, IMovable
    where U : IPosition => left.X() - right.X();

Cell<HeroState> cell;
u8 x = Cell<HeroState>.X(hero);
i16 delta = Difference<HeroState, EnemyState>(hero, enemy);
i16 inferred = Difference(hero, enemy);
```

- A type parameter without a constraint, as C#'s, says nothing of its values but
  that they are values: a value of it is only stored (`=`, an initializer, a `let`, a
  field or an element of its type), passed (to a parameter of its type, or of a type
  parameter without a constraint that it infers), passed by `ref`, returned from a
  function of its type, or discarded. Any other use, a member, an operator, a
  conversion or a parameter of another type, is an error at the value that says to
  constrain the parameter (`where P : I`). The bind judges it in the generic's own
  body, whatever type argument a call gives it. A constrained parameter's body is
  still checked once it is specialized, in each instantiation.

  ```c
  inline void Remember<P>(ref P player, P other)
  {
      P copy = player;
      player = other;
      Keep(ref copy);
  }
  ```
- Arguments for type parameters must be concrete, closed structs, or named
  closed unions. Each must satisfy the complete transitive interface constraint set.
  Scalar, open, runtime and constant arguments are rejected; interfaces and aliases
  cannot themselves be generic.
- A generic struct's type parameters are inherited by its methods. A helper
  or receiver method may declare additional parameters. Closed types may appear in
  fixed fields, fixed arrays, locals, parameters, and results exactly where the same
  handwritten concrete shape is already supported; generics do not expand target
  layout or ABI capabilities.
- A type parameter's name is local to its declaration. Inside it the name means the
  parameter, even when the program declares a type of the same name; everywhere else
  it means the program's type, which may itself be an argument, as in `Cell<T>` for
  a program struct `T`, or `ActorSlots<N, 4>` for a program struct `N`.
- A static method closes its declaring aggregate before the method name:
  `Cell<HeroState>.X(hero)`. If the method declares additional parameters, their
  complete list follows the method name, as in `Box<Hero>.Pair<Enemy>(hero, enemy)`.
  `Box.Pair<Hero>(...)` does not infer or silently reinterpret an open owner.
- A closed use writes the complete list, such as `Cell<HeroState>` or
  `Difference<HeroState, EnemyState>(...)`. Helper type arguments may be omitted only
  when all type parameters have one unique solution from supplied argument types. The
  result type never participates in inference, and partial explicit lists are not
  accepted. Inference reads the receiver and the arguments of the parameters whose
  types mention a type parameter the call does not write, typed by the rule that
  types a `let`: a local, a field path, an element, a union case designation or the
  result of a call, which has the type of the specialization it calls; every other argument
  applies to its parameter by the rule of any call (see receiver methods): a byte
  for a word, a case of the parameter's union, or a type that implements an
  interface parameter; a constant takes as it is every integer parameter whose
  range holds it, so, unlike C#, which prefers the narrower type, `Put(hero, 5)`
  ties between `Put<T>(T, u8)` and `Put(Hero, i16)`. Of the helpers and receiver methods of one name a call may
  go to, generic or not, it takes the one all of its arguments apply to, the one
  that takes them all as they are before one that converts one, and on a tie
  between two helpers or two receiver methods the one that is not generic, as C#
  does; a tie between a receiver method and a helper, either of them generic,
  called without receiver syntax, is ambiguous. A generic one whose type arguments break its constraints does not
  take the call. A call that none of them takes, or that two of them tie for, is an
  error where it is written when it depends on no type parameter and no interface
  value, even in a generic body that nothing instantiates; one that depends on them
  is judged for each specialization.
- Specialization uses structural, canonical nested type identities and an ordered
  declaration/type-vector cache. Repeated equal constructions reuse one clone;
  distinct vectors receive independent aggregate layouts, receiver identities, and
  helper bodies. Fields, fixed arrays, locals, parameters, results, defaults,
  `ref`, named arguments, `pure`, `inline`, and capture-avoiding substitution retain
  their ordinary concrete semantics.
- Generic specialization runs before static-interface receiver specialization and
  before resources, Actors, or SDK collection. The closed clone is revalidated by
  the ordinary conformance, receiver, function-contract, and fixed-aggregate `ref`
  validators. A recursive call with the same concrete vector reuses its in-progress
  concrete callable and is then rejected as any other recursion is.
  Specialization that grows into an unbounded sequence of new type vectors, and
  infinite aggregate layout construction, fail instead of creating a runtime fallback.
- A non-generic alias may name a closed construction (`type HeroCell = Cell<Hero>`),
  and is resolved structurally before specialization. Alias declarations cannot have
  type parameters. A `where` clause without a declaration type-parameter list is an
  error rather than an ignored constraint.
- Distinct closed vectors can duplicate code or fixed layouts. This is the explicit
  ROM/RAM tradeoff for zero dispatch and zero metadata: preparation erases templates,
  type parameters, generic calls/type names, constraints, dictionaries, boxes,
  interface storage, generic slots, and generic ABI state.

#### Constant parameters

A parameter written `const N` stands for a byte-sized compile-time constant instead of
a type. Its usual job is a fixed array's capacity:

```c
interface IActor { pure u8 Value(); void Update(); }
struct Crawler : IActor { u8 value; u8 Value() => value; void Update() { value += 1; } }

struct Pool<T, const N> where T : IActor
{
    T slots[N];
    void UpdateAll()
    {
        for (u8 i in 0..N)
        {
            slots[i].Update();
        }
    }
}

const u8 MaxEnemies = 4;

struct Level
{
    Pool<Crawler, MaxEnemies> enemies;   // the same closed type as Pool<Crawler, 4>
    Pool<Crawler, 2> shots;              // a separate closed type
}

inline u8 Capacity<T, const N>(Pool<T, N> pool) where T : IActor => N;
```

- The argument is an integer literal or an integer constant of the program or the
  target, named as its scope names it (`MaxEnemies`, `Limits.Enemies`, or `Enemies`
  inside `Limits`), with any constant value: `const u8 Count = countof(table);` gives
  `Pool<Crawler, Count>` the table's length. It must be a value from 1 to 255; zero,
  negative, larger, runtime, and non-integer values are rejected where the argument is
  written, with the argument as written.
- A constant parameter takes no `where` clause, and a constraint on it is an error. A
  type cannot fill a constant parameter, and a constant cannot fill a type parameter.
  A constant parameter is a value: it cannot be used as a field, local, or parameter
  type, and generic unions cannot declare one.
- Inside the closed clone every use of `N` is the constant itself: array lengths, range
  bounds, conditions, and arithmetic see the literal value, so they cost exactly what
  the handwritten number costs. No field, register, or argument carries `N` at run
  time.
- Specialization keys on the value, not its spelling: `Pool<Crawler, 4>`,
  `Pool<Crawler, 0x04>`, and `Pool<Crawler, MaxEnemies>` share one layout and one set of
  methods, while `Pool<Crawler, 2>` is a separate type with its own layout and its own
  copy of every method. Each distinct capacity therefore costs its own RAM and, for
  non-inline methods, its own ROM.
- Helpers may declare constant parameters too. A constant argument may be written
  explicitly (`Twice<5>()`) or inferred from a closed argument type, as `Capacity`
  infers `N` from `Pool<Crawler, 4>`. An element of such a field infers its element
  type, so a helper called with `enemies.slots[i]` inside `Level` closes on `Crawler`.
- A target constant (`Viewport.Height`) is its value on the build's target, in a type
  (`Pool<Crawler, Viewport.Height>`) as in a helper's arguments (`Twice<Viewport.Height>()`):
  on a target whose screen is 144 lines high, `Pair(a, b)` with `a` built from
  `Viewport.Height` and `b` from `144` fills one constant parameter with both.

### Nominal fixed-layout unions

The declaration and matching surface follows the current
[C# unions proposal](https://github.com/dotnet/csharplang/blob/main/proposals/csharp-15.0/unions.md):

```c
interface IRoundScore { pure u8 Score(); }
struct PlayingState : IRoundScore { u8 ticks; u8 score; }
struct CompleteState : IRoundScore { u8 score; }
union RoundMode(PlayingState, CompleteState) : IRoundScore;

inline u8 Score(this PlayingState playing) => playing.score;
inline u8 Score(this CompleteState complete) => complete.score;
inline u8 Observe(RoundMode mode) => mode.Score();
```

- A union is nominal and closed. Its cases resolve in declaration order even
  when the case declarations appear later. Case types must be distinct
  fixed-layout structs, enums, or scalar values supported by both
  cartridge targets. A case struct may hold other structs
  without hidden identity, such as a `RetroSharp.Kinematics` piece
  (`struct Pacer { PatrolMotion motion; bool on; }`): their fields are laid out
  in the case in declaration order, each nested aggregate's fields in its place,
  exactly as if they were written in the case by hand, so a nested aggregate
  adds no byte and no access cost. Unknown, duplicate/equivalent, managed,
  recursive and union-valued cases fail before SDK or target lowering, as do
  array fields and union fields anywhere inside a case. The `u8` tag permits at
  most 256 cases.
- A case value converts implicitly to the union only when its concrete type
  matches exactly one declared case. Its type is the one a `let` of it would
  take, whatever the value is: a variable, field or element, an enum member
  (`Paint p = Color.Blue;`), a cast, a call, arithmetic (`Paint p = k + 1;` with
  `k` a `u16` goes to a `u16` case) or a `?:` or `switch` expression over
  numbers or over one struct case type. A constant whose type no case has
  converts to the one scalar case whose type holds its value
  (`union N(u16, A); N n = 3;`), and is reported when none or several do, with
  the cast to write. This conversion is available in union declarations,
  assignments, fixed-array elements, helper arguments, and inline union results.
  Construction clears the complete payload, copies the selected case fields,
  then commits the tag. Copying a union copies its payload bytes and tag. Direct
  access to the erased tag or payload is not part of the source surface.
- Zero-initialized union storage is always legal and deterministic: tag `0`,
  every payload byte zero, and therefore the first declared case containing its
  ordinary all-zero value. There are no observable illegal tags. Reordering
  cases changes this default case and is a source-level behavior change.
- `switch` statements use `case PlayingState playing { ... }`; switch
  expressions use `PlayingState playing => ...`. A type-only arm such as
  `None => ...` is accepted when `None` is a case type. Every case must appear
  exactly once. Missing, duplicate/subsumed, foreign, and fallback arms are
  diagnosed; a fallback is unreachable because all legal tags are covered.
- A conformance list follows the case list:
  `union CharacterSlot(Hero, Enemy) : ICharacter, IDrawable;`. Every case must
  explicitly satisfy every projected interface. Requirements with the same
  member name are merged once when their return and ordered parameter/ref
  signatures agree; the strictest `pure` requirement wins. Conflicting
  requirements and missing, ambiguous, impure, or signature-incompatible case
  implementations are diagnosed with the union, case, and member.
- A projected call first selects the case with ordinary tag comparisons and then
  invokes that case's concrete receiver helper directly. Runtime indexing
  computes the selected element address once and performs the same closed tag
  branch on its original payload. There is no runtime receiver search, interface
  slot, or compiler-selected representation.
- Projected non-`ref` parameters and pure queries retain the ordinary read-only
  aggregate contract. A mutating projected receiver writes the selected payload
  in place; a helper that may replace the whole union or change its tag requires
  `ref UnionType` and `ref` at the call site. The selected payload is never
  boxed or copied into interface state.
- A declaration-pattern name is a zero-copy view of the selected payload, used
  as a local of its case type is. Its fields read and write the payload, and so
  does the designation of a scalar or enum case (`case u8 n { n += 1; }`);
  receiver helpers such as `playing.Update()` run on it in place; `ref` union
  parameters, read-only non-`ref` union parameters, `pure`, and `inline` keep
  their ordinary fixed-aggregate contracts. Wherever a value of its type
  stands, the designation, a nested aggregate of it such as `pacer.motion`, or
  one of its scalar fields is that value: in an expression (`score = n + 50;`);
  copied to a variable, a field or an element of its type, declared or assigned
  (`Walker copy = w;`, `walkers[i] = w;`, `motion = pacer.motion;`), which
  snapshots the selected fields; and converted to a union with a case of its
  type, the union it views or another one, declared, assigned to any union
  storage, set in an initializer or passed to a union parameter
  (`Mode saved = w;`, `slots[i] = w;`, `holder.mount = w.hp;`, `Score(w)`,
  `Take(pacer.motion)`), which switches that union to the case with those
  values. A nested aggregate of a designation is a view too: its fields read
  and write the payload (`pacer.motion.x += 1`), its receiver helpers run on it
  (`pacer.motion.Step(2, 3)`), and it can be passed to a helper, `inline`,
  `pure` or neither, called as a statement, by `ref` or not, or in an
  expression without `ref`. A call on a designation or one
  of its nested aggregates, written on it (`playing.Update(v)`) or taking it as
  an argument (`Update(playing, v)`), binds its arguments as the same call on a
  local of its type does, in a `case` block as in a switch arm. Helpers called
  on a designation or one of its nested aggregates are always inlined, since
  the view has no storage of its own to pass; for the same reason, assigning to
  a struct designation or nested aggregate as a whole
  (`pacer.motion = other;`) and passing it by `ref` in an expression are
  reported. A value of a case's type passed for a union parameter (`Score(w)`,
  `Score(5)`, `cells[Kind(plain)] = 3`) is converted where the call is: the
  union is built once, in a compiler-owned local of the union's size that the
  build report lists (`compilerStorage`), one per call that converts, just
  before the statement that passes it, in source
  order with what the statement evaluates before the call, and the helper,
  whatever its kind, takes that union, so what it writes afterwards does not
  change the value it was passed. A `while` or `for` condition builds it at the
  top of each pass. Where a condition decides whether the call runs (the right
  of `&&` and `||`, a branch of `?:` or of a `switch` expression, as in
  `mode switch { Walker w => Score(w), u8 n => Score(n) }`), the union is built
  under that condition, as an argument with effects is evaluated there. Where
  a loop evaluates it after its body (a `do`-`while` condition, a `for`
  increment, a range end), the union is built in place on each pass, in a
  scoped local, as a captured argument is. A helper written as one
  expression that converts inside (`u8 Bodied(Walker w) => Score(w);`) builds
  the union before its return, so its value is computed by a statement and a
  call of it is held as that of a statement-bodied helper
  is. A struct value that names no storage (`Score(Make())`) is held
  once in a local of its own type and converted from it. A union value that
  names no storage, such as the one a helper returns (`Score(Pick(n))`), is
  held the same way, in a union local built once before the statement. A
  helper that returns a union and computes it with statements builds it in a
  union local declared or assigned with its value, each `return` storing the
  case it returns there; any other use of its value, as an argument, an
  operand, a `switch` subject or another helper's return, builds it in such a
  local before the statement. A statement-bodied value helper called on a designation gives its
  value as on a local: it fills a local declared or assigned with it in place,
  any other use computes it before the statement, and an argument with effects
  runs once. A `void` helper copied there returns from itself, not from its
  caller, as any helper does: when code follows a `return;`, the copy keeps one
  compiler-owned `bool` that the build report lists, set by the return and read
  where that code would run.
- Union locals, parameters, fixed arrays, inline results, and ordinary aggregate
  fields are legal wherever the equivalent concrete aggregate shape is already
  legal. A union-valued field is flattened into the owning aggregate at explicit
  offsets as the same tag plus maximum-payload bytes; it adds no nested object,
  reference, or aggregate ABI. A union array field, such as `T slots[N]` in a
  closed generic struct with `T` a union, keeps one tag-plus-payload element per
  slot at the union's stride, and a field path such as `pool.slots[i]` reads,
  assigns and calls projected members on its elements as on a local union array.
  An aggregate that has a single union field cannot also have an array field;
  keep the array in an aggregate of its own. Closed generic aggregates and
  helpers may store, pass, query, and mutate a conforming union when their
  static-interface constraints admit that union. Union cases themselves still
  require the fixed layouts described above.
- Generic unions close through constrained specialization before layout, for
  example `union Option<T>(None, T) where T : ICase;`. Every concrete
  `Option<PlayingState>` receives one closed layout. Open type parameters,
  constraints, generic names, and templates are erased before SDK/resource
  collection and target emission.
- The explicit costs are one RAM byte for the tag, the maximum case payload
  rather than the sum of all payloads, payload clear/copy stores on case
  conversion, and direct tag comparisons/branches on consumption. A fixed
  `U items[N]` therefore uses stride `sizeof(U) = 1 + max(sizeof(case))`;
  runtime access computes `base + index * stride`. Projected members add one
  closed tag branch per case and may duplicate that branch body across concrete
  specializations or explicit `inline` call sites. Unmarked generated helpers
  may share or outline code only under the ordinary target policy; there is no
  interface-specific thunk or promise of minimum ROM size.
- Union conformances, projected requirements, interfaces, and generated case
  dispatch structure are erased before SDK and target lowering. There is no
  allocation, box, object header, reference wrapper, RTTI, vtable, reflection
  metadata, lifetime state, generic dictionary, interface table, or dynamic
  dispatch. The generated shape and proportional CPU cost are tested against a
  handwritten tag-plus-payload implementation on Game Boy and NES.

Projected calls work through locals, fields, arrays, ordinary parameters, and closed generic modules without changing the physical union representation:

```c
interface ICharacter { pure u8 Value(); void Update(); }
struct Hero : ICharacter { u8 value; u8 Value() => value; void Update() { value += 1; } }
struct Enemy : ICharacter { u16 x; u8 value; u8 Value() => value; void Update() { value += 2; } }
union CharacterSlot(Hero, Enemy) : ICharacter;

struct SlotBox<T> where T : ICharacter { T current; }
inline void Step<T>(ref SlotBox<T> box) where T : ICharacter { box.current.Update(); }
inline u8 Read(CharacterSlot value) => value.Value();
inline void Mutate(ref CharacterSlot value) { value.Update(); }

CharacterSlot local = hero;
CharacterSlot slots[2] = [hero, enemy];
SlotBox<CharacterSlot> box = { current: local };
u8 index = 1;
slots[index].Update();
u8 observed = slots[index].Value();
Step<CharacterSlot>(ref box);
Mutate(ref local);
```

When the largest-case stride wastes more RAM than a separate-pool layout, the
author can choose an explicit tag-plus-index handle. This is ordinary source
storage and branch/lookup code, not another union representation:

```c
enum CharacterKind { Hero, Enemy }
struct CharacterHandle { CharacterKind kind; u8 index; }

Hero heroes[1];
Enemy enemies[6];
CharacterHandle characters[7];
u8 slot = 3;
if (characters[slot].kind == CharacterKind.Hero)
{
    heroes[characters[slot].index].Update();
}
else
{
    enemies[characters[slot].index].Update();
}
```

The compiler never changes a named closed union into separate pools, never
changes a handle into inline payload storage, and never chooses between them.
The author owns that RAM/code tradeoff explicitly.

---

## 7. Intrinsics

An intrinsic names hardware work a target does for a library's source, such as
`vblank_wait`, `pad_read` or `bank_read`. A top-level extern function carries its
id as metadata:

```c
[target("gb")]
[intrinsic("vblank_wait")]
extern void gb_vblank_wait();

inline void WaitFrame() {
    gb_vblank_wait();
}
```

Every target resolves `vblank_wait` through the target intrinsic catalog.
The example restricts the declaration to the Game Boy. Omit the target
attribute to make the same wait available on every machine. The call waits
for a fresh vertical blank and publishes pending hardware transfers. See
[Target Intrinsics](ArchitectureOverview.md#target-intrinsics) for the other
operations available to a source library. Extern intrinsic prototypes are not ordinary inline
helpers: an extern whose intrinsic the target provides is checked at its
declaration whether or not it is called — its return type must match the
intrinsic's, and a struct or union may stand only at a slot where the
intrinsic takes storage (as `battery_ram_out<T>(u16 at, T storage)` does at
`storage`), any other slot taking a number (RS3103). The number of arguments is
checked at each call (RS3104), and an extern for an intrinsic the target does
not recognize fails when a call reaches it instead of emitting an empty
function.

An extern prototype may declare type parameters, without constraints, as a
helper does: `extern void battery_ram_out<T>(u16 at, T storage);`. Each call
closes them from its arguments, and the target lowers the intrinsic for that
type, in place, as it lowers any intrinsic: no code is shared between two
types, and there is no body to specialize. It is how a library hands a target
a value of a type only the game declares.

An extern prototype may be marked `pure`
(`pure extern i16 portable2d_sprite_width(i16 spriteId);`) to state only that
calling it writes nothing; it may read state that changes between statements, as
the SDK's input, camera and scene queries do. A helper argument that calls it is
then substituted by name like any other pure value, so a query whose result must
stay a compile-time constant keeps it. Within one statement a pure call may be
evaluated zero, one or several times; it is never cached, folded or hoisted
across statements, loop iterations or a frame wait. An extern without `pure` is
assumed to read and write anything.

Target compilation accepts `import RetroSharp.Portable2D;` as the explicit
source-level SDK library form, and project manifests can load
`RetroSharp.Portable2D` through `libraries`. SDK dot-calls require an imported
library or a host/project-supplied library; source that does not use the SDK can
compile without loading it. Generic C# compiler hosts receive no implicit SDK
libraries: they must compose every library in the registry they pass. The CLI
supplies its bundled Portable2D default for ordinary source/project builds;
`--no-default-libraries` disables that host default for an explicit replacement
or SDK-free build. Hosts can also provide a custom `SdkLibraryRegistry` so
additional import paths inject source-level SDK libraries, and the CLI can build
the same registry from local source-only packages passed with `--lib-path` or
declared through project `libraryPaths`. A package is a directory with
`retrosharp-library.json` declaring `import`, `sources`, and optional `targets`;
sources are loaded relative to that directory. An unknown library (RS3410),
an unsupported target (RS3402) or an import cycle (RS3404) points to the
`import` directive, including one in another library. A project import
points to its entry in `libraries`. When the build loads a package automatically,
an unsupported target points to the package's `targets`.

Library manifests can also opt into physical namespaces with
`rootNamespace`, `sourceRoot`, and `namespaceMode: "physical"`; each file of
the package and of the importing program is read once, the declarations of the
package's folders take unique internal symbols, and those symbols are written
into the trees read wherever the importing program or the package names them,
its references to declared package static methods included. The built-in `RetroSharp.Portable2D`
package lives under `sdk/RetroSharp.Portable2D` and defines helpers such as
`Video.WaitVBlank()`, `Input.Poll()`, `Audio.Update()`, `Music.Play(...)`,
`Sfx.Play(...)`, `Camera.SetPosition(x, y)`, `Camera.Apply()`, camera AABB
queries, and `Sprite.Draw(...)`. They are library source over target-selected
extern intrinsics and plugin operations. Functions and the
methods of a struct can carry `[target("gb")]`, or `"nes"`, `"sms"`, `"gg"` or `"md"`; the active
cartridge compiler filters non-matching variants before constant folding and
function indexing, so portable helper code can share one helper name while
selecting the correct target extern. Two declarations of one name that both
remain for a target, such as two `[target("nes")]` variants or one variant
beside an untargeted declaration, are an error at the second declaration: rename
one or give each a different target. A type name (struct, enum,
interface, union or type alias) is declared once per namespace: a second
declaration of the name, whatever its kind, is an error at the declaration that
says to choose another name. A game type may still hide a type of an imported
library's own namespace. A call whose candidates all have variants only for
other targets gives the same error in direct and receiver syntax (`Draw(h)`
and `h.Draw()`), including generic calls. A function of the same name outside
the call's candidates does not supply a variant. A missing call requires no
storage to pass a receiver or a `ref` argument, so either can name a union case
in a branch the compiler folds away. The receiver and arguments still count
in written order when checking a pure function. Inferring a missing call's result for
`let` requires all variants to agree on a type, even in a branch the compiler
folds away. Give the local an explicit type if the variants disagree. For a
returned struct or union, use a mutable local such as `Box<Hero> x = Draw(h);`.
The missing variant error appears where
`Main`, or what it reaches, calls the function, placed at that call and
naming the function as its author calls it and the function that calls it
(`'Colors.Apply' has no variant for target 'gb', called in function 'Main'`):
add a variant for the target or drop the target from the project; for a library
function, call it only where the target has it. Code the compiler does not emit
does not count: a function nothing reaches, a branch a constant condition folds
away (`if (Viewport.Width == 256) { ... }`) and code after a `return` that
always runs may name it. A call by name of a function that no scope of the
caller declares, for any target, is an error (RS1404) on every target, wherever
it is written, in the author's code or a library's, also in a function nothing
calls, and in a branch a constant removes. The scopes are the caller's struct,
whose instance methods an instance method calls by name, and the program's
top-level functions; a static method is called through its declaring type (`G.Twice`),
also inside it, and a method of another struct, or of the receiver of a
function with a `this` parameter, through its receiver (`h.Bump()`). Each such call is reported, in
source order, in one build. It is placed at the call and names the
function and its caller as their author wrote them. In either namespace mode,
if the function is declared in a namespace the caller does not see, the
message names that namespace and suggests a directive for the caller's file
(`using Game.Frame;`). When several namespaces declare that function, the
message lists their directives and asks the caller to open just one of them.
When a declared function has a close name, or the call is a static method
without its declaring type or a method of the receiver without it, it says which to call
(`Function 'Mising' called in function 'Main' is not declared; call 'Missing', or declare 'Mising'.`);
when the name is only a method of other structs, it names them
(`is a method of 'Enemy'; call it on a receiver of type 'Enemy'`). Target intrinsic descriptors own the
target contract: intrinsic id, arity, return kind, and compile-time operand
roles. The resolver rejects extern declarations whose source
return type does not match the descriptor before backend emission. Library
helpers can be capability-gated and value-returning: Game Boy exposes
`Scene.TileFlagsAt(x, y)` (a two-argument query returning the tile flags) over the
`RetroSharp.Portable2D.WorldTileFlagsAt` plugin operation, while the other targets — which lack the scene tile-flag
collision query — remove that `[target("gb")]` helper before function indexing.
Parameterized `inline` helpers substitute their arguments directly into the
operation, so these calls stay byte-identical to the direct SDK form. Physical
package rewriting only captures dot-calls for static methods the package
actually declares, so resource declarations such as `Camera.Init`, `Scene.Load`,
`Sprite.Asset`, and `Animation.Clip` still lower through the existing SDK
declaration path.

Portable2D resources use top-level compile-time resource declarations as their
permanent general form:

```c
SpriteAsset Player = Sprite.Asset("assets/player.aseprite");
AnimationClip PlayerRun = Animation.Clip(Player, "run");
MusicAsset Theme = Music.Asset("assets/theme.vgz");
SfxAsset JumpSfx = Sfx.Asset("assets/jump.vgm");
SceneAsset Stage1 = Scene.Load("assets/stage1.tmx");
BackgroundPalette LevelPalette = Palette.Background(0, 0, 1, 2, 3);
SpritePalette PlayerPalette = Palette.Sprite(0, 0, 0, 1, 3);
```

This is the canonical `SpriteAsset Name = Sprite.Asset(path[, maxPaletteSlots])`
shape: `path` is a non-empty compile-time constant string, and `maxPaletteSlots`
a compile-time integer constant with the value `1` or `2`. Global resource handles such as `PlayerRun`
use PascalCase, while local and runtime values continue to use camelCase.

`SpriteAsset` also has one deliberately narrow block-local form in the
straight-line body of `Main` or an ordinary nested block:

```c
void Main()
{
    SpriteAsset player = Sprite.Asset("assets/player.png");
    Sprite.Draw(player, 8, 16, 0);
}
```

The local name becomes visible only after its declaration, uses camelCase, and
is fully erased. Entering or leaving its block creates or destroys nothing.
Declarations in branches, loops, switches, helpers, or other functions
remain unsupported. A block-local handle cannot be passed to a helper
parameter, including through `inline` forwarding, stored, captured or aliased;
resource returns and arrays of resource types remain invalid. Same-named
resources in distinct ordinary sibling blocks have separate canonical
compile-time identities.

#### Asset selectors

A field, static field, local or parameter whose type is a resource declaration type
(`SceneAsset`, `MusicAsset`, `SfxAsset`, `SpriteAsset`, `AnimationClip`, a
palette type, or any other type a resource factory declares) is an asset
selector (#1445): it holds one of the program's top-level declarations of that
type, chosen at run time, from a closed set the compiler knows. A resource
declaration type is the SDK's: a type or type parameter of the program named
like one the build's SDK declares, such as `struct SceneAsset`, is an error at
its declaration that asks to rename it.

```c
SceneAsset RoomA = Scene.Load("room-a.tmj");
SceneAsset RoomB = Scene.Load("room-b.tmj");

struct Door { SceneAsset target; }

void Go(SceneAsset scene = RoomA) { Scene.Activate(scene); }

void Enter(ref Door door)
{
    if (door.target == RoomB) { Music.Play(ThemeB); }
    Scene.Activate(door.target);
}
```

- A selector is stored in one byte, the index of its handle among the
  top-level declarations of its type in source order; storage that was never
  assigned holds the first declared one. A type with more than 256 top-level
  declarations, or with none, cannot be selected: a local of it, a value
  passed to a parameter of it, and any value stored into or read out of a
  field or static field of it, is reported. A field the program never uses,
  such as one of an SDK type it does not use, is allowed and costs nothing,
  and so is a function that passes a parameter of a type with none on as it
  is, not in a conditional, such as `Scene.Activate` in a program that loads
  no scene: no call can enter it.
- It is assigned, initialized (in a declaration, a struct initializer or a
  parameter default) and passed to a selector parameter only from a declared
  top-level handle of its type, from another selector of its type or from a
  conditional of them (below). `==` and
  `!=` compare it with a handle or a selector of its type. Any other use, such
  as arithmetic, a cast, a compound assignment, `let`, a `ref` selector
  parameter, a handle of another type or a block-local handle, is reported. A
  struct holding a selector can be passed by `ref` as usual.
- Where a call takes a handle, as `Music.Play`, `Sfx.Play` or
  `Sprite.Draw` do, a selector argument becomes a chain of
  compares over the declared handles of its type: in a statement,
  `if (track == 0) { Music.Play(ThemeA); } else { Music.Play(ThemeB); }`,
  and in a value, the same chain as `?:`. Each branch names its handle as a
  constant and compiles exactly as source that names it, so every later
  analysis, such as scene activation, sees ordinary calls. The last handle needs no compare. The chain covers every declared
  handle of the type, so its cost is one compare and branch per declared
  handle but the last, and one copy of the call per handle. A function whose
  parameter is a selector, as `Scene.Activate`'s and
  `Scene.BeginActivate`'s are, takes the byte, and the chain stands where
  its body passes the parameter to a call that takes a handle: a call of it
  is one copy of the function, with the compares around the handle's use
  alone (#3750).
- A conditional `c ? a : b` whose branches are assets of one type, each a
  declared handle, a selector or another such conditional, is taken wherever
  an asset of that type is (#3957): `Sfx.Play(hp == 0 ? DieSfx : HurtSfx)`,
  `SfxAsset pick = hp == 0 ? DieSfx : HurtSfx;`, or an argument for a selector
  parameter. Where a call takes a handle it is the `if`/`else` an author
  writes, `if (hp == 0) { Sfx.Play(DieSfx); } else { Sfx.Play(HurtSfx); }`
  (a selector branch is its chain in that branch), and builds the same code;
  where a selector stores it, it stores the conditional of the branches'
  indices. The condition is evaluated once, before the call's other
  arguments, as a selector is read before them; each other argument is
  evaluated once, in its order. A branch of another asset type, or one that is
  no asset, is reported at that branch, and `let` infers no asset type from a
  conditional either.
- A chain that a constant decides stands for the one call it makes, in setup
  position too, as any `if` a constant decides does: a helper's selector
  parameter is decided at each call that passes a declared handle, as the call
  expands the helper. A local its function assigns only where it declares it
  holds that value wherever it is read, so passing it passes its handle, with
  no chain. A chain whose selector is chosen at run time (a field, a local
  assigned again, or a parameter passed one) is an `if` like any other, so a
  setup call in it leaves setup position: a `Text.Print` there prints at run
  time with the font the selector holds (#3233).
- The language lowers selectors before any other pass prepares the program,
  target-neutrally; code that holds no selector is left as it was, so naming
  a handle where a call takes it keeps today's lowering. Asset
  returns and arrays of selectors remain invalid.

`Animation.Clip(Hero, "walk")` takes a sprite asset declared at top level and a
constant string, the name of a tag of its Aseprite file.
Music, SFX, and scene paths are non-empty compile-time constant strings. Palette
slots and their four logical tones are compile-time integer constants; tone
values are `0..3`, while the selected target validates its available slots.

Every compile-time operand, of a resource declaration or of an SDK call, takes
any constant expression of the language, the value the fold gives it: a
literal, a named constant or a struct's, an enum member, `sizeof`, `countof`, a
constant array's element, or arithmetic and casts over them, so
`Sprite.Asset(Art, Palettes.Hero)` builds as its literals do. An operand with
no constant value stops the build at it with one wording, such as
`Sprite asset 'Hero' maxPaletteSlots is not a compile-time constant integer. Write the value directly as a literal or a constant expression.` or
`Scene.SetTile argument 3 is not a compile-time constant string. Write the value directly as a literal or a constant expression.`

These declaration types are package-owned compile-time designators, not general
runtime types. The compiler erases each declaration, initializer, path, and
handle before runtime storage is assigned, so the forms add no resource object,
identity, allocation, string, or storage. Handles are valid only in their
supported compile-time asset-reference positions, and as the values an asset
selector holds ("Asset selectors" above): sprite APIs consume
`SpriteAsset`, `Animation.Frame(...)` consumes `AnimationClip`, and `Music.Play(...)` /
`Sfx.Play(...)` consume their matching audio handles. A resource factory called
as a statement with a hidden name operand, such as `Sprite.Asset(name, path)`, is
rejected with the declaration to write. Moving an existing declaration local is
opt-in; top-level declarations remain supported permanently.

Project-level source organization is deliberately separate from library import.
The CLI accepts `retrosharp.json` or `*.retrosharp.json` manifests with
`target`/`targets`, `output`/`outputs`, `sources`, `libraryPaths`, `libraries`,
and host-only NuGet source-library fields `packageSources`, optional
`packageSourceMappings`, and `packageDependencies`. The latter uses isolated,
explicitly mapped feeds and exact direct versions, records transitives in
`retrosharp.lock.json`, and is resolved by the
CLI before any target begins compiling; compiler/frontend/target layers do
not receive feeds, credentials, locks, or NuGet types. `--restore`,
`--locked-mode`, `--no-restore`, and `--offline` control only this host step.
The listed source files are read in order, relative to the project file, and
compiled as one game program. A project can declare multiple cartridge targets
and per-target outputs such as `bin/runner.gb` and `bin/runner.nes`; `--target`
and `--out` remain command-line overrides for focused one-target builds. This is
the low-friction path for splitting a game across files without turning each
folder into an importable package. Local libraries remain the encapsulation
boundary for reusable or third-party units: `libraryPaths` discovers local
packages and `libraries` names the import paths loaded by the project. Game code
normally names already-loaded APIs with `using` directives rather than declaring
library loading in each source file; source-level `import` remains the
explicit/transitional library-injection form.

By default the files of a project share top-level declarations in the global
namespace. A library `import` applies to the whole project. Each `using` opens
a namespace only in its own file, including in projects with no namespace
settings. If `main.rcs` opens `Lib.Art`, a call in `draw.rcs` still needs its
own `using Lib.Art;` or a qualified name such as `Lib.Art.Paint()`.

Projects and source-only library packages can opt into physical source
namespaces with `rootNamespace`, `sourceRoot`, and
`namespaceMode: "physical"`. In that mode, folder names under `sourceRoot`
become namespace segments at compile time: `src/player/rules.rcs` belongs to
`Root.Player`, and `src/camera/rules.rcs` belongs to `Root.Camera`. The source
language does not allocate namespace objects or runtime metadata; the compiler
rewrites declarations plus path-qualified type names, top-level function calls,
and static references to internal identifiers before normal target lowering.
An internal identifier joins the namespace and the name with `_`
(`Root_Player_PlayerState`), so a name with `_` can spell another namespace's
path: a type, function or constant whose internal identifier is that of another
declaration of its kind, such as `struct Player_State` in `Root` beside
`struct State` in `Root.Player`, or an author's `u8 Root_Player_Step()` beside a
physical library's `Step` in `Root.Player`, is an error (RS1012) at the later
declaration, which names both as written, with the namespace of each that has
one, says that a declaration in a namespace compiles to the namespace's names
and its own joined by `_`, without quoting the joined name, and says to rename
one. A namespace with no letter or digit, such as a root `_`, joins `__` before the name, so a
declaration whose internal identifier would begin with `__rs_`, the prefix the
compiler and the SDK reserve (section 3), is an error (RS1014) at it, which says
to give the namespace a name that begins with a letter. `Main` keeps its name in
every namespace. A file can open physical namespaces with C#-style directives such as
`using Root.Player;` and then refer to `PlayerState`, `PresentFrame(...)`, or
`FramePresenter.Present(...)` without repeating the root-qualified path. A
name is found in the nearest scope that declares it, in C#'s order: the file's
own namespace, then each namespace around it, nearest first; then the
project's globals, which have one name everywhere; then the namespaces the
file's `using` directives open; then the first names of paths into the
project's own namespaces, each where that namespace declares the path's next
name, so a folder `hud/` starts `Hud.Rows` before a library's type `Hud`, and
a game rooted at `Game` still calls Portable2D's `Game.Run`; then the
declarations of the files outside every
namespace (plain libraries, generated asset code); then the root namespaces of
the libraries the project imports, which every file opens; then the top level.
A library's file sees only the libraries' declarations, as a C# library does
not see its consumer: a project's names reach it only after `global::`. A file
outside every namespace sees the other files outside them, its usings, the
roots and the top level. A type, constant or global outside every namespace
named as the first name of a project namespace, such as a plain library's
`struct Game` beside a game rooted at `Game`, is an error (RS1013) at it, since
`global::Game` would no longer reach the namespace. As in
C#, a namespace inside or beside the file's own one is not seen without a
`using` or a path: from `Root`, a type of `Root.Player` is `Player.PlayerState`
or, after `using Root.Player;`, `PlayerState`. A name two namespaces of one
level declare is ambiguous there, and a type hides a namespace of its name. A
path such as `Art.Width` names a namespace inside the file's own one, then
inside each one around it, then as written, then inside a namespace the file
opens or a root, which, unlike in C#, also opens the namespaces inside it; a
folder may be spelled as written
(`level.Paint()`). In `X.M` the nearest `X` wins, as in C#: when that `X` declares no
`M`, `X.M` is an error that names the farther type that declares it and the
path to write, such as `RetroSharp.Portable2D.Scene.Load(...)` beside the
game's own `struct Scene`. `global::`, as C#'s alias qualifier, starts a name or a
path at the global namespace, past every nearer scope: `global::Game.Player` is the
type `Player` of the namespace `Game` and `global::Count` the top-level `Count`,
whatever the file, its namespace or its usings declare; it starts a type, a call,
a member path, an element, a `countof` or a plain name. A local, a
parameter or a type parameter of its name in scope is an error at it (RS1120),
which says to rename that declaration, until #2973. `global` is no keyword: only
`global::` means it. Usings
must appear at the top of the file before declarations, have no alias or wildcard
form, and are consumed by the namespace rewrite before target lowering. `Main`
remains the entry point name.

---

## 8. Grammar updates (EBNF excerpt)

Current parser support includes top-level plain enum and struct declarations,
identifier-based member access as an expression and as an lvalue, member access
through fixed-size array elements such as `actors[i].x` or `actors[i].motion.x`,
method calls on an element or a field of one such as `actors[i].motion.Step()`,
and fixed-size arrays as local or aggregate fields with constant or byte-backed
runtime index reads/writes. The grammar still recognizes reserved `ptr<T>` type
syntax for backend-facing size markers, but public semantic analysis rejects
`ptr<T>` storage, signatures, casts, struct fields, and pointer dereference
lvalues.

```
Program       = (ImportDecl | UsingDecl)* TopLevelDecl* EOF ;
ImportDecl    = "import" QualifiedIdent ";" ;
UsingDecl     = "using" QualifiedIdent ";" ;
ResourceDecl  = Type Ident "=" DotCall ";" ;
QualifiedIdent = Ident ("." Ident)* ;
Type          = "void" | "u8" | "i8" | "u16" | "i16" | "bool" | "string"
              | "ptr" "<" Type ">" | ("global" "::")? QualifiedIdent TypeArguments? ;
TypeParameters = "<" "const"? Ident ("," "const"? Ident)* ">" ;
TypeArguments = "<" (Type | Literal) ("," (Type | Literal))* ">" ;
TypeConstraint = "where" Ident ":" QualifiedIdent ("," QualifiedIdent)* ;
QualifiedCall = Ident TypeArguments? ("." Ident)+ TypeArguments? "(" Arguments? ")" ;
ConstDecl     = "const" Type? Ident "=" ConstExpr ";" ;
ConstArrayDecl = "const" Type Ident "[" ConstExpr? "]" "=" "[" ConstExpr ("," ConstExpr)* "]" ";" ;
TypeAlias     = Attribute* "type" Ident "=" Type ";" ;
Attribute     = "[" Ident ("(" Expr ("," Expr)* ")")? "]" ;
ConstExpr     = Literal | EarlierConstIdent | SizeOf | OffsetOf | CountOf
              | ConstExpr "?" ConstExpr ":" ConstExpr
              | ConstExpr ("+" | "-" | "*" | "/" | "%" | "<<" | ">>" | "&" | "^" | "|") ConstExpr
              | ("+" | "-" | "~") ConstExpr ;
SizeOf        = "sizeof" "(" Type ")" ;
OffsetOf      = "offsetof" "(" Type "," Ident ")" ;
CountOf       = "countof" "(" QualifiedIdent ")" ;
EnumDecl      = Attribute* "enum" Ident "{" (EnumMember ("," EnumMember)* ","?)? "}" ;
EnumMember    = Ident ("=" Expr)? ;
ConformanceList = ":" QualifiedIdent ("," QualifiedIdent)* ;
InterfaceDecl = Attribute* "interface" Ident ConformanceList? "{" InterfaceMethod* "}" ;
InterfaceMethod = ("inline" | "pure")* "ref"? Type Ident "(" InterfaceParameters? ")" (";" | Block | "=>" "ref"? Expr ";") ;
InterfaceParameters = InterfaceParameter ("," InterfaceParameter)* ;
InterfaceParameter = "ref"? Type Ident ("[" Expr "]")? ;
StructDecl    = Attribute* "struct" Ident TypeParameters? ConformanceList? TypeConstraint* "{" (Field | StaticField | ConstDecl | ConstArrayDecl | Function)* "}" ;
StaticClassDecl = "static" "class" Ident "{" (StaticField | ConstDecl | ConstArrayDecl | StaticMethod)* "}" ;
StaticMethod  = "static" Function ;
UnionDecl     = Attribute* "union" Ident TypeParameters? "(" Type ("," Type)* ")" ConformanceList? TypeConstraint* ";" ;
Field         = Type Ident ("[" Expr "]")? ";" ;
StaticField   = "static" VarDeclarator ";" ;
Statement     = Block | ConstDecl | RefLocalDecl | VarDecl | Assignment ";"
              | LValue "=" TypedStructInitializer ";" | PostfixMutation ";"
              | If | Switch | While | DoWhile | ForLoop | RangeForLoop
              | Break | Continue | Return ;
Return        = "return" ("ref"? Expr)? ";" ;
Function      = Attribute* ("inline" | "pure")* Attribute* "ref"? Type Ident TypeParameters? "(" Parameters? ")" TypeConstraint* (Block | "=>" "ref"? Expr ";") ;
Parameter     = Attribute* ("ref")? Type Ident ("[" Expr "]")? ("=" Expr)? | "this" Type Ident ;
FunctionCall  = Ident TypeArguments? "(" Arguments? ")" ;
DotCall       = Ident ("." Ident)+ TypeArguments? "(" Arguments? ")" ;
Arguments     = Argument ("," Argument)* ;
Argument      = Ident ":" (RefArgument | Expr) | RefArgument | Expr ;
IndexedCall   = IndexAccess ("." Ident)+ TypeArguments? "(" Arguments? ")" ;
RefArgument   = "ref" (Ident | MemberAccess | IndexAccess | CallChain) ;
CallHead      = IndexedCall | DotCall | FunctionCall ;
CallChain     = CallHead ("." Ident (TypeArguments? "(" Arguments? ")")?)* ;
RefLocalDecl  = "ref" Type Ident "=" RefArgument ";" ;
VarDeclarator = Type Ident ("[" Expr? "]")? ("=" VariableInitializer)? ;
VariableInitializer = ArrayInitializer | TypedStructInitializer | StructInitializer | Expr ;
ArrayInitializer = "[" (Expr ("," Expr)* ","?)? "]" ;
TypedStructInitializer = Type StructInitializer ;
StructInitializer = "{" (FieldInitializer ("," FieldInitializer)* ","?)? "}" ;
FieldInitializer = Ident (":" Expr)? ;
VarDecl       = VarDeclarator ";" ;
Assignment    = LValue ("=" | "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^=" | "<<=" | ">>=") Expr ;
ConditionalExpr = OrExpr ("?" Expr ":" Expr)? ;
RangeMembershipExpr = ShiftExpr "in" ShiftExpr ".." ShiftExpr ;
PostfixMutation = LValue ("++" | "--") ;
ForLoop       = "for" "(" (VarDeclarator | Assignment)? ";" Expr? ";" (Assignment | PostfixMutation)? ")" Block ;
RangeForLoop  = "for" "(" Type Ident "in" Expr ".." Expr ")" Block ;
While         = "while" "(" Expr ")" Block ;
DoWhile       = "do" Block "while" "(" Expr ")" ";" ;
If            = "if" "(" Expr ")" Block ("else" (If | Block))? ;
Switch        = "switch" "(" Expr ")" "{" SwitchCase+ DefaultCase? "}" ;
SwitchCase    = "case" SwitchCasePattern ("," SwitchCasePattern)* Block ;
SwitchCasePattern = Type Ident | Expr (".." Expr)? ;
DefaultCase   = "default" Block ;
Break         = "break" ";" ;
Continue      = "continue" ";" ;
LValue        = CallChain | MemberAccess | "*" Expr | IndexAccess | Ident ;
MemberAccess  = (Ident | IndexAccess) ("." Ident)+ ;
IndexAccess   = QualifiedIdent "[" Expr "]" ;

Primary       = Number | Char | "true" | "false" | String | InterpolatedString
              | SizeOf | OffsetOf | CountOf | CallChain | MemberAccess | IndexAccess | Ident | "(" Expr ")" ;
InterpolatedString = "$\"" (TextChar | "{{" | "}}" | Hole)* "\"" ;
Hole          = "{" Expr ("," "-"? Digits)? (":" ("D" | "X") Digits?)? "}" ;
```

Parsing produces the canonical `ProgramSyntax` inside `RetroSharp.Parser`.
Resolution and target-neutral lowering then happen in
`RetroSharp.Language.Frontend` (`ConstantFolder`, `TypeAliasResolver`, and the
passes they drive) through the same AST, not through a second semantic-node tree
— see `ArchitectureOverview.md`'s "Where Validation Lives" for the full
ownership map. The frontend resolves type aliases, declared constants,
`sizeof(type)`, `offsetof(type, field)`, `countof(array)`, enum members, struct
fields, struct initializer fields including shorthand and type-named forms,
array element access, member access through array elements, array initializer
elements, initializer-inferred fixed array lengths, statement-only postfix
mutations, half-open range `for` loops, no-fallthrough `switch` cases, half-open
range membership expressions, conditional value expressions, and named
helper-argument expressions through compile-time tables and structured scopes.
`countof(array)` is the bind's: the length of the array its symbol declares,
under a generic's type arguments, which the generic specialization writes as a
literal before any later pass reads it.
Every target normalizes aliases to their underlying types, folds top-level and
block-local constants with or without type annotations, `sizeof(type)`,
`offsetof(type, field)`, `countof(array)`, and enum members into literals, lowers
named helper arguments and defaults to positional parameter substitutions, lowers
struct and byte-backed array initializer lists to the same direct stores as
explicit assignments, lowers range `for` loops to counted `for` loops, lowers
`++`/`--` to compound assignments, lowers `switch` statements to `if`/`else`
compare chains, lowers multi-value cases to short-circuit `||` comparisons, lowers
half-open range cases and `value in start..end` expressions to `>=` and `<`
short-circuit bounds checks, lowers logical value expressions and
`condition ? whenTrue : whenFalse` to direct branch materialization, lowers
bitwise flag operations to direct AND/OR/XOR instructions, and lowers current
local struct fields and fixed array elements by flattening names such as
`position.x`, `values[0]`, and `actors[0].x` into adjacent local byte storage.
Runtime struct-array field access computes the field base plus
`index * targetStructStride`; fields may mix byte and word widths, and a nested
aggregate field is flattened into the element (see the fixed-array paragraph of
section 3).

---

## 9. Examples

Value access:

```c
const StartX = 72;
type ActorIndex = u8;

enum Tile { Empty, Brick, Ladder, Bonus }

struct Vec2 { i16 x; i16 y; }

void f() {
    Vec2 v;
    Tile tile = Tile.Brick;
    ActorIndex actor = 1;
    u8 history[4];
    const HistorySize = countof(history);
    switch (tile) {
        case Tile.Empty, Tile.Brick {
            actor = 0;
        }
        case Tile.Ladder..Tile.Bonus {
            actor = 1;
        }
        default {
            actor = 2;
        }
    }
    v.x = StartX;
    history[0] = v.x;
    history[0]++;
    history[1] = history[0];
    for (u8 i in 0..HistorySize) {
        if (i == 1) {
            continue;
        }
        history[i] += 1;
    }
    i16 t = v.y;
}
```

Backend-facing addressability remains a design topic for SDK and target
implementations. It should not expose public pointer syntax in gameplay code:
portable APIs should accept resource identifiers, values, and domain concepts,
while targets resolve any ROM/RAM addresses behind those facades.

---

## 10. Closure and next steps

- Define the internal SDK/backend addressability policy for ROM/RAM tables, resource data, and target intrinsics without exposing public pointer APIs.
- Keep pointer member access, address-of fields, pointer-backed arrays, raw
  buffers, and hardware addresses out of public gameplay source unless a future,
  separately justified low-level profile is defined.
- Keep unit tests covering rejected public pointer/address forms, and add any internal addressability descriptors needed by SDK/backend code.
- Document ABI details per backend (register conventions, preserved registers).

## 11. High-level surface

Iteration 12 adds source ergonomics only when the lowering remains static and predictable:

- `let name = expr;` declares an immutable local binding. The current semantic
  and cartridge-target frontends infer word storage for unambiguous `i16`/`u16`
  expressions and byte storage for proven byte-valued expressions (an `i8`, or
  byte arithmetic or a selection over one, is an `i8`, as the same expression is
  in place, except a mask with a byte constant, which is a `u8`, and a selection
  that also holds an unsigned byte that may exceed 127, which is an `i16`), then
  reject reassignment, compound assignment, and postfix mutation. Ambiguous
  signed/unsigned word expressions require an explicit cast.
- `inline` marks a helper that must use source-level call-site substitution.
  A program never needs it to compile (#3050): no target refuses a helper that
  is not `inline`, and the compiler expands at every call, as if it were
  `inline`, a function a parameter of which each call must give as a constant:
  a `string` parameter, one the condition of a choice of strings reads, or one
  passed on to such a parameter of another function.
  Existing expression-only value helpers keep their single-return-expression
  contract in every existing expression position. A non-`pure`, non-`void`
  helper, `inline` or not, may instead contain supported statements with as
  many `return expression;` as it needs, anywhere in its body, early, in a
  branch or inside a loop (#2986), each of whose values converts to the return
  type as any function's returned value does. As in C#, it returns a value on
  every path: a body that may run off its end, or a `return;` without a value,
  is an error. Its call may stand
  wherever its statement evaluates it once whenever the statement runs (#1366):
  as a statement of its own, the value of a declaration or `let`, the right side
  of `=` or a compound assignment to any destination (a local, field, element,
  parameter or global), an argument, an operand (`x = rng.Next() + 1`), an `if`
  condition, also under `!`, in a comparison or on the left of `&&` and `||`, a
  `switch` subject, a `for` initializer, a `while` or `for` condition (its
  statements run at the top of each pass, before the test, #1872), or a
  returned value. The helper may return a scalar or a struct. As the
  complete value of a mutable local declaration, a `for` initializer included,
  or of an `=` assignment to a mutable local, of the helper's return type, its
  return writes that local directly; a `for` initializer's statements run in a
  block that holds the loop, as `{ init; for (; cond; step) body }`. A struct that the helper returns in a local of its body is built in that
  destination itself, the body's local being the destination (#2989): what the
  local starts with, its initializer or zero, is what the destination starts
  with. Since its arguments would see the destination change as it is built, a
  call one of whose arguments names the destination is held as below instead,
  then copied. Anywhere else its statements run just before the statement, in
  source order with what the statement evaluates before the call, and its value
  is held in a compiler-owned local of the helper's return type that the
  build report lists (`compilerStorage`), which costs what the local a developer
  would declare costs; a struct held so is copied whole where it is
  assigned, which the limits of whole copies govern (#1873). A call that runs only when a condition lets it (the right
  of `&&` and `||`, a branch of `?:` or of a `switch` expression) runs its
  statements under that condition, as an argument with effects does (#3793). A
  call on each
  pass of a `do`-`while` condition, a `for` increment or a range end, after the
  body (#2987), is reported at the call:
  store its value in a local first. A call in an array length or a `case`
  pattern, where the language needs a constant, is reported too: write a
  constant there, or compare the value in an `if`. A value helper whose one returned
  expression holds such a call, such as `u8 Roll(this Counter c) => c.Next() + 1;`,
  computes it with statements of its own, so it is itself a helper computed by
  statements wherever it is called. A helper that is not `inline` is expanded as
  one that is: its result is the destination or that compiler-owned local, its
  fixed result slot, and `inline` adds the promise that no target outlines it.
  A call of any value helper that is a statement of its own runs the
  helper's effects, its returned expression included, and drops the value
  (`InlineCodegenPromise.md`).
- Statement-bodied result expansion freshens helper locals per call site,
  evaluates indexed `ref` arguments once in source argument order, substitutes
  fixed storage, and rewrites each return into a store to the authored local,
  or to the one compiler-owned local that holds a value used anywhere else,
  after which nothing of the copy runs. What follows an `if` one branch of
  which always returns is placed in its other branch, so a guard costs what the
  `?:` it replaces costs; a return that may not run, inside a loop or in an `if`
  whose other branch goes on, sets a compiler-owned `bool` that the build report
  lists, and breaks out of the body's loops. Those are the only result storage: there is no callable result ABI,
  stack frame, runtime reference, bounds check, or target-specific helper form.
  `InlineCodegenPromise.md` defines the complete contract.
- A function is pure when it writes nothing outside its own locals and its
  by-value scalar parameters: no field, global or element, nothing through a
  `ref`, receiver or aggregate parameter or a ref local, and no call that does
  (an extern that is not `pure` included). The compiler reads that from its
  body and the functions it calls, statements, loops and early returns
  included, and treats a pure function as pure wherever it asks, whether or
  not it says so (#3415). `pure` is optional: a promise that the function
  writes nothing its caller can see, which the compiler checks, reporting the
  first such write (RS1122). Write it where there is no body to read, on an
  interface member or an `extern`, or where you want the guarantee; a type
  meets an interface's `pure` member when its method is pure, without the
  keyword. It emits no runtime code by itself.
- `expr switch { Pattern => value, _ => fallback }` is an expression form of
  no-fallthrough switch lowering. Ordinary value-pattern switches require a
  default arm and a simple subject so calls are not re-evaluated. The values
  of the arms determine the result type. For example, `grounded switch {
  true => moving, _ => false }` gives a `bool` when `moving` is a `bool`.
  Mixing boolean and integer arms is an error. A fixed-union switch requires exactly one
  type/declaration arm per case and rejects a fallback as unreachable.
- `using Root.Player;` opens a physical source namespace for unqualified type
  names, top-level function calls, and static-class references in the current
  file. It is compile-time name resolution only and is the normal code-file
  spelling for namespaces.
- `import RetroSharp.Portable2D;` is the explicit source-level library-injection form. Project/library manifests are the preferred place to declare loaded libraries for C#-style project code.
- `Video.Init()`, `Video.WaitVBlank()`, `Input.Poll()`,
  `Camera.SetPosition(x, y)`, and similar SDK dot-calls are compile-time module
  calls that lower to existing SDK functions and keep target capability checks.
- `actor.Move(dx, dy)` is a receiver method only when a static helper such as
  `void Move(this Actor actor, u8 dx)` exists. It lowers to a static helper call
  and does not add object identity, vtables, boxing, or dynamic dispatch. Called
  as `actor.Move(dx)`, as `actors[i].Move(dx)` or as `Move(actor, dx)`, it takes
  an argument whose type is its parameter's, a case of its parameter's union, or
  an integer, `bool` or enum value for an integer, `bool` or enum parameter,
  which it converts as an assignment would (so an integer for a `bool` parameter
  is the usual error); a receiver method with type parameters of its own, such
  as `void Set<T>(bool value, T kind)`, takes its other arguments by the same
  rule. Called as a function, it takes its receiver by its `this` parameter's
  name like any other argument, so `Move(dx: 1, actor: hero)` runs on `hero`.
  In function syntax, if the first value has no member of that name, a receiver
  function in scope can take a conversion of the value. For example, given
  `union Either(Hero, Lamp)` and `void Draw(this Either item)`, `Draw(hero)`
  builds an `Either` for the parameter as an ordinary function call would.
  A struct's method, which names no receiver parameter, takes it only first.
  Receiver syntax, and a call inside a struct's method of another method of
  that struct (its receiver implicit), always selects the receiver method, and a
  call whose arguments it does not take is an error even beside a top-level
  function they fit. `Move(actor, dx)` beside a top-level function or static
  interface helper `Move` that its arguments also fit takes the candidate whose
  arguments all have its parameter types exactly; when both or neither do, the
  call is ambiguous and receiver syntax selects the method. A constant, literal
  or named, takes as it is every integer parameter whose range holds it, so
  `Set(m, SMALL)` with `const SMALL = 5;` ties between `Set(this Mark m, u16 v)`
  and `Set(Mark m, u8 v)` as `Set(m, 5)` does, and it converts to a union one of
  whose integer cases holds it.
- A `struct` can declare methods alongside its fields and implement interface
  requirements directly. Instance methods lower to receiver helpers on the
  fixed storage of the value. External receiver functions
  remain available for behaviour defined outside the type.
- A `static class` with `const` members is the clean spelling for static
  configuration groups, for example
  `static class Level { const i16 Width = 48; }` accessed as `Level.Width` and
  `Player.StartX`, and it lowers exactly like top-level constants (compile-time
  folded, zero storage; a `const` array member is a table in ROM, section 3).
  Genuine enumerations stay `enum`.
- These forms are optional ergonomics. Authors can keep flat constants, flat
  locals, and direct helper calls when they want the most explicit source shape;
  the grouped or receiver-method spelling must lower to equivalent code.

The compiler lowers members to fixed storage and direct calls.

- `struct Actor { u8 x; u8 y; void Move(i8 dx, i8 dy) { ... } }` lowers before target emission to a plain `struct Actor` plus receiver helpers such as `Move(this Actor actor, dx, dy)`.
- Only instance fields contribute to the size of a struct. No object header, vtable pointer, runtime type id, monitor, allocator state, or hidden identity is inserted.
- Non-virtual instance methods lower to statically resolved helpers or inline substitutions. `this` is the receiver parameter, not a heap object reference.
- Inside an instance method, an unqualified call such as `Update()` names a
  member of the enclosing struct, before any function of the same name, also one
  a physical namespace declares: its method, else a receiver function written
  for the struct (`void Update(this Actor actor)`, called on the method's
  receiver as `actor.Update()` would be), else a body the struct takes from an
  interface it conforms to. Such a call passes the receiver implicitly, so
  `Update(other)` passes `other` as an extra argument,
  which is an error; write `other.Update()`. A call written on a receiver, whether a field,
  a local or an array element such as `walkers[i].Update(1)`, names a method of
  the receiver's type, even when the enclosing struct declares a method with the
  same name.
- `static class Level { const i16 Width = 48; const i16 PixelWidth = 384; }`
  declares a constant group accessed as `Level.Width`. A `static class` reserves
  RAM only for its static fields, may only contain `const` members (constants
  and `const` arrays), static fields and `static` methods, and its constants
  fold like top-level constants. It is the idiomatic C# replacement for using an
  `enum` as a constant grab-bag.
- Static methods and constants lower like module helpers and compile-time constants.
- A static method is called through its declaring type, also from another static method
  of the same type: `Geometry.Axis(a, b)`, not `Axis(a, b)`, which is an
  undeclared call (RS1404) that names the qualified spelling to write.
- A struct can be declared in any of these forms, for example `Actor actor;`, `Actor actor = { x: 10, y: 20 };`, or the type-named
  alias `Actor actor = Actor { x: 10, y: 20 };`. The type name is source
  readability only; it lowers to the same zero-fill plus direct field stores and
  must not allocate memory.
- Inheritance, `virtual`, `override`, `abstract`, managed/runtime interface
  dispatch, `new` allocation, destructors, RTTI forms such as
  `is`/`as`/`typeof`, `dynamic_cast`-style checks, and implicit lifetime
  management are rejected with diagnostics that name the hidden cost. The static
  interfaces defined in section 6 are the compile-time-only exception: they
  describe behavior, specialize, and erase without interface values or dispatch.
- The current parser diagnostics use these cost names directly:
  `virtual dispatch requires a runtime method table`,
  `object construction requires heap allocation and object headers`,
  `inheritance requires object layout metadata and a runtime method table`,
  `destructors require runtime lifetime tracking and finalization`, and runtime
  type tests or dynamic casts `require RTTI and object headers`.

Traits, managed objects, closures, delegates, runtime polymorphism, and
compiler-magic built-in `Option`/`Result` abstractions are outside these
iterations. User-authored `Option<T>` or `Result<T, E>` fixed unions are
ordinary closed constrained generic unions and carry the documented
tag-plus-maximum-payload cost.

---

### Interpolated text

`$"SCORE {score:D6}"` is interpolated text, as C# writes it (#1224), and it
stands only as the argument of a parameter that takes text. Strings stay
compile-time values, so it makes no string: storing it, returning it, comparing
it or passing it to any other parameter is an error at it (RS1147).

- A parameter takes text when its type is a *text sink*: a struct the SDK marks
  `[text_sink]`, whose members are bound by name, as Roslyn binds
  `AppendLiteral` and `AppendFormatted` on an `[InterpolatedStringHandler]`
  type. A plain string passed there is one text segment, so `Show("HP")` and
  `Show($"HP")` are the same call. `docs/SdkAuthoring.md` ("Text sinks") gives
  the members and how a parameter hands the call's other arguments to the sink.
- A call that passes text lowers, in order, to the sink's `Begin`, one call per
  part (`Text` for a segment or a `string` hole, `Unsigned` for a `u8` or `u16`
  hole and any hole in hexadecimal, `Signed` for an `i8` or `i16` one, each with
  its width, least digits and radix, and the characters of its widest form from
  its proven value range when tighter than its type, as
  constants, and `Value` for a hole whose type matches one of the sink's
  single-parameter `Value` instance methods — concrete or generic, such as
  `Value(IconAsset)` or `Value<const N>(u8 text[N])`), then the call itself, which
  receives the sink's one instance. The compiler formats no number: the sink's
  code does, and its cost is that code. The call's arguments and the holes are
  evaluated once each, in written order, as in C#: when one of them may have
  effects (calls a function), every value up to the last such one, but a
  constant, a string, a `ref` argument or a struct value (passed as it
  is, with no hidden copy), is stored before `Begin` in a local the build report
  lists (`compilerStorage`), so each shows what it held where it is written,
  `Begin` and the call see the same argument, and a hole that prints with the
  same sink does not interleave with this text. Such a call also stands as the
  expression body of a `void` function.
- The sink is no object: its fields are one instance for the whole program, a
  static field of its declaring type the compiler declares (`compilerStorage`, "the one
  instance of the text sink ..."), a function takes text through one sink
  parameter, and a function with a sink parameter returns
  `void`, so its call always stands as a statement after the calls that write its
  text. Two departures from C#, both forced: the formatting members (`Text`,
  `Unsigned`, `Signed`) have distinct names while only `Value` instance methods
  may overload by parameter type (concrete or generic, exact match after
  unification with non-generic beating generic), and there is no handler object.
- A hole is `{value}`, `{value,width}` (from -127 to 127: right-aligned when
  positive, left-aligned when negative, in spaces) and `{value:format}`, where
  the format is `D` or `X` (decimal or hexadecimal) followed by at most two
  digits, the least number of digits, padded with zeros; width and format may
  go together, `{value,6:D3}`. A signed value in hexadecimal passes the bits of
  its width, as C# shows `-1` in an `i8` as `FF`. A hole's value is a `u8`,
  `i8`, `u16`, `i16` or `string`, or the type the sink's `Value` takes (a
  `string` or a `Value` hole takes no width or format); any other type or
  format is an error at the hole (RS1147), which names the types the sink
  shows. `char` holes and
  run-time strings come with run-time text (roadmap #1222, "Later").
- `{{` and `}}` write a brace, and `\"` and `\\` escape as in a string. The
  value ends at the first `,` or `:` outside parentheses and brackets, so a
  `?:` goes in parentheses, as in C#, and a hole holds no string literal. A
  malformed hole (empty, unclosed, or a lone `}`) is a syntax error at it.

## 12. Rationale summary

- Canonical fixed-width types make cost and ABI explicit and portable on 8-bit.
- '.'-based member access on plain values provides familiarity and keeps codegen simple (base + offset) without exposing pointer auto-deref to gameplay code.
- Frontend sugar (byte/short) maintains approachability without importing 32/64-bit assumptions.
