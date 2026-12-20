namespace RetroSharp.GameBoy;

/// <summary>
/// Which of its two tile maps the background shows, published in a frame wait's vertical blank with the sprites, so no
/// frame is without a picture: the first, at <see cref="GameBoyPageBand.FirstMap"/>, with the scroll shadow, or the
/// second, the window's (#1225), from its row under the window's rows, unscrolled. A library that chooses between them
/// at run time (<see cref="Lowering.GameBoySecondMap"/>) calls these in place of the
/// scroll shadow's publication. A program whose second map shows from a scanline down splits the background with two
/// interrupts (<see cref="GameBoyPageBand"/>). A program that may turn the window off over the second map's rows has
/// the window's rows reach the screen's last, map rows 18 and 19 under the window's; the first map shows with the
/// window on.
/// </summary>
internal sealed class GameBoyMapPublication(GbBuilder builder, GameBoyFramePlan framePlan, int windowRows)
{
    // LCDC bit 3: the background shows the second map.
    private const byte SecondMapLcdc = 0x08;

    // What choosing the window adds to the publication in a program that may turn it off: the test the extension gives,
    // which the hook's contract bounds at 24 T-cycles, and LCDC's bit 5 set and, not jumped over, cleared, 8 + 8 + 8.
    internal const long WindowChoiceTCycles = 16 + 8 + 8 + 8 + 8;

    // The publication's longest path in a program that chooses the map at run time: the extension's choice, read of
    // LCDC included, which the hook's contract bounds at 92 T-cycles (GameBoySecondMap), then LCDC, 32, and the
    // scroll shadow, 56; the second map's longest takes 168.
    internal const long PublicationTCycles = 180;

    // The same in a program that splits the background, whose longest path is the split's: the choice with IE's read,
    // bounded at 112 T-cycles, the split's line, read (16, bounded by EmitPublishSecondMap's contract) and published,
    // 44, then LCDC, 32, the scroll shadow, published and kept, 88, and the interrupts, 48; before it, the vertical
    // blank's interrupt.
    internal const long SplitPublicationTCycles = 112 + 44 + 32 + 88 + 48 + GameBoyPageBand.VBlankHandlerTCycles;

    // Whether the background may show the second map.
    private bool ShowsSecondMap => framePlan.ShowsSecondMap;

    // Whether the program splits the background at a scanline.
    private bool Splits => framePlan.SplitsMap;

    // The second map's first row the background shows, under the window's rows.
    private int SecondMapFirstRow => windowRows;

    /// <summary>
    /// The boot of a program that splits the background: STAT's interrupt comes where LY reaches LYC, no interrupt is
    /// enabled until a split shows, and the CPU takes those that are.
    /// </summary>
    internal void EmitSplitInitialization()
    {
        if (!Splits)
        {
            return;
        }

        builder.LoadAImmediate(GameBoyPageBand.StatLycSource);
        builder.StoreHighRamA(GameBoyPageBand.Stat);
        builder.Emit(0xFB); // EI
    }

    /// <summary>
    /// NZ where the background shows the second map at some line, Z where it shows the first at every line; in a
    /// program that splits the background, a jump to <paramref name="shown"/> where LCDC shows the second map, as the
    /// vertical blank's interrupt clears its bit while a split shows. Clobbers A.
    /// </summary>
    internal void EmitSecondMapShownToFlags(string shown)
    {
        builder.LoadHighRamA(0x40); // LDH A,(LCDC)
        builder.AndImmediate(SecondMapLcdc);
        if (Splits)
        {
            builder.JumpRelative(0x20, shown); // JR NZ
            builder.LoadHighRamA(GameBoyPageBand.InterruptEnable);
            builder.OrAFromA();
        }
    }

    /// <summary>
    /// The first map at every line, with the scroll shadow and, in a program that may turn it off, the window on; the
    /// split's interrupts off. Clobbers A.
    /// </summary>
    internal void EmitPublishFirstMap()
    {
        if (Splits)
        {
            builder.XorA();
            builder.StoreHighRamA(GameBoyPageBand.InterruptEnable);
        }

        builder.LoadHighRamA(0x40); // LDH A,(LCDC)
        if (framePlan.TurnsWindowOff)
        {
            builder.Emit(0xCB, 0xEF); // SET 5,A: the window
        }

        builder.AndImmediate(0xFF ^ SecondMapLcdc);
        builder.StoreHighRamA(0x40);
        GameBoyRomBuilder.EmitPublishScrollShadow(builder);
    }

