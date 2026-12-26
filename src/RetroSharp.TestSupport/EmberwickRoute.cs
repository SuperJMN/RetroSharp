namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A walk through validation/fixtures/emberwick-v1's overworld that every target plays alike (#3956): the hero walks up and east to
/// the hedge of bushes that closes the north-east corner (#4274) and cuts the nearest, or all of them, then through the
/// cut bush to the chest behind the hedge, which gives the wand and its message in its box, and closes the box, with
/// the overworld's bat flying at him. Each walk steers to its place, so a push back from an enemy only lengthens it.
/// </summary>
internal sealed class EmberwickRoute(Func<string, int> signed, Func<string, int> readByte, ISet<string> held, Action<int> step, string buttonA, string buttonB)
{
    private const string X = "game.player.body.x";
    private const string Y = "game.player.body.y";

    // The hero's place west of the nearest cluster, on its top row, facing it: the cluster's top-left bush is the
    // hedge's gate, whose cell borders the corner's inside above it, on the chest's row. Beside the chest, on its row.
    private const int BushRowY = 96;
    private const int BesideBushX = 464;
    private const int GateX = BesideBushX + 16;
    private const int ChestRowY = 80;
    private const int BesideChestX = 528;

    // The frames a message's box takes to show its line, and to give the map back: the NES's, a column of 33 a frame
    // each way, are the most, and beside the chest with enemies active a few blanks go to animation or overruns.
    private const int BoxFrames = 64;

    // The west hall's cell north of its turret, from which the hero swings down out of its line of fire.
    private const int TurretColumn = 2;
    private const int TurretRow = 4;

    // The lair's centre column, from which the hero throws a pot up into the armored boss.
    private const int BossColumn = 6;

    /// <summary>Walks to the bushes' top row, facing the nearest bush.</summary>
    public void ReachTheBushes() => StandAt(BesideBushX / 16, BushRowY / 16);

    /// <summary>
    /// Cuts every bush of the field (#3708), cluster by cluster from the one <see cref="ReachTheBushes"/> faces, and
    /// stands where that walk ends again: each cluster's top-left cell, and whether the hero cuts it from the east. He
    /// cuts the row he comes along, then, from each of its cells, the one below. <paramref name="changed"/> answers the
    /// cells the scene's change list holds, by authored column and row, so that a swing an enemy spoiled is made again.
    /// He comes back along <see cref="AlongRow"/>, under the chest, which a walk along the row above would touch.
    /// </summary>
    public void CutTheField(Func<IReadOnlyCollection<(int Column, int Row)>> changed)
    {
        foreach (var (column, row, fromEast) in Field)
        {
            var near = fromEast ? column + 1 : column;
            var far = fromEast ? column : column + 1;
            var toward = fromEast ? "left" : "right";
            Cut(fromEast ? column + 2 : column - 1, row, toward, near, row, changed);
            Cut(near, row, toward, far, row, changed);
            Cut(near, row, "down", near, row + 1, changed);
            Cut(far, row, "down", far, row + 1, changed);
        }

        StandAt(CornerColumn, AlongRow);
        StandAt(BesideBushX / 16, AlongRow);
        ReachTheBushes();
    }

    /// <summary>
    /// Cuts the whole field (#3708), takes the wand from the chest behind it, which adds the chest to the list, and
    /// stands at the field's corner, walks west until the camera has scrolled at least <paramref name="screenWidth"/>
    /// pixels away, and comes back to the corner: every bush and the chest stay in the list, and the camera and the
    /// <paramref name="picture"/> are as they were. The walk is long and passes the bat and the slimes, which would push
    /// the hero off it or fell him: run it on a route whose step keeps him unhurt, as it proves the scene, not the
    /// fights.
    /// </summary>
    public void CutTheFieldAndScrollAwayAndBack<T>(
        Func<IReadOnlyCollection<(int Column, int Row)>> changed,
        Func<(int X, int Y)> camera,
        Func<T> picture,
        int screenWidth)
    {
        ReachTheBushes();
        CutTheField(changed);
        TakeTheWand();
        var cut = changed().ToHashSet();
        Assert.Equal(Bushes.Count + 1, cut.Count);
        Assert.Superset(Bushes.ToHashSet(), cut);
        ReachTheCorner();
        var cutCamera = camera();
        var cutPicture = picture();
        StandAt(AwayColumn, AlongRow);
        Assert.True(cutCamera.X - camera().X >= screenWidth, $"The camera went from {cutCamera} to {camera()} only, with the field still in view.");
        ReachTheCorner();
        Assert.Equal(cutCamera, camera());
        Assert.Equal(cutPicture, picture());
        Assert.Equal(cut, changed().ToHashSet());
    }

