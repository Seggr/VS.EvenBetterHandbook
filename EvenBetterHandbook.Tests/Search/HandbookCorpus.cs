using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// A deterministic (seeded) handbook corpus with realistic vocabulary for the search tests: item/block pages, guides, tutorials and
/// mod pages; hyphenated words, diacritic-free search-friendly text (like the caller produces) plus non-decomposable letters
/// (ø, æ, ß) that only Lucene's ASCII folding touches, regex/wildcard metacharacters, long whitespace-free runs (some longer than
/// Lucene's 255-char token limit), duplicates, creative tabs, equal orders and equal title lengths for the tie-breaks.
/// </summary>
internal static class HandbookCorpus
{
    /// <summary>A 300-character whitespace-free run; one page holds it alone, another inside a longer run.</summary>
    public static readonly string LongRun = BuildLongRun(300);

    public static readonly string[] Materials =
    {
        "iron", "copper", "tin", "bronze", "gold", "silver", "lead", "zinc", "bismuth", "steel", "meteoric", "nickel",
        "granite", "andesite", "basalt", "chalk", "limestone", "clay", "fireclay", "oak", "birch", "pine", "acacia", "kapok",
        "maple", "ebony", "walnut", "purpleheart", "redwood", "flax", "linen", "leather", "bone", "obsidian", "flint",
    };

    public static readonly string[] Things =
    {
        "ingot", "ore", "nugget", "plate", "pickaxe", "axe", "shovel", "hoe", "saw", "saw-blade", "blade", "knife", "sword",
        "spear", "anvil", "hammer", "chisel", "tongs", "bowl", "crock", "pot", "barrel", "chest", "door", "trapdoor", "ladder",
        "lantern", "torch", "bucket", "helve", "arrowhead", "chain", "lamel", "scale", "brigandine", "epee", "falx", "core",
        "corer", "explore", "boreal", "x-ray", "half-timbered", "knee-high",
    };

    public static readonly string[] Filler =
    {
        "the", "a", "an", "of", "with", "and", "or", "is", "can", "be", "used", "to", "make", "found", "in", "near", "deep",
        "caves", "smelted", "forged", "crafted", "placed", "mined", "from", "rock", "water", "fire", "heat", "cold", "temperature",
        "Use", "Right-click", "Shift", "while", "holding", "requires", "durability", "Mining", "tier", "speed", "naive", "Naive",
        "smørrebrød", "Straße", "æther", "Æther", "co-op", "re-enter", "--", "-", "x*y", "a?b", "c:\\mods\\file", "50%", "#tag",
        "(see", "below)", "«quote»", "\"word\"", "café-au-lait", "CORE", "Ore", "oRe", "EPEE", "pre-heat", "well-known",
    };

    public static readonly string[] Categories = { "stack", "stack", "stack", "stack", "guide", "tutorial", "mod-extra", "" };

    public static readonly string[] Tabs = { "general", "tools", "decorative", "flora", "construction", "", "mod-tab" };

    /// <summary>Generates <paramref name="count"/> entries (unique keys) with a fixed seed.</summary>
    public static List<HandbookEntry> Generate(int count, int seed = 1234)
    {
        var rng = new Random(seed);
        var list = new List<HandbookEntry>(count);
        for (int i = 0; i < count; i++)
        {
            string? category = rng.Next(40) == 0 ? null : Categories[rng.Next(Categories.Length)];
            string title = MakeTitle(rng, i);
            string body = MakeBody(rng, i);
            var tabs = new List<string>();
            int tabCount = rng.Next(4);
            for (int t = 0; t < tabCount; t++)
            {
                tabs.Add(Tabs[rng.Next(Tabs.Length)]); // may repeat: the index de-duplicates, Matches must not care
            }
            list.Add(new HandbookEntry
            {
                Key = KeyFor(category, i),
                Title = title,
                Body = body,
                CategoryCode = category,
                Kind = HandbookKinds.FromCategoryCode(category),
                Domain = rng.Next(5) == 0 ? "somemod" : "game",
                CreativeTabs = tabs,
                IsDuplicate = rng.Next(12) == 0,
                // Many equal orders so the key tie-break is exercised.
                Order = rng.Next(count / 3 + 1),
                SearchWeight = rng.Next(6) switch { 0 => 2f, 1 => 1.5f, _ => 1f },
                Visible = rng.Next(20) != 0,
            });
        }

        // Special pages: long runs (alone, inside a longer run straddling Lucene's 255-char token split, 230 chars), an empty body,
        // a body-only match and titles that only differ in case.
        list.Add(Special("special-longrun-alone", "Long run page", LongRun, count + 1));
        list.Add(Special("special-longrun-inside", "Longer run page", new string('q', 120) + LongRun + new string('z', 90), count + 2));
        list.Add(Special("special-longrun-title", "Title " + new string('k', 230) + "ore", "short body", count + 3));
        list.Add(Special("special-run-201", "Run 201", "x" + new string('-', 200), count + 4));
        list.Add(Special("special-empty-body", "Copper ingot", "", count + 5));
        list.Add(Special("special-body-only", "Plain page", "only the body mentions saw-blade and épée", count + 6));
        list.Add(Special("special-case-a", "IRON INGOT", "UPPER", count + 7));
        list.Add(Special("special-case-b", "iron ingot", "lower", count + 7));
        list.Add(Special("special-metachar", "Backslash \\ star * question ?", "x*y a?b \\\\ ( ) [ ] { } ^ $ . | +", count + 8));
        return list;
    }

