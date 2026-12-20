namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Master System / Game Gear scene activation lowering: emits <c>Scene.BeginActivate</c>,
/// <c>Scene.AdvanceActivation</c>, <c>Scene.IsActivating</c>, <c>Scene.IsActive</c>, display-hold
/// lifecycle hooks, ROM data blobs, and fixed descriptor routines through <see cref="MasterSystemMachineExtension"/>.
/// </summary>
public sealed class Portable2DMasterSystemWorldActivationEmitter
{
    private readonly MasterSystemVideoImage video;
    private readonly Portable2DMasterSystemCamera camera;
    private readonly MasterSystemVideoSetup setup;
    private readonly Portable2DMasterSystemRam ram;

    internal Portable2DMasterSystemWorldActivationEmitter(
        MasterSystemVideoImage video,
        Portable2DMasterSystemCamera camera,
        MasterSystemVideoSetup setup,
        Portable2DMasterSystemRam ram)
    {
        this.video = video;
        this.camera = camera;
        this.setup = setup;
        this.ram = ram;
    }

    // Bit 0: a registered Camera.Follow holds the display off across scene commits (#1507).
    // Bit 1: boot left the display off until a follow's first settle (#2370) or, in a multi-scene program
    // without a startup scene, until the first frame wait finds no scene activation pending (#3384); or a scene
    // activation's commit left it off until the next frame wait writes the colors the program wrote after it (#4955).
    private const byte FollowHold = 1;
    private const byte BootHold = 2;

    /// <summary>The bytes one AdvanceActivation call copies at most: about 21,500 cycles of OTIR.</summary>
    public const int BytesPerAdvance = 1024;

    private const string BeginLabel = "world_activation_begin";
    private const string AdvanceLabel = "world_activation_advance";
    private const string DescriptorsLabel = "world_activation_descriptors";
    private const int TransferBytes = 7;

    // Each world's transfers: its patterns, its name table (index 1), its patterns that show in the sprite palette (#4157),
    // its per-scene sprite pattern tiles (#4570), and its colors (always last); empty transfers copy nothing.
    private const int TransferCount = 5;

    // The offset in a world's descriptor of its colors transfer, after a header of headerBytes.
    private static int ColorsTransfer(int headerBytes) => headerBytes + ((TransferCount - 1) * TransferBytes);

    internal bool IsUsed => video.ActivatesWorlds;

    private bool DefersBootDisplay => IsUsed && !video.StartsWithActiveWorld && !video.HoldsBootDisplay && setup.WaitsForFrames;

    // The colors written after the commit must be in CRAM before the display comes back on (#4955).
    private bool HoldsForPalettes => IsUsed && video.HoldsDisplayForPalettes && setup.UsesPalette && setup.WaitsForFrames;

    private bool SizesVary => video.WorldSizes is not null;

    internal void Reserve()
    {
        if (IsUsed)
        {
            ram.ReserveWorldActivation(
                setup.Ram,
                sizes: SizesVary,
                startColumn: camera.DescriptorStart is not null,
                startRow: camera.DescriptorStartRow is not null,
                repeats: camera.MixesHorizontalRepeat);
        }

        if (video.HoldsBootDisplay || (IsUsed && video.HoldsDisplay) || HoldsForPalettes || DefersBootDisplay)
        {
            ram.ReserveDisplayHold(setup.Ram);
        }
    }

    internal static void CollectRomData(MasterSystemRomDataContext context, MasterSystemVideoImage video)
    {
        var emittedSpriteSets = new HashSet<int>();
        foreach (var scene in video.ActivatedWorlds)
        {
            if (scene.Tiled.Patterns.Length != 0)
            {
                context.RomData.Add(new Z80FamilyRomDataBlob(PatternsLabel(scene.Id), scene.Tiled.Patterns));
            }

            context.RomData.Add(new Z80FamilyRomDataBlob(NameTableLabel(scene.Id), scene.NameTable));
            if (scene.Tiled.SpritePalettePatterns.Length != 0)
            {
                context.RomData.Add(new Z80FamilyRomDataBlob(SpritePalettePatternsLabel(scene.Id), scene.Tiled.SpritePalettePatterns));
            }

            if (scene.SpriteSetIndex >= 0 && emittedSpriteSets.Add(scene.SpriteSetIndex))
            {
                context.RomData.Add(new Z80FamilyRomDataBlob(SpriteTilesLabel(scene.SpriteSetIndex), scene.SpriteTiles));
            }

            context.RomData.Add(new Z80FamilyRomDataBlob(ColorsLabel(scene.Id), scene.Colors));
        }
    }

