using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary><see cref="PageComparer"/>: what counts as the same page, and what is said about a page that is not.</summary>
public sealed class PageComparerTests
{
    private static PageComponent Text(string section, string text) => new(section, "text", text);

    private static PageComponent Stacks(string section, params string[] stacks) => new(section, "stacks", "", stacks);

    private static PageContent Page(params PageComponent[] components) => new(components);

    private static PageSectionDifference Single(PageContent full, PageContent candidate) => Assert.Single(PageComparer.Compare(full, candidate));

    [Fact]
    public void EqualContentIsTheSame()
    {
        PageContent a = Page(Text("general", "A hammer"), Stacks("created", "x", "y"), Text("created", "\n"));
        PageContent b = Page(Text("general", "A hammer"), Stacks("created", "x", "y"), Text("created", "\n"));
        Assert.Empty(PageComparer.Compare(a, b));
        Assert.True(PageComparer.Classify(a, b, []).Same);
    }

    [Fact]
    public void ComponentsCompareByTheirParts()
    {
        Assert.Equal(Stacks("s", "a", "b"), Stacks("s", "a", "b"));
        Assert.Equal(Stacks("s", "a", "b").GetHashCode(), Stacks("s", "a", "b").GetHashCode());
        Assert.NotEqual(Stacks("s", "a", "b"), Stacks("s", "b", "a"));
        Assert.NotEqual(Stacks("s", "a", "b"), Stacks("s", "a"));
        Assert.NotEqual(Stacks("s", "a"), Stacks("t", "a"));
    }

    [Fact]
    public void ALostStackNamesTheSectionAndTheStack()
    {
        PageSectionDifference d = Single(Page(Text("general", "t"), Stacks("created", "x", "y", "z")), Page(Text("general", "t"), Stacks("created", "x", "z")));
        Assert.Equal("created", d.Section);
        Assert.False(d.OrderOnly);
        Assert.Equal(1, d.FullCount);
        Assert.Equal(1, d.CandidateCount);
        Assert.Equal("changed stacks: 3 with the full list, 2 with the candidate list; missing y", Assert.Single(d.Details));
    }

    [Fact]
    public void AnExtraStackIsADifferenceToo()
        => Assert.Contains("; extra q", Single(Page(Stacks("s", "x")), Page(Stacks("s", "x", "q"))).Details[0]);

    [Fact]
    public void AStackListedOnceLessIsMissing()
        => Assert.Contains("missing x", Single(Page(Stacks("s", "x", "x")), Page(Stacks("s", "x"))).Details[0]);

    [Fact]
    public void AnotherStackOrderIsADifference()
        => Assert.Equal("changed stacks: the same 2 in another order", Assert.Single(Single(Page(Stacks("s", "x", "y")), Page(Stacks("s", "y", "x"))).Details));

    [Fact]
    public void ALostSectionListsItsComponents()
    {
        PageSectionDifference d = Single(Page(Text("a", "t"), Text("b", "Created by\n"), Stacks("b", "x")), Page(Text("a", "t")));
        Assert.Equal("b", d.Section);
        Assert.Equal(2, d.FullCount);
        Assert.Equal(0, d.CandidateCount);
        Assert.Equal(["missing text \"Created by\\n\"", "missing stacks of 1: x"], d.Details);
    }

    [Fact]
    public void ANewComponentIsExtra()
        => Assert.Equal("extra text \"new\"", Assert.Single(Single(Page(Text("a", "t")), Page(Text("a", "t"), Text("a", "new"))).Details));

    [Fact]
    public void ComponentsInAnotherOrderWithinASection()
    {
        PageSectionDifference d = Single(Page(Text("a", "1"), Text("a", "2")), Page(Text("a", "2"), Text("a", "1")));
        Assert.True(d.OrderOnly);
        Assert.Equal("another order from component 1: full has text \"1\", candidate has text \"2\"", Assert.Single(d.Details));
    }

    [Fact]
    public void SectionsInterleavedDifferentlyAreAPageOrderDifference()
    {
        PageSectionDifference d = Single(Page(Text("a", "1"), Text("b", "2")), Page(Text("b", "2"), Text("a", "1")));
        Assert.Equal(PageSections.Order, d.Section);
        Assert.True(d.OrderOnly);
    }

