# EvenBetterHandbook - mod DB publishing kit

Everything needed to fill in the EvenBetterHandbook page on mods.vintagestory.at. The page body is
`description.html` in this folder.

## Summary (required, max 100 characters)

Shown on listing cards and link previews, not on the page itself. Pick one:

| # | Summary | Chars |
|---|---|---|
| 1 | `Smarter Vintage Story handbook: best matches first, search while it loads, pages open faster.` | 93 |
| 2 | `Smarter handbook search for Vintage Story: best matches first, and the handbook opens faster.` | 93 |

Recommendation: **1** - it fits the limit and the page backs every part of it. The older summary ended in "quicker loading, far
fewer stalls": don't use it any more. The comparison of 2026-12-25 shows more slow frames while loading than vanilla (12 to 14 over
50 ms against 2) and a first load that takes longer than vanilla's; only later loads are quicker. **2** has the same weakness: its
"opens faster" is true from the second load on.

## Fields

| Field | Value |
|---|---|
| Name | EvenBetterHandbook |
| Mod id | `evenbetterhandbook` (must match `EvenBetterHandbook/modinfo.json`; not `betterhandbook`, which belongs to another mod) |
| Version | 0.4.0 |
| Side | Client |
| Dependencies | None beyond the game (`"game": "1.22.0"` in `modinfo.json`) |
| Tags | see below |
| Homepage / Wiki / Issues / Source / Donate | **Source**: `https://github.com/Seggr/VS.EvenBetterHandbook`. **Issues**: `https://github.com/Seggr/VS.EvenBetterHandbook/issues` (enabled, checked 2026-12-24; the description links to it for translation corrections, so take that link out if it is ever turned off). Leave the rest empty rather than pointing them at placeholders. |
| Logo | `logo-480x320.png` in this folder, built by `make-logo.ps1` (which also builds a 480x480 and `-plain` variants beside it) |
| License | 0BSD. The mod DB has no licence field; the description ends with a License section, and every release zip carries `LICENSE` and `THIRD-PARTY-NOTICES.md` (`build.ps1`). |

Suggested **tags** (use whichever of these the DB's tag list offers): `QoL`, `GUI` / `User interface`,
`Client-side`, `Utility`. Avoid tags that imply gameplay or server content.

**Changelogs** belong to each release in the **Files** tab (one per uploaded zip), not in the
description. Tag each release with the game versions it supports: `modinfo.json` declares 1.22.0 as
the minimum, the release is built against **1.22.0** (development builds against 1.22.7), and the build refuses to compile
against any non-1.22 game.

## Screenshots

The four files in `docs/moddb/screenshots/` are built by `make-screenshots.ps1` from the raw captures in
`screenshots-src/` (git-ignored; keep them locally to rebuild). Each entry in the script names the
capture, the output file, the crop (`$null`: the captures are already trimmed to the window), the
longest side (1920 px, never upscaled) and the format: JPG (quality 90) for the two large shots - the
textured window background makes PNG about twice as big - and PNG for the small search menu crop and
the thin item page strip. Rerun it after changing a capture or a crop:

```powershell
pwsh -File docs/moddb/make-screenshots.ps1            # add -Compare to see what the other format would weigh
```

`description.html` links each one at its final address on `main`:

`https://raw.githubusercontent.com/Seggr/VS.EvenBetterHandbook/main/docs/moddb/screenshots/<file>`

so once `docs/moddb/screenshots/` is committed and pushed, the page shows them with no editing. Until
then the figures show as broken images - **push the screenshots before pasting**. Uploading them to the
DB as well is still worthwhile: they fill the gallery at the top of the page, and the logo has to be one
of the uploads. The DB takes up to 12; keep each under 2 MB and 1920x1080 px (all of these are; the
largest is 119 KB, the four together about 290 KB). **Keep the files at these paths on `main`** -
renaming or deleting one breaks its image on the mod page.

| Upload | File | Size | Where in `description.html` | Caption |
|---|---|---|---|---|
| 1 | `../logo-480x320.png` | 480x320 | - (select as **logo**) | Shown as the page's logo and preview image, not in the gallery strip. Not linked from the description. |
| 2 | `01-handbook-overview.jpg` | 950x877, 119 KB | Overview pane, under "Pick a page" (hero) | "The handbook window. Tutorials are pinned at the top, and the counter shows 15,386 pages" |
| 3 | `02-search-scope-menu.png` | 471x246, 22 KB | Features, before the Search scope bullet | "The gear menu next to the search box picks what to search: Everything, Title, Components or Body" |
| 4 | `03-category-filter.jpg` | 1067x576, 102 KB | Features, before the Category filter bullet | "The category filter: the vanilla categories, plus a "Mod: &lt;name&gt;" entry for each mod" |
| 5 | `04-item-page.png` | 946x170, 45 KB | Features, before the Bookmarks bullet | "An item page with its Bookmark button" |

**Upload order** - the logo first (then select it as the logo), then `01` to `04` in file order, so the
gallery opens on the hero shot.

New captures: a GUI scale where text is easy to read, the handbook window captured whole with a little
world around it; put the raw capture in `screenshots-src/`, add an entry to `make-screenshots.ps1` and a
figure to `description.html` (copy an existing one).

**EvenBetterHandbook has no `modicon.png` yet** (`build.ps1` includes one only when present), so its row
in the Mods screen shows the game's generic icon. The logo is original vector art (an open handbook under
a magnifying glass) drawn by `make-logo.ps1` itself: no capture, game asset or third-party art goes in.

