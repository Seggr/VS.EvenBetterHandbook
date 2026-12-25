extern alias mod;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using Xunit;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;
using ModSearch = mod::EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// A handbook build that is left before its end, on the real cache on disk: the next one goes on from what was saved and ends with the same cache,
/// and nothing that was saved is ever taken for a finished one.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HandbookResumeBuildTests : HandbookTestWorld
{
    private const int Pages = 12;

    private readonly string dataPath = GamePaths.DataPath;
    private readonly List<string> notes = new();
    private readonly ItemStack[] all;
    private string language = "en";
    private int builds;

    public HandbookResumeBuildTests()
    {
        GamePaths.DataPath = root;
        ((GameStub)(object)logger).Answers["Notification"] = a =>
        {
            lock (notes)
            {
                notes.Add((string)a[0]!);
            }
            return null;
        };
        for (int i = 0; i < Pages; i++)
        {
            Add((i % 3 == 0 ? "other:thing-" : "game:thing-") + i, new Item());
        }
        all = stacks.ToArray();
    }

    public override void Dispose()
    {
        Written();
        GamePaths.DataPath = dataPath;
        base.Dispose();
    }

    // ---------- a build in small ----------

    private ModRuntime.HandbookShardStore Store() => new(logger, new ModCore.HandbookOnceLog(), Path.Combine(root, "cache"));

    /// <summary>Waits until everything queued so far is on disk.</summary>
    private static void Written() => ((Task)AccessTools.Property(typeof(ModRuntime.HandbookShardStore), "Tail").GetValue(null)!).Wait(30_000);

    /// <summary>A new session loads the cache.</summary>
    private ModRuntime.HandbookStoreLoad Load(ModRuntime.HandbookShardStore store)
    {
        int build = ++builds;
        store.BeginLoad(build, build, all, ModRuntime.HandbookFingerprinter.Capture(capi, logger, new ModCore.HandbookOnceLog()),
            new ModCore.HandbookContextKey { Language = language }, preview: true);
        ModRuntime.HandbookStoreLoad? load = null;
        Assert.True(SpinWait.SpinUntil(() => (load = store.TakeLoaded()) is not null || store.LoadMissed(build), 30_000));
        Assert.NotNull(load);
        Assert.Equal(all.Length, load.Stacks.Computed);
        return load;
    }

    private static ModSearch.HandbookEntry Page(int index, ItemStack stack) => new()
    {
        Key = GuiHandbookItemStackPage.PageCodeForStack(stack), Title = "thing " + index, Body = "what the constructor says of thing " + index, IsItemPage = true, Order = index,
        Domain = stack.Collectible.Code.Domain,
    };

    private static ModSearch.HandbookEntry Name(int index, ItemStack stack) => Page(index, stack) with { Body = "thing " + index };

    /// <summary>
    /// The item pages of one session: takes from the load what its plan reuses, builds the others, saves after each one, and ends the build when
    /// <paramref name="until"/> pages are there and all of them were wanted. Returns how many pages were built.
    /// <paramref name="components"/>: what the end of the build adds to every page; empty: the pages end as they were saved.
    /// </summary>
    private int Build(ModRuntime.HandbookShardStore store, ModRuntime.HandbookStoreLoad load, int until = Pages, bool finish = true, string components = "component names")
    {
        int built = 0;
        var entries = new List<ModSearch.HandbookEntry>();
        var fromCache = new HashSet<string>();
        for (int i = 0; i < until; i++)
        {
            string code = load.Stacks.PageCodes[i]!;
            Assert.True(load.Plan.TryGetDecision(code, out ModCore.HandbookPageDecision decision));
            if (decision.Action == ModCore.HandbookReuseAction.Reuse)
            {
                entries.Add(decision.Cached!.Entry with { Components = components });
                fromCache.Add(code);
                continue;
            }
            built++;
            ModSearch.HandbookEntry page = Page(i, all[i]);
            entries.Add(page with { Components = components });
            store.BeginSavePages(load, [new ModRuntime.HandbookUnsavedPage(i, page, NameOnly: false)]);
        }
        if (until == Pages && finish)
        {
            store.BeginWrite(load, new ModRuntime.HandbookWriteSnapshot(entries, entries.Select(e => e.Key).ToHashSet(), fromCache, new Dictionary<string, ModSearch.HandbookEntry>(),
                new HashSet<string>(), Full: false));
        }
        Written();
        return built;
    }

    private string Folder => Path.Combine(root, "cache", new ModCore.HandbookContextKey { Language = language }.DirectoryName);

    private string[] Segments => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*" + ModCore.HandbookPartialFormat.Extension).Order(StringComparer.Ordinal).ToArray() : [];

    /// <summary>The finished cache on disk as text.</summary>
    private List<string> Shards()
    {
        var text = new List<string>();
        foreach (string file in Directory.GetFiles(Folder, "*" + ModCore.HandbookShardFormat.Extension).Order(StringComparer.Ordinal))
        {
            using FileStream stream = File.OpenRead(file);
            ModCore.HandbookShardReadResult read = ModCore.HandbookShardFormat.ReadAnyOwner(stream, new ModCore.HandbookContextKey { Language = language }.Hash, Path.GetFileName(file));
            Assert.True(read.Success, read.Error);
            text.AddRange(read.Shard!.Entries.OrderBy(e => e.PageCode, StringComparer.Ordinal).Select(e => read.Shard.Owner + "|" + e.PageCode + "|" + e.Fingerprint + "|" + e.Inactive + "|"
                + e.Hidden + "|" + e.Entry.Title + "|" + e.Entry.Body + "|" + e.Entry.Components + "|" + e.Entry.Order));
        }
        return text;
    }

    /// <summary>What a build nobody interrupts leaves, in a context of its own.</summary>
    private List<string> Uninterrupted(string components = "component names")
    {
        string before = language;
        language = "uninterrupted";
        ModRuntime.HandbookShardStore store = Store();
        Assert.Equal(Pages, Build(store, Load(store), components: components));
        List<string> shards = Shards();
        language = before;
        Assert.Equal(Pages, shards.Count);
        return shards;
    }

    // ---------- item pages ----------

    [Fact]
    public void LeftAfterAnyPageTheNextBuildMakesTheRestAndEndsWithTheSameCache()
    {
        List<string> whole = Uninterrupted();
        for (int left = 0; left <= Pages; left++)
        {
            language = "left-" + left;
            ModRuntime.HandbookShardStore store = Store();
            Assert.Equal(left, Build(store, Load(store), left, finish: false));
            Assert.Equal(left, Segments.Length);
            Assert.False(Directory.Exists(Folder) && Directory.GetFiles(Folder, "*" + ModCore.HandbookShardFormat.Extension).Length > 0);

            store = Store();
            ModRuntime.HandbookStoreLoad load = Load(store);
            Assert.Equal(left == 0 ? ModCore.HandbookBuildState.Unknown : ModCore.HandbookBuildState.Unfinished, load.State);
            Assert.Equal(left, load.Resumed.Pages.Count);
            Assert.Equal(Pages - left, Build(store, load));
            Assert.Equal(whole, Shards());
            Assert.Empty(Segments);

            store = Store();
            load = Load(store);
            Assert.Equal(ModCore.HandbookBuildState.Complete, load.State);
            Assert.Equal(0, Build(store, load));
        }
        Assert.Empty(log);
    }

    [Theory]
    [InlineData(Pages)]
    [InlineData(5)]
    public void PagesThatEndAsTheyWereSavedAreInTheFinishedCacheToo(int left)
    {
        List<string> whole = Uninterrupted(components: "");
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), left, finish: false);
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.True(load.GoesOn);
        Assert.Equal(Pages - left, Build(store, load, components: ""));
        Assert.Equal(whole, Shards());
        Assert.Empty(Segments);
        store = Store();
        load = Load(store);
        Assert.Equal((ModCore.HandbookBuildState.Complete, Pages, false), (load.State, load.Plan.ReuseCount, load.GoesOn));

        // The same over a finished cache: one item changes, and that build is left when its page is made.
        all[4].Collectible.Attributes = new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JToken.Parse("{\"new\":1}"));
        store = Store();
        Assert.Equal(1, Build(store, Load(store), components: "", finish: false));
        store = Store();
        load = Load(store);
        Assert.Equal([load.Stacks.PageCodes[4]!], load.Resumed.Pages);
        Assert.Equal(0, Build(store, load, components: ""));
        store = Store();
        load = Load(store);
        Assert.Equal((ModCore.HandbookBuildState.Complete, Pages), (load.State, load.Plan.ReuseCount));
        Assert.Empty(Segments);
        Assert.Empty(log);
    }

    [Fact]
    public void AShardThatCannotBeWrittenLeavesTheBuildUnfinishedAndTheNextOneGoesOn()
    {
        List<string> whole = Uninterrupted();
        ModRuntime.HandbookShardStore store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        // A folder where the file belongs.
        string blocked = Path.Combine(Folder, ModCore.HandbookShardFormat.FileName("other"));
        Directory.CreateDirectory(blocked);
        Assert.Equal(Pages, Build(store, load));
        Assert.Contains("writing the handbook cache shard", Assert.Single(log));
        Assert.Equal(Pages, Segments.Length);
        Assert.NotEmpty(Shards());
        Assert.True(Shards().Count < Pages);

        Directory.Delete(blocked, recursive: true);
        store = Store();
        load = Load(store);
        Assert.Equal(ModCore.HandbookBuildState.Unfinished, load.State);
        // Those the finished cache has are not taken twice.
        Assert.Equal(all.Where(s => s.Collectible.Code.Domain == "other").Select(GuiHandbookItemStackPage.PageCodeForStack).Order(StringComparer.Ordinal),
            load.Resumed.Pages.Order(StringComparer.Ordinal));
        Assert.Equal(0, Build(store, load));
        Assert.Equal(whole, Shards());
        Assert.Empty(Segments);
        Assert.Equal(ModCore.HandbookBuildState.Complete, Load(Store()).State);
    }

    [Fact]
    public void LeftAgainAndAgainItStillGetsThere()
    {
        List<string> whole = Uninterrupted();
        int built = 0;
        for (int until = 3; until < Pages; until += 3)
        {
            ModRuntime.HandbookShardStore store = Store();
            built += Build(store, Load(store), until, finish: false);
        }
        ModRuntime.HandbookShardStore last = Store();
        built += Build(last, Load(last));
        Assert.Equal(Pages, built);
        Assert.Equal(whole, Shards());
    }

    [Fact]
    public void LeftWhileTheNamesWereReadOnlyTheNamesAreThere()
    {
        ModRuntime.HandbookShardStore store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        store.BeginSavePages(load, Enumerable.Range(0, 5).Select(i => new ModRuntime.HandbookUnsavedPage(i, Name(i, all[i]), NameOnly: true)).ToList());
        Written();
        store = Store();
        load = Load(store);
        Assert.Equal(5, load.Resumed.Names.Count);
        Assert.Empty(load.Resumed.Pages);
        Assert.Equal(0, load.Plan.ReuseCount);
        List<string> whole = Uninterrupted();
        Assert.Equal(Pages, Build(store, load));
        Assert.Equal(whole, Shards());
    }

    [Fact]
    public void ADamagedPartIsBuiltAgainAndTheOthersAreUsed()
    {
        List<string> whole = Uninterrupted();
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), 6, finish: false);
        string[] segments = Segments;
        File.WriteAllBytes(segments[1], File.ReadAllBytes(segments[1])[..^5]);
        File.WriteAllBytes(segments[2], []);
        byte[] flipped = File.ReadAllBytes(segments[3]);
        flipped[flipped.Length / 2] ^= 0x40;
        File.WriteAllBytes(segments[3], flipped);
        // A write that was cut off by the end of the game.
        File.WriteAllBytes(segments[4] + ".tmp", File.ReadAllBytes(segments[4])[..20]);

        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(3, load.Resumed.Pages.Count);
        Assert.Equal(3, Segments.Length);
        Assert.Equal(Pages - 3, Build(store, load));
        Assert.Equal(whole, Shards());
        Assert.Empty(log);
    }

    [Fact]
    public void ADamagedStateIsNotTakenForACompleteOne()
    {
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), 6, finish: false);
        File.WriteAllBytes(Path.Combine(Folder, ModCore.HandbookBuildStateFormat.FileName), [1, 2, 3]);
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(ModCore.HandbookBuildState.Unknown, load.State);
        Assert.Equal(6, load.Resumed.Pages.Count);
        Assert.Equal(6, Build(store, load));
    }

    [Fact]
    public void NothingOfAnotherContextIsUsed()
    {
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), 6, finish: false);
        string[] segments = Segments;
        language = "de";
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(ModCore.HandbookBuildState.Unknown, load.State);
        Assert.Empty(load.Resumed.Pages);
        // Not even when the files are put there.
        Directory.CreateDirectory(Folder);
        File.Copy(segments[0], Path.Combine(Folder, Path.GetFileName(segments[0])));
        store = Store();
        load = Load(store);
        Assert.Empty(load.Resumed.Pages);
        Assert.Empty(Segments);
        Assert.Equal(Pages, Build(store, load));
    }

    [Fact]
    public void OnlyThePagesOfItemsThatChangedAreBuiltAgain()
    {
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), 6, finish: false);
        all[1].Collectible.Attributes = new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JToken.Parse("{\"new\":1}"));
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(5, load.Resumed.Pages.Count);
        Assert.Equal(Pages - 5, Build(store, load));
    }

    [Fact]
    public void ACacheWithoutAStateIsUsedAsBeforeAndGetsOne()
    {
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store));
        List<string> whole = Shards();
        // As the version before left it.
        File.Delete(Path.Combine(Folder, ModCore.HandbookBuildStateFormat.FileName));
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(ModCore.HandbookBuildState.Unknown, load.State);
        Assert.Equal(Pages, load.Plan.ReuseCount);
        Assert.Equal(0, Build(store, load));
        Assert.Equal(whole, Shards());
        store = Store();
        Assert.Equal(ModCore.HandbookBuildState.Complete, Load(store).State);
    }

    [Fact]
    public void PartsLeftBehindByACompleteBuildAreDropped()
    {
        ModRuntime.HandbookShardStore store = Store();
        Build(store, Load(store), 6, finish: false);
        string segment = Segments[0];
        byte[] bytes = File.ReadAllBytes(segment);
        store = Store();
        Build(store, Load(store));
        File.WriteAllBytes(segment, bytes);
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Equal(ModCore.HandbookBuildState.Complete, load.State);
        Assert.Empty(Segments);
        Assert.Equal(0, Build(store, load));
    }

    [Fact]
    public void APageWhoseCodeOrFingerprintIsNotKnownIsNotSaved()
    {
        ModRuntime.HandbookShardStore store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        load.Stacks.Fingerprints[1] = null;
        store.BeginSavePages(load, [new(0, Page(0, all[0]) with { Key = "another-code" }, false), new(1, Page(1, all[1]), false), new(2, Page(2, all[2]), false), new(99, Page(3, all[3]), false)]);
        Written();
        store = Store();
        Assert.Equal([load.Stacks.PageCodes[2]!], Load(store).Resumed.Pages);
    }

    // ---------- recipe ingredients ----------

    /// <summary>
    /// The recipe worker of one session, left before recipe <paramref name="until"/>. Returns the matches it gave the game, as text, and its last
    /// message (null: it was left).
    /// </summary>
    private (List<string> Matches, ModRuntime.HandbookRecipeStage.Finished? End) Recipes(ModRuntime.HandbookShardStore store, ModRuntime.HandbookStoreLoad load, List<CookingRecipe> meals, int until)
    {
        int asked = 0;
        ((GameStub)(object)capi).Answers["get_IsShuttingDown"] = _ => asked++ >= until;
        var queue = new ConcurrentQueue<ModRuntime.HandbookRecipeStage.Message>();
        ulong context = load.Context.Hash;
        ModRuntime.HandbookRecipeStage.Run(capi, null!, new ModRuntime.HandbookRecipeStage.Input(load.BuildId, all, meals, ModRuntime.HandbookPieRecipes.There([]), [], load.Stacks, load.Valstacks, load.ValstacksKey, false, null,
            load.PartialValstacks, new ModRuntime.HandbookRecipeStage.Storage((file, make) => store.BeginSaveMatches(load.Directory, context, file, make),
                (file, cache) => store.BeginWriteValstacks(load.Directory, context, file, cache), () => store.IsSaving)), queue, CancellationToken.None);
        ((GameStub)(object)capi).Answers["get_IsShuttingDown"] = _ => false;
        Written();
        var messages = queue.ToArray();
        Assert.All(messages.OfType<ModRuntime.HandbookRecipeStage.Recipe>(), r => Assert.Null(r.Error));
        return (messages.OfType<ModRuntime.HandbookRecipeStage.Recipe>().Select(r => r.Key + ": " + string.Join(" / ", r.Valstacks!.Select(i => i.Key.Code + "=" + Paths(i.Value)))).ToList(),
            messages.OfType<ModRuntime.HandbookRecipeStage.Finished>().SingleOrDefault());
    }

    private List<CookingRecipe> Meals()
    {
        AddPots();
        // Every third thing is another mod's.
        int[] game = [1, 2, 4, 5];
        return Enumerable.Range(0, 4).Select(i => Meal("meal-" + i, ("base", 1, 2, [Valid("game:thing-" + game[i]), Valid("*:thing-1*")]), ("extra", 0, 1, [Valid("other:thing-" + 3 * i)]))).ToList();
    }

    [Fact]
    public void LeftAfterAnyRecipeTheNextWorkerMatchesTheRestAndGivesTheSame()
    {
        List<CookingRecipe> meals = Meals();
        language = "uninterrupted";
        ModRuntime.HandbookShardStore store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        (List<string> whole, ModRuntime.HandbookRecipeStage.Finished? end) = Recipes(store, load, meals, int.MaxValue);
        Assert.Null(end!.Error);
        Assert.Equal(meals.Count, whole.Count);
        Assert.Equal(meals.Count * 2, end.Counts.IngredientsFull);
        ModCore.HandbookValstacksCache cache = Load(Store()).Valstacks!;

        for (int left = 0; left < meals.Count; left++)
        {
            language = "left-" + left;
            store = Store();
            (List<string> some, end) = Recipes(store, Load(store), meals, left);
            Assert.Equal(whole.Take(left), some);
            store = Store();
            load = Load(store);
            Assert.Null(load.Valstacks);
            Assert.Equal(left, load.PartialValstacks?.Recipes.Count ?? 0);

            (List<string> resumed, end) = Recipes(store, load, meals, int.MaxValue);
            Assert.Equal(whole, resumed);
            Assert.Equal((left * 2, (meals.Count - left) * 2), (end!.Counts.IngredientsResumed, end.Counts.IngredientsFull));
            load = Load(Store());
            Assert.True(ModCore.HandbookValstacksCache.ContentEquals(cache, load.Valstacks));
            Assert.Null(load.PartialValstacks);
        }
        Assert.Empty(log);
    }

    [Fact]
    public void LeftEarlierThanBeforeNoMatchesAreLost()
    {
        List<CookingRecipe> meals = Meals();
        ModRuntime.HandbookShardStore store = Store();
        Recipes(store, Load(store), meals, 3);
        // One more item: something to save, but the next one ends before it is where the first one was.
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Recipes(store, load, [Meal("new", ("base", 1, 1, [Valid("game:thing-2")])), .. meals], 1);
        store = Store();
        Assert.Equal(["meal-0", "meal-1", "meal-2", "new"], Load(store).PartialValstacks!.Recipes.Select(r => r.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DamagedMatchesAreMadeAgain()
    {
        List<CookingRecipe> meals = Meals();
        ModRuntime.HandbookShardStore store = Store();
        Recipes(store, Load(store), meals, 3);
        string file = Path.Combine(Folder, ModCore.HandbookValstacksFormat.PartialFileName(ModCore.HandbookValstacksFormat.FileName));
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..^3]);
        store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        Assert.Null(load.PartialValstacks);
        Assert.False(File.Exists(file));
        Assert.Equal(meals.Count * 2, Recipes(store, load, meals, int.MaxValue).End!.Counts.IngredientsFull);
    }

    // ---------- leaving ----------

    [Fact]
    public void LeavingDoesNotWaitForAWriteAndTheNextLoadDoes()
    {
        ModRuntime.HandbookShardStore store = Store();
        ModRuntime.HandbookStoreLoad load = Load(store);
        using var disk = new ManualResetEventSlim();
        try
        {
            store.BeginSaveMatches(load.Directory, load.Context.Hash, ModCore.HandbookValstacksFormat.FileName, () =>
            {
                disk.Wait(TimeSpan.FromSeconds(60));
                return new ModCore.HandbookValstacksCache(load.ValstacksKey!.Value, [1, 2], [new ModCore.HandbookValstacksRecipe("meal", [])]);
            });
            Assert.True(store.IsSaving);
            var watch = Stopwatch.StartNew();
            store.BeginSavePages(load, [new ModRuntime.HandbookUnsavedPage(0, Page(0, all[0]), NameOnly: false)]);
            store.CancelLoad();
            Assert.True(watch.ElapsedMilliseconds < 5_000);

            ModRuntime.HandbookShardStore next = Store();
            next.BeginLoad(77, 77, all, ModRuntime.HandbookFingerprinter.Capture(capi, logger, new ModCore.HandbookOnceLog()), new ModCore.HandbookContextKey { Language = language }, preview: true);
            Assert.False(SpinWait.SpinUntil(() => next.TakeLoaded() is not null, 300));
            disk.Set();
            ModRuntime.HandbookStoreLoad? after = null;
            Assert.True(SpinWait.SpinUntil(() => (after = next.TakeLoaded()) is not null, 30_000));
            Assert.Equal("meal", Assert.Single(after!.PartialValstacks!.Recipes).Code);
            Assert.Single(after.Resumed.Pages);
            Assert.False(store.IsSaving);
        }
        finally
        {
            disk.Set();
        }
    }

    [Fact]
    public void LeavingTheWorldSavesWhatTheBuildFinished()
    {
        long now = 0;
        var answers = ((GameStub)(object)capi).Answers;
        answers["get_ElapsedMilliseconds"] = _ => now;
        cache["handbookallstacks"] = all;
        ModRuntime.HandbookSession Session() => new(null!, capi, logger, new ModCore.HandbookConfig { FrameBudgetMs = 0.0001, UsePageIndex = false },
            (ModSystemSurvivalHandbook)RuntimeHelpers.GetUninitializedObject(typeof(ModSystemSurvivalHandbook)), harmony, new ModCore.HandbookOnceLog());
        void Begin(ModRuntime.HandbookSession session)
        {
            session.Builder.StartBuild([], all);
            AccessTools.Method(typeof(ModRuntime.HandbookSession), "BeginStoreLoad").Invoke(session, [all, true]);
        }
        void End(ModRuntime.HandbookSession session)
        {
            session.Dispose();
            var working = AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "backgroundWork");
            SpinWait.SpinUntil(() => (int)working.GetValue(session.Builder)! == 0, 30_000);
            Written();
        }

        ModRuntime.HandbookSession first = Session();
        Begin(first);
        // One stack a frame: it is left in the middle of the names.
        for (var watch = Stopwatch.StartNew(); first.Builder.StoreLoad is null || (int)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "titled").GetValue(first.Builder)! < 5; Thread.Sleep(1))
        {
            Assert.True(watch.ElapsedMilliseconds < 30_000, "no names; " + string.Join("\n", log));
            first.OnRenderFrame(0.016f, EnumRenderStage.Before);
        }
        End(first);

        ModRuntime.HandbookSession second = Session();
        Begin(second);
        for (var watch = Stopwatch.StartNew(); second.Builder.StoreLoad is null; Thread.Sleep(1))
        {
            Assert.True(watch.ElapsedMilliseconds < 30_000, "no load; " + string.Join("\n", log));
            second.OnRenderFrame(0.016f, EnumRenderStage.Before);
        }
        ModRuntime.HandbookStoreLoad load = second.Builder.StoreLoad!;
        Assert.Equal(ModCore.HandbookBuildState.Unfinished, load.State);
        Assert.InRange(load.Resumed.Names.Count + load.Resumed.Pages.Count, 5, Pages);
        End(second);
        lock (notes)
        {
            Assert.Contains(notes, n => n.Contains("did not finish", StringComparison.Ordinal));
        }
    }
}
