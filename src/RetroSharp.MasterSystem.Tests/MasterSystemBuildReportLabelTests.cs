namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json;
using Xunit;
using Zafiro.MasterSystem.Debug.Emulator;

/// <summary>
/// The build report names the code at any address (tools/perf/frame_budget.py profiles with it):
/// each place the CPU jumps to in a code bank has a label at the bank slot 2 holds and the address it
/// runs from.
/// </summary>
public sealed class MasterSystemBuildReportLabelTests
{
    private const string Source = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("hero.aseprite");

        struct Walker : IGame
        {
            i16 x;
            void Start() { x = 40; }
            void Draw()
            {
                Sprite.Draw(Hero, x, 80, 0);
                Sprite.Draw(Hero, 120, 40, 1);
            }

            void Update() { x = x + 1; }
        }

        void Main() { Walker game; Game.Run(ref game); }
        """;

    [Fact]
    public void The_build_report_places_each_jump_target_in_a_code_bank_where_the_cpu_runs_it()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-labels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        MasterSystemCompileResult build;
        try
        {
            File.Copy(Path.Combine(TestRepository.Root(), "samples", "sprite-draw", "assets", "sprites", "hero.aseprite"), Path.Combine(directory, "hero.aseprite"));
            build = MasterSystemBankCrossing.Compile(Source, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        MasterSystemBankCrossing.AssertMainInCodeBank(build);
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(build, MasterSystemProfile.MasterSystem));
        var labels = report.RootElement.GetProperty("symbols").EnumerateArray()
            .Select(symbol => (
                Bank: symbol.TryGetProperty("bank", out var bank) ? bank.GetInt32() : (int?)null,
                Address: symbol.GetProperty("address").GetUInt16()))
            .ToHashSet();

        var session = new SmsDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(build.Rom, system: "sms", fm: false);
        var jumps = new List<(int Bank, ushort Address)>();
        var state = session.GetState();
        for (var instruction = 0; instruction < 200_000; instruction++)
        {
            var from = state.Cpu!.PC;
            var bytes = session.ReadMemory(from, 3).Bytes;
            state = session.StepInstruction(1).State;
            var to = state.Cpu!.PC;
            // A jump to the first byte of a bank continues the program there: a bank has no label of its own.
            if (to is > 0x8000 and < 0xC000 && JumpsTo(from, bytes) == to)
            {
                jumps.Add((state.RomBanks[2], to));
            }
        }

        Assert.True(
            jumps.Select(jump => jump.Address).Distinct().Count() >= 10,
            "The program took few jumps in a code bank: the test no longer checks banked labels.");
        Assert.All(jumps, jump => Assert.True(
            labels.Contains((jump.Bank, jump.Address)),
            $"A jump went to ${jump.Address:X4} with bank {jump.Bank} in slot 2, where the build report has no label."));

        // #4807: a banked build reports each code-bank cut's banks, address, function, crossing jumps and padding.
        var bankCuts = report.RootElement.GetProperty("bankCuts").EnumerateArray().ToList();
        Assert.NotEmpty(bankCuts);
        Assert.All(bankCuts, cut =>
        {
            Assert.True(cut.GetProperty("toBank").GetInt32() > cut.GetProperty("fromBank").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(cut.GetProperty("function").GetString()));
            Assert.True(cut.GetProperty("crossingJumps").GetInt32() >= cut.GetProperty("crossingBackwardJumps").GetInt32());
            Assert.True(cut.TryGetProperty("paddingBytes", out _));
        });
    }

    // Where a taken jump, call or relative jump at `from` goes: compiled code jumps only to labels.
    private static int? JumpsTo(ushort from, byte[] bytes) => bytes[0] switch
    {
        0xC3 or 0xC2 or 0xCA or 0xD2 or 0xDA or 0xE2 or 0xEA or 0xF2 or 0xFA or 0xCD => bytes[1] | (bytes[2] << 8),
        0x18 or 0x20 or 0x28 or 0x30 or 0x38 => (ushort)(from + 2 + (sbyte)bytes[1]),
        _ => null,
    };
}
