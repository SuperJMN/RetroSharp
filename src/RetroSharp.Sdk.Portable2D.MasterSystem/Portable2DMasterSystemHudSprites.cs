namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;
using Sprites = RetroSharp.MasterSystem.Lowering.MasterSystemLoweringMemory.Sprites;

/// <summary>
/// The HUD drawn with sprites (#3241), in a program whose camera scrolls the map: the VDP scrolls the background whole,
/// so no background row stays still under it. The HUD takes the first <see cref="SpritesCount"/> hardware sprites, 8 a row,
/// before any draw site, so they come first in the sprite table and a full line drops an actor, by the pool's rotation,
/// never a glyph. At each frame wait, before the vertical blank publishes the table, <see cref="EmitDrawCall"/> walks each
/// HUD row's kept cells (<see cref="SdkKeptCells"/>), which hold the glyphs' background tiles and the blank background's, 0,
/// and writes a sprite at the cell for each glyph, its tile the glyph's sprite tile. A line shows 8 sprites, so a row draws
/// at most 8: each row's walk starts at the column its cursor holds, and one that fills 8 and meets another glyph leaves the
/// cursor at it, so a row of more glyphs shows the others on the next frame, and none stays unseen; a row that goes all around
/// hides the slots it leaves. The HUD's sprites are its own: the draws take the table's entries after them
/// (<see cref="SpriteDrawTarget.Reserved"/>), so they stay as the last walk left them, and a frame wait walks the rows only
/// after a print to them, which may have changed their cells (<see cref="Portable2DMasterSystemRam.HudSpritesBlock.Drawn"/>, #4515,
/// #4517), or while a row rotates. Its cursors and that byte are a RAM block it reserves (<see cref="Portable2DMasterSystemRam"/>).
/// </summary>
internal sealed class Portable2DMasterSystemHudSprites
{
    private const string DrawLabel = "hud_sprites";

    private readonly Portable2DMasterSystemBackgroundSetup setup;
    private readonly Portable2DMasterSystemRam ram;
    private readonly Portable2DMasterSystemScenePage page;

    private readonly SdkHud hud;
    private readonly int perRow;
    private readonly SdkKeptCells kept;

    internal Portable2DMasterSystemHudSprites(Portable2DMasterSystemBackgroundSetup setup, Portable2DMasterSystemRam ram, IZ80FamilyRamAllocator ramAllocator, Portable2DMasterSystemScenePage page)
    {
        this.setup = setup;
        this.ram = ram;
        this.page = page;
        hud = setup.StaticSetup.Hud;
        perRow = PerRow(setup.Profile);
        kept = setup.KeptCells;
        if (IsUsed)
        {
            ram.ReserveHudSprites(ramAllocator, hud.Rows);
        }
    }

    /// <summary>Whether the program draws its HUD with sprites.</summary>
    internal bool IsUsed => setup.StaticSetup.Hud.Sprites;

    /// <summary>The hardware sprites the HUD reserves, the first of the table; none without a HUD of sprites.</summary>
    internal int SpritesCount => setup.Image.ReservedSpriteCount;

    /// <summary>The first hardware sprites the HUD takes, before every draw.</summary>
    internal static Sdk2DReservedSprites ReservationOf(MasterSystemProfile profile, SdkHud hud) =>
        hud.Sprites ? new(hud.Rows * PerRow(profile), "the HUD drawn with sprites") : Sdk2DReservedSprites.None;

    /// <summary>The sprites a line of <paramref name="profile"/> shows, and so a HUD row draws at most.</summary>
    internal static int PerRow(MasterSystemProfile profile) => profile.Capabilities.MaxSpritesPerScanline;