    [Fact]
    public void EveryDifferingSectionIsReportedInPageOrder()
    {
        PageContent full = Page(Text("a", "1"), Text("b", "2"), Text("c", "3"));
        PageContent candidate = Page(Text("a", "x"), Text("b", "2"), Text("c", "y"));
        Assert.Equal(["a", "c"], PageComparer.Compare(full, candidate).Select(d => d.Section));
    }

    [Fact]
    public void LongDetailsAreCut()
    {
        string[] stacks = Enumerable.Range(0, 50).Select(i => "s" + i).ToArray();
        Assert.EndsWith("s5, and 44 more", Single(Page(Stacks("a", stacks)), Page()).Details[0]);
        PageContent many = Page(Enumerable.Range(0, 50).Select(i => Text("a", "t" + i)).ToArray());
        IReadOnlyList<string> details = Single(many, Page()).Details;
        Assert.Equal(PageComparer.MaxDetails + 1, details.Count);
        Assert.Equal("and 38 more", details[^1]);
    }

    // ---- pages that throw ----

    [Fact]
    public void TheSameErrorOnBothSidesIsTheSame()
        => Assert.Empty(PageComparer.Compare(PageContent.Failed("X: boom"), PageContent.Failed("X: boom")));

    [Fact]
    public void AnErrorOnOneSideIsADifference()
    {
        PageSectionDifference d = Single(Page(Text("a", "1")), PageContent.Failed("X: boom"));
        Assert.Equal(PageSections.Error, d.Section);
        Assert.Equal(["full: composed", "candidate: X: boom"], d.Details);
        Assert.Equal(PageSections.Error, Single(PageContent.Failed("X: boom"), PageContent.Failed("X: other")).Section);
    }

    // ---- random content ----

    [Fact]
    public void WithoutRereadsEveryDifferenceIsReal()
    {
        PageComparison c = PageComparer.Classify(Page(Stacks("drops", "a")), Page(Stacks("drops", "b")), []);
        Assert.Single(c.Different);
        Assert.Empty(c.Unstable);
        Assert.False(c.Same);
    }

    [Fact]
    public void ContentTheFullListKeepsShowingIsReallyLost()
    {
        PageContent full = Page(Stacks("created", "a", "b"));
        PageComparison c = PageComparer.Classify(full, Page(Stacks("created", "a")), [full, full, full]);
        Assert.Single(c.Different);
        Assert.Empty(c.Unstable);
    }

    [Fact]
    public void ARereadThatShowsWhatTheCandidateShowedMakesItRandom()
    {
        PageContent full = Page(Stacks("drops", "a")), other = Page(Stacks("drops", "b"));
        PageComparison c = PageComparer.Classify(full, other, [full, other]);
        Assert.Empty(c.Different);
        Assert.Equal("drops", Assert.Single(c.Unstable).Section);
    }

    [Fact]
    public void ARereadThatDiffersFromTheFirstMakesItRandom()
        => Assert.Empty(PageComparer.Classify(Page(Stacks("drops", "a")), Page(Stacks("drops", "b")), [Page(Stacks("drops", "c"))]).Different);

    [Fact]
    public void RandomDropsDoNotHideALossInAnotherSection()
    {
        PageContent full = Page(Stacks("drops", "a"), Stacks("created", "x", "y"));
        PageContent candidate = Page(Stacks("drops", "b"), Stacks("created", "x"));
        PageContent reread = Page(Stacks("drops", "b"), Stacks("created", "x", "y"));
        PageComparison c = PageComparer.Classify(full, candidate, [reread]);
        Assert.Equal("created", Assert.Single(c.Different).Section);
        Assert.Equal("drops", Assert.Single(c.Unstable).Section);
    }

    [Fact]
    public void AFailedRereadProvesNothingAboutASection()
    {
        PageContent full = Page(Stacks("created", "x", "y"));
        PageComparison c = PageComparer.Classify(full, Page(Stacks("created", "x")), [PageContent.Failed("boom")]);
        Assert.Equal("created", Assert.Single(c.Different).Section);
    }

    [Fact]
    public void NullsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => PageComparer.Compare(null!, Page()));
        Assert.Throws<ArgumentNullException>(() => PageComparer.Compare(Page(), null!));
        Assert.Throws<ArgumentNullException>(() => PageComparer.Classify(Page(), Page(), null!));
    }
}
