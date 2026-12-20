namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;

public sealed class GameBoyRuntimeMemoryLayoutTests
{
    [Fact]
    public void Layout_declares_and_validates_every_reserved_runtime_range()
    {
        Assert.Equal(
            [
                ("user locals", (ushort)0xC000, 0x00E0),
                ("vblank scroll shadow", (ushort)0xC0E0, 0x0002),
                ("background split scroll", (ushort)0xC0E2, 0x0002),
                ("palette write shadow", (ushort)0xC0E4, 0x0004),
                ("runtime frame step counter", (ushort)0xC0E8, 0x0001),
                ("tile upload queue", (ushort)0xC0F0, 0x0110),
                ("sprite OAM shadow", (ushort)0xC200, 0x00A0),
                ("tile upload links", (ushort)0xC2A0, 0x0021),
                ("tilemap write state", (ushort)0xC300, 0x0037),
                ("user storage", (ushort)0xC337, 0x1BC9),
                ("stack", (ushort)0xDF00, 0x0100),
                ("WRAM echo", (ushort)0xE000, 0x1E00),
                ("OAM DMA HRAM routine", (ushort)0xFF80, 0x000A),
                ("runtime scratch state", (ushort)0xFF8A, 0x0002),
                ("bank shadow state", (ushort)0xFF8C, 0x0002),
                ("far call scratch", (ushort)0xFF8E, 0x0006),
                ("user fast locals", (ushort)0xFF94, 0x006B),
            ],
            GameBoyRuntimeMemoryLayout.ReservedRanges
                .Select(range => (range.Name, range.Start, range.Length)));

        Assert.Equal(
            ["background split", "banking", "palette writes", "runtime", "sprites", "tile uploads", "tilemap writes", "vblank scroll"],
            GameBoyRuntimeMemoryLayout.Map.NamedAddresses
                .Select(address => address.Domain)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));
    }

    // A DMG's RAM holds whatever it powers on with (#3265): booted with its RAM full of $00 and of $99, a program holds
    // the same bytes in every fixed runtime range and every used byte of user-storage once it has run, the stack and
    // unused user-storage bytes (which nothing reads) and the echo of work RAM aside. Declaring the user-storage array
    // after a runtime-guarded infinite loop ensures Main never executes its own element zeroing, so only boot's RAM
    // clear zeroes its pages past StateEnd.
    [Fact]
    public void A_program_holds_the_same_runtime_state_whatever_its_ram_held_at_power_on()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                u8 keepRunning = 1;
                if (keepRunning != 0)
                {
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                u8 buf[200];
                u8 keep = buf[0] + buf[199];
            }
            """);
        Assert.True(build.Report.UserStorageBytes >= 200, "The buffer must occupy user-storage so boot zeroing of user-storage is exercised.");
        var zero = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        var filled = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        filled.FillRamAtPowerOn(0x99);
        for (var frame = 0; frame < 3; frame++)
        {
            zero.RunPhysicalFrame();
            filled.RunPhysicalFrame();
        }

        var checkedCells = GameBoyRuntimeMemoryLayout.ReservedRanges
            .Where(range => range != GameBoyRuntimeMemoryLayout.Stack
                            && range != GameBoyRuntimeMemoryLayout.WramEcho
                            && range != GameBoyRuntimeMemoryLayout.UserStorage)
            .SelectMany(range => Enumerable.Range(range.Start, range.Length).Select(address => (range.Name, Address: (ushort)address)))
            .Concat(build.Report.LibraryRam
                .SelectMany(block => Enumerable.Range(block.Address, block.Bytes).Select(address => (block.Name, Address: (ushort)address))))
            .Concat(Enumerable.Range(build.Report.UserStorageRange.Start, build.Report.UserStorageBytes)
                .Select(address => (GameBoyRuntimeMemoryLayout.UserStorage.Name, Address: (ushort)address)));
        var differing = checkedCells
            .Where(cell => zero.Wram(cell.Address) != filled.Wram(cell.Address))
            .Select(cell => $"{cell.Name} ${cell.Address:X4}");
        Assert.Empty(differing);

        Assert.Equal(GameBoyRuntimeMemoryLayout.StateEnd, GameBoyRuntimeMemoryLayout.ClearedWramEnd([]));
        Assert.Equal(0xCA00, GameBoyRuntimeMemoryLayout.ClearedWramEnd([], reservedWramEnd: 0xCA00));
        Assert.Equal(0xCE00, GameBoyRuntimeMemoryLayout.ClearedWramEnd([new("edge", "u8", 0xCDFF, 1)]));
        Assert.Equal(0xCE01, GameBoyRuntimeMemoryLayout.ClearedWramEnd([new("nextPage", "u8", 0xCE00, 1)]));
        Assert.Equal(0xDF00, GameBoyRuntimeMemoryLayout.ClearedWramEnd([new("tail", "u16", 0xDEFE, 2)]));
    }

    [Fact]
    public void Layout_declares_the_hardware_wram_echo_as_an_intentional_alias()
    {
        var alias = Assert.Single(GameBoyRuntimeMemoryLayout.IntentionalAliases);

        Assert.Equal("WRAM echo", alias.Name);
        Assert.Equal((ushort)0xC000, alias.Canonical.Start);
        Assert.Equal((ushort)0xE000, alias.Alias.Start);
        Assert.Equal(0x1E00, alias.Canonical.Length);
        Assert.Equal(alias.Canonical.Length, alias.Alias.Length);
    }

    [Fact]
    public void Core_storage_projects_user_locals_and_word_scratch_from_the_layout()
    {
        var storage = GameBoyRuntimeMemoryLayout.CoreStorage;

        Assert.Equal(GameBoyRuntimeMemoryLayout.UserLocals, storage.UserLocals);
        Assert.Equal(GameBoyRuntimeMemoryLayout.UserStorage, storage.UserStorage);
        Assert.Equal(GameBoyRuntimeMemoryLayout.UserLocals.Start, storage.UserLocalsStart);
        Assert.Equal(GameBoyRuntimeMemoryLayout.Runtime.WordScratchLow, storage.WordScratchLow);
        Assert.Equal(GameBoyRuntimeMemoryLayout.Runtime.WordScratchHigh, storage.WordScratchHigh);
        GameBoyRuntimeMemoryLayout.Map.ValidateUserLocalBytes(0x00E0);
        var exception = Assert.Throws<RetroSharp.Sdk.CompilerModel.CapacityExceededException>(() =>
            GameBoyRuntimeMemoryLayout.Map.ValidateUserLocalBytes(0x00E1));
        Assert.Contains("capacity is 224 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Library_wram_blocks_are_zeroed_at_power_on()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            """
            void Main()
            {
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(312, 0, 32);
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        // The blocks go on past the page of the last fixed range, which boot clears whole.
        Assert.Contains(build.Report.LibraryRam, block =>
            block.MemoryClass == "WRAM" && block.EndExclusive > (GameBoyRuntimeMemoryLayout.UserStorage.Start | 0xFF) + 1);
        var zero = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        var filled = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
        filled.FillRamAtPowerOn(0x99);
        for (var frame = 0; frame < 3; frame++)
        {
            zero.RunPhysicalFrame();
            filled.RunPhysicalFrame();
        }

        var differing = build.Report.LibraryRam
            .SelectMany(block => Enumerable.Range(block.Address, block.Bytes).Select(address => (block.Name, Address: (ushort)address)))
            .Where(cell => zero.Wram(cell.Address) != filled.Wram(cell.Address))
            .Select(cell => $"{cell.Name} ${cell.Address:X4}");
        Assert.Empty(differing);
    }
}