    /// <summary>
    /// The second map from its row under the window's, over the whole screen or, in a program that splits the
    /// background, below the line <paramref name="emitLineToA"/> leaves in A ($FF for none, the whole screen), the first
    /// map above it with the scroll shadow, kept for the vertical blank's interrupt; in a program that may turn the
    /// window off, the window off where <paramref name="emitWindowOffToFlags"/> leaves NZ and on where it leaves Z. Ends
    /// in a jump to <paramref name="done"/>. Clobbers A.
    /// </summary>
    internal void EmitPublishSecondMap(Action emitLineToA, Action emitWindowOffToFlags, string done)
    {
        if (Splits)
        {
            var whole = builder.CreateLabel("map_publish_whole");
            emitLineToA();
            builder.Emit(0x3C); // INC A
            builder.JumpRelative(0x28, whole); // JR Z: no line, the whole screen, with A 0 for IE
            builder.Emit(0x3D); // DEC A
            builder.StoreHighRamA(GameBoyPageBand.Lyc);
            EmitLoadLcdcWithWindow(emitWindowOffToFlags);
            builder.AndImmediate(0xFF ^ SecondMapLcdc);
            builder.StoreHighRamA(0x40);
            builder.LoadA(GameBoyRuntimeMemoryLayout.VBlankScroll.X);
            builder.StoreHighRamA(0x43); // SCX
            builder.StoreA(GameBoyRuntimeMemoryLayout.BackgroundSplit.Scroll);
            builder.LoadA(GameBoyRuntimeMemoryLayout.VBlankScroll.Y);
            builder.StoreHighRamA(0x42); // SCY
            builder.StoreA(GameBoyRuntimeMemoryLayout.BackgroundSplit.Scroll + 1);
            // A request left from before the split showed would change to the second map at once.
            builder.XorA();
            builder.StoreHighRamA(GameBoyPageBand.InterruptFlags);
            builder.LoadAImmediate(GameBoyPageBand.BandInterrupts);
            builder.StoreHighRamA(GameBoyPageBand.InterruptEnable);
            builder.JumpRelative(0x18, done); // JR
            builder.Label(whole);
            builder.StoreHighRamA(GameBoyPageBand.InterruptEnable);
        }

        EmitLoadLcdcWithWindow(emitWindowOffToFlags);
        builder.Emit(0xF6, SecondMapLcdc); // OR n
        builder.StoreHighRamA(0x40);
        builder.XorA();
        builder.StoreHighRamA(0x43); // SCX
        builder.LoadAImmediate(GameBoyPageBand.PageScrollY(SecondMapFirstRow));
        builder.StoreHighRamA(0x42); // SCY
        builder.JumpRelative(0x18, done); // JR
    }

    /// <summary>
    /// With A = LCDC: the split's interrupts off, in a program that splits the background, and A = LCDC with the first
    /// map at every line and, in a program that may turn it off, the window on. Clobbers the flags.
    /// </summary>
    internal void EmitFirstMapLcdcFromA()
    {
        if (Splits)
        {
            builder.XorA();
            builder.StoreHighRamA(GameBoyPageBand.InterruptEnable);
            builder.LoadHighRamA(0x40); // LCDC
        }

        if (ShowsSecondMap)
        {
            builder.Emit(0xCB, 0x9F); // RES 3,A
        }

        if (framePlan.TurnsWindowOff)
        {
            builder.Emit(0xCB, 0xEF); // SET 5,A: the window
        }
    }

    // A = LCDC, for the publication of the second map: in a program that may turn the window off, with the window off
    // where the library's test leaves NZ and on elsewhere. Clobbers the flags.
    private void EmitLoadLcdcWithWindow(Action emitWindowOffToFlags)
    {
        if (!framePlan.TurnsWindowOff)
        {
            builder.LoadHighRamA(0x40); // LDH A,(LCDC)
            return;
        }

        var shown = builder.CreateLabel("map_publish_window");
        emitWindowOffToFlags();
        builder.LoadHighRamA(0x40); // LDH A,(LCDC), which keeps the flags
        builder.Emit(0xCB, 0xEF); // SET 5,A: the window
        builder.JumpRelative(0x28, shown); // JR Z: the window shows
        builder.Emit(0xCB, 0xAF); // RES 5,A: no window over the second map
        builder.Label(shown);
    }
}
