namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>What a target's capacity report says of a build, in the vocabulary every report shares.</summary>
internal sealed record CapacityReading(
    UserLocalsCapacity Locals,
    UserLocalsCapacity? UserStorage,
    IReadOnlyList<CapacityResource> Resources,
    CapacityBindingConstraint BindingConstraint,
    IReadOnlyList<CapacityWarning> Warnings,
    UserLocalsCapacity? FastLocals = null)
{
    internal UserLocalsCapacity PoolRegion => UserStorage ?? Locals;

    internal int TotalUserBytes => Locals.UsedBytes + (UserStorage?.UsedBytes ?? 0) + (FastLocals?.UsedBytes ?? 0);

    internal int TotalVariableBytes =>
        Locals.Breakdown.VariableBytes + (UserStorage?.Breakdown.VariableBytes ?? 0) + (FastLocals?.Breakdown.VariableBytes ?? 0);

    internal int TotalTemporaryBytes =>
        Locals.Breakdown.TemporaryBytes + (UserStorage?.Breakdown.TemporaryBytes ?? 0) + (FastLocals?.Breakdown.TemporaryBytes ?? 0);
}

/// <summary>
/// The capacity report of one target, the same on every target: what the user-local reserve holds and
/// how much is left, and the error a pool too large for it gives. The report is diagnostic, so these
/// tests assert relationships and the sample's declared layout, never a generated size. Each target
/// project derives a sealed class that names its target and reads its report; what only its report
/// shows, such as its banks, stays in that class.
/// </summary>
[LongRunning]
public abstract class CapacityReportTests
{
    /// <summary>The target's name as its capacity errors spell it: <c>Game Boy</c>, <c>NES</c>, <c>Game Gear</c>.</summary>
    internal abstract string TargetName { get; }

    /// <summary>
    /// Maximum <c>user-storage</c> capacity this target can provide (for targets like NES that automatically promote
    /// from internal RAM to 8 KiB cartridge PRG-RAM when user storage overflows, #4234). Null means the baseline
    /// build's <c>UserStorage.CapacityBytes</c> is already the maximum.
    /// </summary>
    internal virtual int? MaxUserStorageBytes => null;

    private int MaximumUserStorageBytes(CapacityReading baseline) =>
        MaxUserStorageBytes ?? Assert.IsType<UserLocalsCapacity>(baseline.UserStorage).CapacityBytes;

    // Pools enough to fill both user RAM regions past capacity, sized from a pool program's own user-storage: a program
    // that draws no sprite reserves none of their RAM, so it holds more than the sample, which draws.
    private int OverflowPoolCount() =>
        (MaximumUserStorageBytes(Capacity(ActorSlotsStorageCases.OverflowingPoolsProgram(1))) / 243) + 2;

    /// <summary>
    /// Compiles a source and reads its capacity report; a build past a resource throws
    /// <see cref="CapacityExceededException"/>.
    /// </summary>
    internal abstract CapacityReading Capacity(string source, string? directory = null);

    /// <summary>
    /// Compiles a source with overridden user RAM capacities so tests can prove an overflow error's
    /// total equals what the same program uses once the region is large enough for it (#3755).
    /// </summary>
    internal abstract CapacityReading CapacityWithUserRam(
        string source,
        int? userLocalsBytes = null,
        int? userStorageBytes = null,
        string? directory = null);

