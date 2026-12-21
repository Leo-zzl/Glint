using Glint.Core;
using Xunit;

namespace Glint.Tests;

public class SelectionResolverTests
{
    private static readonly string[] ListA = ["你好", "拟好", "你号"];
    private static readonly string[] ListB = ["你好吗", "你好", "拟好吗"];

    [Fact]
    public void NewListStartsAtFirstItem()
    {
        var r = new CandidateSelectionResolver();
        Assert.Equal(0, r.Resolve(ListA, null, null, 0, 100));
    }

    [Fact]
    public void ArrowKeyEventsMoveTheSelection()
    {
        var r = new CandidateSelectionResolver();
        r.Resolve(ListA, null, null, 0, 100);
        Assert.Equal(1, r.Resolve(ListA, null, 1, 150, 160));
        Assert.Equal(2, r.Resolve(ListA, null, 2, 200, 210));
        // No new event: the decision stays.
        Assert.Equal(2, r.Resolve(ListA, null, 2, 200, 900));
        Assert.Equal(0, r.Resolve(ListA, null, 0, 950, 960));
    }

    [Fact]
    public void EventsOlderThanTheListAreIgnored()
    {
        var r = new CandidateSelectionResolver();
        Assert.Equal(2, r.Resolve(ListA, null, 2, 150, 160));
        // Typing more pinyin replaces the list; the old event must not carry over.
        Assert.Equal(0, r.Resolve(ListB, null, 2, 150, 300));
        Assert.Equal(1, r.Resolve(ListB, null, 1, 310, 320));
    }

    [Fact]
    public void EventBeforeFirstPollIsKept()
    {
        var r = new CandidateSelectionResolver();
        Assert.Equal(2, r.Resolve(ListA, null, 2, 150, 160));
        Assert.Equal(2, r.Resolve(ListA, null, 2, 150, 200));
    }

    [Fact]
    public void EventBetweenPollsDescribingNewListIsKept()
    {
        var r = new CandidateSelectionResolver();
        r.Resolve(ListA, null, null, 0, 100);
        // List replaced and arrow pressed between the polls at 100 and 140.
        Assert.Equal(1, r.Resolve(ListB, null, 1, 120, 140));
    }

    [Fact]
    public void LiveSelectionWins()
    {
        var r = new CandidateSelectionResolver();
        Assert.Equal(2, r.Resolve(ListA, 2, 1, 500, 510));
    }
}
