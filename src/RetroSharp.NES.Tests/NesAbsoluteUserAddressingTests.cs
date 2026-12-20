namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// User variables placed at absolute CPU RAM addresses ($0100+) through the compiler's own storage
/// plan compile and execute with the same observable semantics as zero-page variables (#3752),
/// without changing the public NES memory layout.
/// </summary>
public sealed class NesAbsoluteUserAddressingTests
{
    [Fact]
    public void Two_region_storage_plan_addresses_scalars_arrays_actor_slots_arithmetic_and_comparisons_in_absolute_ram()
    {
        var userStorage = Assert.IsType<RuntimeRamRange>(NesRuntimeMemoryLayout.Map.UserStorage);
        Assert.Equal((ushort)0x0107, userStorage.Start);
        Assert.Equal(185, userStorage.Length);

        // Arrays and ActorSlots take StoragePlacement.Extended and go straight to AbsoluteStorage.
        // The small zero-page reserve (16 bytes) holds `done`, the pinned 7-byte arithmetic area,
        // the held element offset slot and scalar padding so all test scalars below spill into
        // AbsoluteStorage through ScopedLocalStorage's own two-region placement rule.
        const string source = """
            import RetroSharp.Portable2D;

            class Unit : IActor
            {
                i16 x;
                i16 y;
                u8 hp;
                i8 dx;
                bool live;

                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }

                void Step(u8 bonus)
                {
                    x += dx;
                    y -= 2;
                    hp += bonus;
                }
            }

            void Main()
            {
                u8 done = 0;

                // Extended placements land directly in AbsoluteStorage ($0500+).
                u8 bytes[4];
                i16 words[3];
                ActorSlots<Unit, 4> pool;

                // Exercise pool method (pins held element offset slot) and runtime division (pins
                // 7-byte arithmetic scratch) inside a block whose scoped locals are then reclaimed.
                {
                    u8 slot = 2;
                    pool.slots[slot].live = true;
                    pool.slots[slot].x = 400;
                    pool.slots[slot].y = 120;
                    pool.slots[slot].hp = 50;
                    pool.slots[slot].dx = -12;
                    pool.slots[slot].Step(7);

                    u8 divisor = 3;
                    u8 warm = 9 / divisor;
                    bytes[0] = warm;
                }

                // Fill the remaining 7 bytes of the 16-byte zero-page locals reserve (done=1,
                // element_offset=1, arithmetic=7 -> 9 bytes used; 7 bytes left) so every scalar
                // declared below spills to AbsoluteStorage.
                u8 pad0 = 0; u8 pad1 = 0; u8 pad2 = 0; u8 pad3 = 0;
                u8 pad4 = 0; u8 pad5 = 0; u8 pad6 = 0;

                // Byte scalars in absolute RAM (including non-constant AND/ORA/EOR abs).
                u8 byteScalar = 42;
                u8 byteOther = 15;
                i8 signedByte = -7;
                u8 byteReadBack = byteScalar;
                u8 byteAdd = byteScalar + byteOther;
                u8 byteSub = byteScalar - byteOther;
                u8 byteAnd = byteScalar & byteOther;
                u8 byteOr = byteScalar | byteOther;
                u8 byteXor = byteScalar ^ byteOther;
                // Boolean value comparisons exercise branchless CMP abs (BoolValues); both true
                // and false outcomes ensure truncating CMP to zero page (0) fails.
                bool byteLeTrue = byteScalar <= 42;
                bool byteLeFalse = byteScalar <= 41;
                bool byteLtFalse = byteScalar < 42;
                bool byteCmpEq = byteScalar == byteReadBack;

                // Word scalars and word arithmetic/comparisons in absolute RAM.
                u16 wordA = 1000;
                i16 wordB = -350;
                u16 wordReadBack = wordA;
                i16 wordSum = (i16)wordA + wordB;
                i16 wordDiff = (i16)wordA - wordB;
                i16 wordPlusSignedByte = wordB + signedByte;
                i16 wordMinusSignedByte = wordB - signedByte;
                u16 wordMul = wordA * 3;
                i16 wordDiv = wordB / 10;
                i16 wordRem = wordB % 10;
                u16 wordShl = wordA << 2;
                u16 wordUShr = wordA >> 2;
                i16 wordShr = wordB >> 2;
                u16 wordBitwise = (wordA & 0x0FF0) | 0x0005;
                u8 wordCmpGt = wordSum > wordB ? 1 : 0;
                u8 wordCmpLt = wordB < 0 ? 1 : 0;
                u8 wordCmpEq = wordReadBack == 1000 ? 1 : 0;

                // Constant-index and runtime-index byte array operations in absolute RAM.
                bytes[0] = 11;
                bytes[2] = 0x5A;
                u8 byteConstRead = bytes[2];
                u8 idx = 1;
                bytes[idx] = 0x33;
                bytes[idx] += byteOther;       // 0x33 + 0x0F = 0x42
                bytes[idx] |= 0x80;            // 0x42 | 0x80 = 0xC2
                bytes[idx] &= 0xF3;            // 0xC2 & 0xF3 = 0xC2
                bytes[idx] ^= 0x03;            // 0xC2 ^ 0x03 = 0xC1
                bytes[idx] -= 1;               // 0xC0
                u8 byteRuntimeRead = bytes[idx];

                // Non-direct computed right-hand sides on runtime-indexed byte array
                // (exercises EmitByteAIntoIndexedX: ADC/ORA/AND/EOR abs,X).
                u8 idx2 = 3;
                bytes[idx2] = 0x55;
                bytes[idx2] += (u8)(byteOther + 1);    // 0x55 + 0x10 = 0x65
                bytes[idx2] |= (u8)(byteOther - 13);   // 0x65 | 0x02 = 0x67
                bytes[idx2] &= (u8)(bytes[2] | 0x0F);  // 0x67 & 0x5F = 0x47
                bytes[idx2] ^= (u8)(byteOther - 5);    // 0x47 ^ 0x0A = 0x4D
                u8 byteIndexedOpRead = bytes[idx2];

                // Constant-index and runtime-index word array operations and comparison in absolute RAM.
                words[0] = 300;
                words[2] = -120;
                i16 wordConstRead = words[2];
                words[idx] = 500;
                words[idx] += words[0];        // 800
                words[idx] -= 50;              // 750
                i16 wordRuntimeRead = words[idx];
                u8 indexedWordCmp = words[idx] > words[2] ? 1 : 0;

                // Read back the ActorSlots pool fields (word, byte, signed byte widened to word)
                // via an absolute-RAM runtime index.
                u8 readSlot = 2;
                i16 poolX = pool.slots[readSlot].x;
                i16 poolY = pool.slots[readSlot].y;
                u8 poolHp = pool.slots[readSlot].hp;
                i16 poolDx = pool.slots[readSlot].dx;

                done = 1;
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            userLocalsOverride: new RuntimeRamRange("test small zero-page locals", 0x0000, 0x0010));

        var varsByName = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        string[] mustBeAbsolute =
        [
            "byteScalar",
            "byteOther",
            "signedByte",
            "wordA",
            "wordB",
            "wordSum",
            "bytes[0]",
            "bytes[2]",
            "words[0]",
            "words[2]",
            "pool.slots[0].x",
            "pool.slots[2].hp",
        ];
        foreach (var name in mustBeAbsolute)
        {
            Assert.True(varsByName.TryGetValue(name, out var variable), $"Expected variable '{name}' in build report.");
            Assert.True(
                userStorage.Contains(variable.Address),
                $"Test setup failed: '{name}' landed at ${variable.Address:X4}, outside user-storage ${userStorage.Start:X4}-${userStorage.EndInclusive:X4}.");
        }

        var run = NesCodegenRun.Run(build, powerOnRam: 0xAA);

        run.AssertValues(
            $"byteReadBack=42 byteAdd=57 byteSub=27 byteAnd={42 & 15} byteOr={42 | 15} byteXor={42 ^ 15} " +
            "byteLeTrue=1 byteLeFalse=0 byteLtFalse=0 byteCmpEq=1 " +
            "wordReadBack=1000 wordSum=650 wordDiff=1350 wordPlusSignedByte=-357 wordMinusSignedByte=-343 " +
            $"wordMul=3000 wordDiv=-35 wordRem=0 wordShl=4000 wordUShr=250 wordShr=-88 wordBitwise={(1000 & 0x0FF0) | 0x0005} " +
            "wordCmpGt=1 wordCmpLt=1 wordCmpEq=1 " +
            $"byteConstRead={0x5A} byteRuntimeRead={0xC0} byteIndexedOpRead={0x4D} " +
            "wordConstRead=-120 wordRuntimeRead=750 indexedWordCmp=1 " +
            "poolX=388 poolY=118 poolHp=57 poolDx=-12");
    }

    [Fact]
    public void Absolute_user_locals_support_for_loops_runtime_arithmetic_shared_bodies_and_sdk_reads()
    {
        const string source = """
            SpriteAsset Marker = Sprite.Asset("samples/cross-target-camera/assets/sprites/marker.png");

            class Pair
            {
                u8 a;
                i16 b;

                void Bump(u8 step)
                {
                    a += step;
                    b += step;
                }
            }

            // Expression-bodied value function so SharedBody keeps parameter slots across nested calls.
            u16 Mix(u16 x, u8 k) => (x * k) / 3 + (x > 20 ? k + 5 : k + 1);

            void Main()
            {
                Scene.Column(0, 1);
                Scene.Map(100, 0, 1);
                Camera.Init(100, 0, 1);
                for (u8 step = 0; step < 40; step += 1)
                {
                    Camera.SetPosition(300, 40);
                    Camera.Apply();
                }

                u8 done = 0;
                u8 up = 0;
                for (u8 i = 0; i < 6; i += 1)
                {
                    up += 2;
                }

                u8 down = 0;
                for (u8 j = 5; j > 0; j -= 1)
                {
                    down += 3;
                }

                Pair items[3];
                u8 idx = 1;
                items[idx].a = 10;
                items[idx].b = 60;
                items[idx].Bump(4);

                u8 offIdx = 2;
                items[offIdx].b = 300;

                // Runtime arguments keep Mix un-folded so SharedBody shares one body, and the
                // nested call in the second argument exercises kept parameter slots in absolute RAM.
                u16 a0 = 30;
                u16 a1 = 21;
                u16 a2 = 12;
                u8 k0 = 2;
                u8 k1 = 3;
                u8 k2 = 5;
                u16 mixed1 = Mix(a0, (u8)(Mix(k1, k0) & 7));
                u16 mixed2 = Mix(Mix(a1, k1), k0);
                u16 mixed3 = Mix(a2, k2);

                // 16-bit target intrinsic stored into an absolute word (exercises STX abs / StoreX).
                i16 camX = Camera.X();

                // Sprite.Draw reads runtime-indexed word (items[idx].b) and direct word (sy)
                // through NesSdkLoweringContext.VariableAddress from absolute RAM ($0500+).
                // The second and third draws are offscreen solely by their high bytes (300 = $012C),
                // so truncating HighAddress to zero page would misplace them onscreen.
                i16 sy = 80;
                i16 syOffscreen = 300;
                Sprite.Draw(Marker, items[idx].b, sy, 0, false, 0);
                Sprite.Draw(Marker, items[offIdx].b, sy, 0, false, 0);
                Sprite.Draw(Marker, 40, syOffscreen, 0, false, 0);

                u8 outA = items[idx].a;
                i16 outB = items[idx].b;
                done = 1;
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            baseDirectory: Path.GetDirectoryName(TestRepository.File("RetroSharp.sln")),
            userLocalsOverride: new RuntimeRamRange("test absolute user locals", 0x0500, 0x00DE));

        Assert.All(
            build.Report.UserVariables,
            variable => Assert.True(
                (variable.Address >= 0x0500 && variable.Address < 0x05DE) || NesRuntimeMemoryLayout.UserStorage.Contains(variable.Address),
                $"Test setup failed: variable '{variable.Name}' landed at ${variable.Address:X4}, outside $0500-$05DD and user-storage."));
        Assert.Contains(
            build.Report.SharedUserBodies,
            body => body.Function == "Mix");

        var run = NesCodegenRun.Run(build, powerOnRam: 0xAA);

        // Mix(3,2): 3*2/3 + (2+1) = 5 -> Mix(30,5): 30*5/3 + (5+5) = 60
        // Mix(21,3): 21*3/3 + (3+5) = 29 -> Mix(29,2): 29*2/3 + (2+5) = 19 + 7 = 26
        // Mix(12,5): 12*5/3 + (5+1) = 26
        run.AssertValues("up=12 down=15 outA=14 outB=64 mixed1=60 mixed2=26 mixed3=26 camX=300");

        // First Sprite.Draw placed the sprite in OAM slot 0 ($0200); the two offscreen draws left
        // OAM slots 1 and 2 hidden ($FF).
        Assert.Equal(79, run.Machine.Ram(0x0200)); // NES hardware Y is screenY - 1
        Assert.Equal(64, run.Machine.Ram(0x0203)); // X from items[idx].b
        Assert.Equal(0xFF, run.Machine.Ram(0x0204));
        Assert.Equal(0xFF, run.Machine.Ram(0x0208));
    }

