namespace RetroSharp.AI.Host.Tests;

using Xunit;

public sealed class HeadlessEmulatorTransportTests
{
    // #4458: a headless console given a bus reader reads any range of the CPU bus through it, as Gambatte does; one given
    // none, as a machine whose video memory is not on the bus, refuses the read as data, as PicoDrive does.
    [Fact]
    public async Task A_headless_console_reads_the_bus_through_its_reader_and_refuses_the_read_without_one()
    {
        var bus = new byte[65536];
        bus[0x8000] = 0x3C;
        bus[0xFE01] = 0x10;
        var mapped = new HeadlessEmulatorTransport(_ => 0, (_, _) => { }, readBus: address => bus[address]);
        var unmapped = new HeadlessEmulatorTransport(_ => 0, (_, _) => { });
        AIBusRange[] ranges = [new(0x8000, 2), new(0xFE00, 2)];

        var read = await mapped.ReadBusAsync(ranges);
        var refused = await unmapped.ReadBusAsync(ranges);

        Assert.Equal([[0x3C, 0x00], [0x00, 0x10]], read.Ranges);
        Assert.Null(read.Refusal);
        Assert.Equal(new AIBusRefusal(new AIBusRange(0x8000, 2), HeadlessEmulatorTransport.NoBus), refused.Refusal);
    }
}
