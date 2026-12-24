# Languages

EvenBetterHandbook has a file for each of the 33 languages in the game's language selector:
`EvenBetterHandbook/assets/evenbetterhandbook/lang/<code>.json`. `en.json` is the source. The game picks the file by its own language
setting and shows the English text for a key that a file lacks.

**All texts except the English ones were translated by a machine, and no native speaker has checked them.** If you speak one of the
languages and something reads wrong, your correction wins. Please do not be shy about small things.

## Suggesting a correction

Open an [issue](https://github.com/Seggr/VS.EvenBetterHandbook/issues) with the language, the text as you see it (or its key) and what it
should say. A pull request that changes the file is just as welcome.

To try a text before you send it: unpack the mod's zip into a folder in `Mods` (and take the zip away), edit
`assets/evenbetterhandbook/lang/<code>.json` there, and join a world.

## Rules for a language file

- UTF-8, a flat JSON object, every key of `en.json`, no other key, none twice, none blank. Keep the keys in the order of `en.json`.
- Keep `{0}`, `{1}`, `{2}`: the game puts a number or a name there. They may change places, but each stays exactly as often as in English.
- Keep as they are: `EvenBetterHandbook`, commands (`.ebh debug comparepages run`), `'full'` and `'verifyrecipes'` with their quotes,
  `client-main.log`, `item-hammer-copper`, and `count:` / `code:` with a normal colon (the names of command arguments).
- No `<`, `>` or `&` that the English does not have: the game reads some texts as markup.
- No invisible characters (no-break and zero-width spaces, text direction marks), no emoji or other characters above U+FFFF, no Arabic
  presentation forms: write Arabic normally, the text is not stored in drawing order.
- No other spaces at the start or end than the English has.
- Use the words the game's own `assets/game/lang/<code>.json` has for handbook, recipe, block, item and so on.
- **A number in a text can be any number.** There are no plural forms. Write the texts with a number so that they are right for 0, 2, 5
  and 1000, for example "Pages: {0}" instead of "{0} pages". Only the page count has a text of its own for exactly 1 (`result-count-one`).
- Thai: a normal space between phrases, at most 40 characters apart. The game breaks lines only there and loses characters of a longer run.
  Chinese needs nothing: the mod adds the places to wrap. Japanese and Korean need nothing either.

`dotnet test EvenBetterHandbook.Tests --filter Localization` checks the form: that every language is there, keys and their order,
placeholders, what must stay as it is, signs and characters, Thai runs, and the lengths marked "checked" below. It cannot check the wording
(the game's words, texts that fit any number). The test project needs an installed Vintage Story 1.22; set `VINTAGE_STORY` to its folder.

A text that equals the English is refused unless it is in `LangFileChecker.EqualToEnglish`; add it there if it really is the same word.

## Adding a language

A language can only be chosen when the game has it. When a game version adds one, the test
`LangFilesTests.EveryLanguageOfTheInstalledGame_IsShipped` fails: add its code (as in the game's `assets/game/lang/languages.json`) to
`LangFileChecker.Languages`, and the file. Never remove a language that one of the supported game versions has (1.23 has no Bulgarian, 1.22
does). The zip takes every file of the folder; nothing else is to do.

## What the texts are for

Lengths are in characters, a number counted as five digits and a Chinese, Japanese or Korean character as two. They come from the average
width of letters, so a text just under the limit can still be too wide.

| Key | Where it is and what it means |
|---|---|
| `status-*` | Status line at the top of the handbook window, one line. At most 60 characters (checked), longer ones end in "…". `{0}` of `{1}` things are done |
| `status-indexing-*`, `status-finishing`, `status-components` | The mod reads names / recipes / pages into its search index. "Components": the ingredients of recipes |
| `status-ready` | Everything can be searched now, the texts of the pages too |
| `status-cached`, `status-cached-pages` | The handbook can be used with what was saved last time, while the mod looks for changes |
| `result-count`, `result-count-one` | How many pages the search found. At most 30 characters (checked) |
| `unavailable` | Chat message when the handbook cannot be opened |
| `command-reload-desc` | Help text of the command that loads the handbook again. "Matching": comparing every recipe with every item |
| `command-verify-*` | Answers of that command with `verifyrecipes` / `verifycomponents`: the saved data is compared with freshly made data. "Exercise the cache": really test it |
| `command-reload-done` | Answer when the handbook was loaded again |
| `command-ebh-*-desc` | Help texts of the `.ebh` commands. Pages are built in two ways (the fast and the full one) and compared |
| `command-ebh-comparepages-run-desc` | "A mix": a sample, not all pages. "Grouped weapon page": several weapons on one page |
| `command-ebh-*` (others) | Answers of the commands in the chat. `{2}` in `-done`, `-cancelled`, `-rebuilt`, `-failed` is a file path |
| `command-ebh-comparepages-unknown` | `{0}` is the code the player typed |
| `tab-bookmarks` | Tab with the player's bookmarked pages |
| `bookmark` | Label of the switch on a page that bookmarks it. A noun or a command, **at most 16 characters** (checked) |
| `scope-*` | Menu "what to search": everything, only the title, only the components (what things are made of), only the page's text ("Body") |
| `group-*` | Headings over the search results: tutorials, then hits in the title, in the components, in the page's text. `group-pages`: other pages. `group-scope`: hits, when only one of them is searched |
| `category-all` | First entry of the category list. At most 21 characters (checked), better 19 in Cyrillic |
| `category-mod` | Entry of that list for the pages of one mod; `{0}` is its name. "Mod": a game modification |
| `search-options` | Tooltip of the gear button next to the search field |
| `search-placeholder-scoped` | Grey text in the empty search field; `{0}` is a `scope-*` text such as "Title". At most 30 characters together (checked), as for `search-placeholder` |
| `handbook-title`, `pause-game`, `close-handbook`, `overview`, `close`, `search-placeholder`, `tab-tutorials`, `tab-everything`, `tab-guide`, `tab-stack` | Words the game has itself. The mod shows the game's word and takes these only where the game's file for the language has none (nearly all of them in Serbian) |
| `pause-game` | Switch: the game pauses while the handbook is open |
| `close-handbook`, `overview`, `close` | Buttons. "Overview" goes back to the list of pages. About 16 characters fit; not checked, because the words are the game's and some of them are longer |
| `tab-guide`, `tab-stack` | Tabs with the guide pages, and with all blocks and items |
| `modname` | The mod's name, not translated. Not shown anywhere at present |

Names of items and blocks, recipes and pages come from the game and from the mods that add them, not from these files.

## For developers

- Every text a player sees goes through `HandbookText.L("key", ...)`, with a plain string as the key, so that the tests find it. Log lines
  and report files stay English.
- Never keep a translated text in a static field: the language can change with the next world.
- For a word of the game use `HandbookText.Game(gameKey, key)`: `Lang.Get` shows English without a word where the game's file has none.
- Do not cut or upper-case a text yourself. `HandbookTextFit.Ellipsize` cuts to a width without tearing a letter from its marks.
- A new or changed English text needs all other files changed as well.
