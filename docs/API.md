# EvenBetterHandbook public API (contract version 3)

EvenBetterHandbook (mod id `evenbetterhandbook`) replaces the vanilla survival handbook. Skin mods (e.g. BetterUIX) and other
mods talk to it through one static class, found **by reflection** — no compile-time reference in either direction:

```
EvenBetterHandbook.Api.HandbookApi, EvenBetterHandbook
```

Every signature uses only BCL and Vintage Story API types (`GuiHandbookPage`, `ItemStack`), so a caller never needs an
EvenBetterHandbook type. Names, signatures and semantics are stable within a contract version; any breaking change bumps
`Version`. Check `Version >= 1` before binding the contract 1 members, `Version >= 2` before binding the tiered search members
(`SearchGroups`, `GetCategories`, `GetSearchScopes`, `StatusRevision`) and `Version >= 3` before binding the
[contract 3](#contract-3) members. Contracts 2 and 3 only added members: every contract 1 and 2 member keeps its signature, and its
behaviour with the BREAKING behaviour changes listed under [Contract 2 to 3](#contract-2-to-3) (`Changed` subscriptions end with the
game session; excluded pages are hidden from `Search`, `Browse`, `SearchGroups` and `GetCategories`; `GetSearchScopes`,
`GetCategories` and `SearchGroups` include custom scopes and categories; `Revision` / `StatusRevision` are process-wide; search links
with state), plus what keywords, domain overrides, component sources and boosts change, only when a mod registers them.

**A caller that accepts only the versions it knows (e.g. `Version <= 2`) refuses contract 3.** Accept any `Version >= ` the lowest one
you need, and test for later additions with `HasCapability` (contract 3) or by binding the member optionally.

All members are **main thread only** (the game's client thread), except the `Version` constant. Nothing throws for a missing
session: before the world's LevelFinalize, after leaving the world, or when EvenBetterHandbook is disabled, `IsReady` is false,
the queries return empty results and the opening members do nothing (`OpenPage` returns false).

Members added later within contract 1 (bind them optionally: a missing one means an older EvenBetterHandbook): `ResetRowTextures`.

Additions within contract 2 (no signature changed): `GetCategories` also returns the mod categories (`"mod:<modid>"`) after the item
categories, `SearchGroups` takes them as `category`, and the category filter also applies on the Guides tab (`"guide"`); see
[Mod categories](#mod-categories). A caller that only knows item categories keeps working: it simply never passes a `"mod:"` code.

## Finding it

```csharp
Type? api = Type.GetType("EvenBetterHandbook.Api.HandbookApi, EvenBetterHandbook", throwOnError: false);
// Fallback: scan AppDomain.CurrentDomain.GetAssemblies() for that full type name (mod assemblies load late).
int version = (int)api!.GetField("Version")!.GetRawConstantValue()!;      // 3
var search = (Func<string?, string?, int, (IReadOnlyList<GuiHandbookPage>, int)>)Delegate.CreateDelegate(
    typeof(Func<string?, string?, int, (IReadOnlyList<GuiHandbookPage>, int)>), api.GetMethod("Search")!);
```

Bind once per game session; treat a missing member or a wrong version as "not available". Several members have overloads
(`RegisterPresenter`): bind them with their parameter types (`GetMethod(name, types)`), never by name alone.

## Members

### State

| Member | Signature | Meaning |
|---|---|---|
| `Version` | `public const int Version = 3` | Contract version (2: tiered search added, see [Tiered search](#tiered-search-contract-2); 3: see [Contract 3](#contract-3)). A constant: a mod compiled against EvenBetterHandbook gets the value it was compiled with; use `ContractVersion` for the running one. |
| `IsActive` | `public static bool IsActive { get; }` | EvenBetterHandbook replaces the vanilla handbook this game session. False when it is disabled, could not start, or fell back to vanilla because the world's handbook could not be built (it then steps aside for the rest of the game session: vanilla's build, hotkeys and links come back, presenters are dropped). |
| `IsReady` | `public static bool IsReady { get; }` | The world's handbook exists (pages + index; possibly still building). |
| `Revision` | `public static long Revision { get; }` | Increments when pages, index, status phase, bookmarks or presenter changed. Poll-friendly. Progress counts alone (e.g. the recipe component scan's) do not move it: see `StatusRevision`. Process-wide since contract 3: never restarts with a session, never decreases. |
| `Changed` | `public static event Action? Changed` | Raised on the main thread when `Revision` changed (at most every 250 ms while building; at once for a bookmark change). Handler exceptions are logged and contained. Since contract 3 the subscriptions end with the game session (before, they leaked into the next one): subscribe in `StartClientSide`, every session. |
| `GetStatus` | `public static (string Phase, int Done, int Total, string Line) GetStatus()` | `Phase`: `loading`, `names`, `recipes`, `pages`, `modpages`, `components`, `ready`, `incomplete`, `failed`, `cached`, or `inactive` (no session). `Done`/`Total`: progress of the phase (0/0 when not counted). `Line`: the localized status line. |

`cached`: the build is running, but it started from EvenBetterHandbook's on-disk index cache (the pages of earlier builds whose
inputs are unchanged, see [Index cache](#index-cache)), so their full text is searchable already; the build refreshes it
page by page (`Done`/`Total`: progress of the build's current stage) and the phase becomes `ready` (or `incomplete`/`failed`) when it
ends. Items listed meanwhile are the handbook's pages: an item page that is not built yet is a stand-in (composing it builds the real
page), pages without a live page yet (recipe and mod pages) are not listed until they exist. Without a matching cache (first load
of a setup, `UseIndexCache` false in `ModConfig/evenbetterhandbook.json`) the phases are the ones above.

`components` (contract 2): every page is built and indexed, but the build's recipe component index (see
[Tiered search](#tiered-search-contract-2)) is still being made on a background thread, so component matches are incomplete;
`Done`/`Total` count the recipes scanned. The scan starts when the recipe pages are done and runs alongside the item pages, so
usually it is finished before them and the phase never shows; it follows the page build (`pages`, `modpages`, then `components`
when still running, then `ready`). The index cache is written only once the phase is `ready`, so it always holds the component
names.

### Data

| Member | Signature | Meaning |
|---|---|---|
| `GetTabs` | `public static IReadOnlyList<(string? Code, string Label, float GapBefore)> GetTabs()` | Category tabs in display order: Tutorials, Everything (`Code` null, `GapBefore` 20), Bookmarks (`bookmarks`), the custom page categories, Blocks and Items (`stack`). |
| `Search` | `public static (IReadOnlyList<GuiHandbookPage> Pages, int Total) Search(string? query, string? tabCode, int max)` | Vanilla's matching and ranking over the Lucene index. Empty/null query = browse in handbook order. `tabCode` null = everything, `bookmarks` = the bookmarked pages. Duplicates are left out (like vanilla; the Bookmarks tab keeps them). `max <= 0` = all. `Total` = matches before the limit. Only pages that exist right now are listed and counted. |
| `Browse` | `public static (IReadOnlyList<GuiHandbookPage> Pages, int Total) Browse(string? tabCode, int max)` | `Search(null, tabCode, max)`. The Bookmarks tab browses in bookmark order (oldest first). Contract 3: pages hidden by a [search exclusion](#search-exclusion) are left out (the Bookmarks tab keeps them). |
| `HasPage` | `public static bool HasPage(string pageCode)` | A page exists for the code. |
| `TryGetPage` | `public static GuiHandbookPage? TryGetPage(string pageCode)` | The page, ready to compose (an item page that is not built yet is built now), or null. |
| `GetAllStacks` | `public static ItemStack[] GetAllStacks()` | Vanilla's `handbookallstacks`; pass as `allstacks` to `GuiHandbookPage.ComposePage`. |
| `PageCodeForStack` | `public static string PageCodeForStack(ItemStack stack)` | The page code the hotkey opens for a stack (`IHandBookPageCodeProvider`, else the item page code). |

Pages are the handbook's own `GuiHandbookPage` objects: draw list rows with `RenderListEntryTo`, compose detail views with
`page.ComposePage(composer, textBounds, HandbookApi.GetAllStacks(), openDetailPageFor)` (your own `openDetailPageFor`, usually
your window's page navigation). While the build runs, an item page may be a lightweight stand-in that lists and searches by
name; composing it builds the real page. A page can leave the list later (rebuild, the real page replacing a stand-in):
refresh your list when `Changed` fires, and drop every page reference when the world is left. EvenBetterHandbook disposes the
pages it owns once nothing it knows of shows them; all vanilla page types rebuild their textures lazily if drawn again, a stand-in
draws an empty row once disposed.

### Tiered search (contract 2)

| Member | Signature | Meaning |
|---|---|---|
| `SearchGroups` | `public static (IReadOnlyList<(string Group, string Label, IReadOnlyList<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? query, string? tabCode, string? category, string? scope, int max)` | The grouped search (below). |
| `GetCategories` | `public static IReadOnlyList<(string Code, string Label)> GetCategories()` | First the item categories (creative inventory tab codes) that have item pages in the current world, sorted by `Label` (vanilla `tabname-{code}`, else the code; current culture, ignoring case; ties by code); then the mod categories: one per installed mod with pages in the world, `Code` = `"mod:" + modid`, `Label` = `"Mod: {name}"` (lang key `evenbetterhandbook:category-mod`, name = the mod's `ModInfo.Name`, else the mod id), sorted by mod name (current culture, ignoring case; ties by mod id); then (contract 3) the [custom categories](#custom-categories) that contain a page, `Code` = `"custom:<owner>:<code>"`, sorted by label. See [Mod categories](#mod-categories). Pages hidden by a [search exclusion](#search-exclusion) count for no category. No "all" entry. Empty without a session. |
| `GetSearchScopes` | `public static IReadOnlyList<(string Code, string Label)> GetSearchScopes()` | In order: `("all", "Everything")`, `("title", "Title")`, `("components", "Components")`, `("body", "Body")`; labels localized (`evenbetterhandbook:scope-{code}`); then (contract 3) the [custom search scopes](#custom-search-scopes) in registration order. Works without a session. |
| `StatusRevision` | `public static long StatusRevision { get; }` | Increments whenever `GetStatus()` may have changed (checked at most every 250 ms): on every `Revision` change and on progress alone (`Done`/`Total`, e.g. the `components` phase's recipe count), which leaves `Revision` alone. Poll it to refresh a status line without re-filtering. No event. Process-wide since contract 3: never restarts with a session, never decreases (before: restarted per session, 0 without one). |

`SearchGroups(query, tabCode, category, scope, max)`:

- **Non-empty query**: the groups `"tutorials"`, `"title"`, `"components"`, `"body"`, in that order, empty groups left out; each
  page appears once, in its highest group.
  - `tutorials`: tutorial pages (category `tutorial`, e.g. ModSystemTutorial's pages) matching in the active scope, pinned first.
  - `title`: the title matches (vanilla's substring rule: the query's words OR-ed, case-insensitive, diacritics ignored).
  - `components`: the query matches the name of an ingredient or tool of any recipe that **produces** the page's item ("made
    from"), or the name of an output of any recipe that **uses** it ("used in"); e.g. "copper ingot" finds the copper pickaxe head
    (made from) and the copper nugget (used in: smelting). Same substring rule.
  - `body`: the page text matches (vanilla's full-text match).
  - Order inside a group: `tutorials`, `title` and `body` vanilla's order (strict title matches, title matches, search weight,
    shorter title, text matches, page order); `components` search weight, then shorter title, then page order.
- **`scope`**: null, `"all"` (or an unknown code) = every group; `"title"`, `"components"`, `"body"` = the tutorials matching that
  field plus that one group (`GetSearchScopes` lists the codes); a [custom scope](#custom-search-scopes)'s code (contract 3) = the
  tutorials whose text for that scope matches plus the group `"scope"`.
- **Empty or null query**: `"tutorials"` (on tabs that list tutorials: Tutorials, Everything, Bookmarks) then `"pages"`, both in
  handbook order (the Bookmarks tab: bookmark order). `scope` does not matter.
- **`tabCode`**: as for `Search` (null = everything, `"bookmarks"` = the bookmarked pages, duplicates included there).
- **`category`**: null or empty = no filter; otherwise a code from `GetCategories`:
  - an item category code: item pages stay only when their stack is in that creative tab; every page that is not an item page
    (guides, tutorials, recipe pages, mod pages) stays, like BetterUIX's category filter;
  - a mod category code `"mod:<modid>"`: ONLY the pages of that mod stay, of every kind (item pages, guides, recipe pages, other
    mods' custom pages): the pages whose domain is `<modid>` (see [Mod categories](#mod-categories));
  - a custom category code `"custom:<owner>:<code>"` (contract 3): ONLY the pages it contains stay, of every kind (see
    [Custom categories](#custom-categories)).

  Applied on Everything (`tabCode` null), Blocks and Items (`stack`), Guides (`guide`) and Bookmarks (`bookmarks`); ignored on every
  other tab (Tutorials, the other custom page category tabs). On Guides an item category keeps every page (there are no item pages
  there); a mod category keeps that mod's guides.
- **`max`**: 0 or less = no limit; otherwise at most `max` pages across the groups, taken in group order; a group cut to nothing is
  left out. **`Total`** counts the pages of all groups before the limit (header rows are not pages).
- **`Label`**: the localized group name (`evenbetterhandbook:group-{group}`). Group codes are stable API strings.
- Only pages that exist right now are listed and counted (as for `Search`). Pages hidden by a [search exclusion](#search-exclusion)
  (contract 3) are left out of every group, also of a browse (empty query), except on the Bookmarks tab's browse.

Group codes: `tutorials`, `title`, `components`, `body` (search), `scope` (search with a custom scope, contract 3), `tutorials`, `pages`
(browse). The `scope` group's `Label` is the custom scope's name.

#### Mod categories

A mod category stands for one installed mod: `"mod:" + modid`. `GetCategories` lists one for every page domain among the pages that
exist now (duplicates and hidden pages left out), except the base game's domains `game`, `survival`, `creative` and `essentials`. A page's
domain is the mod it belongs to. Contract 3: a [page domain override](#page-domain-overrides) wins over every rule below (`SetPageDomain`
for the page code, else the first `RegisterPageDomain` provider with an answer). Without one, first match wins:

1. a page of a type from a mod's assembly that does not derive from `GuiHandbookItemStackPage` (pages another mod adds through an
   `onCreatePagesAsync` postfix or `OnInitCustomPages`, such as grouped weapon pages): the mod its page code names (as in rule 7)
   when that is an installed mod other than the base game's, so a library's grouped weapon pages, coded after their first weapon,
   count for the mod the weapons come from; else (the page code names a base game domain, a mod that is not installed, or nothing)
   the id of the mod whose assembly holds the page type. The game's own assemblies (VintagestoryAPI, VintagestoryLib, VSEssentials,
   VSSurvivalMod, VSCreativeMod) and EvenBetterHandbook never count here, so vanilla's own page types (text page, meal / pie recipe
   page, command page) and EvenBetterHandbook's item stand-ins always go on to the next rules;
2. a page showing a stack (vanilla's item page, its stand-in, and every `GuiHandbookItemStackPage` subclass, another mod's included):
   the collectible code's domain, so an item page subclass from a library mod still counts for the mod the item comes from;
3. a `GuiHandbookItemStackPage` subclass from a mod's assembly that shows no stack: that mod's id;
4. a text page loaded from a `config/handbook` asset: the asset's domain (pages a mod ships under `assets/game/...` count as `game`);
5. a meal / pie recipe page: the recipe code's domain when it names one (`domain:code`), else the domain of the recipe's `CooksInto`
   stack, else `game`;
6. a command page: `game`;
7. the domain in the page code, the text before the first `:`: the longest installed mod id it ends with at a `-` boundary
   (`item-mymod:thing` and `mymod:page` give `mymod`; `item-my-mod:thing` gives `my-mod` when that mod is installed), else that text
   without its leading type token (the part up to the first `-`);
8. else `game`.

So a `GuiHandbookTextPage` that a mod creates in code (not from an asset) with a page code without a domain counts as `game`.

**Known gap:** a mod's meal and pie recipe pages usually count as `game`. Cooking recipes carry no domain of their own (their codes
rarely name one) and most `CooksInto` stacks are vanilla's, so rule 5 ends at `game`; those pages are not listed under the mod's
category. Contract 3: the mod can claim them (and its code-created text pages) with a [page domain override](#page-domain-overrides).

Selecting a mod category in a skin window works like an item category (`SearchGroups`' `category`). A remembered mod category of a
mod that is not installed (no pages) should be dropped once the build has settled, like a remembered item category nobody offers.

On the Guides tab an item category keeps every page, so EvenBetterHandbook's own window lists only "All" and the mod categories in
its dropdown there (the remembered selection stays; a remembered item category shows as "All" on Guides and is back on the other
tabs). `GetCategories` does not change per tab; a skin window can do the same as a UI decision (EvenBetterHandbook's rule:
`HandbookItemCategories.ShowsOn` / `VisibleFor` in the mod's assembly, not part of the API contract).

The **recipe component index** behind `components` is built per build (world load, `.debug reloadhandbook`) from the client's recipe
registries on a background thread, after the recipe pages and never alongside their main-thread work: grid recipes
(`World.GridRecipes`), smithing, clay forming, knapping, barrel and cooking recipes (those with `CooksInto`), the meal and pie recipes
(mapped to their recipe pages), metal alloys and smelting (`CombustibleProps.SmeltedStack`). A registry that cannot be read is
skipped; the log names the types and counts used. Wildcard and tag ingredients resolve to at most 200 items each (logged once when
capped); tools count as ingredients. Names are the localized item names (`GetName`). Pages are matched by page code
(`GuiHandbookItemStackPage.PageCodeForStack`; an output stack whose own page code the handbook lacks maps to every page of its
item). The names are indexed as a separate field (`components`, same tokenizing as title and body) and stored in the index cache.
Contract 3: other mods' recipe systems feed it too ([recipe component sources](#recipe-component-sources)).

### Display

| Member | Signature | Meaning |
|---|---|---|
| `ResetRowTextures` | `public static void ResetRowTextures()` | Drops the list row textures of the handbook's pages so the next `RenderListEntryTo` draws them with the current fonts and colours (e.g. after your skin changed its theme). Never disposes a page: vanilla's item, text, tutorial, meal recipe and command pages lose only their row texture (they make it again when drawn), the item stand-ins reset their own, pages of other types (other mods' page classes) are left alone. Does nothing without a session. Optional (added within contract 1). |

### Bookmarks

The user's bookmarks are global (one list for every world), stored in `ModConfig/evenbetterhandbook-bookmarks.json` (loaded once
per game session, saved on every change). A bookmark of a page the current world does not have (e.g. the mod is not installed) is
kept but hidden: `GetBookmarks` returns it, the Bookmarks tab does not list it.

| Member | Signature | Meaning |
|---|---|---|
| `GetBookmarks` | `public static IReadOnlyList<string> GetBookmarks()` | Every stored page code in bookmark order (oldest first), hidden ones included. A copy; empty when inactive. |
| `IsBookmarked` | `public static bool IsBookmarked(string pageCode)` | The page code is bookmarked (false for null/empty or when inactive). |
| `SetBookmarked` | `public static void SetBookmarked(string pageCode, bool bookmarked)` | Adds (at the end) or removes a bookmark and saves. Raises `Changed` when the list changed. Null/empty codes and calls while inactive do nothing. |

Tab code of the Bookmarks tab (for `Search`, `Browse`, `SelectTab`, `handbook://tab-bookmarks`): the string `"bookmarks"`. It is
not a page category: no page has it as its `CategoryCode`. A custom page category with that code gets no tab of its own.

### Opening (routed to the presenter, else EvenBetterHandbook's own window)

| Member | Signature | Meaning |
|---|---|---|
| `IsOpened` | `public static bool IsOpened()` | The handbook window is open. |
| `Open` | `public static void Open(string? searchText)` | Opens; non-null `searchText` also searches (like `handbooksearch://`). |
| `OpenPage` | `public static bool OpenPage(string pageCode)` | Opens at a page (like `handbook://code`); false when unknown. |
| `SelectTab` | `public static void SelectTab(string tabCode)` | Opens on a tab (like `handbook://tab-code`). |
| `Close` | `public static void Close()` | Closes. |
| `Rebuild` | `public static void Rebuild()` | Rebuilds every page (like `.debug reloadhandbook`, without the asset reload; unchanged item pages are made from the [index cache](#index-cache), as on a world load). |

### Presenter slot (skin windows)

```csharp
public static IDisposable RegisterPresenter(string ownerModId, Func<bool> isOpened, Action<string?> open,
    Func<string, bool> openPage, Action<string> selectTab, Action close)
public static string? PresenterOwner { get; }
```

While a presenter is registered, the hotkeys (`handbook` H, `selectionhandbook` Shift+H), the `handbook://` and
`handbooksearch://` links, the vanilla dialog stand-in (mods calling `ModSystemSurvivalHandbook.dialog.TryOpen` /
`OpenDetailPageFor`, the tutorial pages closing the handbook) and the `Open`/`OpenPage`/`SelectTab`/`Close` members call the
presenter instead of EvenBetterHandbook's own window (which closes if it was open).

- `isOpened()`: whether your window is open.
- `open(searchText)`: open your window; non-null text also searches (vanilla `Search`: all categories, pushes a history step).
- `openPage(pageCode)`: open (if needed) at the page; return false when the page is unknown (the hotkey then tries the plain
  item page of the hovered stack). After a hotkey open, set your dialog's `ignoreNextKeyPress = true` (the H press must not
  reach your search box).
- `selectTab(tabCode)`: open (if needed) on the tab.
- `close()`: close your window.

The newest registration wins; disposing the returned object removes exactly that registration (the one below it, if still
registered, takes over). Every call is a registration of its own, even with the same callbacks: registering twice and disposing one
leaves the other. A callback that throws is logged and the presenter unregistered (EvenBetterHandbook's own window takes over).

Registrations last for the game session: register once (e.g. in your `StartClientSide`, which may run before EvenBetterHandbook's);
they are cleared when the game session ends or EvenBetterHandbook falls back to vanilla. They are only called while a world session
exists (from the world's LevelFinalize until it is left): without one, the hotkeys, links and `Open`/`OpenPage`/`SelectTab`/`Close`
do not reach your presenter. When the world session ends, your `close()` is called if `isOpened()` says your window is open, before
the session's pages are disposed; the pages are disposed once your window reports closed (at the latest shortly after, or when the
game session ends).

Your window owns its browse history (Back / Overview semantics are yours). Respect the client setting `noHandbookPause` for
single-player pausing like vanilla.

Contract 3: register with the overload taking `openSearch` to receive `OpenSearch` / search links with state (see
[Opening with the full search state](#opening-with-the-full-search-state)), and call `NotifyPageOpened` / `NotifySearchChanged` for your
own navigation and searches so the [events](#events) see them.

## Contract 3

Contract 3 adds members only: capabilities, search keywords and exclusions, `OpenSearch` and search links with state, events, page
refreshes, page domain overrides, recipe component sources, custom categories, custom search scopes and ranking boosts.

### Contract 2 to 3

What changed for callers of contract 1 and 2:

- **`Version` is 3.** A skin that accepts only the versions it knows (`Version <= 2`, `Version == 2`) refuses EvenBetterHandbook and must
  be updated: accept `Version >= ` the lowest version you need and test for additions with `HasCapability`.
- **`RegisterPresenter` has an overload** (with `openSearch`). `GetMethod("RegisterPresenter")` by name alone now throws
  `AmbiguousMatchException`: bind with explicit parameter types (`GetMethod(name, types)`), as for every member.
- **BREAKING (behaviour): `Changed` subscriptions are cleared when the game session ends.** Registrations and event subscriptions are
  per game session ([Lifetime](#lifetime)): `Changed` handlers and presenters are dropped at the session's end (before, `Changed`
  handlers leaked into the next session). Register and subscribe in `StartClientSide`, every session.
- **BREAKING (behaviour): `Search`, `Browse`, `SearchGroups` and `GetCategories` hide excluded pages.** A page hit by a
  [search exclusion](#search-exclusion) (`RegisterSearchExclusion`, the attribute `handbook.excludeFromSearch`, or Attribute Rendering
  Library's `ExcludeFromHandbookSearch` when that mod is loaded) is missing from searches AND from browsing (no text), like Attribute
  Rendering Library's own filter, and counts for no category in `GetCategories`. Only the Bookmarks tab's browse still lists it.
- **BREAKING (behaviour): `GetSearchScopes`, `GetCategories` and `SearchGroups` include custom entries.** `GetSearchScopes` may list
  [custom scopes](#custom-search-scopes) and `GetCategories` [custom categories](#custom-categories) (`"custom:<owner>:<code>"`) after
  the built-in entries; `SearchGroups` takes their codes and returns the group `"scope"` for a custom scope. A skin that matches only
  known category / scope codes keeps working; one that shows every entry gets them for free.
- **BREAKING (behaviour): `Revision` and `StatusRevision` are process-wide.** They keep counting across game sessions and never
  decrease (before, they restarted with each session, and `StatusRevision` was 0 without a session). A caller that compares with the
  last value seen for inequality is unaffected.
- **BREAKING (behaviour): search links with state.** A `handbooksearch://` link whose text starts with `?` and has one of the keys `q`,
  `tab`, `category` (`cat`), `scope` written with `=` is read as a [search link with state](#search-links-with-state) (before: searched
  that text verbatim).
- **What `Search`, `Browse` and `SearchGroups` find and how they order it** otherwise changes only when a mod uses a contract 3 feature
  (or the data attributes); without them the results and their order are exactly as in contract 2:
  - [search keywords](#search-keywords-and-aliases) make more pages match (ranked like title matches);
  - [domain overrides](#page-domain-overrides) move pages between mod categories;
  - [component sources](#recipe-component-sources) add `components` matches;
  - [ranking boosts](#ranking-boosts) reorder pages that match equally well.

### Lifetime

Every registration (`RegisterPresenter`, `RegisterSearchKeywords`, `AddSearchKeywords`, `RegisterSearchExclusion`, `RegisterPageDomain`,
`SetPageDomain`, `RegisterComponentSource`, `RegisterCategory`, `RegisterSearchScope`, `RegisterRankingBoost`) and every event
subscription (`Changed`, `PageOpened`, `SearchChanged`, `Ready`, `BookmarksChanged`) lasts for the **game session** and is dropped when it
ends (EvenBetterHandbook's mod system is disposed). Register and subscribe in your mod's `StartClientSide`, every game session; it may run
before or after EvenBetterHandbook's, and before the world's handbook build exists. Registrations return an `IDisposable`: disposing it
removes exactly that registration (idempotent; after the session ended it does nothing). They work while EvenBetterHandbook is inactive
too (they are simply never used).

### Thread context

All contract 3 members are **main thread only**, except `ContractVersion`, `HasCapability` and `GetCapabilities` (any thread). Callbacks
that are evaluated per page (keyword providers, search exclusions, page domain providers, custom category tests, custom scope texts,
ranking boosts) run on the **main thread**, inside the build's per-frame time budget,
when the page is indexed: once per page per build (an item page twice: first as EvenBetterHandbook's lightweight stand-in, a plain
`GuiHandbookPage`, then as the real `GuiHandbookItemStackPage`), again for `RefreshPage(s)`, and over every page, a frame's budget at a
time, when a registration is added or disposed after the build. Never per keystroke. Keep them cheap: a world has up to ~20k pages.
Recipe component sources are not per page: they are called once per build on the main thread, when the component scan starts (after the
recipe pages), and again when a source is registered or disposed after that. Events are raised on the main thread.

A callback or event handler that throws never breaks the build or the search: the exception is contained, logged once per mod and
callback kind per game session (Warning naming the mod), and its result ignored (a keyword provider gives no keywords, an exclusion
counts as "not excluded", a domain provider as "no opinion", a category test as "not in it", a scope text as none, a boost as 0, a
component source as no recipes).

### Versioning and capabilities

| Member | Signature | Meaning |
|---|---|---|
| `ContractVersion` | `public static int ContractVersion { get; }` | The running contract version (`Version` as a runtime value). |
| `HasCapability` | `public static bool HasCapability(string name)` | Whether this EvenBetterHandbook implements the feature `name` (ordinal, case-sensitive; unknown names: false). |
| `GetCapabilities` | `public static string[] GetCapabilities()` | Every implemented capability name, stable order, a new array per call. |
| `Capability*` | `public const string Capability... = "..."` | The names below as constants (for callers compiled against EvenBetterHandbook). |

Capability names (stable; a name never changes meaning):

| Name | Feature | Since |
|---|---|---|
| `resetRowTextures` | `ResetRowTextures` | added within contract 1 |
| `modCategories` | mod categories `"mod:" + modid` in `GetCategories` / `SearchGroups` | added within contract 2 |
| `guidesCategoryFilter` | the category filter applies on the Guides tab | added within contract 2 |
| `capabilities` | `ContractVersion`, `HasCapability`, `GetCapabilities` | 3 |
| `searchKeywords` | `RegisterSearchKeywords`, `AddSearchKeywords`, attribute `handbook.searchKeywords` | 3 |
| `searchExclusion` | `RegisterSearchExclusion`, attribute `handbook.excludeFromSearch` | 3 |
| `arlSearchExclusion` | Attribute Rendering Library's `IHandbookARL.ExcludeFromHandbookSearch` is honoured (when ARL is loaded) | 3 |
| `openSearch` | `OpenSearch`, the `RegisterPresenter` overload with `openSearch` | 3 |
| `searchLinkState` | `handbooksearch://?q=...&tab=...&category=...&scope=...` | 3 |
| `events` | `PageOpened`, `SearchChanged`, `Ready`, `BookmarksChanged`, `NotifyPageOpened`, `NotifySearchChanged` | 3 |
| `refreshPages` | `RefreshPage`, `RefreshPages` | 3 |
| `pageStack` | `GetPageStack` | 3 |
| `pageDomainOverride` | `RegisterPageDomain`, `SetPageDomain`, `GetPageDomain` | 3 |
| `recipeComponentProviders` | `RegisterComponentSource` | 3 |
| `customCategories` | `RegisterCategory` (custom categories in `GetCategories`, `SearchGroups`, the window's dropdown) | 3 |
| `customSearchScopes` | `RegisterSearchScope` (custom scopes in `GetSearchScopes`, `SearchGroups`, the window's options menu) | 3 |
| `rankingBoosts` | `RegisterRankingBoost` | 3 |

`GetCapabilities` returns every name above.

### Search keywords and aliases

| Member | Signature |
|---|---|
| `RegisterSearchKeywords` | `public static IDisposable RegisterSearchKeywords(string ownerModId, Func<GuiHandbookPage, IEnumerable<string>?> provider)` |
| `AddSearchKeywords` | `public static IDisposable AddSearchKeywords(string ownerModId, string pageCode, params string[] keywords)` |
| `GetPageStack` | `public static ItemStack? GetPageStack(GuiHandbookPage page)` |

- `RegisterSearchKeywords`: `provider(page)` returns extra search words for the page (null / empty: none). See
  [Thread context](#thread-context) for when it runs. `GetPageStack(page)` gives the stack of an item page or of its stand-in (null for
  other pages): use it instead of `page is GuiHandbookItemStackPage`, which misses the stand-ins.
- `AddSearchKeywords`: fixed keywords for one page code (the page need not exist yet). Several calls add up; disposing removes exactly
  those keywords. After the build only that page is re-indexed.
- Data only, no code: the collectible attribute `attributes.handbook.searchKeywords`, a string array (or one string), applies to every
  item page of that collectible:

  ```json
  "attributes": { "handbook": { "searchKeywords": [ "cu", "@mymod:handbook-keywords-copper" ] } }
  ```

- **Lang keys**: a keyword starting with `@` is a lang key (the rest, `domain:key` as usual), translated in the client's language when the
  page is indexed. A translation may hold several keywords separated by `;` or new lines. A key without a translation is dropped. `@@`
  escapes a literal `@` (`"@@home"` is the keyword `@home`). The same rule applies to all three sources.
- **Matching**: vanilla's search rule (each search word is a case-insensitive substring, diacritics ignored, the words OR-ed). Keywords are
  made search-friendly like the page text and stored as a separate indexed field (`keywords`).
- **Group, scope, ranking**: keywords count like the **title**. In `SearchGroups` a keyword match lists the page in the `"title"` group
  (scopes `"all"` and `"title"`; the scopes `"components"` and `"body"` ignore keywords), after the pages whose title itself matches
  (order: strict title matches, title matches, keyword matches, search weight, shorter title, text matches). In `Search` (vanilla's
  order) a keyword match makes the page a match, ranked after the title matches and before pages that only match in the body. Pages
  without keywords rank exactly as before.

### Search exclusion

| Member | Signature |
|---|---|
| `RegisterSearchExclusion` | `public static IDisposable RegisterSearchExclusion(string ownerModId, Func<GuiHandbookPage, bool> exclude)` |

- Pages for which `exclude(page)` is true are **hidden from the handbook's lists**: left out of every search (`Search`, `SearchGroups`,
  EvenBetterHandbook's window and its "did you mean" suggestions) and of every browse without text (`Browse`, `Search` / `SearchGroups`
  with an empty query, the window's list), like Attribute Rendering Library's own filter, and they count for no category of
  `GetCategories`. The page still exists: `HasPage`, `TryGetPage`, `OpenPage` and `handbook://` links reach it, and it can be
  bookmarked. **Bookmarks:** the Bookmarks tab lists a bookmarked excluded page when it is browsed (the user picked it; the tab is the
  user's own list, not the handbook's); a search with text on that tab skips it, like every search.
- Data only: `attributes.handbook.excludeFromSearch: true` on a collectible excludes its item pages.
- **Attribute Rendering Library** (mod id `attributerenderinglibrary`): when it is loaded, EvenBetterHandbook binds its
  `AttributeRenderingLibrary.IHandbookARL.ExcludeFromHandbookSearch(ItemStack)` by reflection (no compile-time dependency; Notification
  in the log when active) and excludes the item pages it names. ARL's own Harmony prefix on `GuiDialogHandbook.FilterItems` stays
  bypassed (the vanilla window never runs); this replaces its effect: the pages are hidden from the search and the browsed list, as ARL's
  prefix did (one difference: the Bookmarks tab, which vanilla does not have, still lists a bookmarked one).

### Opening with the full search state

| Member | Signature |
|---|---|
| `OpenSearch` | `public static void OpenSearch(string? query, string? tabCode, string? category, string? scope)` |
| `RegisterPresenter` (overload) | `public static IDisposable RegisterPresenter(string ownerModId, Func<bool> isOpened, Action<string?> open, Func<string, bool> openPage, Action<string> selectTab, Action close, Action<string?, string?, string?, string?> openSearch)` |

- `OpenSearch`: opens the handbook and searches. Every argument: **null keeps** the window's current value; **`""` resets** it (tab:
  Everything; category: no filter; scope: `"all"`). `tabCode` from `GetTabs`, `category` from `GetCategories`, `scope` from
  `GetSearchScopes`. Unknown codes are ignored (debug log). EvenBetterHandbook's own window applies all four, remembers them like the
  user's choices and pushes a history step (like a `handbooksearch://` link).
- Presenters: registered with the overload, `openSearch(query, tabCode, category, scope)` gets the same four values (same null / `""`
  rules; ignore codes you do not know). Registered without it, `OpenSearch` falls back to `open(query)` then `selectTab(tabCode)` (when
  `tabCode` is neither null nor `""`); category and scope cannot be passed then (debug log).

#### Search links with state

`handbooksearch://?q=copper%20ingot&tab=stack&category=mod:mymod&scope=title` opens the search with that state (`OpenSearch`). The text
after `handbooksearch://` uses this syntax when it starts with `?` and names at least one of the keys `q` (the search text; missing = an
empty search), `tab`, `category` (alias `cat`), `scope`, case-insensitive, in `key=value` pairs separated by `&` or `;` (at least one of them
written with `=`: `handbooksearch://?cat` alone is a plain search for `?cat`; next to such a pair a bare key means `key=`). Values are
percent-decoded (`+` is a space). A missing `tab`, `category` or `scope` keeps the window's value; `key=` (empty) resets it, as for
`OpenSearch`. Unknown
keys are ignored. Any other text is a plain vanilla search link, verbatim. Inside VTML write `&amp;` or use `;`:
`<a href="handbooksearch://?q=copper;tab=stack">copper items</a>`.

### Events

| Member | Signature | Raised |
|---|---|---|
| `PageOpened` | `public static event Action<string>? PageOpened` | A page was shown: EvenBetterHandbook's window (list click, link, Back, hotkey, API), or an open routed to the presenter (`OpenPage`, links, hotkeys, the vanilla dialog stand-in) whose `openPage` returned true, or a presenter's `NotifyPageOpened`. Once per open. |
| `SearchChanged` | `public static event Action<string, string?, string?, string?>? SearchChanged` | `(query, tabCode, category, scope)`: a search was executed with a new state (query `""`: browse; tabCode null: Everything; category null: none; scope a `GetSearchScopes` code). Typed text is debounced (raised once typing pauses for 400 ms); a tab / category / scope change, the window opening, `Open`, `OpenSearch` and links are raised at once; a state equal to the last one raised is not raised again; re-filters while the index fills are not searches. For a search routed to a presenter that does not report it, the values are the requested ones (null: not given). |
| `Ready` | `public static event Action? Ready` | The build finished (`GetStatus().Phase` `ready` or `incomplete`): once per build, also after `Rebuild`, `.debug reloadhandbook` and the rebuild after a hotkey change. Subscribing later does not replay it: check `GetStatus()` first. |
| `BookmarksChanged` | `public static event Action<string, bool>? BookmarksChanged` | `(pageCode, bookmarked)`: a bookmark was added or removed (EvenBetterHandbook's window or `SetBookmarked`), after `Changed`. |

Presenter-facing members (a skin window reports what EvenBetterHandbook cannot see):

| Member | Signature | Call it when |
|---|---|---|
| `NotifyPageOpened` | `public static void NotifyPageOpened(string pageCode)` | your window shows a page through its own navigation (list clicks, Back, links inside composed pages that your `openDetailPageFor` follows). |
| `NotifySearchChanged` | `public static void NotifySearchChanged(string? query, string? tabCode, string? category, string? scope)` | your window executes a search (every keystroke is fine: it is debounced like EvenBetterHandbook's own window). |

Opens EvenBetterHandbook routes to your presenter are raised by EvenBetterHandbook unless you report them yourself while it calls you
(from `openPage` / `open` / `openSearch`); either way each open is raised once. A skin that reports nothing still gets `PageOpened` for
every routed open and `SearchChanged` for every routed search, but not for navigation and typing inside its window.

### Page refresh

| Member | Signature | Meaning |
|---|---|---|
| `RefreshPage` | `public static bool RefreshPage(string pageCode)` | Reads the page again (`GetPageText` title and text, `CategoryCode`, `IsDuplicate`, `SearchWeightOffset`, `Visible`, and the registrations' values: keywords, exclusion, domain, custom categories, custom scope texts, boost) and re-indexes it, without a rebuild. While the build runs, the refresh waits for its end. False when the page does not exist (or without a session). |
| `RefreshPages` | `public static int RefreshPages(IEnumerable<string> pageCodes)` | `RefreshPage` for each code; returns how many exist. |

Use it for a page whose content depends on game state (EvenBetterHandbook also re-reads the custom pages each time the handbook opens,
see [Compatibility](#compatibility-with-the-native-handbook-api)). An item page that is still a stand-in from the index cache keeps its
cached text until the build replaced it (only the registrations' values are read again).

### Page domain overrides

| Member | Signature |
|---|---|
| `RegisterPageDomain` | `public static IDisposable RegisterPageDomain(string ownerModId, Func<GuiHandbookPage, string?> domainOf)` |
| `SetPageDomain` | `public static IDisposable SetPageDomain(string ownerModId, string pageCode, string modId)` |
| `GetPageDomain` | `public static string? GetPageDomain(string pageCode)` |

A page's domain is the mod it counts for: its mod category (`"mod:" + modid`) in `GetCategories` / `SearchGroups`. EvenBetterHandbook's
own rules ([Mod categories](#mod-categories)) credit some mod pages to the base game: a mod's meal and pie recipe pages, and text pages a
mod creates in code with a page code without a domain. The owning mod can claim them:

- `SetPageDomain(owner, pageCode, modId)`: the domain of one page code (the page need not exist yet). It wins over every provider. For one
  page code the oldest registration still alive wins. After the build only that page is re-indexed.
- `RegisterPageDomain(owner, domainOf)`: `domainOf(page)` is asked for every page when it is indexed ([Thread context](#thread-context));
  it returns a mod id, or null for **no opinion**. The **oldest provider still registered that answers** (non-null) wins; when none
  answers, EvenBetterHandbook's own rules decide.
- Values are trimmed and lower-cased. A blank value, or one holding whitespace or `:`, is no opinion (`SetPageDomain` throws
  `ArgumentException` for it). A base game domain (`game`, `survival`, `creative`, `essentials`) is allowed: the page then has no mod
  category.
- `GetPageDomain(pageCode)`: the domain the page is indexed with now (overrides included), or null when the page does not exist or is
  not indexed yet.
- No data attribute (`handbook.modDomain` was considered and left out): an item page's domain is its collectible code's domain already,
  and the pages that need an override (recipe pages, code-created text pages, library page types) have no collectible to carry one.

### Recipe component sources

| Member | Signature |
|---|---|
| `RegisterComponentSource` | `public static IDisposable RegisterComponentSource(string ownerModId, Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?> recipes)` |

For a mod with a recipe system of its own (one EvenBetterHandbook's [recipe component index](#tiered-search-contract-2) does not read).
`recipes()` returns recipes as `(Output, Inputs)`: "`Output` is made from `Inputs`", ingredients and tools alike. Each recipe feeds the
`"components"` group (scopes `"all"` and `"components"`) in both directions, like the game's recipes:

- **made from**: the output's page is found by the names of the inputs;
- **used in**: each input's page is found by the output's name.

The direction is kept in the index (made-from and used-in names are stored apart), so a later version can label it. Pages are matched by
page code (`PageCodeForStack`; a stack whose own page code the handbook lacks maps to every page of its item); names are the stacks'
`GetName()`.

- **When**: on the main thread, once per build, when the component scan starts (right after the recipe pages, see the `components`
  status phase); enumerate everything inside the call: the stacks are copied then and read on the scan's background thread. Registering or
  disposing a source once the scan has started makes EvenBetterHandbook scan again at the next frame (after the build quietly: the status
  stays `ready`, the new names replace the old ones when the scan ends).
- Null outputs, null inputs and recipes without an input are skipped. A source that throws is logged once per mod and contributes nothing
  to that scan.
- The names are stored in the index cache like the game's recipes (the cache is per mod setup).

### Custom categories

| Member | Signature |
|---|---|
| `RegisterCategory` | `public static IDisposable RegisterCategory(string ownerModId, string code, string label, Func<GuiHandbookPage, bool> contains)` |

- **Code**: `"custom:" + ownerModId + ":" + code` (a `code` that already is that full code is kept). The prefix keeps it apart from creative
  tab codes, mod categories (`"mod:"`) and other mods' codes. Owner: no `:` and no whitespace; code: no whitespace; else `ArgumentException`.
- **Membership**: `contains(page)` is asked for every page when it is indexed ([Thread context](#thread-context)). The category keeps
  **only** the pages it returns true for, of every kind, like a mod category; on the tabs the filter applies to (Everything, Blocks and
  Items, Guides, Bookmarks).
- **Listed**: `GetCategories` lists it after the mod categories, sorted by label, while it contains a page that exists (and is not
  hidden). EvenBetterHandbook's window shows it in its category dropdown on every tab the filter applies to, Guides included.
  `SearchGroups`' `category`, `OpenSearch` and `handbooksearch://?category=...` take the code.
- **Label**: shown as given, or `"@langkey"` translated in the client's language (no translation: English, else the key; `"@@"` escapes a literal `@`).
- The same full code registered twice is one category: the oldest registration's label, and a page is in it when either test says so.

### Custom search scopes

| Member | Signature |
|---|---|
| `RegisterSearchScope` | `public static IDisposable RegisterSearchScope(string ownerModId, string code, string label, Func<GuiHandbookPage, string?> text)` |

- **Code and label**: as for [custom categories](#custom-categories) (`"custom:<owner>:<code>"`, `"@langkey"` labels).
- **Text**: `text(page)` is asked for every page when it is indexed ([Thread context](#thread-context)) and returns what this scope
  searches for the page (null / empty: the scope never finds it). It is made search friendly like the page text and indexed as a field
  of its own; matching is vanilla's rule (each search word a case-insensitive substring, diacritics ignored, the words OR-ed).
- **Listed**: `GetSearchScopes` lists it after the built-in scopes, in registration order; EvenBetterHandbook's window shows it in its
  search options menu. `SearchGroups`' `scope`, `OpenSearch` and `handbooksearch://?scope=...` take the code.
- **Results**: with a custom scope, `SearchGroups` searches **only** those texts and returns the matching tutorial pages (`"tutorials"`)
  then every other matching page in the group **`"scope"`**, whose `Label` is the scope's name. Order inside both: search weight with
  [ranking boosts](#ranking-boosts), then shorter title, then page order. The scope `"all"` does not search custom scope texts (it stays
  title, components and body); `Search` ignores them.
- The same full code registered twice is one scope: the oldest registration's label; the texts of both are searched.
- A remembered custom scope of a mod that is no longer loaded falls back to `"all"` in EvenBetterHandbook's window (the setting is kept).

### Ranking boosts

| Member | Signature |
|---|---|
| `RegisterRankingBoost` | `public static IDisposable RegisterRankingBoost(string ownerModId, Func<GuiHandbookPage, float> boost)` |

- `boost(page)` is asked for every page when it is indexed ([Thread context](#thread-context)), never per keystroke. The boosts of all
  registrations are **summed** (NaN and infinite values count as 0) and **clamped to [-10, 10]**.
- The total is added to the page's search weight (vanilla `1 + SearchWeightOffset`: text, meal and tutorial pages 2, item pages from their
  attributes, usually 1) wherever the weight orders results: in `Search` and the `"tutorials"`, `"title"` and `"body"` groups after the
  title and keyword match counts (so it reorders pages that match equally well, like `SearchWeightOffset`), and first in the
  `"components"` and custom scope groups. It never changes which pages match, nor the browse order.
- It is not part of the page's own `SearchWeightOffset`. The index cache stores it with the page, but a page taken from the cache
  gets it from the current registrations again.

### Examples (reflection)

```csharp
Type api = /* see Finding it */;
int version = (int)api.GetField("Version")!.GetRawConstantValue()!;
if (version >= 3)
{
    // Search keywords: an alias for every copper item page.
    var register = (Func<string, Func<GuiHandbookPage, IEnumerable<string>?>, IDisposable>)Delegate.CreateDelegate(
        typeof(Func<string, Func<GuiHandbookPage, IEnumerable<string>?>, IDisposable>),
        api.GetMethod("RegisterSearchKeywords", new[] { typeof(string), typeof(Func<GuiHandbookPage, IEnumerable<string>?>) })!);
    var pageStack = (Func<GuiHandbookPage, ItemStack?>)Delegate.CreateDelegate(typeof(Func<GuiHandbookPage, ItemStack?>),
        api.GetMethod("GetPageStack", new[] { typeof(GuiHandbookPage) })!);
    keywordsRegistration = register("mymod", page =>
        pageStack(page)?.Collectible?.Code?.Path?.Contains("copper") == true ? new[] { "cu", "@mymod:keywords-copper" } : null);

    // An event: follow the opened page.
    EventInfo opened = api.GetEvent("PageOpened")!;
    Action<string> handler = code => capi.Logger.Notification("handbook page {0}", code);
    opened.AddEventHandler(null, handler);          // static event: target null; ends with the game session
}
```

The data-only alternative of the keyword example (no code): `"attributes": { "handbook": { "searchKeywords": [ "cu" ] } }` on the copper
items.

```csharp
// Custom category, domain override, ranking boost (bind each with its parameter types, see Finding it).
var registerCategory = (Func<string, string, string, Func<GuiHandbookPage, bool>, IDisposable>)Delegate.CreateDelegate(
    typeof(Func<string, string, string, Func<GuiHandbookPage, bool>, IDisposable>),
    api.GetMethod("RegisterCategory", new[] { typeof(string), typeof(string), typeof(string), typeof(Func<GuiHandbookPage, bool>) })!);
categoryRegistration = registerCategory("mymod", "alloys", "@mymod:category-alloys",
    page => pageStack(page)?.Collectible?.Code?.Path?.StartsWith("ingot-") == true);   // code "custom:mymod:alloys"

var setDomain = (Func<string, string, string, IDisposable>)Delegate.CreateDelegate(typeof(Func<string, string, string, IDisposable>),
    api.GetMethod("SetPageDomain", new[] { typeof(string), typeof(string), typeof(string) })!);
domainRegistration = setDomain("mymod", "handbook-mealrecipe-mymod-stew", "mymod");

// Recipe component source: a tuple-returning delegate, bound the same way.
var registerSource = api.GetMethod("RegisterComponentSource",
    new[] { typeof(string), typeof(Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?>) })!;
sourceRegistration = (IDisposable)registerSource.Invoke(null, new object[] { "mymod",
    (Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?>)(() => myRecipes.Select(r => (r.Output, r.Inputs))) })!;
```

## Other mods' patches on vanilla's page list builder

Mods that add a Harmony postfix or finalizer to `ModSystemSurvivalHandbook.onCreatePagesAsync` (to insert, replace or regroup
pages) still act on the handbook: when the build's item pages are done (and `RunForeignPagePatches` in
`ModConfig/evenbetterhandbook.json` is on, the default), EvenBetterHandbook invokes that method once on a background thread with a
replacing prefix (Harmony id `evenbetterhandbook`, priority First, returns false) that hands back EvenBetterHandbook's own page
list as the result; the foreign postfixes and finalizers then change that list, and the difference is applied and re-indexed.
Pages they change **in place** (without changing the list) are re-indexed too: every page's text, category, duplicate flag, search
weight and visibility are read before and after the pass (on the main thread, a frame's budget at a time; the pass itself runs
on a worker thread, as vanilla's builder did), and the pages whose values differ are indexed again.

- Other mods' **prefixes and transpilers** on `onCreatePagesAsync` do not work under this replacement. The pass only runs for
  postfixes and finalizers, so a mod with only a prefix or transpiler there never runs at all. During the pass, EvenBetterHandbook's
  replacing prefix (it runs first) skips vanilla's body, so a transpiler has no effect. Harmony then skips every later prefix that
  could change the original (a `bool` prefix, or one taking `ref __result`, `__args` and so on). A void, read-only prefix still runs.
  This is accepted: such patches would build or replace vanilla's list, which EvenBetterHandbook does not use. Each mod with a
  prefix or transpiler there is named once per session in the log (Notification, not an error). Outside the pass the prefix lets
  the method run as usual.
- Pages the pass adds are owned like vanilla's: vanilla's dialog disposed every page in its list (`allHandbookPages`, including what
  `onCreatePagesAsync` returned) when it was disposed, and on `.debug reloadhandbook` only cleared the list (the old pages were never
  disposed). EvenBetterHandbook owns every page in its list the same way and disposes it at the end of the world session; a page
  that leaves the list (a rebuild, or a page the pass dropped) is disposed once nothing it knows of shows it, instead of being left
  undisposed.

## Compatibility with the native handbook API

Mods written against the vanilla handbook (no EvenBetterHandbook reference) keep working where they use the handbook's content
API. EvenBetterHandbook replaces the handbook *window* and *search*, not the pages.

### Supported

- **`ModSystemSurvivalHandbook.OnInitCustomPages`**: raised on every build with the page list, like vanilla. Pages added there are
  searchable, listed and composed.
- **JSON text pages** (`config/handbook/*.json`, `GuiHandbookTextPage`), including the tutorial pages and the vanilla categories.
- **Page subclasses** (any `GuiHandbookPage`): `PageCode`, `CategoryCode`, `IsDuplicate`, `SearchWeightOffset`, `Visible`,
  `GetPageText` (indexed for search), `ComposePage` (the detail view) and `RenderListEntryTo` (the list rows), the same calls vanilla
  makes. **Dynamic custom pages:** vanilla re-read `GetPageText` / `IsDuplicate` / `CategoryCode` / `SearchWeightOffset` / `Visible`
  on every search. EvenBetterHandbook indexes them once per build. Before the handbook opens, it re-reads them for every custom page
  (text pages and `OnInitCustomPages` pages, not the item pages) and re-indexes the pages that changed. A page whose values change
  while the window is open is refreshed the next time the window opens.
- **Collectible handbook attributes** (`attributes.handbook`: `exclude`, `include`, `isDuplicate`, `searchWeightOffset`,
  `extraSections`, ...): handled by vanilla's own code (`SetupBehaviorAndGetItemStacks` and `GuiHandbookItemStackPage`), which
  EvenBetterHandbook calls.
- **`CollectibleBehaviorHandbookTextAndExtraInfo`** (attached in vanilla's LevelFinalize slot, before vanilla's `TradeHandbookInfo`
  and every other later subscriber) and subclasses or patches of it. **`ICustomHandbookPageContent`** on collectibles. Item pages
  are vanilla's `GuiHandbookItemStackPage`, so both run as in vanilla.
- **`IHandBookPageCodeProvider`**: the H / Shift+H hotkeys open the page code the collectible provides, falling back to the plain
  item page, like vanilla.
- **Links** `handbook://pagecode`, `handbook://tab-category` and `handbooksearch://text`, from any rich text. If another mod
  registered its own handler for one of these protocols before EvenBetterHandbook took it over, that handler is named once in the
  log and kept. EvenBetterHandbook follows tab links, search links and page links to pages it has. Every other link (one it cannot
  parse, or a page code it does not know) goes to the other mod's handler.
- **Hotkeys** `handbook` (H) and `selectionhandbook` (Shift+H), rebinding included. If another mod set its own handler for either
  hotkey before EvenBetterHandbook took it over, that handler is named once in the log and runs first. EvenBetterHandbook opens its
  handbook only when that handler does not handle the key (returns false). A wrapper that ends in vanilla's handler still reaches
  EvenBetterHandbook through the stand-in below. When EvenBetterHandbook steps aside, the previous handlers come back.
- **Attribute Rendering Library's handbook search exclusions** (`IHandbookARL.ExcludeFromHandbookSearch`): applied to the search, see
  [Search exclusion](#search-exclusion).
- **`ModSystemSurvivalHandbook.dialog`** (private, read by reflection): from vanilla's LevelFinalize slot on, it holds
  EvenBetterHandbook's stand-in, a `GuiDialogSurvivalHandbook` that is never shown. `TryOpen`, `TryClose`, `Toggle`, `IsOpened` and
  `OpenDetailPageFor` open, close, report and navigate EvenBetterHandbook's handbook (or the registered presenter). Its page lists
  mirror EvenBetterHandbook's pages for mods that read them:
  - `allHandbookPages` holds every page in vanilla's order (custom pages, recipe pages, item pages).
  - `pageNumberByPageCode` maps each code to its index (the later page wins, like vanilla).
  - each page's `PageNumber` is that index.
  - `categoryCodes` holds the custom categories plus `stack`.
  - `loadingPagesAsync` is true while EvenBetterHandbook's build runs.

  The lists are updated in place while the build runs (at most every 2 s) and at once when it finishes. Until the build reaches
  them, item pages are EvenBetterHandbook's lightweight stub pages (a `GuiHandbookPage`, not yet a `GuiHandbookItemStackPage`). The
  pages stay EvenBetterHandbook's: do not dispose them. The lists are emptied when the world session ends.

### Bypassed by design

- **Harmony patches on the vanilla dialog's methods** do not run, because the vanilla window is never built or shown. That covers
  `GuiDialogHandbook` / `GuiDialogSurvivalHandbook` methods such as `FilterItems`, `FilterItemsBySearchText`, `Search`, `selectTab`,
  `OnTabClicked`, `initOverviewGui`, `initDetailGui`, `genTabs`, `initCustomPages`, `loadEntries`, `LoadPages_Async`,
  `OpenDetailPageFor`, `OnGuiOpened`, `OnGuiClosed` and `OnRenderGUI`, and their lambdas. It also covers patches on
  `GuiDialog.RegexFromSearchText` / `CountMatches` meant to change the handbook search: EvenBetterHandbook's search is its own
  (Lucene). Each such patch is named once per session in the log. Calling the stand-in's non-virtual `Search`, `selectTab`, `ReloadPage` or `FilterItems` is not
  supported (they work on vanilla's composers, which the stand-in never builds). Use `HandbookApi.Open(searchText)` /
  `SelectTab(tabCode)` instead.
- **`capi.OpenedGuis`** contains EvenBetterHandbook's own window (`PlainHandbookDialog`) or the skin presenter's window, never a
  `GuiDialogHandbook`. Code that looks for an open `GuiDialogHandbook` there to detect the handbook should use
  `HandbookApi.IsOpened()`.
- **Prefixes and transpilers on `ModSystemSurvivalHandbook.onCreatePagesAsync`** do not work. Postfixes and finalizers do: see
  [Other mods' patches on vanilla's page list builder](#other-mods-patches-on-vanillas-page-list-builder).

## Title bar reserve (BetterUIX)

Not part of this contract (EvenBetterHandbook is the caller here), listed so skin authors know it exists. EvenBetterHandbook's own
window (used when no presenter is registered) shows the index build status right-aligned in its vanilla title bar. A skin mod that
draws more than vanilla's menu and close icons at the right end of every vanilla title bar (BetterUIX: an inline "Movable" label and
switch) tells it how much to keep free through the event bus, no reference in either direction:

- At every compose of the overview or a detail page the window pushes `betteruix:title-bar-reserve` with a `TreeAttribute` holding
  `width` and `height` (its title bar, unscaled GUI units).
- When the reply has `handled` = true and a positive `reserve` (unscaled: from the bar's right edge to the left edge of what the mod
  draws, close icon included), the status line ends `max(52, reserve)` + 16 (two gutters) before the bar's right edge; otherwise 52 +
  16, vanilla's icons (`HandbookLayout.TitleBarIconsWidth`).
- The status line still starts 16 after the dialog title (measured unshortened, so a title the skin ellipsizes never runs into it)
  and is ellipsized to the room left; with no room it is not shown.

Another skin mod can answer the same event the same way. BetterUIX documents its side in its modder API (`docs/MODDER-API.md`).

## Index cache

EvenBetterHandbook keeps an index cache in its data folder (`Cache/evenbetterhandbook`; `UseIndexCache` in
`ModConfig/evenbetterhandbook.json`). It is incremental: per context (EvenBetterHandbook build, game version, language,
hotkeys, extended debug info, other mods' patches on the item description methods; nothing world-specific, so every world shares one
context; the three most recently used contexts are kept) one file per mod domain holds that mod's pages, each with a fingerprint of its inputs (the collectible's properties,
attributes, behaviors, code and patches, the language entries it can use). A page whose fingerprint is unchanged is shown from the cache
while the build runs, and its item page is made from the cached text without running vanilla's item page constructor
(`ReuseUnchangedPages`, default true; it is still a genuine `GuiHandbookItemStackPage`, and its description is rendered live when the page
is opened). That is turned off for the session, with one log line saying why, when vanilla's page classes are not the known ones or
another mod patches the item page constructor; an item page whose text another mod's page list patches change is always built by the
constructor. Such a page is checked the first time it is opened in a session (any window: EvenBetterHandbook's, a skin's, a mod
composing the page itself): its search text is computed as the constructor would, and when it differs from the cached one the search and
the cache take the live text (the fingerprint missed something; logged at VerboseDebug and counted as healed). An item page that another
mod's page list patch removes from the list (e.g. one merged into a grouped page) is kept in the cache as a hidden entry: never listed or
searched, but made from the cache next time, and that mod's patch then decides again whether it goes. An item page whose page code
changes while it is built (its stack's attributes change in its own description, e.g. vanilla's cluttered bookshelves pick random
book types) is not cached: its code differs every load. `.debug reloadhandbook full` rebuilds once without the cache: every item page
is built by the constructor and every cache file is rewritten (plain `.debug reloadhandbook` uses the cache as a world load does).
Pages of a removed mod are kept inactive (never listed or searched) for 30 days, so re-adding the mod finds them.
The old single-file caches (`*.ebhcache`) are deleted. Every value of a page is stored, the contract 3 values (search keywords,
exclusions, domain, custom categories, custom scope texts, ranking boosts) included, but a page taken from the cache gets them from the
current session's registrations and attributes again. Component names from [recipe component sources](#recipe-component-sources) are
stored like the game's.

### Page index

A second cache, `Cache/evenbetterhandbook/page-index/<key>` (`UsePageIndex`, default true), holds what each item has to do with others:
what it drops, smelts, grinds or turns into, where it can be stored, and which items fit the wildcards of recipes. Its key is only the
game version and the version of the code that reads these facts. Per item a fingerprint of everything its facts are made from is saved
with them, and only items whose fingerprint changed are read again. An unchanged setup reads none, also with mods the game compiles from
source at every start; its fingerprints are still compared, on a worker, before the index is ready. Installing or updating a mod reads the
items it brings or changes again; when it patches the methods the facts come from (Attribute Rendering Library for one), that is every
item those methods belong to, once. Items whose facts come from code nobody has reviewed (another mod's override or patch) count as
related to every page; the log names them once per session. So does an item whose code throws when asked; it is asked again after a week.
If a mod whose code was reviewed is installed in another version, the log says so once and the index is used all the same. Damaged or
foreign files are made again. `LogPageIndexKeyDump` (default false)
writes what every fingerprint was made from to `page-index-key.txt` in that folder, the previous one to `page-index-key.prev.txt`.
Vanilla's page builder (`CollectibleBehaviorHandbookTextAndExtraInfo.GetHandbookInfo`) then gets only the items and grid recipes the
page needs, in the same order, also when another dialog calls it with the handbook's own array (`HandbookApi.GetAllStacks`). Any other
array, an index that is not ready and every doubt mean the full list. A Harmony postfix of another mod on that method or its sections
still sees the full `allStacks`. A prefix, finalizer or transpiler nobody has reviewed, or a postfix that takes `fuels` or `__args`,
makes its section or the whole page use the full list, and the log names its owner once per session. With `UsePageIndex` off nothing is
patched. The same holds for meal and pie pages (`GuiHandbookMealRecipePage`). For items used in many recipes, what those recipes make is
remembered and saved in the same folder; a page always gets its own copies of the stacks. A recipe object that is changed in place after
the world has loaded is not noticed: replace it, or add and remove recipes, instead.

## Not part of the contract

Everything else in the assembly (`EvenBetterHandbook.Runtime`, `.Ui`, `.Vanilla`, `.Core`, `.Search`) is internal or may change
without a version bump.