    /// <summary>
    /// Cuts the whole field (#3708), stands at the authored cell and holds right for 60 frames (#4127): answers the steps
    /// the hero takes in them, as the game counts them, so a step that overruns its frame shows as one fewer.
    /// </summary>
    public int StepsRightThroughTheCutField(int column, int row, Func<IReadOnlyCollection<(int Column, int Row)>> changed)
    {
        ReachTheBushes();
        CutTheField(changed);
        Assert.Equal(Bushes.ToHashSet(), changed().ToHashSet());
        StandAt(BesideBushX / 16, AlongRow);
        StandAt(column, AlongRow);
        StandAt(column, row);
        var before = readByte("game.player.step");
        for (var frame = 0; frame < 60; frame++)
        {
            Hold("right");
        }

        return (readByte("game.player.step") - before) & 0xFF;
    }

    /// <summary>
    /// Walks, from inside the cut field or from west of it, to the field's north-east corner, where the camera stops at
    /// the scene's top-right edge whichever way the hero comes, so that two visits show the same picture, and waits for
    /// the picture to show the camera's last step. He goes along a row under the hedge's upper clusters, far from the
    /// cave's door, then up the last column inside the trees to row 2: at row 3 the Master System's camera stops a pixel
    /// or two below the edge, where the frames of the walk before put it (#4127).
    /// </summary>
    public void ReachTheCorner()
    {
        StandAt(CornerColumn, AlongRow);
        StandAt(CornerColumn, 2);
        step(4);
    }

    // The field's corner column, the row the walks to it and away from it go along, through the cut cluster of the
    // gate, and the column the walk away ends at, west of the screen the corner shows.
    private const int CornerColumn = 37;
    private const int AlongRow = 7;
    private const int AwayColumn = 8;

    // The field's clusters, in the order CutTheField cuts them: each top-left cell, and whether the hero cuts it from the
    // east, the side his walk from the cluster before comes from. Declared before Bushes, which reads it.
    private static readonly (int Column, int Row, bool FromEast)[] Field = [(30, 6, false), (26, 2, true), (32, 8, false), (36, 12, false)];

    /// <summary>The field's bushes, by authored column and row: four clusters of 2x2, each in columns and rows of its own.</summary>
    public static IReadOnlyList<(int Column, int Row)> Bushes { get; } =
        [.. from cluster in Field from column in new[] { cluster.Column, cluster.Column + 1 } from row in new[] { cluster.Row, cluster.Row + 1 } select (column, row)];

    // Stands at the authored cell, faces the bush toward it and swings, until the bush at the cell named is cut. The
    // bush stops him, so he turns to it over a few frames, as a game that drops a frame still reads the pad.
    private void Cut(int standColumn, int standRow, string toward, int column, int row, Func<IReadOnlyCollection<(int Column, int Row)>> changed)
    {
        for (var swing = 0; !changed().Contains((column, row)); swing++)
        {
            Assert.True(swing < 4, $"Four swings from cell ({standColumn}, {standRow}) left the bush at ({column}, {row}) uncut.");
            StandAt(standColumn, standRow);
            for (var frame = 0; frame < 4; frame++)
            {
                Hold(toward);
            }

            Strike();
        }
    }

