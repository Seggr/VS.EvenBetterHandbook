using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookLogFormat.Line"/>: exactly one <see cref="HandbookLogFormat.Prefix"/> (an existing leading one is kept), braces
/// doubled only when the message has no arguments, null as an empty message.
/// </summary>
public sealed class HandbookLogFormatTests
{
    [Fact]
    public void PrefixIsTheModinfoName()
        => Assert.Equal("[EvenBetterHandbook] ", HandbookLogFormat.Prefix);

    [Fact]
    public void WithArgsAddsThePrefixAndKeepsThePlaceholders()
        => Assert.Equal("[EvenBetterHandbook] x {0}", HandbookLogFormat.Line("x {0}", true));

    [Fact]
    public void WithArgsAnExistingPrefixIsNotDoubled()
        => Assert.Equal("[EvenBetterHandbook] x", HandbookLogFormat.Line("[EvenBetterHandbook] x", true));

    [Fact]
    public void WithoutArgsBracesAreDoubledAndPrintVerbatim()
    {
        string line = HandbookLogFormat.Line("a {b} }", false);
        Assert.Equal("[EvenBetterHandbook] a {{b}} }}", line);
        Assert.Equal("[EvenBetterHandbook] a {b} }", string.Format(line));
    }

    [Fact]
    public void NullIsAnEmptyMessage()
        => Assert.Equal("[EvenBetterHandbook] ", HandbookLogFormat.Line(null, false));

    [Fact]
    public void WithoutArgsAPrefixedMessageIsEscapedAndKeepsOnePrefix()
    {
        string line = HandbookLogFormat.Line("[EvenBetterHandbook] {x}", false);
        Assert.Equal("[EvenBetterHandbook] {{x}}", line);
        Assert.Equal("[EvenBetterHandbook] {x}", string.Format(line));
    }

    [Fact]
    public void ALeadingSpaceIsNotAPrefix()
        => Assert.Equal("[EvenBetterHandbook]  [EvenBetterHandbook] x", HandbookLogFormat.Line(" [EvenBetterHandbook] x", true));
}
