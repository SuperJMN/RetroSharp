namespace RetroSharp.NES;

/// <summary>
/// Which zero-page byte X still equals along the emitted code (#1277), so a held element offset is
/// loaded with LDX once for the accesses that follow it instead of once per access. The answer is
/// forgotten at every label, which another path can reach, at every call, return and jump, at any
/// instruction that writes X or that byte, and at any instruction this table does not know.
/// </summary>
internal sealed class NesXRegisterContents
{
    private const int KeepsX = 0;
    private const int WritesZeroPage = 1;
    private const int WritesAbsolute = 2;
    private const int WritesIndexed = 3;

    // Length and effect of each opcode that leaves X alone and lands on the next instruction.
    // An indexed store (STA zp,X, STA abs,Y) writes an element of an array, which does not alias a
    // compiler-owned zero-page byte unless its index is out of bounds; one through a pointer could
    // write anywhere, so it is left out.
    private static readonly Dictionary<byte, (int Length, int Effect)> Opcodes = Build();

    private byte? zeroPage;

    /// <summary>Whether X holds the byte at this zero-page address.</summary>
    public bool Holds(byte address) => zeroPage == address;

    public void Loaded(byte address) => zeroPage = address;

    public void Forget() => zeroPage = null;

    /// <summary>Follows emitted instructions, one or more in a row.</summary>
    public void Observe(IReadOnlyList<byte> instructions)
    {
        var offset = 0;
        while (zeroPage is { } held && offset < instructions.Count)
        {
            if (!Opcodes.TryGetValue(instructions[offset], out var opcode) || offset + opcode.Length > instructions.Count)
            {
                zeroPage = null;
                return;
            }

            var low = opcode.Length > 1 ? instructions[offset + 1] : 0;
            var high = opcode.Length > 2 ? instructions[offset + 2] : 0;
            if ((opcode.Effect == WritesZeroPage && low == held)
                || (opcode.Effect == WritesAbsolute && high == 0 && low == held)
                || (opcode.Effect == WritesIndexed && high == 0))
            {
                zeroPage = null;
            }

            offset += opcode.Length;
        }
    }

    private static Dictionary<byte, (int Length, int Effect)> Build()
    {
        var opcodes = new Dictionary<byte, (int Length, int Effect)>();
        void Add(int length, int effect, params byte[] codes)
        {
            foreach (var code in codes)
            {
                opcodes.Add(code, (length, effect));
            }
        }

        // Loads into A and Y, arithmetic, logic and compares, in their immediate, zero-page,
        // zero-page indexed and (zp) forms, then their absolute and absolute indexed forms.
        Add(2, KeepsX,
            0xA9, 0xA5, 0xB5, 0xA1, 0xB1, 0xA0, 0xA4, 0xB4,
            0x69, 0x65, 0x75, 0x61, 0x71, 0xE9, 0xE5, 0xF5, 0xE1, 0xF1,
            0x29, 0x25, 0x35, 0x21, 0x31, 0x09, 0x05, 0x15, 0x01, 0x11,
            0x49, 0x45, 0x55, 0x41, 0x51, 0xC9, 0xC5, 0xD5, 0xC1, 0xD1,
            0xE0, 0xE4, 0xC0, 0xC4, 0x24,
            0x10, 0x30, 0x50, 0x70, 0x90, 0xB0, 0xD0, 0xF0); // branches: the taken path ends at a label
        Add(3, KeepsX,
            0xAD, 0xBD, 0xB9, 0xAC, 0xBC, 0x6D, 0x7D, 0x79, 0xED, 0xFD, 0xF9,
            0x2D, 0x3D, 0x39, 0x0D, 0x1D, 0x19, 0x4D, 0x5D, 0x59, 0xCD, 0xDD, 0xD9,
            0xEC, 0xCC, 0x2C);
        // Accumulator shifts, flags, transfers that leave X, Y steps, the stack and NOP.
        Add(1, KeepsX,
            0x0A, 0x4A, 0x2A, 0x6A, 0x18, 0x38, 0x58, 0x78, 0xB8, 0xD8, 0xF8, 0xEA,
            0xA8, 0x98, 0x8A, 0x9A, 0xC8, 0x88, 0x48, 0x68, 0x08, 0x28);
        // STY, STA, STX and the read-modify-writes, zero page then absolute.
        Add(2, WritesZeroPage, 0x84, 0x85, 0x86, 0xE6, 0xC6, 0x06, 0x46, 0x26, 0x66);
        Add(3, WritesAbsolute, 0x8C, 0x8D, 0x8E, 0xEE, 0xCE, 0x0E, 0x4E, 0x2E, 0x6E);
        Add(2, KeepsX, 0x95, 0x94, 0x96, 0xF6, 0xD6, 0x16, 0x56, 0x36, 0x76);
        Add(3, WritesIndexed, 0x9D, 0x99, 0xFE, 0xDE, 0x1E, 0x5E, 0x3E, 0x7E);
        return opcodes;
    }
}
