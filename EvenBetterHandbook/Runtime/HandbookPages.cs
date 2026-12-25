using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// EvenBetterHandbook's page list (what vanilla's <c>GuiDialogHandbook.allHandbookPages</c> was) and page code lookup. Main thread.
/// <list type="bullet">
/// <item>Order like vanilla: the custom pages (text pages + <c>OnInitCustomPages</c>), then the async part: meal and pie recipe pages,
/// then one item page per handbook stack (a <see cref="StackStubPage"/> until the real page arrives). After the foreign pass the async
/// part is whatever the other mods' patches made of it (<see cref="ApplyForeign"/>).</item>
/// <item>Lookup by page code: for a code several pages share, the one later in the list wins (vanilla's <c>pageNumberByPageCode</c>).</item>
/// <item>Ownership: like vanilla's dialog, the list owns every page in it (vanilla disposed them all with the dialog). A page that
/// leaves the list (a stub replaced by its real page, a rebuild, a page a foreign patch dropped) may still be drawn by an open list,
/// so it is only queued and disposed once nothing shows it (<see cref="FlushRetired"/>); all page types rebuild their textures lazily,
/// so a late draw is harmless. Pages still in the list are disposed when the session ends.</item>
/// </list>
/// </summary>
internal sealed class HandbookPages : IDisposable
{
    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly List<GuiHandbookPage> custom = new();
    private readonly List<GuiHandbookPage> recipes = new();
    private GuiHandbookPage?[] slots = Array.Empty<GuiHandbookPage?>();
    private List<GuiHandbookPage>? foreignAsync;
    private readonly Dictionary<string, (GuiHandbookPage Page, int Order)> byCode = new(StringComparer.Ordinal);
    private readonly HashSet<GuiHandbookPage> owned = new(ReferenceEqualityComparer.Instance);
    private readonly HandbookDeferredDisposals<GuiHandbookPage> retired = new();
    private int disposeFailures;

    public HandbookPages(ICoreClientAPI capi, ILogger logger)
    {
        this.capi = capi;
        this.logger = logger;
        Domains = new HandbookPageDomains(capi, logger);
    }

    public ICoreClientAPI Api => capi;

    /// <summary>Called before an item page is handed out to be composed (<see cref="Materialize"/>); must not throw.</summary>
    public Action? BeforeItemPage { get; set; }

    /// <summary>The asset domain (mod) of each page, for <see cref="EvenBetterHandbook.Search.HandbookEntry.Domain"/>.</summary>
    public HandbookPageDomains Domains { get; }

    /// <summary>The category codes of the custom pages, in page order (tabs; "stack" is always added).</summary>
    public IReadOnlyList<string?> CustomCategories { get; private set; } = Array.Empty<string?>();

    /// <summary>Increments whenever pages are added, replaced or removed.</summary>
    public int Revision { get; private set; }

    /// <summary>Pages waiting for disposal.</summary>
    public int RetiredCount => retired.Count;

    /// <summary>Number of registered page codes.</summary>
    public int Count => byCode.Count;

    // ---------- build ----------

    /// <summary>
    /// A new build: the list becomes <paramref name="customPages"/> plus an empty slot per stack of <paramref name="stackCount"/>.
    /// Every page of the previous build that is not among the new custom pages is retired.
    /// </summary>
    public void BeginBuild(IReadOnlyList<GuiHandbookPage> customPages, int stackCount)
    {
        var keep = new HashSet<GuiHandbookPage>(ReferenceEqualityComparer.Instance);
        foreach (GuiHandbookPage page in customPages)
        {
            if (page is not null)
            {
                keep.Add(page);
            }
        }
        foreach (GuiHandbookPage page in new List<GuiHandbookPage>(owned))
        {
            if (!keep.Contains(page))
            {
                Retire(page);
            }
        }
        custom.Clear();
        recipes.Clear();
        foreignAsync = null;
        slots = new GuiHandbookPage?[Math.Max(0, stackCount)];
        byCode.Clear();
        var categories = new List<string?>(customPages.Count);
        for (int i = 0; i < customPages.Count; i++)
        {
            GuiHandbookPage page = customPages[i];
            if (page is null)
            {
                continue;
            }
            custom.Add(page);
            Own(page);
            categories.Add(Safe(() => page.CategoryCode));
            Register(page, HandbookOrder.Custom(custom.Count - 1));
        }
        CustomCategories = categories;
        Revision++;
    }

    /// <summary>The custom pages of the current build, in order.</summary>
    public IReadOnlyList<GuiHandbookPage> CustomPages => custom;