    // Walks to the authored cell, down or up first, then across, and back to the row first whenever an enemy pushes him
    // off it. When Input.Poll lands just before a frame boundary and Update just after it, a single-pixel step takes
    // effect two frames later on a slow update. Let it settle before sending the next input.
    public void StandAt(int column, int row)
    {
        var targetX = column * 16;
        var targetY = row * 16;
        for (var frame = 0; ; frame++)
        {
            Assert.True(frame < 1600, $"Walking to cell ({column}, {row}), the hero stopped at ({signed(X)}, {signed(Y)}) scene {readByte("game.player.scene")} hp {readByte("game.player.body.hp")} mode {readByte("game.mode")}.");
            var x = signed(X);
            var y = signed(Y);
            if (y != targetY)
            {
                Move(Y, y, targetY, y > targetY ? "up" : "down");
                continue;
            }

            if (x != targetX)
            {
                Move(X, x, targetX, x > targetX ? "left" : "right");
                continue;
            }

            step(1);
            if (signed(X) == targetX && signed(Y) == targetY)
            {
                return;
            }
        }

        void Move(string axis, int position, int target, string button)
        {
            Hold(button);
            if (Math.Abs(position - target) == 1)
            {
                step(2);
                // A slow frame can skip a one-frame press. Retry out of
                // phase so repeated taps do not all miss the input poll.
                if (signed(axis) == position)
                {
                    Hold(button);
                }
            }
        }
    }

    /// <summary>Drinks the potion, the item B uses from the start, which fills the hero's hearts.</summary>
    public void DrinkThePotion()
    {
        Assert.Equal(1, readByte("game.player.potions"));
        Press(buttonB);
        Assert.Equal(0, readByte("game.player.potions"));
    }

    /// <summary>Swings the sword, and waits for the swing to end.</summary>
    public void Strike()
    {
        Press(buttonA);
        step(20);
    }

    /// <summary>Walks through the hedge into the chest, which gives the wand, and closes the box of the message it opens.</summary>
    public void TakeTheWand()
    {
        WalkBesideTheChest();
        for (var frame = 0; readByte("game.player.hasWand") == 0; frame++)
        {
            Assert.True(frame < 60, $"Beside the chest, at ({signed(X)}, {signed(Y)}), the hero took no wand.");
            Hold("right");
        }

        WaitForTheBox();
        CloseTheBox();
    }

    /// <summary>
    /// From west of the hedge, walks to the gate's bush and swings at it until it is cut, as many times as an enemy
    /// spoils the swing, then walks into its cell: a gate cut before lets him through at once. The scene draws its bushes
    /// again each time it comes back, so a walk from another room finds the gate whole.
    /// </summary>
    public void OpenTheHedge()
    {
        for (var swing = 0; ; swing++)
        {
            Assert.True(swing < 4, $"Four swings from ({signed(X)}, {signed(Y)}) left the hedge's gate uncut.");
            StandAt(BesideBushX / 16, BushRowY / 16);
            for (var frame = 0; frame < 4; frame++)
            {
                Hold("right");
            }

            if (signed(X) > BesideBushX)
            {
                StandAt(GateX / 16, BushRowY / 16);
                return;
            }

            Strike();
        }
    }

    /// <summary>From beside the chest, walks back out of the hedge through its cut gate, to where he faced the gate.</summary>
    public void LeaveTheHedge()
    {
        StandAt(GateX / 16, ChestRowY / 16);
        StandAt(GateX / 16, BushRowY / 16);
        StandAt(BesideBushX / 16, BushRowY / 16);
    }

    /// <summary>
    /// From beside the chest, out of the hedge, or from the overworld west of it, walks to the path and north up it into
    /// the cave's door, to the entry.
    /// </summary>
    public void EnterTheCave()
    {
        if (InsideTheHedge)
        {
            LeaveTheHedge();
        }

        StandAt(20, BushRowY / 16);
        PassTheDoor(20, 2, "up", 0);
    }

