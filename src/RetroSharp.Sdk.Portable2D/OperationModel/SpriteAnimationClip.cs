namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

public sealed record SpriteAnimationClip
{
    // The number a run-time pose gives for a position its clip does not have: a frame past the sprite's last, which shows nothing.
    private const int NoFrame = byte.MaxValue;

    private readonly IReadOnlyList<int> poses;
    private readonly (SpriteSheet Sheet, SpriteTag Tag)? source;

    /// <summary>The clip a plugin's Animation.Clip declaration describes.</summary>
    public static SpriteAnimationClip From(SdkPluginAnimationClipDescriptor descriptor) =>
        new(descriptor.DisplayName, descriptor.FirstFrame, descriptor.FrameDurations, descriptor.Repeat);

    /// <summary>The clip of the tag <paramref name="declaration"/> names in <paramref name="sheet"/>, its sprite's on one target.</summary>
    public static SpriteAnimationClip From(SdkPluginTagClipResourceDeclaration declaration, SpriteSheet sheet)
    {
        CompilerDiagnosticException Error(string what) =>
            Diagnostics.Error(declaration.Span, DiagnosticCodes.PluginSourceError, $"Animation clip '{declaration.Handle.Name}': {what}");
        var file = Path.GetFileName(sheet.SourcePath);
        if (sheet.Tags.FirstOrDefault(tag => tag.Name == declaration.Tag) is not { } tag)
        {
            throw Error(sheet.Tags.Count == 0
                ? $"'{file}' has no tags; name the animation '{declaration.Tag}' with a tag of an Aseprite file."
                : $"'{file}' has no tag '{declaration.Tag}'; its tags are {string.Join(", ", sheet.Tags.Select(tag => $"'{tag.Name}'"))}.");
        }

        var (clip, problems) = Of(declaration.Handle.Name, sheet, tag);
        return clip ?? throw Error(problems[0].Message);
    }

    /// <summary>
    /// The clip that plays <paramref name="tag"/> of <paramref name="sheet"/>, or what keeps a clip from playing it. A drawing
    /// starts at the 60 Hz tick nearest to its milliseconds, so rounding never adds up and a tag lasts the same in every
    /// file of a character.
    /// </summary>
    public static (SpriteAnimationClip? Clip, IReadOnlyList<SpriteArtProblem> Problems) Of(string name, SpriteSheet sheet, SpriteTag tag)
    {
        var problems = new List<SpriteArtProblem>();
        var file = Path.GetFileName(sheet.SourcePath);
        void Problem(string rule, string what, int? frame, params (string Name, object Value)[] values) =>
            problems.Add(new SpriteArtProblem(rule, sheet.SourcePath, what, values) { Tag = tag.Name, Frame = frame });

        var timeline = new List<(int Frame, int Ticks)>();
        var milliseconds = 0L;
        foreach (var (frame, shown) in tag.Drawings)
        {
            var start = Ticks(milliseconds);
            milliseconds += shown;
            if (Ticks(milliseconds) == start && problems.All(problem => problem.Frame != frame + 1))
            {
                Problem("frame-too-short", $"frame {frame + 1} of '{file}', in tag '{tag.Name}', shows for {shown} ms, which gives it no tick of 60 Hz; make it last 17 ms or more, or take it out of the tag.",
                    frame + 1, ("milliseconds", shown));
            }

            timeline.Add((frame, (int)(Ticks(milliseconds) - start)));
        }

        if (tag.Poses.Max() is > byte.MaxValue and var last)
        {
            Problem("frame-too-far", $"tag '{tag.Name}' of '{file}' reaches frame {last + 1}, and a clip shows the first {byte.MaxValue + 1}; move the tag forward, or give the character a second file.",
                last + 1, ("frames", byte.MaxValue + 1));
        }

        var played = SdkPluginAnimationTimeline.WithHold(timeline, tag.Repeat);
        var total = played.Sum(entry => (long)entry.Duration);
        if (total > byte.MaxValue)
        {
            Problem("tag-too-long", $"tag '{tag.Name}' of '{file}' lasts {total} ticks of 60 Hz ({milliseconds} ms){SdkPluginAnimationTimeline.WayBack(tag.Repeat)}, and a clip lasts {byte.MaxValue} at most; shorten its frames, or split it into two tags.",
                null, ("ticks", total), ("milliseconds", milliseconds), ("most", (int)byte.MaxValue));
        }

        return problems.Count == 0 ? (new SpriteAnimationClip(name, played, tag.Repeat, tag.Poses, (sheet, tag)), problems) : (null, problems);
    }

    private static long Ticks(long milliseconds) => ((milliseconds * 60) + 500) / 1000;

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
        : this(name, Timeline(name, firstFrame, frameDurations, repeat), repeat, [.. Enumerable.Range(firstFrame, frameDurations.Count)])
    {
    }

    private static (int Frame, int Ticks)[] Timeline(string name, int firstFrame, IReadOnlyList<int> frameDurations, SdkPluginAnimationRepeat repeat)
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

