# Handbook benchmarks

Measured load and page times of the handbook, kept to compare later versions against.

- `handbook-timings.csv`: every measured value, one per row. Only append to it.
- `Add-HandbookTimings.ps1`: appends the runs of a client log to it.
- `raw/`: the place for raw client logs while you work with them. Git-ignored: they hold player and world names and paths. **Never
  commit a raw log.**

## 2026-12-25: vanilla against 0.4.0

Values of two runs are given as "a / b".

| | Vanilla (runs 1, 2) | 0.4.0, cold (run 3) | 0.4.0, warm (runs 4, 5) |
|---|---|---|---|
| Page names handed to the search (`names`) | 115.7 / 117.9 s (its `ready`) | 18.5 s | 4.1 / 4.2 s |
| Whole handbook ready | 115.7 / 117.9 s | 140.3 s | 15.1 / 15.4 s |
| Frames over 33 ms until ready | 5 / 3 | 27 | 33 / 26 |
| Frames over 50 ms until ready | 2 / 2 | 14 | 12 / 12 |
| Longest frame (always the first) | 1,481 / 1,575 ms | 2,241 ms | 1,890 / 1,996 ms |

| Page opened, in this order (ms) | Vanilla (runs 1, 2) | 0.4.0 after the cold load (run 3) | 0.4.0 after a warm load (run 4) |
|---|---|---|---|
| Stick | 1,059.9 / 1,005.9 | 258.4 | 125.4 |
| Shelf | 1,568.7 / 1,557.0 | 282.0 | 211.7 |
| Cabinet | 2,395.3 / 2,110.4 | 309.8 | 274.6 |
| Flint | 194.3 / 198.3 | 92.0 | 77.8 |
| Bookshelf (birch) | 204.8 / 203.4 | 73.6 | 74.1 |
| Perfect rye bread | 218.6 / 220.6 | 105.3 | 97.4 |

### Setup

- Vintage Story 1.22.8 (.NET 10.0.9), English, Windows. Intel Core i9-7940X, about 90 GB of memory available, GeForce RTX 3090.
- The same world and the same 43 mods for both sides (as the game counts them: its own three and EvenBetterHandbook included), 21,301
  handbook stacks.
- `ModConfig/evenbetterhandbook.json`: `LogLoadTimings` and `LogPageTimings` true. `Enabled` true for EvenBetterHandbook, **false for
  vanilla**. EvenBetterHandbook must stay enabled in the game's own mod list for the vanilla runs too: it does the measuring, and
  loads without it recorded nothing.
- BetterUIX's own handbook window off on both sides (`ReplaceHandbookDialog` and `SkinEvenBetterHandbook` false in
  `ModConfig/betteruix-vanilla.json`), so that the plain windows are compared.
- Number of loads: two vanilla, one with an empty page cache (cold), two with a full one (warm).

### Known limits

- `names` is not the moment a name can be found. It is logged when the names are queued for the search index; its thread has a lower
  priority and, in warm loads, takes in 18,830 saved entries first. When it reaches the names is not logged. Don't work out a speed-up
  for "searchable" from it. `ready` does wait for the index.
- The starting conditions differed: the cold load was the first world load after starting the game, both vanilla loads were the second
  and third of their game start. The cold load therefore contains one-time start-up work and may look somewhat slower than it is.
- Not measured: a load after a mod change that leaves most saved pages valid (see `cold` under "Columns").
- Few runs on one computer. Another set of mods gives other times.
- The cold load had no saved pages or recipes, but the lookup data for opening pages was still on disk (17,148 of 17,150 items
  restored). A first load after a fresh installation has to make that as well.
- Stick was the first page in every load, so its time probably contains work that is done only once.
- The cabinet was veryaged wood in vanilla and birch in 0.4.0. Both pages have 1,374 components.
- No pages were opened in run 5, so the warm page times come from one load.
- Frames are counted until the handbook is ready: about 117 s in vanilla, 140 s cold and 15 s warm. Compare counts with that in mind.

## How to repeat it

1. Set the config files as above while the game is closed. Close other programs; nothing else should load the computer. After **every**
   game start, on both sides, load the world once without counting it. For a cold run, leave the world, empty the cache as in step 3
   without closing the game, and load again (not tried yet: check that
   the log says `cache=cold`).
