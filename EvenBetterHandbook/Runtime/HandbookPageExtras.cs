using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The values of a page that come from the public API's registrations and from data attributes, computed when the page is indexed
/// (<see cref="HandbookBuilder"/>'s entries, main thread, inside the build's frame budget), as one <see cref="HandbookEntryExtras"/>: the
/// search keywords (<see cref="HandbookEntry.Keywords"/>), the search exclusion (<see cref="HandbookEntry.ExcludedFromSearch"/>), the page
/// domain with its override (<see cref="HandbookEntry.Domain"/>), the custom categories (<see cref="HandbookEntry.CustomCategories"/>), the
/// custom scope texts (<see cref="HandbookEntry.ScopeTexts"/>) and the ranking boost (<see cref="HandbookEntry.Boost"/>). One per session
/// (owned by the builder); the collectible attribute reads are cached per build (<see cref="Reset"/>).
/// <para>
/// Sources, in order: the collectible attributes <c>handbook.searchKeywords</c> (string array, or one string) and
/// <c>handbook.excludeFromSearch</c> (bool) of the page's stack; Attribute Rendering Library's <c>IHandbookARL.ExcludeFromHandbookSearch</c>
/// (<see cref="AttributeRenderingLibraryCompat"/>); the keywords <c>AddSearchKeywords</c> gave the page code; every keyword provider
/// (<c>RegisterSearchKeywords</c>); every search exclusion (<c>RegisterSearchExclusion</c>; not asked once the page is excluded); the
/// domain: <c>SetPageDomain</c> for the page code, else the first page domain provider (<c>RegisterPageDomain</c>, registration order)
/// giving a non-null domain, else the resolved domain (<see cref="HandbookPageDomains.Of"/>); every custom category's membership test
/// (<c>RegisterCategory</c>); every custom scope's text (<c>RegisterSearchScope</c>); every ranking boost (<c>RegisterRankingBoost</c>,
/// summed and clamped by <see cref="HandbookRankingBoosts.Sum"/>). Every keyword may be a lang key (<c>"@key"</c>, see <see cref="HandbookKeywords.Resolve"/>). A consumer callback that throws is
/// logged once per mod and ignored (<see cref="HandbookExtensions.Guard{T}"/>).
/// </para>
/// </summary>
internal sealed class HandbookPageExtras
{
    /// <summary>The <c>attributes.handbook</c> key of the search keywords.</summary>
    public const string KeywordsAttribute = "searchKeywords";

    /// <summary>The <c>attributes.handbook</c> key of the search exclusion.</summary>
    public const string ExcludeAttribute = "excludeFromSearch";

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly HandbookPageDomains domains;
    private readonly Dictionary<CollectibleObject, (string[] Keywords, bool Excluded)> attributes = new(ReferenceEqualityComparer.Instance);
    private AttributeRenderingLibraryCompat? arl;
    private bool arlBound;

    public HandbookPageExtras(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once, HandbookPageDomains domains)
    {
        this.capi = capi;
        this.logger = logger;
        this.once = once;
        this.domains = domains;
    }

    /// <summary>A new build: attribute reads and ARL lookups are made again (assets may have been reloaded).</summary>
    public void Reset()
    {
        attributes.Clear();
        arl?.Reset();
    }

    /// <summary>
    /// The extras of <paramref name="page"/> (code <paramref name="pageCode"/>, showing <paramref name="stack"/> or none): keywords joined
    /// (<see cref="HandbookKeywords.Join"/>), exclusion, domain, custom categories, scope texts and boost. Main thread. Never throws for a
    /// consumer callback (contained); the domain resolution may throw for a broken page (the caller's entry fails then, as before).
    /// </summary>
    public HandbookEntryExtras For(GuiHandbookPage page, string pageCode, ItemStack? stack)
    {
        (string keywords, bool excluded) = SearchValues(page, pageCode, stack);
        return new HandbookEntryExtras(keywords, excluded, Domain(page, pageCode, stack), CustomCategories(page), ScopeTexts(page), Boost(page));
    }

    /// <summary>The domain of the page: <c>SetPageDomain</c>, else the first provider's non-null answer, else the resolved domain.</summary>
    private string Domain(GuiHandbookPage page, string pageCode, ItemStack? stack)
    {
        if (HandbookExtensions.DomainFor(pageCode) is { } fixedDomain)
        {
            return fixedDomain;
        }
        foreach (HandbookRegistration<System.Func<GuiHandbookPage, string?>> provider in HandbookExtensions.DomainProviders.Snapshot)
        {
            string? given = HandbookExtensions.Guard(provider.Owner, "page domain provider", () => provider.Value(page), null);
            if (HandbookDomainOverrides.Normalize(given) is { } domain)
            {
                return domain;
            }
        }
        return domains.Of(page, stack);
    }

    /// <summary>The codes of the custom categories containing the page, joined (<see cref="HandbookCustomCategories.Join"/>).</summary>
    private static string CustomCategories(GuiHandbookPage page)
    {
        IReadOnlyList<HandbookRegistration<HandbookExtensions.CustomCategory>> categories = HandbookExtensions.Categories.Snapshot;
        if (categories.Count == 0)
        {
            return "";
        }
        List<string>? codes = null;
        foreach (HandbookRegistration<HandbookExtensions.CustomCategory> category in categories)
        {
            if ((codes is null || !codes.Contains(category.Value.Code))
                && HandbookExtensions.Guard(category.Owner, "category " + category.Value.Code, () => category.Value.Contains(page), false))
            {
                (codes ??= new List<string>()).Add(category.Value.Code);
            }
        }
        return HandbookCustomCategories.Join(codes);
    }

