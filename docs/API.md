# EvenBetterHandbook public API (contract version 2)

EvenBetterHandbook (mod id `evenbetterhandbook`) replaces the vanilla survival handbook. Skin mods (e.g. BetterUIX) and other
mods talk to it through one static class, found **by reflection** — no compile-time reference in either direction:

```
EvenBetterHandbook.Api.HandbookApi, EvenBetterHandbook
```

Every signature uses only BCL and Vintage Story API types (`GuiHandbookPage`, `ItemStack`), so a caller never needs an
EvenBetterHandbook type. Names, signatures and semantics are stable within a contract version; any breaking change bumps
`Version`. Check `Version >= 1` before binding the contract 1 members and `Version >= 2` before binding the tiered search members
(`SearchGroups`, `GetCategories`, `GetSearchScopes`, `StatusRevision`). Contract 2 only added members: every contract 1 member keeps its signature and
behaviour (`Search` is still vanilla's matching and order, without groups or components).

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
int version = (int)api!.GetField("Version")!.GetRawConstantValue()!;      // 2
var search = (Func<string?, string?, int, (IReadOnlyList<GuiHandbookPage>, int)>)Delegate.CreateDelegate(
    typeof(Func<string?, string?, int, (IReadOnlyList<GuiHandbookPage>, int)>), api.GetMethod("Search")!);
```

Bind once per game session; treat a missing member or a wrong version as "not available".

## Members

### State

| Member | Signature | Meaning |
|---|---|---|
| `Version` | `public const int Version = 2` | Contract version (2: tiered search added; see [Tiered search](#tiered-search-contract-2)). |
| `IsActive` | `public static bool IsActive { get; }` | EvenBetterHandbook replaces the vanilla handbook this game session. False when it is disabled, could not start, or fell back to vanilla because the world's handbook could not be built (it then steps aside for the rest of the game session: vanilla's build, hotkeys and links come back, presenters are dropped). |
| `IsReady` | `public static bool IsReady { get; }` | The world's handbook exists (pages + index; possibly still building). |
| `Revision` | `public static long Revision { get; }` | Increments when pages, index, status phase, bookmarks or presenter changed. Poll-friendly. Progress counts alone (e.g. the recipe component scan's) do not move it: see `StatusRevision`. |
| `Changed` | `public static event Action? Changed` | Raised on the main thread when `Revision` changed (at most every 250 ms while building; at once for a bookmark change). Handler exceptions are logged and contained. |
| `GetStatus` | `public static (string Phase, int Done, int Total, string Line) GetStatus()` | `Phase`: `loading`, `names`, `recipes`, `pages`, `modpages`, `components`, `ready`, `incomplete`, `failed`, `cached`, or `inactive` (no session). `Done`/`Total`: progress of the phase (0/0 when not counted). `Line`: the localized status line. |

`cached`: the build is running, but it started from EvenBetterHandbook's on-disk index cache of the same mod setup (game version,
language, enabled mods and versions), so the full text of the last complete build is searchable already; the build refreshes it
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
| `Browse` | `public static (IReadOnlyList<GuiHandbookPage> Pages, int Total) Browse(string? tabCode, int max)` | `Search(null, tabCode, max)`. The Bookmarks tab browses in bookmark order (oldest first). |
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
| `GetCategories` | `public static IReadOnlyList<(string Code, string Label)> GetCategories()` | First the item categories (creative inventory tab codes) that have item pages in the current world, sorted by `Label` (vanilla `tabname-{code}`, else the code; current culture, ignoring case; ties by code); then the mod categories: one per installed mod with pages in the world, `Code` = `"mod:" + modid`, `Label` = `"Mod: {name}"` (lang key `evenbetterhandbook:category-mod`, name = the mod's `ModInfo.Name`, else the mod id), sorted by mod name (current culture, ignoring case; ties by mod id). See [Mod categories](#mod-categories). No "all" entry. Empty without a session. |
| `GetSearchScopes` | `public static IReadOnlyList<(string Code, string Label)> GetSearchScopes()` | In order: `("all", "Everything")`, `("title", "Title")`, `("components", "Components")`, `("body", "Body")`; labels localized (`evenbetterhandbook:scope-{code}`). Works without a session. |
| `StatusRevision` | `public static long StatusRevision { get; }` | Increments whenever `GetStatus()` may have changed (checked at most every 250 ms): on every `Revision` change and on progress alone (`Done`/`Total`, e.g. the `components` phase's recipe count), which leaves `Revision` alone. Poll it to refresh a status line without re-filtering. No event. 0 without a session. |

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
  field plus that one group (`GetSearchScopes` lists the codes).
- **Empty or null query**: `"tutorials"` (on tabs that list tutorials: Tutorials, Everything, Bookmarks) then `"pages"`, both in
  handbook order (the Bookmarks tab: bookmark order). `scope` does not matter.
- **`tabCode`**: as for `Search` (null = everything, `"bookmarks"` = the bookmarked pages, duplicates included there).
- **`category`**: null or empty = no filter; otherwise a code from `GetCategories`:
  - an item category code: item pages stay only when their stack is in that creative tab; every page that is not an item page
    (guides, tutorials, recipe pages, mod pages) stays, like BetterUIX's category filter;
  - a mod category code `"mod:<modid>"`: ONLY the pages of that mod stay, of every kind (item pages, guides, recipe pages, other
    mods' custom pages): the pages whose domain is `<modid>` (see [Mod categories](#mod-categories)).

  Applied on Everything (`tabCode` null), Blocks and Items (`stack`), Guides (`guide`) and Bookmarks (`bookmarks`); ignored on every
  other tab (Tutorials, the other custom page category tabs). On Guides an item category keeps every page (there are no item pages
  there); a mod category keeps that mod's guides.
- **`max`**: 0 or less = no limit; otherwise at most `max` pages across the groups, taken in group order; a group cut to nothing is
  left out. **`Total`** counts the pages of all groups before the limit (header rows are not pages).
- **`Label`**: the localized group name (`evenbetterhandbook:group-{group}`). Group codes are stable API strings.
- Only pages that exist right now are listed and counted (as for `Search`).

Group codes: `tutorials`, `title`, `components`, `body` (search), `tutorials`, `pages` (browse).

#### Mod categories

A mod category stands for one installed mod: `"mod:" + modid`. `GetCategories` lists one for every page domain among the pages that
exist now (duplicates left out), except the base game's domains `game`, `survival`, `creative` and `essentials`. A page's domain is the
mod it belongs to, first match wins:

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
category.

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
| `Rebuild` | `public static void Rebuild()` | Rebuilds every page (like `.debug reloadhandbook`, without the asset reload). |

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

## Other mods' patches on vanilla's page list builder

Mods that add a Harmony postfix or finalizer to `ModSystemSurvivalHandbook.onCreatePagesAsync` (to insert, replace or regroup
pages) still act on the handbook: when the build's item pages are done (and `RunForeignPagePatches` in
`ModConfig/evenbetterhandbook.json` is on, the default), EvenBetterHandbook invokes that method once on a background thread with a
replacing prefix (Harmony id `evenbetterhandbook`, priority First, returns false) that hands back EvenBetterHandbook's own page
list as the result; the foreign postfixes and finalizers then change that list, and the difference is applied and re-indexed.

- During that pass the replacing prefix (it runs first) skips vanilla's body and with it other mods' **prefixes** on
  `onCreatePagesAsync` (they may not run). Accepted: such prefixes would build or replace vanilla's list, which EvenBetterHandbook does
  not use. Each mod with a prefix there is named once per session in the log (Notification, not an error); outside the pass the
  prefix lets the method run as usual.
- Pages the pass adds are owned like vanilla's: vanilla's dialog disposed every page in its list (`allHandbookPages`, including what
  `onCreatePagesAsync` returned) when it was disposed, and on `.debug reloadhandbook` only cleared the list (the old pages were never
  disposed). EvenBetterHandbook owns every page in its list the same way and disposes it at the end of the world session; a page
  that leaves the list (a rebuild, or a page the pass dropped) is disposed once nothing it knows of shows it, instead of being left
  undisposed.

## Index cache

EvenBetterHandbook keeps an index cache per mod setup in its data folder (`UseIndexCache` in `ModConfig/evenbetterhandbook.json`).
Its schema version is part of the setup fingerprint; schema 2 (EvenBetterHandbook with contract 2) also stores each page's item page
flag and component names, so caches of schema 1 are never read (they are evicted like any unused cache file).

## Not part of the contract

Everything else in the assembly (`EvenBetterHandbook.Runtime`, `.Ui`, `.Vanilla`, `.Core`, `.Search`) is internal or may change
without a version bump.
