namespace RetroSharp.MegaDrive;

using System.Buffers.Binary;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

// A flat cartridge. Short branches have fixed widths. An inverted branch
// skips an absolute JMP when the destination can be arbitrarily far away.
public sealed class Cartridge(int origin) : IFunctionCopies, ICodeLabels
{
    internal const int Fault = 0x8000;
    internal const int Stack = 0xFFFC;
    internal const int RamStart = 0x200001;
    internal static readonly Sdk.BatteryRamCartridge Battery = new("Mega Drive", "rom+sram",
        "The program accesses battery-backed RAM on the odd byte lane starting at $200001.", 8192);
    private const int Start = 0x200;
    private readonly List<byte> bytes = new(new byte[origin]);
    private readonly List<BuildReportMark> marks = [];
    private readonly Dictionary<string, int> labels = [];
    private readonly List<(int At, string Label)> links = [];
    private readonly List<(int Pc, string Label, bool Wide)> branches = [];
    private readonly List<(int Segment, int Start)> runs = [(0, origin)];
    private readonly CodeOwnerTracker tracker = new();
    private int serial;

    public static string BodyLabel(string name) => "$" + Sdk.SdkSubroutineBody.Label(name);
    string ICodeLabels.CreateLabel(string prefix) => NewLabel(prefix);
    public string NewLabel(string prefix) => "$" + prefix + "." + serial++;
    public void Mark(string kind) => marks.Add(new(kind, null, bytes.Count));
    public void Label(string name) => labels.Add(name, bytes.Count);
    public void Begin(string owner) => runs.Add((tracker.Begin(owner), bytes.Count));
    public void EnterCopy(string function) => runs.Add((tracker.EnterCopy(function), bytes.Count));
    public void LeaveCopy(string function) => runs.Add((tracker.LeaveCopy(function), bytes.Count));

    public void Data(byte[] data) => bytes.AddRange(data);

    public void AlignWord()
    {
        if ((bytes.Count & 1) != 0) bytes.Add(0);
    }

    public void Word(int value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }

    public void Instruction(int opcode, int extension)
    {
        Word(opcode);
        Word(extension);
    }

    public void Reference(int opcode, string label)
    {
        Word(opcode);
        Address(label);
    }

    public void Address(string label)
    {
        links.Add((bytes.Count, label));
        Instruction(0, 0);
    }

    public string Here()
    {
        var label = NewLabel("loop");
        Label(label);
        return label;
    }

    public string Branch(int opcode)
    {
        var target = NewLabel("skip");
        Branch(opcode, target);
        return target;
    }

    public void Branch(int opcode, string target)
    {
        Word(opcode);
        branches.Add((bytes.Count, target, false));
    }

    public void Dbcc(int opcode, string target)
    {
        Word(opcode);
        branches.Add((bytes.Count, target, true));
        Word(0);
    }

    public void JumpUnless(int skipOpcode, string target)
    {
        var skip = Branch(skipOpcode);
        Reference(0x4EF9, target);
        Label(skip);
    }

    public void Stop() => Branch(0x6000, Here());

    public const int PsgPort = 0xC00011;

    public void Boot()
    {
        Label("$reset");
        Instruction(0x46FC, 0x2700); // MOVE #$2700,SR
        Instruction(0x1039, 0x00A1); Word(1); // MOVE.B $A10001,D0
        Instruction(0x0200, 15); // hardware revision
        var unlocked = Branch(0x6700); // BEQ past TMSS
        Word(0x23FC); Instruction(0x5345, 0x4741); Instruction(0x00A1, 0x4000); // 'SEGA' -> $A14000
        Label(unlocked);
        // The PSG can power up audible even in a program without sound.
        for (int channel = 0; channel < 4; channel++)
        {
            Instruction(0x13FC, 0x9F | channel << 5); // MOVE.B #attenuation,$C00011
            Instruction(PsgPort >> 16, PsgPort);
        }
        Instruction(0x4238, Fault); // CLR.B
    }

