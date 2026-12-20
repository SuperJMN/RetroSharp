namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;
using VBlank = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.VBlankScroll;

/// <summary>
/// Portable2D's Game Boy scene-activation machine emitter over the library-neutral
/// <see cref="GameBoyLoweringContext"/> seam.
/// </summary>
internal static class Portable2DGameBoyWorldActivationEmitter
{
    internal const string BeginHelperLabel = "world_activation_begin";
    internal const string AdvanceHelperLabel = "world_activation_advance";
    private const string PointerTableLabel = "world_activation_pointers";

    internal static void EmitBegin(GameBoyLoweringContext context, FunctionCall call, Portable2DGameBoyTilemapWrites? tilemapWrites)
    {
        var video = context.Video;
        if (tilemapWrites is { IsUsed: true })
        {
            tilemapWrites.EmitDiscard(); // the queued and printed cells were for the world it replaces
        }

        var mapSet = RequireMultiMap(video);
        var function = context.Functions.TryGetValue(call.Name, out var resolvedFunction)
            ? resolvedFunction
            : throw new InternalCompilerError($"Unknown Game Boy activation function '{call.Name}'.");
        var resolved = TargetIntrinsicResolver.ResolveCall(
            function,
            call,
            context.Intrinsics,
            resourceDeclarations: context.ResourceDeclarations);
        var name = resolved.CompileTimeOperands.Single().Identifier
                   ?? throw new InternalCompilerError("Game Boy Scene.BeginActivate requires a compile-time SceneAsset handle.");
        context.Builder.LoadAImmediate(ResolveMap(mapSet, name).RuntimeId);
        context.Builder.Call(BeginHelperLabel);
    }

    internal static void EmitAdvance(GameBoyLoweringContext context)
    {
        _ = RequireMultiMap(context.Video);
        context.Builder.Call(AdvanceHelperLabel);
    }

    // Camera.Follow's registration in a program that shows each world itself (#1507): from here on a
    // commit leaves the LCD off, so the camera moves with video memory open and no frame to wait for.
    // A = whether the LCD is off now for the follow's first settle to show. In a program whose boot holds
    // its one scene's LCD off (#2370) it is: a shown LCD turns off in a vertical blank, the music stops
    // sounding until the show, and from then on no frame wait shows it (EmitReleaseBootHold).
    internal static void EmitHold(GameBoyLoweringContext context, Portable2DGameBoyRam ram)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        var hardware = context.Hardware;
        var video = context.Video;

        if (!video.HoldsBootDisplay)
        {
            EmitSaveShownLcdc(context, activation);
            builder.LoadAImmediate(1);
            builder.StoreA(activation.HoldsDisplay);
            builder.XorA();
            return;
        }