    /// <summary>Registers the stub of stack <paramref name="index"/> (titles pass); a real page already in the slot stays.</summary>
    public GuiHandbookPage? AddStub(int index, ItemStack stack)
    {
        if ((uint)index >= (uint)slots.Length)
        {
            return null;
        }
        if (slots[index] is { } existing)
        {
            return existing;
        }
        var stub = new StackStubPage(this, index, stack, VanillaHandbook.PageCodeForStack(stack), logger);
        slots[index] = stub;
        Own(stub);
        Register(stub, HandbookOrder.Stack(index));
        Revision++;
        return stub;
    }

    /// <summary>
    /// Registers the stub of stack <paramref name="index"/> (titles pass) from what the handbook cache knows of its page, valid while the
    /// stack's fingerprint is unchanged (DES-0003 step 3): its page code, duplicate flag, search weight offset and search title, so neither
    /// vanilla's page code nor the stack's name is computed. Its entry is the same name-only entry as <see cref="AddStub"/>'s. A page
    /// already in the slot stays (returned).
    /// </summary>
    public GuiHandbookPage? AddSeededStub(int index, ItemStack stack, string pageCode, bool isDuplicate, float searchWeightOffset, string title)
    {
        if ((uint)index >= (uint)slots.Length)
        {
            return null;
        }
        if (slots[index] is { } existing)
        {
            return existing;
        }
        var stub = new StackStubPage(this, index, stack, pageCode, logger, isDuplicate, searchWeightOffset, fromCache: false, title);
        slots[index] = stub;
        Own(stub);
        Register(stub, HandbookOrder.Stack(index));
        Revision++;
        return stub;
    }

    /// <summary>
    /// The index cache has the page <paramref name="pageCode"/> of stack <paramref name="index"/>: registers a cheap stub for it
    /// (<see cref="StackStubPage.FromCache"/>) when the slot is still empty. Returns the stub in the slot (new or the titles pass's), or
    /// null when the slot holds a real page already (its live entry beats the cached one) or the index is out of range.
    /// </summary>
    public StackStubPage? AddCachedStub(int index, ItemStack stack, string pageCode, bool isDuplicate, float searchWeightOffset)
    {
        if ((uint)index >= (uint)slots.Length || foreignAsync is not null)
        {
            return null;
        }
        if (slots[index] is { } existing)
        {
            return existing as StackStubPage;
        }
        var stub = new StackStubPage(this, index, stack, pageCode, logger, isDuplicate, searchWeightOffset, fromCache: true);
        slots[index] = stub;
        Own(stub);
        Register(stub, HandbookOrder.Stack(index));
        Revision++;
        return stub;
    }

    /// <summary>Adds a recipe page (meal / pie) at the end of the recipe pages. Returns its order.</summary>
    public int AddRecipe(GuiHandbookPage page)
    {
        recipes.Add(page);
        Own(page);
        int order = HandbookOrder.Recipe(recipes.Count - 1);
        Register(page, order);
        Revision++;
        return order;
    }

