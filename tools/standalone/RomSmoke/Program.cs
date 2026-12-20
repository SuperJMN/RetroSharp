using RetroSharp.GameBoy.Testing;
using RetroSharp.GameBoy;
using RetroSharp.NES.Testing;

if (args.Length == 0 || args.Length % 2 != 0)
    throw new ArgumentException("Pass target/path pairs: gb game.gb nes game.nes ...");

for (var index = 0; index < args.Length; index += 2)
{
    var path = args[index + 1];
    var rom = File.ReadAllBytes(path);
    switch (args[index])
    {
        case "gb":
            var gb = new GameBoyTestCpu(rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
                EnforceProgramBankCoherence = true,
            };
            gb.RunFrames(2, maxInstructions: 5_000_000);
            if (gb.ResetCount != 0) throw new InvalidOperationException($"GB ROM '{path}' reset unexpectedly: {gb.ResetCount} resets.");
            break;
        case "nes":
            var nes = new NesTestCpu(rom);
            nes.RunFrames(2);
            if (nes.ResetCount != 1) throw new InvalidOperationException($"NES ROM '{path}' reset unexpectedly: {nes.ResetCount} resets.");
            if (nes.PpuWrites.Any(write => write.VramAddress is not null && nes.IsUnsafe(write)) ||
                nes.OamWrites.Any(nes.IsUnsafe))
                throw new InvalidOperationException($"NES ROM '{path}' made an unsafe PPU/OAM write.");
            break;
        case "kinematics-gb":
            var controllerGb = new GameBoyTestCpu(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, EnforceProgramBankCoherence = true };
            controllerGb.RunFrames(150);
            var controllerGbX = VisibleGameBoySpriteX(controllerGb, path) + controllerGb.IoRegister(0xFF43);
            controllerGb.Held.UnionWith(["right", "b"]);
            controllerGb.RunFrames(210);
            if (VisibleGameBoySpriteX(controllerGb, path) + controllerGb.IoRegister(0xFF43) - controllerGbX < 100)
                throw new InvalidOperationException($"GB controller '{path}' did not accelerate and scroll.");
            if (controllerGb.ResetCount != 0 || controllerGb.OamWrites.Any(w => w.Unsafe)
                || controllerGb.VramWrites.Any(w => w.Unsafe))
                throw new InvalidOperationException($"GB controller '{path}' reset or made unsafe video writes.");
            break;
        case "kinematics-nes":
            var controllerNes = new NesTestCpu(rom);
            controllerNes.RunFrames(150);
            var controllerNesX = VisibleNesSpriteX(controllerNes, path) + controllerNes.ScrollX;
            controllerNes.Held.UnionWith(["right", "b"]);
            controllerNes.RunFrames(210);
            if (VisibleNesSpriteX(controllerNes, path) + controllerNes.ScrollX - controllerNesX < 100)
                throw new InvalidOperationException($"NES controller '{path}' did not accelerate and scroll.");
            if (controllerNes.ResetCount != 1 || controllerNes.PpuWrites.Any(w => w.VramAddress is not null && controllerNes.IsUnsafe(w))
                || controllerNes.OamWrites.Any(controllerNes.IsUnsafe))
                throw new InvalidOperationException($"NES controller '{path}' reset or made unsafe video writes.");
            break;
        case "move-gb":
            var moveGb = new GameBoyTestCpu(rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
                EnforceProgramBankCoherence = true,
            };
            moveGb.RunFrames(120, maxInstructions: 100_000_000);
            var gbStartX = VisibleGameBoySpriteX(moveGb, path);
            moveGb.Held.Add("right");
            moveGb.RunAdditionalFrames(24, maxInstructions: 20_000_000);
            moveGb.Held.Clear();
            moveGb.RunAdditionalFrames(4, maxInstructions: 5_000_000);
            if (VisibleGameBoySpriteX(moveGb, path) - gbStartX < 12)
                throw new InvalidOperationException($"GB ROM '{path}' did not move right after sustained input.");
            if (moveGb.ResetCount != 0) throw new InvalidOperationException($"GB ROM '{path}' reset unexpectedly: {moveGb.ResetCount} resets.");
            break;
        case "move-nes":
            var moveNes = new NesTestCpu(rom);
            moveNes.RunFrames(120);
            var nesStartX = VisibleNesSpriteX(moveNes, path);
            moveNes.Held.Add("right");
            moveNes.RunFrames(144);
            moveNes.Held.Clear();
            moveNes.RunFrames(148);
            if (VisibleNesSpriteX(moveNes, path) - nesStartX < 12)
                throw new InvalidOperationException($"NES ROM '{path}' did not move right after sustained input.");
            if (moveNes.ResetCount != 1) throw new InvalidOperationException($"NES ROM '{path}' reset unexpectedly: {moveNes.ResetCount} resets.");
            if (moveNes.PpuWrites.Any(write => write.VramAddress is not null && moveNes.IsUnsafe(write)) ||
                moveNes.OamWrites.Any(moveNes.IsUnsafe))
                throw new InvalidOperationException($"NES ROM '{path}' made an unsafe PPU/OAM write.");
            break;
        case "jump-gb":
            var jumpGb = new GameBoyTestCpu(rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
                EnforceProgramBankCoherence = true,
            };
            jumpGb.RunFrames(120, maxInstructions: 100_000_000);
            var gbStartY = VisibleGameBoySpriteY(jumpGb, path);
            jumpGb.Held.Add("right");
            jumpGb.RunAdditionalFrames(88, maxInstructions: 80_000_000);
            jumpGb.Held.Clear();
            jumpGb.Held.Add("a");
            jumpGb.RunAdditionalFrames(8, maxInstructions: 20_000_000);
            jumpGb.Held.Clear();
            jumpGb.RunAdditionalFrames(16, maxInstructions: 20_000_000);
            var gbRisingY = VisibleGameBoySpriteY(jumpGb, path);
            jumpGb.RunAdditionalFrames(30, maxInstructions: 30_000_000);
            var gbLandedY = VisibleGameBoySpriteY(jumpGb, path);
            jumpGb.RunAdditionalFrames(35, maxInstructions: 30_000_000);
            var gbSettledY = VisibleGameBoySpriteY(jumpGb, path);
            RequireJumpAndLanding(path, gbStartY, gbRisingY, gbLandedY, gbSettledY);
            if (jumpGb.ResetCount != 0) throw new InvalidOperationException($"GB ROM '{path}' reset unexpectedly: {jumpGb.ResetCount} resets.");
            break;
        case "jump-nes":
            var jumpNes = new NesTestCpu(rom);
            jumpNes.RunFrames(120);
            var nesStartY = VisibleNesSpriteY(jumpNes, path);
            jumpNes.Held.Add("right");
            jumpNes.RunFrames(208);
            jumpNes.Held.Clear();
            jumpNes.Held.Add("a");
            jumpNes.RunFrames(209);
            jumpNes.Held.Clear();
            jumpNes.RunFrames(225);
            var nesRisingY = VisibleNesSpriteY(jumpNes, path);
            jumpNes.RunFrames(255);
            var nesLandedY = VisibleNesSpriteY(jumpNes, path);
            jumpNes.RunFrames(290);
            var nesSettledY = VisibleNesSpriteY(jumpNes, path);
            RequireJumpAndLanding(path, nesStartY, nesRisingY, nesLandedY, nesSettledY);
            if (jumpNes.ResetCount != 1) throw new InvalidOperationException($"NES ROM '{path}' reset unexpectedly: {jumpNes.ResetCount} resets.");
            if (jumpNes.PpuWrites.Any(write => write.VramAddress is not null && jumpNes.IsUnsafe(write)) ||
                jumpNes.OamWrites.Any(jumpNes.IsUnsafe))
                throw new InvalidOperationException($"NES ROM '{path}' made an unsafe PPU/OAM write.");
            break;
        default:
            throw new ArgumentException($"Unknown target '{args[index]}'.");
    }
    Console.WriteLine($"Booted {args[index]} ROM: {path}");
}