## Previewing

```powershell
pwsh -File docs/moddb/preview.ps1 -Open               # writes docs/moddb/preview.html and opens it
pwsh -File docs/moddb/preview.ps1 -LocalShots -Open   # images from docs/moddb/screenshots/ before they are pushed
```

`preview.html` wraps the description in the mod DB's background, font, 960px column and spoiler
behaviour (click toggles `expanded`, nothing else). It is git-ignored (`docs/moddb/.gitignore`) and is
never what you paste. `-LocalShots` warns for each screenshot that is not there yet.

## Pasting the description

1. Push `main` to GitHub first, so every image the description links to is there.
2. Upload the screenshots to the mod's edit page (the **Screenshots** section), logo first, and
   select the logo. These feed the gallery and the logo; the description does not depend on them.
3. On the edit page, switch the description editor to its **source code** view (the `<>` /
   "Source code" button in the editor toolbar).
4. Select everything in the source view, delete it, paste the whole of `description.html`, and switch
   back to the normal view to check that the images load. The spoiler saves collapsed, which is
   intended. Never paste an image as a `data:` URI - it counts against the 65,535-byte limit.
5. Fill in the **Summary** (one of the options above) and the link fields, then **Save**.
6. Open the public page and check: the "What it doesn't do" box at the top, every image showing, each
   section on the left opening in the right-hand pane, the "Every setting" spoiler, and the tables and
   code readable.

Notes for later edits:

- The layout is the same as BetterUIX's page: a fixed-height panel with the section links on the left
  and one pane per section on the right. The panes sit side by side in a row with `overflow: hidden`;
  each link is an anchor (`#ebh-...`) that scrolls its pane into view, so it works without scripts.
  Every pane starts with a "Back to overview" link.
- The editor strips `<script>`, `<style>` blocks, `<link>`, forms, `on*` attributes and most embeds.
  Keep styling inline, as the file does, and use only the markup it already uses.
- **Do not add HTML comments** - the site turns them into visible text.
- **Size:** the file is 61,991 bytes with CRLF. The hard limit is 65,535 bytes; stay under 62 KB, so
  shorten something before adding more. Measure the
  byte count (not characters) after every edit, in both line endings (the working tree is CRLF per
  `.gitattributes`).
- Inline `<code>` of 20 characters or fewer leaves out `overflow-wrap: anywhere;`; keep it on longer
  ones. Write styles as `name: value;` with the spaces - the editor re-serialises them that way.
- If the editor rewrites something on save, edit `description.html` here to match so the next paste
  does not undo it.
- Keep the page in step with the code: the "Every setting" table lists every key of the mod's config
  (`ModConfig/evenbetterhandbook.json`, `HandbookConfig`), and the badge at the top carries the version.
  A new key or default needs a row here.
- **Languages:** the mod has all 33 languages of the game's selector (1.22). The translations are machine-made and not checked by native
  speakers: the page says so, and it must until a native speaker has checked one. How to correct one: `docs/localization.md`. The
  screenshots show the English texts.
- The speed numbers come from one test setup, vanilla and 0.4.0 side by side: 2026-12-25, Vintage Story 1.22.8, one computer, the same
  world, 43 mods, 21,301 handbook stacks, BetterUIX's handbook window off on both sides; two vanilla loads, one first load and two
  later loads with 0.4.0. Setup, metrics and every value: [`docs/benchmarks/`](../benchmarks/README.md).
  - Never mix them with numbers of another setup, such as those in the release notes. Every measured number on the page, those in the
    descriptions of how it works included, comes from this set.
  - `names` (18.5 s, 4.1 / 4.2 s) is when the names are handed to the search, not when they can be found, which was not measured. So
    never write "searchable after 4 s", and give no factor for it.
  - "First load" means nothing saved yet, not "after any mod change": a mod that adds hotkeys or patches item names or
    descriptions makes every page be built again, most other mod changes only the affected pages.
  - Two runs are listed as "a / b"; bars and speed-up factors use their average, factors are rounded down.
  - Keep what speaks against the mod: the slower first load, the slow frames, the guide pages that are not faster, and the limits (few
    runs, Stick opened first, another cabinet wood, lookup data already on disk in the first load, which was also the first after the
    game start).
- When they are measured again, do it as `docs/benchmarks/README.md` says, with vanilla on the same setup, and replace the whole set
  together: the badge, the tables and the charts under "How long it takes", the "What it doesn't do" box, "Why it's faster" and the
  comparison table. The chart bars are hand-written: each bar's width is its value as a percentage of the longest bar in its group.

## Publishing a release

The mod DB upload is manual (the DB has no upload API).

1. Bump `"version"` in `EvenBetterHandbook/modinfo.json` and `<Version>` in
   `EvenBetterHandbook/EvenBetterHandbook.csproj` (they must match), and `dependencies.game` if the
   target game version changed.
2. Push the tag `v<version>` on `main`: the release workflow builds the zip against 1.22.0 and publishes the GitHub release. Its
   notes are made from the commit subjects; replace them with the written ones when there are any
   (`gh release edit v<version> --notes-file <file>`). By hand: `build.ps1 -Package -Game vs-ref-1.22.0` writes
   `Releases/evenbetterhandbook_<version>.zip`.
3. On the mod page's add-release form, upload the zip, tick the supported game versions, paste the
   release notes as the changelog, and save. The DB reads the version from the zip and refuses one it
   already has.
4. Update the version in the second badge at the top of `description.html` and paste the description
   again.
