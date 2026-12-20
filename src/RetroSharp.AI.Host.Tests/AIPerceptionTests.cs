namespace RetroSharp.AI.Host.Tests;

using Xunit;

/// <summary>
/// The host perceives how the player moves around the companion from their sampled positions, as a companion would
/// notice it, and reports each observation once per occurrence; ordinary walking reports nothing.
/// </summary>
public sealed class AIPerceptionTests
{
    // Emberwick walks one pixel a frame: 12 pixels between samples taken every 200 ms.
    private const int Pace = 12;

    // The fixture's facing enum: Down, Up, Right, Left, as Emberwick's.
    private const byte FacingDown = 0;
    private const byte FacingRight = 2;

    // The fixture's change list labels its tiles house, pond, rock and well: the well is the notable one.
    private const byte Well = 3;
    private const byte Rock = 2;

    private static readonly (int X, int Y) Left = (-1, 0);
    private static readonly (int X, int Y) Right = (1, 0);

    [Fact]
    public void Standing_still_for_a_while_is_noticed_once()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Stand(seconds: 30);

        Assert.Equal(["player_idle"], walk.Seen);
    }

    // #4738: how long observations of a name usually hold is the median of the last five that ended, each from its report
    // to the sample that saw it over; none before one ended.
    [Fact]
    public void How_long_an_observation_usually_holds_is_the_median_of_its_last_five_holds()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));
        var before = walk.UsualHold("player_idle");

        // Each time, the hero stands still until it is noticed, stays so many seconds, then walks on past the cooldown.
        walk.Stand(seconds: 6);
        var usual = new List<TimeSpan?>();
        foreach (var seconds in new[] { 2, 1, 5, 1, 3, 4 })
        {
            walk.Stand(seconds).Step(Pace, 0, times: 100).Stand(seconds: 6);
            usual.Add(walk.UsualHold("player_idle"));
        }

        Assert.True(walk.Seen.Count(name => name == "player_idle") == 7, "Standing still must be noticed before each hold.");
        Assert.Null(before);
        // Each hold lasts to the step after it, 0.2 s more: after 2 and 1, their mean; after all six, the last five's middle.
        Assert.Equal((TimeSpan.FromSeconds(1.7), TimeSpan.FromSeconds(3.2)), (usual[1], usual[^1]));
    }

    [Fact]
    public void Stopping_close_and_facing_the_companion_is_noticed()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100));

        walk.Step(-Pace, 0, times: 2).Stand(seconds: 2);

        Assert.Equal(["player_faces_companion"], walk.Seen);
    }

    [Fact]
    public void Turning_away_after_facing_the_companion_is_noticed()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100));

        walk.Step(-Pace, 0, times: 2).Stand(seconds: 2).Step(Pace, 0).Stand(seconds: 2);

        Assert.Equal(["player_faces_companion", "player_turns_from_companion"], walk.Seen);
    }

    // A game that declares its hero's facing (AI.ExposePlayerFacing) turns him in place, with no step to read it from.
    [Fact]
    public void Turning_in_place_to_face_the_companion_and_away_is_noticed_when_the_game_declares_the_facing()
    {
        var walk = new Walk(player: (130, 100), companion: (100, 100), facing: Right);

        walk.Stand(seconds: 2).Face(Left).Stand(seconds: 2).Face(Right);

        Assert.Equal(["player_faces_companion", "player_turns_from_companion"], walk.Seen);
    }

    // A knockback moves the hero toward the companion while he faces away: the declared facing, not the step, is his.
    [Fact]
    public void A_step_toward_the_companion_does_not_turn_a_hero_whose_facing_the_game_declares()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100), facing: Right);

        walk.Step(-Pace, 0, times: 2).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Running_straight_away_from_the_companion_is_noticed()
    {
        var walk = new Walk(player: (124, 100), companion: (100, 100));

        walk.Step(Pace, 0, times: 12);

        Assert.Equal(["player_flees_companion"], walk.Seen);
    }

    // An act is noticed within its window, but holds while what it left lasts, until that is over too.
    [Fact]
    public void Running_off_holds_while_the_player_stays_away_from_the_companion()
    {
        var walk = new Walk(player: (124, 100), companion: (100, 100));

        var away = walk.Step(Pace, 0, times: 12).Stand(seconds: 10).Holds("player_flees_companion");
        var back = walk.Step(-Pace, 0, times: 9).Holds("player_flees_companion");

        Assert.Equal((true, false), (away, back));
    }

    [Fact]
    public void Turning_away_holds_while_the_player_keeps_his_back_to_the_companion()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100));

        var turned = walk.Step(-Pace, 0, times: 2).Stand(seconds: 2).Step(Pace, 0).Stand(seconds: 14).Holds("player_turns_from_companion");
        var facingAgain = walk.Step(-Pace, 0).Holds("player_turns_from_companion");

        Assert.Equal((true, false), (turned, facingAgain));
    }

    [Fact]
    public void Circling_the_companion_holds_while_the_player_stays_by_her()
    {
        var walk = new Walk(player: (140, 100), companion: (100, 100));

        var byHer = walk.CircleAround(radius: 40, degreesPerStep: 10, steps: 40).Stand(seconds: 15).Holds("player_circles_companion");
        var gone = walk.Step(Pace, 0, times: 10).Holds("player_circles_companion");

        Assert.Equal((true, false), (byHer, gone));
    }

    // Walking on together, she following him, leaves the place he circled her at: the circle is over.
    [Fact]
    public void Circling_the_companion_is_over_once_both_walk_on_together()
    {
        var walk = new Walk(player: (140, 100), companion: (100, 100));

        var circled = walk.CircleAround(radius: 40, degreesPerStep: 10, steps: 40).Holds("player_circles_companion");
        var walkedOn = walk.Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 10).Holds("player_circles_companion");

        Assert.Equal((true, false), (circled, walkedOn));
    }

    // A dialogue on screen, a reload, a room change or a jump makes the host forget what it saw: what it saw is over.
    [Fact]
    public void An_observation_is_over_once_perception_forgets_what_it_saw()
    {
        var walk = new Walk(player: (124, 100), companion: (100, 100));
        var ranOff = walk.Step(Pace, 0, times: 12).Holds("player_flees_companion");
        var forgotten = walk.Forget().Stand(seconds: 1).Holds("player_flees_companion");

        Assert.Equal((true, false), (ranOff, forgotten));
    }

    [Fact]
    public void Following_the_companion_as_she_walks_is_noticed_once()
    {
        var walk = new Walk(player: (60, 100), companion: (100, 100));

        walk.Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 20);

        Assert.Equal(["player_chases_companion"], walk.Seen);
    }

    [Fact]
    public void Walking_a_full_circle_around_the_companion_is_noticed()
    {
        var walk = new Walk(player: (140, 100), companion: (100, 100));

        walk.CircleAround(radius: 40, degreesPerStep: 10, steps: 40);

        Assert.Equal(["player_circles_companion"], walk.Seen);
    }

    [Fact]
    public void Circling_a_stationary_or_slightly_shifting_companion_in_either_direction_or_after_walking_together_is_noticed()
    {
        // Four-direction D-pad square around a stationary companion.
        var square = new Walk(player: (124, 100), companion: (100, 100));
        square.Step(0, Pace, times: 2)
            .Step(-Pace, 0, times: 4)
            .Step(0, -Pace, times: 4)
            .Step(Pace, 0, times: 4)
            .Step(0, Pace, times: 3);
        Assert.Equal(["player_circles_companion"], square.Seen);

        // Counter-clockwise orbit.
        var counterClockwise = new Walk(player: (140, 100), companion: (100, 100));
        counterClockwise.CircleAround(radius: 40, degreesPerStep: -10, steps: 40);
        Assert.Equal(["player_circles_companion"], counterClockwise.Seen);

        // Walking together for several seconds, then the companion stops and the player circles her immediately.
        var afterFollowing = new Walk(player: (132, 100), companion: (100, 100));
        afterFollowing.Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 20)
            .CircleAround(radius: 40, degreesPerStep: 10, steps: 40);
        Assert.Equal(["player_circles_companion"], afterFollowing.Seen);

        // Companion shifts slightly (12 px, within CircleCompanionTravel) while the player circles her.
        var slightShift = new Walk(player: (140, 100), companion: (100, 100));
        slightShift.CircleAround(radius: 40, degreesPerStep: 10, steps: 12, companionDx: 1)
            .CircleAround(radius: 40, degreesPerStep: 10, steps: 28, startDegrees: 120);
        Assert.Equal(["player_circles_companion"], slightShift.Seen);

        // Two brief pauses (each <= StopTime) during the circle do not break a continuous orbit.
        var briefPauses = new Walk(player: (140, 100), companion: (100, 100));
        briefPauses.CircleAround(radius: 40, degreesPerStep: 15, steps: 8, startDegrees: 0)
            .Stand(seconds: 1)
            .CircleAround(radius: 40, degreesPerStep: 15, steps: 8, startDegrees: 120)
            .Stand(seconds: 1)
            .CircleAround(radius: 40, degreesPerStep: 15, steps: 10, startDegrees: 240);
        Assert.Equal(["player_circles_companion"], briefPauses.Seen);
    }

    // Turning four corners around a room or obstacle while the companion follows behind rotates the relative vector a
    // full turn, yet both actors walked on together rather than the player orbiting a stationary companion.
    [Fact]
    public void Walking_a_four_corner_loop_while_the_companion_follows_is_not_circling()
    {
        var walk = new Walk(player: (132, 100), companion: (100, 100));

        walk.Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 3)
            .Step(0, Pace, companionDx: Pace, companionDy: 0, times: 3)
            .Step(0, Pace, companionDx: 0, companionDy: Pace, times: 3)
            .Step(-Pace, 0, companionDx: 0, companionDy: Pace, times: 3)
            .Step(-Pace, 0, companionDx: -Pace, companionDy: 0, times: 3)
            .Step(0, -Pace, companionDx: -Pace, companionDy: 0, times: 3)
            .Step(0, -Pace, companionDx: 0, companionDy: -Pace, times: 3)
            .Step(Pace, 0, companionDx: 0, companionDy: -Pace, times: 3)
            .Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Stepping_aside_or_moving_together_in_a_tight_loop_is_not_circling()
    {
        // Companion drifts 36 px (> CircleCompanionTravel = 24) while the player orbits at radius 40 (~270 px, well
        // over 4x companion travel): proves CircleCompanionTravel independently of the 1:4 ratio.
        var steppedAside = new Walk(player: (140, 100), companion: (100, 100));
        steppedAside.CircleAround(radius: 40, degreesPerStep: 10, steps: 36, companionDx: 1)
            .CircleAround(radius: 40, degreesPerStep: 10, steps: 4, startDegrees: 360);
        Assert.Empty(steppedAside.Seen);

        // Companion travel (~20 px) stays within CircleCompanionTravel (24 px), yet exceeds a quarter of the player's
        // own orbit path (~64 px) as both weave around each other in opposite tiny circles.
        var mutualWeave = new Walk(player: (110, 100), companion: (97, 100));
        mutualWeave.MutualOrbit(playerRadius: 10, companionRadius: 3, degreesPerStep: 10, steps: 40);
        Assert.Empty(mutualWeave.Seen);
    }

    [Fact]
    public void Brushing_closely_past_or_straddling_across_the_companion_is_not_circling()
    {
        // Passing back and forth within near-overlap distance (2 px off center) flips atan2 nearly pi each pass.
        var nearOverlap = new Walk(player: (124, 102), companion: (100, 100));
        nearOverlap.Step(-Pace, 0, times: 4)
            .Step(0, -4, times: 1)
            .Step(Pace, 0, times: 4)
            .Step(0, 4, times: 1)
            .Step(-Pace, 0, times: 4);
        Assert.Empty(nearOverlap.Seen);

        // Fast single-sample straddle straight across the companion: both endpoints stay outside CircleMinDistance
        // (12.65 px), yet each crossing jumps bearing by ~143 degrees (>= 90 degrees).
        var straddle = new Walk(player: (112, 104), companion: (100, 100));
        straddle.Step(-24, 0, times: 1)
            .Step(0, -8, times: 1)
            .Step(24, 0, times: 1)
            .Step(0, 8, times: 1)
            .Step(-24, 0, times: 1);
        Assert.Empty(straddle.Seen);
    }

    [Fact]
    public void Unrelated_half_turns_separated_by_a_stop_leaving_radius_or_heavy_zigzagging_are_not_circling()
    {
        // Half a turn, a 2-second stop (> StopTime), then the rest of the turn within CircleWindow.
        var stoppedMidway = new Walk(player: (140, 100), companion: (100, 100));
        stoppedMidway.CircleAround(radius: 40, degreesPerStep: 10, steps: 18)
            .Stand(seconds: 2)
            .CircleAround(radius: 40, degreesPerStep: 10, steps: 22, startDegrees: 180);
        Assert.Empty(stoppedMidway.Seen);

        // Half a turn, stepping outside CircleRadius (to 92 px) and returning, then the rest of the turn.
        var leftRadius = new Walk(player: (140, 100), companion: (100, 100));
        leftRadius.CircleAround(radius: 40, degreesPerStep: 10, steps: 18)
            .Step(-Pace, 0, times: 5)
            .Step(Pace, 0, times: 5)
            .CircleAround(radius: 40, degreesPerStep: 10, steps: 22, startDegrees: 180);
        Assert.DoesNotContain("player_circles_companion", leftRadius.Seen);

        // Heavy zigzagging back and forth around a stationary companion accumulates 360 net degrees with low coherence.
        var zigzag = new Walk(player: (140, 100), companion: (100, 100));
        zigzag.CircleAround(radius: 40, degreesPerStep: 15, steps: 8, startDegrees: 0)
            .CircleAround(radius: 40, degreesPerStep: -15, steps: 6, startDegrees: 120)
            .CircleAround(radius: 40, degreesPerStep: 15, steps: 10, startDegrees: 30)
            .CircleAround(radius: 40, degreesPerStep: -15, steps: 6, startDegrees: 180)
            .CircleAround(radius: 40, degreesPerStep: 15, steps: 10, startDegrees: 90)
            .CircleAround(radius: 40, degreesPerStep: -15, steps: 4, startDegrees: 240)
            .CircleAround(radius: 40, degreesPerStep: 15, steps: 14, startDegrees: 180);
        Assert.Empty(zigzag.Seen);
    }

    [Fact]
    public void Pacing_back_and_forth_is_noticed()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Step(Pace, 0, times: 4).Step(-Pace, 0, times: 4).Step(Pace, 0, times: 4).Step(-Pace, 0, times: 4).Step(Pace, 0, times: 4);

        Assert.Equal(["player_paces"], walk.Seen);
    }

    [Fact]
    public void Walking_around_with_the_companion_in_tow_is_not_noticed()
    {
        var walk = new Walk(player: (100, 100), companion: (68, 100));

        walk.Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 20)
            .Step(0, -Pace, companionDx: Pace, companionDy: 0, times: 3)
            .Step(0, -Pace, companionDx: 0, companionDy: -Pace, times: 20)
            .Step(Pace, 0, companionDx: 0, companionDy: -Pace, times: 3)
            .Step(Pace, 0, companionDx: Pace, companionDy: 0, times: 10);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Walking_past_a_companion_who_stays_put_is_not_noticed()
    {
        var walk = new Walk(player: (40, 200), companion: (100, 100));

        walk.Step(Pace, 0, times: 20).Step(0, -Pace, times: 15).Step(-Pace, 0, times: 10);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void A_companion_in_another_room_is_not_perceived()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100), companionRoom: 2);

        walk.Step(-Pace, 0, times: 2).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Nothing_is_noticed_while_perception_is_paused()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Pause(seconds: 30);

        Assert.Empty(walk.Seen);
    }

    // A dialogue on screen pauses perception: the hero who stood idle before it and stands where he stood after it is the
    // same idle hero, however long it lasted.
    [Fact]
    public void An_observation_that_lasts_through_a_pause_is_reported_once_and_still_holds()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100));

        walk.Step(-Pace, 0, times: 2).Stand(seconds: 7).Pause(seconds: 40).Stand(seconds: 10);

        Assert.Equal(["player_faces_companion", "player_idle"], walk.Seen);
        Assert.Equal((true, true), (walk.Holds("player_faces_companion"), walk.Holds("player_idle")));
    }

    [Fact]
    public void The_time_perception_is_paused_does_not_count_as_standing_still()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        var paused = walk.Stand(seconds: 3).Pause(seconds: 40).Stand(seconds: 2).Seen;
        var after = walk.Stand(seconds: 2).Seen;

        Assert.Empty(paused);
        Assert.Equal(["player_idle"], after);
    }

    [Fact]
    public void Walking_on_after_a_pause_lets_the_observation_be_noticed_again()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Stand(seconds: 7).Pause(seconds: 40).Step(0, Pace).Stand(seconds: 7);

        Assert.Equal(["player_idle", "player_idle"], walk.Seen);
    }

    [Fact]
    public void An_observation_repeats_only_after_its_cooldown()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Stand(seconds: 7).Step(0, Pace).Stand(seconds: 7).Step(0, Pace).Stand(seconds: 20);

        Assert.Equal(["player_idle", "player_idle"], walk.Seen);
    }

    [Fact]
    public void Stopping_close_with_the_back_to_the_companion_is_not_noticed()
    {
        var walk = new Walk(player: (88, 100), companion: (100, 100));

        walk.Step(Pace, 0, times: 2).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Walking_straight_off_from_afar_is_not_noticed()
    {
        var walk = new Walk(player: (180, 100), companion: (100, 100));

        walk.Step(Pace, 0, times: 12);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Walking_up_to_a_companion_who_stays_put_is_not_noticed()
    {
        var walk = new Walk(player: (220, 100), companion: (100, 100));

        walk.Step(-Pace, 0, times: 8);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Walking_somewhere_and_back_once_is_not_noticed()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Step(Pace, 0, times: 8).Step(-Pace, 0, times: 8);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void A_jump_away_from_the_companion_is_not_running_away()
    {
        var walk = new Walk(player: (124, 100), companion: (100, 100));

        walk.Stand(seconds: 1).Jump(250, 100).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    // A dialogue that ends in a teleport: the pause is cut out of perception's time, so the step after it is still a jump.
    [Fact]
    public void A_jump_across_a_pause_is_not_running_away()
    {
        var walk = new Walk(player: (124, 100), companion: (100, 100));

        walk.Stand(seconds: 1).Pause(seconds: 10).Jump(250, 100).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void A_new_room_forgets_where_the_player_was_heading()
    {
        var walk = new Walk(player: (160, 100), companion: (100, 100));

        walk.Step(-Pace, 0, times: 2).Enter(room: 2).Stand(seconds: 2);

        Assert.Empty(walk.Seen);
    }

    [Fact]
    public void Each_observation_says_what_was_seen_in_words_without_counts()
    {
        var walk = new Walk(player: (300, 100), companion: (100, 100));

        walk.Stand(seconds: 7);

        var observation = Assert.Single(walk.Observations);
        Assert.Equal(AISyntheticEventKind.Observation, observation.Kind);
        Assert.NotEmpty(observation.Reason);
        Assert.DoesNotContain(observation.Reason, char.IsDigit);
    }

    [Fact]
    public async Task A_reload_of_the_game_state_forgets_what_was_seen()
    {
        await using var game = await PerceivingGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        var before = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(4), onlyDialogue: false);

        game.Ram.WriteUInt16(TestFixtures.TickAddress, 1);
        var reloaded = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);
        var after = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(4), onlyDialogue: false);

        Assert.Equal("timeout", before.Reason);
        Assert.Equal("resync", reloaded.Reason);
        Assert.Equal("timeout", after.Reason);
    }

    // A client that acts seconds after an observation was made (an LLM turn) asks whether it still holds: the hero stood
    // still, then walked on.
    [Fact]
    public async Task An_observation_holds_until_the_hero_moves_on_and_is_then_withdrawn()
    {
        await using var game = await PerceivingGame.StartAsync();
        var cursor = game.Runtime.CreateEventCursor();
        var lateClient = game.Runtime.CreateEventCursor();
        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);
        var idle = Assert.Single(woke.SyntheticEvents);

        game.Pass(TimeSpan.FromSeconds(3));
        await game.Runtime.ServiceStepAsync();
        var stillStanding = (game.Runtime.Holds(idle), game.Runtime.Age(idle), string.Join(", ", game.Runtime.CurrentObservations().Select(o => o.Name)));

        game.Ram.WriteUInt16(TestFixtures.HeroXAddress, 304);
        game.Pass(TimeSpan.FromSeconds(1));
        await game.Runtime.ServiceStepAsync();
        var walking = (game.Runtime.Holds(idle), game.Runtime.Age(idle), string.Join(", ", game.Runtime.CurrentObservations().Select(o => o.Name)));
        var late = await game.Runtime.WaitForEventsAsync(lateClient, TimeSpan.FromSeconds(1), onlyDialogue: false);

        Assert.Equal((true, TimeSpan.FromSeconds(3), "player_idle"), stillStanding);
        Assert.Equal((false, TimeSpan.FromSeconds(4), string.Empty), walking);
        Assert.Equal("timeout", late.Reason);
        Assert.Empty(late.SyntheticEvents);
    }

    // #4738: a client that takes a while to act wakes on an observation only when observations of its kind usually hold
    // longer than that, so that what it does lands while the observation holds; one that acts sooner wakes on it.
    [Fact]
    public async Task An_observation_wakes_a_client_that_acts_before_its_kind_usually_ends_and_not_a_slower_one()
    {
        await using var game = await PerceivingGame.StartAsync();
        var fast = game.Runtime.CreateEventCursor();
        var slow = game.Runtime.CreateEventCursor();
        var late = game.Runtime.CreateEventCursor();

        // The hero stands still until it is noticed, which wakes even a slow client, since no one knows yet how long
        // standing still holds; he walks on 3 s later: it held 3 s.
        var first = await game.Runtime.WaitForEventsAsync(fast, TimeSpan.FromSeconds(10), onlyDialogue: false, latency: TimeSpan.FromSeconds(6));
        game.Pass(TimeSpan.FromSeconds(3));
        await game.Runtime.ServiceStepAsync();
        game.Ram.WriteUInt16(TestFixtures.HeroXAddress, 304);
        game.Pass(TimeSpan.FromSeconds(0.2));
        await game.Runtime.ServiceStepAsync();
        await game.Runtime.WaitForEventsAsync(slow, TimeSpan.Zero, onlyDialogue: false);
        await game.Runtime.WaitForEventsAsync(late, TimeSpan.Zero, onlyDialogue: false);

        // He stands still again, past the cooldown. A client that waits again 1 s later counts that second too.
        game.Pass(TimeSpan.FromSeconds(21));
        await game.Runtime.ServiceStepAsync();
        var fastWoke = await game.Runtime.WaitForEventsAsync(fast, TimeSpan.Zero, onlyDialogue: false, latency: TimeSpan.FromSeconds(1));
        var slowWoke = await game.Runtime.WaitForEventsAsync(slow, TimeSpan.Zero, onlyDialogue: false, latency: TimeSpan.FromSeconds(6));
        game.Pass(TimeSpan.FromSeconds(1));
        await game.Runtime.ServiceStepAsync();
        var lateWoke = await game.Runtime.WaitForEventsAsync(late, TimeSpan.Zero, onlyDialogue: false, latency: TimeSpan.FromSeconds(2.5));

        Assert.Equal("observation", first.Reason);
        Assert.Equal(("observation", "timeout", "timeout"), (fastWoke.Reason, slowWoke.Reason, lateWoke.Reason));
    }

    // #4364: the host judges an action by the wake its client received last. The hero stood still and then walked on: the
    // move of the client that woke on him answers a moment that is over and is not sent, while a client that never woke on
    // him moves the companion, and so does the first one after its next wake, which is no observation.
    [Fact]
    public async Task A_move_is_over_only_for_the_client_whose_last_wake_was_the_observation_that_no_longer_holds()
    {
        await using var game = await FakeGame.StartAsync(perception: true);
        var client = game.Runtime.CreateEventCursor();
        var woke = await game.Runtime.WaitForEventsAsync(client, TimeSpan.FromSeconds(10), onlyDialogue: false);
        game.Ram.WriteUInt16(TestFixtures.HeroXAddress, 304);
        game.Clock.Advance(TimeSpan.FromSeconds(1));
        game.RunFrames(60);
        await game.Runtime.ServiceStepAsync();

        var late = await game.CallAsync(game.FollowTool, [], client);
        var sentAfterLate = game.Applied.Count;
        var another = await game.CallAsync(game.FollowTool, []);
        var next = await game.Runtime.WaitForEventsAsync(client, TimeSpan.FromSeconds(1), onlyDialogue: false);
        var afterNextWake = await game.CallAsync(game.FollowTool, [], client);

        Assert.Equal(("observation", "player_idle"), (woke.Reason, Assert.Single(woke.SyntheticEvents).Name));
        Assert.Equal((false, "over", 0), (late.IsError, Status(late), sentAfterLate));
        Assert.Equal("timeout", next.Reason);
        Assert.Equal(("applied", "applied", 2), (Status(another), Status(afterNextWake), game.Applied.Count));

        static string Status(AIToolOutcome outcome) => outcome.Payload["status"]!.GetValue<string>();
    }

    [Fact]
    public async Task A_busy_game_pauses_perception_and_dialogue_state_alone_does_not()
    {
        // AIMailbox.busy = 1 pauses perception even with AI dialogue closed (bag, sign, or explicit busy).
        await using (var busyGame = await PerceivingGame.StartAsync(busy: true, dialogueState: 0))
        {
            var cursor = busyGame.Runtime.CreateEventCursor();
            var woke = await busyGame.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

            Assert.Equal("timeout", woke.Reason);
            Assert.Empty(woke.SyntheticEvents);
        }

        // The dialogue-state term is retired: without AIMailbox.busy, perception is not paused.
        await using (var freeGame = await PerceivingGame.StartAsync(busy: false, dialogueState: 2))
        {
            var cursor = freeGame.Runtime.CreateEventCursor();
            var woke = await freeGame.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

            Assert.Equal("observation", woke.Reason);
            Assert.Equal("player_idle", Assert.Single(woke.SyntheticEvents).Name);
        }
    }

    [Fact]
    public async Task An_observation_by_the_water_carries_the_water_near_the_player()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (24, 24));
        var cursor = game.Runtime.CreateEventCursor();

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        var observation = Assert.Single(woke.SyntheticEvents);
        Assert.Equal("player_idle", observation.Name);
        Assert.Equal(["water"], observation.Terrain);
        // A game that declares no facing says nothing of what is ahead of its hero.
        Assert.Empty(observation.Ahead);
    }

    [Fact]
    public async Task An_observation_by_a_house_the_game_drew_carries_the_house()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (100, 80));
        // The game's Scene.SetTile drew a house at column 12 of row 10 of the village, pixels (96..104, 80..88) (#4280).
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 12, 10, 0]);
        var cursor = game.Runtime.CreateEventCursor();

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        var observation = Assert.Single(woke.SyntheticEvents);
        Assert.Equal("player_idle", observation.Name);
        Assert.Equal(["house"], observation.Terrain);
    }

    // A 16-pixel hero stands at (40, 119), his body's centre at (48, 127): the village's trees fill row 17 below him and
    // the game drew a rock at column 7 of row 15, beside him. What he faces is ahead of him; the rest is around him.
    [Theory]
    [InlineData(FacingDown, "tree", "rock")]
    [InlineData(FacingRight, "rock", "tree")]
    public async Task An_observation_says_what_the_hero_faces_apart_from_what_is_around_him(byte facing, string ahead, string around)
    {
        await using var game = await PerceivingGame.StartAsync(hero: (40, 119), facing: facing);
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 7, 15, 2]);
        var cursor = game.Runtime.CreateEventCursor();

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        var observation = Assert.Single(woke.SyntheticEvents);
        Assert.Equal([ahead], observation.Ahead);
        Assert.Equal([around], observation.Terrain);
    }

    // A facing value no direction label names, such as a game's None, faces no way: nothing is ahead, all is around.
    [Fact]
    public async Task A_hero_who_faces_no_way_has_nothing_ahead_of_him()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (40, 119), facing: 4);
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 7, 15, 2]);
        var cursor = game.Runtime.CreateEventCursor();

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        var observation = Assert.Single(woke.SyntheticEvents);
        Assert.Empty(observation.Ahead);
        Assert.Equal(["rock", "tree"], observation.Terrain);
    }

    [Fact]
    public async Task Turning_in_place_changes_what_is_ahead_of_the_hero()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (40, 119), facing: FacingDown);
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 7, 15, 2]);
        var cursor = game.Runtime.CreateEventCursor();
        var facingTheTrees = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        // He steps aside and back only so that standing still is noticed again, then turns to the rock where he stood: his
        // last step is to the left, his facing to the right.
        game.Ram.WriteUInt16(TestFixtures.HeroXAddress, 41);
        await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(1), onlyDialogue: false);
        game.Ram.WriteUInt16(TestFixtures.HeroXAddress, 40);
        game.Ram.WriteByte(TestFixtures.PlayerFacingAddress, FacingRight);
        var facingTheRock = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(30), onlyDialogue: false);

        Assert.Equal(["tree"], Assert.Single(facingTheTrees.SyntheticEvents).Ahead);
        Assert.Equal(["rock"], Assert.Single(facingTheRock.SyntheticEvents).Ahead);
    }

    [Fact]
    public async Task An_observation_away_from_notable_terrain_carries_none()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (100, 80));
        var cursor = game.Runtime.CreateEventCursor();

        var woke = await game.Runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);

        var observation = Assert.Single(woke.SyntheticEvents);
        Assert.Equal("player_idle", observation.Name);
        Assert.Empty(observation.Terrain);
    }

    // The game draws a well (a tile its tileset marks notable) at column 12 of row 10, pixels (96..104, 80..88); the hero
    // walks to it from 60 pixels east and comes within 32 pixels of it at x 136, the second step.
    [Fact]
    public async Task Coming_upon_a_notable_thing_is_noticed_once_in_a_game_and_holds_while_he_stays_by_it()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (160, 80));
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 12, 10, Well]);
        var cursor = game.Runtime.CreateEventCursor();

        var stillFar = await game.WalkAsync(cursor, -Pace, 0, steps: 1);
        var arrived = await game.WalkAsync(cursor, -Pace, 0, steps: 1);
        var found = Assert.Single(arrived, observation => observation.Name == "player_finds");
        var byIt = await game.WalkAsync(cursor, -Pace, 0, steps: 3);
        var heldByIt = game.Runtime.Holds(found);
        var awayAndBack = await game.WalkAsync(cursor, Pace, 0, steps: 5);
        var heldAway = game.Runtime.Holds(found);
        awayAndBack.AddRange(await game.WalkAsync(cursor, -Pace, 0, steps: 5));

        Assert.Empty(stillFar);
        Assert.Equal((AISyntheticEventKind.Observation, "well", "The player came upon the well."), (found.Kind, found.Thing, found.Reason));
        Assert.Equal(["well"], found.Terrain);
        Assert.DoesNotContain(byIt, observation => observation.Name == "player_finds");
        Assert.True(heldByIt);
        Assert.False(heldAway);
        Assert.DoesNotContain(awayAndBack, observation => observation.Name == "player_finds");
    }

    [Fact]
    public async Task A_room_change_or_a_reloaded_state_does_not_make_a_found_thing_new_but_a_new_game_does()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (160, 80));
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 12, 10, Well]);
        var cursor = game.Runtime.CreateEventCursor();
        var saved = game.Ram.SaveSnapshot();
        var first = await game.WalkAsync(cursor, -Pace, 0, steps: 5);
        var found = Assert.Single(first, observation => observation.Name == "player_finds");

        // A state reloaded where he stands by the well: the find made before is over, and the well is not found again.
        game.Ram.WriteUInt16(TestFixtures.TickAddress, 1);
        var reloadedByIt = await game.WalkAsync(cursor, 0, 0, steps: 2);
        var heldReloaded = game.Runtime.Holds(found);

        // Through a door to another room and back by it: the find made before is over, though he stands by the well again.
        game.Ram.WriteByte(TestFixtures.PlayerRoomAddress, 1);
        var elsewhere = await game.WalkAsync(cursor, 0, 0, steps: 3);
        game.Ram.WriteByte(TestFixtures.PlayerRoomAddress, 0);
        var back = await game.WalkAsync(cursor, 0, 0, steps: 3);
        var heldBack = game.Runtime.Holds(found);

        // A state saved before he found it, reloaded: the hero walks to it again in the same game.
        game.Ram.RestoreSnapshot(saved);
        var reloaded = await game.WalkAsync(cursor, -Pace, 0, steps: 5);

        // A new game: the same well is found anew.
        TestFixtures.EmitRomEvent(game.Ram, eventId: 3);
        var newGame = await game.WalkAsync(cursor, 0, 0, steps: 3);

        Assert.Contains(reloadedByIt, observation => observation.Name == "state_reloaded");
        Assert.False(heldReloaded);
        Assert.False(heldBack);
        Assert.Contains(reloaded, observation => observation.Name == "state_reloaded");
        Assert.DoesNotContain([.. reloadedByIt, .. elsewhere, .. back, .. reloaded], observation => observation.Name == "player_finds");
        Assert.Equal("well", Assert.Single(newGame, observation => observation.Name == "player_finds").Thing);
    }

    // The village's trees and a rock the game drew are classed but not notable: by them, nothing is found.
    [Fact]
    public async Task A_thing_the_game_does_not_declare_notable_is_not_found()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (40, 119));
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 7, 15, 2]);
        var cursor = game.Runtime.CreateEventCursor();

        var village = Assert.Single((await game.Runtime.ReadWorldAsync()).Scenes);
        Assert.Equal(["rock", "tree"], village.TerrainNear(40, 119, 32).Order());

        var byThem = await game.WalkAsync(cursor, 0, 0, steps: 10);

        Assert.DoesNotContain(byThem, observation => observation.Name == "player_finds");
    }

    // The hero starts on grass and walks east along a lake whose edge tiles come near him one sample after another.
    [Fact]
    public void A_sight_new_in_the_game_is_noticed_once_with_the_tiles_that_join_it_and_again_only_in_a_new_game()
    {
        var walk = new Walk(player: (0, 100), companion: (0, 300), tiles: Lake);

        walk.Step(Pace, 0, times: 10);
        var heldAlong = walk.Holds("player_sees_new");
        walk.Step(-Pace, 0, times: 10);
        var heldAway = walk.Holds("player_sees_new");
        walk.Stand(seconds: 30).Step(Pace, 0, times: 10).Step(-Pace, 0, times: 10);
        var oneGame = walk.Seen.Count(name => name == "player_sees_new");
        walk.BeginGame().Stand(seconds: 1).Step(Pace, 0, times: 10);

        Assert.Equal(1, oneGame);
        Assert.True(heldAlong);
        Assert.False(heldAway);
        Assert.Equal(2, walk.Seen.Count(name => name == "player_sees_new"));
        Assert.Equal(
            "The player came near something he has not seen before.",
            walk.Observations.First(observation => observation.Name == "player_sees_new").Reason);
    }

    // A new game a few seconds after a new sight: the lake is new again at once, the last game's cooldown left with it.
    [Fact]
    public void A_new_game_within_the_cooldown_of_a_new_sight_sees_it_anew_at_once()
    {
        var walk = new Walk(player: (0, 100), companion: (0, 300), tiles: Lake);

        walk.Step(Pace, 0, times: 10).Step(-Pace, 0, times: 10).BeginGame().Stand(seconds: 1).Step(Pace, 0, times: 10);

        Assert.Equal(2, walk.Seen.Count(name => name == "player_sees_new"));
    }

    // A room change ends a new sight, though the tiles of the room he enters are those it was of.
    [Fact]
    public void A_new_sight_ends_with_a_room_change()
    {
        var walk = new Walk(player: (0, 100), companion: (0, 300), tiles: Lake);

        walk.Step(Pace, 0, times: 5);
        var held = walk.Holds("player_sees_new");
        walk.Enter(room: 2);

        Assert.True(held);
        Assert.False(walk.Holds("player_sees_new"));
    }

    // What is near the hero where a game starts is no new sight, however long he stands there.
    [Fact]
    public void The_place_a_game_starts_in_is_no_new_sight()
    {
        var walk = new Walk(player: (100, 100), companion: (0, 300), tiles: Lake);

        walk.Stand(seconds: 60).BeginGame().Stand(seconds: 60);

        Assert.DoesNotContain("player_sees_new", walk.Seen);
    }

    // A notable well by the lake, near him from the sample its first edge is: the find is the sight of what comes near
    // with it, and the edges that come near after it join it.
    [Fact]
    public void A_notable_thing_found_among_new_tiles_is_one_find_and_no_new_sight()
    {
        var walk = new Walk(player: (0, 100), companion: (0, 300), tiles: Lake, things: x => x >= 48 ? [new AIPerceivedThing("well", "well")] : []);

        walk.Step(Pace, 0, times: 10).Step(-Pace, 0, times: 10).Stand(seconds: 30).Step(Pace, 0, times: 10);

        Assert.Equal(["player_finds"], walk.Seen.Where(name => name != "player_idle"));
    }

    // A find is no new sight reported: a new sight right after the well, away from it, is noticed at once.
    [Fact]
    public void A_find_starts_no_cooldown_of_new_sights()
    {
        var walk = new Walk(
            player: (0, 100),
            companion: (0, 300),
            tiles: x => x < 30 ? ["grass"] : x < 60 ? ["grass", "well"] : ["grass", "lake"],
            things: x => x is >= 30 and < 60 ? [new AIPerceivedThing("well", "well")] : []);

        walk.Step(Pace, 0, times: 5);

        Assert.Equal(["player_finds", "player_sees_new"], walk.Seen);
    }

    // A second new sight within the cooldown of the first, which no longer holds, waits for the cooldown while it stays
    // near, then is noticed.
    [Fact]
    public void A_new_sight_within_the_cooldown_of_the_last_is_noticed_once_it_passes_if_still_near()
    {
        var walk = new Walk(player: (0, 100), companion: (0, 300), tiles: x => x < 30 ? ["grass"] : x < 70 ? ["grass", "lake"] : ["grass", "house"]);

        walk.Step(Pace, 0, times: 3).Step(Pace, 0, times: 3);
        var early = walk.Seen.Count(name => name == "player_sees_new");
        walk.Stand(seconds: 25);

        Assert.Equal(1, early);
        Assert.Equal(2, walk.Seen.Count(name => name == "player_sees_new"));
    }

    // Grass everywhere; from x 40 on, the lake's edges, one more each 24 pixels east.
    private static IReadOnlyList<string> Lake(int x) =>
        x < 40 ? ["grass"] : ["grass", .. Enumerable.Range(0, ((x - 40) / 24) + 1).Select(edge => $"lake {edge}")];

    // The game draws a rock (tile 4 of the village's tileset) west of the hero, who walks to it from the map's east edge: the
    // sight is of the tile, and the observation carries the terrain around him as every observation does.
    [Fact]
    public async Task A_tile_the_game_draws_near_the_hero_is_a_new_sight_with_the_terrain_around_him()
    {
        await using var game = await PerceivingGame.StartAsync(hero: (160, 80));
        game.Ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 12, 10, Rock]);
        var cursor = game.Runtime.CreateEventCursor();

        var stillFar = await game.WalkAsync(cursor, -Pace, 0, steps: 1);
        var arrived = await game.WalkAsync(cursor, -Pace, 0, steps: 3);

        Assert.DoesNotContain(stillFar, observation => observation.Name == "player_sees_new");
        var sight = Assert.Single(arrived, observation => observation.Name == "player_sees_new");
        Assert.Equal(["rock"], sight.Terrain);
        Assert.True(game.Runtime.Holds(sight));
    }

    [Fact]
    public async Task Maps_the_host_cannot_read_leave_observations_without_terrain_and_say_so_once()
    {
        var ram = TestFixtures.CreateInitializedRam();
        ram.WriteUInt16(TestFixtures.HeroXAddress, 24);
        ram.WriteUInt16(TestFixtures.HeroYAddress, 24);
        ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        var clock = TestFixtures.RunningGameClock(ram);
        var log = new StringWriter();
        var noMaps = Directory.CreateTempSubdirectory("retrosharp-ai-no-maps-");
        try
        {
            await using var runtime = new AIHostRuntime(
                TestFixtures.LoadEmberManifest(includeBark: false, includePerception: true),
                ram,
                new EpisodicMemoryStore(clock: clock),
                noMaps.FullName,
                clock: clock,
                logWriter: log);
            await runtime.ConnectAsync();
            var cursor = runtime.CreateEventCursor();

            var idle = await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(10), onlyDialogue: false);
            ram.WriteUInt16(TestFixtures.HeroXAddress, 26);
            var idleAgain = await runtime.WaitForEventsAsync(cursor, TimeSpan.FromSeconds(30), onlyDialogue: false);

            Assert.Empty(Assert.Single(idle.SyntheticEvents).Terrain);
            Assert.Empty(Assert.Single(idleAgain.SyntheticEvents).Terrain);
            Assert.Single(log.ToString().Split('\n'), line => line.Contains("Observations carry no terrain", StringComparison.Ordinal));
        }
        finally
        {
            noMaps.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A game that declares its player and companion, standing apart in one room: the village, whose map's tileset classes
    /// its pond and its trees.
    /// </summary>
    private sealed class PerceivingGame : IAsyncDisposable
    {
        private readonly string assetsDir = TestFixtures.CreateTempEmberAssetsDir();

        private PerceivingGame(InMemoryEmulatorTransport ram, FakeAIHostClock clock, bool includeFacing)
        {
            Ram = ram;
            Clock = clock;
            Runtime = new AIHostRuntime(
                TestFixtures.LoadEmberManifest(includeBark: false, includePerception: true, includeWorld: true, includeFacing: includeFacing),
                ram,
                new EpisodicMemoryStore(clock: clock),
                assetsDir,
                clock: clock);
        }

        public AIHostRuntime Runtime { get; }

        public InMemoryEmulatorTransport Ram { get; }

        public FakeAIHostClock Clock { get; }

        public void Pass(TimeSpan time) => TestFixtures.Pass(Clock, Ram, time);

        /// <summary>
        /// The hero takes <paramref name="steps"/> steps of (<paramref name="dx"/>, <paramref name="dy"/>), one a sample,
        /// as a client waiting on the game sees them: the synthetic events each wait returns.
        /// </summary>
        public async Task<List<AISyntheticEvent>> WalkAsync(AIEventCursor cursor, int dx, int dy, int steps)
        {
            var seen = new List<AISyntheticEvent>();
            for (var step = 0; step < steps; step++)
            {
                Ram.WriteUInt16(TestFixtures.HeroXAddress, (ushort)(Ram.ReadUInt16(TestFixtures.HeroXAddress) + dx));
                Ram.WriteUInt16(TestFixtures.HeroYAddress, (ushort)(Ram.ReadUInt16(TestFixtures.HeroYAddress) + dy));
                var woke = await Runtime.WaitForEventsAsync(cursor, TimeSpan.FromMilliseconds(200), onlyDialogue: false);
                seen.AddRange(woke.SyntheticEvents);
            }

            return seen;
        }

        // With a facing, the game also declares its 16-pixel hero's facing (AI.ExposePlayerFacing), which holds it.
        public static async Task<PerceivingGame> StartAsync(bool busy = false, (int X, int Y)? hero = null, byte? facing = null, byte dialogueState = 0)
        {
            var (heroX, heroY) = hero ?? (300, 100);
            var ram = TestFixtures.CreateInitializedRam();
            ram.WriteByte(TestFixtures.BusyAddress, busy ? (byte)1 : (byte)0);
            ram.WriteUInt16(TestFixtures.HeroXAddress, (ushort)heroX);
            ram.WriteUInt16(TestFixtures.HeroYAddress, (ushort)heroY);
            ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
            ram.WriteUInt16(TestFixtures.CompanionYAddress, 100);
            ram.WriteByte(TestFixtures.DlgStateAddress, dialogueState);
            ram.WriteByte(TestFixtures.PlayerFacingAddress, facing ?? 0);
            var game = new PerceivingGame(ram, TestFixtures.RunningGameClock(ram), includeFacing: facing is not null);
            await game.Runtime.ConnectAsync();
            return game;
        }

        public async ValueTask DisposeAsync()
        {
            await Runtime.DisposeAsync();
            Directory.Delete(assetsDir, recursive: true);
        }
    }

    private sealed class Walk
    {
        private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(200);

        private readonly AIPerception perception = new(new AIPerceptionOptions());
        private long playerRoom = 1;
        private long companionRoom;
        private TimeSpan time;
        private double playerX;
        private double playerY;
        private int companionX;
        private int companionY;
        private readonly Func<int, IReadOnlyList<string>> tiles;
        private readonly Func<int, IReadOnlyList<AIPerceivedThing>> things;
        private (int X, int Y)? facing;
        private bool paused;

        // The tiles and the notable things near the player, by his x: none unless given.
        public Walk(
            (int X, int Y) player,
            (int X, int Y) companion,
            long companionRoom = 1,
            (int X, int Y)? facing = null,
            Func<int, IReadOnlyList<string>>? tiles = null,
            Func<int, IReadOnlyList<AIPerceivedThing>>? things = null)
        {
            (playerX, playerY) = player;
            (companionX, companionY) = companion;
            this.companionRoom = companionRoom;
            this.facing = facing;
            this.tiles = tiles ?? (_ => []);
            this.things = things ?? (_ => []);
            Sample();
        }

        public List<AISyntheticEvent> Observations { get; } = [];

        public IReadOnlyList<string> Seen => Observations.Select(observation => observation.Name).ToList();

        public TimeSpan? UsualHold(string name) => perception.UsualHold(name);

        // Whether the last report of the observation still holds.
        public bool Holds(string name) =>
            Observations.LastOrDefault(observation => observation.Name == name) is { } observation && perception.Holds(observation);

        // A new game begins where the player stands.
        public Walk BeginGame()
        {
            perception.BeginGame();
            return this;
        }

        // A reload of the game's state.
        public Walk Forget()
        {
            perception.Forget();
            return this;
        }

        // A dialogue on screen, read where both stand.
        public Walk Pause(double seconds)
        {
            paused = true;
            Stand(seconds);
            paused = false;
            return this;
        }

        public Walk Stand(double seconds) => Step(0, 0, times: (int)(seconds / SampleInterval.TotalSeconds));

        public Walk Step(int dx, int dy, int companionDx = 0, int companionDy = 0, int times = 1)
        {
            for (var i = 0; i < times; i++)
            {
                playerX += dx;
                playerY += dy;
                companionX += companionDx;
                companionY += companionDy;
                Sample();
            }

            return this;
        }

        // The hero turns where he stands, as the game's declared facing says.
        public Walk Face((int X, int Y) direction)
        {
            facing = direction;
            Sample();
            return this;
        }

        public Walk Jump(int x, int y)
        {
            (playerX, playerY) = (x, y);
            Sample();
            return this;
        }

        // Both walk through a door into another room, where the same coordinates mean another place.
        public Walk Enter(long room)
        {
            (playerRoom, companionRoom) = (room, room);
            Sample();
            return this;
        }

        public Walk CircleAround(int radius, int degreesPerStep, int steps, int startDegrees = 0, int companionDx = 0, int companionDy = 0)
        {
            for (var i = 1; i <= steps; i++)
            {
                companionX += companionDx;
                companionY += companionDy;
                var angle = (startDegrees + (i * degreesPerStep)) * Math.PI / 180;
                playerX = companionX + (radius * Math.Cos(angle));
                playerY = companionY + (radius * Math.Sin(angle));
                Sample();
            }

            return this;
        }

        public Walk MutualOrbit(int playerRadius, int companionRadius, int degreesPerStep, int steps)
        {
            var centerX = companionX + companionRadius;
            var centerY = companionY;
            for (var i = 1; i <= steps; i++)
            {
                var angle = i * degreesPerStep * Math.PI / 180;
                playerX = centerX + (playerRadius * Math.Cos(angle));
                playerY = centerY + (playerRadius * Math.Sin(angle));
                companionX = (int)Math.Round(centerX - (companionRadius * Math.Cos(angle)));
                companionY = (int)Math.Round(centerY - (companionRadius * Math.Sin(angle)));
                Sample();
            }

            return this;
        }

        private void Sample()
        {
            time += SampleInterval;
            var player = new AIPerceivedPosition((int)Math.Round(playerX), (int)Math.Round(playerY), playerRoom, facing);
            var companion = new AIPerceivedPosition(companionX, companionY, companionRoom);
            Observations.AddRange(perception.Observe(time, player, companion, paused, things(player.X), tiles(player.X)));
        }
    }
}
