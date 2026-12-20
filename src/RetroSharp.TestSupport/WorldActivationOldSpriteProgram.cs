namespace RetroSharp.TestSupport;

// A program whose first step after a world activation outlasts several frames, so the frames the
// display shows before the step's first frame wait show whatever the hardware sprite table holds.
// Stage1 shows a crawler for a few frames; the program then draws it once more and requests Stage2
// at once, with no frame wait between that draw and the request, nor between the request and the
// commit, and spends several frames of work before its first frame wait on Stage2. No frame on
// Stage2 may show the crawler: neither the one Stage1 published nor the draw it never published.
//
// It reads the world-activation sample's stages and crawler art, which every target builds.
// `phase` follows the program: 1 at the request, 2 once Stage2 is active, 3 after the work,
// 4 after the first frame wait on Stage2.
internal static class WorldActivationOldSpriteProgram
{
    internal const string SampleDirectory = "samples/world-activation";

    // The work loop takes 6000 iterations, several frames on every target at a few tens of cycles
    // each; each test asserts that it outlasts the frames it checks.
    internal const string Source = """
        import RetroSharp.Portable2D;

        SceneAsset Stage1 = Scene.Load("../shared/world-activation/stage1.tmj");
        SceneAsset Stage2 = Scene.Load("../shared/world-activation/stage2.tmj");
        SpriteAsset Crawler = Sprite.Asset("../shared/platformer-assets/sprites/crawler.png", 16, 16);

        void Main()
        {
            Video.Init();
            Camera.Init(20, 0, 18);
            u8 phase = 0;
            u8 frames = 0;
            u16 work = 0;

            Scene.BeginActivate(Stage1);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (frames < 4) { Sprite.Draw(Crawler, 32, 96, 0); Video.WaitVBlank(); frames += 1; }

            // Drawn on Stage1 for a frame that never comes: the request follows at once.
            Sprite.Draw(Crawler, 32, 96, 0);
            phase = 1;
            Scene.BeginActivate(Stage2);
            while (!Scene.AdvanceActivation()) { }
            phase = 2;

            // Stage2's first step: work that outlasts several frames before its first frame wait.
            while (work < 6000) { work += 1; }
            phase = 3;
            Video.WaitVBlank();
            phase = 4;
            while (true) { Video.WaitVBlank(); }
        }
        """;

internal static string Directory() => TestRepository.Directory(SampleDirectory);
}