    /// <summary>
    /// From beside the chest, walks out of the hedge, up to the row under the cliff and west along it into the cave's
    /// mouth, which opens on grass at both sides: the side a hero brushes as he walks by (#4099).
    /// </summary>
    public void EnterTheCaveAlongTheCliff()
    {
        LeaveTheHedge();
        StandAt(22, BushRowY / 16);
        StandAt(22, 2);
        PassTheDoor(20, 2, "left", 0);
    }

    // Whether the hero stands east of the gate's column and above its row, as beside the chest: part of the corner the
    // hedge closes, the part the walks here start from.
    private bool InsideTheHedge => signed(X) >= GateX && signed(Y) < BushRowY;

    // From inside the hedge, or through its gate from west of it, walks to the chest's west side: up from the gate's cell
    // to the chest's row and east along it, back to the row whenever an enemy pushes him off it.
    private void WalkBesideTheChest()
    {
        if (!InsideTheHedge)
        {
            OpenTheHedge();
        }

        for (var frame = 0; signed(X) != BesideChestX || signed(Y) != ChestRowY; frame++)
        {
            Assert.True(frame < 1600, $"Walking to the chest, the hero stopped at ({signed(X)}, {signed(Y)}).");
            var row = signed(X) < GateX ? BushRowY : ChestRowY;
            var y = signed(Y);
            if (y != row)
            {
                Hold(y > row ? "up" : "down");
                if (Math.Abs(y - row) == 1)
                {
                    step(1);
                }
            }
            else
            {
                Hold(signed(X) > BesideChestX ? "left" : "right");
            }
        }
    }

    /// <summary>From where the cave's door puts the hero in the entry, walks west to take its near gem and back.</summary>
    public void TakeTheEntryGem()
    {
        var gems = readByte("game.player.gems");
        StandAt(4, 9);
        Assert.Equal(gems + 1, readByte("game.player.gems"));
        StandAt(6, 9);
    }

    /// <summary>From the start of the overworld, walks to two cells east of the world's heart, which puts it in view.</summary>
    public void StandBesideTheWorldHeart()
    {
        StandAt(8, 16);
        StandAt(8, 24);
    }

    /// <summary>From beside the world's heart, walks onto it.</summary>
    public void WalkToTheWorldHeart() => StandAt(6, 24);

    /// <summary>From the world's heart, walks to two cells south of the west gem, which puts it in view.</summary>
    public void StandBesideTheWorldGem()
    {
        StandAt(8, 24);
        StandAt(8, 14);
        StandAt(12, 14);
    }

    /// <summary>From beside the west gem, walks onto it.</summary>
    public void WalkToTheWorldGem() => StandAt(12, 12);

    /// <summary>From the west gem in the overworld, walks north up the path into the cave's door.</summary>
    public void EnterTheCaveFromTheWorldGem()
    {
        StandAt(12, 14);
        StandAt(20, 14);
        EnterTheCave();
    }

    /// <summary>From where the cave's door puts the hero in the overworld, walks back to two cells east of the world's heart.</summary>
    public void ReturnToTheWorldHeart()
    {
        StandAt(20, 16);
        StandBesideTheWorldHeart();
    }

    /// <summary>From where the cave's door puts the hero in the entry, walks up and west into the west hall's door.</summary>
    public void EnterTheHall()
    {
        StandAt(6, 7);
        StandAt(2, 7);
        EnterTheHallFromItsDoor();
    }

    /// <summary>From where the west hall's door puts the hero in the entry, walks west into it again.</summary>
    public void EnterTheHallFromItsDoor() => PassTheDoor(0, 7, "left", -Glide);

    /// <summary>
    /// From where the entry's door puts the hero in the west hall, walks west along row 4 (above the turret's firing
    /// line) and stops directly north of the turret at (2, 5).
    /// </summary>
    public void StandBesideTheTurret()
    {
        StandAt(15, 4);
        StandAt(TurretColumn, TurretRow);
    }

