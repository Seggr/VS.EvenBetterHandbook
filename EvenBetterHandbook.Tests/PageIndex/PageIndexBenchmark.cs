using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.PageIndex;
using Xunit;
using Xunit.Abstractions;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Runs only when asked for: <c>$env:EBH_BENCHMARK = 1; ./test.ps1 -Target PageIndexBenchmark -Detailed</c>.</summary>
public sealed class BenchmarkTheoryAttribute : TheoryAttribute
{
    public BenchmarkTheoryAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("EBH_BENCHMARK")))
        {
            Skip = "benchmark: set EBH_BENCHMARK=1";
        }
    }
}

/// <summary>
/// What the pure parts of the page index cost with made-up data of a large modded world (DES-0005): restoring, the reverse maps, choosing a
/// page's stacks, memory and file size. Also whether a saved recipe map would pay: checking it means hashing every recipe.
/// </summary>
public sealed class PageIndexBenchmark(ITestOutputHelper output) : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ebh-pageindex-bench-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static readonly DateTime Now = new(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The best of 30 runs, in ms: the first ones also compile.</summary>
    private static double Best(Action work)
    {
        double best = double.MaxValue;
        for (int i = 0; i < 30; i++)
        {
            long started = Stopwatch.GetTimestamp();
            work();
            best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        return best;
    }

    [BenchmarkTheory]
    [InlineData(20_000, 30_000)]
    [InlineData(40_000, 60_000)]
    public void PureParts(int items, int recipes)
    {
        var random = new Random(2026);
        string[] keys = Enumerable.Range(0, items).Select(i => (i % 3 == 0 ? "b:" : "i:") + "mod" + i % 60 + ":group" + i / 25 + "/thing-variant-" + i).ToArray();
        string Any() => keys[random.Next(items)];
        PageFacts[] facts = Enumerable.Range(0, items).Select(i => new PageFacts
        {
            Traits = i % 40 == 0 ? PageTraits.Always : i % 90 == 0 ? PageTraits.AnvilWorkable : 0,
            Fits = i % 5 == 0 ? PageStorage.Shelf : 0,
            BurnTemperature = i % 20 == 0 ? 700 : 0,
            Outputs = Enumerable.Range(0, random.Next(4)).Select(_ => new PageOutput((PageRelation)random.Next(13), Any())).ToArray(),
            Displays = i % 8 == 0 ? new[] { "table", "wall" } : Array.Empty<string>(),
        }).ToArray();
        ulong[] prints = keys.Select(k => new HandbookFingerprint().Add(k).GetHash()).ToArray();
        string[] owners = keys.Select(PageKey.Owner).Distinct().ToArray();

        // The facts files.
        PageIndexStore Store() => new(root, 1, Now, (path, what) => Assert.Fail(path + ": " + what));
        var filled = Store().LoadFacts(owners);
        for (int i = 0; i < items; i++)
        {
            filled.Add(keys[i], prints[i], facts[i]);
        }
        double save = Time(() => Store().SaveFacts(filled));
        long factsSize = Directory.GetFiles(Store().Folder).Sum(f => new FileInfo(f).Length);
        Array.Clear(facts);
        filled = null!;
        long empty = GC.GetTotalMemory(forceFullCollection: true);
        double restore = Best(() =>
        {
            PageFactsCache cache = Store().LoadFacts(owners);
            for (int i = 0; i < items; i++)
            {
                facts[i] = cache.Find(keys[i], prints[i]) ?? throw new InvalidOperationException();
            }
        });

        double factsMemory = (GC.GetTotalMemory(forceFullCollection: true) - empty) / 1048576.0;

        // The ingredients: one wildcard per 25 items of a group.
        PageMatchItem[] matchItems = keys.Select(k => new PageMatchItem(k, 1)).ToArray();
        PageIngredient[] ingredients = Enumerable.Range(0, items / 25).Select(g => new PageIngredient((ulong)g + 1, false, "group" + g + "/")).ToArray();
        PageIngredientResult first = null!;
        double match = Time(() => first = PageIngredients.Match(1, matchItems, ingredients, null, (_, _) => true));
        string name = PageIngredientTable.NameFor(1, matchItems);
        Store().SaveTable(name, first.Table);
        long tableSize = Directory.GetFiles(Store().Folder, "*" + PageIngredientTable.Extension).Sum(f => new FileInfo(f).Length);
        PageIngredientResult restored = null!;
        double rematch = Best(() => restored = PageIngredients.Match(1, matchItems, ingredients, Store().LoadTable(PageIngredientTable.NameFor(1, matchItems)), (_, _) => throw new InvalidOperationException()));
        Assert.Equal(0, restored.Tests);

        // The recipes.
        PageRecipe[] list = Enumerable.Range(0, recipes).Select(_ => new PageRecipe(Any(), random.Next(10) == 0 ? new[] { Any() } : null,
            random.Next(3) == 0 ? null : new[] { random.Next(ingredients.Length), random.Next(ingredients.Length) })).ToArray();
        PageRecipes map = null!;
        double build = Best(() => map = PageRecipes.Build(list));
        double check = Best(() => Check(list, keys));
        byte[] saved = SaveRecipes(list);
        double read = Best(() => ReadRecipes(saved));

        long before = GC.GetTotalMemory(forceFullCollection: true);
        PageIndexModel model = null!;
        PageItem[] all = Enumerable.Range(0, items).Select(i => new PageItem(keys[i], facts[i])).ToArray();
        double maps = Best(() => model = new PageIndexModel(new PageIndexInput
        {
            Stacks = Enumerable.Range(0, items).ToArray(),
            Items = all,
            Recipes = map,
            IngredientMatches = restored.Matches,
        }));
        double memory = (GC.GetTotalMemory(forceFullCollection: true) - before) / 1048576.0;

        var times = new List<double>(items);
        long chosen = 0;
        for (int i = 0; i < items; i++)
        {
            long started = Stopwatch.GetTimestamp();
            chosen += model.Select(i).Positions.Length;
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        times.Sort();

        output.WriteLine($"{items} stacks, {recipes} recipes, {ingredients.Length} wildcards");
        output.WriteLine($"facts: save {save:0} ms, restore {restore:0} ms, {factsSize / 1024} KB in {owners.Length} files, {factsMemory:0.0} MB in memory");
        output.WriteLine($"ingredients: first match {match:0} ms ({first.Tests} tests, the test itself not counted), restore {rematch:0} ms, {tableSize / 1024} KB");
        output.WriteLine($"recipe map: build {build:0.0} ms; a saved one: check (hash what it is made from) {check:0.0} ms + read {read:0.0} ms, {saved.Length / 1024} KB");
        output.WriteLine($"reverse maps of the facts: {maps:0.0} ms; the model without its facts {memory:0.0} MB");
        output.WriteLine($"a page: median {times[items / 2]:0.000} ms, 99% {times[items * 99 / 100]:0.000} ms, max {times[^1]:0.0} ms, {chosen / (double)items:0} stacks on average");
    }

    private static double Time(Action work)
    {
        long started = Stopwatch.GetTimestamp();
        work();
        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>The least a check of a saved map can do: hash each recipe's output, returned items and ingredients.</summary>
    private static ulong Check(PageRecipe[] list, string[] keys)
    {
        var fp = new HandbookFingerprint();
        foreach (PageRecipe recipe in list)
        {
            fp.Add(recipe.Output).Add(recipe.Returned?.Count ?? 0);
            foreach (string returned in recipe.Returned ?? Array.Empty<string>())
            {
                fp.Add(returned);
            }
            // Three exact ingredients and the wildcards' codes: the map cannot know which of them became wildcards.
            for (int i = 0; i < 3; i++)
            {
                fp.Add(keys[i]);
            }
            foreach (int ingredient in recipe.Ingredients ?? Array.Empty<int>())
            {
                fp.Add(keys[ingredient]);
            }
        }
        return fp.GetHash();
    }

    private static byte[] SaveRecipes(PageRecipe[] list)
    {
        using var stream = new MemoryStream();
        PageIndexFile.Write(stream, 1, "recipes", w =>
        {
            var strings = new PageIndexFile.StringTable();
            using var body = new MemoryStream();
            using var b = new BinaryWriter(body, Encoding.UTF8);
            foreach (PageRecipe recipe in list)
            {
                b.Write7BitEncodedInt(strings[recipe.Output!]);
                b.Write7BitEncodedInt(recipe.Returned?.Count ?? 0);
                foreach (string returned in recipe.Returned ?? Array.Empty<string>())
                {
                    b.Write7BitEncodedInt(strings[returned]);
                }
                b.Write7BitEncodedInt(recipe.Ingredients?.Length ?? 0);
                foreach (int ingredient in recipe.Ingredients ?? Array.Empty<int>())
                {
                    b.Write7BitEncodedInt(ingredient);
                }
            }
            strings.Write(w);
            w.Write7BitEncodedInt(list.Length);
            w.Write(body.ToArray());
        });
        return stream.ToArray();
    }

    private static void ReadRecipes(byte[] bytes)
    {
        PageIndexReadResult<PageRecipes> result = PageIndexFile.Read(new MemoryStream(bytes), 1, "recipes", r =>
        {
            string[] strings = PageIndexFile.StringTable.Read(r);
            var list = new PageRecipe[PageIndexFile.ReadCount(r)];
            for (int i = 0; i < list.Length; i++)
            {
                string made = PageIndexFile.StringTable.Next(r, strings);
                string[] returned = Enumerable.Range(0, PageIndexFile.ReadCount(r)).Select(_ => PageIndexFile.StringTable.Next(r, strings)).ToArray();
                int[] ingredients = Enumerable.Range(0, PageIndexFile.ReadCount(r)).Select(_ => r.Read7BitEncodedInt()).ToArray();
                list[i] = new PageRecipe(made, returned, ingredients);
            }
            return PageRecipes.Build(list);
        });
        Assert.Equal(PageIndexReadStatus.Ok, result.Status);
    }
}
