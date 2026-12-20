namespace RetroSharp.TestSupport;

using System.Collections.Concurrent;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// validation/fixtures/emberwick-v1 saves by itself at every door between zones and when the boss falls, and continues from its save at
/// power on (#3745): one source on every target, played with the pad across a power cycle that keeps the cartridge's
/// battery-backed RAM. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class EmberwickSaveTests
{
    private const string Sample = "validation/fixtures/emberwick-v1";

    // The lines of the game's update that save, at a door and when the boss fell, and what a build that never saves keeps
    // of each.
    private static readonly (string Store, string Without)[] Stores =
    [
        ("            Keep();\n            return;\n", "            return;\n"),
        ("        if (bossFell) { Keep(); }\n", ""),
    ];

    // The index of the door's frame in the window StepsAround gives, after the frames that walk up to it.
    private const int Door = 10;

    // The hero's place when a new game starts, and where the west hall's door puts him in the entry.
    private const int StartX = 288;
    private const int StartY = 256;
    private const int FromHallX = 32;
    private const int FromHallY = 112;

    // The game's Rules: the frames a knockback lasts.
    private const int KnockFrames = 6;

    // The frames a fall takes to load the room again and step the hero there past a knockback: the NES's, which loads
    // the most, take the longest.
    private const int RespawnFrames = 60;

    // Where the entry's door puts the hero in the west hall.
    private const int FromEntryX = 240;
    private const int FromEntryY = 80;

    // Where the entry's north door puts the hero in the lair.
    private const int FromHallInLairX = 96;
    private const int FromHallInLairY = 112;

    // What the player keeps, as the game's variables name it.
    private static readonly string[] Kept =
        ["game.player.scene", "game.player.body.hp", "game.player.gems", "game.player.keys", "game.player.potions", "game.player.hasWand", "game.player.hasGlove", "game.player.item"];

    // One build of the sample a target, and one of it without its stores at the doors: it is the largest program the
    // tests compile.
    private static readonly ConcurrentDictionary<(string Target, bool Saves), Lazy<TargetBuild>> Builds = new();

    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void The_hero_continues_after_a_power_cycle_where_the_last_door_saved_with_what_he_kept_and_the_world_as_he_left_it()
    {
        var first = PlayToTheEntry(Build(saves: true));
        Assert.Equal((FromHallX, FromHallY), first.Place);
        var kept = first.Kept();
        // Each value kept differs from a new game's and from zero, which a load that skipped it would leave.
        first.Run.AssertValues("game.player.keys=1 game.player.potions=1 game.player.hasWand=1 game.player.item=1");
        Assert.True(first.Run.Byte("game.player.gems") > 0, "The hero took no gem on the way.");

        var next = new Play(Target, Build(saves: true), first.Run.Battery!);
        next.Start();
        Assert.Equal((FromHallX, FromHallY), next.Place);
        Assert.Equal(kept, next.Kept());

        // The chest stays open and solid, so touching it gives no message; the turret defeated stays away. The potion drunk changes
        // what the hall's door then saves.
        next.ChangeTheItem();
        next.Route.DrinkThePotion();
        next.Route.LeaveTheCave();
        next.Route.TouchTheChest();
        Assert.Equal(0, next.Run.Byte("game.mode"));
        next.Route.EnterTheCaveAlongTheCliff();
        next.Route.EnterTheHall();
        var hall = next.Kept();
        Assert.False(next.TurretInView(), "The hall's turret the hero defeated before the power cycle is back.");
        // The hall's key taken before the power cycle stays taken too.
        next.Route.WalkToTheKey();
        Assert.Equal(1, next.Run.Byte("game.player.keys"));

        // A hero who loses his last heart continues from the last save, the entry's door into the hall, with what he
        // carried then.
        next.Run.SetByteAt(next.Run.Variables["game.player.body.hp"].Address, 0);
        next.Step(2);
        Assert.Equal((FromEntryX, FromEntryY), next.Place);
        Assert.Equal(hall, next.Kept());
        Assert.Equal(0, first.Run.Resets + next.Run.Resets);
    }

    // The boss's fall saves too, where the hero stands, with no door; it is marked remembered, so it stays away after a
    // power cycle. A hero who loses his last heart in the update where his sword fells the boss is not saved with no
    // heart, which would load as a fall again on every update: he continues from the lair's door, as any fall does.
    // The second run plays the first's frames again, its pad included, and takes his hearts on the frame the boss fell.
    [Fact]
    public void The_boss_s_fall_saves_where_the_hero_stands_and_never_with_no_heart()
    {
        var won = PlayToTheBoss();
        var strikes = won.Walked.Count;
        var lair = won.Run.Byte("game.player.scene");
        var stores = won.SaveWriteCount();
        won.Route.StrikeTheBoss(() => won.Run.Byte("game.boss.slots[0].live") == 0);
        Assert.True(won.SaveWriteCount() > stores, "The boss fell and the game stored nothing.");
        // The frame whose update felled the boss: the first after the strikes began whose end found it gone.
        var fell = won.Boss.FindIndex(strikes, live => live == 0);

        var afterTheBoss = new Play(Target, Build(saves: true), won.Run.Battery!);
        afterTheBoss.Start();
        Assert.Equal(lair, afterTheBoss.Run.Byte("game.player.scene"));
        Assert.Equal(won.Place, afterTheBoss.Place);
        Assert.True(afterTheBoss.Run.Byte("game.player.body.hp") > 0, "The save after the boss holds no heart.");
        Assert.Equal(0, afterTheBoss.Run.Byte("game.boss.slots[0].live"));

        var lost = PlayToTheBoss();
        Assert.Equal(strikes, lost.Walked.Count);
        lost.Replay(won, fell);
        lost.Run.SetByteAt(lost.Run.Variables["game.player.body.hp"].Address, 0);
        lost.Replay(won, fell + 1);
        Assert.Equal(0, lost.Run.Byte("game.boss.slots[0].body.hp"));
        Assert.Equal((FromHallInLairX, FromHallInLairY), lost.Place);
        Assert.True(lost.Run.Byte("game.player.body.hp") > 0, "The hero who fell continued with no heart.");

        var afterTheFall = new Play(Target, Build(saves: true), lost.Run.Battery!);
        afterTheFall.Start();
        Assert.Equal((FromHallInLairX, FromHallInLairY), afterTheFall.Place);
        Assert.True(afterTheFall.Run.Byte("game.player.body.hp") > 0, "The save holds no heart.");
        Assert.Equal(0, won.Run.Resets + afterTheBoss.Run.Resets + lost.Run.Resets + afterTheFall.Run.Resets);
    }

    [Fact]
    public void A_cartridge_with_no_save_starts_a_new_game()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();

        Assert.Equal((StartX, StartY), play.Place);
        play.Run.AssertValues("game.player.body.hp=3 game.player.gems=0 game.player.keys=0 game.player.potions=1 game.player.hasWand=0");
    }

    // A bat that hits the hero recoils off him, so it does not stay on him while he blinks and has to come back to hit
    // again, and a hero it fells continues where he continues from, here where a new game starts as no door saved, not
    // slid off it by the felling hit's knockback (#4269).
    [Fact]
    public void A_bat_recoils_off_the_hero_it_hits_and_the_hero_it_fells_continues_where_a_new_game_starts()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();
        play.Route.StandAt(16, 6);
        play.Route.StandAt(20, 5);
        var hearts = play.Run.Byte("game.player.body.hp");
        play.FightUntil(() => play.Run.Byte("game.player.body.hp") < hearts, "The bat never hit the hero.");
        for (var frame = 1; play.Run.Byte("game.player.hurt") > 0; frame++)
        {
            play.Fight(1);
            Assert.False(frame > KnockFrames && play.BatTouchesHero(), $"The bat was on the hero {frame} frames after its hit.");
        }

        Assert.False(play.BatTouchesHero(), "The bat was on the hero when his invulnerability ended.");

        play.Run.SetByteAt(play.Run.Variables["game.player.body.hp"].Address, 1);
        play.FightUntil(() => play.Run.Byte("game.player.body.hp") == hearts, "The bat never felled the hero.");
        play.Fight(RespawnFrames);
        Assert.Equal((StartX, StartY), play.Place);
        Assert.Equal(0, play.Run.Resets);
    }

    // A held for about two seconds in the bag erases the save and starts a new game, the same on every target (#4254):
    // a short press and a shorter hold leave the bag and the game as they were.
    [Fact]
    public void A_held_for_two_seconds_in_the_bag_erases_the_save_and_starts_a_new_game()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();
        var newGame = play.Kept();
        play.Route.TakeTheWand();
        play.Route.EnterTheCave();
        // The bag opens once the door's room has come in.
        play.Step(60);
        var saved = (play.Kept(), play.Place);
        Assert.NotEqual(newGame, saved.Item1);

        // A held since before the bag opened, two seconds in all but less in the bag, restarts nothing.
        play.OpenTheBagHolding(play.A, 100);
        Assert.Equal(saved, (play.Kept(), play.Place));
        play.Press(play.A);
        play.Walk(play.A, 110);
        play.Step(30);
        play.AssertTheCursorPointsAt(play.Run.Byte("game.player.item"));
        Assert.Equal(saved, (play.Kept(), play.Place));

        play.Walk(play.A, 130);
        play.Step(60);
        Assert.Equal((newGame, (StartX, StartY)), (play.Kept(), play.Place));
        // The bag is gone: the hero walks, and the chest forgot it was opened, so it gives the wand again.
        play.Walk("right", 8);
        Assert.NotEqual((StartX, StartY), play.Place);
        play.Route.TakeTheWand();

        // The next power on finds no save and starts a new game, not the cave's.
        var poweredOn = new Play(Target, Build(saves: true), play.Run.Battery!);
        poweredOn.Start();
        Assert.Equal((newGame, (StartX, StartY)), (poweredOn.Kept(), poweredOn.Place));
        Assert.Equal(0, play.Run.Resets + poweredOn.Run.Resets);
        play.Run.AssertVideoSafe();
    }

    // The hero walks one pixel on each game step, the pace of the Oracle games the sample's art comes from (#4089).
    [Fact]
    public void The_hero_walks_one_pixel_a_game_step()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();
        var before = play.Walked[^1];
        play.Walk("right", 8);
        var steps = (play.Walked[^1] - before + 256) % 256;

        Assert.True(steps > 0, "The hero took no step.");
        Assert.Equal((StartX + steps, StartY), play.Place);
    }

    // A wall slides the hero into a doorway he walks at with more than half of him in front of it, which each door the
    // route passes asserts; it stops him when only half of him faces it, and a walk along two axes at once never
    // slides: the walk across the wall goes on along it (#4101).
    [Fact]
    public void A_wall_stops_the_hero_half_in_front_of_a_doorway_and_a_diagonal_walk_goes_along_it()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();
        play.Route.EnterTheCave();
        play.Route.StopBesideTheEntrysDoor();
        play.Route.WalkDownAndWestAlongTheWall();
    }

    // The overworld's villager blocks walking through her actor hit box, not a solid map tile (#4154): she stops the
    // hero from every side and stops knockback, still talks when A is pressed beside her, frees (256, 272) and moves
    // both her sprite and her blocking footprint (for the hero and pacing slimes) when her actor coordinates move, and
    // is hidden outside the overworld.
    [Fact]
    public void The_villager_blocks_walking_by_actor_collision()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();

        // Villager is visible at (256, 272) and blocks the hero from all four sides.
        Assert.Equal(2, play.SpriteTilesAt(256, 272, height: 16).Length);

        play.Route.StandAt(16, 16);
        play.Walk("down", 24);
        Assert.Equal((256, 256), play.Place);

        play.Route.StandAt(15, 16);
        play.Route.StandAt(15, 17);
        play.Walk("right", 24);
        Assert.Equal((240, 272), play.Place);

        play.Route.StandAt(15, 18);
        play.Route.StandAt(16, 18);
        play.Walk("up", 24);
        Assert.Equal((256, 288), play.Place);

        play.Route.StandAt(17, 18);
        play.Route.StandAt(17, 17);
        play.Walk("left", 24);
        Assert.Equal((272, 272), play.Place);

        // Knockback toward the villager also stops at her hit box.
        play.Run.SetByteAt(play.Run.Variables["game.player.body.stun"].Address, 6);
        play.Run.SetByteAt(play.Run.Variables["game.player.body.pushX"].Address, unchecked((byte)-4));
        play.Run.SetByteAt(play.Run.Variables["game.player.body.pushY"].Address, 0);
        play.Step(8);
        Assert.Equal((272, 272), play.Place);

        // Standing flush beside her still triggers her dialogue.
        play.Route.Talk();
        Assert.Equal(1, play.Run.Byte("game.mode"));
        play.Route.CloseTheBox();
        Assert.Equal(0, play.Run.Byte("game.mode"));

        // Moving the villager's actor coordinates frees (256, 272) (tile 10 is walkable) and moves both her sprite
        // and her blocking footprint to (224, 272).
        play.Run.SetWord("game.villager.x", 224);
        play.Run.SetWord("game.villager.y", 272);
        play.Step(4);
        Assert.Empty(play.SpriteTilesAt(256, 272, height: 16));
        Assert.Equal(2, play.SpriteTilesAt(224, 272, height: 16).Length);

        play.Route.StandAt(16, 17);
        Assert.Equal((256, 272), play.Place);
        play.Route.StandAt(15, 17);
        play.Walk("left", 24);
        Assert.Equal((240, 272), play.Place);

        // Placing the villager on row 14 directly ahead of the pacing slime makes the slime bounce off her hit box
        // without overlapping it.
        play.Route.StandAt(13, 13);
        var slimeSlot = play.FindActiveSlimeOnRow(224);
        Assert.True(slimeSlot >= 0, "The overworld's row-14 slime did not spawn in view.");
        var slimeXName = $"game.foes.slots[{slimeSlot}].__rs_union_case_0_body.x";
        var slimeSpeedName = $"game.foes.slots[{slimeSlot}].__rs_union_case_0_speed";
        var initialSpeed = play.Run.Signed(slimeSpeedName);
        Assert.NotEqual(0, initialSpeed);
        var startSlimeX = play.Run.Signed(slimeXName);
        var blockerX = initialSpeed > 0 ? startSlimeX + 24 : startSlimeX - 24;
        play.Run.SetWord("game.villager.x", blockerX);
        play.Run.SetWord("game.villager.y", 224);

        var bounced = false;
        for (var frame = 0; frame < 64; frame++)
        {
            play.Step(1);
            var sx = play.Run.Signed(slimeXName);
            Assert.False(sx < blockerX + 16 && sx + 16 > blockerX, $"Slime at x={sx} overlapped villager at x={blockerX}.");
            if (play.Run.Signed(slimeSpeedName) == -initialSpeed)
            {
                bounced = true;
                break;
            }
        }

        Assert.True(bounced, "The pacing slime did not bounce off the villager.");

        // Leaving the overworld hides the villager: move her onto a clear floor cell in the cave's entry, enter the
        // cave, and confirm she neither draws nor blocks there.
        play.Run.SetWord("game.villager.x", 80);
        play.Run.SetWord("game.villager.y", 96);
        play.Route.StandAt(20, 13);
        play.Route.EnterTheCave();
        play.Step(60);
        Assert.Empty(play.SpriteTilesAt(80, 96, height: 16));
        play.Route.StandAt(5, 6);
        Assert.Equal((80, 96), play.Place);

        Assert.Equal(0, play.Run.Resets);
        play.Run.AssertVideoSafe();
    }

    // Heart, gem and key pickups are sprites over the scene, not tiles of it (#4139): each shows as a sprite at its
    // map object's place, vanishes with its HUD count updated when touched, stays gone across room visits when marked
    // remembered (the world's heart and the hall's key), and returns on room re-entry when not (the gems).
    [Fact]
    public void The_heart_gem_and_key_pickups_show_as_sprites_and_stay_taken_when_remembered()
    {
        var play = new Play(Target, Build(saves: true));
        play.Start();

        // World heart (remembered): visible as an 8x8 sprite, heals when touched, and vanishes.
        play.Route.StandBesideTheWorldHeart();
        play.Step(4);
        var heart = play.SpriteTilesAt(100, 388, height: 16);
        Assert.True(heart.Length == 1, "The world's heart did not show as an 8x8 sprite.");
        play.Run.SetByteAt(play.Run.Variables["game.player.body.hp"].Address, 2);
        play.Route.WalkToTheWorldHeart();
        Assert.Equal(3, play.Run.Byte("game.player.body.hp"));
        Assert.Empty(play.SpriteTilesAt(100, 388, height: 16));

        // World gem (not remembered): visible as an 8x16 sprite, increments gems, and vanishes.
        play.Route.StandBesideTheWorldGem();
        play.Step(4);
        var worldGem = play.SpriteTilesAt(196, 192, height: 16);
        Assert.True(worldGem.Length == 2, "The world's west gem did not show as an 8x16 sprite.");
        Assert.NotEqual(heart[0], worldGem[0]);
        play.Route.WalkToTheWorldGem();
        Assert.Equal(1, play.Run.Byte("game.player.gems"));
        Assert.Empty(play.SpriteTilesAt(196, 192, height: 16));

        // Entry gem (not remembered): visible as the same gem sprite, increments gems, and vanishes.
        play.Route.EnterTheCaveFromTheWorldGem();
        play.Step(40);
        Assert.Equal(worldGem, play.SpriteTilesAt(68, 144, height: 16));
        play.Route.TakeTheEntryGem();
        Assert.Equal(2, play.Run.Byte("game.player.gems"));
        Assert.Empty(play.SpriteTilesAt(68, 144, height: 16));

        // West hall key (remembered): visible as a distinct 8x16 sprite, increments keys, and vanishes.
        play.Route.EnterTheHall();
        play.Route.StandBesideTheTurret();
        play.Route.StandBesideTheKey();
        play.Step(4);
        var key = play.SpriteTilesAt(36, 32, height: 16);
        Assert.True(key.Length == 2, "The west hall's key did not show as an 8x16 sprite.");
        Assert.NotEqual(worldGem, key);
        Assert.NotEqual(heart[0], key[0]);
        play.Route.TakeTheKey();
        Assert.Equal(1, play.Run.Byte("game.player.keys"));
        play.Route.StandBesideTheKey();
        play.Step(4);
        Assert.Empty(play.SpriteTilesAt(36, 32, height: 16));
        play.Route.ReturnFromTheKey();

        // Re-entering the entry brings back its unremembered gem.
        play.Route.LeaveTheHall();
        play.Route.StandAt(6, 7);
        play.Route.StandAt(6, 9);
        play.Step(40);
        Assert.Equal(worldGem, play.SpriteTilesAt(68, 144, height: 16));

        // Re-entering the west hall keeps its remembered key gone.
        play.Route.EnterTheHall();
        play.Route.StandBesideTheTurret();
        play.Route.StandBesideTheKey();
        play.Step(4);
        Assert.Empty(play.SpriteTilesAt(36, 32, height: 16));
        play.Route.WalkToTheKey();
        Assert.Equal(1, play.Run.Byte("game.player.keys"));

        // Re-entering the world keeps its remembered heart gone and brings back its unremembered gem.
        play.Route.LeaveTheHall();
        play.Route.LeaveTheCave();
        play.Route.ReturnToTheWorldHeart();
        play.Step(4);
        Assert.Empty(play.SpriteTilesAt(100, 388, height: 16));
        play.Run.SetByteAt(play.Run.Variables["game.player.body.hp"].Address, 2);
        play.Route.WalkToTheWorldHeart();
        Assert.Equal(2, play.Run.Byte("game.player.body.hp"));
        play.Route.StandBesideTheWorldGem();
        play.Step(4);
        Assert.Equal(worldGem, play.SpriteTilesAt(196, 192, height: 16));

        Assert.Equal(0, play.Run.Resets);
        play.Run.AssertVideoSafe();
    }

    // A door's room takes frames without a game step to come in, whether the game saves there or not: the store adds
    // none. The hero walks the same route in a build that stores at every door and in one that stores at none; at the
    // hall's door, the room comes in on as many frames without a step in both, from the last step up to the door to the
    // first along the entry. The window is each run's own: the two builds' code differs, and the NES's differs by a
    // frame without a step far from any door; so, after the room came in, can the frames where a late step falls,
    // while the hero, kept unhurt, blinks, and how many of them the window holds: a late frame takes no step and a
    // later one takes two, so it costs no step.
    [Fact]
    public void The_game_steps_as_often_around_a_door_whether_it_saves_there_or_not()
    {
        var saving = PlayToTheEntry(Build(saves: true));
        var notSaving = PlayToTheEntry(Build(saves: false));
        var savingDoor = saving.Walked.Count;
        var notSavingDoor = notSaving.Walked.Count;
        saving.Walk("right", 20);
        notSaving.Walk("right", 20);

        Assert.True(saving.SaveWriteCount() > 0);
        Assert.Equal(0, notSaving.SaveWriteCount());
        var around = saving.StepsAround(savingDoor);
        var aroundNotSaving = notSaving.StepsAround(notSavingDoor);
        Assert.Equal(RoomFrames(aroundNotSaving), RoomFrames(around));
    }

    // The frames without a step from the door's frame on, those the room takes to come in, once the hero walked up to
    // the door and walks again inside the window. On the way up a late step may fall on a frame too, which then takes
    // none, and costs no step unless it is the last before the door: a machine's frame ends at a fixed line, and the
    // game's step at whatever line its work ends (#4516).
    private static int RoomFrames(int[] steps)
    {
        Assert.True(steps[..Door].Sum() >= Door - 1, "The window no longer starts with the walk up to the door.");
        var room = steps.Skip(Door).TakeWhile(step => step == 0).Count();
        Assert.True(Door + room < steps.Length, "The room did not come in inside the window.");
        return room;
    }

    private TargetBuild Build(bool saves) => Builds.GetOrAdd((Target.Name, saves), _ => new(() =>
    {
        var directory = TestRepository.Directory(Sample);
        var source = File.ReadAllText(Path.Combine(directory, "src", "main.rcs"));
        Assert.All(Stores, store => Assert.Equal(1, source.Split(store.Store).Length - 1));
        return Target.Build(saves ? source : Stores.Aggregate(source, (text, store) => text.Replace(store.Store, store.Without, StringComparison.Ordinal)), directory);
    })).Value;

    // Plays from a new cartridge: the chest's wand, the open chest that stays solid and gives no message again, the wand
    // chosen in the bag, the cave, the hall, its first turret defeated (it
    // is marked remembered) and its key, and the hall's door back to the entry, where the game saves.
    private Play PlayToTheEntry(TargetBuild build)
    {
        var play = new Play(Target, build);
        play.Start();
        play.Route.TakeTheWand();
        play.Route.TouchTheChest();
        Assert.Equal(0, play.Run.Byte("game.mode"));
        play.ChangeTheItem();
        play.Route.EnterTheCave();
        play.Route.TakeTheEntryGem();
        play.Route.EnterTheHall();
        Assert.True(play.TurretInView(), "The hall's first turret is not there to defeat.");
        play.Route.DefeatTheTurret(() => !play.TurretActive());
        play.Route.TakeTheKey();
        play.Route.LeaveTheHall();
        return play;
    }

    // Plays to the entry, drinks the potion, opens the hall's lock with the key and enters the lair, where the game
    // saves at its door, stands a sword's reach from the boss once it is in, waits up to one firing cycle (64 frames)
    // to confirm the boss fires a three-shot volley, and sets its hearts to one so that a hit fells it.
    private Play PlayToTheBoss()
    {
        var play = PlayToTheEntry(Build(saves: true));
        // The bag opens once the door's room has come in.
        play.Step(60);
        play.ChangeTheItem();
        play.Route.DrinkThePotion();
        play.Route.EnterTheHallFromItsDoor();
        play.Route.EnterTheLair();
        Assert.Equal((FromHallInLairX, FromHallInLairY), play.Place);
        play.Route.ApproachTheBoss();
        for (var frame = 0; play.Run.Byte("game.boss.slots[0].live") == 0; frame++)
        {
            Assert.True(frame < 60, "The boss did not come in with the lair.");
            play.Step(1);
        }

        for (var frame = 0; frame < 64 && !play.Shots.Zip(play.Boss, (shots, live) => live == 1 && shots >= 3).Any(fired => fired); frame++)
        {
            play.Step(1);
        }

        Assert.True(
            play.Shots.Zip(play.Boss, (shots, live) => live == 1 && shots >= 3).Any(fired => fired),
            "The boss did not fire a three-shot volley while live in the lair.");

        play.Route.VerifyBossArmor();
        play.Run.SetByteAt(play.Run.Variables["game.boss.slots[0].body.hp"].Address, 1);
        return play;
    }

    // A run played with the pad, frame by frame, its hero kept unhurt but where it fights: these tests play the saves, not
    // the fights, and at a pixel a step the bats and turrets would otherwise fell him on the way. A hurt hero takes no
    // other hit, and the game counts his hurt frames down before it checks the hits.
    private sealed class Play(ITargetUnderTest target, TargetBuild build, byte[]? battery = null)
    {
        // The frames the bag's page takes to cover the room, and the room to come back: the NES's, a column of 33 a
        // frame, are the most.
        private const int BagFrames = 48;

        public ProgramRun Run { get; } = battery is null ? target.Run(build) : target.Run(build, battery);

        public EmberwickRoute Route => new(
            Run.Signed,
            Run.Byte,
            Run.Held,
            Step,
            A,
            target.Id is "sms" or "gg" ? "1" : "b");

        public (int X, int Y) Place => (Run.Signed("game.player.body.x"), Run.Signed("game.player.body.y"));

        // Writes inside the build report's Save partition, ignoring volatile work RAM when cartridge PRG-RAM is shared.
        public int SaveWriteCount() => build.SavePartition is { } save
            ? Run.BatteryWrites.Count(write => write.Place >= save.Start && write.Place < save.Start + save.Bytes)
            : Run.BatteryWrites.Count;

        // The visible 8x8 sprite tiles stacked at the given world pixel, top to bottom, accounting for the camera.
        public int[] SpriteTilesAt(int worldX, int worldY, int height = 8)
        {
            var screenX = worldX - Run.Signed("RetroSharp_Portable2D___rs_follow_Camera::x");
            var screenY = worldY - Run.Signed("RetroSharp_Portable2D___rs_follow_Camera::y");
            return Run.ShownSprites
                .Where(cell => cell.X == screenX && cell.Y >= screenY && cell.Y < screenY + height)
                .OrderBy(cell => cell.Y)
                .Select(cell => cell.Tile)
                .ToArray();
        }

        public string Kept() => string.Join(" ", EmberwickSaveTests.Kept.Select(name => $"{name}={Run.Value(name)}"));

        // Whether an enemy is active at the hall's first turret's place, once the hero stands where the camera shows it.
        public bool TurretInView()
        {
            Route.StandBesideTheTurret();
            Step(8);
            return TurretActive();
        }

        // Whether a turret, the third case of the enemies' union, stands live at the west hall's turret's place.
        public bool TurretActive() =>
            Enumerable.Range(0, 4).Any(slot =>
                Run.Byte($"game.foes.slots[{slot}].__rs_union_case_2_live") == 1
                && Run.Signed($"game.foes.slots[{slot}].__rs_union_case_2_body.x") == 32
                && Run.Signed($"game.foes.slots[{slot}].__rs_union_case_2_body.y") == 80);

        // Steps briefly until a live slime (union case 0) stands on the given world row, or returns -1.
        public int FindActiveSlimeOnRow(int worldY)
        {
            for (var wait = 0; wait < 16; wait++)
            {
                for (var slot = 0; slot < 4; slot++)
                {
                    if (Run.Byte($"game.foes.slots[{slot}].__rs_union_tag") == 0
                        && Run.Byte($"game.foes.slots[{slot}].__rs_union_case_0_live") == 1
                        && Run.Signed($"game.foes.slots[{slot}].__rs_union_case_0_body.y") == worldY)
                    {
                        return slot;
                    }
                }

                Step(1);
            }

            return -1;
        }

        // The steps the hero walked on each frame from Door before the frame named to 20 after it, which Walked holds.
        public int[] StepsAround(int frame) =>
            [.. Enumerable.Range(frame - Door, Door + 20).Select(index => (Walked[index] - Walked[index - 1] + 256) % 256)];

        // The pad's A, button 2 on the Master System and the Game Gear.
        public string A => target.Id is "sms" or "gg" ? "2" : "a";

        // Opens the bag, moves its cursor to the other item, the potion or the wand, and closes it on that one, the item
        // B then uses. The cursor, the sword, points at the item chosen, centred on its line (#4102).
        public void ChangeTheItem()
        {
            var item = Run.Byte("game.player.item");
            OpenTheBag();
            Press("down");
            AssertTheCursorPointsAt(1 - item);
            PressStart();
            Step(BagFrames);
            Assert.Equal(1 - item, Run.Byte("game.player.item"));
        }

        // Start opens the bag, its cursor beside the item B uses.
        public void OpenTheBag()
        {
            PressStart();
            Step(BagFrames);
            AssertTheCursorPointsAt(Run.Byte("game.player.item"));
        }

        // Holds button for some frames, then opens the bag with it still held, and lets it go once the bag shows.
        public void OpenTheBagHolding(string button, int before)
        {
            Run.Held.Add(button);
            Step(before);
            OpenTheBag();
            Run.Held.Remove(button);
        }

        // The sword's blade fills the middle six lines of its frame's lower half, and the font's letters the top seven of
        // their row: the blade is centred on an item's line when the cells it shows are on the item's text row, the
        // potion's 5 and the wand's 7, as the bag prints them. The sword's cells are those left of the items' column 4
        // and above the screen's twelfth row, under which the Master System's HUD shows as sprites.
        public void AssertTheCursorPointsAt(int item)
        {
            var row = item == 1 ? 7 : 5;
            var sword = Run.ShownSprites.Where(cell => cell.X < 4 * 8 && cell.Y < 12 * 8).ToList();
            Assert.NotEmpty(sword);
            Assert.All(sword, cell => Assert.Equal(row * 8, cell.Y));
        }

        // Start is Pause on the Master System.
        private void PressStart() => Press(target.Id == "sms" ? "pause" : "start");

        public void Press(string button)
        {
            Run.Held.Add(button);
            Step(2);
            Run.Held.Remove(button);
            Step(2);
        }

        // Holds a button, such as a direction, for some frames.
        public void Walk(string toward, int frames)
        {
            Run.Held.Add(toward);
            Step(frames);
            Run.Held.Remove(toward);
        }

        // Powers on and lets the game show its first room.
        public void Start() => Step(60);

        // The hero's walk counter after each frame since power-on: each game step he walks adds one.
        public List<int> Walked { get; } = [];

        // Whether the boss stood live after each frame since power-on.
        public List<int> Boss { get; } = [];

        // Active enemy shots (ShotKind.Enemy = 1) after each frame since power-on.
        public List<int> Shots { get; } = [];

        // The buttons held during each frame since power-on.
        private List<string[]> Pad { get; } = [];

        public void Step(int frames) => Step(frames, unhurt: true);

        // Steps with the hero left to the fights.
        public void Fight(int frames) => Step(frames, unhurt: false);

        // Fights until the condition holds, for at most 400 frames.
        public void FightUntil(Func<bool> condition, string failure)
        {
            for (var frame = 0; !condition(); frame++)
            {
                Assert.True(frame < 400, failure);
                Fight(1);
            }
        }

        // Whether a live bat, the second case of the enemies' union, has its hit box (Bat.HitLeft, HitTop: 3, 4, 10 by 8) over the box
        // the game hurts the hero by (StepFoes: 2, 2, 12 by 12).
        public bool BatTouchesHero() =>
            Enumerable.Range(0, 4).Any(slot =>
            {
                var bat = $"game.foes.slots[{slot}]";
                var (batX, batY) = (Run.Signed($"{bat}.__rs_union_case_1_body.x"), Run.Signed($"{bat}.__rs_union_case_1_body.y"));
                var (heroX, heroY) = Place;
                return Run.Byte($"{bat}.__rs_union_tag") == 1 && Run.Byte($"{bat}.__rs_union_case_1_live") == 1
                    && batX + 3 < heroX + 14 && heroX + 2 < batX + 13 && batY + 4 < heroY + 14 && heroY + 2 < batY + 12;
            });

        private void Step(int frames, bool unhurt)
        {
            for (var count = 0; count < frames; count++)
            {
                Pad.Add([.. Run.Held]);
                if (unhurt)
                {
                    Run.SetByteAt(Run.Variables["game.player.hurt"].Address, 2);
                }

                Run.RunFrames(Walked.Count + 1);
                Walked.Add(Run.Byte("game.player.step"));
                Boss.Add(Run.Byte("game.boss.slots[0].live"));
                Shots.Add(Enumerable.Range(0, 4).Count(slot => Run.Byte($"game.shots.slots[{slot}].kind") == 1));
            }
        }

        // Plays the frames of another run of the same build, holding its buttons, until this one has run as many frames
        // as that one had run at <paramref name="frames"/>.
        public void Replay(Play other, int frames)
        {
            while (Walked.Count < frames)
            {
                Run.Held.Clear();
                Run.Held.UnionWith(other.Pad[Walked.Count]);
                Step(1);
            }

            Run.Held.Clear();
        }
    }
}
