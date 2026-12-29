namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;
using static MasterSystemTiledWorldTests;

[LongRunning]
public sealed class MasterSystemWorldActivationTests
{
    private const int Width = 40;
    private const int Height = 24;
    private const int DisplayEnabled = 0x40;

    // The Sega mapper's slot 2 register is mirrored in RAM at $DFFF.
    private const ushort Slot2BankMirror = 0xDFFF;

    // Locals in declaration order.
    private static readonly ushort Ready = Layout.UserLocals.Start;
    private static readonly ushort Activating = (ushort)(Layout.UserLocals.Start + 1);
    private static readonly ushort ActiveOne = (ushort)(Layout.UserLocals.Start + 2);
    private static readonly ushort ActiveTwo = (ushort)(Layout.UserLocals.Start + 3);
    private static readonly ushort Hit = (ushort)(Layout.UserLocals.Start + 4);

    private const string Program = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one/map.tmj");
        SceneAsset Two = Scene.Load("two/map.tmj");
        MusicAsset Long = Music.Asset("long.vgm");

        void Main()
        {
            bool ready = false;
            bool activating = false;
            bool activeOne = false;
            bool activeTwo = false;
            u8 hit = 0;
            i16 cameraX = 0;
            u16 ticks = 0;
            Video.Init();
            Audio.Init();
            Music.Play(Long);
            Camera.Init(40, 0, 24);
            Scene.BeginActivate(One);
            while (true)
            {
                Video.WaitVBlank();
                Audio.Update();
                ticks += 1;
                if (ticks == 100)
                {
                    Scene.BeginActivate(Two);
                    cameraX = 0;
                }

                ready = Scene.AdvanceActivation();
                activating = Scene.IsActivating();
                activeOne = Scene.IsActive(One);
                activeTwo = Scene.IsActive(Two);
                Camera.SetPosition(cameraX, 0);
                Camera.Apply();
                if (ready)
                {
                    cameraX += 1;
                    hit = Scene.AabbTiles(8, 0, 8, 8, 1);
                }
            }
        }
        """;

    [Fact]
    public void Activating_a_second_world_copies_its_view_and_switches_camera_and_collision_while_music_plays()
    {
        // World one: red and solid blue tiles on the diagonals. World two: green and solid yellow
        // tiles in bands three columns wide. Column 1 of row 0 is solid only in world one.
        var directory = TempDirectory();
        var one = WriteWorld(directory, "one", Red, Blue, (x, y) => 1 + ((x + y) % 2));
        var two = WriteWorld(directory, "two", Green, Yellow, (x, y) => 1 + (((x / 3) + y) % 2));
        File.WriteAllBytes(Path.Combine(directory, "long.sms.vgm"), MasterSystemBankedDataTests.MusicVgm());

        var compiled = Compile(directory);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        var firstActive = -1;
        var secondActive = -1;
        var displayWasOn = false;
        var activations = new List<int>();
        var activatingBefore = false;
        for (var frame = 0; frame < 220; frame++)
        {
            machine.RunFrame();
            var displayOn = (machine.VdpRegister(1) & DisplayEnabled) != 0;

            // VRAM written on a visible line only while the display is off.
            if (displayOn && displayWasOn)
            {
                Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                    MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                    $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline} with the display on"));
            }

            displayWasOn = displayOn;
            var activating = machine.Peek(Activating) == 1;
            if (activating && !activatingBefore)
            {
                activations.Add(0);
            }

            if (activating)
            {
                activations[^1]++;
            }

            // The music changes tone every frame, the activation's frames included.
            if (activations.Count != 0)
            {
                Assert.True(machine.LastFramePsgWrites.Count != 0, $"frame {frame}: the music was not served");
            }

            activatingBefore = activating;
            if (machine.Peek(ActiveOne) == 1 && firstActive < 0)
            {
                firstActive = frame;
            }

            if (machine.Peek(ActiveTwo) == 1 && secondActive < 0)
            {
                secondActive = frame;
            }

            var active = machine.Peek(ActiveTwo) == 1 ? two : machine.Peek(ActiveOne) == 1 ? one : null;
            if (active is null || machine.Peek(Activating) == 1)
            {
                Assert.False(displayOn, $"frame {frame}: the display is on before a scene is ready");
                continue;
            }

            Assert.True(displayOn, $"frame {frame}: the display stays off after the activation");
            Assert.Equal(1, machine.Peek(Ready));
            Assert.Equal(0, machine.Peek(ActiveOne) & machine.Peek(ActiveTwo));
            // The program does not declare Scene.RepeatHorizontally, so past its last column a world shows the blank tile (#3900).
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => x >= Width ? 0 : active.World.TileAt(x, y % Height), $"frame {frame}");
            AssertColors(machine, active, $"frame {frame}");
            Assert.Equal(active == one ? 1 : 0, machine.Peek(Hit));
        }

        // Each activation takes a few frames: patterns, the name table in 1 KiB steps, colors,
        // then the commit.
        Assert.True(firstActive >= 0 && secondActive > firstActive, $"scene one active from frame {firstActive}, scene two from {secondActive}");
        Assert.Equal(2, activations.Count);
        Assert.All(activations, frames => Assert.InRange(frames, 1, 5));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Worlds_activate_without_a_camera_through_advance_statements()
    {
        // No camera: each world's band is drawn from row 0, and AdvanceActivation runs as a
        // statement whose answer the program ignores.
        var directory = TempDirectory();
        var one = WriteWorld(directory, "one", Red, Blue, (x, y) => 1 + ((x + y) % 2));
        var two = WriteWorld(directory, "two", Green, Yellow, (x, y) => 1 + (((x / 3) + y) % 2));
        var machine = new MasterSystemTestMachine(MasterSystemRomCompiler.CompileSource(
            """
            import RetroSharp.Portable2D;

