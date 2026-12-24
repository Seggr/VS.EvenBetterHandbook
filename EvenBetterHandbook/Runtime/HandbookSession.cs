using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.PageIndex;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Ui;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Util;
using Vintagestory.GameContent;
using HandbookTab = EvenBetterHandbook.Search.HandbookTab;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// One world's handbook: the Lucene index and its writer thread (<see cref="HandbookIndexer"/>), the page list
/// (<see cref="HandbookPages"/>), the progressive build (<see cref="HandbookBuilder"/>, stepped from this renderer at
/// <see cref="EnumRenderStage.Before"/>, which also runs while a single player game is paused) and EvenBetterHandbook's plain window
/// (created on first open). Created by <see cref="HandbookRuntime"/> at LevelFinalize, disposed when the player leaves the world.
/// Main thread only, except the indexer's and the builder's own workers.
/// </summary>
internal sealed class HandbookSession : IRenderer, IDisposable
{
    public const string RendererName = "evenbetterhandbook-build";

    /// <summary>How often changes are looked for (ms); the API's Changed event fires at most this often.</summary>
    private const long ChangeIntervalMs = 250;

    /// <summary>How often retired pages are disposed (ms).</summary>
    private const long FlushIntervalMs = 1000;

    /// <summary>How long the page index waits for the build's workers before the log says so (ms).</summary>
    private const long IndexWaitNoteMs = 60_000;

    private readonly HandbookRuntime runtime;
    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly ModSystemSurvivalHandbook system;
    private bool rendererRegistered;
    private bool disposed;
    private long lastChangeCheckMs;
    private long lastFlushMs;
    private (int, int, int, HandbookSearchPhase, bool, HandbookBuildStatusKind) seen;
    private (HandbookBuildStatusKind, HandbookBuildStage, int, int, int, int, int) statusSeen;
    private readonly HandbookShardStore? store;
    private readonly HandbookOnceLog once;
    private readonly long frameBudgetTicks;
    private long cacheWrittenForBuild;
    private long readyRaisedForBuild;
    private long? indexWaitsSinceMs; // the page index has questions left and a worker goes through the stacks
    private bool timingCachePending; // load timings: the cache load of this session's first build has not ended yet