    /// <summary>
    /// <paramref name="entries"/> with recipe component text (seeded, search friendly like <see cref="HandbookComponentIndex.Text"/>):
    /// about half the pages get one to six component names (material + thing, sometimes a filler word), stack pages are mostly item pages
    /// (<see cref="HandbookEntry.IsItemPage"/>), plus special pages whose components alone hold a word ("unobtainium"), a long
    /// whitespace-free run, or a tutorial matching only through its components.
    /// </summary>
    public static List<HandbookEntry> WithComponents(IReadOnlyList<HandbookEntry> entries, int seed = 4321)
    {
        var rng = new Random(seed);
        var list = new List<HandbookEntry>(entries.Count + 4);
        foreach (HandbookEntry entry in entries)
        {
            string components = "";
            if (rng.Next(2) == 0)
            {
                int names = 1 + rng.Next(6);
                var lines = new List<string>(names);
                for (int n = 0; n < names; n++)
                {
                    string name = Cap(Materials[rng.Next(Materials.Length)]) + " " + Things[rng.Next(Things.Length)];
                    if (rng.Next(8) == 0)
                    {
                        name += " " + Filler[rng.Next(Filler.Length)];
                    }
                    lines.Add(HandbookSearchText.ToSearchFriendly(name));
                }
                components = string.Join("\n", lines);
            }
            list.Add(entry with { Components = components, IsItemPage = entry.Kind == HandbookKind.Stack && rng.Next(10) != 0 });
        }
        list.Add(Special("special-components-only", "Plain widget", "nothing to see", entries.Count + 20) with
        {
            Components = "Unobtainium gear\nbrass fitting",
            IsItemPage = true,
        });
        list.Add(Special("special-components-longrun", "Run widget", "short", entries.Count + 21) with
        {
            Components = "made of " + new string('q', 120) + LongRun + new string('z', 90),
            IsItemPage = true,
        });
        list.Add(new HandbookEntry
        {
            Key = "special-tutorial-components",
            Title = "Crafting basics",
            Body = "open the grid",
            Components = "unobtainium gear",
            CategoryCode = "tutorial",
            Kind = HandbookKind.Tutorial,
            Order = entries.Count + 22,
            SearchWeight = 2f,
        });
        list.Add(Special("special-title-and-components", "Unobtainium ingot", "smelted", entries.Count + 23) with
        {
            Components = "unobtainium nugget",
            IsItemPage = true,
        });
        return list;
    }

