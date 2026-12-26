namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Locals whose lifetimes do not overlap share RAM (#1433): sibling blocks and sibling inline calls
/// take the same bytes, while a local that is still live keeps its own through nested blocks, loop
/// passes and calls. Every target runs <see cref="Program"/> and checks the addresses its build
/// gives the locals and the values the run leaves.
/// </summary>
internal static class LocalStorageOverlayCases
{
    // Both groups fit separately. A path that returns before reading the first
    // group can lend its bytes to the second, even while the first is in scope.
    internal static string ExclusivePaths(int choose)
    {
        static string Group(string name, int bias) =>
            string.Join("\n", Enumerable.Range(1, 92).Select(i => $"u16 {name}{i} = {i + bias};"));
        static string Sum(string name) =>
            string.Join("\n", Enumerable.Range(1, 92).Select(i => $"total += {name}{i};"));
        return $$"""
            void Main()
            {
                u16 total = 0;
                u8 done = 0;
                u8 choose = {{choose}};
                {
                    {{Group("left", 0)}}
                    if (choose != 0)
                    {
                        {{Group("right", 1)}}
                        {{Sum("right")}}
                        done = 1;
                        return;
                    }
                    {{Sum("left")}}
                    done = 1;
                }
                while (true) { }
            }
            """;
    }

    // Keeping all 170 words would exceed both targets' local RAM. The running total
    // and the counter have to survive the back edge even when a temporary goes dead.
    internal static string SequentialWords => $$"""
        void Main()
        {
            u16 total = 0;
            {
                u16 sum = 0;
                for (u8 pass = 0; pass < 2; pass++)
                {
                    {{string.Join("\n", Enumerable.Range(1, 170).Select(i => $"u16 cell{i} = {i}; sum += cell{i};"))}}
                }
                total = sum;
            }
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>The shared body a nested block calls twice, large enough to pay for a call inside a loop on every target.</summary>
    internal const string Scribble = "Scribble";

    /// <summary>
    /// Two sibling blocks, two sibling inline calls, a block whose live locals see two calls of
    /// <see cref="Scribble"/>, which writes locals of its own, one in a nested block, and a loop
    /// whose body declares a local without a value, calls <see cref="Scribble"/> while it lives, and
    /// then runs a sibling block that writes 250 where it lived. <c>kept</c> is 5 + 7 + (9 + 4) = 25
    /// only if no local a call or a sibling wrote shared a live local's bytes, and <c>sum</c> is
    /// 1 + 2 + 3 = 6 only if neither the call's parameter nor its locals share <c>acc</c>'s bytes and
    /// <c>acc</c> starts at zero on every pass. A closed block of Main declares <c>seed</c>, the name
    /// of <see cref="Scribble"/>'s parameter, which its body emitted after Main still uses.
    /// </summary>
    internal const string Program = """
        void Scribble(u8 seed)
        {
            if (seed < 100)
            {
                u8 deep = seed + 202;
            }
            u8 high = seed + 200;
            u8 higher = high + 1;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
            higher = higher + high;
        }

        void First()
        {
            u8 firstLocal = 11;
            u8 firstNext = firstLocal + 1;
        }

        void Second()
        {
            u8 secondLocal = 22;
        }

        void Main()
        {
            u8 done = 0;
            u8 kept = 0;
            u8 sum = 0;
            {
                u8 left = 5;
                kept = left;
            }
            {
                u8 right = 7;
                kept = kept + right;
            }
            {
                u8 seed = 3;
                sum = seed - 3;
            }
            First();
            Second();
            {
                u8 keep = 9;
                Scribble(1);
                {
                    u8 inner = 4;
                    Scribble(inner);
                    keep = keep + inner;
                }
                kept = kept + keep;
            }
            for (u8 i = 0; i < 3; i++)
            {
                {
                    u8 acc;
                    acc = acc + i + 1;
                    Scribble(i);
                    sum = sum + acc;
                }
                {
                    u8 noise = 250;
                }
            }
            done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Sibling scopes share bytes, a live local keeps its value through nested blocks, loop passes
    /// and calls, and a local without a value starts at zero on each pass.
    /// </summary>
    internal static void AssertSharedAndKept<TMachine>(CodegenRun<TMachine> run)
    {
        Assert.True(Address(run, "left") == Address(run, "right"), $"{run.Target}: two sibling blocks do not share their bytes.");
        Assert.True(
            Address(run, InlineLocal(run, "firstLocal")) == Address(run, InlineLocal(run, "secondLocal")),
            $"{run.Target}: two sibling inline calls do not share their bytes.");
        Assert.True(Address(run, "acc") == Address(run, "noise"), $"{run.Target}: two sibling blocks of a loop body do not share their bytes.");
        run.AssertValues("kept=25 sum=6");
    }

    /// <summary>A use of a variable after its block ended, which would read bytes another local may own.</summary>
    internal const string OutOfScopeSource = """
        void Main()
        {
            u8 done = 0;
            {
                u8 gone = 1;
                done = gone;
            }
            {
                u8 other = 2;
                done = other;
            }
            done = gone;
            while (true) { }
        }
        """;

    internal const string OutOfScopeError = "Use of variable 'gone' outside the block that declares it.";

    /// <summary>
    /// Function-wide liveness (#1485):
    /// 1. Sequential locals in one block whose lifetimes do not overlap (<c>seqA</c>, <c>seqC</c>) share bytes while
    ///    <c>seqKeep</c> stays untouched.
    /// 2. A local struct (<c>boot</c>) whose last use precedes an inlined call (<c>AfterBoot</c>, which also exercises
    ///    runtime arithmetic so lazy pinned scratch allocates without stranding lower bytes) releases its bytes for the
    ///    callee's locals.
    /// 3. Inside a loop with an early-return branch (<c>EarlyReturn</c>), an outer live local (<c>outerVal</c>) is
    ///    suspended on the exiting branch so <c>exitTmp</c> reuses its byte, while remaining intact on the continuing
    ///    iteration.
    /// 4. Across a multi-pass frame loop (<c>FrameLoop</c>), a live local declared before the loop (<c>carried</c>)
    ///    survives inner temporaries, branches, <c>continue</c>, <c>break</c>, inline calls, and a dead-store guard
    ///    (<c>deadWrite</c> written after its last read never shares <c>guarded</c>'s byte).
    /// 5. A temporary scalar array declared after a 1-byte hole stays contiguous for runtime indexing.
    /// 6. In a helper with element-held struct array access (<c>HeldPair</c>), reusing a dead index's byte for a second
    ///    index of a same-stride struct array reads the second element rather than a stale held offset.
    /// </summary>
    internal const string LivenessProgram = """
        struct Pair
        {
            u8 a;
            u8 b;
            u8 c;
            u8 d;
        }

        struct PairBanks
        {
            Pair first[2];
            Pair second[2];
        }

        struct Results
        {
            u8 bootOut;
            u8 afterOut;
            u8 earlyOut;
            u8 heldOut;
        }

        void ReadPair(ref Pair item, ref Results dst)
        {
            dst.heldOut = dst.heldOut + item.a + item.b;
        }

        void AfterBoot(u8 n, ref Results dst)
        {
            u8 rem = n % 7;
            u8 extra = rem + 3;
            dst.afterOut = extra;
        }

        void BootPhase(ref Results dst)
        {
            Pair boot;
            boot.a = 10;
            boot.b = 20;
            boot.c = 5;
            boot.d = 1;
            dst.bootOut = boot.a + boot.b + boot.c + boot.d;
            AfterBoot(17, ref dst);
        }

        void EarlyReturn(u8 limit, ref Results dst)
        {
            u8 outerVal = 11;
            for (u8 step = 0; step < 3; step += 1)
            {
                if (step == limit)
                {
                    u8 exitTmp = 40;
                    dst.earlyOut = dst.earlyOut + exitTmp;
                    return;
                }
                u8 iterNoise = 99;
                dst.earlyOut = dst.earlyOut + outerVal + (iterNoise - 99);
            }
        }

        void EarlyReturnNoLoop(bool exitNow, ref Results dst)
        {
            u8 keepAfterIf = 15;
            if (exitNow)
            {
                u8 branchTmp = 50;
                u8 branchRem = branchTmp % 7;
                dst.earlyOut = dst.earlyOut + branchTmp + branchRem;
                return;
            }
            dst.earlyOut = dst.earlyOut + keepAfterIf;
        }

        void HeldPair(ref PairBanks banks, u8 rawA, u8 rawB, ref Results dst)
        {
            u8 idxA = rawA;
            ReadPair(ref banks.first[idxA], ref dst);
            u8 idxB = rawB;
            ReadPair(ref banks.second[idxB], ref dst);
        }

        u8 DoubleSum(u8 x, u8 y) => (x + x) + (y + y);

        void Main()
        {
            u8 done = 0;
            u8 seqOut = 0;
            u8 loopOut = 0;
            u8 whileOut = 0;
            u8 doOut = 0;
            u8 boundOut = 0;
            u8 guardOut = 0;
            u8 arrayOut = 0;
            Results res;

            // 1. Sequential locals in one block: seqA dies before seqC is declared, while seqKeep stays live.
            {
                u8 seqA = 5;
                u8 seqKeep = seqA + 2;
                u8 seqC = 9;
                seqOut = seqKeep + seqC;
            }

            // 2. Dead struct local before inline call with runtime arithmetic.
            BootPhase(ref res);

            // 3. Branch-local suspension in early-return loop and outside any loop (runtime condition so both arms emit).
            EarlyReturn(2, ref res);
            EarlyReturnNoLoop(res.bootOut == 0, ref res);

            // 4. Live local carried across frame-like loop with continue, break, branches, post-use temporary and dead write.
            {
                u8 carried = 3;
                for (u8 frame = 0; frame < 6; frame += 1)
                {
                    u8 scratchA = frame + 10;
                    u8 scratchB = scratchA + 1;
                    if (frame == 2)
                    {
                        u8 skipTmp = 77;
                        loopOut = loopOut + carried + (skipTmp - 77);
                        continue;
                    }
                    if (frame == 5)
                    {
                        u8 breakTmp = 88;
                        loopOut = loopOut + carried + (breakTmp - 88);
                        break;
                    }
                    u8 scratchC = 50;
                    carried = carried + 1;
                    loopOut = loopOut + carried + (scratchB - scratchB) + (scratchC - 50);
                    // Temporary declared after carried's last textual use in the body must not clobber carried across iterations.
                    u8 afterCarried = 180;
                    loopOut = loopOut + (afterCarried - 180);
                }
                // Dead store after last read must not clobber a live sibling local.
                u8 deadWrite = 4;
                u8 keptRead = deadWrite;
                u8 guarded = 13;
                deadWrite = 200;
                guardOut = keptRead + guarded;
            }

            // 5. Temporary scalar array after a 1-byte hole stays contiguous for runtime indexing.
            {
                u8 hole = 1;
                u8 pin = hole + 1;
                u8 arr[4];
                arr[0] = 2;
                arr[1] = 4;
                arr[2] = 6;
                arr[3] = 8;
                u8 idx = pin;
                arrayOut = arr[idx] + arr[idx + 1];
            }

            // 6. Held element offsets with address reuse between two same-stride struct arrays.
            {
                PairBanks banks;
                banks.first[0].a = 1; banks.first[0].b = 2;
                banks.first[1].a = 10; banks.first[1].b = 20;
                banks.second[0].a = 3; banks.second[0].b = 4;
                banks.second[1].a = 30; banks.second[1].b = 40;
                HeldPair(ref banks, 1, 0, ref res);
            }

            // 7. While and do-while loops keep live outer locals across iterations even when temporaries are declared
            // after their last textual use in the loop body, while dead inner temps share bytes.
            {
                u8 wLive = 2;
                u8 wCount = 0;
                while (wCount < 3)
                {
                    u8 wTmpA = wCount + 10;
                    u8 wUseA = wTmpA - 10;
                    whileOut = whileOut + wLive + wUseA;
                    u8 wTmpB = 200;
                    whileOut = whileOut + (wTmpB - 200);
                    wCount = wCount + 1;
                }
                u8 dLive = 5;
                u8 dCount = 0;
                do
                {
                    u8 dTmpA = dCount + 1;
                    u8 dTmpB = dTmpA + 2;
                    doOut = doOut + dLive + (dTmpB - 2);
                    u8 dAfter = 190;
                    doOut = doOut + (dAfter - 190);
                    dCount = dCount + 1;
                } while (dCount < 2);
                u8 bSeed = 3;
                boundOut = DoubleSum(bSeed + 1, bSeed + 2);
            }

            done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Lazy pinned runtime scratch (such as NES arithmetic scratch) allocated after locals live across an earlier
    /// shared-body call are released must not reuse those locals' bytes, because the shared body emitted later uses
    /// that scratch while those locals are live (#1485).
    /// </summary>
    internal const string PinnedScratchWithSharedBodyProgram = """
        struct Churner
        {
            u8 total;
        }

        void Churn(ref Churner c, u8 by)
        {
            if (by < 100)
            {
                u8 extra = by + 1;
                c.total = c.total + extra;
            }
            u8 work = c.total * by;
            u8 step = by + 2;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            work = work + step;
            c.total = work;
        }

        void Main()
        {
            u8 done = 0;
            u8 k = 3;
            u8 outSum = 0;
            Churner churner;
            {
                u8 h1 = k + 1;
                u8 h2 = k + 2;
                u8 h3 = k + 3;
                u8 h4 = k + 4;
                u8 h5 = k + 5;
                u8 h6 = k + 6;
                u8 h7 = k + 7;
                Churn(ref churner, k);
                Churn(ref churner, k);
                Churn(ref churner, k);
                Churn(ref churner, k);
                outSum = h1 + h2 + h3 + h4 + h5 + h6 + h7;
                churner.total = churner.total + (k * outSum);
            }
            done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Verifies that sequential dead locals, dead pre-call locals, and early-return branches share bytes,
    /// while live locals across loops, dead writes, temporary arrays, and element-held accesses stay exact.
    /// </summary>
    internal static void AssertLivenessReusedAndPreserved<TMachine>(CodegenRun<TMachine> run)
    {
        Assert.True(
            Address(run, "seqA") == Address(run, "seqC"),
            $"{run.Target}: dead sequential local 'seqA' and later 'seqC' in the same block did not share a byte.");
        Assert.NotEqual(Address(run, "seqKeep"), Address(run, "seqC"));
        Assert.True(
            Address(run, InlineLocal(run, "boot.a")) == Address(run, InlineLocal(run, "rem")),
            $"{run.Target}: callee local 'rem' did not reuse dead pre-call local 'boot.a'.");
        Assert.True(
            Address(run, InlineLocal(run, "outerVal")) == Address(run, InlineLocal(run, "exitTmp")),
            $"{run.Target}: early-return branch local 'exitTmp' did not reuse suspended 'outerVal'.");
        Assert.True(
            Address(run, InlineLocal(run, "keepAfterIf")) == Address(run, InlineLocal(run, "branchTmp")),
            $"{run.Target}: non-loop early-return branch local 'branchTmp' did not reuse suspended 'keepAfterIf'.");
        Assert.NotEqual(Address(run, "deadWrite"), Address(run, "guarded"));
        Assert.Equal(Address(run, "scratchA"), Address(run, "scratchC"));
        Assert.Equal(Address(run, "wTmpA"), Address(run, "wTmpB"));

        // seqOut = (5+2)+9 = 16
        // bootOut = 10+20+5+1 = 36, afterOut = (17 % 7) + 3 = 6
        // earlyOut = 11 (step 0) + 11 (step 1) + 40 (step 2 return) + 15 (EarlyReturnNoLoop) = 77
        // loopOut: frame 0: carried=4, +4=4; frame 1: carried=5, +5=9; frame 2 (continue): +5=14;
        //          frame 3: carried=6, +6=20; frame 4: carried=7, +7=27; frame 5 (break): +7=34
        // whileOut = (2+0) + (2+1) + (2+2) = 9
        // doOut = (5+1) + (5+2) = 13
        // boundOut = (4+4) + (5+5) = 18
        // guardOut = 4 + 13 = 17
        // arrayOut = arr[2] + arr[3] = 6 + 8 = 14
        // heldOut = (10 + 20) + (3 + 4) = 37
        run.AssertValues("seqOut=16 res.bootOut=36 res.afterOut=6 res.earlyOut=77 loopOut=34 whileOut=9 doOut=13 boundOut=18 guardOut=17 arrayOut=14 res.heldOut=37");
    }

    internal static void AssertPinnedScratchPreservesSharedBodyCallLocals<TMachine>(CodegenRun<TMachine> run) =>
        run.AssertValues("outSum=49");

    private static int Address<TMachine>(CodegenRun<TMachine> run, string name) =>
        run.Variables.TryGetValue(name, out var variable)
            ? variable.Address
            : throw new InvalidOperationException($"{run.Target}: the program has no variable '{name}', so the test no longer finds it.");

    // An inline call's locals carry the call's scope prefix, such as $inline_3_firstLocal.
    private static string InlineLocal<TMachine>(CodegenRun<TMachine> run, string local)
    {
        var names = run.Variables.Keys.Where(name => name.EndsWith("_" + local, StringComparison.Ordinal)).ToArray();
        Assert.True(names.Length == 1, $"{run.Target}: expected one inline local '{local}', found [{string.Join(", ", names)}].");
        return names[0];
    }
}
