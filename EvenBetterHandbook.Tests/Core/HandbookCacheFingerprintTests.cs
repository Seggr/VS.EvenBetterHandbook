using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookCacheFingerprint"/>: canonical text, order independence, per-field sensitivity, escaping, format.</summary>
public sealed class HandbookCacheFingerprintTests
{
    private static HandbookCacheKey Key(IReadOnlyList<(string Id, string Version)>? mods = null) => new(
        SchemaVersion: 1,
        ModVersion: "1.2.0",
        ModBuild: "3f2a7c4e-0000-4000-8000-000000000001",
        GameVersion: "1.22.7 (stable)",
        Language: "en",
        Mods: mods ?? new[] { ("game", "1.22.7"), ("evenbetterhandbook", "1.2.0"), ("othermod", "0.3.1") },
        StackCount: 12345);

    private static string F(HandbookCacheKey key) => HandbookCacheFingerprint.Compute(key);

    [Fact]
    public void IsDeterministic32LowerHex()
    {
        string a = F(Key());
        Assert.Equal(HandbookCacheFingerprint.Length, a.Length);
        Assert.Equal(32, a.Length);
        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.True(HandbookCacheFingerprint.IsValid(a));
        Assert.Equal(a, F(Key()));
        Assert.Equal(a + ".ebhcache", HandbookIndexCacheFormat.FileName(a));
    }

    [Fact]
    public void ModOrderDoesNotMatter()
    {
        string a = F(Key(new[] { ("a", "1"), ("b", "2"), ("c", "3") }));
        Assert.Equal(a, F(Key(new[] { ("c", "3"), ("a", "1"), ("b", "2") })));
        Assert.Equal(a, F(Key(new[] { ("b", "2"), ("c", "3"), ("a", "1") })));

        // Same id twice: sorted by version as well.
        Assert.Equal(F(Key(new[] { ("a", "2"), ("a", "1") })), F(Key(new[] { ("a", "1"), ("a", "2") })));
    }

    [Fact]
    public void EveryFieldChangesTheFingerprint()
    {
        HandbookCacheKey k = Key();
        var variants = new List<HandbookCacheKey>
        {
            k,
            k with { SchemaVersion = 2 },
            k with { ModVersion = "1.2.1" },
            k with { ModBuild = "3f2a7c4e-0000-4000-8000-000000000002" },
            k with { GameVersion = "1.22.8 (stable)" },
            k with { Language = "de" },
            k with { StackCount = 12346 },
            k with { Mods = new[] { ("game", "1.22.7"), ("evenbetterhandbook", "1.2.0"), ("othermod", "0.3.2") } },
            k with { Mods = new[] { ("game", "1.22.7"), ("evenbetterhandbook", "1.2.0") } },
            k with { Mods = new[] { ("game", "1.22.7"), ("evenbetterhandbook", "1.2.0"), ("othermod", "0.3.1"), ("newmod", "1") } },
            k with { Mods = new[] { ("game", "1.22.7"), ("evenbetterhandbook", "1.2.0"), ("Othermod", "0.3.1") } },
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookCacheKey v in variants)
        {
            Assert.True(seen.Add(F(v)), "collision for " + HandbookCacheFingerprint.Canonical(v));
        }
    }

    [Fact]
    public void AtSignsInIdsOrVersionsDoNotCollide()
    {
        Assert.NotEqual(F(Key(new[] { ("a@b", "1") })), F(Key(new[] { ("a", "b@1") })));
        Assert.NotEqual(F(Key(new[] { ("a@", "b") })), F(Key(new[] { ("a", "@b") })));
    }

    [Fact]
    public void NewlinesDoNotForgeExtraLines()
    {
        // Without escaping both would read "m=a@1\nm=b@2\n".
        Assert.NotEqual(F(Key(new[] { ("a", "1\nm=b@2") })), F(Key(new[] { ("a", "1"), ("b", "2") })));
        // A field cannot fake the next field.
        HandbookCacheKey k = Key();
        Assert.NotEqual(F(k with { ModVersion = "1.2.0\nbuild=x", ModBuild = "" }), F(k with { ModVersion = "1.2.0", ModBuild = "x" }));
        Assert.NotEqual(F(k with { Language = "en\r" }), F(k with { Language = "en" }));
    }

    [Fact]
    public void BackslashesAreEscapedToo()
    {
        // "a\" + "@b" vs "a" + "\@b": escaping '@' alone would make both "a\\@b" ambiguous.
        Assert.NotEqual(F(Key(new[] { ("a\\", "b") })), F(Key(new[] { ("a", "\\b") })));
        Assert.NotEqual(F(Key(new[] { ("a\\@b", "c") })), F(Key(new[] { ("a\\", "b@c") })));
        Assert.NotEqual(F(Key(new[] { ("a\\n", "1") })), F(Key(new[] { ("a\n", "1") })));
    }

    [Fact]
    public void CanonicalHasOneLinePerField()
    {
        string c = HandbookCacheFingerprint.Canonical(Key(new[] { ("b", "2"), ("a@x", "1\n") }));
        Assert.Equal(
            "schema=1\nmod=1.2.0\nbuild=3f2a7c4e-0000-4000-8000-000000000001\ngame=1.22.7 (stable)\nlang=en\nstacks=12345\n"
            + "m=a\\@x@1\\n\nm=b@2\n",
            c);
    }

