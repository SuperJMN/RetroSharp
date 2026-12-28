namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// A managed game over samples/tile-pieces' level that checks, on its first update, the rules of the
/// RetroSharp.Kinematics tile pieces (tile-pieces.rcs) one by one and counts every value that disagrees with
/// them, with expected values written out by hand: SpringPiece launches only a body that is not rising from
/// a spring under its feet; SpikesPiece hurts from the sides its mask names, once per cooldown, and takes a
/// tile beside the body for Left or Right, and several contacts in one tick hurt once even with no cooldown;
/// ClimbPiece starts on Up over a vine or Down over one under the feet, never while rising, climbs without
/// gravity, stops on the vine's top, lets go on a jump, off a side, on the ground and on a one-way platform
/// under the vine's foot, and Probe finds the vine by the game's kind, grabbing it within its reach of the
/// middle of a run of climbable columns one or two wide and centring the body there;
/// GravityFreeMove.AlongX and AlongY stop at Solid tiles and the world's limits, and at a one-way platform
/// only when asked to, through Scene.AabbTiles or, as SceneTiles and CameraTiles say, Camera.AabbOverlaps;
/// and KinematicBody.Step keeps a launch up to -64 and moves it four pixels a tick.
/// </summary>
/// <remarks>
/// The level, in 8-pixel tiles, is the sample's with one more vine (see <see cref="WorldDirectory"/>): ground on
/// rows 28 and 29; a solid Spikes block in columns 2..3 of row 27; a
/// Vine in columns 8..9 from row 17 to row 27 under its top tile in row 16, also a one-way platform; a one-way
/// ledge in columns 10..17 of row 16, with a short Vine in columns 14..15 standing on it from row 13 to row 15
/// under its top tile in row 12; a solid Spring block in columns 23..24 of row 27; and, only in the copy, a
/// Vine one column wide in column 20 from row 20 to row 26 under its top tile in row 19, also a one-way platform.
/// </remarks>
internal static class TilePieceRulesProgram
{
    private const string SampleDirectory = "samples/tile-pieces";

    private static readonly Lazy<string> Copy = new(WriteWorld);

    /// <summary>
    /// A copy of samples/tile-pieces' level and tileset with a Vine one column wide added in column 20, which the
    /// sample's own two-column vines do not offer.
    /// </summary>
    public static string WorldDirectory => Copy.Value;

