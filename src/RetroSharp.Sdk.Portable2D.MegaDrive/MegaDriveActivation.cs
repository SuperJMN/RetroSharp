namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Parser;

public sealed partial class Portable2DMegaDriveLowering
{
    private int SceneId(FunctionCall call)
    {
        var symbol = SdkWorldActivationOperations.SceneSymbol(program.ProgramIndex.Functions[call.Name], call,
            program.TargetIntrinsics, program.ResourceDeclarations);
        return rooms.Single(scene => scene.Symbol == symbol).Id;
    }

    private void CompareWidth()
    {
        if (Activates) rom.Instruction(0xB078, scroll.Width);
        else rom.Instruction(0x0C40, room!.World.Width);
    }

    private void CompareHeight()
    {
        if (Activates) rom.Instruction(0xB278, scroll.Height);
        else rom.Instruction(0x0C41, room!.World.Height);
    }

    private void ForActive(Action<MegaDriveRoom> emit)
    {
        if (rooms.Length == 1) { emit(room!); return; }
        var end = rom.NewLabel("selected");
        foreach (var scene in rooms)
        {
            var next = rom.NewLabel("next");
            rom.Instruction(0x0C78, scene.Id); rom.Word(scroll.Active);
            rom.JumpUnless(0x6700, next);
            emit(scene);
            rom.Reference(0x4EF9, end);
            rom.Label(next);
        }
        rom.Label(end);
    }

    private bool ActivationValue(FunctionCall call, SdkWorldActivationOperationKind kind)
    {
        switch (kind)
        {
            case SdkWorldActivationOperationKind.AdvanceActivation:
                rom.Reference(0x4EB9, "$activate");
                break;
            case SdkWorldActivationOperationKind.IsActive:
                rom.Word(0x7000);
                rom.Instruction(0x0C78, SceneId(call)); rom.Word(scroll.Active);
                rom.Word(0x57C0); rom.Word(0x4400); // SEQ / NEG.B
                break;
            case SdkWorldActivationOperationKind.IsActivating:
                rom.Word(0x7000);
                if (Activates)
                {
                    rom.Instruction(0x4A78, scroll.Request);
                    rom.Word(0x56C0); rom.Word(0x4400);
                }
                break;
            case SdkWorldActivationOperationKind.Hold:
                if (Activates) rom.Instruction(0x50F8, scroll.Held);
                rom.Word(video.HoldDisplay && !Activates ? 0x7001 : 0x7000);
                break;
            case SdkWorldActivationOperationKind.DisplayFrames:
            case SdkWorldActivationOperationKind.Place:
                rom.Word(0x7001);
                break;
            default: return false;
        }
        return true;
    }

    private void ActivationRoutine()
    {
        rom.Label("$activate");
        rom.Instruction(0x4A78, scroll.Request);
        rom.JumpUnless(0x6600, "$activated");
        video.Ports();
        video.CounterEdge();
        video.Register(0x8104);
        rom.Instruction(0x31F8, scroll.Request); rom.Word(scroll.Active);
        rom.Instruction(0x4278, scroll.Request);
        ForActive(scene =>
        {
            if (scene.Patterns.Length > 0)
            {
                video.Write(scene.FirstPattern * 32);
                if (rooms.Length == 1)
                {
                    rom.Reference(0x45F9, "$patterns");
                    rom.Instruction(0xD5FC, 0); rom.Word((scene.FirstPattern - 1) * 32);
                }
                else rom.Reference(0x45F9, scene.Label("patterns"));
                video.Copy(scene.Patterns.Length);
            }
            var colors = rooms.Length == 1 ? "$colors" : scene.Label("colors");
            if (plans.Setup.ScreenEffects)
            {
                rom.Reference(0x21FC, rooms.Length == 1 ? "$screen" : scene.Label("screen")); rom.Word(rows);
                video.ResetWrites(ScreenRow);
                UploadScreen();
            }
            else
            {
                video.ResetWrites(() => rom.Reference(0x45F9, colors));
                video.Register(0xC000); video.Register(0);
                rom.Reference(0x45F9, colors);
                video.Copy(scene.Colors.Length);
            }
            LoadRoom(scene);
            rom.Instruction(0x4238, scroll.Visible);
        });
        // The last frame's sprites belong to the old scene.
        video.ClearSprites(all: true);
        video.Write(Vdp.Sat);
        rom.Word(0x7000);
        for (int i = 0; i < 4; i++) rom.Word(0x3080);
        rom.Instruction(0x4A38, scroll.Held);
        var held = rom.Branch(0x6600);
        video.CounterEdge();
        video.Register(0x8144);
        rom.Instruction(0x50F8, scroll.Visible);
        rom.Label(held);
        rom.Label("$activated");
        rom.Word(0x7000);
        rom.Instruction(0x4A78, scroll.Active);
        rom.Word(0x56C0); rom.Word(0x4400);
        rom.Word(0x4E75);
    }

    private void LoadRoom(MegaDriveRoom scene)
    {
        if (Activates)
        {
            Set(scroll.Active, scene.Id);
            Set(scroll.Width, scene.World.Width);
            Set(scroll.Height, scene.World.Height);
            rom.Reference(0x21FC, scene.Label("room")); rom.Word(scroll.Map);
            if (readsFlags || rooms.Length == 1)
            {
                rom.Reference(0x21FC, scene.Label("flags")); rom.Word(scroll.Flags);
            }
        }
        if (SetsTiles) ResetChanges(scene);
        ResetScroll(scene);
        if (ChangeSlots != 0) rom.Instruction(0x4278, scroll.Queued);
        for (int i = 0; i < (scene.Items?.StateBytes ?? 0); i++) rom.Instruction(0x4238, scroll.Taken + i);
        Set(scroll.Left, scene.X / 8);
        Set(scroll.Top, scene.Y / 8);
        rom.Instruction(0x11FC, video.HoldDisplay ? 0 : 1); rom.Word(scroll.Visible);
        rom.Reference(0x4EB9, "$seed");
        RoomScroll();
        animations?.Initialize(scene);

        void Set(int address, int value)
        {
            rom.Instruction(0x31FC, value); rom.Word(address);
        }
    }
}