    /// <summary>
    /// From <see cref="StandBesideTheTurret"/>, swings south at the west hall's turret until it is defeated, which
    /// <paramref name="defeated"/> answers.
    /// </summary>
    public void DefeatTheTurret(Func<bool> defeated)
    {
        for (var swing = 0; !defeated(); swing++)
        {
            Assert.True(swing < 8, "Eight swings left the west hall's turret standing.");
            StandAt(TurretColumn, TurretRow);
            Hold("down");
            Strike();
        }
    }

    /// <summary>From beside the turret's place, walks north-east to two cells east of the west hall's key, putting it in view.</summary>
    public void StandBesideTheKey()
    {
        StandAt(4, 4);
        StandAt(4, 2);
    }

    /// <summary>From beside the west hall's key, walks south back to row 4.</summary>
    public void ReturnFromTheKey() => StandAt(4, 4);

    /// <summary>From beside the west hall's key, walks onto it and back beside the key.</summary>
    public void WalkToTheKey()
    {
        StandAt(2, 2);
        StandAt(4, 2);
    }

    /// <summary>From beside the turret's place, walks to the west hall's key, takes it and walks back to row 4.</summary>
    public void TakeTheKey()
    {
        var keys = readByte("game.player.keys");
        StandBesideTheKey();
        StandAt(2, 2);
        Assert.Equal(keys + 1, readByte("game.player.keys"));
        StandAt(4, 2);
        StandAt(4, 4);
    }

    /// <summary>Walks east along row 4 to the west hall's east door back to the entry.</summary>
    public void LeaveTheHall()
    {
        StandAt(15, 4);
        StandAt(15, 5);
        PassTheDoor(17, 5, "right", -Glide);
    }

    /// <summary>Faces a direction, lifts the pot in front with A, and throws it away with A.</summary>
    private void ClearPot(string direction)
    {
        for (var frame = 0; frame < 4; frame++) { Hold(direction); }
        Press(buttonA);
        step(4);
        Assert.Equal(1, readByte("game.player.carrying"));
        Press(buttonA);
        step(24);
    }

    /// <summary>
    /// From the west hall with Key #1: unlocks the vault, takes the Power Glove, clears the tutorial shortcut back to
    /// Entry, crosses Hall (lifting the secret pot to step on the floor switch and open its north gate), throws a pot
    /// across Chasm's pit to hit the orb switch and raise the bridge, takes Key #2, returns through the northeast
    /// shortcut to Entry, lifts the pot guarding the north lock, unlocks it and enters the keeper's lair.
    /// </summary>
    public void EnterTheLair()
    {
        // WestHall -> unlock Lock #1 at (11, 0) -> Vault.
        StandAt(11, 4);
        StandAt(11, 1);
        PassTheDoor(11, 0, "up", 0);

        // Vault: open GloveChest at (5, 3), close box, lift east tutorial pot at (9, 4), shortcut to Entry.
        StandAt(5, 4);
        for (var frame = 0; readByte("game.player.hasGlove") == 0; frame++)
        {
            Assert.True(frame < 60, $"Beside the glove chest at ({signed(X)}, {signed(Y)}), the hero took no glove.");
            Hold("up");
        }
        WaitForTheBox();
        CloseTheBox();
        StandAt(8, 4);
        ClearPot("right");
        PassTheDoor(11, 4, "right", 0);

        // Entry: clear NW shortcut pot at (2, 3), walk to east pot at (11, 7), enter Hall.
        step(40);
        StandAt(1, 3);
        ClearPot("right");
        StandAt(10, 3);
        StandAt(10, 7);
        ClearPot("right");
        PassTheDoor(13, 7, "right", 0);

        // Hall: walk east along row 5, lift SecretPot at (17, 7) -> reveals FloorSwitch -> step on it -> open north gate -> Chasm.
        StandAt(17, 5);
        StandAt(17, 6);
        ClearPot("down");
        StandAt(17, 7);
        step(8);
        StandAt(17, 5);
        StandAt(15, 5);
        StandAt(15, 2);
        PassTheDoor(15, 0, "up", 0);

        // Chasm: lure the north-bank bat west to (4, 7) so column 10 is clear on every target, then lift the pot at
        // (9, 8) and hurl it north from (10, 7) over the pit into OrbSwitch at (10, 4).
        StandAt(4, 7);
        step(40);
        StandAt(8, 8);
        for (var frame = 0; frame < 4; frame++) { Hold("right"); }
        Press(buttonA);
        step(4);
        Assert.Equal(1, readByte("game.player.carrying"));
        StandAt(10, 7);
        for (var frame = 0; frame < 4; frame++) { Hold("up"); }
        Press(buttonA);
        var opened = false;
        for (var wait = 0; wait < 48; wait++)
        {
            step(1);
            if (readByte("game.chasmStep") > 0) { opened = true; }
        }
        Assert.True(opened, "Throwing the pot north from (10, 7) across Chasm's pit did not activate OrbSwitch at (10, 4).");

        // Cross bridge north, collect Key #2 at (11, 2), take west shortcut back to Entry.
        StandAt(6, 7);
        StandAt(6, 3);
        StandAt(11, 3);
        StandAt(11, 2);
        Assert.Equal(1, readByte("game.player.keys"));
        StandAt(11, 3);
        StandAt(6, 3);
        PassTheDoor(0, 3, "left", 0);

        // Entry: clear NE shortcut pot at (11, 3), clear boss-lock pot at (6, 2), unlock Lock #2 at (6, 0) -> Lair!
        step(40);
        StandAt(12, 3);
        ClearPot("left");
        StandAt(6, 3);
        ClearPot("up");
        StandAt(6, 1);
        PassTheDoor(6, 0, "up", 0);
    }