    [Fact]
    public void PrgBuilder_chooses_zero_page_at_0x00FF_and_absolute_at_0x0100()
    {
        var zp = new PrgBuilder();
        zp.LoadA(0x00FF);
        zp.StoreA(0x00FF);
        zp.StoreX(0x00FF);
        zp.LoadAIndexedX(0x00FF);
        zp.StoreAIndexedX(0x00FF);
        zp.Add(0x00FF);
        zp.AddIndexedX(0x00FF);
        zp.And(0x00FF);
        zp.AndIndexedX(0x00FF);
        zp.Or(0x00FF);
        zp.OrIndexedX(0x00FF);
        zp.Xor(0x00FF);
        zp.XorIndexedX(0x00FF);
        zp.ShiftRight(0x00FF);
        Assert.Equal(
            [
                0xA5, 0xFF,
                0x85, 0xFF,
                0x86, 0xFF,
                0xB5, 0xFF,
                0x95, 0xFF,
                0x65, 0xFF,
                0x75, 0xFF,
                0x25, 0xFF,
                0x35, 0xFF,
                0x05, 0xFF,
                0x15, 0xFF,
                0x45, 0xFF,
                0x55, 0xFF,
                0x46, 0xFF,
            ],
            zp.Build());

        var abs = new PrgBuilder();
        abs.LoadA(0x0100);
        abs.StoreA(0x0100);
        abs.StoreX(0x0100);
        abs.LoadAIndexedX(0x0100);
        abs.StoreAIndexedX(0x0100);
        abs.Add(0x0100);
        abs.AddIndexedX(0x0100);
        abs.And(0x0100);
        abs.AndIndexedX(0x0100);
        abs.Or(0x0100);
        abs.OrIndexedX(0x0100);
        abs.Xor(0x0100);
        abs.XorIndexedX(0x0100);
        abs.ShiftRight(0x0100);
        Assert.Equal(
            [
                0xAD, 0x00, 0x01,
                0x8D, 0x00, 0x01,
                0x8E, 0x00, 0x01,
                0xBD, 0x00, 0x01,
                0x9D, 0x00, 0x01,
                0x6D, 0x00, 0x01,
                0x7D, 0x00, 0x01,
                0x2D, 0x00, 0x01,
                0x3D, 0x00, 0x01,
                0x0D, 0x00, 0x01,
                0x1D, 0x00, 0x01,
                0x4D, 0x00, 0x01,
                0x5D, 0x00, 0x01,
                0x4E, 0x00, 0x01,
            ],
            abs.Build());
    }
}