    internal void EmitBootStateInitialization(MasterSystemLoweringContext context)
    {
        if (!IsUsed)
        {
            return;
        }

        context.Builder.LoadHlLabel(DescriptorLabel(video.ActivatedWorlds[0].Id));
        EmitCopyDescriptorHeader(context);
    }

    internal bool TryEmitStartupActivation(MasterSystemLoweringContext context)
    {
        if (!IsUsed || !video.StartsWithActiveWorld)
        {
            return false;
        }

        var builder = context.Builder;
        var advance = builder.CreateLabel("world_activation_startup");
        builder.LoadAImmediate(checked((byte)video.ActivatedWorlds[0].Id));
        builder.Call(BeginLabel);
        builder.Label(advance);
        builder.Call(AdvanceLabel);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, advance); // JR Z
        builder.XorA();
        builder.StoreA(context.Hardware.FramePendingAddress); // the boot's frames are not the program's
        return true;
    }

    internal MasterSystemBootDisplayHold TryEmitBootDisplayHold(MasterSystemLoweringContext context)
    {
        if (!video.HoldsBootDisplay && !DefersBootDisplay)
        {
            return MasterSystemBootDisplayHold.None;
        }

        context.Builder.LoadAImmediate(BootHold);
        context.Builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
        return video.HoldsBootDisplay
            ? MasterSystemBootDisplayHold.HoldUntilRelease
            : MasterSystemBootDisplayHold.DeferUntilFrameWait;
    }

    // The frame wait, after it wrote the palette: the display the boot or a commit left off for it (bit 1) comes on.
    internal void EmitDisplayHoldRelease(MasterSystemLoweringContext context)
    {
        if (!video.HoldsBootDisplay && !DefersBootDisplay && !HoldsForPalettes)
        {
            return;
        }

        var builder = context.Builder;
        var held = builder.CreateLabel("boot_hold_kept");
        builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
        builder.Emit(0xCB, 0x4F); // BIT 1,A (BootHold)
        builder.JumpRelative(0x28, held); // JR Z
        builder.AndImmediate(unchecked((byte)~BootHold)); // keep FollowHold (bit 0)
        builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
        if (DefersBootDisplay)
        {
            builder.LoadA(ram.WorldActivation.Required().PendingWorld);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, held); // JR NZ: a scene activation is already in progress
        }

        context.Hardware.EmitDisplayOnWithInterruptsOff();
        builder.Label(held);
    }

    internal bool TryEmitRestartShow(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        if (!video.HoldsBootDisplay)
        {
            if (DefersBootDisplay || HoldsForPalettes)
            {
                builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
                builder.AndImmediate(unchecked((byte)~BootHold));
                builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
            }

            if (HoldsForPalettes)
            {
                context.Video.EmitPaletteUpload(); // the colors the program wrote after the commit
            }

            context.Hardware.EmitDisplayOnWithInterruptsOff();
            return true;
        }

        var held = builder.CreateLabel("boot_hold_restart");
        builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
        builder.CompareImmediate(BootHold);
        builder.JumpRelative(0x28, held); // JR Z
        context.Hardware.EmitDisplayOnWithInterruptsOff();
        builder.Label(held);
        return true;
    }

    internal bool TryEmitStageActiveNameTableRow(string blankLabel, MasterSystemLoweringContext context)
    {
        if (!IsUsed)
        {
            return false;
        }

        var builder = context.Builder;
        var activation = ram.WorldActivation.Required();
        builder.LoadA(activation.ActiveWorld);
        builder.OrAFromA();
        builder.JumpRelative(0x28, blankLabel); // JR Z: no world active yet
        EmitDescriptorToHl(builder, activation.ActiveWorld);
        builder.LoadDe(checked((ushort)(DescriptorHeaderBytes + TransferBytes))); // the name table's transfer
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.Emit(0x47); // LD B,A: its bank
        builder.IncrementHl();
        builder.Emit(0x5E); // LD E,(HL)
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL): DE = its source
        builder.LoadA(ram.SceneRows.Required().Slot);
        Portable2DMasterSystemCamera.EmitStageNameTableRow(builder, context.Hardware, ram.StagedRow.Required().Start, banked: true, () =>
        {
            builder.LoadAFromB();
            context.Hardware.EmitSelectSlot2BankFromA();
        });
        return true;
    }

    internal void EmitBegin(MasterSystemLoweringContext context, FunctionCall call, Portable2DMasterSystemTilemapWrites? tilemapWrites)
    {
        if (tilemapWrites is { IsUsed: true })
        {
            tilemapWrites.EmitDiscard(); // the queued and printed cells were for the world it replaces
        }

        var scene = ResolveScene(context, call, "Scene.BeginActivate");
        context.Builder.LoadAImmediate(checked((byte)scene.Id));
        context.Builder.Call(BeginLabel);
    }

    internal void EmitAdvance(MasterSystemLoweringContext context, FunctionCall call)
    {
        RequireScenes(context, call, "Scene.AdvanceActivation");
        context.Builder.Call(AdvanceLabel);
    }

    internal void EmitIsActivating(MasterSystemLoweringContext context, FunctionCall call)
    {
        RequireScenes(context, call, "Scene.IsActivating");
        var builder = context.Builder;
        var done = builder.CreateLabel("world_is_activating_done");
        builder.LoadA(ram.WorldActivation.Required().PendingWorld);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, done); // JR Z
        builder.LoadAImmediate(1);
        builder.Label(done);
    }

    // The WorldActivatedColors operation, once an activation is done: A = the bytes of CRAM the active world's colors
    // transfer wrote, its length's low byte (at most 64). Clobbers HL and DE.
    internal void EmitActivatedColors(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        EmitDescriptorToHl(builder, ram.WorldActivation.Required().ActiveWorld);
        builder.LoadDe(checked((ushort)(ColorsTransfer(DescriptorHeaderBytes) + 3)));
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

    internal void EmitIsActive(MasterSystemLoweringContext context, FunctionCall call)
    {
        var scene = ResolveScene(context, call, "Scene.IsActive");
        var builder = context.Builder;
        var inactive = builder.CreateLabel("world_is_active_false");
        var done = builder.CreateLabel("world_is_active_done");
        builder.LoadA(ram.WorldActivation.Required().ActiveWorld);
        builder.CompareImmediate(checked((byte)scene.Id));
        builder.JumpRelative(0x20, inactive); // JR NZ
        builder.LoadAImmediate(1);
        builder.JumpRelative(0x18, done); // JR
        builder.Label(inactive);
        builder.XorA();
        builder.Label(done);
    }

    internal void EmitHold(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        if (!video.HoldsBootDisplay)
        {
            if (IsUsed)
            {
                if (DefersBootDisplay)
                {
                    // Preserve any pending boot hold (bit 1) while recording the registered follow (bit 0).
                    builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
                    builder.OrImmediate(FollowHold);
                    builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
                }
                else if (ram.DisplayHold is { } hold)
                {
                    // A program that never shows a held scene reserves no hold, and no commit reads one.
                    builder.LoadAImmediate(FollowHold);
                    builder.StoreA(hold.HoldsDisplay);
                }
            }

            builder.XorA();
            return;
        }

        var off = builder.CreateLabel("world_hold_display_off");
        builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
        builder.CompareImmediate(BootHold);
        builder.JumpRelative(0x28, off); // JR Z: the boot still holds it
        builder.XorA();
        builder.StoreA(context.Hardware.FramePendingAddress);
        context.Hardware.EmitAwaitFrameInterrupt();
        builder.Label(off);
        builder.Emit(0xF3); // DI: the register write owns the VDP control port
        context.Hardware.EmitDisplayOffWithInterruptsOff();
        builder.Emit(0xFB); // EI
        builder.LoadAImmediate(FollowHold);
        builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
    }

    internal void EmitShow(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        builder.XorA();
        builder.StoreA(context.Hardware.FramePendingAddress);
        context.Hardware.EmitAwaitFrameInterrupt();
        context.Video.EmitScrollUpload();
        if (camera.IsUsed)
        {
            camera.EmitStage();
            camera.EmitCommit();
        }

        if (HoldsForPalettes)
        {
            context.Video.EmitPaletteUpload(); // the colors the program wrote after the commit
        }

        context.Hardware.EmitDisplayOnWithInterruptsOff();
        builder.Emit(0xFB); // EI
    }

    internal static void EmitDisplayFrames(MasterSystemLoweringContext context) =>
        // The frame interrupt keeps coming while the display is off.
        context.Builder.LoadAImmediate(1);

    internal void EmitRoutinesAndData(
        MasterSystemLoweringContext context,
        SdkFrameBoundaryPlan frame,
        Portable2DMasterSystemTileChanges? tileChanges,
        Portable2DMasterSystemScenePage page)
    {
        EmitBeginRoutine(context);
        EmitAdvanceRoutine(context, frame, tileChanges, page);
        EmitDescriptors(context);
    }

    private int DescriptorHeaderBytes =>
        2
        + (camera.MixesHorizontalRepeat ? 1 : 0)
        + Portable2DMasterSystemRam.WorldActivationBlock.TableBytes
        + (SizesVary
            ? Portable2DMasterSystemRam.WorldActivationBlock.SizeBytes + (camera.DescriptorStart is not null ? 1 : 0) + (camera.DescriptorStartRow is not null ? 1 : 0)
            : 0);

    // HL = a world's descriptor: copies its banks, optional repeat flag, line-table bounds, and optional size and
    // start cell into WorldActivation RAM. Clobbers A, BC, DE and HL.
    private void EmitCopyDescriptorHeader(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        var activation = ram.WorldActivation.Required();

        builder.LoadAFromHl();
        builder.StoreA(activation.TilesBank);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.StoreA(activation.FlagsBank);
        builder.IncrementHl();
        if (camera.MixesHorizontalRepeat)
        {
            builder.LoadAFromHl();
            builder.StoreA(activation.RepeatsHorizontally);
            builder.IncrementHl();
        }

        builder.LoadDe(activation.TilesStart);
        builder.LoadBc((ushort)(Portable2DMasterSystemRam.WorldActivationBlock.TableBytes + (SizesVary ? Portable2DMasterSystemRam.WorldActivationBlock.SizeBytes : 0)));
        builder.Emit(0xED, 0xB0); // LDIR
        if (camera.DescriptorStart is not null)
        {
            builder.LoadAFromHl();
            builder.StoreA(activation.StartColumn);
            builder.IncrementHl();
        }

        if (camera.DescriptorStartRow is not null)
        {
            builder.LoadAFromHl();
            builder.StoreA(activation.StartRow);
        }
    }

    // A = world id: records it as pending with its first transfer next.
    private void EmitBeginRoutine(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        var activation = ram.WorldActivation.Required();
        builder.Label(BeginLabel);
        builder.StoreA(activation.PendingWorld);
        builder.XorA();
        builder.StoreA(activation.NextTransfer);
        builder.StoreA(activation.Remaining);
        builder.StoreA((ushort)(activation.Remaining + 1));
        builder.Return();
    }

    private void EmitAdvanceRoutine(
        MasterSystemLoweringContext context,
        SdkFrameBoundaryPlan frame,
        Portable2DMasterSystemTileChanges? tileChanges,
        Portable2DMasterSystemScenePage page)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        var activation = ram.WorldActivation.Required();
        var headerBytes = DescriptorHeaderBytes;

        var pending = $"{AdvanceLabel}_pending";
        var copy = $"{AdvanceLabel}_copy";
        var commit = $"{AdvanceLabel}_commit";
        var whole = $"{AdvanceLabel}_whole";
        var entry = $"{AdvanceLabel}_entry";

        builder.Label(AdvanceLabel);
        builder.LoadA(activation.PendingWorld);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x20, pending); // JR NZ
        builder.LoadA(activation.ActiveWorld);
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC8); // RET Z: no world yet
        builder.LoadAImmediate(1);
        builder.Return();

        // A transfer still has bytes to copy, or the next one starts, or every one is done.
        builder.Label(pending);
        builder.Emit(0xF3); // DI: the copy owns the VDP control port
        builder.LoadHlAbsolute(activation.Remaining);
        builder.Emit(0x7C); // LD A,H
        builder.Emit(0xB5); // OR L
        builder.JumpAbsolute(0xC2, copy); // JP NZ
        builder.LoadA(activation.NextTransfer);
        // Transfer 0..TransferCount-2 copy VRAM in bounded chunks; the final transfer (Colors, <= 64 B) runs in commit.
        builder.CompareImmediate(TransferCount - 1);
        builder.JumpAbsolute(0xCA, commit); // JP Z

        // The first transfer turns the display off, keeping the frame interrupt.
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x20, $"{AdvanceLabel}_display_off");
        hardware.EmitDisplayOffWithInterruptsOff();
        if (DefersBootDisplay || HoldsForPalettes)
        {
            builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
            builder.AndImmediate(unchecked((byte)~BootHold)); // activation owns the display now
            builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
        }

        builder.XorA();
        if (camera.IsUsed)
        {
            builder.StoreA(ram.CameraEdges.Required().PendingColumn);
            builder.StoreA(ram.CameraEdges.Required().PendingRow);
        }

        if (tileChanges is { UsesQueue: true })
        {
            builder.StoreA(tileChanges.QueueCount);
        }

        page.EmitClose(); // a page that covered the old world goes with its name table (#3746)
        builder.Label($"{AdvanceLabel}_display_off");

        // HL = the next transfer of the pending world's descriptor: bank, source, length and VDP
        // command word, into the transfer state.
        builder.Emit(0x3C); // INC A
        builder.StoreA(activation.NextTransfer);
        builder.Emit(0x3D); // DEC A
        builder.Emit(0x47); // LD B,A
        builder.Emit(0x87); // ADD A,A
        builder.Emit(0x87); // ADD A,A
        builder.Emit(0x87); // ADD A,A
        builder.Emit(0x90); // SUB B: 7 * transfer
        builder.Emit(0xC6, checked((byte)headerBytes)); // ADD A,DescriptorHeaderBytes
        builder.Emit(0x4F); // LD C,A
        EmitDescriptorToHl(builder, activation.PendingWorld);
        builder.Emit(0x79); // LD A,C
        builder.Emit(0x85); // ADD A,L
        builder.Emit(0x6F); // LD L,A
        builder.JumpRelative(0x30, entry); // JR NC
        builder.Emit(0x24); // INC H
        builder.Label(entry);
        builder.LoadAFromHl();
        builder.StoreA(activation.SourceBank);
        builder.IncrementHl();
        builder.LoadDe(activation.Source);
        builder.Emit(0x01, TransferBytes - 1, 0); // LD BC,6: source, length and destination
        builder.Emit(0xED, 0xB0); // LDIR

        // A transfer with nothing to copy, such as a world's without tiles in the sprite palette, takes no call of its
        // own: the next one starts in this call.
        builder.LoadHlAbsolute(activation.Remaining);
        builder.Emit(0x7C); // LD A,H
        builder.Emit(0xB5); // OR L
        builder.JumpAbsolute(0xCA, pending); // JP Z

        // BC = the bytes this call copies: the transfer's rest, at most BytesPerAdvance.
        builder.Label(copy);
        builder.Emit(0xED, 0x5B, unchecked((byte)activation.Remaining), (byte)(activation.Remaining >> 8)); // LD DE,(Remaining)
        builder.LoadBc(BytesPerAdvance);
        builder.Emit(0x62); // LD H,D
        builder.Emit(0x6B); // LD L,E
        builder.Emit(0xB7); // OR A
        builder.Emit(0xED, 0x42); // SBC HL,BC
        builder.JumpRelative(0x30, whole); // JR NC: at least BytesPerAdvance left
        builder.Emit(0x42); // LD B,D
        builder.Emit(0x4B); // LD C,E
        builder.LoadHl(0);
        builder.Label(whole);
        builder.StoreHlAbsolute(activation.Remaining);

        // The VDP address the copy continues from, which then moves past it.
        builder.LoadHlAbsolute(activation.Destination);
        hardware.EmitVdpControlWordFromHl();
        builder.AddHlBc();
        builder.StoreHlAbsolute(activation.Destination);

        // B whole pages and a tail of C bytes through OTIR from the source's bank.
        builder.LoadA(activation.SourceBank);
        hardware.EmitSelectSlot2BankFromA();
        builder.LoadHlAbsolute(activation.Source);
        hardware.EmitVdpDataCopyFromHlBc(AdvanceLabel);
        builder.StoreHlAbsolute(activation.Source);
        hardware.EmitRestoreFlowBank();
        builder.Emit(0xFB); // EI
        builder.XorA();
        builder.Return();

        // Every VRAM transfer is done: upload the world's CRAM colors (<= 64 B, display is off), then make the pending
        // world active with its banks, reset the camera to its start (#3524), and turn the display back on unless held.
        builder.Label(commit);
        EmitCommitColorsUpload(context, headerBytes);
        if (setup.UsesPalette)
        {
            // The world's colors, which its transfer wrote to CRAM, become the target's copies of them, and show at the
            // screen effect's level before the display comes back on.
            EmitDescriptorToHl(builder, activation.PendingWorld);
            builder.Emit(0x11, (byte)ColorsTransfer(headerBytes), 0x00); // LD DE,nn: the colors transfer
            builder.AddHlDe();
            context.Video.EmitLoadPaletteShadow();
        }

        EmitDescriptorToHl(builder, activation.PendingWorld);
        EmitCopyDescriptorHeader(context);
        builder.LoadA(activation.PendingWorld);
        builder.StoreA(activation.ActiveWorld);
        builder.XorA();
        builder.StoreA(activation.PendingWorld);
        if (page.ShowsBand)
        {
            builder.StoreA(ram.SceneRows.Required().Count);
        }

        // The activated world starts with every collectible back (#1444).
        tileChanges?.EmitClear();
        if (camera.Resets)
        {
            builder.Call(Portable2DMasterSystemCamera.ResetLabel);
        }

        context.Video.EmitDiscardTileUploads(); // the copy replaced the patterns

        // With the display still off, the sprite list ends at its first entry, so the frames before
        // the game's next frame wait show no sprite of the old world however long its first step
        // takes, and the sprites' period ends, so that wait uploads no draw made
        // before the commit; a HUD drawn with sprites keeps its own, which stay over the new scene.
        Portable2DMasterSystemSprites.EmitPeriodEnd(context, frame);
        hardware.EmitClearSpriteTable(frame.RetainsSprites);

        var held = $"{AdvanceLabel}_held";
        if (DefersBootDisplay)
        {
            builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
            builder.AndImmediate(unchecked((byte)~BootHold));
            builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
            if (video.HoldsDisplay)
            {
                builder.Emit(0xB7); // OR A: FollowHold (bit 0) still set -> a registered follow shows the world
                builder.JumpRelative(0x20, held); // JR NZ
            }
        }
        else if (video.HoldsDisplay)
        {
            builder.LoadA(ram.DisplayHold.Required().HoldsDisplay);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, held); // JR NZ: a registered follow shows the world
        }

        if (HoldsForPalettes)
        {
            // The next frame wait turns the display on once it wrote the colors the program writes after the commit,
            // such as the screen effect's source darkening them (EmitDisplayHoldRelease, #4955).
            builder.LoadAImmediate(BootHold);
            builder.StoreA(ram.DisplayHold.Required().HoldsDisplay);
        }
        else
        {
            hardware.EmitDisplayOnWithInterruptsOff();
        }

        builder.Label(held);

        builder.Emit(0xFB); // EI
        builder.LoadAImmediate(1);
        builder.Return();
    }

    // Uploads the pending world's CRAM palette (<= 64 B) directly during the display-off commit step (#4570).
    private void EmitCommitColorsUpload(MasterSystemLoweringContext context, int headerBytes)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        var activation = ram.WorldActivation.Required();
        var done = $"{AdvanceLabel}_colors_done";
        EmitDescriptorToHl(builder, activation.PendingWorld);
        builder.Emit(0x11, (byte)ColorsTransfer(headerBytes), 0x00); // LD DE,nn: the colors transfer
        builder.AddHlDe();
        builder.LoadAFromHl(); // source bank
        hardware.EmitSelectSlot2BankFromA();
        builder.IncrementHl();
        builder.Emit(0x5E); // LD E,(HL): source low
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL): source high
        builder.IncrementHl();
        builder.Emit(0x46); // LD B,(HL): length low (<= 64 B)
        builder.Emit(0x78); // LD A,B
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, done); // JR Z
        builder.Emit(0xEB); // EX DE,HL
        hardware.EmitCramWriteFromHlB();
        builder.Label(done);
        hardware.EmitRestoreFlowBank();
    }

    // HL = the descriptor of the world whose id the byte at world holds. Clobbers A and DE.
    private static void EmitDescriptorToHl(IZ80FamilyCodeBuilder builder, ushort worldAddress)
    {
        builder.LoadA(worldAddress);
        builder.Emit(0x3D); // DEC A
        builder.Emit(0x87); // ADD A,A
        builder.Emit(0x6F); // LD L,A
        builder.Emit(0x26, 0x00); // LD H,0
        builder.LoadDeLabel(DescriptorsLabel);
        builder.AddHlDe();
        builder.Emit(0x5E); // LD E,(HL)
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL)
        builder.Emit(0xEB); // EX DE,HL
    }

    // A pointer per world, then each world's descriptor: the banks of its tile columns and flag
    // rows, optional horizontal-repeat flag, its line-table start/end bounds, its size when worlds
    // differ in size, then its transfers (source bank, source, length, VDP command word).
    private void EmitDescriptors(MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;

        builder.Label(DescriptorsLabel);
        foreach (var scene in video.ActivatedWorlds)
        {
            builder.EmitLabelLowByte(DescriptorLabel(scene.Id));
            builder.EmitLabelHighByte(DescriptorLabel(scene.Id));
        }

        foreach (var scene in video.ActivatedWorlds)
        {
            builder.Label(DescriptorLabel(scene.Id));
            var worldTableLabel = camera.IsUsed ? Portable2DMasterSystemCamera.WorldTableLabel(scene.Id) : null;
            var worldTableEndLabel = camera.IsUsed ? Portable2DMasterSystemCamera.WorldTableEndLabel(scene.Id) : null;
            var flagTableLabel = Portable2DMasterSystemCollision.FlagTableLabel(scene.Id);
            var hasFlagTable = context.RomData.Blobs.Any(blob => string.Equals(blob.Label, flagTableLabel, StringComparison.Ordinal));
            var tilesBank = worldTableLabel is not null ? RequireBank(context, worldTableLabel) : 0;
            var flagsBank = hasFlagTable ? RequireBank(context, flagTableLabel) : 0;
            builder.Emit((byte)tilesBank, (byte)flagsBank);
            if (camera.MixesHorizontalRepeat)
            {
                builder.Emit((byte)(scene.Tiled.World.RepeatsHorizontally ? 1 : 0));
            }

            EmitWordOrZero(builder, worldTableLabel);
            EmitWordOrZero(builder, worldTableEndLabel);
            EmitWordOrZero(builder, hasFlagTable ? flagTableLabel : null);

            if (SizesVary)
            {
                builder.Emit(
                    (byte)scene.Tiled.World.Width, (byte)(scene.Tiled.World.Width >> 8),
                    (byte)scene.Tiled.World.Height, (byte)(scene.Tiled.World.Height >> 8),
                    (byte)scene.Tiled.World.BandRows);
                if (camera.DescriptorStart is { } startColumn)
                {
                    builder.Emit((byte)startColumn(scene.Id));
                }

                if (camera.DescriptorStartRow is { } startRow)
                {
                    builder.Emit((byte)startRow(scene.Id));
                }
            }

            EmitTransfer(
                context,
                scene.Tiled.Patterns.Length == 0 ? null : PatternsLabel(scene.Id),
                scene.Tiled.Patterns.Length,
                hardware.VramWriteCommand(checked((ushort)(scene.Tiled.FirstTile * hardware.TileBytes))));
            EmitTransfer(
                context,
                NameTableLabel(scene.Id),
                video.ActivatedNameTableRows * hardware.NameTableRowBytes,
                hardware.VramWriteCommand(hardware.NameTableVramAddress));
            EmitTransfer(
                context,
                scene.Tiled.SpritePalettePatterns.Length != 0 ? SpritePalettePatternsLabel(scene.Id) : null,
                scene.Tiled.SpritePalettePatterns.Length,
                hardware.VramWriteCommand(checked((ushort)(scene.Tiled.SpritePaletteFirstTile * hardware.TileBytes))));
            EmitTransfer(
                context,
                scene.SpriteSetIndex < 0 ? null : SpriteTilesLabel(scene.SpriteSetIndex),
                scene.SpriteTiles.Length,
                hardware.VramWriteCommand(checked((ushort)(hardware.SpritePatternsVramAddress + (scene.SpriteFirstTile * hardware.TileBytes)))));
            EmitTransfer(
                context,
                ColorsLabel(scene.Id),
                scene.Colors.Length,
                hardware.CramWriteCommand);
        }
    }

    private static void EmitWordOrZero(IZ80FamilyCodeBuilder builder, string? label)
    {
        if (label is null)
        {
            builder.Emit(0x00, 0x00);
            return;
        }

        builder.EmitLabelLowByte(label);
        builder.EmitLabelHighByte(label);
    }

    private static void EmitTransfer(MasterSystemLoweringContext context, string? source, int length, ushort command)
    {
        var builder = context.Builder;
        builder.Emit((byte)(source is null ? 0 : RequireBank(context, source)));
        if (source is null)
        {
            builder.Emit(0x00, 0x00);
        }
        else
        {
            builder.EmitLabelLowByte(source);
            builder.EmitLabelHighByte(source);
        }

        builder.Emit((byte)length, (byte)(length >> 8), (byte)command, (byte)(command >> 8));
    }

    // A program that activates worlds is banked, so every source sits in a data bank.
    private static int RequireBank(MasterSystemLoweringContext context, string label)
    {
        if (context.RomData.TryGetPlacement(label, out var bank, out _) && bank != 0)
        {
            return bank;
        }

        throw new InternalCompilerError($"Master System scene data '{label}' must live in a data bank.");
    }

    private void RequireScenes(MasterSystemLoweringContext context, FunctionCall call, string operationName)
    {
        if (!IsUsed)
        {
            throw Diagnostics.Error(
                call.Span,
                DiagnosticCodes.SdkOperationTarget,
                $"Target '{context.Hardware.Profile.Id}' lowers '{operationName}' only over SceneAsset scenes: declare them with 'SceneAsset Name = Scene.Load(\"map.tmj\");'.");
        }
    }

    private MasterSystemCompiledWorld ResolveScene(MasterSystemLoweringContext context, FunctionCall call, string operationName)
    {
        RequireScenes(context, call, operationName);
        var function = context.Functions.TryGetValue(call.Name, out var found)
            ? found
            : throw new InternalCompilerError($"Unknown Master System activation function '{call.Name}'.");
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, context.Intrinsics, resourceDeclarations: context.ResourceDeclarations);
        var symbol = resolved.CompileTimeOperands.Single().Identifier
                     ?? throw new InternalCompilerError($"Master System '{call.Name}' requires a compile-time SceneAsset handle.");
        foreach (var scene in video.ActivatedWorlds)
        {
            if (string.Equals(scene.Symbol, symbol, StringComparison.Ordinal))
            {
                return scene;
            }
        }

        throw new InternalCompilerError($"Unknown Master System SceneAsset '{symbol}'.");
    }

    private static string DescriptorLabel(int id) => $"world_activation_world{id}";

    private static string PatternsLabel(int id) => $"world{id}_patterns";

    private static string NameTableLabel(int id) => $"world{id}_name_table";

    private static string SpritePalettePatternsLabel(int id) => $"world{id}_sprite_palette_patterns";

    private static string SpriteTilesLabel(int setIndex) => $"world_sprite_tiles_{setIndex}";

    private static string ColorsLabel(int id) => $"world{id}_colors";
}