    /// <summary>From where the entry's door puts the hero in the lair, stands at the arena entrance in view of the boss.</summary>
    public void ApproachTheBoss() => StandAt(BossColumn, 7);

    /// <summary>
    /// Walks within sword reach below the pacing boss and swings upward while its armor is intact: the sword must leave
    /// the boss's HP unchanged until a thrown pot shatters its guard.
    /// </summary>
    public void VerifyBossArmor()
    {
        var hpBefore = readByte("game.boss.slots[0].body.hp");
        Assert.Equal(0, readByte("game.boss.slots[0].guard"));
        StandAt(BossColumn, 4);
        for (var frame = 0; frame < 4; frame++) { Hold("up"); }
        var swung = false;
        for (var wait = 0; wait < 240; wait++)
        {
            var bx = signed("game.boss.slots[0].body.x") + 8;
            if (Math.Abs(bx - signed(X)) <= 10)
            {
                Strike();
                swung = true;
                break;
            }
            step(1);
        }
        Assert.True(swung, "The boss never paced over column 6 to test its armor.");
        Assert.Equal(hpBefore, readByte("game.boss.slots[0].body.hp"));
    }

    /// <summary>
    /// From <see cref="ApproachTheBoss"/>, lifts an arena pot, lines up under the pacing boss and hurls the pot upward
    /// to shatter its guard (and wound/fell it) until <paramref name="defeated"/> holds.
    /// </summary>
    public void StrikeTheBoss(Func<bool> defeated)
    {
        for (var attempt = 0; !defeated(); attempt++)
        {
            Assert.True(attempt < 8, "Eight pot throws left the boss standing.");
            if (readByte("game.player.carrying") == 0)
            {
                // Lift the bottom-left arena pot at (2, 7) (replenished automatically by the boss).
                StandAt(3, 7);
                for (var frame = 0; frame < 4; frame++) { Hold("left"); }
                Press(buttonA);
                step(4);
                if (readByte("game.player.carrying") == 0)
                {
                    // Wait for corner pot replenish if needed.
                    step(64);
                    continue;
                }
            }

            StandAt(BossColumn, 6);
            for (var frame = 0; frame < 4; frame++) { Hold("up"); }
            for (var wait = 0; wait < 240; wait++)
            {
                var bx = signed("game.boss.slots[0].body.x") + 8;
                var px = signed(X);
                if (Math.Abs(bx - px) <= 10)
                {
                    Press(buttonA);
                    step(36);
                    break;
                }
                step(1);
            }
        }
    }