static int VisibleGameBoySpriteY(GameBoyTestCpu cpu, string path)
{
    for (ushort address = 0xFE00; address < 0xFEA0; address += 4)
    {
        var y = cpu.Oam(address);
        var x = cpu.Oam((ushort)(address + 1));
        if (y is >= 16 and < 160 && x is >= 8 and < 168)
            return y;
    }
    throw new InvalidOperationException($"GB ROM '{path}' has no visible player sprite.");
}

static int VisibleGameBoySpriteX(GameBoyTestCpu cpu, string path)
{
    for (ushort address = 0xFE00; address < 0xFEA0; address += 4)
    {
        var y = cpu.Oam(address);
        var x = cpu.Oam((ushort)(address + 1));
        if (y is >= 16 and < 160 && x is >= 8 and < 168)
            return x;
    }
    throw new InvalidOperationException($"GB ROM '{path}' has no visible player sprite.");
}

static int VisibleNesSpriteY(NesTestCpu cpu, string path)
{
    for (byte address = 0; address < 252; address += 4)
    {
        var y = cpu.Oam(address);
        var x = cpu.Oam((byte)(address + 3));
        if (y < 240 && x > 0)
            return y;
    }
    throw new InvalidOperationException($"NES ROM '{path}' has no visible player sprite.");
}

static int VisibleNesSpriteX(NesTestCpu cpu, string path)
{
    for (byte address = 0; address < 252; address += 4)
    {
        var y = cpu.Oam(address);
        var x = cpu.Oam((byte)(address + 3));
        if (y < 240 && x > 0)
            return x;
    }
    throw new InvalidOperationException($"NES ROM '{path}' has no visible player sprite.");
}

static void RequireJumpAndLanding(string path, int startY, int risingY, int landedY, int settledY)
{
    if (risingY >= startY)
        throw new InvalidOperationException($"ROM '{path}' did not move the player upward after pressing A ({startY} -> {risingY}).");
    if (startY - landedY < 24)
        throw new InvalidOperationException($"ROM '{path}' did not land on the higher platform ({startY} -> {landedY}).");
    if (Math.Abs(settledY - landedY) > 1)
        throw new InvalidOperationException($"ROM '{path}' did not remain on the platform ({landedY} -> {settledY}).");
}