    /// <summary>The page's text for every custom search scope (<see cref="HandbookScopeTexts.From"/>).</summary>
    private static HandbookScopeTexts ScopeTexts(GuiHandbookPage page)
    {
        IReadOnlyList<HandbookRegistration<HandbookExtensions.CustomScope>> scopes = HandbookExtensions.Scopes.Snapshot;
        if (scopes.Count == 0)
        {
            return HandbookScopeTexts.Empty;
        }
        List<(string?, string?)>? texts = null;
        foreach (HandbookRegistration<HandbookExtensions.CustomScope> scope in scopes)
        {
            string? text = HandbookExtensions.Guard(scope.Owner, "search scope " + scope.Value.Code, () => scope.Value.Text(page), null);
            if (!string.IsNullOrWhiteSpace(text))
            {
                (texts ??= new List<(string?, string?)>()).Add((scope.Value.Code, text));
            }
        }
        return HandbookScopeTexts.From(texts);
    }

    /// <summary>The page's total ranking boost (<see cref="HandbookRankingBoosts.Sum"/>).</summary>
    private static float Boost(GuiHandbookPage page)
    {
        IReadOnlyList<HandbookRegistration<System.Func<GuiHandbookPage, float>>> boosts = HandbookExtensions.RankingBoosts.Snapshot;
        if (boosts.Count == 0)
        {
            return 0f;
        }
        var values = new float[boosts.Count];
        for (int i = 0; i < boosts.Count; i++)
        {
            HandbookRegistration<System.Func<GuiHandbookPage, float>> boost = boosts[i];
            values[i] = HandbookExtensions.Guard(boost.Owner, "ranking boost", () => boost.Value(page), 0f);
        }
        return HandbookRankingBoosts.Sum(values);
    }

    /// <summary>The keywords (joined) and the exclusion of the page.</summary>
    private (string Keywords, bool Excluded) SearchValues(GuiHandbookPage page, string pageCode, ItemStack? stack)
    {
        List<string>? raw = null;
        bool excluded = false;
        if (stack?.Collectible is { } collectible)
        {
            (string[] keywords, bool attributeExcluded) = Attributes(collectible);
            if (keywords.Length > 0)
            {
                raw = new List<string>(keywords);
            }
            excluded = attributeExcluded || (Arl()?.Excludes(stack) ?? false);
        }
        if (HandbookExtensions.KeywordsFor(pageCode) is { } fixedKeywords)
        {
            raw ??= new List<string>();
            raw.AddRange(fixedKeywords);
        }
        foreach (HandbookRegistration<System.Func<GuiHandbookPage, IEnumerable<string>?>> provider in HandbookExtensions.KeywordProviders.Snapshot)
        {
            List<string>? provided = HandbookExtensions.Guard(provider.Owner, "search keyword provider", () =>
            {
                IEnumerable<string>? result = provider.Value(page);
                return result is null ? null : new List<string>(result);
            }, null);
            if (provided is { Count: > 0 })
            {
                raw ??= new List<string>();
                raw.AddRange(provided);
            }
        }
        if (!excluded)
        {
            foreach (HandbookRegistration<System.Func<GuiHandbookPage, bool>> exclusion in HandbookExtensions.SearchExclusions.Snapshot)
            {
                if (HandbookExtensions.Guard(exclusion.Owner, "search exclusion", () => exclusion.Value(page), false))
                {
                    excluded = true;
                    break;
                }
            }
        }
        if (raw is null)
        {
            return ("", excluded);
        }
        var resolved = new List<string>(raw.Count);
        foreach (string keyword in raw)
        {
            resolved.AddRange(HandbookKeywords.Resolve(keyword, Translate));
        }
        return (HandbookKeywords.Join(resolved), excluded);
    }

    private static string? Translate(string key) => Lang.HasTranslation(key) ? Lang.Get(key) : null;

    private AttributeRenderingLibraryCompat? Arl()
    {
        if (!arlBound)
        {
            arlBound = true;
            arl = AttributeRenderingLibraryCompat.TryBind(capi, logger, once);
        }
        return arl;
    }

    /// <summary>The collectible's <c>attributes.handbook.searchKeywords</c> / <c>excludeFromSearch</c> (cached per build). Never throws.</summary>
    private (string[] Keywords, bool Excluded) Attributes(CollectibleObject collectible)
    {
        if (attributes.TryGetValue(collectible, out var cached))
        {
            return cached;
        }
        (string[] Keywords, bool Excluded) result = (Array.Empty<string>(), false);
        try
        {
            JsonObject? handbook = collectible.Attributes?["handbook"];
            if (handbook is { Exists: true })
            {
                JsonObject keywords = handbook[KeywordsAttribute];
                string?[] read = !keywords.Exists
                    ? Array.Empty<string>()
                    : keywords.IsArray() ? keywords.AsArray<string>(Array.Empty<string>()) ?? Array.Empty<string>()
                    : keywords.AsString() is { } single ? new[] { single } : Array.Empty<string>();
                string[] list = Array.FindAll(read, k => !string.IsNullOrWhiteSpace(k))!;
                result = (list, handbook[ExcludeAttribute].AsBool(false));
            }
        }
        catch (Exception ex)
        {
            if (once.First("attribute-keywords|" + collectible.Code))
            {
                logger.Warning("[EvenBetterHandbook] the handbook attributes {0} / {1} of {2} could not be read: {3}", KeywordsAttribute, ExcludeAttribute,
                    collectible.Code, ex.Message);
            }
        }
        attributes[collectible] = result;
        return result;
    }
}
