using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Makes vanilla item pages (<see cref="GuiHandbookItemStackPage"/>) without running their constructor (DES-0002 P3): an unchanged page
/// (its stack's fingerprint matches the cached entry) gets its search texts from the handbook cache instead of the constructor's item
/// description (<c>ItemStack.GetDescription</c>, the slow part of the build). The page is a genuine <see cref="GuiHandbookItemStackPage"/>
/// (<see cref="RuntimeHelpers.GetUninitializedObject"/>) with every field the 1.22.7 constructor sets set the same way:
/// <list type="bullet">
/// <item><c>Stack</c>, <c>unspoilableInventory</c> (<c>new CreativeInventoryTab(1, "not-used", null)</c>), <c>dummySlot</c>
/// (<c>new DummySlot(stack, unspoilableInventory)</c>), as the constructor does;</item>
/// <item><c>TextCacheTitle</c> / <c>TextCacheAll</c>: the cached entry's <c>Title</c> / <c>Body</c>. The builder indexes an item page's
/// <c>GetPageText()</c>, which returns exactly these two fields, so the cached values are the constructor's strings as they were when
/// the page was indexed (stored as UTF-8 that round-trips exactly; the builder never stores a fingerprint for a page whose texts another
/// mod changed after construction, so such a page is never made here);</item>
/// <item><c>isDuplicate</c> (private, <see cref="AccessTools.FieldRefAccess{T, F}(string)"/>) and <c>searchWeightOffset</c>: the
/// constructor's own expressions over <c>Collectible.Attributes</c>, read through a field reference: Attribute Rendering Library
/// transpiles methods that load <c>CollectibleObject.Attributes</c>, but never the vanilla constructor, so the factory must not load it
/// in its own IL either;</item>
/// <item><c>Visible</c> = true (the base class's property initializer does not run); <c>PageNumber</c> stays 0 as after the
/// constructor; <c>Texture</c> and <c>scissorBounds</c> stay null (made when the list entry is first drawn).</item>
/// </list>
/// Not done: the constructor's description may add a <c>transitionstate</c> attribute to the stack; that happens when the page is first
/// composed instead (the page code ignores it).
/// <para>
/// Guards (<see cref="HandbookPageReuseGuard"/>), evaluated once per session on first use (<see cref="Available"/>, main thread); when one
/// fails, every item page is built by the constructor and one Notification says why: the config (<c>UseIndexCache</c>,
/// <c>ReuseUnchangedPages</c>), the constructor <c>(ICoreClientAPI, ItemStack)</c> exists, the two page classes declare exactly the
/// known instance fields (<see cref="HandbookPageShape"/>: a new field would stay unset), and no Harmony patch of any owner is on the
/// constructor (it would be skipped). The vanilla methods the skipped constructor calls (<c>ItemStack.GetName</c> /
/// <c>GetDescription</c> and the collectible description surface beneath them) are not skipped in effect: the cached text is their
/// output, and their foreign patch owners are part of the cache context (<c>HandbookFingerprinter.ContextKey</c>, logged there), so a
/// change there rebuilds every page.
/// </para>
/// </summary>
internal sealed class ItemStackPageFactory
{
    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookConfig config;
    private bool evaluated;
    private string? blocker;
    private AccessTools.FieldRef<GuiHandbookItemStackPage, bool>? isDuplicateRef;
    private AccessTools.FieldRef<CollectibleObject, JsonObject>? attributesRef;

    public ItemStackPageFactory(ICoreClientAPI capi, ILogger logger, HandbookConfig config)
    {
        this.capi = capi;
        this.logger = logger;
        this.config = config;
    }

    /// <summary>
    /// Whether pages may be made without the constructor this session: the guards are evaluated on the first call (main thread; a failed
    /// guard is logged once, as a Notification) and the answer kept for the session. Never throws (a failure counts as "no").
    /// </summary>
    public bool Available
    {
        get
        {
            if (!evaluated)
            {
                evaluated = true;
                Evaluate();
            }
            return blocker is null && isDuplicateRef is not null && attributesRef is not null;
        }
    }