    private static HandbookEntry Special(string key, string title, string body, int order) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        CategoryCode = "stack",
        Kind = HandbookKind.Stack,
        CreativeTabs = new[] { "tools" },
        Order = order,
    };

    private static string KeyFor(string? category, int i) => category switch
    {
        "stack" => (i % 2 == 0 ? "item-" : "block-") + i.ToString("D5"),
        "guide" => "craftinginfo-" + i.ToString("D5"),
        "tutorial" => "tutorial-" + i.ToString("D5"),
        null => "nocat-" + i.ToString("D5"),
        _ => "mod-" + i.ToString("D5"),
    };

    private static string MakeTitle(Random rng, int i)
    {
        string material = Materials[rng.Next(Materials.Length)];
        string thing = Things[rng.Next(Things.Length)];
        string title = rng.Next(4) switch
        {
            0 => Cap(material) + " " + thing,
            1 => Cap(thing) + " (" + material + ")",
            2 => Cap(material) + " " + thing + " " + Things[rng.Next(Things.Length)],
            _ => material.ToUpperInvariant() + " " + Cap(thing),
        };
        if (rng.Next(50) == 0)
        {
            title += " " + Filler[rng.Next(Filler.Length)];
        }
        if (rng.Next(100) == 0)
        {
            title += " #" + i;
        }
        return title;
    }

    private static string MakeBody(Random rng, int i)
    {
        if (rng.Next(25) == 0)
        {
            return "";
        }
        int words = 10 + rng.Next(90);
        var sb = new StringBuilder();
        for (int w = 0; w < words; w++)
        {
            if (w > 0)
            {
                sb.Append(rng.Next(30) == 0 ? "\n" : " ");
            }
            int pick = rng.Next(10);
            sb.Append(pick switch
            {
                0 or 1 => Materials[rng.Next(Materials.Length)],
                2 or 3 => Things[rng.Next(Things.Length)],
                _ => Filler[rng.Next(Filler.Length)],
            });
        }
        if (rng.Next(200) == 0)
        {
            sb.Append(' ').Append(BuildLongRun(210 + rng.Next(100)));
        }
        return sb.ToString();
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    private static string BuildLongRun(int length)
    {
        var sb = new StringBuilder(length);
        string[] parts = { "iron", "-", "ore", "-", "saw", "blade", "-", "core", "x" };
        int p = 0;
        while (sb.Length < length)
        {
            sb.Append(parts[p++ % parts.Length]);
        }
        return sb.ToString(0, length);
    }

    /// <summary>Builds an index from <paramref name="entries"/> in shuffled order, several batches, one refresh at the end.</summary>
    public static HandbookIndex BuildIndex(IReadOnlyList<HandbookEntry> entries, int seed = 99, int batchSize = 500)
    {
        var index = new HandbookIndex();
        var rng = new Random(seed);
        HandbookEntry[] shuffled = entries.OrderBy(_ => rng.Next()).ToArray();
        for (int i = 0; i < shuffled.Length; i += batchSize)
        {
            index.Upsert(shuffled.Skip(i).Take(batchSize), generation: 1, refresh: false);
        }
        index.Refresh();
        return index;
    }

    /// <summary>Asserts two results hold the same keys in the same order, with the same match counts and totals.</summary>
    public static void AssertSameResults(HandbookResults expected, HandbookResults actual, string context)
    {
        string[] expectedKeys = expected.Hits.Select(h => h.Key).ToArray();
        string[] actualKeys = actual.Hits.Select(h => h.Key).ToArray();
        if (!expectedKeys.SequenceEqual(actualKeys, StringComparer.Ordinal))
        {
            string[] missing = expectedKeys.Except(actualKeys).Take(10).ToArray();
            string[] extra = actualKeys.Except(expectedKeys).Take(10).ToArray();
            int firstDiff = Enumerable.Range(0, Math.Min(expectedKeys.Length, actualKeys.Length))
                .FirstOrDefault(i => expectedKeys[i] != actualKeys[i], -1);
            Assert.Fail($"{context}: key sequences differ (expected {expectedKeys.Length}, actual {actualKeys.Length}; first difference at "
                + $"{firstDiff}; missing [{string.Join(", ", missing)}]; extra [{string.Join(", ", extra)}]).");
        }
        for (int i = 0; i < expected.Hits.Count; i++)
        {
            Assert.True(expected.Hits[i].Match == actual.Hits[i].Match,
                $"{context}: match counts differ for {expectedKeys[i]}: {expected.Hits[i].Match} vs {actual.Hits[i].Match}");
        }
        Assert.True(expected.TotalHits == actual.TotalHits, $"{context}: TotalHits {expected.TotalHits} vs {actual.TotalHits}");
    }

    /// <summary>Polls <paramref name="condition"/> until true or <paramref name="timeout"/> passes (no fixed sleeps).</summary>
    public static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        var spin = new System.Threading.SpinWait();
        while (!condition())
        {
            if (watch.Elapsed > timeout)
            {
                return condition();
            }
            spin.SpinOnce(sleep1Threshold: 20);
        }
        return true;
    }
}