            SceneAsset One = Scene.Load("one/map.tmj");
            SceneAsset Two = Scene.Load("two/map.tmj");

            void Main()
            {
                bool activeOne = false;
                bool activeTwo = false;
                u8 ticks = 0;
                Video.Init();
                Scene.BeginActivate(One);
                while (true)
                {
                    Video.WaitVBlank();
                    ticks += 1;
                    if (ticks == 60)
                    {
                        Scene.BeginActivate(Two);
                    }

                    Scene.AdvanceActivation();
                    activeOne = Scene.IsActive(One);
                    activeTwo = Scene.IsActive(Two);
                }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        machine.RunFrames(40);
        Assert.Equal(1, machine.Peek(Layout.UserLocals.Start));
        AssertBand(machine, one, "scene one");
        AssertColors(machine, one, "frame 40");

        machine.RunFrames(40);
        Assert.Equal(0, machine.Peek(Layout.UserLocals.Start));
        Assert.Equal(1, machine.Peek((ushort)(Layout.UserLocals.Start + 1)));
        AssertBand(machine, two, "scene two");
        AssertColors(machine, two, "frame 80");
        Assert.Equal(0, machine.ResetCount);
    }

    private const string SingleWorldProgram = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one/map.tmj");

        void Main()
        {
            bool active = false;
            bool ready = false;
            Video.Init();
            while (true)
            {
                Video.WaitVBlank();
                active = Scene.IsActive(One);
                ready = Scene.AdvanceActivation();
            }
        }
        """;

    [Fact]
    public void A_single_world_asset_starts_active()
    {
        var directory = TempDirectory();
        var one = WriteWorld(directory, "one", Red, Blue, (x, y) => 1 + ((x + y) % 2));
        var machine = new MasterSystemTestMachine(MasterSystemRomCompiler.CompileSource(
            SingleWorldProgram,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        machine.RunFrames(12);

        Assert.Equal(1, machine.Peek(Layout.UserLocals.Start));
        Assert.Equal(1, machine.Peek((ushort)(Layout.UserLocals.Start + 1)));
        Assert.NotEqual(0, machine.VdpRegister(1) & DisplayEnabled);
        AssertBand(machine, one, "the startup scene");
        AssertColors(machine, one, "frame 12");
    }

    // The startup activation runs before boot jumps to the program start and restores the flow bank
    // on its way out, while cleared RAM still records bank 0. Boot reaches the program start, which
    // can move into the first code bank, with that bank mapped and recorded (#1718).
    [Fact]
    public void A_startup_activation_leaves_the_first_code_bank_mapped_at_the_program_start()
    {
        var directory = TempDirectory();
        WriteWorld(directory, "one", Red, Blue, (x, y) => 1 + ((x + y) % 2));
        var build = MasterSystemBankCrossing.Compile(SingleWorldProgram, directory);
        MasterSystemBankCrossing.AssertMainInCodeBank(build);
        var machine = new MasterSystemTestMachine(build.Rom);

        var programStart = build.CodeMap!.Labels["program_start"];
        // The machine's own breakpoints and watchpoints also stop a run, so resume until boot jumps.
        for (var attempt = 0; attempt < 64 && machine.Registers.PC != programStart; attempt++)
        {
            machine.RunUntilCondition($"PC == 0x{programStart:X4}");
        }

        Assert.Equal(programStart, machine.Registers.PC);
        Assert.Equal(build.CodeMap.FirstCodeBank!.Value, machine.Peek(Slot2BankMirror));
        Assert.Equal(build.CodeMap.FirstCodeBank!.Value, machine.Peek(Layout.ProgramBank.Current));
    }

    // Scene.Aabb asks every activatable world for the flags, not only the one that starts: a solid
    // tile only world two has hits once that world is active, and misses in world one.
    [Fact]
    public void World_aabb_hits_a_flag_only_the_second_activated_world_has()
    {
        var directory = TempDirectory();
        WriteWorld(directory, "one", Red, Blue, (_, _) => 1);
        WriteWorld(directory, "two", Green, Yellow, (_, _) => 2);
        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;

            SceneAsset One = Scene.Load("one/map.tmj");
            SceneAsset Two = Scene.Load("two/map.tmj");

            void Main()
            {
                u8 phase = 0;
                bool oneHit = true;
                i16 oneTop = 0;
                bool twoHit = false;
                i16 twoTop = 0;
                Video.Init();
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                oneHit = Scene.AabbTiles(0, 9, 8, 4, 1);
                oneTop = Scene.AabbHitTop(0, 9, 8, 4, 1);
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                twoHit = Scene.AabbTiles(0, 9, 8, 4, 1);
                twoTop = Scene.AabbHitTop(0, 9, 8, 4, 1);
                phase = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = result.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var machine = new MasterSystemTestMachine(result.Rom);
        for (var frame = 0; frame < 120 && machine.Peek(variables["phase"]) != 1; frame++)
        {
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(variables["phase"]));
        Assert.Equal(0, machine.Peek(variables["oneHit"]));
        Assert.Equal(0xFFFF, Word(machine, variables["oneTop"]));
        Assert.Equal(1, machine.Peek(variables["twoHit"]));
        Assert.Equal(8, Word(machine, variables["twoTop"]));
        Assert.Equal(0, machine.ResetCount);
    }

    private static int Word(MasterSystemTestMachine machine, ushort address) =>
        machine.Peek(address) | machine.Peek((ushort)(address + 1)) << 8;

    // A wide world and one taller than the screen take turns, three times each, on the Master System and the Game
    // Gear (#2271). Each is the smaller of the two on one axis and scrolls on both, so after each switch the camera
    // follows a spot from the top left corner to the far one, streaming the active world's columns and rows up to its
    // edges. There the screen shows the active world round the spot, and the boxes read the active world's tiles and
    // size: a box on the spot hits, and a box on the other world's far spot, past the active world's edge, finds
    // nothing, and the background colors are the active world's own, also after the second world's activation on the
    // Game Gear (#2322).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_wide_and_a_tall_world_switch_with_the_camera_on_the_spot_and_the_boxes_and_colors_in_the_active_world(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = TempDirectory();
        var wide = WriteWorld(directory, "wide", Red, Blue, (x, y) => 1 + ((x + y) % 2), width: 96, height: 30, profile: profile);
        var tall = WriteWorld(directory, "tall", Green, Yellow, (x, y) => 1 + (((x / 3) + y) % 2), width: 40, height: 40, profile: profile);
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            ScriptedGame.Cycle(
                """
                SceneAsset Wide = Scene.Load("wide/map.tmj");
                SceneAsset Tall = Scene.Load("tall/map.tmj");
                struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
                """,
                "Spot spot; u8 shown; bool onSpot; bool pastEdge; i16 farX; i16 farY;",
                "farX = 696; farY = 192; spot.x = 16; spot.y = 16; Scene.Activate(Wide); Camera.Follow(spot);",
                "if (spot.x < farX || spot.y < farY) { if (spot.x < farX) { spot.x += 4; } if (spot.y < farY) { spot.y += 4; } return; }",
                ScriptedGame.Wait(200),
                """
                onSpot = Scene.AabbTiles(spot.x, spot.y, 8, 8, 1);
                if (Scene.IsActive(Wide)) { pastEdge = Scene.AabbTiles(296, 296, 8, 8, 1); }
                else { pastEdge = Scene.AabbTiles(696, 192, 8, 8, 1); }
                shown += 1;
                """,
                ScriptedGame.Wait(20),
                """
                spot.x = 16;
                spot.y = 16;
                if (Scene.IsActive(Wide)) { farX = 296; farY = 296; Scene.Activate(Tall); }
                else { farX = 696; farY = 192; Scene.Activate(Wide); }
                """),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var screen = profile.Capabilities.ScreenPixels;
        Assert.False(
            wide.BackgroundColors.SequenceEqual(tall.BackgroundColors),
            "the two scenes share their background colors, so the test no longer sees an activation load the second scene's palette (#2322)");
        var shown = 0;
        for (var frame = 0; frame < 3000 && shown < 6; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                displayOnAtStart && MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline} with the display on"));
            if (machine.Peek(variables["game.shown"]) == shown)
            {
                continue;
            }

            shown++;
            var active = shown % 2 == 1 ? wide : tall;
            var context = $"switch {shown} ({(active == wide ? "wide" : "tall")}), frame {frame}";
            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, active.World.TileAt, context);
            AssertColors(machine, active, context);
            var spot = (X: MasterSystemSampleObservation.SignedWord(machine, variables["game.spot.x"]), Y: MasterSystemSampleObservation.SignedWord(machine, variables["game.spot.y"]));
            Assert.True(
                spot.X - camera.X >= 0 && spot.X - camera.X <= screen.Width - 8 && spot.Y - camera.Y >= 0 && spot.Y - camera.Y <= screen.Height - 8,
                $"{context}: the spot ({spot.X}, {spot.Y}) lies off the screen of camera ({camera.X}, {camera.Y})");
            Assert.True(machine.Peek(variables["game.onSpot"]) == 1, $"{context}: a box on the spot found no solid tile");
            Assert.True(machine.Peek(variables["game.pastEdge"]) == 0, $"{context}: a box past the active scene's edge found a solid tile");
        }

        Assert.Equal(6, shown);
        Assert.Equal(0, machine.ResetCount);
    }

    // The name table holds every world from one row, so worlds that start at different rows are refused, naming them.
    [Theory]
    [InlineData(false, "sms")]
    [InlineData(true, "gg")]
    public void Worlds_that_start_at_different_rows_fail_with_a_diagnostic_naming_them(bool gameGear, string target)
    {
        var directory = TempDirectory();
        WriteWorld(directory, "one", Red, Blue, (x, y) => 1);
        WriteWorld(directory, "two", Green, Yellow, (x, y) => 1, streamY: 2);
        File.WriteAllBytes(Path.Combine(directory, "long.sms.vgm"), MasterSystemBankedDataTests.MusicVgm());

        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var exception = DiagnosticAssert.ThrowsAt(() => Compile(directory, profile), DiagnosticCodes.SdkOperationTarget, """Scene.Load("two/map.tmj")""");

        Assert.Contains($"Target '{target}'", exception.Message);
        Assert.Contains("'One' starts at row 0, but 'Two' at row 2", exception.Message, StringComparison.Ordinal);
        Assert.Contains(exception.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "one", "map.tmj"));
        Assert.Contains(exception.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "two", "map.tmj"));
    }

    // Scene.SetTile redraws only worlds that fit the screen's rows, so the worlds of this program are a wide one of 14
    // rows and a narrow one of 18, both no taller than the Game Gear's screen. The world bound of a change reads the
    // active world's size: a change just inside either world's edge is accepted and one just past it is refused,
    // where the other world would accept it. The changes put the solid tile where it already is, so the screen keeps
    // showing the world.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void World_SetTile_bounds_follow_the_active_world_across_switches(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = TempDirectory();
        var wide = WriteWorld(directory, "wide", Red, Blue, (x, y) => 1 + ((x + y) % 2), width: 96, height: 14, profile: profile, solidTileName: "wall");
        var narrow = WriteWorld(directory, "narrow", Green, Yellow, (x, y) => 1 + (((x / 3) + y) % 2), width: 40, height: 18, profile: profile, solidTileName: "wall");
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            ScriptedGame.Cycle(
                """
                SceneAsset Wide = Scene.Load("wide/map.tmj");
                SceneAsset Narrow = Scene.Load("narrow/map.tmj");
                struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
                """,
                "Spot spot; u8 shown; bool insideWidth; bool pastWidth; bool insideRows; bool pastRows;",
                "spot.x = 16; spot.y = 16; Scene.Activate(Wide); Camera.Follow(spot);",
                ScriptedGame.Wait(60),
                """
                if (Scene.IsActive(Wide))
                {
                    insideWidth = Scene.SetTile(760, 0, "wall");
                    pastWidth = Scene.SetTile(768, 0, "wall");
                    insideRows = Scene.SetTile(16, 104, "wall");
                    pastRows = Scene.SetTile(16, 112, "wall");
                }
                else
                {
                    insideWidth = Scene.SetTile(312, 0, "wall");
                    pastWidth = Scene.SetTile(320, 0, "wall");
                    insideRows = Scene.SetTile(0, 136, "wall");
                    pastRows = Scene.SetTile(0, 144, "wall");
                }