    [Fact]
    public void NullsAreTolerated()
    {
        var key = new HandbookCacheKey(1, null!, null!, null!, null!, null!, 0);
        string f = F(key);
        Assert.True(HandbookCacheFingerprint.IsValid(f));
        Assert.True(HandbookCacheFingerprint.IsValid(F(Key(new[] { ((string)null!, (string)null!) }))));
        Assert.Throws<ArgumentNullException>(() => HandbookCacheFingerprint.Canonical(null!));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    [InlineData("0123456789ABCDEF0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcdeg", false)]
    [InlineData("../3456789abcdef0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcd f", false)]
    public void IsValid(string? fingerprint, bool expected) => Assert.Equal(expected, HandbookCacheFingerprint.IsValid(fingerprint));

    private const string KeyCanonicalWithoutHotkeys =
        "schema=1\nmod=1.2.0\nbuild=3f2a7c4e-0000-4000-8000-000000000001\ngame=1.22.7 (stable)\nlang=en\nstacks=12345\n"
        + "m=evenbetterhandbook@1.2.0\nm=game@1.22.7\nm=othermod@0.3.1\n";

    // SHA-256 of KeyCanonicalWithoutHotkeys, first 32 hex: the fingerprint keys had before the Hotkeys field existed.
    private const string KeyFingerprintWithoutHotkeys = "5ebe20e58532e546e53566f851603ef9";

    private static string H(params (string? Code, string? Combination)[] bindings) => HandbookCacheFingerprint.HotkeysHash(bindings);

    [Fact]
    public void EmptyHotkeysKeepTheEarlierCanonicalTextAndFingerprint()
    {
        HandbookCacheKey k = Key();
        Assert.Equal("", k.Hotkeys);
        Assert.Equal(KeyCanonicalWithoutHotkeys, HandbookCacheFingerprint.Canonical(k));
        Assert.Equal(KeyFingerprintWithoutHotkeys, F(k));

        Assert.Equal(KeyCanonicalWithoutHotkeys, HandbookCacheFingerprint.Canonical(k with { Hotkeys = "" }));
        Assert.Equal(KeyFingerprintWithoutHotkeys, F(k with { Hotkeys = "" }));
        Assert.Equal(KeyFingerprintWithoutHotkeys, F(k with { Hotkeys = null! }));
    }

    [Fact]
    public void SetHotkeysAddAKeysLineAndChangeTheFingerprint()
    {
        HandbookCacheKey k = Key() with { Hotkeys = H(("a", "Ctrl+A"), ("b", "B")) };
        Assert.Equal(
            "schema=1\nmod=1.2.0\nbuild=3f2a7c4e-0000-4000-8000-000000000001\ngame=1.22.7 (stable)\nlang=en\nstacks=12345\n"
            + "keys=" + k.Hotkeys + "\n"
            + "m=evenbetterhandbook@1.2.0\nm=game@1.22.7\nm=othermod@0.3.1\n",
            HandbookCacheFingerprint.Canonical(k));
        Assert.NotEqual(KeyFingerprintWithoutHotkeys, F(k));
        Assert.True(HandbookCacheFingerprint.IsValid(F(k)));

        // Even the hash of no bindings (not "") is part of the key.
        Assert.NotEqual(KeyFingerprintWithoutHotkeys, F(Key() with { Hotkeys = H() }));
        // Different bindings, different fingerprints.
        Assert.NotEqual(F(k), F(Key() with { Hotkeys = H(("a", "Ctrl+B"), ("b", "B")) }));
    }

    [Fact]
    public void HotkeysHashIs32LowerHexAndKnown()
    {
        string h = H(("a", "Ctrl+A"), ("b", "B"));
        Assert.Matches("^[0-9a-f]{32}$", h);
        Assert.True(HandbookCacheFingerprint.IsValid(h));
        // SHA-256 of "a@Ctrl+A\nb@B\n", first 32 hex.
        Assert.Equal("5ac6d0ac72d3bd15eb7e21d2913a742e", h);
    }

    [Fact]
    public void HotkeysHashOfNothingIsStableAndNotEmpty()
    {
        string empty = H();
        // SHA-256 of the empty text, first 32 hex.
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb924", empty);
        Assert.Equal(empty, H());
        Assert.Equal(empty, HandbookCacheFingerprint.HotkeysHash(new List<(string?, string?)>()));
        Assert.NotEqual(empty, H(("", "")));
    }

    [Fact]
    public void HotkeysHashIgnoresBindingOrder()
    {
        string a = H(("inventory", "E"), ("map", "M"), ("handbook", "H"));
        Assert.Equal(a, H(("map", "M"), ("handbook", "H"), ("inventory", "E")));
        Assert.Equal(a, H(("handbook", "H"), ("inventory", "E"), ("map", "M")));

        // Same code twice: sorted by combination as well.
        Assert.Equal(H(("x", "B"), ("x", "A")), H(("x", "A"), ("x", "B")));
    }

    [Fact]
    public void HotkeysHashCountsNullAsEmpty()
    {
        Assert.Equal(H(("", "")), H((null, null)));
        Assert.Equal(H(("a", "")), H(("a", null)));
        Assert.Equal(H(("", "K")), H((null, "K")));
        Assert.Throws<ArgumentNullException>(() => HandbookCacheFingerprint.HotkeysHash(null!));
    }

    [Fact]
    public void HotkeysHashChangesWithAnyBinding()
    {
        string a = H(("inventory", "E"), ("map", "M"));
        var variants = new[]
        {
            a,
            H(("inventory", "E"), ("map", "N")),
            H(("inventory", "Shift+E"), ("map", "M")),
            H(("inventory", "E"), ("worldmap", "M")),
            H(("inventory", "E")),
            H(("inventory", "E"), ("map", "M"), ("handbook", "H")),
            H(("inventory", "e"), ("map", "M")),
            // Escaping: '@' and newlines in a value cannot forge another binding.
            H(("inventory@E", ""), ("map", "M")),
            H(("inventory", "E\nmap@M")),
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string v in variants)
        {
            Assert.True(seen.Add(v));
        }
    }
}
