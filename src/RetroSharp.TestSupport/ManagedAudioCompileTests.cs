namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// How a build selects the managed audio service, the same on every target: reachable audio operations
/// enable it, a program with none builds without it, and a helper library's calls count. Each target
/// project derives a sealed class that names its <see cref="ITargetUnderTest"/> and says how it collects
/// the audio operations and what its report shows of the service; what its audio runtime does stays
/// in that class.
/// </summary>
public abstract class ManagedAudioCompileTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The audio calls the target's lowering collects from a source, in order.</summary>
    internal abstract IReadOnlyList<SdkAudioCall> CollectOperations(
        string source, string? baseDirectory = null, SdkLibraryRegistry? libraries = null);

    /// <summary>Whether the build of a source has the audio service's code in its report.</summary>
    internal abstract bool BuildsAudioService(string source, string? baseDirectory = null);

    [Fact]
    public void Managed_audio_is_selected_by_reachable_operations_and_preserves_explicit_orders()
    {
        var directory = ManagedGameFixture.DirectoryPath("audio");
        var source = File.ReadAllText(Path.Combine(directory, "main.rcs"));
        var operations = CollectOperations(source, directory);
        Assert.Single(operations, id => id == SdkAudioCall.Init);
        Assert.Contains(SdkAudioCall.Update, operations); // Each Game.Run branch that runs ticks audio.
        Assert.Equal([SdkAudioCall.Init, SdkAudioCall.MusicPlay], operations.Take(2));
        var doubled = source.Replace("Sfx.Play(Blip);", "Sfx.Play(Blip); Sfx.Play(Blip);", StringComparison.Ordinal);
        Assert.Equal(2, CollectOperations(doubled, directory).Count(id => id == SdkAudioCall.SfxPlay));
        var silent = ManagedGameFixture.InputSource.Replace("struct MyGame", "void Unused() { Music.Stop(); Sfx.Stop(); } struct MyGame", StringComparison.Ordinal);
        Assert.Empty(CollectOperations(silent));
        Assert.False(BuildsAudioService(silent));
        Assert.True(BuildsAudioService(source, directory));
        Assert.NotEmpty(Target.Compile(File.ReadAllText(Path.Combine(directory, "manual.rcs")), directory));
    }

    [Fact]
    public void External_audio_helper_enables_services_from_its_resolved_calls()
    {
        var directory = ManagedGameFixture.DirectoryPath("audio");
        var sdk = Path.GetFullPath("../../../../sdk/RetroSharp.Portable2D", directory);
        var baseRegistry = SdkLibraryRegistry.FromDirectories([sdk]);
        Assert.True(baseRegistry.TryResolve("RetroSharp.Portable2D", out var portable));
        var registry = new SdkLibraryRegistry([portable!, new SdkLibrary("Test.Audio", _ =>
            "import RetroSharp.Portable2D; static class Tunes { static void Start() { Music.Play(Theme); } }")]);
        var source = File.ReadAllText(Path.Combine(directory, "main.rcs"))
            .Replace("import RetroSharp.Portable2D;", "import RetroSharp.Portable2D; import Test.Audio;", StringComparison.Ordinal)
            .Replace("Music.Play(Theme);", "Tunes.Start();", StringComparison.Ordinal);
        var operations = CollectOperations(source, directory, registry);
        Assert.Single(operations, id => id == SdkAudioCall.Init);
        Assert.Contains(SdkAudioCall.Update, operations); // Each Game.Run branch that runs ticks audio.
        var manual = source.Replace("Game.Run(ref game);", "Video.Init(); Audio.Init(); game.Start(); while (true) { Video.WaitVBlank(); game.Draw(); Audio.Update(); Input.Poll(); game.Update(); }", StringComparison.Ordinal);
        Assert.NotEmpty(Target.Compile(manual, directory, registry));
    }

    /// <summary>The world audio game with a tick counter and the player placed far enough along to scroll the camera, its music started before or after <c>Camera.Follow</c>.</summary>
    protected static string FollowBootstrapSource(string directory, bool playBeforeFollow)
    {
        var source = File.ReadAllText(Path.Combine(directory, "audio.rcs"))
            .Replace("Player player;", "Player player; i16 ticks;", StringComparison.Ordinal)
            .Replace("i16 nextX = player.x;", "ticks += 1; i16 nextX = player.x;", StringComparison.Ordinal)
            .Replace("player.x = 72;", "player.x = 300;", StringComparison.Ordinal);
        return playBeforeFollow
            ? source
            : source.Replace("Music.Play(Theme);\n        Camera.Follow(player);", "Camera.Follow(player);\n        Music.Play(Theme);", StringComparison.Ordinal);
    }
}