    [Fact]
    public void Locals_report_used_available_and_remaining_bytes_against_the_reserve()
    {
        var report = Capacity(LocalsProgram(locals: 10));

        var locals = report.Locals;
        Assert.True(locals.UsedBytes >= 10, "every declared local occupies the reserve");
        Assert.Equal(locals.CapacityBytes - locals.UsedBytes, locals.HeadroomBytes);
        Assert.Equal(locals.UsedBytes, locals.NamedVariableBytes + locals.UnnamedBytes);
        ActorSlotsStorageCases.AssertAddsUp(locals.Breakdown, locals.UsedBytes, locals.CapacityBytes);
        Assert.Empty(locals.Breakdown.Pools);
        var resource = Assert.Single(report.Resources, resource => resource.Name == CapacityResources.UserLocalsName);
        Assert.Equal(locals.UsedBytes, resource.Used);
        Assert.Equal(locals.CapacityBytes, resource.Capacity);
        Assert.Equal(locals.HeadroomBytes, resource.Headroom);
        if (report.UserStorage is { } storage)
        {
            Assert.Equal(storage.CapacityBytes - storage.UsedBytes, storage.HeadroomBytes);
            ActorSlotsStorageCases.AssertAddsUp(storage.Breakdown, storage.UsedBytes, storage.CapacityBytes);
            var storageResource = Assert.Single(report.Resources, item => item.Name == CapacityResources.UserStorageName);
            Assert.Equal(storage.UsedBytes, storageResource.Used);
            Assert.Equal(storage.CapacityBytes, storageResource.Capacity);
            Assert.Equal(storage.HeadroomBytes, storageResource.Headroom);
        }

        if (report.FastLocals is { } fast)
        {
            Assert.Equal(fast.CapacityBytes - fast.UsedBytes, fast.HeadroomBytes);
            ActorSlotsStorageCases.AssertAddsUp(fast.Breakdown, fast.UsedBytes, fast.CapacityBytes);
        }
    }