    public MegaDriveImage Link(IReadOnlyList<MegaDriveVariable> variables, IReadOnlyList<CompilerStorageSlot> slots,
        IEnumerable<BuildReportSection> sections, IEnumerable<Sdk.CompilerGeneratedRomTable> tables, Sdk.BatteryRamUse? battery = null)
    {
        Begin(BuildReportOwners.Runtime);
        Label("$exception");
        Instruction(0x11FC, 1); Word(Fault); // MOVE.B #1,Fault.W
        Stop();

        var codeEnd = bytes.Count;
        foreach (var table in tables.Where(table => links.Any(link => link.Label == "$" + table.Label)))
        {
            Label("$" + table.Label);
            bytes.AddRange(table.Data);
        }

        if (battery != null && bytes.Count > RamStart - 1)
            throw Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.TargetCapacityExceeded,
                $"Mega Drive program needs {bytes.Count} bytes. Reduce it to 2 MiB to leave room for battery-backed RAM at $200001.");
        if (bytes.Count > 0x400000)
        {
            throw Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.TargetCapacityExceeded,
                $"Mega Drive program needs {bytes.Count} bytes. Reduce it to fit a 4 MiB cartridge.");
        }

        var rom = new byte[Math.Max(0x8000, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)bytes.Count))];
        bytes.CopyTo(rom);
        foreach (var (at, label) in links) Long(at, labels[label]);
        // The 68000 counts from the end of the opcode, including for DBcc.
        // A zero byte would select a word extension on Bcc and BRA.
        foreach (var (pc, label, wide) in branches)
        {
            int distance = labels[label] - pc;
            if (wide ? distance != (short)distance : distance == 0 || distance != (sbyte)distance)
                throw new InternalCompilerError($"68000 branch at {pc - 2:X} cannot reach {label} ({distance} bytes).");
            if (wide) BinaryPrimitives.WriteInt16BigEndian(rom.AsSpan(pc), (short)distance);
            else rom[pc - 1] = (byte)distance;
        }
        Long(0, 0xFF0000 | Stack);
        Long(4, labels["$reset"]);
        for (var vector = 8; vector < 0x100; vector += 4) Long(vector, labels["$exception"]);

        rom.AsSpan(0x100, 0x100).Fill(0x20);
        Text(0x100, "SEGA MEGA DRIVE");
        Text(0x120, "RetroSharp");
        Text(0x150, "RetroSharp");
        Text(0x180, "GM 00000000-00");
        Text(0x190, "J");
        Long(0x1A0, 0);
        Long(0x1A4, rom.Length - 1);
        Long(0x1A8, 0xFF0000);
        Long(0x1AC, 0xFFFFFF);
        if (battery != null)
        {
            Long(0x1B0, 0x5241F820); // RA, battery-backed SRAM on odd addresses
            Long(0x1B4, RamStart);
            Long(0x1B8, RamStart + 2 * (battery.Cartridge.Bytes - 1));
            sections = sections.Append(battery.ToSection());
        }
        Text(0x1F0, "JUE");
        int checksum = 0;
        for (int i = Start; i < rom.Length; i += 2)
            checksum += BinaryPrimitives.ReadUInt16BigEndian(rom.AsSpan(i));
        BinaryPrimitives.WriteUInt16BigEndian(rom.AsSpan(0x18E), (ushort)checksum);

        var owners = tracker.Owners();
        var placed = runs.Select((run, i) => new BuildReportCodeOwner(owners[run.Segment], null, run.Start,
            (i + 1 < runs.Count ? runs[i + 1].Start : codeEnd) - run.Start)).ToArray();
        var costs = tracker.Copies().Costs(runs.Select((run, i) => (run.Segment, placed[i].Length)));
        return new MegaDriveImage(rom,
            [.. labels.Select(pair => new BuildReportSymbol(pair.Key, null, pair.Value)),
             new("$fault", null, 0xFF0000 | Fault), .. variables.Select(v => new BuildReportSymbol(v.Name, null, v.Address))],
            [.. placed.Where(run => run.Length != 0)], costs, slots, [.. sections], variables, marks);

        void Long(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(rom.AsSpan(offset), value);
        void Text(int offset, string value) => Encoding.ASCII.GetBytes(value, rom.AsSpan(offset));
    }
}

public sealed record MegaDriveVariable(string Name, string Type, int Address)
{
    public int Size => Sdk.LocalStorageTypes.StorageSize(Type);
}

public sealed record MegaDriveImage(byte[] Rom, IReadOnlyList<BuildReportSymbol> Symbols,
    IReadOnlyList<BuildReportCodeOwner> Owners, BuildReportFunctionCosts Costs,
    IReadOnlyList<CompilerStorageSlot> Storage, IReadOnlyList<BuildReportSection> Sections, IReadOnlyList<MegaDriveVariable> Variables,
    IReadOnlyList<BuildReportMark> Marks)
{
    public string SymbolFile() => SymbolFileProjection.SerializeSymbols("Mega Drive", [], Symbols);

    public string Report(Func<CompilerStorageSlot, CompilerStorageSlot> place) =>
        BuildReportProjection.Serialize("md", null, Rom, [], Symbols, Owners, Marks, null,
            compilerStorage: Storage, placeStorage: place, sections: Sections, functions: Costs);
}
