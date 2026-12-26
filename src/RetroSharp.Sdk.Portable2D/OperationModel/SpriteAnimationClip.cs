namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

public sealed record SpriteAnimationClip
{
    public SpriteAnimationClip(string Name, int FirstFrame, int FrameCount)
        : this(Name, FirstFrame, Enumerable.Repeat(1, FrameCount).ToArray())
    {
    }

    /// <summary>The clip a plugin's Animation.Clip declaration describes.</summary>
    public static SpriteAnimationClip From(SdkPluginAnimationClipDescriptor descriptor) =>
        new(descriptor.DisplayName, descriptor.FirstFrame, descriptor.FrameDurations, descriptor.Repeat);

    /// <summary>
    /// A clip whose timeline is <paramref name="frameDurations"/> played forward from <paramref name="firstFrame"/>,
    /// then as <paramref name="repeat"/> says: a ping-pong clip walks back without repeating the endpoints, and a
    /// one-pass clip holds its last frame (a ping-pong one the first, for a tick of its own).
    /// </summary>
    public SpriteAnimationClip(
        string name,
        int firstFrame,
        IReadOnlyList<int> frameDurations,
        SdkPluginAnimationRepeat repeat = SdkPluginAnimationRepeat.Loop)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Animation clip name must not be empty.", nameof(name));
        }

        if (firstFrame < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(firstFrame), firstFrame, "First frame must be zero or greater.");
        }

        if (frameDurations.Count == 0)
        {
            throw new ArgumentException("Animation clip must contain at least one frame duration.", nameof(frameDurations));
        }

        if (frameDurations.Any(duration => duration <= 0))
        {
            throw new ArgumentException("Animation frame durations must be greater than zero.", nameof(frameDurations));
        }

        var timeline = SdkPluginAnimationTimeline.Expand(frameDurations, repeat);
        var indices = timeline.Select(entry => firstFrame + entry.Frame).ToList();
        var durations = timeline.Select(entry => entry.Duration).ToList();

        Name = name;
        FirstFrame = firstFrame;
        Repeat = repeat;
        FrameDurations = durations;
        FrameIndices = indices;
        FrameStartTicks = BuildFrameStartTicks(FrameDurations);
        DurationTicks = durations.Sum();
    }

    public string Name { get; }

    public int FirstFrame { get; }

    public SdkPluginAnimationRepeat Repeat { get; }

    /// <summary>True for a clip that starts over after its last tick, false for one that holds it.</summary>
    public bool Loops => Repeat is SdkPluginAnimationRepeat.Loop or SdkPluginAnimationRepeat.PingPong;

    /// <summary>The entries of the timeline, a ping-pong clip's way back included.</summary>
    public int FrameCount => FrameDurations.Count;

    public IReadOnlyList<int> FrameIndices { get; }

    public IReadOnlyList<int> FrameDurations { get; }

    public IReadOnlyList<int> FrameStartTicks { get; }

    public int DurationTicks { get; }

    /// <summary>The clip <paramref name="name"/> names among <paramref name="clips"/>; refuses a clip the program never declared, which the binder has already rejected.</summary>
    public static SpriteAnimationClip Find(IReadOnlyDictionary<string, SpriteAnimationClip> clips, string name) =>
        clips.TryGetValue(name, out var clip)
            ? clip
            : throw new InternalCompilerError($"Unknown animation clip '{name}'. Declare it with Animation.Clip(...).");

    /// <summary>The tick Animation.Advance gives after <paramref name="tick"/>: the next, then the first (a looping clip) or the last (a one-pass clip) at the end.</summary>
    public int NextTick(int tick) => tick < DurationTicks - 1 ? tick + 1 : Loops ? 0 : DurationTicks - 1;

    public ByteOperation.Increment Advance => new(DurationTicks - 1, NextTick(DurationTicks - 1));

    // The accumulator machines branch on the same timeline. The 6502 has
    // short conditional branches. Z80 can jump directly to distant matches.
    public void Emit(bool advance, int? constant, Action readTick, Accumulator cpu)
    {
        if (constant is int tick)
        {
            cpu.Load(advance ? NextTick(tick) : FrameAtTick(tick));
            return;
        }

        readTick();
        var end = cpu.NewLabel("animation_end");
        if (advance)
        {
            var step = Advance;
            var add = cpu.NewLabel("animation_increment");
            cpu.Compare(step.Limit);
            cpu.Below(add);
            cpu.Load(step.AtLimit);
            cpu.Jump(end);
            cpu.Label(add);
            cpu.Increment();
        }
        else
        {
            if (Loops)
            {
                var repeat = cpu.NewLabel("animation_modulo");
                var done = cpu.NewLabel("animation_wrapped");
                cpu.Label(repeat);
                cpu.Compare(DurationTicks);
                cpu.Below(done);
                cpu.Subtract(DurationTicks);
                cpu.Jump(repeat);
                cpu.Label(done);
            }

            var matches = new List<(string Label, int Frame)>();
            for (int i = 1; i < FrameCount; i++)
            {
                var label = cpu.NewLabel("animation_frame");
                cpu.Compare(FrameStartTicks[i]);
                if (cpu.SkipIfAtLeast is { } skip)
                {
                    skip(label);
                    cpu.Load(FrameIndices[i - 1]);
                    cpu.Jump(end);
                    cpu.Label(label);
                }
                else
                {
                    cpu.Below(label);
                    matches.Add((label, FrameIndices[i - 1]));
                }
            }

            cpu.Load(FrameIndices[^1]);
            if (cpu.SkipIfAtLeast is null) cpu.Jump(end);
            foreach (var (label, frame) in matches)
            {
                cpu.Label(label);
                cpu.Load(frame);
                cpu.Jump(end);
            }
        }
        cpu.Label(end);
    }

    public sealed record Accumulator(Func<string, string> NewLabel, Action<string> Label, Action<string> Jump,
        Action<int> Load, Action<int> Compare, Action<string> Below, Action Increment, Action<int> Subtract,
        Action<string>? SkipIfAtLeast = null);

    /// <summary>The frame at <paramref name="tick"/>, which wraps around a looping clip and stops at the end of a one-pass one.</summary>
    public int FrameAtTick(int tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), tick, "Tick must be zero or greater.");
        }

        tick = Loops ? tick % DurationTicks : Math.Min(tick, DurationTicks - 1);
        for (var i = FrameStartTicks.Count - 1; i >= 0; i--)
        {
            if (tick >= FrameStartTicks[i])
            {
                return FrameIndices[i];
            }
        }

        throw new InternalCompilerError("Animation clip frame table is inconsistent.");
    }

    private static int[] BuildFrameStartTicks(IReadOnlyList<int> frameDurations)
    {
        var frameStartTicks = new int[frameDurations.Count];
        var tick = 0;
        for (var i = 0; i < frameDurations.Count; i++)
        {
            frameStartTicks[i] = tick;
            tick += frameDurations[i];
        }

        return frameStartTicks;
    }
}