    /// <summary>
    /// The build report's account of the HUD of <paramref name="setup"/>: sprites, the first of the table, under a camera
    /// that scrolls the map, with the RAM its kept cells, two bytes each, its cursors, one a row, and the byte that says it
    /// is drawn take, and the sprite tiles of the glyphs it can show (#4248); the screen's last background rows otherwise.
    /// </summary>
    internal static BuildReportHud? Report(Portable2DMasterSystemBackgroundSetup setup)
    {
        var hud = setup.StaticSetup.Hud;
        var bytes = (setup.KeptCells.HudCells * SdkKeptCells.CellBytes) + hud.Rows + 1;
        var glyphs = setup.Video.HudGlyphs.Count;
        var tiles = glyphs == 0 ? "" : $", and the {glyphs} glyphs its prints can show take sprite tiles {setup.Video.HudGlyphs.FirstTile} to {setup.Video.HudGlyphs.FirstTile + glyphs - 1}";
        return hud.Sprites
            ? hud.Report(
                "sprites, at screen rows",
                $"the camera scrolls the map and the {setup.Profile.DisplayName}'s background scrolls whole, so no background row stays still: "
                + $"the HUD is the first {setup.Image.ReservedSpriteCount} sprites of the sprite table, {PerRow(setup.Profile)} a row, which a line shows first, and its cells and their rotation take {bytes} bytes of RAM{tiles}")
            : hud.Report();
    }

    /// <summary>The frame wait's drawing of the HUD's sprites into the sprite table's shadow, before the vertical blank.</summary>
    internal void EmitDrawCall(IZ80FamilyCodeBuilder builder)
    {
        if (IsUsed)
        {
            builder.JumpAbsolute(0xCD, DrawLabel); // CALL
        }
    }

    /// <summary>
    /// The routine that draws the HUD's rows, each with its own walk, in the fixed region, once a print may have changed
    /// their cells: with <see cref="Portable2DMasterSystemRam.HudSpritesBlock.Drawn"/> set it returns at once; otherwise it sets it and walks every row,
    /// and a row that rotates clears it again, so the next frame walks on.
    /// </summary>
    internal void EmitRoutine(MasterSystemLoweringContext context)
    {
        if (!IsUsed)
        {
            return;
        }

        var builder = context.Builder;
        var hiddenY = context.Hardware.HiddenSpriteY;
        var drawn = ram.HudSprites.Required().Drawn;
        var covered = builder.CreateLabel($"{DrawLabel}_covered");
        builder.Label(DrawLabel);
        if (page.CoversHud)
        {
            builder.LoadA(ram.ScenePage.Required().Hud);
            builder.OrAFromA();
            builder.JumpAbsolute(0xC2, covered); // JP NZ: past the rows' walks
        }

        builder.LoadA(drawn);
        builder.OrAFromA();
        builder.Emit(0xC0); // RET NZ: no print since the last walk that showed every glyph
        builder.IncrementA();
        builder.StoreA(drawn);
        for (var row = 0; row < hud.Rows; row++)
        {
            EmitRow(builder, hiddenY, row);
        }

        builder.Emit(0xC9); // RET
        if (page.CoversHud)
        {
            // While the name table's rows under the HUD are a page's (#4282) the HUD shows nothing: its slots are
            // hidden, and it draws whole again, from its kept cells, once they are the scene's.
            var hide = builder.CreateLabel($"{DrawLabel}_hide");
            builder.Label(covered);
            builder.XorA();
            builder.StoreA(drawn);
            builder.LoadHl(Sprites.YTableStart);
            builder.LoadAImmediate(hiddenY);
            builder.Emit(0x06, checked((byte)SpritesCount)); // LD B,n
            builder.Label(hide);
            builder.StoreAToHl();
            builder.Emit(0x2C); // INC L
            builder.DecrementBJumpIfNotZero(hide);
            builder.Emit(0xC9); // RET
        }
    }