    public HandbookSession(HandbookRuntime runtime, ICoreClientAPI capi, ILogger logger, HandbookConfig config, ModSystemSurvivalHandbook system,
        Harmony harmony, HandbookOnceLog once)
    {
        this.runtime = runtime;
        this.capi = capi;
        this.logger = logger;
        this.system = system;
        this.once = once;
        Indexer = new HandbookIndexer();
        Pages = new HandbookPages(capi, logger);
        Builder = new HandbookBuilder(capi, logger, config, Indexer, Pages, system, harmony, once);
        if (config.UseIndexCache)
        {
            HandbookShardStore shardStore = new(logger, once);
            store = shardStore;
            Builder.StoreLoading = () => shardStore.IsLoading;
            // DES-0003 step 2: the recipe ingredient cache lives in the handbook cache's context directory.
            Builder.ValstacksStorage = (directory, context) => new HandbookRecipeStage.Storage(
                (file, make) => shardStore.BeginSaveMatches(directory, context, file, make),
                (file, cache) => shardStore.BeginWriteValstacks(directory, context, file, cache),
                () => shardStore.IsSaving);
            // DES-0003 step 4: the recipe component cache lives there too.
            Builder.ComponentsReader = shardStore.ReadComponents;
            Builder.ComponentsWriter = shardStore.BeginWriteComponents;
        }
        Pages.BeforeItemPage = Builder.EnsurePieRecipes;
        frameBudgetTicks = (long)(config.FrameBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        PageIndex = config.UsePageIndex ? new PageIndexService(capi, logger, once, config) : null;
        Builder.HoldRecipes = () => PageIndex?.WantsQuiet == true;
    }

    /// <summary>Knows which stacks and recipes an item's page needs (config <c>UsePageIndex</c>), or null when switched off.</summary>
    public PageIndexService? PageIndex { get; }

    public HandbookIndexer Indexer { get; }

    public HandbookPages Pages { get; }

    public HandbookBuilder Builder { get; }

    public ICoreClientAPI Api => capi;

    public ILogger Logger => logger;

    public HandbookRuntime Runtime => runtime;

    /// <summary>EvenBetterHandbook's plain window, once opened the first time.</summary>
    public PlainHandbookDialog? Dialog { get; private set; }

    /// <summary>Increments (at most every 250 ms) whenever pages, the index or the status changed.</summary>
    public long Revision { get; private set; }

    public double RenderOrder => 0;

    public int RenderRange => 0;

    // ---------- build ----------

    /// <summary>
    /// The world's first build (vanilla's LevelFinalize work): the <c>handbookallstacks</c> cache (vanilla's
    /// <c>SetupBehaviorAndGetItemStacks</c>, which also attaches the handbook behaviour to every collectible), the custom pages, then
    /// the progressive build. The behaviours and the cache normally come from <see cref="HandbookEarlySetup"/>, which ran earlier in
    /// this LevelFinalize at vanilla's position (later subscribers such as vanilla's TradeHandbookInfo need them); when it did not run,
    /// they are made here. With the index cache on, the handbook cache (<see cref="HandbookShardStore"/>: the stacks' fingerprints and the
    /// cached pages of this context) is loaded in the background meanwhile and put into the build when it arrives
    /// (<see cref="HandbookBuilder.ApplyStore"/>). Main thread. Throws what the vanilla helpers throw (the runtime then falls back to
    /// vanilla).
    /// </summary>
    public void Start()
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        ItemStack[]? early = HandbookEarlySetup.Take();
        // The early step ran in vanilla's LevelFinalize slot already (its time is known) or runs now.
        long earlyMs = early is not null ? HandbookEarlySetup.LastElapsedMs : 0;
        ItemStack[] stacks = early ?? HandbookEarlySetup.Execute(capi, system);
        List<GuiHandbookPage> custom = LoadCustomPages();
        long setupMs = earlyMs + (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000 / System.Diagnostics.Stopwatch.Frequency;
        Builder.StartBuild(custom, stacks);
        progressSavedMs = capi.ElapsedMilliseconds;
        // Load timings: the early setup (behaviours, handbook stacks) and the custom pages, before the build (durMs; pages = custom pages).
        HandbookLoadTimings.Metric(Builder.Plan.Builds, "setup", null, custom.Count, setupMs);
        capi.Event.RegisterRenderer(this, EnumRenderStage.Before, RendererName);
        rendererRegistered = true;
        timingCachePending = store is not null;
        BeginStoreLoad(stacks, preview: true);
        PageIndex?.Begin(stacks, Builder.Plan.Builds, Builder.SinceBuildStartMs);
    }

    /// <summary>
    /// A rebuild (<c>.debug reloadhandbook</c>, hotkey changes): custom pages again, then every other page. The handbook cache is loaded
    /// again (the context may have changed, e.g. the hotkeys) but, as before, not shown while the rebuild runs. <paramref name="full"/>
    /// (<c>.debug reloadhandbook full</c>): the reuse plan is ignored, every item page is built by vanilla's constructor and every cache
    /// shard rewritten. Heals on open of the previous build are written first. Main thread.
    /// </summary>
    public void Rebuild(bool full = false)
    {
        if (disposed)
        {
            return;
        }
        ItemStack[] stacks = VanillaHandbook.AllStacks(capi)
            ?? ObjectCacheUtil.GetOrCreate(capi, VanillaHandbook.AllStacksKey, () => VanillaHandbook.SetupBehaviorAndGetItemStacks(system).ToArray())
            ?? Array.Empty<ItemStack>();
        MaybeWriteHeals(capi.ElapsedMilliseconds, force: true);
        // What the build running until now finished: the load of the new one waits for it.
        MaybeSaveProgress(capi.ElapsedMilliseconds, force: true);
        Builder.StartBuild(LoadCustomPages(), stacks, full);
        progressSavedMs = capi.ElapsedMilliseconds;
        BeginStoreLoad(stacks, preview: false);
        PageIndex?.Begin(stacks, Builder.Plan.Builds, Builder.SinceBuildStartMs);
        Revision++;
    }

    /// <summary>
    /// Starts the handbook cache load of the build just started (<see cref="HandbookShardStore.BeginLoad"/>): what it needs from the game
    /// is read here, on the main thread (the context key, the language entries, the mods); fingerprints and shards follow in the
    /// background, and the build's item pages wait for them (<see cref="HandbookBuilder.ExpectStore"/>). Contains its failures (the build
    /// goes on without the cache).
    /// </summary>
    private void BeginStoreLoad(ItemStack[] stacks, bool preview)
    {
        if (store is null)
        {
            return;
        }
        // The last build's load, also when this one cannot start.
        store.CancelLoad();
        try
        {
            var fingerprinter = HandbookFingerprinter.Capture(capi, logger, once);
            HandbookContextKey context = fingerprinter.ContextKey(capi);
            store.BeginLoad(Builder.Plan.BuildId, Builder.Plan.Builds, stacks, fingerprinter, context, preview);
            Builder.ExpectStore();
        }
        catch (Exception ex)
        {
            if (preview && timingCachePending)
            {
                timingCachePending = false;
                HandbookLoadTimings.SetCache(HandbookLoadTimings.CacheCold);
            }
            logger.Warning("[EvenBetterHandbook] the handbook cache could not be looked up; the handbook builds without it: {0}", ex);
        }
    }

    /// <summary>Re-reads the custom pages and re-indexes the changed ones (<see cref="HandbookBuilder.RefreshCustomPages"/>). Main thread.</summary>
    public int RefreshCustomPages() => disposed ? 0 : Builder.RefreshCustomPages();

    /// <summary>Re-reads and re-indexes the pages of <paramref name="pageCodes"/> (<see cref="HandbookBuilder.RefreshPages"/>). Main thread.</summary>
    public int RefreshPages(IEnumerable<string?> pageCodes) => disposed ? 0 : Builder.RefreshPages(pageCodes);

    /// <summary>
    /// Vanilla <c>GuiDialogSurvivalHandbook.initCustomPages</c>: the <c>config/handbook</c> text pages ordered by asset location,
    /// each initialised, then <c>OnInitCustomPages</c> raised so tutorials and other mods add their pages. Main thread.
    /// </summary>
    private List<GuiHandbookPage> LoadCustomPages()
    {
        var list = new List<GuiHandbookPage>();
        try
        {
            List<KeyValuePair<AssetLocation, GuiHandbookTextPage>> textPages =
                (from pair in capi.Assets.GetMany<GuiHandbookTextPage>(capi.Logger, VanillaHandbook.TextPagesPath)
                 orderby pair.Key.ToString()
                 select pair).ToList();
            foreach ((AssetLocation location, GuiHandbookTextPage page) in textPages)
            {
                try
                {
                    page.Init(capi);
                    list.Add(page);
                    // The mod categories: a text page belongs to the mod whose assets it came from.
                    Pages.Domains.RememberAsset(page, location);
                }
                catch (Exception ex)
                {
                    logger.Warning("[EvenBetterHandbook] the handbook text page {0} could not be initialised and is left out: {1}", page?.pageCode, ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] loading the handbook text pages failed: {0}", ex);
        }
        try
        {
            VanillaHandbook.TriggerOnInitCustomPages(system, list);
        }
        catch (Exception ex)
        {
            // Another mod's OnInitCustomPages handler threw (vanilla would have failed the whole handbook): keep what the list has.
            logger.Error("[EvenBetterHandbook] a mod's handbook custom pages (OnInitCustomPages) failed; the pages added so far are kept: {0}", ex);
        }
        list.RemoveAll(p => p is null);
        return list;
    }

    // ---------- data ----------

    /// <summary>The category tabs (Tutorials, Everything, Bookmarks, the custom page categories, Blocks and Items).</summary>
    public IReadOnlyList<HandbookTab> Tabs => HandbookTabs.For(Pages.CustomCategories, bookmarks: true);

    /// <summary>
    /// Vanilla's search (or browse, for empty text) over the index, filtered by <paramref name="category"/> (null: everything;
    /// <see cref="HandbookTabs.Bookmarks"/>: the bookmarked pages), at most <paramref name="max"/> pages (&lt;= 0: all) in rank order,
    /// with the total number of matches. Only pages that exist now are listed and counted: an index entry whose page does not exist
    /// (yet), e.g. from the index cache or a previous build, is left out. Main thread.
    /// </summary>
    public (List<GuiHandbookPage> Pages, int Total) Search(string? text, string? category, int max)
    {
        int limit = max <= 0 ? int.MaxValue : max;
        if (string.Equals(category, HandbookTabs.Bookmarks, StringComparison.Ordinal))
        {
            return SearchBookmarks(text ?? "", limit);
        }
        var query = new HandbookQuery { Text = text ?? "", CategoryCode = category };
        return Listable(Indexer.Index.Search(query), limit);
    }

    /// <summary>
    /// The Bookmarks tab: without text every bookmarked page that exists, in bookmark order; with text vanilla's matching and ranking
    /// over them. Duplicates are included (the user picked them).
    /// </summary>
    private (List<GuiHandbookPage> Pages, int Total) SearchBookmarks(string text, int limit)
    {
        List<string> codes = runtime.Bookmarks.Visible(Pages.Knows);
        if (text.Length == 0)
        {
            var list = new List<GuiHandbookPage>(Math.Min(codes.Count, limit));
            int total = 0;
            foreach (string code in codes)
            {
                if (Pages.Get(code) is { } page)
                {
                    total++;
                    if (list.Count < limit)
                    {
                        list.Add(page);
                    }
                }
            }
            return (list, total);
        }
        var query = new HandbookQuery { Text = text, Keys = new HashSet<string>(codes, StringComparer.Ordinal), IncludeDuplicates = true };
        return Listable(Indexer.Index.Search(query), limit);
    }

    /// <summary>
    /// The tiered search (<see cref="HandbookTiers"/>) over the index: with text the groups Tutorials, Title, Components and Body (only
    /// the fields <paramref name="scope"/> looks at), without text Tutorials then every other page in handbook order (the Bookmarks tab:
    /// bookmark order). <paramref name="tab"/> as in <see cref="Search"/>; <paramref name="itemCategory"/> (null / empty: none) is the
    /// category filter (<see cref="HandbookItemCategories.Keeps"/>: an item category keeps only the item pages of that creative tab and
    /// every non-item page, a mod category <c>"mod:" + modid</c> only that mod's pages), on the tabs it applies to
    /// (<see cref="HandbookItemCategories.AppliesTo"/>: Everything, Blocks and Items, Guides, Bookmarks; ignored on every other tab, like
    /// the plain window). Only pages that exist now are listed and counted; at most
    /// <paramref name="max"/> pages across the groups in order (&lt;= 0: all); groups without a listed page are left out. Main thread.
    /// </summary>
    public (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? text, string? tab, string? itemCategory,
        HandbookSearchScope scope, int max)
        => SearchGroups(text, tab, itemCategory, scope, null, max);

    /// <summary>
    /// <see cref="SearchGroups(string?, string?, string?, HandbookSearchScope, int)"/> for a scope code: a built-in scope
    /// (<see cref="HandbookSearchScopes"/>; null, empty and unknown codes: Everything) or a registered custom scope (API contract 3,
    /// <c>RegisterSearchScope</c>: only each page's text for it is searched, groups Tutorials and <see cref="HandbookTier.Scope"/>). Main
    /// thread.
    /// </summary>
    public (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? text, string? tab, string? itemCategory,
        string? scopeCode, int max)
        => HandbookExtensions.HasScope(scopeCode)
            ? SearchGroups(text, tab, itemCategory, HandbookSearchScope.All, scopeCode, max)
            : SearchGroups(text, tab, itemCategory, HandbookSearchScopes.Parse(scopeCode), null, max);

    private (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? text, string? tab, string? itemCategory,
        HandbookSearchScope scope, string? customScope, int max)
    {
        text ??= "";
        string? filter = string.IsNullOrEmpty(itemCategory) || !HandbookItemCategories.AppliesTo(tab) ? null : itemCategory;
        HandbookQuery query;
        if (string.Equals(tab, HandbookTabs.Bookmarks, StringComparison.Ordinal))
        {
            List<string> codes = runtime.Bookmarks.Visible(Pages.Knows);
            if (text.Length == 0)
            {
                var kept = new List<string>(codes.Count);
                foreach (string code in codes)
                {
                    if (filter is null || !Indexer.Index.TryGet(code, out HandbookEntry? entry) || entry is null
                        || HandbookItemCategories.Keeps(entry, filter))
                    {
                        kept.Add(code);
                    }
                }
                List<(HandbookTier Tier, List<string> Items)> browse = HandbookTiers.SplitBrowse(kept,
                    code => string.Equals(Pages.Get(code)?.CategoryCode, HandbookTabs.Tutorial, StringComparison.Ordinal));
                return HandbookTiers.Take(browse.Select(g => (g.Tier, (IEnumerable<string>)g.Items)), Pages.Get, max);
            }
            query = new HandbookQuery
            {
                Text = text,
                Keys = new HashSet<string>(codes, StringComparer.Ordinal),
                IncludeDuplicates = true,
                ItemCategory = filter,
            };
        }
        else
        {
            query = new HandbookQuery { Text = text, CategoryCode = tab, ItemCategory = filter };
        }
        List<HandbookTierGroup> tiers = customScope is null ? Indexer.Index.SearchTiers(query, scope) : Indexer.Index.SearchScope(query, customScope);
        return HandbookTiers.Take(tiers.Select(g => (g.Tier, g.Hits.Select(h => h.Key))), Pages.Get, max);
    }

    private long categoriesRevision = -1;
    private IReadOnlyList<(string Code, string Label)> categories = Array.Empty<(string, string)>();

    /// <summary>
    /// The categories of the category filter: first the item categories (creative tab codes) that have item pages in this world now,
    /// with their localized names (<c>tabname-{code}</c>, else the code), sorted by name; then one mod category (<c>"mod:" + modid</c>,
    /// <see cref="HandbookModCategories"/>) per non-vanilla page domain among the pages that exist now, labelled <c>"Mod: {name}"</c>
    /// (<see cref="ModCategoryLabel"/>), sorted by mod name; then the custom categories other mods registered (API contract 3,
    /// <c>RegisterCategory</c>, <c>"custom:" + owner + ":" + code</c>) that contain a page that exists now, sorted by label. Pages hidden from
    /// the lists (<see cref="HandbookEntry.ExcludedFromSearch"/>) count for none. Recomputed when the session changed or a category was
    /// registered or disposed. Main thread.
    /// </summary>
    public IReadOnlyList<(string Code, string Label)> Categories()
    {
        long registered = HandbookExtensions.Categories.Revision;
        if (categoriesRevision == Revision && categoriesRevision >= 0 && customCategoriesRevision == registered)
        {
            return categories;
        }
        IReadOnlyCollection<HandbookEntry> entries = Indexer.Index.GetEntries();
        List<string> codes = HandbookItemCategories.Codes(entries, Pages.Knows);
        List<(string Code, string Label)> list = HandbookItemCategories.Sorted(codes, TabName);
        list.AddRange(HandbookModCategories.Sorted(HandbookModCategories.Domains(entries, Pages.Knows), ModName, ModLabel));
        List<(string Code, string Label)> custom = HandbookExtensions.CategoryList();
        if (custom.Count > 0)
        {
            var used = new HashSet<string>(HandbookCustomCategories.WithPages(custom.Select(c => c.Code), entries, Pages.Knows), StringComparer.Ordinal);
            list.AddRange(HandbookCustomCategories.Sorted(custom.Where(c => used.Contains(c.Code)).Select(c => (c.Code, CustomLabel(c.Label, c.Code)))));
        }
        categories = list;
        categoriesRevision = Revision;
        customCategoriesRevision = registered;
        return categories;
    }

    private long customCategoriesRevision = -1;

    /// <summary>
    /// The label of a category code: a mod category's <c>"Mod: {name}"</c>, a custom category's registered label, else the creative tab name
    /// (<see cref="TabName"/>).
    /// </summary>
    public string CategoryLabel(string code)
    {
        if (HandbookModCategories.TryParse(code, out string modId))
        {
            return ModCategoryLabel(modId);
        }
        if (HandbookCustomCodes.IsCustom(code))
        {
            foreach ((string custom, string label) in HandbookExtensions.CategoryList())
            {
                if (string.Equals(custom, code, StringComparison.Ordinal))
                {
                    return CustomLabel(label, code);
                }
            }
            return code;
        }
        return TabName(code);
    }

    /// <summary>
    /// The search scopes: the built-in ones (<see cref="HandbookSearchScopes.Ordered"/>, localized) then the custom ones other mods
    /// registered (API contract 3, <c>RegisterSearchScope</c>), in registration order. Works without pages. Main thread.
    /// </summary>
    public static List<(string Code, string Label)> SearchScopes()
    {
        var list = new List<(string Code, string Label)>();
        foreach (HandbookSearchScope scope in HandbookSearchScopes.Ordered)
        {
            list.Add((HandbookSearchScopes.Code(scope), Lang.Get(HandbookSearchScopes.LangKey(scope))));
        }
        foreach ((string code, string label) in HandbookExtensions.ScopeList())
        {
            list.Add((code, CustomLabel(label, code)));
        }
        return list;
    }

    /// <summary>A registered label: <c>"@langkey"</c> translated, in English where the language has no text (<see cref="HandbookCustomCodes.Label"/>), blank: the code.</summary>
    public static string CustomLabel(string? raw, string code)
        => HandbookCustomCodes.Label(raw, key => Lang.GetIfExists(key), code);

    /// <summary>The label of the mod category of <paramref name="modId"/>: <c>"Mod: {name}"</c> (name: <see cref="ModName"/>, else the id).</summary>
    public string ModCategoryLabel(string modId) => ModLabel(ModName(modId) is { Length: > 0 } name ? name : modId);

    /// <summary>The installed mod's display name (<c>ModInfo.Name</c>), or null when the mod is not loaded or has none.</summary>
    public string? ModName(string modId)
    {
        try
        {
            return capi.ModLoader.GetMod(modId)?.Info?.Name is { } name && !string.IsNullOrWhiteSpace(name) ? name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ModLabel(string name) => Lang.Get(HandbookModCategories.LabelLangKey, name);

    /// <summary>The localized name of a creative tab code (vanilla <c>tabname-{code}</c>; in English where the language has none), else the code.</summary>
    public static string TabName(string code)
    {
        string key = HandbookItemCategories.TabNameLangPrefix + code;
        return Lang.GetIfExists(key) ?? code;
    }

    /// <summary>The hits whose page exists now (at most <paramref name="limit"/>) and how many there are.</summary>
    private (List<GuiHandbookPage> Pages, int Total) Listable(HandbookResults results, int limit)
    {
        var list = new List<GuiHandbookPage>(Math.Min(results.Hits.Count, Math.Min(limit, 4096)));
        int total = 0;
        foreach (HandbookHit hit in results.Hits)
        {
            if (Pages.Get(hit.Key) is { } page)
            {
                total++;
                if (list.Count < limit)
                {
                    list.Add(page);
                }
            }
        }
        return (list, total);
    }

    /// <summary>The status line kind now.</summary>
    public HandbookBuildStatusKind StatusKind => HandbookBuildStatus.Kind(Indexer.Status, Builder.Plan);

    /// <summary>The localized status line now.</summary>
    public string StatusLine
    {
        get
        {
            HandbookSearchStatus status = Indexer.Status;
            return HandbookText.Status(HandbookBuildStatus.Kind(status, Builder.Plan), Builder.Plan, status);
        }
    }

    /// <summary>The handbook stacks (vanilla's <c>handbookallstacks</c>), empty before they exist.</summary>
    public ItemStack[] AllStacks => VanillaHandbook.AllStacks(capi) ?? Array.Empty<ItemStack>();

    // ---------- window ----------

    /// <summary>The plain window (created now if needed).</summary>
    public PlainHandbookDialog EnsureDialog() => Dialog ??= new PlainHandbookDialog(capi, this);

    // ---------- frame ----------

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (disposed)
        {
            return;
        }
        if (store?.TakeLoaded() is { } load)
        {
            bool applied = false;
            try
            {
                applied = Builder.ApplyStore(load);
            }
            catch (Exception ex)
            {
                Builder.StoreMissed();
                logger.Warning("[EvenBetterHandbook] applying the handbook cache failed; the build goes on without it: {0}", ex);
            }
            if (timingCachePending)
            {
                timingCachePending = false;
                if (!applied)
                {
                    // Names or recipe ingredients of an unfinished build may be there without a page to show.
                    HandbookLoadTimings.SetCache(load.GoesOn ? HandbookLoadTimings.CacheResumed : HandbookLoadTimings.CacheCold);
                }
            }
        }
        else if (store is not null && Builder.StorePending && store.LoadMissed(Builder.Plan.BuildId))
        {
            // The load failed (logged): the item pages need not wait for it.
            Builder.StoreMissed();
        }
        // The page index first: it needs a second or so of the main thread in all, the build minutes, and pages opened meanwhile are slow
        // without it.
        string? busy = Builder.BusyWith;
        if (PageIndex?.Step(frameBudgetTicks, quiet: busy is null) != true)
        {
            Builder.Step();
        }
        NoteIndexWait(busy);
        if (HandbookLoadTimings.Waiting)
        {
            ReportLoadTimings();
        }
        long now = capi.ElapsedMilliseconds;
        HandbookEvents.PollSearch(now);
        if (now - lastChangeCheckMs >= ChangeIntervalMs)
        {
            lastChangeCheckMs = now;
            CheckChanged();
            MaybeWriteCache();
            MaybeSaveProgress(now, force: false);
            MaybeWriteHeals(now, force: false);
            MaybeSyncStandIn(now);
        }
        if (Pages.RetiredCount > 0 && now - lastFlushMs >= FlushIntervalMs)
        {
            lastFlushMs = now;
            FlushRetired();
        }
    }

    /// <summary>
    /// Says once per session when the page index still cannot ask its questions after <see cref="IndexWaitNoteMs"/>: the wait has no limit, and
    /// a cache load that hangs would keep it from ever being ready. <paramref name="busy"/>: <see cref="HandbookBuilder.BusyWith"/>.
    /// </summary>
    private void NoteIndexWait(string? busy)
    {
        if (busy is null || PageIndex?.HasQuestions != true)
        {
            indexWaitsSinceMs = null;
            return;
        }
        long now = capi.ElapsedMilliseconds;
        indexWaitsSinceMs ??= now;
        if (now - indexWaitsSinceMs >= IndexWaitNoteMs && once.First("page-index-waits"))
        {
            logger.Notification("Page index: Still waiting after {0} s, for {1}; until then pages are built from the full lists: they are right, but open slower (this is not an error).",
                IndexWaitNoteMs / 1000, busy);
        }
    }

    /// <summary>
    /// Load timings (config <c>LogLoadTimings</c>, only while they wait for the pages): the cache state once its load ended without a
    /// cache, and <c>ready</c> once the build finished and its full text is searchable (the indexer caught up; the component index may
    /// still follow) or <c>incomplete</c> when it was settled after a failure. Main thread, every frame until then. Never throws.
    /// </summary>
    private void ReportLoadTimings()
    {
        try
        {
            if (timingCachePending && store is not null && !Builder.StorePending && Builder.StoreLoad is null)
            {
                // The first build's cache load ended without a result (failed or timed out).
                timingCachePending = false;
                HandbookLoadTimings.SetCache(HandbookLoadTimings.CacheCold);
            }
            HandbookBuildPlan plan = Builder.Plan;
            if (plan.Stage != HandbookBuildStage.Done)
            {
                // The status snapshot allocates: read only once the build finished (a failed index still lets the build finish).
                return;
            }
            HandbookBuildStatusKind kind = StatusKind;
            if (kind is HandbookBuildStatusKind.Ready or HandbookBuildStatusKind.Components)
            {
                HandbookLoadTimings.Ready(plan.Builds, Builder.SinceBuildStartMs, Pages.Count);
            }
            else if (kind is HandbookBuildStatusKind.Incomplete or HandbookBuildStatusKind.Failed)
            {
                HandbookLoadTimings.Incomplete(plan.Builds, Builder.SinceBuildStartMs, Pages.Count);
            }
        }
        catch (Exception ex)
        {
            HandbookLoadTimings.Failed(ex);
        }
    }

    private void CheckChanged()
    {
        try
        {
            HandbookSearchStatus status = Indexer.Status;
            HandbookBuildPlan plan = Builder.Plan;
            HandbookBuildStatusKind kind = HandbookBuildStatus.Kind(status, plan);
            var current = (Builder.Revision, Pages.Revision, status.IndexedCount, status.Phase, status.PendingWork == 0, kind);
            if (current != seen)
            {
                seen = current;
                Revision++;
                runtime.NotifyChanged(); // also moves the status revision
            }
            // The public API's Ready event: once per build, when its status first reads complete (ready or incomplete).
            if (HandbookBuildStatus.IsComplete(kind) && plan.Stage == HandbookBuildStage.Done && plan.BuildId != readyRaisedForBuild)
            {
                readyRaisedForBuild = plan.BuildId;
                if (PageOpenTimings.Active)
                {
                    PageOpenTimings.Cover(Pages.AllPages());
                }
                HandbookEvents.RaiseReady();
            }
            // What the status line shows (HandbookText.Status) without a content change, e.g. the component scan's progress: only the
            // status revision moves, so windows refresh their status line without re-filtering.
            var statusNow = (kind, plan.Stage, plan.Done, plan.Total, plan.ComponentsDone, plan.ComponentsTotal, status.IndexedCount);
            if (statusNow != statusSeen)
            {
                statusSeen = statusNow;
                runtime.NotifyStatusChanged();
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] change check failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Mirrors the page list into the compat stand-in's vanilla fields (<see cref="HandbookRuntime.SyncStandIn"/>) when the pages changed:
    /// at once when the build stopped or started running, else at most every <see cref="StandInSyncIntervalMs"/> ms while it runs
    /// (stubs are swapped for item pages thousands of times per build).
    /// </summary>
    private void MaybeSyncStandIn(long now)
    {
        if (standInSync.ShouldSync(Pages.Revision, Builder.Plan.IsBuilding, now))
        {
            runtime.SyncStandIn();
        }
    }

    private const long StandInSyncIntervalMs = 2000;
    private readonly HandbookSyncThrottle standInSync = new(StandInSyncIntervalMs);

    /// <summary>
    /// Once per build that reached "ready" (finished, not settled after a failure, the index caught up): writes the changed shards of the
    /// handbook cache from a snapshot of the index (background; <see cref="HandbookShardStore.BeginWrite"/>), once the build's cache load
    /// is there (it may still be running: then later). A build without a cache load (it failed) writes nothing; an incomplete or failed
    /// build keeps the previous cache.
    /// </summary>
    private void MaybeWriteCache()
    {
        HandbookBuildPlan plan = Builder.Plan;
        if (store is null || plan.Stage != HandbookBuildStage.Done || plan.Incomplete || plan.BuildId == cacheWrittenForBuild)
        {
            return;
        }
        try
        {
            if (StatusKind != HandbookBuildStatusKind.Ready)
            {
                return;
            }
            if (Builder.StoreLoad is not { } load)
            {
                if (store.IsLoading)
                {
                    return;
                }
                cacheWrittenForBuild = plan.BuildId;
                logger.VerboseDebug("[EvenBetterHandbook] build {0} has no handbook cache load; the cache is not written.", plan.Builds);
                return;
            }
            cacheWrittenForBuild = plan.BuildId;
            store.BeginWrite(load, Builder.WriteSnapshot(Indexer.Index.GetEntries()));
            Builder.ReleaseStoreLoad();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] writing the handbook cache could not start: {0}", ex.Message);
        }
    }

    /// <summary>How often what a running build finished is saved (ms): so much of it is built again when the game is killed. After a save that
    /// failed twice as long, up to 16 times.</summary>
    private const long ProgressSaveIntervalMs = 10_000;

    private long progressSavedMs;

    /// <summary>
    /// Hands the item pages and names the running build finished since the last time to the handbook cache (background,
    /// <see cref="HandbookShardStore.BeginSavePages"/>), so that the next load goes on from them when this build does not reach its end:
    /// every <see cref="ProgressSaveIntervalMs"/> unless the last save still runs, or with <paramref name="force"/> (the world is left, a
    /// rebuild starts) at once. The list changes hands, nothing is copied or written here; what a save could not write comes back and goes with
    /// the next one. Without the cache load there are no fingerprints to save under: what is finished waits for it. The recipe worker saves
    /// its own part. Main thread. Never throws.
    /// </summary>
    private void MaybeSaveProgress(long now, bool force)
    {
        while (store?.TryTakeNotSaved(out long build, out IReadOnlyList<HandbookUnsavedPage> notSaved) == true)
        {
            Builder.KeepAgain(build, notSaved);
        }
        if (store is null || !Builder.HasUnsaved || Builder.StoreLoad is not { } load
            || (!force && (now - progressSavedMs < ProgressSaveIntervalMs << Math.Min(store.FailedSaves, 4) || store.IsSaving)))
        {
            return;
        }
        progressSavedMs = now;
        store.BeginSavePages(load, Builder.TakeUnsaved());
    }

    /// <summary>How long after the last heal on open the pending heals are written to the cache (ms): opening pages in a row is one write.</summary>
    private const long HealWriteDelayMs = 30_000;

    /// <summary>
    /// Writes the heals on open found so far (<see cref="HandbookBuilder.TakeHeals"/>) into the handbook cache (background,
    /// <see cref="HandbookShardStore.BeginHeal"/>): with <paramref name="force"/> (a rebuild starts, the session ends) at once, else once
    /// the build's own cache write was queued and <see cref="HealWriteDelayMs"/> passed since the last heal. Main thread. Never throws.
    /// </summary>
    private void MaybeWriteHeals(long now, bool force)
    {
        if (store is null || !Builder.HasPendingHeals)
        {
            return;
        }
        if (!force && (cacheWrittenForBuild != Builder.Plan.BuildId || now - Builder.LastHealMs < HealWriteDelayMs))
        {
            return;
        }
        try
        {
            if (Builder.TakeHeals() is { } batch)
            {
                store.BeginHeal(batch.Directory, batch.ContextHash, batch.Heals);
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] writing healed page texts to the handbook cache could not start: {0}", ex.Message);
        }
    }

    /// <summary>Disposes retired pages nothing shows: never while a skin presenter is open (it does not say what it shows).</summary>
    private void FlushRetired()
    {
        try
        {
            if (runtime.PresenterIsOpen())
            {
                return;
            }
            if (Dialog is { } dialog && dialog.IsOpened())
            {
                Pages.FlushRetired(dialog.Shows);
            }
            else
            {
                Pages.FlushRetired(null);
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] disposing retired pages failed: {0}", ex.Message);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            if (rendererRegistered)
            {
                rendererRegistered = false;
                capi.Event.UnregisterRenderer(this, EnumRenderStage.Before);
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] session cleanup: {0}", ex.Message);
        }
        try
        {
            if (Dialog is { } dialog)
            {
                if (dialog.IsOpened())
                {
                    dialog.TryClose();
                }
                dialog.Dispose();
                Dialog = null;
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] dialog cleanup: {0}", ex.Message);
        }
        store?.CancelLoad();
        PageIndex?.Dispose();
        // Heals on open not written yet go now (background; the healed pages are gone with the session).
        MaybeWriteHeals(capi.ElapsedMilliseconds, force: true);
        MaybeSaveProgress(capi.ElapsedMilliseconds, force: true);
        if (Builder.HealChecks > 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] heal on open this session: {0} item pages made from the handbook cache checked when opened, {1} texts healed.",
                Builder.HealChecks, Builder.HealCount);
        }
        Builder.Dispose();
        RandomPiePatch.Forget();
        // The plain window is closed above; the runtime closes an open presenter first and disposes the pages once nothing shows them.
        try
        {
            runtime.ReleasePages(Pages);
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] page cleanup: {0}", ex.Message);
            Pages.Dispose();
        }
        // Non-blocking: the writer thread is stopped and the index disposed on a background task.
        Indexer.Dispose();
    }
}
