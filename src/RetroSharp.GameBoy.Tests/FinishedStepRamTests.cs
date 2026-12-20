namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <see cref="FinishedStepRam"/> on a synthetic RAM: while a step runs, its RAM reads as the last
/// finished step left it, and live otherwise; a write between frames lands in both.
/// </summary>
public sealed class FinishedStepRamTests
{
    private const int Start = 0xC000;

    [Fact]
    public void A_running_step_reads_as_the_last_finished_step_left_the_ram_and_a_finished_one_reads_live()
    {
        var live = new byte[4];
        var running = false;
        var ram = Ram(live, () => running);

        live[1] = 10;
        ram.Keep();
        live[1] = 11;
        Assert.Equal(11, ram.Read(Start + 1));

        running = true;
        Assert.Equal(10, ram.Read(Start + 1));

        running = false;
        Assert.Equal(11, ram.Read(Start + 1));
    }

    [Fact]
    public void Nothing_kept_reads_live_as_does_an_address_outside_the_ram()
    {
        var live = new byte[4];
        var ram = Ram(live, () => true);

        live[2] = 7;
        Assert.Equal(7, ram.Read(Start + 2));

        ram.Keep();
        live[2] = 8;
        Assert.Equal(0x42, ram.Read(Start - 1));
        Assert.Equal(0x42, ram.Read(Start + 4));
    }

    [Fact]
    public void A_write_while_a_step_runs_lands_in_the_ram_and_in_what_it_reads_as()
    {
        var live = new byte[4];
        var ram = Ram(live, () => true);
        ram.Keep();

        ram.Write(Start + 3, 5);

        Assert.Equal(5, live[3]);
        Assert.Equal(5, ram.Read(Start + 3));
    }

    // live is the RAM at Start; any other address reads 0x42.
    private static FinishedStepRam Ram(byte[] live, Func<bool> running) => new(
        Start,
        () => live.ToArray(),
        address => address - Start is var offset && offset >= 0 && offset < live.Length ? live[offset] : (byte)0x42,
        (address, value) => live[address - Start] = value,
        running);
}