    /// <summary>From where the west hall's door puts the hero in the entry, walks east and south into the cave's mouth.</summary>
    public void LeaveTheCave()
    {
        StandAt(6, 7);
        StandAt(6, 9);
        PassTheDoor(6, 11, "down", Glide);
    }

    /// <summary>
    /// From where a door puts the hero in the entry, walks to the column of its door to the overworld, 8 pixels west of
    /// the door's line, where only half of him faces the doorway, and holds down for as many frames as the walk in
    /// takes: the wall beside the doorway stops him there, out of it (#4101).
    /// </summary>
    public void StopBesideTheEntrysDoor()
    {
        StandAt(6, 9);
        const int off = -(Glide + 1);
        StepOff(6, 11, "down", off);
        var scene = readByte("game.player.scene");
        for (var frame = 0; frame < 60; frame++)
        {
            Hold("down");
        }

        Assert.True(readByte("game.player.scene") == scene && signed(X) == 6 * 16 + off, $"Walking down {off} pixels off the entry's door to the overworld, the hero reached ({signed(X)}, {signed(Y)}) in scene {readByte("game.player.scene")}; the wall should stop him.");
    }

    /// <summary>
    /// From <see cref="StopBesideTheEntrysDoor"/>, steps east along the wall to 2 pixels west of the door's line and
    /// walks down and west at once: the wall stops the walk down, and he walks on west along it instead of sliding into
    /// the doorway, against the walk west (#4101).
    /// </summary>
    public void WalkDownAndWestAlongTheWall()
    {
        StepOff(6, 11, "down", -2);
        held.Add("down");
        for (var frame = 0; frame < 10; frame++)
        {
            Hold("left");
        }

        held.Remove("down");
        Assert.True(signed(X) <= 88 && signed(Y) == 160, $"Walking down and west along the wall from 2 pixels west of the entry's door to the overworld, the hero reached ({signed(X)}, {signed(Y)}); he should walk west along it.");
    }

    /// <summary>
    /// Walks through the hedge to the chest's row and east against the chest for longer than the hero takes to cross a
    /// cell, checks that the chest, open or closed, stops him beside it (#4104), and waits for the box a closed chest's
    /// message opens.
    /// </summary>
    public void TouchTheChest()
    {
        WalkBesideTheChest();
        for (var frame = 0; frame < 24; frame++)
        {
            Hold("right");
        }

        Assert.True(signed(X) == BesideChestX && signed(Y) == ChestRowY, $"Walking east against the chest, the hero reached ({signed(X)}, {signed(Y)}); the chest should stop him at ({BesideChestX}, {ChestRowY}).");
        WaitForTheBox();
    }

    // How far into a door's cell, in pixels, the hero has walked on the frame before the door takes him (#4099), on the
    // axis he is least in it: three quarters of him, so he is seen walking in rather than brushing its edge.
    private const int DoorDepth = 12;

    // The most pixels off a doorway's line from which the wall beside it slides the hero into it (#4101): more than half
    // of him faces the opening.
    private const int Glide = 7;

    // Walks the hero off the line of the door at the authored cell by `off` pixels across the walk, then holds only the
    // direction toward it until he is in another scene, so that the wall beside a doorway in a wall slides him into it
    // (#4101); back toward its line whenever an enemy pushes him further off it. Checks that he had walked into the
    // doorway before it took him. The walk after it starts at once: a hero who stood where the door puts him could be
    // pushed back through it.
    private void PassTheDoor(int column, int row, string toward, int off)
    {
        StepOff(column, row, toward, off);
        var scene = readByte("game.player.scene");
        var depth = 0;
        for (var frame = 0; readByte("game.player.scene") == scene; frame++)
        {
            Assert.True(frame < 400, $"Walking {toward} to the door at cell ({column}, {row}), the hero stopped at ({signed(X)}, {signed(Y)}).");
            depth = Math.Min(16 - Math.Abs(signed(X) - column * 16), 16 - Math.Abs(signed(Y) - row * 16));
            var (place, line) = Across(column, row, toward);
            Hold(Math.Abs(place - line) <= Math.Abs(off) ? toward : Toward(place, line, toward));
        }

        Assert.True(depth >= DoorDepth, $"The door at cell ({column}, {row}) took the hero {depth} pixels into it, walking {toward}; he should walk {DoorDepth} in first.");
    }

