namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

// The SDK timers select frames. All roots in one Tiled map have the same
// dimensions. Compare against the last uploads, resuming after a full queue.
internal sealed class MegaDriveAnimations
{
    public const int Clocks = 2000;
    private readonly Vdp video;
    private readonly Cartridge rom;
    private readonly RamField cursor, queue, shown, lastWord;

    public MegaDriveAnimations(MegaDriveRoom[] scenes, Vdp video)
    {
        this.video = video;
        rom = video.Rom;
        var ram = new RamBlockFields("animation");
        cursor = ram.Field(2, name: "cursor");
        lastWord = ram.Field(2, name: "lastWord");
        queue = ram.Field(scenes.Max(Capacity) * 8 + 2, name: "queue");
        shown = ram.Field(scenes.Max(scene => scene.Timing.Count), name: "shown");
        video.Reserve(ram);
        video.ExtraClocks += Clocks;
    }

    private static int Capacity(MegaDriveRoom scene)
    {
        var timing = scene.Timing;
        return timing.UploadsTogether ? timing.Count :
            (timing.TilesPerVBlank + SdkTileAnimationPlan.BeginCharge) / (timing.TileCounts[0] + SdkTileAnimationPlan.BeginCharge);
    }

    public void Initialize(MegaDriveRoom scene)
    {
        rom.Instruction(0x4278, cursor);
        for (int i = 0; i < scene.Timing.Count; i++) rom.Instruction(0x4238, shown + i);
    }

    public void Data(MegaDriveRoom scene)
    {
        if (scene.Frames.Count == 0) return;
        int bytes = scene.Timing.TileCounts[0] * 32;
        rom.Label(scene.Label("offsets"));
        int offset = 0;
        int pattern = scene.FirstPattern * 32;
        foreach (var frames in scene.Frames)
        {
            rom.Instruction(Vdp.WriteCommand(pattern), pattern >> 14);
            pattern += bytes;
            rom.Instruction(offset >> 16, offset);
            offset += frames.Length;
        }
        rom.Label(scene.Label("frames"));
        foreach (var frames in scene.Frames) rom.Data(frames);
    }

    public void Prepare(SdkProgramIndex program, Func<string, int> address, Action<Action<MegaDriveRoom>> forActive)
    {
        rom.Instruction(0x4278, queue);
        forActive(scene =>
        {
            if (scene.Frames.Count != 0) Stage(scene, program, address);
        });
    }

    private void Stage(MegaDriveRoom scene, SdkProgramIndex program, Func<string, int> address)
    {
        int count = scene.Timing.Count, bytes = scene.Timing.TileCounts[0] * 32;
        rom.Instruction(0x31FC, bytes / 2 - 1); rom.Word(lastWord);
        string Field(string name) => SdkAnimationTimers.Field(program.Declarations, name)!;
        rom.Instruction(0x49F8, queue);
        rom.Instruction(0x4A38, address(Field("paused")));
        var paused = rom.Branch(0x6600);
        rom.Instruction(0x45F8, address(LocalDeclarations.IndexedElementName(Field("frame"), 0)));
        rom.Instruction(0x47F8, shown);
        rom.Reference(0x4BF9, scene.Label("offsets"));
        rom.Instruction(0x3038, cursor);
        rom.Word(0x3F02);
        rom.Word(0x7400 | (count - 1));
        var scan = rom.Here();
        rom.Word(0x7200);
        rom.Instruction(0x1232, 0); // MOVE.B (A2,D0.W),D1
        rom.Instruction(0xB233, 0);
        var same = rom.Branch(0x6700);
        rom.Instruction(0x1781, 0);
        rom.Instruction(0xC2FC, bytes);
        rom.Word(0xE748); // slot * 8
        rom.Instruction(0x28F5, 0); // MOVE.L (A5,D0.W),(A4)+
        rom.Instruction(0xD2B5, 4); // ADD.L 4(A5,D0.W),D1
        rom.Word(0xE648);
        rom.Reference(0xD2BC, scene.Label("frames")); // ADD.L #frames,D1
        rom.Word(0x28C1);
        rom.Label(same);
        rom.Word(0x5240);
        rom.Instruction(0x0C40, count);
        var more = rom.Branch(0x6600);
        rom.Word(0x7000);
        rom.Label(more);
        rom.Instruction(0x31C0, cursor);
        rom.Instruction(0xB8FC, queue + Capacity(scene) * 8);
        rom.Dbcc(0x57CA, scan);
        rom.Word(0x341F);
        rom.Label(paused);
        rom.Word(0x4254);
    }

    public void Upload()
    {
        rom.Instruction(0x49F8, queue);
        var next = rom.Here();
        rom.Word(0x301C);
        var done = rom.Branch(0x6700);
        rom.Word(0x3280);
        rom.Word(0x329C);
        rom.Word(0x245C); // MOVEA.L (A4)+,A2
        video.Copy(lastWord);
        rom.Branch(0x6000, next);
        rom.Label(done);
    }
}
