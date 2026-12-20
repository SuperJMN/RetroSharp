namespace RetroSharp.Sdk.CompilerModel.Tests;

using Xunit;

/// <summary>Who owns the bytes a builder emits, from what the builder recorded, never from a name's shape.</summary>
public sealed class CodeOwnerTrackerTests
{
    private static string OwnerOfLast(CodeOwnerTracker owners) => owners.Owners()[owners.Segment];

    [Fact]
    public void A_label_that_is_called_opens_an_owner_even_when_the_call_comes_after_it()
    {
        var owners = new CodeOwnerTracker();
        owners.OnLabel("sprite_draw");
        owners.Entered("sprite_draw");

        Assert.Equal("sprite_draw", OwnerOfLast(owners));
    }

    [Fact]
    public void A_label_nothing_enters_opens_no_owner_whatever_its_name_looks_like()
    {
        var owners = new CodeOwnerTracker();
        owners.OnLabel("sprite_draw");
        owners.Entered("sprite_draw");
        owners.OnLabel("sprite_draw_hide_y");

        Assert.Equal("sprite_draw", OwnerOfLast(owners));
    }

    [Fact]
    public void A_generated_label_is_owned_by_the_prefix_it_was_made_from()
    {
        var owners = new CodeOwnerTracker();
        owners.Generated("loop_a_x", "loop");
        owners.Generated("loop_b_x", "loop");
        owners.OnLabel("loop_a_x");
        owners.Entered("loop_a_x");

        Assert.Equal("loop", OwnerOfLast(owners));
    }

    [Fact]
    public void An_explicit_owner_holds_until_the_next_one_and_the_runtime_gives_entered_labels_their_say_back()
    {
        var owners = new CodeOwnerTracker();
        owners.Begin("loop_a_x");
        owners.OnLabel("helper");
        owners.Entered("helper");

        Assert.Equal("loop_a_x", OwnerOfLast(owners));

        owners.Begin(BuildReportOwners.Runtime);
        owners.OnLabel("table");
        owners.Entered("table");
        Assert.Equal("table", OwnerOfLast(owners));
    }
}
