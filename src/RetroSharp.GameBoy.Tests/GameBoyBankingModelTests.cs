namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Z80Family;
using Xunit;

public sealed class GameBoyBankingModelTests
{
    [Fact]
    public void A_model_without_banking_compiles_a_program_that_fits_in_one_bank()
    {
        var banked = new GbBuilder();
        var flat = new GbBuilder(new Z80FamilyFlatBankingModel(GameBoyMbc1Banking.FixedBaseAddress));

        Assert.Equal(EmitProgram(banked), EmitProgram(flat));
    }

    [Fact]
    public void A_builder_without_banking_has_no_mbc1_model_and_keeps_labels_in_bank_0()
    {
        var flat = new GbBuilder(new Z80FamilyFlatBankingModel(GameBoyMbc1Banking.FixedBaseAddress));
        flat.Label("routine");
        flat.Banking.LoadAImmediateBankOf("routine");

        Assert.Null(flat.Mbc1);
        Assert.Equal([0x3E, 0x00], flat.Build());
    }

    [Fact]
    public void Programs_whose_code_fits_the_fixed_bank_compile_without_a_banking_model()
    {
        // The ROM pipeline places code flat whenever it needs no switchable program bank, so this
        // compiles a whole program, the calls of its shared bodies included, with no MBC1 code placement.
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "u8 Twice(u8 value) => value + value; void Main() { u8 total = 0; while (total < 10) { total = Twice(total + 1); } }");

        Assert.NotEmpty(result.Rom);
    }

    private static byte[] EmitProgram(GbBuilder builder)
    {
        var loop = builder.CreateLabel("loop");
        var routine = builder.CreateLabel("routine");
        var table = builder.CreateLabel("table");
        builder.LoadAImmediate(3);
        builder.Label(loop);
        builder.JumpAbsolute(0xCD, routine);
        builder.DecrementA();
        builder.JumpRelative(0x20, loop);
        builder.LoadHl(table);
        builder.JumpAbsolute(loop);
        builder.Label(routine);
        builder.StoreA(0xC000);
        builder.Emit(0xC9);
        builder.Label(table);
        builder.EmitLabelLowByte(routine);
        builder.EmitLabelHighByte(routine);
        return builder.Build();
    }
}