    private static string WriteWorld()
    {
        var root = Path.Combine(Path.GetTempPath(), "retrosharp-tile-pieces-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "samples", "tile-pieces");
        var shared = Path.Combine(root, "samples", "shared", "tile-pieces");
        var maps = Path.Combine(directory, "assets", "maps");
        var tilesets = Path.Combine(directory, "assets", "tilesets");
        Directory.CreateDirectory(maps);
        Directory.CreateDirectory(tilesets);
        Directory.CreateDirectory(shared);
        var sample = Path.Combine(TestRepository.Root(), SampleDirectory);
        File.Copy(Path.Combine(sample, "assets", "tilesets", "pieces.tsj"), Path.Combine(tilesets, "pieces.tsj"));
        File.Copy(Path.Combine(TestRepository.Root(), "samples", "shared", "tile-pieces", "tiles.png"), Path.Combine(shared, "tiles.png"));
        var level = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "level.tmj")))!;
        var data = level["layers"]![0]!["data"]!.AsArray();
        var width = (int)level["width"]!;
        data[19 * width + 20] = 4;
        for (var row = 20; row <= 26; row++)
        {
            data[row * width + 20] = 3;
        }

        File.WriteAllText(Path.Combine(maps, "level.tmj"), level.ToJsonString());
        return directory;
    }

    /// <summary>The program; it sets <c>game.done</c> to 1 and counts in <c>game.failures</c>, naming the last in <c>game.lastFailure</c>.</summary>
    public const string Source = """
        import RetroSharp.Portable2D;
        import RetroSharp.Kinematics;

        SceneAsset Level = Scene.Load("assets/maps/level.tmj");

        enum TileKind { None, Vine, Spring, Spikes }

        // A body 31 tall that stands on the line y + 31, the shape of the shared Pilot, to climb with the
        // same ClimbPiece.
        struct TallBody : IClimbBody
        {
            i16 x;
            i16 y;
            bool grounded;
            i16 jumpImpulse;

            pure i16 X() => x;
            pure i16 Y() => y;
            pure i16 FootOffset() => 31;
            pure bool IsRising() => false;

            inline bool Moved(i16 toX, i16 toY, i16 dx, i16 dy)
            {
                x = toX;
                grounded = dy > 0 && toY != y + dy;
                y = toY;
                return grounded;
            }

            void Ground() { grounded = true; }
            void StartJump(i16 impulse) { jumpImpulse = impulse; }
        }

        struct RulesGame : IGame
        {
            KinematicBody body;
            KinematicRules rules;
            TileContact contact;
            SpikesPiece spikes;
            ClimbPiece climb;
            SceneTiles worldTiles;
            CameraTiles cameraTiles;
            TallBody tall;
            u8 failures;
            u8 lastFailure;
            u8 done;
            u8 mark;
            bool result;
            i16 moved;
            bool freed;
            u8 ticks;
            u8 steps;
            u8 dealt;

            void Start()
            {
                rules.acceleration = 2;
                rules.braking = 4;
                rules.friction = 2;
                rules.walkSpeed = 12;
                rules.runSpeed = 20;
                rules.jumpImpulse = 28;
                rules.heldGravity = 1;
                rules.releasedGravity = 2;
                rules.terminalSpeed = 24;
                body.x = 152;
                body.y = 208;
                Camera.Follow(body);
            }

            void Check(bool ok, u8 id)
            {
                if (!ok)
                {
                    failures += 1;
                    lastFailure = id;
                }
            }

            void Place(i16 x, i16 y, bool grounded)
            {
                body.x = x;
                body.y = y;
                body.velocityX = 0;
                body.velocityY = 0;
                body.remainderX = 0;
                body.remainderY = 0;
                body.grounded = grounded;
            }

            void Tall(i16 x, i16 y)
            {
                tall.x = x;
                tall.y = y;
                tall.grounded = false;
                tall.jumpImpulse = 0;
                climb.touching = false;
                climb.below = false;
                climb.grabbable = false;
            }

            // The step of the body, written once so its expansion is too.
            void ClimbStep(i16 axis, i16 vertical, bool jump, i16 speed, i16 maxX)
            {
                // The copy is needed: passed on as it is, a negative vertical reaches Step as if it were not.
                i16 direction = vertical;
                result = climb.Step(ref body, axis, direction, jump, speed, 28, maxX, 224, worldTiles);
            }

            // The probe and the step are written once, so their expansions are too.
            void TallProbe()
            {
                climb.Probe(tall, TileKind.Vine, 4);
            }

            void TallStep(i16 axis, i16 vertical, bool jump, i16 speed)
            {
                i16 direction = vertical;
                cameraTiles.cameraX = Camera.X();
                result = climb.Step(ref tall, axis, direction, jump, speed, 28, 304, 224, cameraTiles);
            }

            void Contact(i16 column, i16 row, TileSide side)
            {
                contact.column = column;
                contact.row = row;
                contact.side = side;
            }

            void Springs()
            {
                // Standing on the spring block: launched, ungrounded.
                Place(184, 200, true);
                Contact(23, 27, TileSide.Bottom);
                bool launched = SpringPiece.Launch(ref body, contact, 48);
                Check(launched, 1);
                Check(body.velocityY == -48 && !body.grounded, 2);

                // Falling onto it: launched at the full impulse, the remainder cleared.
                Place(184, 200, false);
                body.velocityY = 12;
                body.remainderY = 5;
                bool landing = SpringPiece.Launch(ref body, contact, 64);
                Check(landing, 3);
                Check(body.velocityY == -64 && body.remainderY == 0, 4);

                // Rising past it: nothing.
                Place(184, 200, false);
                body.velocityY = -8;
                bool rising = SpringPiece.Launch(ref body, contact, 48);
                Check(!rising && body.velocityY == -8, 5);

                // Its side: nothing.
                Place(168, 208, true);
                Contact(23, 27, TileSide.Right);
                bool side = SpringPiece.Launch(ref body, contact, 48);
                Check(!side && body.velocityY == 0 && body.grounded, 6);

                // In the bottom row of a box wider than the body, but beside the body: nothing.
                Contact(23, 27, TileSide.Bottom);
                bool beside = SpringPiece.Launch(ref body, contact, 48);
                Check(!beside && body.velocityY == 0 && body.grounded, 7);
            }

            void Spikes()
            {
                // On top of the spikes: hurt, then not again in the same tick.
                Place(16, 200, true);
                Contact(2, 27, TileSide.Bottom);
                u8 first = spikes.Touch(body, contact, TileSides.Bottom, 2, 3);
                Check(first == 2 && spikes.cooldown == 3, 20);
                u8 again = spikes.Touch(body, contact, TileSides.Bottom, 2, 3);
                Check(again == 0, 21);

                // Two steps of a three-tick cooldown: still safe; the third: hurt again.
                spikes.Step();
                spikes.Step();
                u8 cooling = spikes.Touch(body, contact, TileSides.Bottom, 2, 3);
                Check(cooling == 0 && spikes.cooldown == 1, 22);
                spikes.Step();
                u8 after = spikes.Touch(body, contact, TileSides.Bottom, 2, 3);
                Check(after == 2, 23);

                // A side the mask leaves out: nothing, and no cooldown starts.
                spikes.cooldown = 0;
                spikes.Step();
                Contact(2, 27, TileSide.Left);
                u8 left = spikes.Touch(body, contact, TileSides.Bottom, 2, 3);
                Check(left == 0 && spikes.cooldown == 0, 24);

                // In the bottom row of a wide box but wholly left of the body: Left, not Bottom.
                Place(32, 205, false);
                Contact(3, 27, TileSide.Bottom);
                u8 besideFeet = spikes.Touch(body, contact, TileSides.Bottom, 1, 3);
                Check(besideFeet == 0, 25);
                u8 besideLeft = spikes.Touch(body, contact, TileSides.Left, 1, 3);
                Check(besideLeft == 1, 26);

                // Wholly right of the body: Right.
                spikes.cooldown = 0;
                spikes.Step();
                Place(8, 205, false);
                u8 besideRight = spikes.Touch(body, contact, TileSides.Right, 1, 3);
                Check(besideRight == 1, 27);

                // A mask of every side takes Inside too.
                spikes.cooldown = 0;
                spikes.Step();
                Place(16, 200, true);
                Contact(2, 26, TileSide.Inside);
                u8 inside = spikes.Touch(body, contact, TileSides.Any, 1, 0);
                Check(inside == 1 && spikes.cooldown == 0, 28);
                spikes.Step();
                Check(spikes.cooldown == 0, 29);

                // With no cooldown, several spike tiles in one tick still hurt once, and the next tick again.
                Contact(2, 27, TileSide.Bottom);
                u8 firstTile = spikes.Touch(body, contact, TileSides.Bottom, 1, 0);
                Contact(3, 27, TileSide.Bottom);
                u8 secondTile = spikes.Touch(body, contact, TileSides.Bottom, 1, 0);
                Check(firstTile == 1 && secondTile == 0, 30);
                spikes.Step();
                u8 nextTick = spikes.Touch(body, contact, TileSides.Bottom, 1, 0);
                Check(nextTick == 1, 31);
            }

            void Climbing()
            {
                // Away from the vine: no climb.
                Place(152, 208, true);
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing, 40);

                // Up with the vine over the body: one pixel up, no gravity, no speed.
                Place(64, 208, true);
                Contact(8, 26, TileSide.Top);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 1, 304);
                Check(result && climb.climbing && body.y == 207 && body.velocityY == 0 && !body.grounded, 41);

                // The contacts last one tick: with none, it lets go.
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing && body.y == 207, 42);

                // Down needs the vine under the feet.
                Place(64, 208, true);
                Contact(8, 26, TileSide.Top);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 1, 304);
                Check(!result && !climb.climbing, 43);

                // Standing on the vine's top, Up does nothing and Down climbs down through the platform.
                Place(64, 112, true);
                Contact(8, 16, TileSide.Bottom);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing && body.y == 112, 44);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 2, 304);
                Check(result && climb.climbing && body.y == 114, 45);

                // Up out through the top: the feet stop on the top edge, standing.
                Place(64, 113, false);
                climb.climbing = true;
                Contact(8, 16, TileSide.Bottom);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 2, 304);
                Check(result && !climb.climbing && body.y == 112 && body.grounded, 46);

                // A rising body does not catch the vine.
                Place(64, 180, false);
                body.velocityY = -10;
                Contact(8, 24, TileSide.Inside);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing && body.velocityY == -10, 47);

                // A jump lets go with the jump's speed.
                Place(64, 180, false);
                climb.climbing = true;
                climb.Touch(body, contact);
                ClimbStep(1, -1, true, 1, 304);
                Check(!result && !climb.climbing && body.velocityY == -28 && body.y == 180, 48);

                // A vine wholly beside the body does not count.
                Place(80, 180, false);
                Contact(9, 24, TileSide.Left);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing, 49);

                // Climbing down onto the ground: to the tile edge first, then it lets go, standing.
                Place(64, 207, false);
                climb.climbing = true;
                Contact(8, 27, TileSide.Bottom);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 2, 304);
                Check(result && climb.climbing && body.y == 208 && !body.grounded, 50);
                Contact(8, 27, TileSide.Left);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 2, 304);
                Check(result && !climb.climbing && body.y == 208 && body.grounded, 58);

                // Down the short vine onto the one-way ledge it stands on: through the vine's tiles, to the tile
                // edge at most each tick, then onto the ledge, standing.
                Place(112, 104, false);
                climb.climbing = true;
                Contact(14, 15, TileSide.Bottom);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 3, 304);
                Check(result && climb.climbing && body.y == 107, 54);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 3, 304);
                Check(result && climb.climbing && body.y == 110, 55);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 3, 304);
                Check(result && climb.climbing && body.y == 112, 56);
                Contact(14, 14, TileSide.Inside);
                climb.Touch(body, contact);
                ClimbStep(0, 1, false, 3, 304);
                Check(result && !climb.climbing && body.y == 112 && body.grounded, 57);

                // A press of Left while climbing slides at the climbing speed and goes on after it is released,
                // not climbing up or down meanwhile.
                Place(64, 180, false);
                climb.climbing = true;
                Contact(8, 24, TileSide.Inside);
                climb.Touch(body, contact);
                ClimbStep(-1, -1, false, 3, 304);
                Check(result && climb.climbing && body.x == 61 && body.y == 180, 51);
                climb.Touch(body, contact);
                ClimbStep(0, 0, false, 3, 304);
                Check(result && climb.climbing && body.x == 58 && body.y == 180, 66);

                // The world's limit ends the slide; the body climbs again.
                Place(64, 180, false);
                climb.climbing = true;
                climb.sliding = 1;
                climb.Touch(body, contact);
                ClimbStep(0, 0, false, 3, 64);
                Check(result && climb.climbing && climb.sliding == 0 && body.x == 64, 67);
                climb.Touch(body, contact);
                ClimbStep(0, -1, false, 1, 64);
                Check(result && body.y == 179, 68);

                // The highest contact of the tick is the top.
                Contact(8, 20, TileSide.Inside);
                climb.Touch(body, contact);
                Contact(8, 18, TileSide.Top);
                climb.Touch(body, contact);
                Contact(8, 22, TileSide.Bottom);
                climb.Touch(body, contact);
                Check(climb.touching && climb.below && climb.topY == 144, 52);
                climb.climbing = false;
                ClimbStep(0, 0, false, 1, 304);
                Check(!result && !climb.touching && !climb.below, 53);
            }

            void Probing()
            {
                // On the vine: both reads find it, and Down climbs.
                Place(64, 180, false);
                climb.climbing = false;
                climb.Probe(body, TileKind.Vine, 4);
                Check(climb.touching && climb.below && climb.topY == 176 && climb.grabbable, 60);
                ClimbStep(0, 1, false, 1, 304);
                Check(result && climb.climbing, 61);

                // Standing on its top: only the read under the feet finds it.
                Place(64, 112, true);
                climb.climbing = false;
                climb.Probe(body, TileKind.Vine, 4);
                Check(climb.touching && climb.below && climb.topY == 128, 62);
                ClimbStep(0, -1, false, 1, 304);
                Check(!result && !climb.climbing, 63);

                // Away from it, or asking for another kind: nothing.
                Place(152, 208, true);
                climb.Probe(body, TileKind.Vine, 4);
                Check(!climb.touching && !climb.below, 64);
                Place(64, 180, false);
                climb.Probe(body, TileKind.Spikes, 4);
                Check(!climb.touching && !climb.below, 65);
            }

            void TallBodyClimbing()
            {
                // A body 31 tall climbs the same vine: both reads, from its middle and from its feet line.
                Tall(64, 180);
                climb.climbing = false;
                TallProbe();
                Check(climb.touching && climb.below && climb.topY == 184 && climb.grabbable && climb.centering == 0, 80);

                // Up grabs and centres it within four pixels of the vine's middle, on either side.
                Tall(60, 180);
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(result && climb.climbing && tall.x == 64 && tall.y == 179, 81);
                Tall(68, 180);
                climb.climbing = false;
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(result && tall.x == 64, 82);

                // Further off, or beside the vine, it does not.
                Tall(59, 180);
                climb.climbing = false;
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(!result && !climb.climbing && tall.x == 59, 83);
                Tall(69, 180);
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(!result && !climb.climbing, 84);

                // The reach is the caller's: three pixels off the middle is out of reach 2, and within reach 3.
                Tall(61, 180);
                climb.Probe(tall, TileKind.Vine, 2);
                TallStep(0, -1, false, 1);
                Check(!result && !climb.climbing, 89);
                Tall(61, 180);
                climb.Probe(tall, TileKind.Vine, 3);
                TallStep(0, -1, false, 1);
                Check(result && climb.climbing && tall.x == 64, 90);

                // A vine one column wide, in column 20 (pixels 160..167, middle 164): a centre anywhere on it is
                // within reach, and the grab centres the body there.
                Tall(152, 180);
                climb.climbing = false;
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(result && climb.climbing && tall.x == 156 && tall.y == 179, 91);
                Tall(159, 180);
                climb.climbing = false;
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(result && tall.x == 156, 92);
                // Its centre beside the column, on its neighbour: not on the vine, so nothing to grab.
                Tall(160, 180);
                climb.climbing = false;
                TallProbe();
                TallStep(0, -1, false, 1);
                Check(!result && !climb.climbing && tall.x == 160, 93);

                // Climbing, a press of Left slides it out of the vine without gravity, then it is free again.
                Tall(64, 180);
                climb.climbing = true;
                climb.sliding = 0;
                ticks = 0;
                freed = false;
                while (ticks < 8 && !freed)
                {
                    TallProbe();
                    TallStep(ticks == 0 ? -1 : 0, 0, false, 3);
                    freed = !result;
                    ticks += 1;
                }
                Check(freed && !climb.climbing && tall.x == 55 && tall.y == 180 && ticks == 4, 85);

                // Out through the top: its feet stop on the top tile, which holds it standing.
                Tall(64, 120);
                climb.climbing = true;
                steps = 0;
                while (steps < 20 && climb.climbing)
                {
                    TallProbe();
                    TallStep(0, -1, false, 2);
                    steps += 1;
                }
                Check(!climb.climbing && tall.y == 97 && tall.grounded, 86);

                // Down to the ground: it stands on it and lets go.
                Tall(64, 185);
                climb.climbing = true;
                steps = 0;
                while (steps < 20 && climb.climbing)
                {
                    TallProbe();
                    TallStep(0, 1, false, 2);
                    steps += 1;
                }
                Check(!climb.climbing && tall.y == 193 && tall.grounded, 87);

                // A jump lets go with the impulse.
                Tall(64, 150);
                climb.climbing = true;
                TallProbe();
                TallStep(0, 0, true, 2);
                Check(!climb.climbing && tall.jumpImpulse == 28, 88);
            }

            void Moving()
            {
                // Into the sides of the spring block: stopped beside it, and Moved takes the stop as a hit.
                Place(166, 208, true);
                moved = GravityFreeMove.AlongX(body, 3, 304, worldTiles);
                body.Moved(moved, 208, 3, 0);
                Check(body.x == 168 && body.hitRight && !body.hitLeft && !body.grounded, 70);
                Place(202, 208, true);
                moved = GravityFreeMove.AlongX(body, -3, 304, worldTiles);
                body.Moved(moved, 208, -3, 0);
                Check(body.x == 200 && body.hitLeft && !body.hitRight && !body.grounded, 76);

                // The same moves reading the tiles through the camera, in view of every target's camera.
                cameraTiles.cameraX = Camera.X();
                Place(166, 208, true);
                moved = GravityFreeMove.AlongX(body, 3, 304, cameraTiles);
                Check(moved == 168, 77);
                Place(202, 208, true);
                moved = GravityFreeMove.AlongX(body, -3, 304, cameraTiles);
                Check(moved == 200, 78);
                Place(200, 206, false);
                moved = GravityFreeMove.AlongY(body, body.x, 4, false, 224, cameraTiles);
                Check(moved == 208, 79);

                // Down through the one-way ledge: no stop, unless its top lands the body.
                Place(100, 112, true);
                moved = GravityFreeMove.AlongY(body, body.x, 4, false, 304, worldTiles);
                body.Moved(100, moved, 0, 4);
                Check(body.y == 116 && !body.grounded, 71);
                Place(100, 110, false);
                moved = GravityFreeMove.AlongY(body, body.x, 4, true, 304, worldTiles);
                body.Moved(100, moved, 0, 4);
                Check(body.y == 112 && body.grounded, 75);

                // Down onto the ground: stopped and standing.
                Place(100, 206, false);
                moved = GravityFreeMove.AlongY(body, body.x, 4, false, 224, worldTiles);
                body.Moved(100, moved, 0, 4);
                Check(body.y == 208 && body.grounded, 72);

                // The world's left limit stops it too, and Moved clears the speeds.
                Place(1, 100, false);
                body.velocityX = 9;
                body.velocityY = 9;
                moved = GravityFreeMove.AlongX(body, -3, 304, worldTiles);
                i16 movedY = GravityFreeMove.AlongY(body, moved, -2, false, 224, worldTiles);
                body.Moved(moved, movedY, -3, -2);
                Check(body.x == 0 && body.hitLeft && body.y == 98 && body.velocityX == 0 && body.velocityY == 0, 73);

                // Step keeps a launch at -64 at most and moves it four pixels a tick.
                Place(152, 100, false);
                body.velocityY = -100;
                body.Step(rules, 0, false, false, false, 304, 224);
                Check(body.y == 96 && body.velocityY == -62 && body.remainderY == 0, 74);
            }

            // Each piece's call between an odd mark and the next one, with its setup outside the span.
            void Costs()
            {
                Place(64, 180, false);
                climb.climbing = true;
                Contact(8, 24, TileSide.Inside);
                mark = 1;
                climb.Touch(body, contact);
                mark = 2;
                mark = 3;
                bool climbed = climb.Step(ref body, 0, -1, false, 1, 28, 304, 224, worldTiles);
                mark = 4;
                result = climbed;
                Place(152, 208, true);
                mark = 5;
                bool idle = climb.Step(ref body, 0, 0, false, 1, 28, 304, 224, worldTiles);
                mark = 6;
                result = idle;
                spikes.cooldown = 0;
                spikes.Step();
                Place(16, 200, true);
                Contact(2, 27, TileSide.Bottom);
                mark = 7;
                u8 hurt = spikes.Touch(body, contact, TileSides.Bottom, 1, 60);
                mark = 8;
                dealt = hurt;
                mark = 9;
                spikes.Step();
                mark = 10;
                Place(184, 200, true);
                Contact(23, 27, TileSide.Bottom);
                mark = 11;
                bool launched = SpringPiece.Launch(ref body, contact, 64);
                mark = 12;
                result = launched;
                Place(152, 208, true);
                mark = 13;
                body.Step(rules, 1, false, false, false, 304, 224);
                mark = 14;
            }

            void Update()
            {
                if (done == 0)
                {
                    Springs();
                    Spikes();
                    Climbing();
                    Probing();
                    TallBodyClimbing();
                    Moving();
                    Costs();
                    Costs();
                    done = 1;
                }
            }

            void Draw()
            {
            }
        }

        void Main()
        {
            RulesGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>The variable the program marks its cost spans in.</summary>
    public const string Mark = "game.mark";

    /// <summary>The calls the program measures, by the odd mark that opens each span.</summary>
    public static readonly IReadOnlyList<(int Mark, string Call)> Spans =
    [
        (1, "ClimbPiece.Touch"),
        (3, "ClimbPiece.Step, climbing a pixel"),
        (5, "ClimbPiece.Step, off the vine"),
        (7, "SpikesPiece.Touch, hurting"),
        (9, "SpikesPiece.Step"),
        (11, "SpringPiece.Launch, launching"),
        (13, "KinematicBody.Step, walking"),
    ];

    /// <summary>
    /// The cheapest cycles of each measured call, from the writes to <see cref="Mark"/> in the order the
    /// target made them, with the cycle of each.
    /// </summary>
    public static IReadOnlyDictionary<string, long> Costs(IReadOnlyList<(int Value, long Cycle)> markWrites) =>
        Spans.ToDictionary(
            span => span.Call,
            span =>
            {
                var cycles = markWrites.Zip(markWrites.Skip(1))
                    .Where(pair => pair.First.Value == span.Mark && pair.Second.Value == span.Mark + 1)
                    .Select(pair => pair.Second.Cycle - pair.First.Cycle)
                    .ToArray();
                Assert.True(cycles.Length == 2, $"The program measured {span.Call} {cycles.Length} times instead of twice.");
                return cycles.Min();
            });

    /// <summary>Asserts that each call costs at most its budget, in the target's own cycles, and describes them all.</summary>
    public static string AssertCostsWithin(IReadOnlyDictionary<string, long> costs, IReadOnlyDictionary<string, long> budgets)
    {
        var description = string.Join("; ", costs.Select(cost => $"{cost.Key} {cost.Value}"));
        foreach (var (call, budget) in budgets)
        {
            Assert.True(costs[call] <= budget, $"{call} took {costs[call]} cycles, over its budget of {budget} ({description}).");
        }

        return description;
    }

    /// <summary>Portable2D and Kinematics from the repository's SDK.</summary>
    public static SdkLibraryRegistry Registry(Func<string, string> repositoryDirectory) =>
        SdkLibraryRegistry.FromDirectories([repositoryDirectory("sdk/RetroSharp.Portable2D"), repositoryDirectory("sdk/RetroSharp.Kinematics")]);

    /// <summary>Asserts that the program finished and that every check held.</summary>
    public static void AssertPassed(int done, int failures, int lastFailure)
    {
        Assert.True(done == 1, $"The program never finished its checks: done {done}, failures {failures}, last {lastFailure}.");
        Assert.True(failures == 0, $"{failures} checks failed; the last was check {lastFailure}.");
    }
}