2. Vanilla (`Enabled` false): load the world and leave the character alone until the log has the `metric=ready` line (about two minutes
   here). Wait at least 10 s more, then open the handbook and these pages in this order, 5 to 10 s apart: stick, shelf, cabinet (the same
   wood every time), flint, birch bookshelf, perfect rye bread. Leave to the main menu and load again for the next run.
3. EvenBetterHandbook (`Enabled` true): the same, first with an empty cache (`Cache/evenbetterhandbook` in the game's data folder moved
   away; say so if its `page-index` folder stays), then with the full one. Always wait for `metric=ready`: leaving earlier gives a
   `resumed` load next time, which is neither cold nor warm.
4. Better than here: at least three loads of each kind, with the pages opened in every one.

Measure vanilla again on the same setup when the game version, the world or the mods changed. Never compare across setups.

## Adding runs

Copy `client-main.log` to `raw/` after the last page was opened and before the next game start overwrites it, then:

```powershell
pwsh -Command "docs/benchmarks/Add-HandbookTimings.ps1 -LogFile docs/benchmarks/raw/vanilla-client-main.log, docs/benchmarks/raw/ebh-client-main.log"
```

It treats every world load as a run, skips runs that are in the file already or have no `metric=ready` line, and takes only the measured values, the game version and the
number of mods from the log. Check the new rows (page codes and mod ids are the only names in them), then add a dated section with
the summary and the setup here. `tools/Get-LoadTimings.ps1` prints medians of the load times of many logs.

## Columns

| Column | Meaning |
|---|---|
| `date`, `time` | When the world had loaded (local time). Together they identify a run. |
| `ebh_version` | The installed version, also for vanilla runs, where it only measures. |
| `mode` | `vanilla` or `ebh`. |
| `cache` | `off` (vanilla), `cold` (nothing saved that fits), `warm` (saved pages used) or `resumed` (went on from an unfinished build). |
| `run` | Number of the run on that date. |
| `game_version`, `mods`, `handbook_stacks` | The setup: mods as the game counts them, and items and blocks with their variants. |
| `metric`, `item`, `open_order` | What was measured. `item`: the page code of `page.*`, the mod's Harmony id of `foreignPass.mod.*`. `open_order`: the page's place in the run. |
| `value`, `unit` | The value as logged, in `ms` or as a `count`. |

Saved pages belong to one build of EvenBetterHandbook, game version, language, set of hotkeys (those of mods included), value of
`extendedDebugInfo`, and set of mods that patch the item name and description code. When one of these changes, everything is built again
and the load is cold. After most other mod changes only the affected pages are. A mod that adds or changes texts of the game itself
(`assets/game/lang`) affects every item page.

## Metrics

The names are those of the `[EBH-Timing]` lines. A plain name is the milestone: ms from the world's LevelFinalize (the world has loaded)
until it was reached. `.duration` is how long that work itself took, `.pages` how many pages, stacks or entries it covered (for
`titlesFrames` and `recipesFrames`: over how many frames it was spread). Milestones overlap, because stages run in parallel: don't add
them up. Vanilla has only `ready` and the frames.

| Metric | Meaning |
|---|---|
| `names` | All page names are queued for the search index. They can be found some time later, which is not logged. |
| `recipes`, `itemPages`, `components` | Meal and pie pages, item pages, and the index for the Components search are done. |
| `foreignPass` | Other mods' patches on the page list have run; `foreignPass.mod.*` per mod. |
| `build` | Every page is built. |
| `ready` | The search index has caught up too: the handbook is finished. The main number, also for vanilla. |
| `cacheApplied`, `cacheQueued` | Saved pages are read, and all of them handed to the search index. |
| `reuse`, `rebuild`, `factory`, `constructed` (`.pages`) | Item pages found unchanged, to be built again, made from the cache, and built by the game's constructor. |
| `valstacks.duration` | Finding out which items fit the ingredients of meal and pie recipes. |
| `pageIndexReady`, `pageIndex.restored`, `pageIndex.recomputed` | The lookup data for opening pages is ready; items taken from disk and read again for it. |
| `frames.*` | All frames from LevelFinalize until `ready` (`window`): their `count`, percentiles (`p50`, `p95`, `p99`), the longest (`max`), the first (`first`), and how many took longer than 33 and 50 ms (`over33`, `over50`). |
| `page.total` | Opening a page. |
| `page.build`, `page.layout`, `page.draw`, `page.other` | Its parts: making the content, placing the text, drawing it, and the rest. |
| `page.components`, `page.stacks` | How many parts the page has, and how many stacks it was made from. |