        var off = builder.CreateLabel("world_hold_lcd_off");
        hardware.LoadHighRamA(0x40); // LDH A,(LCDC)
        builder.Emit(0xCB, 0x7F); // BIT 7,A
        builder.JumpRelative(0x28, off); // JR Z: the boot still holds it
        builder.StoreA(activation.SavedLcdc);
        hardware.EmitWaitForVBlankWhileShown("world_hold");
        builder.XorA();
        hardware.StoreHighRamA(0x40); // LCDC
        builder.Label(off);
        builder.XorA();
        hardware.StoreHighRamA(0x25); // NR51: SavedSoundPanning keeps the routing the show restores
        builder.LoadAImmediate(1);
        builder.StoreA(activation.HoldsDisplay);
    }

    // In a program whose boot holds the LCD off for a follow's first settle, a frame wait that finds the boot's hold
    // still unclaimed (HoldsDisplay = 2) shows the scene: a program that waits before it registers the follow, or
    // never does, shows what it draws (#2370). Jumps to shown with the LCD on, to held while the follow holds it off.
    internal static void EmitReleaseBootHold(GameBoyLoweringContext context, Portable2DGameBoyRam ram, bool publishesCameraScroll, string shown, string held)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        builder.LoadA(activation.HoldsDisplay);
        builder.CompareImmediate(2);
        builder.JumpAbsolute(0xC2, held); // JP NZ: the follow holds the LCD off
        builder.XorA();
        builder.StoreA(activation.HoldsDisplay);
        EmitShow(context, ram, publishesCameraScroll);
        builder.JumpAbsolute(shown);
    }

    // In a program whose commit holds the LCD off for its palettes (HoldsDisplayForPalettes), a frame wait that finds it
    // off writes the palettes the screen effect's source darkened after the commit and turns the LCD on, so the scene's
    // first picture shows its colors at the screen's level (#4954); a registered follow that holds the LCD off shows
    // the world itself (EmitShow). Jumps to shown with the LCD on, to held while the follow holds it off.
    internal static void EmitReleasePaletteHold(GameBoyLoweringContext context, Portable2DGameBoyRam ram, string shown, string held)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        if (context.Video.HoldsDisplay)
        {
            builder.LoadA(activation.HoldsDisplay);
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xC2, held); // JP NZ: the follow holds the LCD off
        }

        context.Video.EmitPaletteUpload();
        builder.LoadA(activation.SavedLcdc);
        context.Hardware.StoreHighRamA(0x40); // LCDC
        builder.JumpAbsolute(shown);
    }

    // Turns the LCD back on as the last commit found it. Turning the LCD on is safe at any time; only
    // turning it off needs a vertical blank. The follow walked the camera with the LCD off, where frame
    // waits return at once without writing the scroll, so a program that keeps the camera's scroll in the
    // shadow writes it now, while the LCD is still off, and the first picture shows the camera (#1566).
    internal static void EmitShow(GameBoyLoweringContext context, Portable2DGameBoyRam ram, bool publishesCameraScroll)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        var hardware = context.Hardware;
        var video = context.Video;

        if (publishesCameraScroll)
        {
            var shown = builder.CreateLabel("world_show_lcd_on");
            hardware.LoadHighRamA(0x40); // LDH A,(LCDC)
            builder.Emit(0xCB, 0x7F); // BIT 7,A
            builder.JumpRelative(0x20, shown); // JR NZ: the picture is drawn, so the next frame wait writes it
            hardware.EmitPublishScrollShadow();
            builder.Label(shown);
        }

        if (video.HoldsDisplayForPalettes)
        {
            video.EmitPaletteUpload(); // the palettes the screen effect's source darkened after the commit
        }

        builder.LoadA(activation.SavedSoundPanning);
        hardware.StoreHighRamA(0x25); // NR51: the music sounds again
        builder.LoadA(activation.SavedLcdc);
        hardware.StoreHighRamA(0x40); // LCDC
    }

    internal static void EmitDisplayFrames(GameBoyLoweringContext context)
    {
        // A = 1 while the LCD is on: with it off LY stays 0, so no frame comes to wait for.
        context.Hardware.LoadHighRamA(0x40); // LDH A,(LCDC)
        context.Builder.AndImmediate(0x80);
        context.Builder.Emit(0x07); // RLCA
    }

    internal static void EmitIsActivating(GameBoyLoweringContext context, Portable2DGameBoyRam ram)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        builder.LoadA(activation.PendingWorld);
        builder.CompareImmediate(0);
        var idle = builder.CreateLabel("world_idle");
        builder.JumpAbsolute(0xCA, idle);
        builder.LoadAImmediate(1);
        builder.Label(idle);
    }

    internal static void EmitIsActive(GameBoyLoweringContext context, Portable2DGameBoyRam ram, FunctionCall call)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        var video = context.Video;
        var mapSet = RequireMultiMap(video);
        var function = context.Functions.TryGetValue(call.Name, out var resolvedFunction)
            ? resolvedFunction
            : throw new InternalCompilerError($"Unknown Game Boy active-scene function '{call.Name}'.");
        var resolved = TargetIntrinsicResolver.ResolveCall(
            function,
            call,
            context.Intrinsics,
            resourceDeclarations: context.ResourceDeclarations);
        var name = resolved.CompileTimeOperands.Single().Identifier
                   ?? throw new InternalCompilerError("Game Boy world_is_active requires a compile-time SceneAsset handle.");
        builder.LoadA(activation.ActiveWorld);
        builder.CompareImmediate(ResolveMap(mapSet, name).RuntimeId);
        var inactive = builder.CreateLabel("world_is_active_false");
        var end = builder.CreateLabel("world_is_active_end");
        builder.JumpAbsolute(0xC2, inactive);
        builder.LoadAImmediate(1);
        builder.JumpAbsolute(end);
        builder.Label(inactive);
        builder.XorA();
        builder.Label(end);
    }

    internal static void EmitInitialize(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera)
    {
        var builder = context.Builder;
        var video = context.Video;

        if (video.MultiMap is not { } mapSet)
        {
            if (video.HoldsBootDisplay)
            {
                builder.LoadAImmediate(2); // the boot holds the LCD off, for a follow or a frame wait to claim
                builder.StoreA(ram.WorldActivation.Required().HoldsDisplay);
            }

            return;
        }

        // Boot zeroed the state (GameBoyRomBuilder.EmitClearRam): no world is pending, and with no startup world none is
        // active, so its origin and width are 0, the camera walks the map's columns from its first (#1786), and the box
        // queries find no tile (SdkAabbActiveWorld.MayBeNone, #3475).
        if (mapSet.StartupId != 0)
        {
            var activation = ram.WorldActivation.Required();
            builder.LoadAImmediate(mapSet.StartupId);
            builder.StoreA(activation.ActiveWorld);
            EmitStoreDescriptorState(
                context,
                activation,
                camera,
                mapSet.Maps.Single(world => world.RuntimeId == mapSet.StartupId));
        }
    }

    // The one activation helper, for every layout: a pointer table of per-world descriptors in the fixed bank
    // (the world's state, then its transfers), so the code does not grow with the worlds. A layout with banked
    // ROM saves the visible bank, selects each transfer's own and restores it (#2425).
    internal static void EmitHelpers(
        GameBoyLoweringContext context,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera camera,
        Portable2DGameBoySprites sprites,
        Portable2DGameBoyTileChanges tileChanges)
    {
        var video = context.Video;
        if (video.MultiMap is not { } mapSet)
        {
            return;
        }

        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        var hardware = context.Hardware;
        var banked = hardware.UsesMbc1;

        builder.Label(BeginHelperLabel);
        builder.StoreA(activation.PendingWorld);
        builder.Return();

        builder.Label(AdvanceHelperLabel);
        var noPending = builder.CreateLabel("world_activation_no_pending");
        var notReady = builder.CreateLabel("world_activation_not_ready");
        builder.LoadA(activation.PendingWorld);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, noPending);
        EmitWaitForSafeWindow(context, activation, "world_activation");
        EmitSilenceHeldCommit(context, activation);
        builder.XorA();
        hardware.StoreHighRamA(0x40); // Disable LCD for an atomic VRAM replacement.
        hardware.EmitClearOam(video.RetainsSprites);
        sprites.EmitPeriodEnd(); // the commit drops the draws made before it
        tileChanges.EmitActivationCollectibleCameraState();
        if (banked)
        {
            builder.LoadA(hardware.ActualVisibleBankAddress);
            builder.StoreA(activation.SavedRomBank);
        }

        EmitLoadDescriptorPointer(builder, activation.PendingWorld);
        builder.LoadDe((ushort)DescriptorStateBytes(video, ram, camera));
        builder.AddHlDe(); // past the descriptor state, to its transfers.
        EmitTransfers(builder, hardware, banked);
        EmitResetTargetState(context, ram, camera, mapSet, tileChanges);
        // The top row cursor, which the descriptor sets, lies above the world where the camera starts above it (#3662).
        camera.EmitRowWordsStarted(builder, camera.CameraStart.RowInRam ? null : 0);
        builder.LoadA(activation.PendingWorld);
        builder.PushAf();
        builder.XorA();
        builder.StoreA(activation.PendingWorld);
        builder.PopAf();
        builder.StoreA(activation.ActiveWorld); // Atomic identity publication follows every target reset.
        // The animated tiles restart on the scene just published, whose timers the restart selects by it (#3702).
        video.EmitClearTileUploads();
        if (banked)
        {
            builder.LoadA(activation.SavedRomBank);
            hardware.EmitSelectRomBankFromA();
        }

        EmitRestoreLcd(context, activation);
        builder.LoadAImmediate(1);
        builder.Return();

        builder.Label(noPending);
        builder.LoadA(activation.ActiveWorld);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, notReady);
        builder.LoadAImmediate(1);
        builder.Return();
        builder.Label(notReady);
        builder.XorA();
        builder.Return();

        EmitDescriptorTable(context, camera, mapSet);
    }

    // A commit restores the LCD it turned off, unless a registered follow shows the world itself once its
    // camera is in place (EmitHold, EmitShow), or the next frame wait shows it once it has written the palettes the
    // screen effect's source darkens after the commit (EmitReleasePaletteHold).
    private static void EmitRestoreLcd(GameBoyLoweringContext context, Portable2DGameBoyRam.WorldActivationBlock activation)
    {
        var builder = context.Builder;
        var video = context.Video;
        if (video.HoldsDisplayForPalettes)
        {
            return;
        }

        var held = builder.CreateLabel("world_activation_lcd_held");
        if (video.HoldsDisplay)
        {
            builder.LoadA(activation.HoldsDisplay);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, held); // JR NZ: the follow shows the world
        }

        builder.LoadA(activation.SavedLcdc);
        context.Hardware.StoreHighRamA(0x40);
        builder.Label(held);
    }

    // A commit that a registered follow holds the LCD off for runs no frame until the follow shows the world, so
    // nothing ticks the music: from the commit's start it routes no channel to the speakers (NR51), and no note the
    // music leaves playing hangs while the LCD is off (#1509). A commit made with the picture shown saves NR51 first,
    // for the show to restore; one made while an earlier commit holds the LCD off finds it silenced and keeps the
    // saved one.
    private static void EmitSilenceHeldCommit(GameBoyLoweringContext context, Portable2DGameBoyRam.WorldActivationBlock activation)
    {
        var video = context.Video;
        if (!video.HoldsDisplay)
        {
            return;
        }

        var builder = context.Builder;
        var hardware = context.Hardware;
        var shown = builder.CreateLabel("world_activation_sound_kept");
        var silence = builder.CreateLabel("world_activation_sound_silence");
        builder.LoadA(activation.HoldsDisplay);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, shown); // JR Z: the commit shows the world itself
        hardware.LoadHighRamA(0x40); // LCDC
        builder.Emit(0xCB, 0x7F); // BIT 7,A
        builder.JumpRelative(0x28, silence); // JR Z: an earlier commit holds the LCD off
        hardware.LoadHighRamA(0x25); // NR51
        builder.StoreA(activation.SavedSoundPanning);
        builder.Label(silence);
        builder.XorA();
        hardware.StoreHighRamA(0x25); // NR51
        builder.Label(shown);
    }

    // A = LCDC, saved as the LCDC a commit restores. In a program whose commits can leave the LCD off, an
    // LCDC with the LCD off is not saved: two commits before the world shows would otherwise restore an LCD
    // that stays off.
    private static void EmitSaveLcdc(GameBoyLoweringContext context, Portable2DGameBoyRam.WorldActivationBlock activation)
    {
        if (context.Video.HoldsDisplay || context.Video.HoldsDisplayForPalettes)
        {
            EmitSaveShownLcdc(context, activation);
            return;
        }

        context.Hardware.LoadHighRamA(0x40); // LCDC
        EmitDropPage(context);
        context.Builder.StoreA(activation.SavedLcdc);
    }

    // A = LCDC, without the page that covers the scene (#3705): a commit builds the scene's map, and may come before the
    // frame wait that takes the page off, so the LCDC it restores shows the first tile map at every line, with the
    // window, the HUD, which a page over its rows turns off (#4281); a page shown over a band of rows (#3704) goes with
    // the split's interrupts.
    private static void EmitDropPage(GameBoyLoweringContext context) =>
        context.Hardware.EmitFirstMapLcdcFromA();

    private static void EmitSaveShownLcdc(GameBoyLoweringContext context, Portable2DGameBoyRam.WorldActivationBlock activation)
    {
        var builder = context.Builder;
        var off = builder.CreateLabel("world_activation_lcd_off");
        context.Hardware.LoadHighRamA(0x40); // LCDC
        builder.Emit(0xCB, 0x7F); // BIT 7,A
        builder.JumpRelative(0x28, off); // JR Z
        EmitDropPage(context);
        builder.StoreA(activation.SavedLcdc);
        builder.Label(off);
    }

    // The helper's entry: with the LCD on, wait for vblank (LY >= 144) instead of
    // returning "not done", so a loop whose per-frame work outlasts vblank still completes activation.
    private static void EmitWaitForSafeWindow(GameBoyLoweringContext context, Portable2DGameBoyRam.WorldActivationBlock activation, string labelPrefix)
    {
        EmitSaveLcdc(context, activation);
        context.Hardware.EmitWaitForVBlankWhileShown(labelPrefix);
    }

    private static void EmitLoadDescriptorPointer(IZ80FamilyCodeBuilder builder, ushort pendingWorldAddress)
    {
        builder.LoadA(pendingWorldAddress);
        builder.Emit(0x3D); // DEC A; runtime ids are one-based.
        builder.Emit(0x87); // ADD A,A
        builder.Emit(0x5F); // LD E,A
        builder.Emit(0x16, 0x00); // LD D,0
        builder.LoadHlLabel(PointerTableLabel);
        builder.AddHlDe();
        builder.Emit(0x2A); // LD A,(HL+)
        builder.Emit(0x5F); // LD E,A
        builder.Emit(0x7E); // LD A,(HL)
        builder.Emit(0x67); // LD H,A
        builder.Emit(0x6B); // LD L,E
    }

    // Copies the pending world's transfers, each "length, [bank], source, destination" in the descriptor, from the
    // cursor in HL; a zero length ends the list. A banked layout selects the transfer's bank before it reads.
    private static void EmitTransfers(IZ80FamilyCodeBuilder builder, IGameBoyHardwarePrimitives hardware, bool banked)
    {
        var next = builder.CreateLabel("world_activation_transfer");
        var done = builder.CreateLabel("world_activation_transfers_done");
        builder.Label(next);
        builder.Emit(0x2A); // LD A,(HL+): length low
        builder.Emit(0x4F); // LD C,A
        builder.Emit(0x2A); // LD A,(HL+): length high
        builder.Emit(0x47); // LD B,A
        builder.Emit(0xB1); // OR C
        builder.JumpRelative(0x28, done); // JR Z: a zero length ends the list.
        if (banked)
        {
            builder.Emit(0x2A); // LD A,(HL+): source bank
            hardware.EmitSelectRomBankFromA();
        }

        builder.Emit(0x5E); // LD E,(HL): source low
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL): source high
        builder.IncrementHl();
        builder.Emit(0x2A); // LD A,(HL+): destination low
        builder.PushHl(); // the cursor, at the destination high.
        builder.Emit(0x66); // LD H,(HL): destination high
        builder.Emit(0x6F); // LD L,A
        hardware.EmitCopyLoop("world_activation_copy");
        builder.PopHl();
        builder.IncrementHl(); // past the destination high.
        builder.JumpRelative(0x18, next);
        builder.Label(done);
    }

    private static void EmitResetTargetState(
        GameBoyLoweringContext context,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera camera,
        GameBoyMultiMapDescriptor mapSet,
        Portable2DGameBoyTileChanges tileChanges)
    {
        var activation = ram.WorldActivation.Required();
        var cam = ram.Camera.Required();
        var builder = context.Builder;
        var video = context.Video;

        foreach (var block in ram.WorldActivationResetBlocks())
        {
            EmitClearBlock(builder, block);
        }

        // An activated world starts with every collectible back (#1444) and none of its tiles changed (#1502).
        if (tileChanges.ChangesTiles)
        {
            tileChanges.EmitClearCollectibleState();
        }

        EmitLoadDescriptorPointer(builder, activation.PendingWorld);
        foreach (var address in DescriptorAddresses(video, ram, camera))
        {
            builder.Emit(0x2A); // LD A,(HL+)
            builder.StoreA(address);
        }

        var columns = Portable2DGameBoyCamera.CameraStreamPlanFor(
            mapSet.CompositeWidth,
            mapSet.CompositeHeight,
            Math.Min(mapSet.CompositeHeight, Portable2DGameBoyCamera.BackgroundBuffer.Height),
            cameraLeavesWorld: false).Columns;
        camera.CameraStart.EmitRingColumns(builder, columns, camera.CameraStart.InRam ? null : 0);
        if (!camera.CameraStart.RowInRam)
        {
            // The camera's top row is the world's first, which the descriptor's start row sets otherwise.
            builder.LoadA(activation.StreamY);
            builder.StoreA(cam.TopBackgroundRow);
        }

        if (camera.CameraStart.InRam)
        {
            // The camera starts off the world's origin, whose pixels are its column's, eight a column. Keeps HL.
            builder.LoadA(activation.OriginTileXLow);
            builder.Emit(0x5F); // LD E,A
            builder.LoadA(activation.OriginTileXHigh);
            builder.Emit(0x57); // LD D,A
            for (var shift = 0; shift < 3; shift++)
            {
                builder.Emit(0xCB, 0x23); // SLA E
                builder.Emit(0xCB, 0x12); // RL D
            }

            builder.Emit(0x7B); // LD A,E
            builder.StoreA(activation.OriginPixelXLow);
            builder.Emit(0x7A); // LD A,D
            builder.StoreA(activation.OriginPixelXHigh);
            if (ram.PackedCamera is { } packed)
            {
                builder.LoadA(cam.XLow);
                builder.StoreA(packed.VisibleCameraXLow);
                builder.LoadA(cam.XHigh);
                builder.StoreA(packed.VisibleCameraXHigh);
            }
        }
        else
        {
            builder.LoadA(cam.XLow);
            if (ram.PackedCamera is { } packed)
            {
                builder.StoreA(packed.VisibleCameraXLow);
            }

            builder.StoreA(activation.OriginPixelXLow);
            builder.LoadA(cam.XHigh);
            if (ram.PackedCamera is { } packedHigh)
            {
                builder.StoreA(packedHigh.VisibleCameraXHigh);
            }

            builder.StoreA(activation.OriginPixelXHigh);
        }

        video.EmitActivatedPalettes();
        builder.LoadA(activation.PendingWorld);
        builder.StoreA(activation.PaletteProvenance);
        builder.StoreA(activation.TilesetProvenance);
        camera.CameraStart.EmitScrollXToA(builder);
        EmitStoreActivatedScroll(context, camera);
    }

    // A = the new world's SCX; SCY is the camera's start row where it shows it (#3662), else 0. A program whose frame
    // waits write the camera's scroll shadow gets the shadow too, or its next frame wait would put the old world's camera
    // back (#1566).
    private static void EmitStoreActivatedScroll(GameBoyLoweringContext context, Portable2DGameBoyCamera camera)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        var defers = camera.PublishesCameraScroll;
        hardware.StoreHighRamA(0x43); // SCX
        if (defers)
        {
            builder.StoreA(VBlank.X);
        }

        if (camera.CameraStart.RowInRam)
        {
            camera.CameraStart.EmitScrollYToA(builder);
        }
        else
        {
            builder.XorA();
        }

        hardware.StoreHighRamA(0x42); // SCY
        if (defers)
        {
            builder.StoreA(VBlank.Y);
        }
    }

    // The descriptor's state, which the commit copies to these addresses: the world's, and the camera's at its start,
    // then the start column itself where the active world's is kept in RAM, then, where its start row is, the camera's
    // Y and top row cursors at it and the start row itself, then whether the world repeats horizontally when the
    // program mixes repeating and non-repeating scenes (#3901).
    private static IReadOnlyList<ushort> DescriptorAddresses(
        GameBoyVideoServices video,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera camera)
    {
        var activation = ram.WorldActivation.Required();
        var cam = ram.Camera.Required();
        var ext = ram.ExtendedCameraStreaming.Required();
        return
        [
            activation.OriginTileXLow,
            activation.OriginTileXHigh,
            activation.WidthLow,
            activation.WidthHigh,
            activation.HeightLow,
            activation.HeightHigh,
            activation.StreamY,
            cam.XLow,
            cam.XHigh,
            cam.ScreenLeftColumn,
            ext.ScreenLeftColumnHigh,
            cam.RightSourceColumn,
            ext.RightSourceColumnHigh,
            cam.LeftSourceColumn,
            ext.LeftSourceColumnHigh,
            cam.BottomBackgroundRow,
            cam.BottomSourceRow,
            .. camera.CameraStart.InRam ? [activation.StartColumn] : Array.Empty<ushort>(),
            .. camera.CameraStart.RowInRam
                ? new ushort[]
                {
                    cam.YLow,
                    cam.YHigh,
                    cam.TopBackgroundRow,
                    cam.TopSourceRow,
                    activation.StartRow,
                }
                : Array.Empty<ushort>(),
            .. video.MixesHorizontalRepeat ? [activation.RepeatsHorizontally] : Array.Empty<ushort>(),
        ];
    }

    // The descriptor's state and the three palette bytes (BGP, OBP0, OBP1) after it.
    private static int DescriptorStateBytes(
        GameBoyVideoServices video,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera camera) =>
        DescriptorAddresses(video, ram, camera).Count + 3;

    private static void EmitDescriptorTable(GameBoyLoweringContext context, Portable2DGameBoyCamera camera, GameBoyMultiMapDescriptor mapSet)
    {
        var builder = context.Builder;
        builder.Label(PointerTableLabel);
        foreach (var world in mapSet.Maps)
        {
            builder.EmitLabelLowByte(DescriptorLabel(world.RuntimeId));
            builder.EmitLabelHighByte(DescriptorLabel(world.RuntimeId));
        }

        foreach (var world in mapSet.Maps)
        {
            builder.Label(DescriptorLabel(world.RuntimeId));
            EmitDescriptorState(context, camera, world);
            foreach (var transfer in context.Video.Transfers.Where(transfer =>
                         transfer.RuntimeId == world.RuntimeId && transfer.Length != 0))
            {
                EmitTransfer(context, transfer);
            }

            builder.Emit(0, 0); // a zero length ends the transfers.
        }
    }

    private static string DescriptorLabel(byte runtimeId) => $"world_activation_descriptor_{runtimeId}";

    private static void EmitDescriptorState(GameBoyLoweringContext context, Portable2DGameBoyCamera camera, Portable2DGameBoyMapImage world)
    {
        var builder = context.Builder;
        var video = context.Video;
        var over = camera.CameraStart.Over(world);
        var startColumn = over.Column;
        var cameraColumn = world.OriginTileX + startColumn;
        var cameraPixels = checked(cameraColumn * 8);
        var cursorPlan = Portable2DGameBoyCamera.CameraStreamPlanFor(
            world.Width,
            world.Height,
            Math.Min(world.Height, Portable2DGameBoyCamera.BackgroundBuffer.Height),
            cameraLeavesWorld: false);
        var rightSource = StartSourceColumn(world, cursorPlan, startColumn + cursorPlan.Columns.NextLeading);
        var leftSource = StartSourceColumn(world, cursorPlan, startColumn + cursorPlan.Columns.NextTrailing);
        var rowsLeaveWorld = camera.BlanksRowsPastScene;
        var rows = Portable2DGameBoyCamera.CameraStreamPlanFor(
            world.Width,
            world.Height,
            Math.Min(world.Height, Portable2DGameBoyCamera.BackgroundBuffer.Height),
            cameraLeavesWorld: rowsLeaveWorld).Rows;
        var (startRow, scrollRow) = (over.Row, over.ScrollRow);
        var firstRow = world.StreamY - (startRow - scrollRow); // the tilemap row of the camera's row 0 at the start
        int SourceRow(int edge) => rowsLeaveWorld ? scrollRow + edge : rows.SourceCell(scrollRow + edge);

        builder.Emit(
            (byte)world.OriginTileX, (byte)(world.OriginTileX >> 8),
            (byte)world.Width, (byte)(world.Width >> 8),
            (byte)world.Height, (byte)(world.Height >> 8),
            (byte)world.StreamY,
            (byte)cameraPixels, (byte)(cameraPixels >> 8),
            (byte)cameraColumn, (byte)(cameraColumn >> 8),
            (byte)rightSource, (byte)(rightSource >> 8),
            (byte)leftSource, (byte)(leftSource >> 8),
            (byte)rows.RingCell(firstRow + scrollRow + rows.LeadingEdge),
            (byte)SourceRow(rows.LeadingEdge));
        if (camera.CameraStart.InRam)
        {
            builder.Emit((byte)startColumn);
        }

        if (camera.CameraStart.RowInRam)
        {
            var cameraY = startRow * 8;
            builder.Emit(
                (byte)cameraY, (byte)(cameraY >> 8),
                (byte)rows.RingCell(firstRow + scrollRow + rows.TrailingEdge),
                (byte)SourceRow(rows.TrailingEdge),
                (byte)startRow);
        }

        if (video.MixesHorizontalRepeat)
        {
            builder.Emit(world.RepeatsHorizontally ? (byte)1 : (byte)0);
        }

        builder.Emit(world.Bgp, world.Obp0, world.Obp1);
    }

    private static void EmitTransfer(GameBoyLoweringContext context, GameBoyMapTransfer transfer)
    {
        var builder = context.Builder;
        var label = transfer.SourceLabel;
        if (transfer.Length is < 0 or > ushort.MaxValue)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.TargetCapacityExceeded,
                $"Game Boy activation data '{label}' is too large to copy in one bounded quantum.");
        }

        builder.Emit((byte)transfer.Length, (byte)(transfer.Length >> 8));
        if (context.Hardware.UsesMbc1)
        {
            // A world activation banks the read-only data of every banked layout, so each source has a placement.
            if (!context.RomData.TryGetPlacement(label, out var bank, out var address) || bank == 0)
            {
                throw new InternalCompilerError($"Game Boy Scene activation requires banked source '{label}'.");
            }

            builder.Emit(checked((byte)bank), (byte)address, (byte)(address >> 8));
        }
        else
        {
            builder.EmitLabelLowByte(label);
            builder.EmitLabelHighByte(label);
        }

        builder.Emit((byte)transfer.Destination, (byte)(transfer.Destination >> 8));
    }

    private static int StartSourceColumn(Portable2DGameBoyMapImage world, SdkCameraStreamPlan cursorPlan, int offset) =>
        world.RepeatsHorizontally
            ? checked(world.OriginTileX + cursorPlan.Columns.SourceCell(offset))
            : world.OriginTileX + offset;

    private static void EmitStoreDescriptorState(
        GameBoyLoweringContext context,
        Portable2DGameBoyRam.WorldActivationBlock activation,
        Portable2DGameBoyCamera camera,
        Portable2DGameBoyMapImage world)
    {
        var builder = context.Builder;
        var video = context.Video;

        if (camera.CameraStart.InRam)
        {
            builder.LoadAImmediate((byte)(camera.CameraStart.Over(world).Column & 0xFF));
            builder.StoreA(activation.StartColumn);
        }

        if (camera.CameraStart.RowInRam)
        {
            builder.LoadAImmediate((byte)(camera.CameraStart.Over(world).Row & 0xFF));
            builder.StoreA(activation.StartRow);
        }

        if (video.MixesHorizontalRepeat)
        {
            builder.LoadAImmediate(world.RepeatsHorizontally ? (byte)1 : (byte)0);
            builder.StoreA(activation.RepeatsHorizontally);
        }

        StoreWord(builder, activation.OriginTileXLow, activation.OriginTileXHigh, world.OriginTileX);
        StoreWord(builder, activation.WidthLow, activation.WidthHigh, world.Width);
        StoreWord(builder, activation.HeightLow, activation.HeightHigh, world.Height);
        var originPixels = checked(world.OriginTileX * 8);
        StoreWord(builder, activation.OriginPixelXLow, activation.OriginPixelXHigh, originPixels);
        builder.LoadAImmediate(checked((byte)world.StreamY));
        builder.StoreA(activation.StreamY);
    }

    private static void EmitClearBlock(IZ80FamilyCodeBuilder builder, RamBlock block)
    {
        builder.LoadHl(block.Start);
        builder.Emit(0x06, checked((byte)block.Length)); // LD B,length
        builder.XorA();
        var loop = builder.CreateLabel("world_activation_clear");
        builder.Label(loop);
        builder.Emit(0x22); // LD (HL+),A
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ,loop
    }

    private static void StoreWord(IZ80FamilyCodeBuilder builder, ushort lowAddress, ushort highAddress, int value)
    {
        builder.LoadAImmediate((byte)(value & 0xFF));
        builder.StoreA(lowAddress);
        builder.LoadAImmediate((byte)((value >> 8) & 0xFF));
        builder.StoreA(highAddress);
    }

    private static GameBoyMultiMapDescriptor RequireMultiMap(GameBoyVideoServices video) =>
        video.MultiMap
        ?? throw Diagnostics.Error(
            SourceSpan.Program,
            DiagnosticCodes.TargetCapacityExceeded,
            "Game Boy scene activation requires at least one declared SceneAsset.");

    internal static Portable2DGameBoyMapImage ResolveMap(GameBoyMultiMapDescriptor mapSet, string symbol)
    {
        foreach (var map in mapSet.Maps)
        {
            if (string.Equals(map.Symbol, symbol, StringComparison.Ordinal))
            {
                return map;
            }
        }

        throw new InternalCompilerError($"Unknown compiled Game Boy SceneAsset '{symbol}'.");
    }
}
