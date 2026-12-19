using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookFingerprintParts"/> (TODO-0035): Part / Close / Clear, the part hashes against separate fingerprints, bytes outside
/// any part, the target's hash unchanged, and Format.
/// </summary>
public sealed class HandbookFingerprintPartsTests
{
    private static ulong Hash(Action<HandbookFingerprint> add)
    {
        var fingerprint = new HandbookFingerprint();
        add(fingerprint);
        return fingerprint.GetHash();
    }

    [Fact]
    public void PartsHashTheirOwnBytesAndLeaveTheTargetAlone()
    {
        var target = new HandbookFingerprint();
        var parts = new HandbookFingerprintParts(target);
        parts.Part("a");
        target.Add(1).Add("x");
        parts.Part("b");
        target.Add(2);
        parts.Close();

        Assert.Equal(new[] { ("a", Hash(f => f.Add(1).Add("x"))), ("b", Hash(f => f.Add(2))) }, parts.Parts);
        Assert.Equal(Hash(f => f.Add(1).Add("x").Add(2)), target.GetHash());
    }

    [Fact]
    public void BytesBeforeTheFirstPartAndAfterCloseBelongToNoPart()
    {
        var target = new HandbookFingerprint();
        var parts = new HandbookFingerprintParts(target);
        target.Add(9);
        parts.Part("a");
        target.Add(1);
        parts.Close();
        Assert.Null(target.Mirror);
        target.Add(10);

        Assert.Equal(new[] { ("a", Hash(f => f.Add(1))) }, parts.Parts);
        Assert.Equal(Hash(f => f.Add(9).Add(1).Add(10)), target.GetHash());
    }

    [Fact]
    public void EmptyPartIsTheHashOfNothing()
    {
        var parts = new HandbookFingerprintParts(new HandbookFingerprint());
        parts.Part("empty");
        parts.Close();
        Assert.Equal(new[] { ("empty", new HandbookFingerprint().GetHash()) }, parts.Parts);
    }

    [Fact]
    public void CloseWithNothingOpenIsIgnored()
    {
        var parts = new HandbookFingerprintParts(new HandbookFingerprint());
        parts.Close();
        parts.Part("a");
        parts.Close();
        parts.Close();
        Assert.Single(parts.Parts);
    }

    [Fact]
    public void ClearClosesTheOpenPartAndForgetsEveryPart()
    {
        var target = new HandbookFingerprint();
        var parts = new HandbookFingerprintParts(target);
        parts.Part("a");
        target.Add(1);
        parts.Part("b");
        parts.Clear();
        Assert.Empty(parts.Parts);
        Assert.Null(target.Mirror);
        Assert.Equal("", parts.Format());

        parts.Part("c");
        target.Add(3);
        Assert.Equal(new[] { ("c", Hash(f => f.Add(3))) }, new[] { ParseSingle(parts.Format()) });
    }

    [Fact]
    public void FormatIsLabelEqualsHexAndClosesTheOpenPart()
    {
        var target = new HandbookFingerprint();
        var parts = new HandbookFingerprintParts(target);
        parts.Part("head");
        target.Add("h");
        parts.Part("body");
        target.Add(5);

        string expected = "head=" + HandbookFingerprint.ToHex(Hash(f => f.Add("h")))
            + " body=" + HandbookFingerprint.ToHex(Hash(f => f.Add(5)));
        Assert.Equal(expected, parts.Format());
        Assert.Null(target.Mirror);
        Assert.Equal(2, parts.Parts.Count);
    }

    [Fact]
    public void FormatOfNoPartsIsEmpty() => Assert.Equal("", new HandbookFingerprintParts(new HandbookFingerprint()).Format());

    [Fact]
    public void RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new HandbookFingerprintParts(null!));
        Assert.Throws<ArgumentNullException>(() => new HandbookFingerprintParts(new HandbookFingerprint()).Part(null!));
    }

    private static (string, ulong) ParseSingle(string formatted)
    {
        string[] split = formatted.Split('=');
        Assert.Equal(2, split.Length);
        return (split[0], Convert.ToUInt64(split[1], 16));
    }
}