    [Fact]
    public void Actor_slots_sample_reports_its_pool_spawn_state_and_free_bytes()
    {
        var reading = Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SampleSlots), ActorSlotsStorageCases.SampleDirectory);

        ActorSlotsStorageCases.AssertSampleBreakdown(reading);
    }

    // The scenes' memory takes a bit for each Tiled spawn marked remembered (#3707), beside a byte for each remembered
    // cell, which the report lists together: the one cell and four marks take two bytes, with eleven marks three.
    [Theory]
    [InlineData(0, 2)]
    [InlineData(7, 3)]
    public void The_scene_memory_lists_a_bit_for_each_remembered_spawn(int moreMarked, int bytes)
    {
        var reading = Capacity(RememberedSpawnTests.Source, RememberedSpawnTests.Directory(moreMarked));

        var states = reading.Locals.Breakdown.States.Concat(reading.UserStorage?.Breakdown.States ?? []);
        Assert.Equal(bytes, Assert.Single(states, state => state.Group == "scene memory").Bytes);
    }

    [Fact]
    public void A_pool_too_large_for_the_reserve_fails_naming_its_slots_and_bytes()
    {
        var sample = Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SampleSlots), ActorSlotsStorageCases.SampleDirectory);
        if (sample.UserStorage is not null)
        {
            // On two-region targets, 17 slots (170 bytes) fit (in user-storage on WRAM targets, or falling back to
            // user-locals on NES while spawn state stays in user-storage); filling both regions past capacity exhausts
            // user-storage and reports both regions.
            var fits = Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.OversizeSlots), ActorSlotsStorageCases.SampleDirectory);
            var fitPool = Assert.Single(
                fits.UserStorage!.Breakdown.Pools
                    .Concat(fits.Locals.Breakdown.Pools)
                    .Where(pool => pool.Slots > 0));
            Assert.Equal(ActorSlotsStorageCases.OversizeSlots, fitPool.Slots);

            var overflowPoolCount = OverflowPoolCount();
            var overflow = Assert.Throws<CapacityExceededException>(() => Capacity(ActorSlotsStorageCases.OverflowingPoolsProgram(overflowPoolCount)));
            DiagnosticAssert.Program(overflow, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
            Assert.Equal(CapacityResources.UserStorageName, overflow.Resource);
            Assert.Contains($"{TargetName} user-storage is exhausted", overflow.Message, StringComparison.Ordinal);
            Assert.Contains("user-locals holds", overflow.Message, StringComparison.Ordinal);
            Assert.Contains("did not fit.", overflow.Message, StringComparison.Ordinal);
            Assert.NotEmpty(Assert.IsType<UserStorageBreakdown>(overflow.UserStorage).Pools);

            return;
        }

        var exception = Assert.Throws<CapacityExceededException>(
            () => Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.OversizeSlots), ActorSlotsStorageCases.SampleDirectory));

        ActorSlotsStorageCases.AssertOversizePoolError(exception, TargetName);
    }

    [Fact]
    public void A_pool_whose_slots_alone_exceed_the_reserve_fails_naming_it_first()
    {
        var sample = Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SampleSlots), ActorSlotsStorageCases.SampleDirectory);
        if (sample.UserStorage is { } storage)
        {
            var poolBytes = ActorSlotsStorageCases.SlotsPastTheReserve * ActorSlotsStorageCases.BytesPerSlot;
            var maxStorage = MaximumUserStorageBytes(sample);
            if (maxStorage >= poolBytes)
            {
                // 25 slots (250 bytes > 224) fit in user-storage on Game Boy, Master System, Game Gear, and NES PRG-RAM (#1434, #4234).
                var fits = Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SlotsPastTheReserve), ActorSlotsStorageCases.SampleDirectory);
                var fitPool = Assert.Single(fits.UserStorage!.Breakdown.Pools);
                Assert.Equal(ActorSlotsStorageCases.SlotsPastTheReserve, fitPool.Slots);
                Assert.Equal(poolBytes, fitPool.Bytes);

                var overflowPoolCount = OverflowPoolCount();
                var overflow = Assert.Throws<CapacityExceededException>(() => Capacity(ActorSlotsStorageCases.OverflowingPoolsProgram(overflowPoolCount)));
                Assert.Equal(CapacityResources.UserStorageName, overflow.Resource);
                Assert.True(
                    overflow.Message.IndexOf("'pool", StringComparison.Ordinal) < overflow.Message.IndexOf("The first request past the limit", StringComparison.Ordinal),
                    "The largest pool must be quoted first in the whole-program summary.");
                return;
            }

            // On NES, 250 bytes exceed both user-storage (185 bytes) and user-locals (at most 248 bytes), so the pool itself fails naming it first.
            var singleOverflow = Assert.Throws<CapacityExceededException>(
                () => Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SlotsPastTheReserve), ActorSlotsStorageCases.SampleDirectory));
            Assert.Equal(CapacityResources.UserStorageName, singleOverflow.Resource);
            Assert.Contains($"{TargetName} user-storage is exhausted", singleOverflow.Message, StringComparison.Ordinal);
            Assert.Contains("user-locals holds", singleOverflow.Message, StringComparison.Ordinal);
            Assert.Contains($"'{ActorSlotsStorageCases.Pool}'", singleOverflow.Message, StringComparison.Ordinal);
            Assert.True(
                singleOverflow.Message.IndexOf($"'{ActorSlotsStorageCases.Pool}'", StringComparison.Ordinal) < singleOverflow.Message.IndexOf("The first request past the limit", StringComparison.Ordinal),
                "The largest pool must be quoted first in the whole-program summary.");
            return;
        }

        var exception = Assert.Throws<CapacityExceededException>(
            () => Capacity(ActorSlotsStorageCases.Source(ActorSlotsStorageCases.SlotsPastTheReserve), ActorSlotsStorageCases.SampleDirectory));

        ActorSlotsStorageCases.AssertPoolSlotsError(exception, TargetName);
    }

    [Fact]
    public void A_class_pool_is_found_by_its_type_and_a_field_named_slots_is_not()
    {
        var reading = Capacity(ActorSlotsStorageCases.ClassPoolProgram(ActorSlotsStorageCases.ClassSlots));

        ActorSlotsStorageCases.AssertClassPoolBreakdown(reading.Locals, reading.UserStorage);
    }

    [Fact]
    public void A_class_pool_past_the_reserve_fails_as_a_whole_naming_its_slots()
    {
        var sample = Capacity(ActorSlotsStorageCases.ClassPoolProgram(ActorSlotsStorageCases.ClassSlots));
        if (sample.UserStorage is { } storage)
        {
            var poolBytes = ActorSlotsStorageCases.ClassSlotsPastTheReserve * ActorSlotsStorageCases.ClassBytesPerSlot;
            if (MaximumUserStorageBytes(sample) >= poolBytes)
            {
                // 23 slots (253 bytes) fit in user-storage on targets with WRAM or PRG-RAM user-storage (#1434, #4234).
                var fits = Capacity(ActorSlotsStorageCases.ClassPoolProgram(ActorSlotsStorageCases.ClassSlotsPastTheReserve));
                var fitPool = Assert.Single(fits.UserStorage!.Breakdown.Pools);
                Assert.Equal(ActorSlotsStorageCases.ClassSlotsPastTheReserve, fitPool.Slots);
                return;
            }

            // On NES, 253 bytes exceed both user-storage (185 bytes) and user-locals (at most 248 bytes), so the pool fails as a whole naming its slots.
            var overflow = Assert.Throws<CapacityExceededException>(
                () => Capacity(ActorSlotsStorageCases.ClassPoolProgram(ActorSlotsStorageCases.ClassSlotsPastTheReserve)));
            Assert.Equal(CapacityResources.UserStorageName, overflow.Resource);
            Assert.Contains($"{TargetName} user-storage is exhausted", overflow.Message, StringComparison.Ordinal);
            Assert.Contains(
                $"The first request past the limit, {poolBytes} bytes for the {ActorSlotsStorageCases.ClassSlotsPastTheReserve} slots of " +
                $"{ActorSlotsStorageCases.ClassBytesPerSlot} bytes of the ActorSlots pool '{ActorSlotsStorageCases.ClassPool}', did not fit.",
                overflow.Message,
                StringComparison.Ordinal);
            return;
        }

        var exception = Assert.Throws<CapacityExceededException>(
            () => Capacity(ActorSlotsStorageCases.ClassPoolProgram(ActorSlotsStorageCases.ClassSlotsPastTheReserve)));

        ActorSlotsStorageCases.AssertClassPoolError(exception, TargetName);
    }

    [Fact]
    public void Emptying_a_union_pool_takes_no_temporary_of_the_unions_size()
    {
        var directory = ActorSlotsEmptyingCases.Directory();
        var plain = Capacity(ActorSlotsEmptyingCases.Source(), directory);
        var padded = Capacity(ActorSlotsEmptyingCases.Source(padding: ActorSlotsEmptyingCases.Padding), directory);

        ActorSlotsEmptyingCases.AssertEmptyingTakesNoUnionTemporary(
            plain.PoolRegion.Breakdown,
            padded.PoolRegion.Breakdown,
            plain.Locals.Breakdown,
            padded.Locals.Breakdown,
            TargetName);
    }

    [Fact]
    public void A_temporary_of_an_inlined_call_is_named_by_its_function_whatever_its_name()
    {
        // A name the compiler coins for the copy's local holds the function's name and numbers of its own, which
        // a function with digits between underscores in its name cannot be told apart from (#3474). Two arrays pass
        // user-locals on every target, though an array spans at most 255 bytes, and neither fits the Game Boy's fast locals.
        const string source = "void Walk_2_x() {\n  u8 footY[200];\n  u8 footX[120];\n  footY[0] = 1;\n  footX[0] = footY[0];\n}\nvoid Main() {\n  Walk_2_x();\n}\n";

        var exception = Assert.Throws<CapacityExceededException>(() => Capacity(source));

        Assert.Contains("for a temporary of inlined 'Walk_2_x',", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_temporary_of_an_inlined_method_is_named_by_its_type_and_method()
    {
        // Two types declare Walk, so the compiler renames each; the report names the one whose local overflows (#2684).
        const string source =
            "struct Hero {\n  u8 x;\n  void Walk() {\n    u8 footY[255];\n    footY[0] = x;\n    x = footY[0];\n  }\n}\n" +
            "struct Enemy {\n  u8 x;\n  void Walk() {\n    x += 1;\n  }\n}\n" +
            "void Main() {\n  Hero hero;\n  Enemy enemy;\n  hero.Walk();\n  enemy.Walk();\n}\n";

        var exception = Assert.Throws<CapacityExceededException>(() => Capacity(source));

        Assert.Contains("for a temporary of inlined 'Hero.Walk',", exception.Message, StringComparison.Ordinal);
    }

    // A value helper that is not inline is copied where a target reaches its call, inside another's copy too, as a
    // void one is (#3825), so its temporary is named by the helper that declares it.
    [Fact]
    public void A_temporary_of_a_helper_inlined_into_another_is_named_by_the_helper_that_declares_it()
    {
        const string source =
            "u8 Inner(u8 v) {\n  u8 big[255];\n  big[0] = v;\n  return big[0];\n}\nu8 Outer(u8 v) {\n  u8 r = Inner(v);\n  return r;\n}\n" +
            "void Main() {\n  u8 x = Outer(1);\n  x += 1;\n}\n";

        var exception = Assert.Throws<CapacityExceededException>(() => Capacity(source));

        Assert.Contains("for a temporary of inlined 'Inner',", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_locals_of_an_inlined_call_are_temporaries_however_they_are_declared()
    {
        // The loop declares its variable itself, with no declaration of its own until it is lowered (#3474); a bound
        // the copy only knows at run time keeps the loop and its variable. Main's result is the program's one variable.
        const string source =
            "u8 Sum(u8 count) {\n  u8 total = 0;\n  for (u8 step in 0..count) {\n    total += step;\n  }\n  return total;\n}\n" +
            "void Main() {\n  u8 result = Sum(3);\n  result += 1;\n}\n";

        var reading = Capacity(source);

        Assert.Equal(1, reading.TotalVariableBytes);
        Assert.True(reading.TotalTemporaryBytes >= 2, $"Expected the copy's total and step as temporaries, found {reading.TotalTemporaryBytes} bytes.");
    }

    [Fact]
    public void A_local_the_compiler_declares_for_a_construct_is_a_temporary()
    {
        // The index of a copy into an element is evaluated once, into a local the compiler declares.
        const string source = "struct Point {\n  u8 x;\n  u8 y;\n}\nvoid Main() {\n  Point points[3];\n  Point p;\n  p.x = 1;\n  points[points[0].x] = p;\n}\n";

        var breakdown = Capacity(source).Locals.Breakdown;

        Assert.True(breakdown.TemporaryBytes > 0, "The copy's index is a temporary.");
    }

    [Fact]
    public void The_sdk_text_sinks_one_instance_is_sdk_state_for_the_whole_program()
    {
        var directory = Path.Combine(TestRepository.Root(), "samples", "text-print");

        var reading = Capacity(File.ReadAllText(Path.Combine(directory, "text.rcs")), directory);

        // The program declares no variable of its own. The SDK supplies the text sink.
        Assert.Contains(reading.PoolRegion.Breakdown.States, state => state.Group == "SDK state");
        Assert.Equal(0, reading.TotalVariableBytes);
        Assert.Equal(0, reading.TotalTemporaryBytes);
    }

    [Fact]
    public void A_games_own_static_field_is_a_named_variable()
    {
        var reading = Capacity("static class Score { static u8 total; } void Main() { Score.total = 1; }");

        Assert.Equal(1, reading.TotalVariableBytes);
    }

    [Fact]
    public void User_ram_overflow_past_several_requests_reports_whole_need_largest_pools_first()
    {
        var baseline = Capacity("void Main() { u8 x = 1; }");
        var storageCapacity = MaximumUserStorageBytes(baseline);
        // User-locals held below a pool's 243 bytes, so no pool falls back to it and the whole need is user-storage's.
        var localsBytes = Math.Min(baseline.Locals.CapacityBytes, 240);
        // Size the middle pools to cross each target's maximum user-storage by more than one request.
        var midCount = Math.Max(2, (storageCapacity / 243) + 2);
        var declarations = string.Join(
            "\n",
            new[] { "    ActorSlots<Crate, 4> alpha;" }
                .Concat(Enumerable.Range(0, midCount).Select(index => $"    ActorSlots<Crate, 22> mid{index};"))
                .Append("    ActorSlots<Crate, 23> zulu;"));
        var touches = string.Join(
            "\n",
            new[] { "    alpha.slots[0].x = 1;" }
                .Concat(Enumerable.Range(0, midCount).Select(index => $"    mid{index}.slots[0].x = 1;"))
                .Append("    zulu.slots[0].x = 1;"));
        var source = $$"""
            import RetroSharp.Portable2D;

            struct Crate : IActor
            {
                i16 x;
                i16 y;
                i16 vx;
                i16 vy;
                u8 frame;
                u8 timer;
                bool live;

                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }

            void Main()
            {
            {{declarations}}
            {{touches}}
                u8 done = 1;
            }
            """;

        var exception = Assert.Throws<CapacityExceededException>(() => CapacityWithUserRam(source, userLocalsBytes: localsBytes));
        var enlarged = CapacityWithUserRam(source, localsBytes, userStorageBytes: Math.Max(8_192, (midCount + 3) * 260));

        Assert.Equal(CapacityResources.UserStorageName, exception.Resource);
        Assert.Equal(enlarged.UserStorage!.UsedBytes, exception.Requested);
        Assert.DoesNotContain("needs at least", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"{CapacityResources.Quantity(exception.Requested - exception.Capacity, CapacityResources.ByteUnit)} to free", exception.Message, StringComparison.Ordinal);
        Assert.Contains(CapacityResources.UserStorageRemedy, exception.Message, StringComparison.Ordinal);
        Assert.Contains("Each ActorSlots pool costs its slot bytes once per slot", exception.Message, StringComparison.Ordinal);

        var breakdown = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        var errorTotal = breakdown.Pools.Sum(pool => pool.Bytes + pool.FieldBytes)
            + breakdown.States.Sum(state => state.Bytes)
            + breakdown.VariableBytes
            + breakdown.TemporaryBytes
            + breakdown.UnnamedBytes;
        Assert.Equal(enlarged.TotalUserBytes, errorTotal);
        Assert.Equal(enlarged.TotalVariableBytes, breakdown.VariableBytes);
        Assert.Equal(enlarged.TotalTemporaryBytes, breakdown.TemporaryBytes);
        Assert.Contains(
            $"In all, {CapacityResources.Quantity(enlarged.TotalUserBytes, CapacityResources.ByteUnit)} are needed:",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Equal(midCount + 2, breakdown.Pools.Count);
        Assert.Contains(breakdown.Pools, pool => pool.Name == "zulu" && pool.Slots == 23);
        Assert.True(
            exception.Message.IndexOf("'zulu'", StringComparison.Ordinal) < exception.Message.IndexOf("'alpha'", StringComparison.Ordinal),
            $"Expected largest pool 'zulu' before smaller 'alpha' in: {exception.Message}");
        Assert.True(
            exception.Message.IndexOf("'zulu'", StringComparison.Ordinal) < exception.Message.IndexOf("The first request past the limit", StringComparison.Ordinal),
            $"Expected largest pool 'zulu' before the crossing request in: {exception.Message}");
    }

    [Fact]
    public void User_locals_overflow_past_several_requests_matches_enlarged_region_need()
    {
        // Two separate temporary arrays in an inlined helper exceed user-locals by more than one request on every
        // target, and neither fits the Game Boy's fast locals, while a whole-program array sits in user-storage.
        const string source = """
            void OverflowLocals()
            {
                u8 first[180];
                u8 second[120];
                first[0] = 1;
                second[0] = first[0];
            }

            void Main()
            {
                u8 buf[16];
                buf[0] = 1;
                OverflowLocals();
                u8 done = buf[0];
            }
            """;

        var exception = Assert.Throws<CapacityExceededException>(() => Capacity(source));
        var enlarged = CapacityWithUserRam(source, userLocalsBytes: 320);

        Assert.Equal(CapacityResources.UserLocalsName, exception.Resource);
        Assert.Equal(enlarged.Locals.UsedBytes, exception.Requested);
        Assert.DoesNotContain("needs at least", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"{CapacityResources.Quantity(exception.Requested - exception.Capacity, CapacityResources.ByteUnit)} to free", exception.Message, StringComparison.Ordinal);
        Assert.Contains("for a temporary of inlined 'OverflowLocals',", exception.Message, StringComparison.Ordinal);
        Assert.Contains(CapacityResources.UserLocalsRemedy, exception.Message, StringComparison.Ordinal);
        var breakdown = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        var errorTotal = breakdown.Pools.Sum(pool => pool.Bytes + pool.FieldBytes)
            + breakdown.States.Sum(state => state.Bytes)
            + breakdown.VariableBytes
            + breakdown.TemporaryBytes
            + breakdown.UnnamedBytes;
        Assert.Equal(enlarged.TotalUserBytes, errorTotal);
    }

    [Fact]
    public void A_scalar_after_full_user_locals_and_overflowed_user_storage_falls_back_to_user_storage_without_exhausting_user_locals()
    {
        // Whole-program arrays overflow user-storage; a scoped temporary fills user-locals to its exact capacity;
        // then a Main scalar meets a full user-locals and overflowed user-storage, followed by a sibling scope.
        // With user-storage enlarged, the scalar falls back to user-storage and the sibling scope reuses user-locals,
        // so user-locals must not be reported exhausted and the whole need must equal the enlarged build's bytes.
        var baseline = Capacity("void Main() { u8 x = 1; }");
        // User-locals held below the whole-program arrays' 250 bytes, so none falls back to it, and one array fills it;
        // the sibling scope's array, as large, fits no Game Boy fast local and shares those bytes.
        var localsCapacity = Math.Min(baseline.Locals.CapacityBytes, 240);
        var storageCapacity = MaximumUserStorageBytes(baseline);
        var arrayCount = Math.Max(2, (storageCapacity / 250) + 2);
        var arrays = string.Join("\n", Enumerable.Range(0, arrayCount).Select(index => $"    u8 b{index}[250];"));
        var writes = string.Join("\n", Enumerable.Range(0, arrayCount).Select(index => $"    b{index}[0] = 1;"));
        var source = $$"""
            void Fill()
            {
                u8 t[{{localsCapacity}}];
                t[0] = 1;
            }

            void Later()
            {
                u8 q[{{localsCapacity}}];
                q[0] = 2;
            }

            void Main()
            {
            {{arrays}}
            {{writes}}
                Fill();
                u8 s = b0[0];
                Later();
                u8 done = s;
            }
            """;

        var exception = Assert.Throws<CapacityExceededException>(() => CapacityWithUserRam(source, userLocalsBytes: localsCapacity));
        var enlarged = CapacityWithUserRam(source, localsCapacity, userStorageBytes: (arrayCount + 2) * 260);

        Assert.Equal(CapacityResources.UserStorageName, exception.Resource);
        Assert.DoesNotContain("user-locals is also exhausted", exception.Message, StringComparison.Ordinal);
        Assert.Equal(enlarged.UserStorage!.UsedBytes, exception.Requested);
        var breakdown = Assert.IsType<UserStorageBreakdown>(exception.UserStorage);
        var errorTotal = breakdown.Pools.Sum(pool => pool.Bytes + pool.FieldBytes)
            + breakdown.States.Sum(state => state.Bytes)
            + breakdown.VariableBytes
            + breakdown.TemporaryBytes
            + breakdown.UnnamedBytes;
        Assert.Equal(enlarged.TotalUserBytes, errorTotal);
    }

    /// <summary>A program that declares <paramref name="locals"/> u8 locals and reads the first and last.</summary>
    protected static string LocalsProgram(int locals)
    {
        var declarations = string.Join(
            "\n",
            Enumerable.Range(0, locals).Select(index => $"  u8 v{index} = {index % 200 + 1};"));
        return $"void Main() {{\n{declarations}\n  u8 last = v0 + v{locals - 1};\n  u8 done = 1;\n}}\n";
    }
}
