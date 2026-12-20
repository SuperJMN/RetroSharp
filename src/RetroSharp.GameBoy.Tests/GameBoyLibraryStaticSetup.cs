namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;

/// <summary>
/// What Portable2D keeps of a Game Boy program's static setup (#4978): the data of its maps that the machine's
/// background image does not hold, for the tests that check the screen against it.
/// </summary>
internal static class GameBoyLibraryStaticSetup
{
    extension(GameBoyVideoProgram program)
    {
        internal Portable2DGameBoyImage LibraryImage => (Portable2DGameBoyImage)program.BackgroundImage;
    }

    public static Portable2DGameBoyBackgroundSetup Of(GameBoyVideoProgram program) =>
        program.MachineExtensions.Extensions.OfType<Portable2DGameBoyExtension>().Single().Background;
}
