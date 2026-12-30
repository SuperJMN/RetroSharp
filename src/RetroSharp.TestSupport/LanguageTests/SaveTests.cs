namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Portable2D's <c>Save</c> on a target whose cartridge has battery-backed RAM: a stored value comes back after the
/// console is switched off and on, a cartridge never stored to and a damaged one load as no save, and a store cut short
/// by a power-off leaves the save before it. Each target project that has the cartridge derives a sealed class that
/// names its <see cref="ITargetUnderTest"/>. A power cycle is a new machine that starts with what the last one's
/// battery kept (<see cref="ProgramRun.Battery"/>).
/// </summary>
[LongRunning]
public abstract class SaveTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The name the target's machine gives the button the SDK calls Start.</summary>
    protected virtual string StartButton => "start";

    // What a game keeps: a byte, a word, an array, an enum and a bool.
    protected const string Progress = """
        enum Item { None, Sword, Wand }

        struct Progress
        {
            u8 hearts;
            u16 gems;
            bool cleared[4];
            Item item;
            bool boss;
        }
        """;

    // A game that starts with one heart. With no save it stores a first value; once that one loads it stores a second.
    // What the load gave is kept apart from what the game stores next.
    protected const string Game = $$"""
        import RetroSharp.Portable2D;

        {{Progress}}

        void Main()
        {
            Progress progress;
            progress.hearts = 1;
            bool loaded = Save.Load(ref progress);
            u8 hearts = progress.hearts;
            u16 gems = progress.gems;
            bool third = progress.cleared[2];
            Item item = progress.item;
            if (!loaded)
            {
                progress.hearts = 3;
                progress.gems = 300;
                progress.cleared[2] = true;
                progress.item = Item.Wand;
                Save.Store(progress);
            }
            else if (progress.hearts == 3)
            {
                progress.hearts = 7;
                progress.gems = 1000;
                progress.cleared[2] = false;
                progress.item = Item.Sword;
                Save.Store(progress);
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    // What Game's load gave: on a cartridge with no save, with its first value stored and with its second.
    protected const string NoSave = "loaded=0 hearts=1 gems=0 third=0 item=0";
    protected const string First = "loaded=1 hearts=3 gems=300 third=1 item=2";
    protected const string Second = "loaded=1 hearts=7 gems=1000 third=0 item=1";

    [Fact]
    public void The_save_sample_continues_from_its_save_after_the_console_is_switched_off_and_on()
    {
        var build = Target.Build(File.ReadAllText(TestRepository.Path("samples/save/save.rcs")), TestRepository.Path("samples/save"));
        var first = Target.Run(build);
        var frame = 20;
        void Press(ProgramRun run, string button)
        {
            run.Held.Add(button);
            run.RunFrames(frame += 4);
            run.Held.Clear();
            run.RunFrames(frame += 4);
        }

        first.RunFrames(frame);
        Press(first, "a");
        Press(first, "a");
        Press(first, "a");
        Press(first, StartButton);
        Press(first, "a");
        first.AssertValues("progress.coins=4 progress.saves=1");

        var second = Target.Run(build, Battery(first));
        second.RunFrames(20);

        // The fourth coin came after the save.
        second.AssertValues("progress.coins=3 progress.saves=1 shown=3");
        Assert.Equal(0, first.Resets + second.Resets);
        first.AssertVideoSafe();
        second.AssertVideoSafe();
    }

    // The place and the byte are sums over parameters their helper writes, so the store's plan reads them as run-time
    // values, and each helper is called once, so the compiler works them out afterwards (#412).
    [Fact]
    public void A_place_and_a_byte_the_compiler_works_out_are_stored_as_the_helper_computes_them()
    {
        var build = Target.Build("""
            import RetroSharp.Portable2D;

            void Keep(u16 at, u8 value) { at = at + 200; value = value + 1; portable2d_battery_ram_write(at + 100, value + 1); }

            void Wrap(u16 at, u8 value) { at = at + 200; value = value + 1; portable2d_battery_ram_write(at + 100, value + 1); }

            void Main()
            {
                Keep(5, 8);
                Wrap(700, 254);
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal([(305, 10), (1000, 0)], Target.RunToDone(build).BatteryWrites.Select(write => (write.Place, write.Value)));
    }

    [Fact]
    public void A_stored_value_loads_after_the_console_is_switched_off_and_on()
    {
        var build = Target.Build(Game);

        var newCartridge = Target.RunToDone(build);
        newCartridge.AssertValues(NoSave);
        var afterOneStore = PowerCycle(build, newCartridge);
        afterOneStore.AssertValues(First);
        PowerCycle(build, afterOneStore).AssertValues(Second);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xFF)]
    [InlineData(0xA5)]
    public void A_cartridge_never_stored_to_loads_as_no_save_whatever_its_ram_holds(byte fill)
    {
        var build = Target.Build(Game);
        var battery = Battery(Target.RunToDone(build));
        Array.Fill(battery, fill);

        PowerOn(build, battery).AssertValues(NoSave);
    }

    [Fact]
    public void A_save_with_any_one_byte_damaged_loads_as_no_save()
    {
        var build = Target.Build(Game);
        var stored = Target.RunToDone(build);
        var written = stored.BatteryWrites.Select(write => write.Place).Distinct().Order().ToArray();
        Assert.True(written.Length > 11, "The store wrote fewer bytes than the value holds, so this test no longer damages a whole save.");

        foreach (var place in written)
        {
            var battery = Battery(stored);
            battery[place] ^= 0x01;

            var run = PowerOn(build, battery);

            Assert.True(run.Byte("loaded") == 0 && run.Byte("hearts") == 1, $"A save whose byte {place} is damaged loaded, with {run.Byte("hearts")} hearts.");
        }
    }

    [Fact]
    public void A_save_with_two_neighbouring_bytes_changing_places_loads_as_no_save()
    {
        var build = Target.Build(Game);
        var stored = Target.RunToDone(build);
        var kept = Battery(stored);
        var places = stored.BatteryWrites.Select(write => write.Place).Distinct().Order().ToArray();
        var pairs = places.Where(place => places.Contains(place + 1) && kept[place] != kept[place + 1]).ToArray();
        Assert.True(pairs.Length > 3, "The save holds too few neighbouring bytes that differ, so this test no longer swaps any.");

        foreach (var place in pairs)
        {
            var battery = Battery(stored);
            (battery[place], battery[place + 1]) = (battery[place + 1], battery[place]);

            var run = PowerOn(build, battery);

            Assert.True(run.Byte("loaded") == 0 && run.Byte("hearts") == 1, $"A save whose bytes {place} and {place + 1} changed places loaded, with {run.Byte("hearts")} hearts.");
        }
    }

    [Fact]
    public void A_store_cut_short_by_a_power_off_leaves_a_whole_save()
    {
        var build = Target.Build(Game);
        var first = Battery(Target.RunToDone(build));
        var secondStore = PowerOn(build, first);
        var writes = secondStore.BatteryWrites;
        Assert.True(writes.Count > 11, "The second store wrote fewer bytes than the value holds, so this test no longer cuts a whole store.");

        // The console is switched off after each byte the second store writes: the cartridge holds the first save, or
        // the second once its store is complete, and never a mix of them or none.
        for (var kept = 0; kept <= writes.Count; kept++)
        {
            var battery = (byte[])first.Clone();
            foreach (var write in writes.Take(kept))
            {
                battery[write.Place] = (byte)write.Value;
            }

            var run = PowerOn(build, battery);

            var expected = kept == writes.Count ? [Second] : kept == 0 ? [First] : new[] { First, Second };
            var loaded = $"loaded={run.Byte("loaded")} hearts={run.Byte("hearts")} gems={run.Word("gems")} third={run.Byte("third")} item={run.Byte("item")}";
            Assert.True(expected.Contains(loaded), $"After {kept} of the second store's {writes.Count} bytes, the cartridge loads '{loaded}'.");
        }
    }

    [Fact]
    public void A_copy_whose_store_was_cut_short_never_loads_even_when_its_old_checksum_fits_and_the_other_copy_is_damaged()
    {
        // The third store writes over the first copy a value whose first three bytes sum, and sum again, as the first
        // value's did: 3, $2C, $01 against 4, $2A, $02. Once those three are written the copy holds a mix of the two
        // values under the first one's checksum.
        var build = Target.Build($$"""
            import RetroSharp.Portable2D;

            {{Progress}}

            void Main()
            {
                Progress progress;
                bool loaded = Save.Load(ref progress);
                u8 hearts = progress.hearts;
                u16 gems = progress.gems;
                Item item = progress.item;
                if (!loaded)
                {
                    progress.hearts = 3;
                    progress.gems = 300;
                    progress.item = Item.Wand;
                    Save.Store(progress);
                    progress.hearts = 9;
                    Save.Store(progress);
                }
                else if (hearts == 9)
                {
                    progress.hearts = 4;
                    progress.gems = 554;
                    progress.item = Item.Sword;
                    Save.Store(progress);
                }

                u8 done = 1;
                while (true) { }
            }
            """);
        const string None = "loaded=0 hearts=0 gems=0 item=0";
        const string FirstValue = "loaded=1 hearts=3 gems=300 item=2";
        const string ThirdValue = "loaded=1 hearts=4 gems=554 item=1";
        const string Mix = "loaded=1 hearts=4 gems=554 item=2";
        var twoStores = Target.RunToDone(build);
        var thirdStore = PowerCycle(build, twoStores);
        var writes = thirdStore.BatteryWrites;
        var secondCopy = twoStores.BatteryWrites.Select(write => write.Place).Except(writes.Select(write => write.Place)).Min();
        string Loads(IEnumerable<(int Place, int Value)> kept)
        {
            var battery = Battery(twoStores);
            battery[secondCopy] ^= 0x01;
            foreach (var write in kept)
            {
                battery[write.Place] = (byte)write.Value;
            }

            var run = PowerOn(build, battery);
            return $"loaded={run.Byte("loaded")} hearts={run.Byte("hearts")} gems={run.Word("gems")} item={run.Byte("item")}";
        }

        // A store that left the copy's mark as it was, which the store's first write clears, would let that mix load.
        Assert.True(
            Enumerable.Range(1, writes.Count).Any(kept => Loads(writes.Take(kept).Skip(1)) == Mix),
            "No cut of the third store leaves a mix the first value's checksum fits, so this test no longer needs the copy's mark to refuse it.");

        for (var kept = 0; kept <= writes.Count; kept++)
        {
            var loaded = Loads(writes.Take(kept));

            var expected = kept == 0 ? FirstValue : kept == writes.Count ? ThirdValue : None;
            Assert.True(loaded == expected, $"After {kept} of the third store's {writes.Count} bytes, with the other copy damaged, the cartridge loads '{loaded}'.");
        }
    }

    // The stores take the two copies in turn, and the turn that tells the newer one is a byte: 256 stores bring it round.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(258)]
    public void The_last_of_the_stores_a_game_made_is_the_one_that_loads(int stores)
    {
        var build = Target.Build($$"""
            import RetroSharp.Portable2D;

            {{Progress}}

            void Main()
            {
                Progress progress;
                bool loaded = Save.Load(ref progress);
                u16 gems = progress.gems;
                if (!loaded)
                {
                    for (u16 store = 1; store <= {{stores}}; store += 1)
                    {
                        progress.gems = store;
                        Save.Store(progress);
                    }
                }

                u8 done = 1;
                while (true) { }
            }
            """);

        PowerCycle(build, Target.RunToDone(build)).AssertValues($"loaded=1 gems={stores}");
    }

    [Fact]
    public void A_game_that_erases_its_save_loads_none_and_stores_again()
    {
        var build = Target.Build($$"""
            import RetroSharp.Portable2D;

            {{Progress}}

            void Main()
            {
                Progress progress;
                bool loaded = Save.Load(ref progress);
                u8 hearts = progress.hearts;
                bool erased = false;
                if (!loaded)
                {
                    progress.hearts = 3;
                    Save.Store(progress);
                    progress.hearts = 4;
                    Save.Store(progress);
                    Save.Erase();
                    progress.hearts = 5;
                    erased = !Save.Load(ref progress);
                    progress.hearts = 6;
                    Save.Store(progress);
                }

                u8 after = progress.hearts;
                u8 done = 1;
                while (true) { }
            }
            """);

        var stored = Target.RunToDone(build);
        // The load after the erase found nothing and left the value as it was.
        stored.AssertValues("loaded=0 erased=1 after=6");
        PowerCycle(build, stored).AssertValues("loaded=1 hearts=6");
    }

    [Fact]
    public void Erase_forgets_the_save()
    {
        var build = Target.Build($$"""
            import RetroSharp.Portable2D;

            {{Progress}}

            void Main()
            {
                Progress progress;
                bool loaded = Save.Load(ref progress);
                if (loaded)
                {
                    Save.Erase();
                }
                else
                {
                    progress.hearts = 3;
                    Save.Store(progress);
                }

                u8 done = 1;
                while (true) { }
            }
            """);

        var stored = Target.RunToDone(build);
        Assert.Equal(0, stored.Byte("loaded"));
        var erased = PowerCycle(build, stored);
        Assert.Equal(1, erased.Byte("loaded"));
        Assert.Equal(0, PowerCycle(build, erased).Byte("loaded"));
    }

    // A game over the three worlds whose first holds four remembered walls, each a Coin collected into ground
    // (SetTilePrograms.RememberedWorldDirectory): the chest at (48, 32) and the bush at (112, 32), which it opens with
    // Scene.SetTile, and the gems at (144, 32) and (80, 16), which it collects. Each run loads, activates the first
    // world and reads the four cells, then plays the stage its save names:
    // 0, no save: opens the chest, takes the first gem and stores without leaving the scene;
    // 1: cuts the bush, goes to the second world and the third, and stores there;
    // 2: takes the second gem, loads again without storing, and activates the first world again, where the gem is back;
    // then loads once more, calls Scene.Forget and activates it, where every cell is authored; it takes the first gem,
    // calls Scene.Forget again, stores and activates the first world, where that gem is back;
    // 3: goes to the second world and back, where the first gem, which the first activation took, stays taken.
    private const string World = """
        import RetroSharp.Portable2D;

        enum TileKind { None, Coin }

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");
        SceneAsset Third = Scene.Load("settile-third.tmj");

        struct Progress { u8 stage; }

        void Activate(SceneAsset scene) { Scene.BeginActivate(scene); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }
        u8 Take(i16 x, i16 y) { return Scene.Collect(x, y, 16, 16, TileKind.Coin); }

        void Main()
        {
            Video.Init();
            Progress progress;
            progress.stage = 0;
            bool loaded = Save.Load(ref progress);
            u8 stage = progress.stage;
            Activate(First);
            i16 chest = Scene.AabbTiles(48, 32, 16, 16, 1);
            i16 bush = Scene.AabbTiles(112, 32, 16, 16, 1);
            i16 gemKind = Scene.TileKindAt(152, 40);
            u8 gem = Take(144, 32);
            // One vertical blank draws the taken gem before the next change asks for its own.
            Video.WaitVBlank();
            i16 otherKind = Scene.TileKindAt(88, 24);
            u8 back = 0;
            i16 newChest = 0;
            i16 newBush = 0;
            i16 newGem = 0;
            i16 newOther = 0;
            i16 kept = 1;
            bool opened = false;
            bool cut = false;
            u8 taken = 0;
            bool again = false;
            bool fresh = false;
            u8 regained = 0;
            i16 afterStore = 0;
            if (stage == 0)
            {
                opened = Scene.SetTile(48, 32, "sky");
                Video.WaitVBlank();
                progress.stage = 1;
                Save.Store(progress);
            }
            else if (stage == 1)
            {
                cut = Scene.SetTile(112, 32, "sky");
                Video.WaitVBlank();
                Activate(Second);
                Activate(Third);
                progress.stage = 2;
                Save.Store(progress);
            }
            else if (stage == 3)
            {
                Activate(Second);
                Activate(First);
                kept = Scene.TileKindAt(152, 40);
            }
            else
            {
                taken = Take(80, 16);
                Video.WaitVBlank();
                again = Save.Load(ref progress);
                Activate(First);
                back = Take(80, 16);
                Video.WaitVBlank();
                fresh = Save.Load(ref progress);
                Scene.Forget();
                Activate(First);
                newChest = Scene.AabbTiles(48, 32, 16, 16, 1);
                newBush = Scene.AabbTiles(112, 32, 16, 16, 1);
                newGem = Scene.TileKindAt(152, 40);
                newOther = Scene.TileKindAt(88, 24);
                regained = Take(144, 32);
                Video.WaitVBlank();
                Scene.Forget();
                progress.stage = 3;
                Save.Store(progress);
                Activate(First);
                afterStore = Scene.TileKindAt(152, 40);
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    // A game that keeps the same value and has no scene: with no save it stores one.
    private const string NoWorld = """
        import RetroSharp.Portable2D;

        struct Progress { u8 stage; }

        void Main()
        {
            Progress progress;
            progress.stage = 0;
            bool loaded = Save.Load(ref progress);
            u8 stage = progress.stage;
            if (!loaded)
            {
                progress.stage = 1;
                Save.Store(progress);
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    // What World's first activation shows on a new cartridge: the chest and the bush closed, the gems there.
    private const string NewWorld = "loaded=0 stage=0 chest=1 bush=1 gemKind=1 gem=1 otherKind=1";

    [Fact]
    public void A_save_holds_what_the_scenes_remember_stored_in_the_scene_that_changed_or_two_scenes_later()
    {
        var build = Target.Build(World, SetTilePrograms.RememberedWorldDirectory);

        var newCartridge = Target.RunToDone(build);
        newCartridge.AssertValues(NewWorld + " opened=1");
        // The chest opened and the gem taken in the scene the game stored in.
        var afterTheChest = PowerCycle(build, newCartridge);
        afterTheChest.AssertValues("loaded=1 stage=1 chest=0 bush=1 gemKind=0 gem=0 otherKind=1 cut=1");
        // The bush cut two scenes before the store, with what the first save held.
        var afterTheBush = PowerCycle(build, afterTheChest);
        afterTheBush.AssertValues("loaded=1 stage=2 chest=0 bush=0 gemKind=0 gem=0 otherKind=1");
        // A gem taken after the save is back once the game loads it again; after Scene.Forget every cell is authored.
        afterTheBush.AssertValues("taken=1 again=1 back=1 fresh=1 newChest=1 newBush=1 newGem=1 newOther=1 regained=1");
        // The store kept Scene.Forget's promise: the gem taken before it is back on the scene's next activation.
        afterTheBush.AssertValues("afterStore=1");
        // A gem that was taken when Scene.Forget ran and the game stored is back, and stays taken once taken again.
        var afterForget = PowerCycle(build, afterTheBush);
        afterForget.AssertValues("loaded=1 stage=3 chest=1 bush=1 gemKind=1 gem=1 otherKind=1 kept=0");
        Assert.Equal(0, newCartridge.Resets + afterTheChest.Resets + afterTheBush.Resets + afterForget.Resets);
    }

    [Fact]
    public void A_save_holds_the_changed_tiles_of_a_game_that_collects_nothing()
    {
        var build = Target.Build(World.Replace("return Scene.Collect(x, y, 16, 16, TileKind.Coin);", "return 0;", StringComparison.Ordinal), SetTilePrograms.RememberedWorldDirectory);

        var afterTheChest = PowerCycle(build, Target.RunToDone(build));
        afterTheChest.AssertValues("loaded=1 stage=1 chest=0 bush=1 gemKind=1 cut=1");
        var afterTheBush = PowerCycle(build, afterTheChest);
        afterTheBush.AssertValues("loaded=1 stage=2 chest=0 bush=0 gemKind=1 newChest=1 newBush=1");
    }

    // A collectible Scene.SetTile draws in a remembered cell and Scene.Collect takes stays taken across activations
    // and across a save (#4074), while one still there comes back as drawn; only "wall" and "sky" are named by
    // Scene.SetTile, so the collected "ground" replacement comes solely from WithCollectedTiles. Also checks that
    // Save.Load discards a pre-load SetTile change on the active scene, and that Scene.Forget drops a prior SetTile
    // change while keeping one made after it.
    private const string DrawnCollectibleWorld = """
        import RetroSharp.Portable2D;

        enum TileKind { None, Coin }

        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("settile-second.tmj");

        struct Progress { u8 stage; }

        void Activate(SceneAsset scene) { Scene.BeginActivate(scene); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }
        u8 Take(i16 x, i16 y) { return Scene.Collect(x, y, 16, 16, TileKind.Coin); }

        void Main()
        {
            Video.Init();
            Progress progress;
            progress.stage = 0;
            bool loaded = Save.Load(ref progress);
            u8 stage = progress.stage;
            Activate(First);
            u8 tookDrawn = 0;
            i16 afterTakenKind = 9;
            u8 afterTakenAgain = 9;
            i16 afterTakenSolid = 9;
            i16 afterKeptKind = 9;
            i16 afterKeptSolid = 9;
            u8 tookBeforeSave = 0;
            i16 savedTakenKind = 9;
            u8 savedTakenAgain = 9;
            i16 savedActiveKind = 9;
            u8 savedActiveAgain = 9;
            i16 savedKeptKind = 9;
            u8 savedKeptTook = 9;
            i16 savedKeptAfter = 9;
            i16 revertedWall = 9;
            i16 forgottenChanged = 9;
            i16 keptAfterForget = 9;
            u8 tookFirst = 0;
            u8 tookThird = 0;
            bool drewFirst = false;
            bool drewThird = false;
            u8 tookSecond = 0;
            bool drewSecond = false;
            bool openedBeforeLoad = false;
            bool reloaded = false;
            bool openedBeforeForget = false;
            bool openedAfterForget = false;
            if (stage == 0)
            {
                tookFirst = Take(48, 32);
                Video.WaitVBlank();
                tookThird = Take(112, 32);
                Video.WaitVBlank();
                drewFirst = Scene.SetTile(48, 32, "wall");
                Video.WaitVBlank();
                drewThird = Scene.SetTile(112, 32, "wall");
                Video.WaitVBlank();
                tookDrawn = Take(48, 32);
                Video.WaitVBlank();
                Activate(Second);
                Activate(First);
                afterTakenKind = Scene.TileKindAt(56, 40);
                afterTakenAgain = Take(48, 32);
                afterTakenSolid = Scene.AabbTiles(48, 32, 16, 16, 1);
                afterKeptKind = Scene.TileKindAt(120, 40);
                afterKeptSolid = Scene.AabbTiles(112, 32, 16, 16, 1);
                tookSecond = Take(80, 16);
                Video.WaitVBlank();
                drewSecond = Scene.SetTile(80, 16, "wall");
                Video.WaitVBlank();
                tookBeforeSave = Take(80, 16);
                Video.WaitVBlank();
                progress.stage = 1;
                Save.Store(progress);
            }
            else
            {
                savedTakenKind = Scene.TileKindAt(56, 40);
                savedTakenAgain = Take(48, 32);
                savedActiveKind = Scene.TileKindAt(88, 24);
                savedActiveAgain = Take(80, 16);
                savedKeptKind = Scene.TileKindAt(120, 40);
                savedKeptTook = Take(112, 32);
                Video.WaitVBlank();
                Activate(Second);
                Activate(First);
                savedKeptAfter = Scene.TileKindAt(120, 40);
                openedBeforeLoad = Scene.SetTile(144, 32, "sky");
                Video.WaitVBlank();
                reloaded = Save.Load(ref progress);
                Activate(First);
                revertedWall = Scene.TileKindAt(152, 40);
                openedBeforeForget = Scene.SetTile(144, 32, "sky");
                Video.WaitVBlank();
                Scene.Forget();
                openedAfterForget = Scene.SetTile(80, 16, "sky");
                Video.WaitVBlank();
                Activate(First);
                forgottenChanged = Scene.TileKindAt(152, 40);
                keptAfterForget = Scene.AabbTiles(80, 16, 16, 16, 1);
            }

            u8 done = 1;
            while (true) { }
        }
        """;

    [Fact]
    public void A_collectible_set_tile_draws_in_a_remembered_cell_stays_taken_across_activations_and_saves()
    {
        var build = Target.Build(DrawnCollectibleWorld, SetTilePrograms.RememberedWorldDirectory);

        var firstRun = Target.RunToDone(build);
        firstRun.AssertValues(
            "loaded=0 stage=0 tookFirst=1 tookThird=1 drewFirst=1 drewThird=1 tookDrawn=1 "
            + "afterTakenKind=0 afterTakenAgain=0 afterTakenSolid=1 afterKeptKind=1 afterKeptSolid=1 "
            + "tookSecond=1 drewSecond=1 tookBeforeSave=1");
        var afterSave = PowerCycle(build, firstRun);
        afterSave.AssertValues(
            "loaded=1 stage=1 savedTakenKind=0 savedTakenAgain=0 savedActiveKind=0 savedActiveAgain=0 "
            + "savedKeptKind=1 savedKeptTook=1 savedKeptAfter=0 "
            + "openedBeforeLoad=1 reloaded=1 revertedWall=1 "
            + "openedBeforeForget=1 openedAfterForget=1 forgottenChanged=1 keptAfterForget=0");
        Assert.Equal(0, firstRun.Resets + afterSave.Resets);
    }

    [Fact]
    public void A_save_of_a_build_that_remembers_another_number_of_cells_loads_as_no_save()
    {
        var world = Target.Build(World, SetTilePrograms.RememberedWorldDirectory);
        var noWorld = Target.Build(NoWorld);

        PowerCycle(noWorld, Target.RunToDone(world)).AssertValues("loaded=0 stage=0");
        PowerCycle(world, Target.RunToDone(noWorld)).AssertValues(NewWorld);
        // A value that grew by the four bytes the scenes' memory held makes a save of the same size: still no save.
        var grown = Target.Build(NoWorld.Replace("u8 stage; }", "u8 stage; u8 keys[4]; }", StringComparison.Ordinal));
        PowerCycle(grown, Target.RunToDone(world)).AssertValues("loaded=0 stage=0");
    }

    [Fact]
    public void A_save_of_a_value_of_another_size_loads_as_no_save()
    {
        var stored = Target.RunToDone(Target.Build(Game));
        var grown = Target.Build(Game.Replace("bool boss;", "bool boss; u8 keys;", StringComparison.Ordinal));

        PowerOn(grown, Battery(stored)).AssertValues(NoSave);
    }

    [Fact]
    public void A_save_of_a_smaller_value_loads_as_no_save_even_when_its_checksum_fits_the_larger_one()
    {
        // 81 hearts bring the first byte of the checksum of this 9-byte value to zero, so the checksum of the 10 bytes a
        // grown value reads, the tenth never written, is the same: only the size the copy records tells them apart.
        string Source(string progress) => $$"""
            import RetroSharp.Portable2D;

            {{progress}}

            void Main()
            {
                Progress progress;
                bool loaded = Save.Load(ref progress);
                if (!loaded)
                {
                    progress.hearts = 81;
                    Save.Store(progress);
                }

                u8 done = 1;
                while (true) { }
            }
            """;
        var build = Target.Build(Source(Progress));
        var stored = Target.RunToDone(build);
        var battery = Battery(stored);
        Assert.True(
            battery[stored.BatteryWrites.Min(write => write.Place) + 1] == 0,
            "The first byte of the stored copy's checksum, its second byte, is not zero, so the checksum alone tells the two sizes apart and this test no longer needs the size.");
        Assert.Equal(1, PowerOn(build, battery).Byte("loaded"));

        var grown = Target.Build(Source(Progress.Replace("bool boss;", "bool boss; u8 keys;", StringComparison.Ordinal)));

        Assert.Equal(0, PowerOn(grown, battery).Byte("loaded"));
    }

    // The hardware work, declared as a game would not: Save's own calls.
    [Fact]
    public void A_storage_argument_keeps_every_field_live_until_the_read()
    {
        var run = Target.RunToDone($$"""
            {{RawWork}}
            void Main()
            {
                u8 seen = 0;
                {
                    Pair pair;
                    pair.first = 5;
                    Pair second;
                    second.first = 3;
                    ram_out(2, pair);
                    seen = ram_read(2);
                }
                u8 done = 1;
                while (true) {}
            }
            """);
        run.AssertValues("seen=5");
    }

    [Fact]
    public void A_word_argument_survives_calls_while_evaluating_the_next_argument()
    {
        var run = Target.RunToDone($$"""
            {{RawWork}}
            void Main()
            {
                u16 basePos = 300;
                ram_write(1, 21);
                ram_write(2, 45);
                ram_write(basePos + ram_read(1), ram_read(2) + 1);
                u8 seen = ram_read(321);
                u8 done = 1;
                while (true) {}
            }
            """);
        run.AssertValues("seen=46");
    }

    [Fact]
    public void A_signed_byte_passed_to_a_word_reader_extends_like_its_literal()
    {
        var run = Target.RunToDone("""
            [intrinsic("battery_ram_read")]
            extern u8 ram_read(i8 at);
            [intrinsic("battery_ram_write")]
            extern void ram_write(u16 at, u8 value);
            void Main()
            {
                i8 delta = -1;
                ram_write(255, 7);
                ram_write(8191, 23);
                u8 seen = ram_read(delta);
                u8 other = ram_read(-1);
                u8 done = 1;
                while (true) {}
            }
            """);
        run.AssertValues("seen=23 other=23");
    }

    [Fact]
    public void Argument_slots_fit_with_the_program_scalars_when_the_first_region_is_full()
    {
        var source = $$"""
            {{RawWork}}
            void Main()
            {
                u16 at = 300;
                u8 from = 31;
                u8 observed = 0;
                u8 done = 0;
                {{string.Join("\n", Enumerable.Range(0, 256).Select(i => $"u8 c{i} = {i};"))}}
                ram_write(at, from);
                observed = ram_read(at);
                done = 1;
                while (true) { }
            }
            """;
        Target.RunToDone(source).AssertValues("observed=31");
    }

    [Fact]
    public void Named_arguments_run_in_written_order_and_reach_the_declared_slots()
    {
        var run = Target.RunToDone($$"""
            {{RawWork}}
            u8 Next()
            {
                u8 n = ram_read(254);
                ram_write(254, n + 1);
                return n;
            }
            void Main()
            {
                ram_write(254, 21);
                ram_write(value: Next(), at: Next());
                u8 seen = ram_read(22);
                u8 count = ram_read(254);
                u8 done = 1;
                while (true) {}
            }
            """);
        run.AssertValues("seen=21 count=23");
    }

    protected const string RawWork = """
        struct Pair { u8 first; u8 second; }

        [intrinsic("battery_ram_out")]
        extern void ram_out<T>(u16 at, T storage);

        [intrinsic("battery_ram_in")]
        extern void ram_in<T>(u16 at, ref T storage);

        [intrinsic("battery_ram_read")]
        extern u8 ram_read(u16 at);

        [intrinsic("battery_ram_write")]
        extern void ram_write(u16 at, u8 value);
        """;

    [Fact]
    public void An_element_at_a_constant_index_and_a_value_handed_on_by_the_games_own_functions_save_and_load()
    {
        var run = Target.RunToDone("""
            import RetroSharp.Portable2D;

            struct Bolt { u8 x; u8 y; }

            void Take(ref Bolt bolt)
            {
                if (!Save.Load(ref bolt))
                {
                    bolt.x = 99;
                }
            }

            void Keep(Bolt bolt) { Save.Store(bolt); }

            void Main()
            {
                Bolt bolts[4];
                Bolt spare;
                bolts[1].x = 7;
                bolts[1].y = 8;
                Keep(bolts[1]);
                Take(ref bolts[3]);
                u8 x = bolts[3].x;
                u8 y = bolts[3].y;
                Take(ref spare);
                u8 spareX = spare.x;
                u8 untouched = bolts[2].x;
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("x=7 y=8 spareX=7 untouched=0");
    }

    [Fact]
    public void A_value_chosen_by_a_run_time_index_is_refused_with_what_to_write_instead()
    {
        const string source = """
            import RetroSharp.Portable2D;

            struct Bolt { u8 x; u8 y; }

            void Main()
            {
                Bolt bolts[4];
                u8 i = 2;
                Save.Store(bolts[i]);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicCall);

        Assert.Equal(
            "This storage is chosen while the program runs, by an index that is no constant, and the target copies storage whose place it knows when the program is compiled. Copy the element to a local and pass that local, or use a constant index.",
            error.Message);
    }

    [Theory]
    [InlineData("ram_out", "")]
    [InlineData("ram_in", "ref ")]
    public void A_place_that_is_no_constant_is_refused_for_a_storage(string name, string modifier)
    {
        var source = $$"""
            {{RawWork}}

            void Main()
            {
                Pair pair;
                u16 spot = 4;
                {{name}}(spot, {{modifier}}pair);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.SdkArgumentNotConstant, "spot");

        Assert.Equal($"{name} argument 1 is not a compile-time constant integer. Write the value directly as a literal or a constant expression.", error.Message);
    }

    [Fact]
    public void A_struct_at_a_non_storage_operand_of_a_storage_intrinsic_is_a_diagnostic()
    {
        const string source = """
            struct Pair { u8 first; u8 second; }

            [intrinsic("battery_ram_out")]
            extern void bad_out<T>(T at, u8 storage);

            void Main()
            {
                Pair pair;
                u8 value = 1;
                bad_out(pair, value);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.Throws(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration, source, "T at");

        Assert.Equal(
            "Extern intrinsic 'bad_out' declares parameter 'at' of type 'Pair', but intrinsic 'battery_ram_out' takes a number there.",
            error.Message);
    }

    [Fact]
    public void A_value_the_compiler_lays_out_in_several_runs_and_copies_in_several_loops_loads_whole()
    {
        // A static field's scalars and its arrays take storage in different regions, and 270 bytes on end pass one copy loop, of 255 bytes on the Z80 and 256 on the 6502, whose RAM holds no larger value beside Save.
        var build = Target.Build("""
            import RetroSharp.Portable2D;

            struct Journal
            {
                u8 first;
                u8 pages[180];
                u8 more[90];
                u16 last;
            }

            static class Game
            {
                static Journal journal;
            }

            void Main()
            {
                bool loaded = Save.Load(ref Game.journal);
                u8 first = Game.journal.first;
                u8 start = Game.journal.pages[0];
                u8 late = Game.journal.pages[150];
                u8 middle = Game.journal.more[55];
                u8 end = Game.journal.more[89];
                u16 last = Game.journal.last;
                if (!loaded)
                {
                    Game.journal.first = 11;
                    Game.journal.pages[0] = 22;
                    Game.journal.pages[150] = 55;
                    Game.journal.more[55] = 33;
                    Game.journal.more[89] = 44;
                    Game.journal.last = 0x5566;
                    Save.Store(Game.journal);
                }

                u8 done = 1;
                while (true) { }
            }
            """);
        var journal = build.Variables.Where(variable => variable.Name.StartsWith("Game::journal.", StringComparison.Ordinal)).ToArray();
        Assert.True(
            journal.Max(variable => variable.Address + variable.Size) - journal.Min(variable => variable.Address) > build.StorageSpan("Game::journal"),
            "The journal's bytes lie in one run, so this test no longer copies storage in several.");

        var stored = Target.RunToDone(build);
        stored.AssertValues("loaded=0 first=0 start=0 late=0 middle=0 end=0 last=0");

        PowerCycle(build, stored).AssertValues("loaded=1 first=11 start=22 late=55 middle=33 end=44 last=21862");
    }

    [Fact]
    public void A_value_that_holds_a_union_keeps_the_case_it_held()
    {
        // The cases of a union share its payload bytes, which the save holds once.
        var build = Target.Build("""
            import RetroSharp.Portable2D;

            struct Walking { u8 speed; }
            struct Riding { u16 distance; u8 mount; }
            union Travel(Walking, Riding);

            struct Trip
            {
                u8 day;
                Travel travel;
                u8 food;
            }

            void Main()
            {
                Trip trip;
                bool loaded = Save.Load(ref trip);
                u8 day = trip.day;
                u8 food = trip.food;
                u16 distance = 0;
                u8 mount = 0;
                u8 speed = 0;
                switch (trip.travel)
                {
                    case Walking walking { speed = walking.speed; }
                    case Riding riding { distance = riding.distance; mount = riding.mount; }
                }

                if (!loaded)
                {
                    Riding riding;
                    riding.distance = 0x1234;
                    riding.mount = 7;
                    trip.day = 5;
                    trip.travel = riding;
                    trip.food = 9;
                    Save.Store(trip);
                }

                u8 done = 1;
                while (true) { }
            }
            """);
        Assert.True(build.StorageSpan("trip") == 6, $"The trip takes {build.StorageSpan("trip")} bytes, not a day, a tag, three shared payload bytes and the food: this test no longer saves a union.");

        var stored = Target.RunToDone(build);
        stored.AssertValues("loaded=0 day=0 food=0 distance=0 mount=0 speed=0");

        PowerCycle(build, stored).AssertValues("loaded=1 day=5 food=9 distance=4660 mount=7 speed=0");
    }

    [Fact]
    public void Bytes_that_would_pass_the_end_of_the_cartridge_ram_are_refused_where_the_storage_is_named()
    {
        var source = $$"""
            {{RawWork}}

            void Main()
            {
                Pair pair;
                ram_out(8191, pair);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "pair");

        Assert.Equal(
            $"These 2 bytes at byte 8191 of the cartridge's RAM pass its end: a {Target.Name} cartridge's battery-backed RAM holds 8192 bytes. Keep fewer bytes there.",
            error.Message);
    }

    [Fact]
    public void A_byte_place_wraps_at_the_ram_size_so_no_place_lies_outside_the_ram()
    {
        var run = Target.RunToDone("""
            [intrinsic("battery_ram_read")]
            extern u8 ram_read(u16 at);

            [intrinsic("battery_ram_write")]
            extern void ram_write(u16 at, u8 value);

            void Main()
            {
                u16 past = 0x2005;
                ram_write(past, 9);
                u8 wrapped = ram_read(5);
                ram_write(0x1FFF, 7);
                u8 last = ram_read(0xFFFF);
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("wrapped=9 last=7");
        Assert.Equal([(5, 9), (0x1FFF, 7)], run.BatteryWrites);
    }

    /// <summary>The same cartridge in a console switched on again: a new machine with what the last one's battery kept, run until the program is done.</summary>
    internal ProgramRun PowerCycle(TargetBuild build, ProgramRun last) => PowerOn(build, Battery(last));

    /// <summary>A new machine that starts with a cartridge whose battery kept <paramref name="battery"/>, run until the program is done.</summary>
    internal ProgramRun PowerOn(TargetBuild build, byte[] battery)
    {
        var run = Target.Run(build, battery);
        run.RunUntil("done", 1);
        return run;
    }

    /// <summary>What a run's battery keeps, which a program that saves must have.</summary>
    internal static byte[] Battery(ProgramRun run) =>
        run.Battery ?? throw new Xunit.Sdk.XunitException($"The {run.Target} cartridge of a program that saves has no battery-backed RAM.");
}