                shown += 1;
                """,
                ScriptedGame.Wait(20),
                "if (Scene.IsActive(Wide)) { Scene.Activate(Narrow); } else { Scene.Activate(Wide); }"),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var shown = 0;
        for (var frame = 0; frame < 3000 && shown < 6; frame++)
        {
            machine.RunFrame();
            if (machine.Peek(variables["game.shown"]) == shown)
            {
                continue;
            }

            shown++;
            var context = $"switch {shown} ({(shown % 2 == 1 ? "wide" : "narrow")}), frame {frame}";
            Assert.True(machine.Peek(variables["game.insideWidth"]) == 1, $"{context}: a change inside the active scene's width was refused");
            Assert.True(machine.Peek(variables["game.pastWidth"]) == 0, $"{context}: a change past the active scene's width was accepted");
            Assert.True(machine.Peek(variables["game.insideRows"]) == 1, $"{context}: a change inside the active scene's rows was refused");
            Assert.True(machine.Peek(variables["game.pastRows"]) == 0, $"{context}: a change past the active scene's rows was accepted");
        }

        Assert.Equal(6, shown);
        Assert.Equal(0, machine.ResetCount);
    }

    // Two activated worlds, one of them 60 rows tall (#2277): Camera.Follow walks the camera from the top of the
    // active one to its bottom limit and back, the screen shows the world under the camera on every frame, and no VRAM
    // write reaches the picture. The game's own Camera.VerticalScrollMax() over them keeps its byte and its error.
    // The other world is as tall (the constant limit) or shorter (the limit read from the active world's size).
    [Theory]
    [InlineData(false, 30)]
    [InlineData(true, 60)]
    public void A_camera_following_a_target_walks_an_activated_60_row_world_from_top_to_bottom(bool gameGear, int otherRows)
    {
        const int rows = 60;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var visibleRows = profile.Capabilities.ScreenTiles.Height;
        var directory = TempDirectory();
        WriteWorld(directory, "plain", Red, Blue, (x, y) => 1, width: 40, height: otherRows, profile: profile);
        var tall = WriteWorld(directory, "tall", Green, Yellow, (x, y) => 1 + ((x + y) % 2), width: 40, height: rows, profile: profile);
        var source = ScriptedGame.Source(
            """
            SceneAsset Plain = Scene.Load("plain/map.tmj");
            SceneAsset Tall = Scene.Load("tall/map.tmj");
            struct Walker : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
            """,
            "Walker walker; u8 phase; i16 bottomY; i16 topY;",
            "Scene.Activate(Plain); walker.x = 80; walker.y = 100; Camera.Follow(walker);",
            "Scene.Activate(Tall);",
            "phase = 1; if (walker.y < 479) { walker.y += 2; return; }",
            ScriptedGame.Wait(60),
            "bottomY = Camera.Y(); phase = 2;",
            "if (walker.y > 0) { walker.y -= 2; return; }",
            ScriptedGame.Wait(60),
            "topY = Camera.Y(); phase = 3;");
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = MasterSystemSampleObservation.Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var lowest = 0;
        var checkedFrames = 0;
        for (var frame = 0; frame < 3000 && machine.Peek(variables["game.phase"]) != 3; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                displayOnAtStart && MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline} with the display on"));
            if (machine.Peek(variables["game.phase"]) is 1 or 2 && machine.DisplayEnabled)
            {
                var camera = MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, tall.World.TileAt, $"frame {frame}");
                lowest = Math.Max(lowest, camera.Y);
                checkedFrames++;
            }
        }

        Assert.Equal(3, machine.Peek(variables["game.phase"]));
        Assert.Equal((rows - visibleRows) * 8, MasterSystemSampleObservation.SignedWord(machine, variables["game.bottomY"]));
        Assert.Equal((rows - visibleRows) * 8, lowest);
        Assert.Equal(0, MasterSystemSampleObservation.SignedWord(machine, variables["game.topY"]));
        Assert.True(checkedFrames > 400, $"the screen was checked on {checkedFrames} frames of the walk");
        Assert.Equal(0, machine.ResetCount);

        var ownQuery = DiagnosticAssert.ThrowsAt(
            () => MasterSystemRomCompiler.CompileSource(
                source.Replace("phase = 3;", "phase = 3; i16 limit = Camera.VerticalScrollMax();"),
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile),
            DiagnosticCodes.SdkOperationTarget,
            "Camera.VerticalScrollMax()");
        Assert.StartsWith("Camera.VerticalScrollMax() would be", ownQuery.Message, StringComparison.Ordinal);
        Assert.Contains("exceeds its 8-bit result; use a scene", ownQuery.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Advancing_an_activation_without_world_assets_fails_with_a_diagnostic()
    {
        var exception = Assert.Throws<CompilerDiagnosticException>(() => MasterSystemRomCompiler.CompileSource(
            "import RetroSharp.Portable2D;\nvoid Main()\n{\nVideo.Init();\nbool ready = Scene.AdvanceActivation();\nwhile (true) { Video.WaitVBlank(); }\n}\n",
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        Assert.Contains("Scene.AdvanceActivation", exception.Message, StringComparison.Ordinal);
        Assert.Contains("only over SceneAsset scenes", exception.Message, StringComparison.Ordinal);
    }

    // A world without a camera: its first 32 columns from name table row 0.
    private static void AssertBand(MasterSystemTestMachine machine, MasterSystemTiledWorld world, string context)
    {
        var nameTable = machine.Vram(0x3800, 32 * Height * 2);
        for (var row = 0; row < Height; row++)
        {
            for (var column = 0; column < 32; column++)
            {
                var entry = ((row * 32) + column) * 2;
                Assert.True(
                    nameTable[entry] == world.World.TileAt(column, row) && nameTable[entry + 1] == 0,
                    $"{context}: name table ({column}, {row}) holds {nameTable[entry]}, the scene tile is {world.World.TileAt(column, row)}");
            }
        }
    }

    // The scene's background colors in the CRAM: a byte a color on the Master System, a little-endian word on the Game Gear.
    private static void AssertColors(MasterSystemTestMachine machine, MasterSystemTiledWorld world, string context)
    {
        var gameGear = machine.GameGear;
        var bytes = gameGear ? 2 : 1;
        var cram = machine.Cram(0, 16 * bytes);
        for (var entry = 0; entry < world.BackgroundColors.Count; entry++)
        {
            var shown = gameGear ? cram[entry * 2] | (cram[(entry * 2) + 1] << 8) : cram[entry];
            if (world.BackgroundColors[entry] is { } color)
            {
                Assert.True(color == shown, $"{context}: CRAM entry {entry} is {shown:X}, the scene's color is {color:X}");
            }
        }
    }

    // A world of its own tiles: tile 1 one color, tile 2 (solid) the other.
    private static MasterSystemTiledWorld WriteWorld(
        string directory,
        string name,
        (byte R, byte G, byte B) first,
        (byte R, byte G, byte B) second,
        Func<int, int, int> gid,
        int width = Width,
        int height = Height,
        int streamY = 0,
        MasterSystemProfile? profile = null,
        string? solidTileName = null)
    {
        var world = Path.Combine(directory, name);
        Directory.CreateDirectory(world);
        TestPng.Write(Path.Combine(world, "tiles.png"), 16, 8, (x, _) => x < 8 ? first : second);
        WriteMap(
            Path.Combine(world, "map.tmj"),
            width,
            height,
            Enumerable.Range(0, width * height).Select(cell => gid(cell % width, cell / width)).ToArray(),
            backgroundColor: null,
            streamY: streamY,
            solidTileName: solidTileName);
        return MasterSystemTiledWorldImporter.Import(profile ?? MasterSystemProfile.MasterSystem, Path.Combine(world, "map.tmj"));
    }

    // The follow sets the camera up for the scene Start activates before Camera.Follow, here the wider of two and not the
    // first declared, as the Master System and Game Gear camera takes the widest scene's width.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_follow_after_activating_the_wider_scene_first_compiles(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = TempDirectory();
        WriteWorld(directory, "narrow", Red, Blue, (x, y) => 1 + ((x + y) % 2), width: 64, height: 24, profile: profile);
        WriteWorld(directory, "wide", Green, Yellow, (x, y) => 1 + ((x + y) % 2), width: 96, height: 24, profile: profile);

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            ScriptedGame.Source(
                """
                SceneAsset Narrow = Scene.Load("narrow/map.tmj");
                SceneAsset Wide = Scene.Load("wide/map.tmj");
                struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
                """,
                "Spot spot;",
                "Scene.Activate(Wide); spot.x = 80; spot.y = 80; Camera.Follow(spot);",
                "spot.x += 1; " + ScriptedGame.Wait(120),
                "Scene.Activate(Narrow);"),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

        Assert.NotEmpty(compiled.Rom);
    }

    private const string TriggersDirectory = "samples/tiled-triggers";

    // world_show turns the display on at the next frame interrupt wherever in the frame it is called (#1507):
    // the follow calls it after a frame's camera apply, but a call after work that runs into the picture still
    // waits. Each trial calls it from Update after a longer spin.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_display_comes_on_between_pictures_wherever_in_the_frame_the_world_is_shown(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            ScriptedGame.Source(
                """
                SceneAsset RoomA = Scene.Load("../shared/tiled-triggers/room-a.tmj");
                SceneAsset RoomB = Scene.Load("../shared/tiled-triggers/room-b.tmj");
                struct Scout : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
                """,
                "Scout scout; u8 trial; u8 done;",
                "scout.x = 256; scout.y = 64; Scene.Activate(RoomA); Camera.Follow(scout);",
                """
                if (trial < 16)
                {
                    for (u8 spin = 0; spin < trial; spin++) { for (u8 k = 0; k < 60; k++) { } }
                    portable2d_world_show();
                    trial += 1;
                    return;
                }
                done = 1;
                """),
            TestRepository.Path(TriggersDirectory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var done = MasterSystemSampleObservation.Variables(compiled)["game.done"];
        var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear);
        var displayOnWrites = new List<Zafiro.MasterSystem.Debug.Core.BusAccess>();
        for (var frame = 0; frame < 1_200 && machine.Peek(done) == 0; frame++)
        {
            // Boot turns the display on before any world, where it reaches that point of the frame.
            var booted = machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0 || machine.Peek(compiled.RamAddress("world activation.ActiveWorld")) != 0;
            machine.RunFrame();
            if (!booted)
            {
                continue;
            }

            displayOnWrites.AddRange(machine.LastFrameVideoRegisterWrites.Where(write => write.Space == "vdp" && write.Address == 1 && (write.Value & DisplayEnabled) != 0));
        }

        Assert.True(machine.Peek(done) == 1, "the program never finished its trials");
        Assert.True(displayOnWrites.Count >= 16, $"the program turned the display on {displayOnWrites.Count} times, fewer than its trials, so the test does not watch them");
        var drawn = displayOnWrites.Where(write => MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline)).ToArray();
        Assert.True(drawn.Length == 0,
            $"the display came on during line(s) {string.Join(", ", drawn.Select(write => write.Scanline))}, while the VDP drew the picture");
    }

    // Sixteen activated scenes pack their single-bank line tables into shared data banks, staying well below
    // the 32-bank (512 KiB) Sega mapper ceiling on both Master System and Game Gear (#4577).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sixteen_scenes_pack_under_the_sega_mapper_ceiling(bool gameGear)
    {
        const int sceneCount = 16;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = TempDirectory();
        var worlds = new MasterSystemTiledWorld[sceneCount];
        for (var i = 0; i < sceneCount; i++)
        {
            var id = i + 1;
            // Each scene has a distinct solid cell at column (id + 1), row 0, and distinct tile striping.
            var solidColumn = id + 1;
            worlds[i] = WriteWorld(
                directory,
                $"room{id}",
                Red,
                Blue,
                (x, y) => y == 0 && x == solidColumn ? 2 : (x == solidColumn + 1 ? 1 : 1 + ((x + y + id) % 2)),
                width: 40,
                height: 24,
                profile: profile);
        }

        var declarations = string.Concat(Enumerable.Range(1, sceneCount).Select(i => $"SceneAsset Room{i} = Scene.Load(\"room{i}/map.tmj\");\n"));
        var source = $$"""
            import RetroSharp.Portable2D;