    // One HUD row: HL = its kept cell at the cursor's column, C = that column, B = the cells left to visit, D = the next
    // slot of its 8. A glyph's sprite takes the slot's Y, X and tile in the shadow; a ninth glyph leaves the cursor at it
    // and the HUD to be drawn again, and a walk all around leaves the cursor where it was and hides the slots past the
    // row's last glyph.
    private void EmitRow(IZ80FamilyCodeBuilder builder, byte hiddenY, int row)
    {
        var columns = kept.Screen.Width;
        var block = ram.HudSprites.Required();
        var first = ram.TextCells.Required().Cells + ((kept.HudFirst + (row * columns)) * SdkKeptCells.CellBytes);
        var cursor = (ushort)(block.Cursors + row);
        var slot = row * perRow;
        var line = ((hud.Top + row) * 8) + setup.Profile.WindowY - 1; // the VDP draws a sprite on the line after its Y
        var offset = (setup.Video.HudGlyphs.FirstTile - setup.Image.GlyphFirstTile) & 0xFF;
        var loop = builder.CreateLabel($"{DrawLabel}_loop");
        var next = builder.CreateLabel($"{DrawLabel}_next");
        var inside = builder.CreateLabel($"{DrawLabel}_inside");
        var full = builder.CreateLabel($"{DrawLabel}_full");
        var hide = builder.CreateLabel($"{DrawLabel}_hide");
        var store = builder.CreateLabel($"{DrawLabel}_store");
        builder.LoadA(cursor);
        builder.LoadCFromA();
        builder.AddAFromA();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(checked((ushort)first));
        builder.AddHlDe(); // HL = the cursor's cell
        builder.Emit(0x06, checked((byte)columns)); // LD B,n
        builder.LoadDImmediate(checked((byte)slot));
        builder.Label(loop);
        builder.Emit(0x7E); // LD A,(HL): the cell's tile
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, next); // JR Z: the blank background
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.CompareImmediate(checked((byte)(slot + perRow)));
        builder.JumpRelative(0x30, full); // JR NC: the row has drawn 8
        builder.PushHl();
        builder.LoadHImmediate(Sprites.ShadowPage);
        builder.Emit(0x6A); // LD L,D: the slot's Y
        builder.Emit(0x36, checked((byte)line)); // LD (HL),n
        builder.AddAFromA();
        builder.AddAImmediate(checked((byte)(Sprites.XPatternTableStart & 0xFF)));
        builder.LoadLFromA(); // the slot's X and tile
        builder.LoadAFromC();
        builder.Emit(0x87, 0x87, 0x87); // ADD A,A three times: the column's X
        builder.AddAImmediate(checked((byte)setup.Profile.WindowX));
        builder.StoreAToHl();
        builder.Emit(0x2C); // INC L
        builder.Emit(0x7B); // LD A,E
        builder.AddAImmediate(checked((byte)offset)); // the glyph's sprite tile
        builder.StoreAToHl();
        builder.PopHl();
        builder.Emit(0x14); // INC D
        builder.Label(next);
        builder.Emit(0x23, 0x23, 0x0C); // INC HL; INC HL; INC C
        builder.LoadAFromC();
        builder.CompareImmediate(checked((byte)columns));
        builder.JumpRelative(0x20, inside); // JR NZ
        builder.Emit(0x0E, 0x00); // LD C,0: the row's first cell
        builder.LoadHl(checked((ushort)first));
        builder.Label(inside);
        builder.DecrementBJumpIfNotZero(loop); // a walk all around ends at the column it started at
        builder.LoadHImmediate(Sprites.ShadowPage);
        builder.Label(hide);
        builder.LoadAFromD();
        builder.CompareImmediate(checked((byte)(slot + perRow)));
        builder.JumpRelative(0x30, store); // JR NC: the row's last slot is past
        builder.Emit(0x6A); // LD L,D: the slot's Y
        builder.Emit(0x36, hiddenY); // LD (HL),n
        builder.Emit(0x14); // INC D
        builder.JumpRelative(0x18, hide); // JR
        builder.Label(full);
        builder.XorA();
        builder.StoreA(block.Drawn); // the next frame draws the glyphs this one left
        builder.Label(store);
        builder.LoadAFromC();
        builder.StoreA(cursor); // the next frame starts at this glyph
    }
}
