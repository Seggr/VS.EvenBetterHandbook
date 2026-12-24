using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>Where the time of an opened page goes, and the log line that says it.</summary>
public sealed class PageTimeSheetTests
{
    private static string[] Lines(IEnumerable<PageTimeEntry> entries) => entries.Select(e => e.Part + "/" + e.Owner + " " + e.Ticks + " x" + e.Calls).ToArray();

    [Fact]
    public void EveryMomentCountsOnceForTheInnermostWork()
    {
        var sheet = new PageTimeSheet();
        sheet.Start("start", 100);
        int section = sheet.EnterPart("section", 110);
        int mod = sheet.EnterOwner("mod", 115);
        int inner = sheet.EnterOwner("other", 120);
        sheet.Leave(inner, 121);
        sheet.Leave(mod, 145);
        sheet.Leave(section, 150);
        sheet.Rest("rest", 150);
        int again = sheet.EnterOwner("mod", 160);
        sheet.Leave(again, 161);
        IReadOnlyList<PageTimeEntry> entries = sheet.End(170);
        Assert.Equal(new[] { "section/mod 29 x1", "rest/ 19 x0", "section/ 10 x1", "start/ 10 x0", "rest/mod 1 x1", "section/other 1 x1" }, Lines(entries));
        Assert.Equal(70, entries.Sum(e => e.Ticks));
    }

    [Fact]
    public void WorkLeftByAnExceptionEndsWithWhatIsAroundIt()
    {
        var sheet = new PageTimeSheet();
        sheet.Start("start", 0);
        int section = sheet.EnterPart("section", 0);
        int thrown = sheet.EnterOwner("mod", 5);
        sheet.Leave(section, 8);
        // Too late, or never entered.
        sheet.Leave(thrown, 9);
        sheet.Leave(0, 9);
        Assert.Equal(new[] { "section/ 5 x1", "section/mod 3 x1", "start/ 2 x0" }, Lines(sheet.End(10)));
    }

    [Fact]
    public void EveryPageStartsOver()
    {
        var sheet = new PageTimeSheet();
        sheet.Start("start", 0);
        sheet.EnterPart("left open", 1);
        sheet.Start("start", 100);
        Assert.Equal(new[] { "start/ 5 x0" }, Lines(sheet.End(105)));
    }

    // ---- the line ----

    private static PageTimeEntry Entry(string part, string owner, long ticks, int calls = 1) => new(part, owner, ticks, calls);

    [Fact]
    public void TheLineSaysWhereTheTimeWentAndWhatThePageWasBuiltFrom()
        => Assert.Equal("[EBH-PageParts] v=1 page=item-x build=263.5 link=12.3 stacks=750/21301 stacksWhy=None fullSections=addA,addB recipes=3 recipesWhy=None"
            + " outputs=remembered pies=0 parts=addCreatedByInfo:120.0,(stack_loop):2.5,addDropsInfo:0.1,rest:0.0 mods=aca_x@addIngredientForInfo:90.0/2 notTimed=aca_x,b",
            HandbookPagePartsLine.Format("item-x", 263.5, 12.34, new HandbookPageSources(750, 21301, "None", ["addB", "addA"], 3, "None", "remembered", 0),
            [
                Entry("addCreatedByInfo", "", 1200), Entry("addIngredientForInfo", "aca:x", 900, 2), Entry("(stack loop)", "", 25), Entry("addDropsInfo", "", 1), Entry("addAlloyForInfo", "", 0),
            ], 10, ["aca:x", "b"]));

    [Fact]
    public void TheLineIsParsableWithNothingKnown()
        => Assert.Equal("[EBH-PageParts] v=1 page=- build=0.0 link=- stacks=-/- stacksWhy=- fullSections=- recipes=- recipesWhy=- outputs=- pies=- parts=- mods=- notTimed=-",
            HandbookPagePartsLine.Format(null, 0, null, new HandbookPageSources(null, null), [], 1));

    [Fact]
    public void ManyPartsBecomeARest()
    {
        string line = HandbookPagePartsLine.Format("p", 1, null, new HandbookPageSources(1, 1), Enumerable.Range(1, 20).Select(i => Entry("s" + i, "", i)).ToList(), 1);
        Assert.Contains(" parts=s20:20.0,", line);
        Assert.Contains(",s5:5.0,rest:10.0 ", line);
    }

    [Fact]
    public void TheLineIsNoOtherLineAndUsesNoCulture()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            string line = HandbookPagePartsLine.Format("p", 1234.5, null, new HandbookPageSources(12345, 1), [Entry("a", "", 15)], 10);
            Assert.Contains(" build=1234.5 ", line);
            Assert.Contains(" stacks=12345/1 ", line);
            Assert.Contains(" parts=a:1.5 ", line);
            Assert.DoesNotContain(HandbookTimingFormat.Tag, line);
            Assert.DoesNotContain(HandbookTimingFormat.PageTag, line);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