            {{declarations}}
            void Main()
            {
                bool ready = false;
                u8 phase = 0;
                u8 hitTarget = 0;
                u8 hitOther = 0;
                i16 cameraX = 0;
                u16 ticks = 0;
                Video.Init();
                Camera.Init(40, 0, 24);
                Scene.BeginActivate(Room1);
                while (true)
                {
                    Video.WaitVBlank();
                    ticks += 1;
                    if (ticks == 30)
                    {
                        Scene.BeginActivate(Room8);
                        cameraX = 0;
                        phase = 1;
                    }
                    else if (ticks == 60)
                    {
                        Scene.BeginActivate(Room16);
                        cameraX = 0;
                        phase = 2;
                    }

                    ready = Scene.AdvanceActivation();
                    Camera.SetPosition(cameraX, 0);
                    Camera.Apply();
                    if (ready)
                    {
                        cameraX += 2;
                        if (phase == 0)
                        {
                            hitTarget = Scene.AabbTiles(2 * 8, 0, 8, 8, 1);
                            hitOther = Scene.AabbTiles(3 * 8, 0, 8, 8, 1);
                        }
                        else if (phase == 1)
                        {
                            hitTarget = Scene.AabbTiles(9 * 8, 0, 8, 8, 1);
                            hitOther = Scene.AabbTiles(10 * 8, 0, 8, 8, 1);
                        }
                        else
                        {
                            hitTarget = Scene.AabbTiles(17 * 8, 0, 8, 8, 1);
                            hitOther = Scene.AabbTiles(18 * 8, 0, 8, 8, 1);
                        }
                    }
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

        // 16 scenes with packed tables stay well under 32 banks (<= 8 banks = 128 KiB),
        // packing all 16 scenes' data into at most 4 data banks (FirstCodeBank <= 6).
        Assert.True(
            compiled.Rom.Length <= 8 * MasterSystemRomBuilder.BankSize,
            $"16-scene ROM took {compiled.Rom.Length / MasterSystemRomBuilder.BankSize} banks ({compiled.Rom.Length} bytes), expected <= 8 banks");
        Assert.True(
            compiled.CodeMap!.FirstCodeBank <= 6,
            $"16-scene data took {compiled.CodeMap.FirstCodeBank - MasterSystemSegaMapperBanking.FirstSwitchableBank} data banks, expected <= 4");

        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        var seenPhases = new HashSet<int>();
        for (var frame = 0; frame < 90; frame++)
        {
            machine.RunFrame();
            var ready = machine.Peek(Layout.UserLocals.Start) == 1;
            if (!ready || machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0)
            {
                continue;
            }

            var activeId = machine.Peek(compiled.RamAddress("world activation.ActiveWorld"));
            var activeWorld = worlds[activeId - 1].World;
            seenPhases.Add(activeId);
            MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => x >= 40 ? 0 : activeWorld.TileAt(x, y % 24), $"frame {frame} world {activeId}");
            Assert.Equal(1, machine.Peek((ushort)(Layout.UserLocals.Start + 2)));
            Assert.Equal(0, machine.Peek((ushort)(Layout.UserLocals.Start + 3)));
        }

        Assert.Equal([1, 8, 16], seenPhases.Order());
        Assert.Equal(0, machine.ResetCount);
    }

