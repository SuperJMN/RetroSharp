namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// What a look at the screen (#4459) does with states no game of the repository reaches on a reference emulator, which
/// draws no frame with its display off; the view against a real frame is <c>EmberwickAISampleTests</c>'. And how the
/// frame a console gives is placed (#4465), with frames no test machine gives; a game's frame is
/// <c>EmberwickAIFrameViewTests</c>'.
/// </summary>
public sealed class AIScreenTests
{
    private const ushort CameraX = 0xFF8E;
    private const ushort CameraY = 0xFF96;

    // Where a Master System build's manifest says the camera's words and the page's state are, in its RAM.
    private const ushort FrameCameraX = 0xC1C0;
    private const ushort FrameCameraY = 0xC1C2;
    private const ushort PageShown = 0xC669;
    private const ushort PageRow = 0xC66C;

    // The NES manifest's addresses of the packed visible camera's words and the page's state, fixture values in its 2 KiB RAM.
    private const ushort NesCameraX = 0x03CB;
    private const ushort NesCameraY = 0x03CD;
    private const ushort NesPageShown = 0x00F8;
    private const ushort NesPageRow = 0x0300;

    [Fact]
    public async Task A_look_at_a_console_whose_display_is_off_is_a_blank_screen_where_the_camera_stands()
    {
        var manifest = AIManifestLoader.LoadFromJson(ManifestJson(JsonNode.Parse(
            $$"""
            {
              "camera": {
                "kind": "struct", "type": "Screen.Camera", "size": 0,
                "fields": [
                  { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "address": {{CameraX}}, "size": 2 } },
                  { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "address": {{CameraY}}, "size": 2 } }
                ]
              }
            }
            """)));
        var console = new InMemoryEmulatorTransport();
        // The background on, every tile's pixels its darkest colour and a palette that shows it: only the display's
        // bit, clear, keeps the screen blank.
        console.WriteByte(0xFF40, 0x11);
        console.WriteByte(0xFF47, 0xE4);
        console.WriteBytes(0x8000, Enumerable.Repeat((byte)0xFF, 8192).ToArray());
        // The camera 8 pixels left of the scene, as over a scene narrower than the screen, and 16 down.
        console.WriteUInt16(CameraX, 0xFFF8);
        console.WriteUInt16(CameraY, 16);

        var look = await AIScreen.LookAsync(new AIGameSession(manifest, console));

        Assert.Null(look.Reason);
        Assert.Equal((160, 144, -8, 16), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY));
        Assert.All(look.View.Pixels, pixel => Assert.Equal(0, pixel));
    }

    [Fact]
    public void A_manifest_whose_screen_is_not_an_object_is_refused()
    {
        var error = Assert.Throws<AIManifestException>(() => AIManifestLoader.LoadFromJson(ManifestJson(JsonValue.Create(3))));

        Assert.Equal("Manifest property 'screen' must be a JSON object when present.", error.Message);
    }

    // #4465: a target with no renderer shows the frame its console gives. A core may leave out the columns the hardware
    // hides at the screen's left, as PicoDrive does on the Master System (248 of 256): the frame's first column is then
    // the screen's ninth.
    [Theory]
    [InlineData(256, 100)]
    [InlineData(248, 108)]
    public async Task A_frame_is_placed_by_the_camera_and_one_without_the_hidden_columns_that_many_columns_in(int width, int worldX)
    {
        var frame = Frame(width, 192);
        var console = FrameConsole(frame, cameraX: 100, cameraY: 40);

        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: false), console));

        Assert.Null(look.Reason);
        Assert.Equal((width, 192, worldX, 40, 1), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY, look.View.Scale));
        Assert.Equal(frame.Pixels, look.View.Pixels.Select(pixel => look.View.Palette[pixel]));
    }

    // A frame that is neither the screen nor the screen without its hidden columns, such as one a core crops by its own
    // options, is not placed by a guess.
    [Theory]
    [InlineData(240, 192)]
    [InlineData(256, 224)]
    [InlineData(248, 184)]
    public async Task A_frame_of_another_size_than_the_screen_gives_no_view_and_says_both_sizes(int width, int height)
    {
        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: false), FrameConsole(Frame(width, height), 0, 0)));

        Assert.Null(look.View);
        Assert.Equal(
            $"The console's frame is {width} by {height} pixels, and the game's screen 256 by 192, or 248 by 192 without the 8 columns its hardware hides at the left: nothing says which of the screen's pixels the frame holds.",
            look.Reason);
    }

    [Fact]
    public async Task A_console_that_gives_no_frame_gives_no_view_and_says_why()
    {
        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: false), FrameConsole(null, 0, 0)));

        Assert.Null(look.View);
        Assert.Equal($"The console gives no frame: {HeadlessEmulatorTransport.NoFrame}.", look.Reason);
    }

    // The game's page over the rows from the band's first: the view is the rows above it, the whole frame when asked for
    // the screen as the player sees it, and none when the page covers every row.
    [Theory]
    [InlineData(0, 0, false, 192)]
    [InlineData(1, 18, false, 144)]
    [InlineData(1, 18, true, 192)]
    [InlineData(1, 0, true, 192)]
    public async Task While_the_page_shows_the_view_of_a_frame_is_its_rows_above_the_band(int shown, int row, bool pageBand, int height)
    {
        var frame = Frame(256, 192);
        var console = FrameConsole(frame, cameraX: 16, cameraY: 32, shown, row);

        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: true), console), pageBand);

        Assert.Equal((256, height, 16, 32), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY));
        Assert.Equal(frame.Pixels.Take(256 * height), look.View.Pixels.Select(pixel => look.View.Palette[pixel]));
    }

    [Fact]
    public async Task A_page_over_the_whole_screen_leaves_no_view_of_the_frame()
    {
        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: true), FrameConsole(Frame(256, 192), 0, 0, shown: 3, row: 0)));

        Assert.Null(look.View);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", look.Reason);
    }

    // A frame of more colours than an indexed picture holds: 512 here, each channel then with a bit fewer.
    [Fact]
    public async Task A_frame_of_more_than_256_colours_is_shown_with_fewer_bits_a_channel()
    {
        var frame = new AIFrame(256, 192, [.. Enumerable.Range(0, 256 * 192).Select(at => (uint)((at % 512) << 7))]);

        var look = await AIScreen.LookAsync(new AIGameSession(FrameManifest(pageBand: false), FrameConsole(frame, 0, 0)));

        Assert.Equal(256, look.View!.Palette.Count);
        Assert.Equal(frame.Pixels.Select(pixel => pixel & 0xFEFEFE), look.View.Pixels.Select(pixel => look.View.Palette[pixel]));
    }

    // #4537: FCEUmm crops 8 lines of NTSC overscan at top and bottom (256x224), while full-frame sources give 256x240:
    // both are placed in scene coordinates, with the cropped frame 8 lines below camera.y (negative centred camera included).
    [Theory]
    [InlineData(240, 100, 40, 40)]
    [InlineData(224, 100, 40, 48)]
    [InlineData(240, -48, -32, -32)]
    [InlineData(224, -48, -32, -24)]
    public async Task A_nes_frame_places_both_full_240_and_overscan_cropped_224_frames(int height, int cameraX, int cameraY, int worldY)
    {
        var frame = Frame(256, height);
        var console = NesFrameConsole(frame, cameraX, cameraY);

        var look = await AIScreen.LookAsync(new AIGameSession(NesFrameManifest(pageBand: false), console));

        Assert.Null(look.Reason);
        Assert.Equal((256, height, cameraX, worldY, 1), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY, look.View.Scale));
        Assert.Equal(frame.Pixels, look.View.Pixels.Select(pixel => look.View.Palette[pixel]));
    }

    // On a cropped 256x224 NES frame, pageBand.row counts screen rows from scanline 0, so the rows above the box end at
    // (row * 8) - 8 in the cropped frame; pageBand: true returns the whole frame at camera.y + 8.
    [Theory]
    [InlineData(240, 0, 0, false, 240, 32)]
    [InlineData(224, 0, 0, false, 224, 40)]
    [InlineData(240, 1, 23, false, 184, 32)]
    [InlineData(224, 1, 23, false, 176, 40)]
    [InlineData(240, 1, 23, true, 240, 32)]
    [InlineData(224, 1, 23, true, 224, 40)]
    [InlineData(224, 1, 29, false, 224, 40)]
    [InlineData(224, 1, 0, true, 224, 40)]
    public async Task A_nes_frame_offsets_page_band_rows_by_the_top_overscan_crop(int frameHeight, int shown, int row, bool pageBand, int viewHeight, int worldY)
    {
        var frame = Frame(256, frameHeight);
        var console = NesFrameConsole(frame, cameraX: 16, cameraY: 32, shown, row);

        var look = await AIScreen.LookAsync(new AIGameSession(NesFrameManifest(pageBand: true), console), pageBand);

        Assert.Null(look.Reason);
        Assert.Equal((256, viewHeight, 16, worldY), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY));
        Assert.Equal(frame.Pixels.Take(256 * viewHeight), look.View.Pixels.Select(pixel => look.View.Palette[pixel]));
    }

    // A page covering row 0 (whole screen) or row 1 on a 256x224 frame (whose first visible line is row 1) leaves no scene rows.
    [Theory]
    [InlineData(240, 0)]
    [InlineData(224, 0)]
    [InlineData(224, 1)]
    public async Task A_page_covering_all_visible_rows_of_a_nes_frame_leaves_no_view(int frameHeight, int row)
    {
        var look = await AIScreen.LookAsync(new AIGameSession(NesFrameManifest(pageBand: true), NesFrameConsole(Frame(256, frameHeight), 0, 0, shown: 1, row: row)));

        Assert.Null(look.View);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", look.Reason);
    }

    // Unexpected dimensions on a NES manifest are refused, naming both 256x240 and the 8+8 overscan-cropped 256x224.
    [Theory]
    [InlineData(256, 232)]
    [InlineData(256, 200)]
    [InlineData(240, 224)]
    [InlineData(248, 240)]
    public async Task A_nes_frame_of_an_unexpected_size_is_refused_naming_both_accepted_sizes(int width, int height)
    {
        var look = await AIScreen.LookAsync(new AIGameSession(NesFrameManifest(pageBand: false), NesFrameConsole(Frame(width, height), 0, 0)));

        Assert.Null(look.View);
        Assert.Equal(
            $"The console's frame is {width} by {height} pixels, and the game's screen 256 by 240, or 256 by 224 without 8 top and 8 bottom lines of overscan: nothing says which of the screen's pixels the frame holds.",
            look.Reason);
    }

    // Unpacked NES cameras store 16-bit X and Y in non-contiguous RAM bytes (x/xHigh, y/yHigh), varying horizontal
    // narrow-scene image starts in cells (startColumn), and bottom overscan scroll insets as offsetY.
    [Theory]
    [InlineData(300, 272, 0, 0, 300, 272)]
    [InlineData(-64, -48, 0, 8, -64, -40)]
    [InlineData(0, 0, -6, 8, -48, 8)]
    public async Task A_camera_with_split_high_bytes_start_column_and_offset_y_places_the_frame_accurately(
        int cameraX, int cameraY, int startColumn, int offsetY, int expectedWorldX, int expectedWorldY)
    {
        const ushort xLowAddr = 0x00E0;
        const ushort xHighAddr = 0x0318;
        const ushort yLowAddr = 0x00EA;
        const ushort yHighAddr = 0x0319;
        const ushort startColAddr = 0x07FB;
        var ram = new byte[65536];
        ram[xLowAddr] = unchecked((byte)cameraX);
        ram[xHighAddr] = unchecked((byte)(cameraX >> 8));
        ram[yLowAddr] = unchecked((byte)cameraY);
        ram[yHighAddr] = unchecked((byte)(cameraY >> 8));
        ram[startColAddr] = unchecked((byte)startColumn);
        var frame = Frame(256, 224);
        var console = new HeadlessEmulatorTransport(address => ram[address], (address, value) => ram[address] = (byte)value, readFrame: () => frame);
        var manifest = JsonNode.Parse(TestFixtures.FullManifestJson(target: "nes"))!;
        manifest["addressSpace"]!["regions"]!.AsArray().Add(JsonNode.Parse("""{ "name": "RAM", "busStart": 0, "busStartHex": "0x0000", "size": 2048 }""")!);
        manifest["viewport"] = new JsonObject { ["width"] = 256, ["height"] = 240 };
        manifest["screen"] = JsonNode.Parse(
            $$"""
            {
              "camera": {
                "kind": "struct", "type": "Screen.Camera", "size": 0,
                "fields": [
                  { "name": "x", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "RAM", "address": {{xLowAddr}}, "size": 1 } },
                  { "name": "xHigh", "storage": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "RAM", "address": {{xHighAddr}}, "size": 1 } },
                  { "name": "startColumn", "storage": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "RAM", "address": {{startColAddr}}, "size": 1 } },
                  { "name": "y", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "RAM", "address": {{yLowAddr}}, "size": 1 } },
                  { "name": "yHigh", "storage": { "kind": "scalar", "type": "i8", "wireType": "i8", "region": "RAM", "address": {{yHighAddr}}, "size": 1 } },
                  { "name": "offsetY", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": {{offsetY}} } },
                  { "name": "overscanTop", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": 8 } },
                  { "name": "overscanBottom", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": 8 } }
                ]
              }
            }
            """)!;

        var look = await AIScreen.LookAsync(new AIGameSession(AIManifestLoader.LoadFromJson(manifest.ToJsonString()), console));

        Assert.Null(look.Reason);
        Assert.Equal((256, 224, expectedWorldX, expectedWorldY + 8), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY));
    }

    // A frame whose pixels all differ from their neighbours, in 96 colours.
    private static AIFrame Frame(int width, int height) =>
        new(width, height, [.. Enumerable.Range(0, width * height).Select(at => (uint)(((at % width) % 12 * 0x150000) | ((at / width) % 8 * 0x1F00) | 0x40))]);

    // A console that gives its RAM, holding the camera's words and the page's state where FrameManifest says, and 'frame'.
    private static HeadlessEmulatorTransport FrameConsole(AIFrame? frame, int cameraX, int cameraY, int shown = 0, int row = 0)
    {
        var ram = new byte[65536];
        (ram[FrameCameraX], ram[FrameCameraX + 1]) = ((byte)cameraX, (byte)(cameraX >> 8));
        (ram[FrameCameraY], ram[FrameCameraY + 1]) = ((byte)cameraY, (byte)(cameraY >> 8));
        (ram[PageShown], ram[PageRow]) = ((byte)shown, (byte)row);
        return new HeadlessEmulatorTransport(address => ram[address], (address, value) => ram[address] = (byte)value, readFrame: frame is null ? null : () => frame);
    }

    // A Master System game's manifest: a screen of 256 by 192 whose hardware hides 8 columns, the camera's words in RAM
    // and, with a page band, its state there too.
    private static AIManifest FrameManifest(bool pageBand)
    {
        var screen = JsonNode.Parse(
            $$"""
            {
              "camera": {
                "kind": "struct", "type": "Screen.Camera", "size": 0,
                "fields": [
                  { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{FrameCameraX}}, "size": 2 } },
                  { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "WRAM", "address": {{FrameCameraY}}, "size": 2 } },
                  { "name": "hiddenLeft", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": 8 } }
                ]
              },
              "pageBand": {
                "kind": "struct", "type": "Screen.PageBand", "size": 0,
                "fields": [
                  { "name": "shown", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{PageShown}}, "size": 1 } },
                  { "name": "row", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "WRAM", "address": {{PageRow}}, "size": 1 } }
                ]
              }
            }
            """)!;
        if (!pageBand)
        {
            screen.AsObject().Remove("pageBand");
        }

        var manifest = JsonNode.Parse(TestFixtures.FullManifestJson(target: "sms"))!;
        manifest["screen"] = screen;
        manifest["viewport"] = new JsonObject { ["width"] = 256, ["height"] = 192 };
        return AIManifestLoader.LoadFromJson(manifest.ToJsonString());
    }

    // A NES console holding the camera's words and page state at the NES runtime's RAM addresses.
    private static HeadlessEmulatorTransport NesFrameConsole(AIFrame? frame, int cameraX, int cameraY, int shown = 0, int row = 0)
    {
        var ram = new byte[65536];
        (ram[NesCameraX], ram[NesCameraX + 1]) = ((byte)cameraX, (byte)(cameraX >> 8));
        (ram[NesCameraY], ram[NesCameraY + 1]) = ((byte)cameraY, (byte)(cameraY >> 8));
        (ram[NesPageShown], ram[NesPageRow]) = ((byte)shown, (byte)row);
        return new HeadlessEmulatorTransport(address => ram[address], (address, value) => ram[address] = (byte)value, readFrame: frame is null ? null : () => frame);
    }

    // A NES game's manifest: a 256 by 240 screen whose NTSC overscan is 8 lines top and bottom (256 by 224 in FCEUmm).
    private static AIManifest NesFrameManifest(bool pageBand)
    {
        var screen = JsonNode.Parse(
            $$"""
            {
              "camera": {
                "kind": "struct", "type": "Screen.Camera", "size": 0,
                "fields": [
                  { "name": "x", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "RAM", "address": {{NesCameraX}}, "size": 2 } },
                  { "name": "y", "storage": { "kind": "scalar", "type": "i16", "wireType": "i16", "region": "RAM", "address": {{NesCameraY}}, "size": 2 } },
                  { "name": "overscanTop", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": 8 } },
                  { "name": "overscanBottom", "storage": { "kind": "constant", "type": "u8", "size": 0, "value": 8 } }
                ]
              },
              "pageBand": {
                "kind": "struct", "type": "Screen.PageBand", "size": 0,
                "fields": [
                  { "name": "shown", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "RAM", "address": {{NesPageShown}}, "size": 1 } },
                  { "name": "row", "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "RAM", "address": {{NesPageRow}}, "size": 1 } }
                ]
              }
            }
            """)!;
        if (!pageBand)
        {
            screen.AsObject().Remove("pageBand");
        }

        var manifest = JsonNode.Parse(TestFixtures.FullManifestJson(target: "nes"))!;
        manifest["addressSpace"]!["regions"]!.AsArray().Add(JsonNode.Parse("""{ "name": "RAM", "busStart": 0, "busStartHex": "0x0000", "size": 2048 }""")!);
        manifest["screen"] = screen;
        manifest["viewport"] = new JsonObject { ["width"] = 256, ["height"] = 240 };
        return AIManifestLoader.LoadFromJson(manifest.ToJsonString());
    }

    private static string ManifestJson(JsonNode? screen)
    {
        var manifest = JsonNode.Parse(TestFixtures.FullManifestJson())!;
        manifest["screen"] = screen;
        return manifest.ToJsonString();
    }
}