    private void Evaluate()
    {
        try
        {
            ConstructorInfo? constructor = AccessTools.DeclaredConstructor(typeof(GuiHandbookItemStackPage),
                new[] { typeof(ICoreClientAPI), typeof(ItemStack) });
            var owners = new List<string>();
            if (constructor is not null && Harmony.GetPatchInfo(constructor) is { } info)
            {
                var mods = new HandbookModOwners(capi);
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                {
                    owners.Add(mods.Describe(patch.PatchMethod) + " [" + (patch.owner ?? "?") + "]");
                }
            }
            blocker = HandbookPageReuseGuard.Blocker(config.UseIndexCache, config.ReuseUnchangedPages, constructor is not null,
                HandbookPageShape.Difference(HandbookPageShape.ItemStackPageFields, DeclaredFields(typeof(GuiHandbookItemStackPage))),
                HandbookPageShape.Difference(HandbookPageShape.PageFields, DeclaredFields(typeof(GuiHandbookPage))),
                owners);
            if (blocker is null)
            {
                isDuplicateRef = AccessTools.FieldRefAccess<GuiHandbookItemStackPage, bool>("isDuplicate");
                attributesRef = AccessTools.FieldRefAccess<CollectibleObject, JsonObject>(nameof(CollectibleObject.Attributes));
            }
        }
        catch (Exception ex)
        {
            blocker = "checking the page classes failed (" + ex.Message + ")";
        }
        if (blocker is not null)
        {
            isDuplicateRef = null;
            attributesRef = null;
            logger.Notification("[EvenBetterHandbook] unchanged item pages are built by vanilla's item page constructor this session, not taken from the handbook cache: {0}.",
                blocker);
        }
        else
        {
            logger.VerboseDebug("[EvenBetterHandbook] unchanged item pages are made from the handbook cache without vanilla's item page constructor (page classes checked).");
        }
    }

    /// <summary>The descriptors (<see cref="HandbookPageShape.Describe"/>) of <paramref name="type"/>'s declared instance fields.</summary>
    private static IEnumerable<string> DeclaredFields(Type type)
        => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(f => HandbookPageShape.Describe(f.Name, f.FieldType.FullName));

    /// <summary>
    /// A <see cref="GuiHandbookItemStackPage"/> for <paramref name="stack"/> with the search texts <paramref name="title"/> /
    /// <paramref name="body"/> (the cached entry's), without the constructor. Only after <see cref="Available"/> said yes; any thread
    /// (the constructor ran on the item page worker as well). Throws what the inventory / slot constructors or the attribute reads throw.
    /// </summary>
    public GuiHandbookItemStackPage Create(ItemStack stack, string title, string body)
    {
        ArgumentNullException.ThrowIfNull(stack);
        AccessTools.FieldRef<GuiHandbookItemStackPage, bool> isDuplicateField = isDuplicateRef
            ?? throw new InvalidOperationException("the item page factory is not available");
        AccessTools.FieldRef<CollectibleObject, JsonObject> attributesField = attributesRef
            ?? throw new InvalidOperationException("the item page factory is not available");
        var page = (GuiHandbookItemStackPage)RuntimeHelpers.GetUninitializedObject(typeof(GuiHandbookItemStackPage));
        page.Visible = true;
        page.Stack = stack;
        page.unspoilableInventory = new CreativeInventoryTab(1, "not-used", null);
        page.dummySlot = new DummySlot(stack, page.unspoilableInventory);
        page.TextCacheTitle = title;
        page.TextCacheAll = body;
        // The constructor's expressions, verbatim (attributes read through the field reference, see the class summary).
        JsonObject attributes = attributesField(stack.Collectible);
        isDuplicateField(page) = attributes != null && attributes["handbook"]?["isDuplicate"].AsBool() == true;
        page.searchWeightOffset = (attributes?["handbook"]?["searchWeightOffset"].AsFloat()).GetValueOrDefault();
        return page;
    }
}