    // Same-size scenes packed at non-zero bank offsets wrap camera row staging (EmitWrapWalker) across horizontal
    // width boundaries and answer per-scene collision queries (EmitEntryAddressToHl) using active table start/end
    // bounds in RAM (#4577).
    [Fact]
    public void Same_size_packed_worlds_wrap_camera_rows_and_collide_at_nonzero_bank_offsets()
    {
        const int width = 36;
        const int height = 30;
        var directory = TempDirectory();
        // Three same-size worlds (sizes == null): each has unique striping and a unique solid cell at row 26, col 2*id.
        var worlds = new MasterSystemTiledWorld[3];
        for (var i = 0; i < 3; i++)
        {
            var id = i + 1;
            worlds[i] = WriteWorld(
                directory,
                $"wrap{id}",
                i == 0 ? Red : i == 1 ? Green : Blue,
                Yellow,
                (x, y) => y == 26 ? (x == id * 2 ? 2 : 1) : 1 + ((x + y + id) % 2),
                width: width,
                height: height);
        }

        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset W1 = Scene.Load("wrap1/map.tmj");
            SceneAsset W2 = Scene.Load("wrap2/map.tmj");
            SceneAsset W3 = Scene.Load("wrap3/map.tmj");

            void Main()
            {
                bool ready = false;
                u8 hitOwn = 0;
                u8 hitOther = 0;
                i16 cameraX = 272;
                i16 cameraY = 0;
                u16 ticks = 0;
                Video.Init();
                Scene.RepeatHorizontally(W1);
                Scene.RepeatHorizontally(W2);
                Scene.RepeatHorizontally(W3);
                Camera.Init(36, 0, 30);
                Scene.BeginActivate(W1);
                while (true)
                {
                    Video.WaitVBlank();
                    ticks += 1;
                    if (ticks == 60)
                    {
                        Scene.BeginActivate(W2);
                        cameraX = 272;
                        cameraY = 0;
                    }
                    else if (ticks == 120)
                    {
                        Scene.BeginActivate(W3);
                        cameraX = 272;
                        cameraY = 0;
                    }

                    ready = Scene.AdvanceActivation();
                    Camera.SetPosition(cameraX, cameraY);
                    Camera.Apply();
                    if (ready)
                    {
                        // Start near right edge (x=272, width=36*8=288) and scroll both horizontally past the wrap
                        // boundary and vertically down into row 26 so EmitStageRowRoutine wraps DE across TilesEnd -> TilesStart.
                        cameraX += 2;
                        if (cameraY < 48) { cameraY += 2; }
                        if (Scene.IsActive(W1))
                        {
                            hitOwn = Scene.AabbTiles(2 * 8, 26 * 8, 8, 8, 1);
                            hitOther = Scene.AabbTiles(3 * 8, 26 * 8, 8, 8, 1);
                        }
                        else if (Scene.IsActive(W2))
                        {
                            hitOwn = Scene.AabbTiles(4 * 8, 26 * 8, 8, 8, 1);
                            hitOther = Scene.AabbTiles(5 * 8, 26 * 8, 8, 8, 1);
                        }
                        else if (Scene.IsActive(W3))
                        {
                            hitOwn = Scene.AabbTiles(6 * 8, 26 * 8, 8, 8, 1);
                            hitOther = Scene.AabbTiles(7 * 8, 26 * 8, 8, 8, 1);
                        }
                    }
                }
            }
            """;

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        // Setup precondition: all 3 worlds' column and flag tables share one data bank (FirstCodeBank == 3),
        // so at least 2 column tables and 2 flag tables must start at non-zero offsets (> $8000).
        Assert.Equal(3, compiled.CodeMap!.FirstCodeBank);

        var machine = new MasterSystemTestMachine(compiled.Rom);
        var wrappedChecks = new HashSet<int>();
        var nonZeroTableStarts = new HashSet<int>();
        for (var frame = 0; frame < 185; frame++)
        {
            machine.RunFrame();
            if (machine.Peek(Layout.UserLocals.Start) != 1 || machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0)
            {
                continue;
            }

            var activeId = machine.Peek(compiled.RamAddress("world activation.ActiveWorld"));
            var activeWorld = worlds[activeId - 1].World;
            var tilesStart = machine.Peek(compiled.RamAddress("world activation.TilesStart")) | (machine.Peek((ushort)(compiled.RamAddress("world activation.TilesStart") + 1)) << 8);
            var flagsStart = machine.Peek(compiled.RamAddress("world activation.FlagsStart")) | (machine.Peek((ushort)(compiled.RamAddress("world activation.FlagsStart") + 1)) << 8);
            if (tilesStart > MasterSystemSegaMapperBanking.WindowAddress && flagsStart > MasterSystemSegaMapperBanking.WindowAddress)
            {
                nonZeroTableStarts.Add(activeId);
            }

            var camera = MasterSystemCameraTests.AssertScreenShowsWorld(
                machine,
                compiled,
                (x, y) => activeWorld.TileAt(((x % width) + width) % width, y),
                $"frame {frame} world {activeId}");

            Assert.Equal(1, machine.Peek((ushort)(Layout.UserLocals.Start + 1)));
            Assert.Equal(0, machine.Peek((ushort)(Layout.UserLocals.Start + 2)));
            if (camera.X >= 272 && camera.Y >= 24)
            {
                wrappedChecks.Add(activeId);
            }
        }

        Assert.True(nonZeroTableStarts.Count >= 2, $"only {nonZeroTableStarts.Count} worlds had non-zero packed table starts");
        Assert.Equal([1, 2, 3], wrappedChecks.Order());
        Assert.Equal(0, machine.ResetCount);
    }

    // A mixed-size program with a single-bank world declared first and a multi-bank split world second keeps
    // consecutive bank alignment only on the split world while packing the compact world, uses the split entry width
    // for both worlds' collision probes (FlagsSplit), and scrolls/collides accurately across both (#4577).
    [Fact]
    public void Mixed_split_and_single_bank_scenes_both_scroll_and_collide_accurately()
    {
        const int hugeWidth = 600;
        const int hugeHeight = 28;
        const int compactWidth = 40;
        const int compactHeight = 24;
        var directory = TempDirectory();
        var compact = WriteWorld(directory, "compact", Green, Yellow, (x, y) => y == 1 && x == 3 ? 2 : 1, width: compactWidth, height: compactHeight);
        var huge = WriteWorld(directory, "huge", Red, Blue, (x, y) => 1 + ((x + y) % 2), width: hugeWidth, height: hugeHeight);

        var source = ScriptedGame.Source(
            """
            SceneAsset Compact = Scene.Load("compact/map.tmj");
            SceneAsset Huge = Scene.Load("huge/map.tmj");
            struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
            """,
            "Spot spot; u8 hit; u8 miss; u8 ticks;",
            "Scene.Activate(Huge); spot.x = 4320; spot.y = 64; Camera.Follow(spot);",
            "if (ticks < 20) { ticks += 1; spot.x += 2; return; }",
            "spot.x = 64; spot.y = 64; Scene.Activate(Compact);",
            "hit = Scene.AabbTiles(3 * 8, 8, 8, 8, 1); miss = Scene.AabbTiles(4 * 8, 8, 8, 8, 1); if (ticks < 40) { ticks += 1; spot.x += 2; return; }");

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        // Setup precondition: Huge's column table splits across 2 banks and its flag table splits across 2 banks
        // (4 bank-aligned banks), while Compact's column and flag tables pack into their leftover space (no extra bank:
        // FirstCodeBank == 6 instead of 8 when Compact's tables each burned a bank).
        Assert.Equal(6, compiled.CodeMap!.FirstCodeBank);

        var variables = MasterSystemSampleObservation.Variables(compiled);
        var hitAddress = variables["game.hit"];
        var missAddress = variables["game.miss"];
        var machine = new MasterSystemTestMachine(compiled.Rom);
        var sawHugeSecondBank = false;
        var sawCompact = false;
        for (var frame = 0; frame < 80; frame++)
        {
            machine.RunFrame();
            if (!machine.DisplayEnabled || machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0)
            {
                continue;
            }

            var activeId = machine.Peek(compiled.RamAddress("world activation.ActiveWorld"));
            if (activeId == 2)
            {
                var camera = MasterSystemCameraTests.AssertScreenShowsWorld(
                    machine,
                    compiled,
                    (x, y) => x >= hugeWidth ? 0 : huge.World.TileAt(x, y % hugeHeight),
                    $"frame {frame} huge");
                if (camera.X >= 520 * 8)
                {
                    sawHugeSecondBank = true;
                }
            }
            else if (activeId == 1)
            {
                MasterSystemCameraTests.AssertScreenShowsWorld(
                    machine,
                    compiled,
                    (x, y) => x >= compactWidth ? 0 : compact.World.TileAt(x, y % compactHeight),
                    $"frame {frame} compact");
                if (machine.Peek(hitAddress) == 1 && machine.Peek(missAddress) == 0)
                {
                    sawCompact = true;
                }
            }
        }

        Assert.True(sawHugeSecondBank, "camera never scrolled into the split world's second bank");
        Assert.True(sawCompact, "compact packed world never activated and collided");
        Assert.Equal(0, machine.ResetCount);
    }

    private static MasterSystemCompileResult Compile(string directory, MasterSystemProfile? profile = null) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            Program,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
}
