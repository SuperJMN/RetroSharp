namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    private SdkSpriteEffectPalette effects = SdkSpriteEffectPalette.None;
    private readonly Dictionary<string, int> effectOffsets = [];
    private RamField asked, level;
    private int effectStart, effectCount;
    private byte[] effectColors = [];

    // A sprite selects one bank. Its effect copy uses the same free entries in every room.
    private void PlanEffects(PalettePlan palette, PalettePlan[] palettes, List<byte> tiles)
    {
        var draws = plans.Program.ReachableOperations;
        var sprites = plans.Setup.SpriteEffectSprites(draws);
        effects = SdkSpriteEffectPalette.None;
        if (sprites.Count == 0) return;
        int Color(int bank, int index) => palette.Palettes[bank].HardwareColors[index]!.Value.Id;
        var colors = sprites.SelectMany(sprite => palette.AssignmentFor(sprite).Colors.Values)
            .Select(entry => Color(entry.Palette, entry.Entry)).Distinct().ToList();
        effectCount = colors.Count;
        var used = palettes.Append(palette).SelectMany(plan => plan.Palettes)
            .SelectMany(bank => bank.HardwareColors.Select((color, i) => color == null ? 0 : bank.Index * 16 + i)).ToHashSet();
        used.UnionWith(LogicalColors().Select(color => color.Bank * 16 + color.Entry));
        effectStart = Enumerable.Range(0, 4).SelectMany(bank => Enumerable.Range(1, Math.Max(0, 16 - effectCount))
            .Select(i => bank * 16 + i)).FirstOrDefault(start => !Enumerable.Range(start, effectCount).Any(used.Contains));
        int copies = sprites.Sum(sprite => patterns[sprite].Frames * patterns[sprite].Tiles);
        int largestMap = rooms.Select(scene => scene.Patterns.Length / 32).DefaultIfEmpty().Max();
        effects = plans.Setup.SpriteEffectColors(draws, Target.Name, Capabilities,
            effectStart == 0 || effectCount == 0 ? "no palette has enough free colors in every room. Reduce the colors used by the art."
            : tiles.Count / 32 + largestMap + copies >= Vdp.PatternCount ? "the effect copies do not fit in video memory. Use fewer sprite frames."
            : null);
        if (!effects.Shows) return;

        effectColors = new byte[8 * effectCount];
        for (int step = 0; step < 4; step++)
        for (int i = 0; i < effectCount; i++)
        {
            int Channel(int shift) => step == 3 ? 7 : Math.Min(7, ((colors[i] >> shift) & 7) + step * 2);
            MegaDriveRoom.WriteColor(effectColors, (step * effectCount + i) * 2, Channel(6) << 6 | Channel(3) << 3 | Channel(0));
        }

        effectOffsets.Clear();
        foreach (var sprite in sprites)
        {
            var pattern = patterns[sprite];
            int first = pattern.Pieces[0].Tile;
            int start = tiles.Count / 32 + 1;
            int length = pattern.Frames * pattern.Tiles;
            effectOffsets.Add(sprite, (effectStart / 16 << 13 | start) - first);
            int Entry(int pixel) => pixel == 0 ? 0 : effectStart % 16 + colors.IndexOf(Color(first >> 13, pixel));
            foreach (var pair in tiles.GetRange(((first & 0x7FF) - 1) * 32, length * 32))
                tiles.Add((byte)(Entry(pair >> 4) << 4 | Entry(pair & 15)));
        }
    }

    private void Recolor(M68kOperands operands, SpriteDraw draw)
    {
        operands.Byte(draw.FlipY == null ? 6 : 7, 1);
        rom.Instruction(0x0C01, SdkSpriteEffectPalette.Flash);
        var glow = rom.Branch(0x6600);
        Ask(SdkSpriteEffectPalette.AskedFlash);
        var apply = rom.Branch(0x6000);
        rom.Label(glow);
        rom.Instruction(0x0C01, SdkSpriteEffectPalette.Glow);
        var normal = rom.Branch(0x6600);
        Ask(SdkSpriteEffectPalette.AskedGlow);
        rom.Label(apply);
        rom.Instruction(0x0640, effectOffsets[draw.SpriteId]);
        rom.Label(normal);

        void Ask(int bit)
        {
            rom.Instruction(0x0038, bit); // ORI.B
            rom.Word(asked);
        }
    }

    private RamField rows, fade, repaint;

    // One CRAM image per level. Each component occupies an even nibble (0000BBB0, GGG0RRR0).
    // For sprites the four lightenings are contiguous within each screen level.
    private static byte[] FadeRows(byte[] colors)
    {
        var result = new byte[9 * colors.Length];
        for (int step = 0; step < 9; step++)
        for (int i = 0; i < colors.Length; i++)
        {
            int Channel(int nibble) => step == 8 ? 14 : Math.Max(0, (nibble & 14) - 2 * step);
            result[step * colors.Length + i] = (byte)(Channel(colors[i]) | (i % 2 == 0 ? 0 : Channel(colors[i] >> 4) << 4));
        }
        return result;
    }

    private void SelectRow(int stride)
    {
        rom.Word(0x7000);
        rom.Instruction(0x1038, fade);
        rom.Instruction(0xC0FC, stride);
        rom.Word(0xD4C0); // ADDA.W D0,A2
    }

    private void ScreenRow()
    {
        rom.Instruction(0x2478, rows);
        SelectRow(art.Colors.Length);
    }

    private void UploadScreen()
    {
        video.Register(0xC000); video.Register(0);
        ScreenRow();
        video.Copy(art.Colors.Length);
        if (!video.HasPaletteWrites) rom.Instruction(0x4238, repaint);
    }

    private void UploadEffect()
    {
        video.Register(0xC000 | effectStart * 2);
        video.Register(0);
        rom.Word(0x7000);
        rom.Instruction(0x1038, level);
        rom.Instruction(0xC0FC, effectCount * 2);
        rom.Reference(0x45F9, "$effectColors");
        rom.Word(0xD4C0); // ADDA.W D0,A2
        if (plans.Setup.ScreenEffects) SelectRow(effectColors.Length);
        video.Copy(effectCount * 2);
    }
}
