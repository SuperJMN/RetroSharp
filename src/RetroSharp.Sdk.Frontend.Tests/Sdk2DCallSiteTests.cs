namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// The site of a call names its copy by the places of the calls expanded around it and its own, files included.
public sealed class Sdk2DCallSiteTests
{
    private static readonly SourceFile Main = new("main.rcs", "Start(); Start(); Camera.Init(2, 10, 2);");
    private static readonly SourceFile Library = new("library.rcs", "Start(); Start(); Camera.Init(2, 10, 2);");

    [Fact]
    public void A_call_at_one_place_in_two_files_has_two_sites()
    {
        var inMain = Sdk2DCallSite.None.Inside(new SourceSpan(Main, 18, 21));
        var inLibrary = Sdk2DCallSite.None.Inside(new SourceSpan(Library, 18, 21));

        Assert.NotEqual(inMain, inLibrary);
        Assert.Equal(inMain, Sdk2DCallSite.None.Inside(new SourceSpan(Main, 18, 21)));
        Assert.Equal(inMain.GetHashCode(), Sdk2DCallSite.None.Inside(new SourceSpan(Main, 18, 21)).GetHashCode());
    }

    [Fact]
    public void A_call_of_a_helper_expanded_at_two_calls_has_a_site_at_each()
    {
        var init = new SourceSpan(Library, 18, 21);
        var first = Sdk2DCallSite.None.Inside(new SourceSpan(Main, 0, 7)).Inside(init);
        var second = Sdk2DCallSite.None.Inside(new SourceSpan(Main, 9, 7)).Inside(init);

        Assert.NotEqual(first, second);
        Assert.NotEqual(first, Sdk2DCallSite.None.Inside(init));
        Assert.NotEqual(Sdk2DCallSite.None, Sdk2DCallSite.None.Inside(init));
    }
}