    // Walks across the walk toward the door at the authored cell until the hero stays `off` pixels off its line through a
    // frame with no button held: a game step may still play the button of the frame before.
    private void StepOff(int column, int row, string toward, int off)
    {
        for (var frame = 0; ; frame++)
        {
            Assert.True(frame < 60, $"Stepping {off} pixels off the door at cell ({column}, {row}), the hero stopped at ({signed(X)}, {signed(Y)}).");
            var (place, line) = Across(column, row, toward);
            if (place != line + off)
            {
                Hold(Toward(place, line + off, toward));
                // When Input.Poll lands just before a frame boundary and Update just after it, a single-pixel step
                // takes effect on the next frame; let it settle before deciding whether another step is needed.
                if (Math.Abs(place - (line + off)) == 1) { step(1); }
                continue;
            }

            step(1);
            if (Across(column, row, toward).Place == line + off)
            {
                return;
            }
        }
    }

    // The hero's place across a walk toward the door at the authored cell, and the door's line there.
    private (int Place, int Line) Across(int column, int row, string toward) =>
        toward is "left" or "right" ? (signed(Y), row * 16) : (signed(X), column * 16);

    // The button that walks the hero across a walk from place toward target.
    private static string Toward(int place, int target, string toward) =>
        toward is "left" or "right" ? (place > target ? "up" : "down") : (place > target ? "left" : "right");

    /// <summary>Walks west from the start against the villager's sign, which talks when A is pressed there.</summary>
    public void ReachTheSign()
    {
        for (var frame = 0; frame < 24; frame++)
        {
            Hold("left");
        }
    }

    /// <summary>Presses A beside a sign or villager and waits for the message's box to show its line.</summary>
    public void Talk()
    {
        Press(buttonA);
        WaitForTheBox();
    }

    /// <summary>Waits for a message's box to show its line.</summary>
    public void WaitForTheBox() => step(BoxFrames);

    /// <summary>Closes a message's box, and waits for the map to come back under it.</summary>
    public void CloseTheBox()
    {
        Press(buttonA);
        step(BoxFrames);
    }

    /// <summary>
    /// Walks south from the chest, toward the slimes of the overworld's east, a few pixels at a time, until the screen's
    /// picture changes from one frame to the next but one while the hero stands unhurt and the camera, still since two
    /// frames before, stays: a sprite other than the hero's moves, an enemy walking in view, since nothing else moves
    /// there.
    /// </summary>
    public void WalkToAnEnemyInView<T>(Func<IEnumerable<T>> picture, Func<(int X, int Y)> camera)
    {
        for (var look = 0; ; look++)
        {
            Assert.True(look < 200, $"No enemy walked in view of the hero, at ({signed(X)}, {signed(Y)}).");
            Assert.True(readByte("game.player.body.hp") > 0, "The hero lost his hearts on the way.");
            var place = (signed(X), signed(Y));
            var stood = camera();
            step(2);
            var before = picture().ToArray();
            var still = readByte("game.player.hurt") == 0 && camera() == stood;
            step(2);
            if (still && readByte("game.player.hurt") == 0 && camera() == stood && place == (signed(X), signed(Y)) && !before.SequenceEqual(picture()))
            {
                return;
            }

            for (var frame = 0; frame < 4; frame++)
            {
                Hold("down");
            }
        }
    }

    // One frame with the button held.
    private void Hold(string button)
    {
        Assert.True(readByte("game.player.body.hp") > 0, "The hero lost his hearts on the way.");
        held.Add(button);
        step(1);
        held.Remove(button);
    }

    private void Press(string button)
    {
        held.Add(button);
        step(2);
        held.Remove(button);
        step(2);
    }
}