        return [.. SdkPluginAnimationTimeline.Expand(frameDurations, repeat).Select(entry => (firstFrame + entry.Frame, entry.Duration))];
    }

    private SpriteAnimationClip(
        string name, IReadOnlyList<(int Frame, int Ticks)> timeline, SdkPluginAnimationRepeat repeat, IReadOnlyList<int> poses, (SpriteSheet Sheet, SpriteTag Tag)? source = null)
    {
        this.poses = poses;
        this.source = source;
        Name = name;
        Repeat = repeat;
        FrameDurations = [.. timeline.Select(entry => entry.Ticks)];
        FrameIndices = [.. timeline.Select(entry => entry.Frame)];
        FrameStartTicks = BuildFrameStartTicks(FrameDurations);
        DurationTicks = FrameDurations.Sum();
    }

    public string Name { get; }

    public SdkPluginAnimationRepeat Repeat { get; }

    /// <summary>True for a clip that starts over after its last tick, false for one that holds it.</summary>
    public bool Loops => Repeat is SdkPluginAnimationRepeat.Loop or SdkPluginAnimationRepeat.PingPong;

    /// <summary>The entries of the timeline, a ping-pong clip's way back included.</summary>
    public int FrameCount => FrameDurations.Count;

    public IReadOnlyList<int> FrameIndices { get; }

    public IReadOnlyList<int> FrameDurations { get; }

    public IReadOnlyList<int> FrameStartTicks { get; }

    public int DurationTicks { get; }

    /// <summary>
    /// The clip whose timeline answers <paramref name="call"/>: the one it names among <paramref name="clips"/>, or, for
    /// Animation.Pose, that one's drawings by their position. Refuses a clip the program never declared, which the binder
    /// has already rejected.
    /// </summary>
    public static SpriteAnimationClip For(IReadOnlyDictionary<string, SpriteAnimationClip> clips, SdkSpriteValue call)
    {
        if (!clips.TryGetValue(call.Asset, out var clip))
        {
            throw new InternalCompilerError($"Unknown animation clip '{call.Asset}'. Declare it with Animation.Clip(...).");
        }

        return call.Kind == SdkSpriteOperations.Kind.AnimationPose ? clip.Posed(call.Written) : clip;
    }

    // Each drawing for a tick, then, held, none: Animation.Frame of this clip is the pose at a position.
    private SpriteAnimationClip Posed(ResolvedTargetIntrinsicCall call)
    {
        var (named, position) = (call.Argument(0), call.Argument(1));
        if (source is var (_, tag) && tag.Files.DistinctBy(file => file.Poses).Count() > 1)
        {
            var counts = tag.Files.Select(file => $"{file.Poses} in '{file.File}'").ToArray();
            throw Diagnostics.Error(named.Span, DiagnosticCodes.ResourceContentInvalid,
                $"{named} needs a tag with as many drawings in every file of the character, and tag '{tag.Name}' has {string.Join(", ", counts[..^1])} and {counts[^1]}. Give them the same number.");
        }

        if (SdkCallReader.IntegerValue(position.Expression) is not { } index)
        {
            if (source is var (sheet, _) && sheet.Frames.Count > NoFrame)
            {
                throw Diagnostics.Error(position.Span, DiagnosticCodes.SdkArgumentOutOfRange,
                    $"{position} is computed at run time, and '{Path.GetFileName(sheet.SourcePath)}' has {sheet.Frames.Count} frames: with more than {NoFrame}, no number is left for a position the tag does not have. Move some frames to another sprite, or use a constant.");
            }
        }
        else if (index < 0 || index >= poses.Count)
        {
            throw Diagnostics.Error(position.Span, DiagnosticCodes.SdkArgumentOutOfRange,
                $"{position} asks for drawing {index} of animation clip '{Name}', which has {DiagnosticText.Count(poses.Count, "drawing")}. "
                + (poses.Count == 1 ? "Choose drawing 0." : $"Choose one from 0 to {poses.Count - 1}."));
        }

        return new(Name, [.. poses.Append(NoFrame).Select(frame => (frame, 1))], SdkPluginAnimationRepeat.Once, poses);
    }

    /// <summary>The tick Animation.Advance gives after <paramref name="tick"/>: the next, then the first (a looping clip) or the last (a one-pass clip) at the end.</summary>
    public int NextTick(int tick) => tick < DurationTicks - 1 ? tick + 1 : Loops ? 0 : DurationTicks - 1;

    public (int Limit, int AtLimit) Advance => (DurationTicks - 1, NextTick(DurationTicks - 1));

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

    /// <summary>
    /// The frame at <paramref name="tick"/>, which wraps around a looping clip and stops at the end of a one-pass one. A
    /// negative one is the byte a counter holds for it.
    /// </summary>
    public int FrameAtTick(int tick)
    {
        if (tick < 0) tick = (byte)tick;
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