    /// <summary>
    /// The worker built the real page of stack <paramref name="index"/>. Returns the page that is in the slot now: normally
    /// <paramref name="page"/> (the stub is retired); when the slot already holds a real page (built on demand when someone opened it),
    /// that one stays and <paramref name="page"/> (never shown) is disposed.
    /// </summary>
    public GuiHandbookPage SetItemPage(int index, GuiHandbookPage page)
    {
        if ((uint)index >= (uint)slots.Length)
        {
            SafeDispose(page);
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        GuiHandbookPage? current = slots[index];
        if (current is not null && current is not StackStubPage)
        {
            SafeDispose(page);
            return current;
        }
        Replace(current, page, index);
        return page;
    }

    /// <summary>
    /// The page for <paramref name="code"/> ready to compose: a stub is replaced by its real item page, built now (main thread; vanilla's
    /// item page constructor). Null when the code is unknown. Throws what the page constructor throws.
    /// </summary>
    public GuiHandbookPage? Materialize(string code)
    {
        if (string.IsNullOrEmpty(code) || !byCode.TryGetValue(code, out var entry))
        {
            return null;
        }
        if (entry.Page is StackStubPage or GuiHandbookItemStackPage)
        {
            BeforeItemPage?.Invoke();
        }
        if (entry.Page is not StackStubPage stub)
        {
            return entry.Page;
        }
        var real = new GuiHandbookItemStackPage(capi, stub.Stack) { Visible = true };
        Replace(stub, real, stub.Index);
        return real;
    }

    private void Replace(GuiHandbookPage? old, GuiHandbookPage page, int index)
    {
        slots[index] = page;
        if (foreignAsync is not null && old is not null)
        {
            int at = foreignAsync.IndexOf(old);
            if (at >= 0)
            {
                foreignAsync[at] = page;
            }
        }
        Own(page);
        int order = old is not null && byCode.TryGetValue(old.PageCode, out var reg) && ReferenceEquals(reg.Page, old)
            ? reg.Order
            : HandbookOrder.Stack(index);
        if (old is not null)
        {
            Retire(old);
        }
        Register(page, order, force: true);
        Revision++;
    }

    /// <summary>The async part of the list (what vanilla's <c>onCreatePagesAsync</c> returned): recipe pages, then the item pages.</summary>
    public List<GuiHandbookPage> AsyncPages()
    {
        if (foreignAsync is not null)
        {
            return new List<GuiHandbookPage>(foreignAsync);
        }
        var list = new List<GuiHandbookPage>(recipes.Count + slots.Length);
        list.AddRange(recipes);
        foreach (GuiHandbookPage? page in slots)
        {
            if (page is not null)
            {
                list.Add(page);
            }
        }
        return list;
    }

    /// <summary>The whole list in vanilla's order: custom pages, then <see cref="AsyncPages"/>.</summary>
    public List<GuiHandbookPage> AllPages()
    {
        List<GuiHandbookPage> async = AsyncPages();
        var list = new List<GuiHandbookPage>(custom.Count + async.Count);
        list.AddRange(custom);
        list.AddRange(async);
        return list;
    }

    /// <summary>
    /// The foreign pass turned the async part into <paramref name="result"/>: it becomes the async part (a stub in it whose real page
    /// was built meanwhile is swapped for that page), dropped pages are retired, new pages are owned, and the code lookup is rebuilt in
    /// the new order (list position = order).
    /// </summary>
    public void ApplyForeign(IReadOnlyList<GuiHandbookPage?> result, IReadOnlyList<GuiHandbookPage> removed)
    {
        var list = new List<GuiHandbookPage>(result.Count);
        foreach (GuiHandbookPage? page in result)
        {
            if (page is null)
            {
                continue;
            }
            // A stub replaced by its real page while the pass ran (opened on demand, or the worker's page): use the real page.
            if (page is StackStubPage stub && !owned.Contains(stub) && (uint)stub.Index < (uint)slots.Length
                && slots[stub.Index] is { } now && now is not StackStubPage)
            {
                list.Add(now);
                continue;
            }
            list.Add(page);
        }
        foreignAsync = list;
        foreach (GuiHandbookPage page in list)
        {
            Own(page);
        }
        var kept = new HashSet<GuiHandbookPage>(list, ReferenceEqualityComparer.Instance);
        foreach (GuiHandbookPage page in removed)
        {
            if (page is not null && !kept.Contains(page))
            {
                Retire(page);
            }
        }
        RebuildLookup();
        Revision++;
    }

    private void RebuildLookup()
    {
        byCode.Clear();
        List<GuiHandbookPage> all = AllPages();
        for (int i = 0; i < all.Count; i++)
        {
            Register(all[i], i);
        }
    }

    // ---------- lookup ----------

    /// <summary>Whether a page is registered for <paramref name="code"/>.</summary>
    public bool Knows(string code) => !string.IsNullOrEmpty(code) && byCode.ContainsKey(code);

    /// <summary>The registered page for <paramref name="code"/> (possibly a stub), or null.</summary>
    public GuiHandbookPage? Get(string code)
        => !string.IsNullOrEmpty(code) && byCode.TryGetValue(code, out var entry) ? entry.Page : null;

    /// <summary>
    /// The order <paramref name="page"/> is registered (and indexed) with, or null when it is not the page registered for its code (a
    /// page that lost its code to a later one, or one not in the list).
    /// </summary>
    public int? OrderOf(GuiHandbookPage page)
    {
        string? code = Safe(() => page.PageCode);
        return !string.IsNullOrEmpty(code) && byCode.TryGetValue(code, out var entry) && ReferenceEquals(entry.Page, page) ? entry.Order : null;
    }

    /// <summary>
    /// Reads the custom pages' categories again (a dynamic page changed its <c>CategoryCode</c>; the tabs follow). Revision moves when
    /// they changed.
    /// </summary>
    public void RefreshCustomCategories()
    {
        var categories = new List<string?>(custom.Count);
        foreach (GuiHandbookPage page in custom)
        {
            categories.Add(Safe(() => page.CategoryCode));
        }
        bool same = categories.Count == CustomCategories.Count;
        for (int i = 0; same && i < categories.Count; i++)
        {
            same = string.Equals(categories[i], CustomCategories[i], StringComparison.Ordinal);
        }
        if (!same)
        {
            CustomCategories = categories;
            Revision++;
        }
    }

    // ---------- ownership ----------

    private void Own(GuiHandbookPage page)
    {
        if (owned.Add(page))
        {
            retired.Revive(page);
        }
    }

    private void Retire(GuiHandbookPage page)
    {
        if (owned.Remove(page))
        {
            retired.Retire(page);
        }
    }

    private void Register(GuiHandbookPage page, int order, bool force = false)
    {
        string? code = Safe(() => page.PageCode);
        if (string.IsNullOrEmpty(code))
        {
            return;
        }
        if (force || !byCode.TryGetValue(code, out var existing) || order >= existing.Order)
        {
            byCode[code] = (page, order);
        }
    }

    /// <summary>
    /// Disposes the retired pages <paramref name="inUse"/> does not report (null: all of them). Call when nothing or only EvenBetterHandbook's
    /// own window (which says what it shows) displays pages.
    /// </summary>
    public void FlushRetired(System.Func<GuiHandbookPage, bool>? inUse)
    {
        if (retired.Count == 0)
        {
            return;
        }
        foreach (GuiHandbookPage page in retired.TakeUnused(inUse))
        {
            SafeDispose(page);
        }
    }

    // ---------- row textures ----------

    /// <summary>Per page type: whether its list row texture can be dropped safely (see <see cref="ResetRowTextures"/>).</summary>
    private static readonly Dictionary<Type, bool> RowResettable = new();

    /// <summary>
    /// Drops the list row textures of every page (listed or retired-but-maybe-shown), so the next draw makes them again with the current
    /// fonts and colours. Never calls <see cref="GuiHandbookPage.Dispose"/> (a tutorial page's Dispose drops its buttons): a stub drops
    /// its own texture; vanilla's item stack, text (and tutorial), meal recipe and command pages get their public <c>Texture</c> field
    /// disposed and cleared, which their <c>RenderListEntryTo</c> makes again when null. A page type whose <c>RenderListEntryTo</c> is not
    /// vanilla's own (another mod's subclass, a foreign page) is left alone: it may not make the texture again. Returns how many rows
    /// were reset. Main thread.
    /// </summary>
    public int ResetRowTextures()
    {
        var seen = new HashSet<GuiHandbookPage>(ReferenceEqualityComparer.Instance);
        int reset = 0;
        foreach (GuiHandbookPage page in AllPages())
        {
            if (seen.Add(page) && ResetRowTexture(page))
            {
                reset++;
            }
        }
        foreach (GuiHandbookPage page in retired.Snapshot())
        {
            if (seen.Add(page) && ResetRowTexture(page))
            {
                reset++;
            }
        }
        return reset;
    }

    private bool ResetRowTexture(GuiHandbookPage page)
    {
        try
        {
            if (page is StackStubPage stub)
            {
                stub.ResetRowTexture();
                return true;
            }
            if (!IsRowResettable(page.GetType()))
            {
                return false;
            }
            switch (page)
            {
                case GuiHandbookItemStackPage item:
                    item.Texture?.Dispose();
                    item.Texture = null!;
                    return true;
                case GuiHandbookTextPage text:
                    text.Texture?.Dispose();
                    text.Texture = null!;
                    return true;
                case GuiHandbookMealRecipePage meal:
                    meal.Texture?.Dispose();
                    meal.Texture = null;
                    return true;
                case GuiHandbookCommandPage command:
                    command.Texture?.Dispose();
                    command.Texture = null!;
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            if (disposeFailures++ == 0)
            {
                logger.Warning("[EvenBetterHandbook] resetting the list row of a handbook page ({0}) failed: {1}", page.GetType().FullName, ex.Message);
            }
            return false;
        }
    }

    /// <summary>Whether the type's list row drawing is vanilla's own (it makes the texture again when the field is null).</summary>
    private static bool IsRowResettable(Type type)
    {
        if (RowResettable.TryGetValue(type, out bool known))
        {
            return known;
        }
        bool resettable;
        try
        {
            System.Reflection.MethodInfo? draw = type.GetMethod(nameof(GuiHandbookPage.RenderListEntryTo),
                new[] { typeof(ICoreClientAPI), typeof(float), typeof(double), typeof(double), typeof(double), typeof(double) });
            resettable = draw?.DeclaringType is { } declaring && declaring.Assembly == typeof(GuiHandbookItemStackPage).Assembly;
        }
        catch (Exception)
        {
            resettable = false;
        }
        RowResettable[type] = resettable;
        return resettable;
    }

    private void SafeDispose(GuiHandbookPage page)
    {
        try
        {
            page.Dispose();
        }
        catch (Exception ex)
        {
            if (disposeFailures++ == 0)
            {
                logger.Warning("[EvenBetterHandbook] disposing a handbook page ({0}) failed: {1}", page.GetType().FullName, ex.Message);
            }
        }
    }

    private static string? Safe(System.Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        foreach (GuiHandbookPage page in owned)
        {
            SafeDispose(page);
        }
        owned.Clear();
        foreach (GuiHandbookPage page in retired.TakeAll())
        {
            SafeDispose(page);
        }
        custom.Clear();
        recipes.Clear();
        slots = Array.Empty<GuiHandbookPage?>();
        foreignAsync = null;
        byCode.Clear();
    }
}
