using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Lucene.Net.Analysis;
using Lucene.Net.Analysis.Core;
using Lucene.Net.Analysis.Miscellaneous;
using Lucene.Net.Analysis.TokenAttributes;
using Lucene.Net.Documents;
using Lucene.Net.Index;
using Lucene.Net.Search;
using Lucene.Net.Store;
using Lucene.Net.Util;

namespace EvenBetterHandbook.Search;

/// <summary>
/// In-memory Lucene.NET index of the handbook pages with vanilla-equivalent search results.
/// <para>
/// <b>How a search works.</b> Lucene only finds CANDIDATES: title, search keywords (<see cref="HandbookEntry.Keywords"/>) and body are
/// indexed with WhitespaceTokenizer → LowerCase → ASCIIFolding (hyphens stay inside a word, like vanilla), and every search word becomes
/// <c>title:*word*</c> OR <c>keywords:*word*</c> OR <c>body:*word*</c> (substring, like vanilla's regex; words are OR-ed like vanilla's alternation), filtered by the query
/// filters. The candidates are then matched and ordered in plain C# by <see cref="HandbookRanking"/> on the stored entry
/// strings, so the final set and order are vanilla's. Lower-casing + ASCII folding only ever widen the candidate set; texts
/// Lucene cannot express (empty or whitespace-only words, words with spaces, very many words) use the linear path
/// (<see cref="HandbookLinearSearch"/>), and pages with a word longer than the tokenizer's limit are always candidates.
/// Empty text browses in <see cref="HandbookEntry.Order"/>.
/// </para>
/// <para>
/// <b>Threads.</b> Writes (<see cref="Upsert"/>, <see cref="DeleteStale"/>, <see cref="Clear"/>, <see cref="Refresh"/>) are
/// thread-safe but meant for ONE writer thread (<see cref="HandbookIndexer"/>): a refresh may flush and merge segments on
/// the calling thread (SerialMergeScheduler), which must not be the game's main thread. Reads (<see cref="Search"/>,
/// <see cref="Browse"/>, <see cref="Suggest"/>, <see cref="Count"/>) are safe from any thread, the main thread included, and
/// see the index as of the last refresh (the entry dictionary itself is updated at once). After <see cref="Dispose"/> reads
/// return empty results and writes throw <see cref="ObjectDisposedException"/>.
/// </para>
/// </summary>
public sealed class HandbookIndex : IDisposable
{
    /// <summary>The Lucene compatibility version used throughout.</summary>
    public const LuceneVersion Version = LuceneVersion.LUCENE_48;

    /// <summary>Above this many search words a text takes the linear path (two Lucene clauses per word, 1024 clauses max).</summary>
    public const int MaxLuceneWords = 256;

    /// <summary>
    /// A whitespace-free run longer than this may be split by Lucene's tokenizer (255 chars); pages holding one are always
    /// candidates so a substring across the split is never missed.
    /// </summary>
    public const int MaxSafeRunLength = 200;

    private const string FieldKey = "key";
    private const string FieldKeyValue = "keyv";
    private const string FieldTitle = "title";
    private const string FieldBody = "body";
    private const string FieldComponents = "components";
    private const string FieldKeywords = "keywords";
    private const string FieldKind = "kind";
    private const string FieldCategory = "cat";
    private const string FieldTab = "tab";
    private const string FieldDuplicate = "dup";
    private const string FieldGeneration = "gen";
    // A custom search scope's text (API contract 3): one field per scope, "scope:" + the scope's code.
    private const string FieldScopePrefix = "scope:";

    private readonly RAMDirectory directory;
    private readonly Analyzer indexAnalyzer;
    private readonly Analyzer termAnalyzer;
    private readonly IndexWriter writer;
    private readonly SearcherManager searchers;
    private readonly ConcurrentDictionary<string, Slot> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> alwaysCandidates = new(StringComparer.Ordinal);
    private readonly ReaderWriterLockSlim life = new(LockRecursionPolicy.SupportsRecursion);
    private bool disposed;

    private sealed record Slot(HandbookEntry Entry, long Generation);

    /// <summary>Creates an empty index (RAMDirectory, one IndexWriter with a SerialMergeScheduler, an NRT SearcherManager).</summary>
    public HandbookIndex()
    {
        // Index-time: whitespace words, lower case, ASCII folded. Query words go through termAnalyzer (one keyword token, same
        // filters), so both sides are normalised identically.
        indexAnalyzer = Analyzer.NewAnonymous((_, reader) =>
        {
            Tokenizer source = new WhitespaceTokenizer(Version, reader);
            TokenStream filter = new ASCIIFoldingFilter(new LowerCaseFilter(Version, source));
            return new TokenStreamComponents(source, filter);
        });
        termAnalyzer = Analyzer.NewAnonymous((_, reader) =>
        {
            Tokenizer source = new KeywordTokenizer(reader);
            TokenStream filter = new ASCIIFoldingFilter(new LowerCaseFilter(Version, source));
            return new TokenStreamComponents(source, filter);
        });

        directory = new RAMDirectory();
        var config = new IndexWriterConfig(Version, indexAnalyzer)
        {
            OpenMode = OpenMode.CREATE,
            MergeScheduler = new SerialMergeScheduler(),
            RAMBufferSizeMB = 64,
        };
        writer = new IndexWriter(directory, config);
        searchers = new SearcherManager(writer, true, null);
    }

    /// <summary>Pages known to the index (by key), including ones not yet visible to Lucene searches until the next refresh.</summary>
    public int Count => entries.Count;

    /// <summary>The entry stored under <paramref name="key"/>, if any.</summary>
    public bool TryGet(string key, out HandbookEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (entries.TryGetValue(key, out Slot? slot))
        {
            entry = slot.Entry;
            return true;
        }
        entry = null;
        return false;
    }

    /// <summary>A snapshot of every stored entry (any order).</summary>
    public IReadOnlyList<HandbookEntry> GetEntries() => entries.Values.Select(s => s.Entry).ToArray();

    /// <summary>
    /// Adds or replaces (by <see cref="HandbookEntry.Key"/>) every entry, tagged with <paramref name="generation"/> for
    /// <see cref="DeleteStale"/>. Null entries are skipped. Refreshes the searchers afterwards when <paramref name="refresh"/>.
    /// Call from the writer thread. Returns the number of entries written.
    /// </summary>
    /// <exception cref="ArgumentException">An entry has an empty key.</exception>
    public int Upsert(IEnumerable<HandbookEntry> batch, long generation = 0, bool refresh = true)
    {
        ArgumentNullException.ThrowIfNull(batch);
        EnterOrThrow();
        try
        {
            int written = 0;
            foreach (HandbookEntry entry in batch)
            {
                if (entry is null)
                {
                    continue;
                }
                if (string.IsNullOrEmpty(entry.Key))
                {
                    throw new ArgumentException("A handbook entry needs a non-empty Key.", nameof(batch));
                }
                entries[entry.Key] = new Slot(entry, generation);
                if (NeedsAlwaysCandidate(entry))
                {
                    alwaysCandidates[entry.Key] = 0;
                }
                else
                {
                    alwaysCandidates.TryRemove(entry.Key, out _);
                }
                writer.UpdateDocument(new Term(FieldKey, entry.Key), ToDocument(entry, generation));
                written++;
            }
            if (refresh)
            {
                searchers.MaybeRefresh();
            }
            return written;
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Removes every page last upserted with a generation below <paramref name="generation"/> (e.g. pages absent from a new
    /// full-text pass), then refreshes. Call from the writer thread. Returns the number of pages removed.
    /// </summary>
    public int DeleteStale(long generation)
    {
        EnterOrThrow();
        try
        {
            int removed = 0;
            foreach (KeyValuePair<string, Slot> pair in entries)
            {
                if (pair.Value.Generation < generation && entries.TryRemove(pair))
                {
                    alwaysCandidates.TryRemove(pair.Key, out _);
                    removed++;
                }
            }
            writer.DeleteDocuments(NumericRangeQuery.NewInt64Range(FieldGeneration, null, generation, true, false));
            searchers.MaybeRefresh();
            return removed;
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>Removes every page, then refreshes. Call from the writer thread.</summary>
    public void Clear()
    {
        EnterOrThrow();
        try
        {
            entries.Clear();
            alwaysCandidates.Clear();
            writer.DeleteAll();
            searchers.MaybeRefresh();
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Makes recent writes visible to Lucene searches (<c>SearcherManager.MaybeRefresh</c>: returns at once when another thread
    /// is refreshing). May flush/merge on the calling thread: call from the writer thread.
    /// </summary>
    public void Refresh()
    {
        EnterOrThrow();
        try
        {
            searchers.MaybeRefresh();
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Vanilla-equivalent search (see the class summary). Empty text browses (<see cref="Browse"/>). Pages
    /// <see cref="HandbookEntry.ExcludedFromSearch"/> are never listed. <paramref name="forceLinear"/> skips Lucene and
    /// scans every page (the reference behaviour). Safe from any thread; empty after dispose.
    /// </summary>
    public HandbookResults Search(HandbookQuery query, int max = int.MaxValue, bool forceLinear = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        string text = query.Text ?? "";
        if (text.Length == 0)
        {
            return Browse(query, max);
        }
        if (!TryEnter())
        {
            return HandbookResults.Empty;
        }
        try
        {
            List<string>? words = forceLinear ? null : LuceneWords(text);
            if (words is null)
            {
                return HandbookLinearSearch.Search(entries.Values.Select(s => s.Entry), query, max);
            }

            var candidateQuery = new BooleanQuery(true);
            foreach (string word in words)
            {
                candidateQuery.Add(Substring(FieldTitle, word), Occur.SHOULD);
                candidateQuery.Add(Substring(FieldKeywords, word), Occur.SHOULD);
                candidateQuery.Add(Substring(FieldBody, word), Occur.SHOULD);
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            Collect(candidateQuery, query, keys, scores: null);
            foreach (string key in alwaysCandidates.Keys)
            {
                keys.Add(key);
            }

            var candidates = new List<HandbookEntry>(keys.Count);
            foreach (string key in keys)
            {
                // The dictionary may hold a newer entry than the indexed document: re-check the filters on what is ranked.
                if (entries.TryGetValue(key, out Slot? slot) && query.Matches(slot.Entry))
                {
                    candidates.Add(slot.Entry);
                }
            }
            return HandbookResults.From(new HandbookRanking(text).Rank(candidates), max, HandbookSearchPath.Lucene);
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// The tiered search (<see cref="HandbookTiers.Rank"/>): matching tutorials, then title, component and body matches, each page once,
    /// over the fields <paramref name="scope"/> looks at. Lucene finds the candidates like <see cref="Search"/> (substring per word, over
    /// the scope's fields), the groups and their order are decided in plain C# on the stored entries. Empty text: every filtered page in
    /// <see cref="HandbookEntry.Order"/>, tutorials first. <paramref name="forceLinear"/> scans every page. Safe from any thread; empty
    /// after dispose. Does not change <see cref="Search"/> (vanilla's matching and order).
    /// </summary>
    public List<HandbookTierGroup> SearchTiers(HandbookQuery query, HandbookSearchScope scope, bool forceLinear = false)
        => Tiers(query, scope, customScope: null, forceLinear);

    /// <summary>
    /// The tiered search over the custom search scope <paramref name="customScope"/> (API contract 3): only each page's text for that scope
    /// is searched (its own Lucene field, "scope:" + code), grouped by <see cref="HandbookTiers.RankScope"/> (Tutorials, then
    /// <see cref="HandbookTier.Scope"/>). Empty text browses like <see cref="SearchTiers"/>; a null / empty code is
    /// <see cref="SearchTiers"/> with <see cref="HandbookSearchScope.All"/>. Safe from any thread; empty after dispose.
    /// </summary>
    public List<HandbookTierGroup> SearchScope(HandbookQuery query, string? customScope, bool forceLinear = false)
        => Tiers(query, HandbookSearchScope.All, customScope, forceLinear);

    private List<HandbookTierGroup> Tiers(HandbookQuery query, HandbookSearchScope scope, string? customScope, bool forceLinear)
    {
        ArgumentNullException.ThrowIfNull(query);
        bool custom = !string.IsNullOrEmpty(customScope);
        string text = query.Text ?? "";
        if (!TryEnter())
        {
            return new List<HandbookTierGroup>();
        }
        try
        {
            List<string>? words = forceLinear || text.Length == 0 ? null : LuceneWords(text);
            if (words is null)
            {
                var filtered = new List<HandbookEntry>();
                foreach (Slot slot in entries.Values)
                {
                    if (query.Matches(slot.Entry))
                    {
                        filtered.Add(slot.Entry);
                    }
                }
                return custom ? HandbookTiers.RankScope(filtered, text, customScope) : HandbookTiers.Rank(filtered, text, scope);
            }

            var candidateQuery = new BooleanQuery(true);
            foreach (string word in words)
            {
                if (custom)
                {
                    candidateQuery.Add(Substring(FieldScopePrefix + customScope, word), Occur.SHOULD);
                    continue;
                }
                if (HandbookSearchScopes.SearchesTitle(scope))
                {
                    // The search keywords count as the title.
                    candidateQuery.Add(Substring(FieldTitle, word), Occur.SHOULD);
                    candidateQuery.Add(Substring(FieldKeywords, word), Occur.SHOULD);
                }
                if (HandbookSearchScopes.SearchesComponents(scope))
                {
                    candidateQuery.Add(Substring(FieldComponents, word), Occur.SHOULD);
                }
                if (HandbookSearchScopes.SearchesBody(scope))
                {
                    candidateQuery.Add(Substring(FieldBody, word), Occur.SHOULD);
                }
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            Collect(candidateQuery, query, keys, scores: null);
            foreach (string key in alwaysCandidates.Keys)
            {
                keys.Add(key);
            }
            var candidates = new List<HandbookEntry>(keys.Count);
            foreach (string key in keys)
            {
                if (entries.TryGetValue(key, out Slot? slot) && query.Matches(slot.Entry))
                {
                    candidates.Add(slot.Entry);
                }
            }
            return custom ? HandbookTiers.RankScope(candidates, text, customScope) : HandbookTiers.Rank(candidates, text, scope);
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Sets every stored entry's <see cref="HandbookEntry.Components"/> to <paramref name="componentsFor"/>(key) (null = empty), keeping
    /// each entry's generation, and re-indexes the entries whose text changed; then refreshes. Applies to what the index holds when it
    /// runs (call it through the writer thread's queue so earlier batches are in). Returns the number of entries changed.
    /// </summary>
    public int PatchComponents(Func<string, string?> componentsFor)
    {
        ArgumentNullException.ThrowIfNull(componentsFor);
        EnterOrThrow();
        try
        {
            int changed = 0;
            foreach (KeyValuePair<string, Slot> pair in entries)
            {
                string text = componentsFor(pair.Key) ?? "";
                HandbookEntry entry = pair.Value.Entry;
                if (string.Equals(entry.Components ?? "", text, StringComparison.Ordinal))
                {
                    continue;
                }
                HandbookEntry patched = entry with { Components = text };
                var slot = new Slot(patched, pair.Value.Generation);
                if (!entries.TryUpdate(pair.Key, slot, pair.Value))
                {
                    continue;
                }
                if (NeedsAlwaysCandidate(patched))
                {
                    alwaysCandidates[patched.Key] = 0;
                }
                else
                {
                    alwaysCandidates.TryRemove(patched.Key, out _);
                }
                writer.UpdateDocument(new Term(FieldKey, patched.Key), ToDocument(patched, slot.Generation));
                changed++;
            }
            searchers.MaybeRefresh();
            return changed;
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Replaces each stored entry listed in <paramref name="keys"/> (null: every entry) by <paramref name="patch"/>(entry), keeping its
    /// generation, and re-indexes the entries whose value changed (record equality; <paramref name="patch"/> returning the entry itself, an
    /// equal entry or null leaves it alone); then refreshes. For values computed elsewhere that the index must take over without re-reading
    /// the page (e.g. <see cref="HandbookEntry.Keywords"/> and <see cref="HandbookEntry.ExcludedFromSearch"/> after a registration
    /// changed). A patched entry whose key differs, an unknown key and an entry <paramref name="patch"/> throws for are skipped. Applies to
    /// what the index holds when it runs: call
    /// it through the writer thread's queue (<see cref="HandbookIndexer.EnqueuePatch"/>). Returns the number of entries changed.
    /// </summary>
    public int Patch(Func<HandbookEntry, HandbookEntry?> patch, IEnumerable<string>? keys = null)
    {
        ArgumentNullException.ThrowIfNull(patch);
        EnterOrThrow();
        try
        {
            int changed = 0;
            IEnumerable<string> targets = keys ?? entries.Keys.ToArray();
            foreach (string key in targets)
            {
                if (key is null || !entries.TryGetValue(key, out Slot? old))
                {
                    continue;
                }
                HandbookEntry? patched;
                try
                {
                    patched = patch(old.Entry);
                }
                catch (Exception)
                {
                    // Never fail the writer over one entry: it stays as it is.
                    continue;
                }
                if (patched is null || ReferenceEquals(patched, old.Entry) || patched.Equals(old.Entry)
                    || !string.Equals(patched.Key, key, StringComparison.Ordinal))
                {
                    continue;
                }
                var slot = new Slot(patched, old.Generation);
                if (!entries.TryUpdate(key, slot, old))
                {
                    continue;
                }
                if (NeedsAlwaysCandidate(patched))
                {
                    alwaysCandidates[key] = 0;
                }
                else
                {
                    alwaysCandidates.TryRemove(key, out _);
                }
                writer.UpdateDocument(new Term(FieldKey, key), ToDocument(patched, slot.Generation));
                changed++;
            }
            searchers.MaybeRefresh();
            return changed;
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// Every page passing the query filters (the text is ignored), in <see cref="HandbookEntry.Order"/>, except the pages
    /// <see cref="HandbookEntry.ExcludedFromSearch"/>.
    /// </summary>
    public HandbookResults Browse(HandbookQuery query, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!TryEnter())
        {
            return HandbookResults.Empty;
        }
        try
        {
            return HandbookLinearSearch.Browse(entries.Values.Select(s => s.Entry), query, max);
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// "Did you mean": pages whose title has a word within 1 edit (2 for words of 6+ characters; first character fixed) of a
    /// search word of 3+ characters, filtered like <paramref name="query"/>, best Lucene score first, then by order. Not part of
    /// vanilla's ranking: meant for an empty search result. Match counts are zero.
    /// </summary>
    public HandbookResults Suggest(HandbookQuery query, int max = 10)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!TryEnter())
        {
            return HandbookResults.Empty;
        }
        try
        {
            var fuzzy = new BooleanQuery(true);
            foreach (string word in HandbookSearchText.Words(query.Text ?? "").Select(Fold).Distinct(StringComparer.Ordinal))
            {
                if (word.Length >= 3 && fuzzy.Clauses.Count < MaxLuceneWords)
                {
                    fuzzy.Add(new FuzzyQuery(new Term(FieldTitle, word), word.Length >= 6 ? 2 : 1, 1), Occur.SHOULD);
                }
            }
            if (fuzzy.Clauses.Count == 0)
            {
                return HandbookResults.Empty;
            }
            var scores = new Dictionary<string, float>(StringComparer.Ordinal);
            Collect(fuzzy, query, keys: null, scores);
            var hits = new List<(HandbookHit Hit, float Score)>(scores.Count);
            foreach ((string key, float score) in scores)
            {
                if (entries.TryGetValue(key, out Slot? slot) && query.Matches(slot.Entry) && !slot.Entry.ExcludedFromSearch)
                {
                    hits.Add((new HandbookHit(slot.Entry, default), score));
                }
            }
            hits.Sort((a, b) =>
            {
                int c = b.Score.CompareTo(a.Score);
                return c != 0 ? c : HandbookRanking.CompareByOrder(a.Hit, b.Hit);
            });
            return HandbookResults.From(hits.Select(h => h.Hit).ToList(), max, HandbookSearchPath.Lucene);
        }
        finally
        {
            life.ExitReadLock();
        }
    }

    /// <summary>
    /// The lower-cased, ASCII-folded search words for the Lucene path, or null when the text needs the linear path: no words
    /// (whitespace only), an empty word (vanilla's alternation then matches everywhere), a word holding whitespace or a control
    /// separator (cannot sit inside one indexed token), or more than <see cref="MaxLuceneWords"/> words.
    /// </summary>
    internal List<string>? LuceneWords(string text)
    {
        IReadOnlyList<string> words = HandbookSearchText.Words(text);
        if (words.Count == 0 || words.Count > MaxLuceneWords)
        {
            return null;
        }
        var result = new List<string>(words.Count);
        foreach (string word in words)
        {
            if (word.Length == 0 || word.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                return null;
            }
            string folded = Fold(word);
            if (folded.Length == 0)
            {
                return null;
            }
            if (!result.Contains(folded, StringComparer.Ordinal))
            {
                result.Add(folded);
            }
        }
        return result;
    }

    /// <summary>A word through the same LowerCase → ASCIIFolding filters as the indexed text.</summary>
    internal string Fold(string word)
    {
        using TokenStream stream = termAnalyzer.GetTokenStream("q", word);
        ICharTermAttribute term = stream.AddAttribute<ICharTermAttribute>();
        stream.Reset();
        var sb = new StringBuilder(word.Length);
        while (stream.IncrementToken())
        {
            sb.Append(term.ToString());
        }
        stream.End();
        return sb.ToString();
    }

    /// <summary>Whether a field of <paramref name="entry"/> has a run longer than <see cref="MaxSafeRunLength"/> (always a candidate then).</summary>
    private static bool NeedsAlwaysCandidate(HandbookEntry entry)
    {
        if (HasLongRun(entry.Title) || HasLongRun(entry.Body) || HasLongRun(entry.Components) || HasLongRun(entry.Keywords))
        {
            return true;
        }
        if (entry.ScopeTexts is { Count: > 0 } scopes)
        {
            foreach ((string _, string text) in scopes.Items)
            {
                if (HasLongRun(text))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="text"/> has a run without ASCII whitespace longer than <see cref="MaxSafeRunLength"/>.</summary>
    internal static bool HasLongRun(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= MaxSafeRunLength)
        {
            return false;
        }
        int run = 0;
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v')
            {
                run = 0;
            }
            else if (++run > MaxSafeRunLength)
            {
                return true;
            }
        }
        return false;
    }

    private static WildcardQuery Substring(string field, string word)
    {
        var sb = new StringBuilder(word.Length + 4).Append('*');
        foreach (char c in word)
        {
            if (c is '*' or '?' or '\\')
            {
                sb.Append('\\');
            }
            sb.Append(c);
        }
        sb.Append('*');
        return new WildcardQuery(new Term(field, sb.ToString()))
        {
            MultiTermRewriteMethod = MultiTermQuery.CONSTANT_SCORE_FILTER_REWRITE,
        };
    }

    private static Filter FilterOf(HandbookQuery query)
    {
        var filter = new BooleanQuery(true) { { new MatchAllDocsQuery(), Occur.MUST } };
        if (!query.IncludeDuplicates)
        {
            filter.Add(new TermQuery(new Term(FieldDuplicate, "1")), Occur.MUST_NOT);
        }
        if (query.CategoryCode is not null)
        {
            filter.Add(new TermQuery(new Term(FieldCategory, query.CategoryCode)), Occur.MUST);
        }
        if (query.CreativeTab is not null)
        {
            filter.Add(new TermQuery(new Term(FieldTab, query.CreativeTab)), Occur.MUST);
        }
        if (query.IncludeKinds is not null)
        {
            var kinds = new BooleanQuery(true);
            foreach (HandbookKind kind in query.IncludeKinds)
            {
                kinds.Add(new TermQuery(new Term(FieldKind, KindTerm(kind))), Occur.SHOULD);
            }
            filter.Add(kinds, Occur.MUST);
        }
        return new QueryWrapperFilter(filter);
    }

    private void Collect(Query luceneQuery, HandbookQuery query, HashSet<string>? keys, Dictionary<string, float>? scores)
    {
        IndexSearcher searcher = searchers.Acquire();
        try
        {
            searcher.Search(luceneQuery, FilterOf(query), new KeyCollector(keys, scores).ToCollector());
        }
        finally
        {
            searchers.Release(searcher);
        }
    }

    private static string KindTerm(HandbookKind kind) => ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Title / body only feed the substring candidate query (constant score) and the fuzzy suggestions: documents only - no
    // frequencies, positions or norms (much cheaper to index), not stored (the entry dictionary holds the text).
    private static readonly FieldType CandidateTextType = CreateCandidateTextType();

    private static FieldType CreateCandidateTextType()
    {
        var type = new FieldType
        {
            IsIndexed = true,
            IsTokenized = true,
            IsStored = false,
            OmitNorms = true,
            IndexOptions = IndexOptions.DOCS_ONLY,
        };
        type.Freeze();
        return type;
    }

    private static Document ToDocument(HandbookEntry entry, long generation)
    {
        var doc = new Document
        {
            new StringField(FieldKey, entry.Key, Field.Store.NO),
            new BinaryDocValuesField(FieldKeyValue, new BytesRef(entry.Key)),
            new Field(FieldTitle, entry.Title ?? "", CandidateTextType),
            new Field(FieldBody, entry.Body ?? "", CandidateTextType),
            new Field(FieldComponents, entry.Components ?? "", CandidateTextType),
            new Field(FieldKeywords, entry.Keywords ?? "", CandidateTextType),
            new StringField(FieldKind, KindTerm(entry.Kind), Field.Store.NO),
            new Int64Field(FieldGeneration, generation, Field.Store.NO),
        };
        if (entry.CategoryCode is not null)
        {
            doc.Add(new StringField(FieldCategory, entry.CategoryCode, Field.Store.NO));
        }
        if (entry.ScopeTexts is { Count: > 0 } scopes)
        {
            foreach ((string code, string text) in scopes.Items)
            {
                doc.Add(new Field(FieldScopePrefix + code, text, CandidateTextType));
            }
        }
        if (entry.IsDuplicate)
        {
            doc.Add(new StringField(FieldDuplicate, "1", Field.Store.NO));
        }
        if (entry.CreativeTabs is not null)
        {
            foreach (string tab in entry.CreativeTabs.Distinct(StringComparer.Ordinal))
            {
                if (tab is not null)
                {
                    doc.Add(new StringField(FieldTab, tab, Field.Store.NO));
                }
            }
        }
        return doc;
    }

    /// <summary>Reads each hit's key from doc values (no stored-field loads), optionally with its score.</summary>
    /// <remarks>
    /// Deliberately NOT an <see cref="ICollector"/> implementation: Vintage Story scans the mod with <c>Assembly.GetTypes()</c> before
    /// any EvenBetterHandbook code (and so the module initializer that installs the embedded-Lucene resolver) has run, and a type whose
    /// definition needs Lucene (base class, implemented interface, generic base/interface argument, value-type field) makes that scan
    /// fail and the whole mod is ignored. Lucene is reached through <see cref="Collector.NewAnonymous"/> instead (delegates only).
    /// </remarks>
    private sealed class KeyCollector
    {
        private readonly HashSet<string>? keys;
        private readonly Dictionary<string, float>? scores;
        private readonly BytesRef scratch = new();
        private BinaryDocValues? values;
        private Scorer? scorer;

        public KeyCollector(HashSet<string>? keys, Dictionary<string, float>? scores)
        {
            this.keys = keys;
            this.scores = scores;
        }

        /// <summary>The Lucene collector over this instance (out-of-order docs accepted, as before).</summary>
        public ICollector ToCollector() => Collector.NewAnonymous(
            setScorer: SetScorer,
            collect: Collect,
            setNextReader: SetNextReader,
            acceptsDocsOutOfOrder: AcceptsDocsOutOfOrder);

        private static bool AcceptsDocsOutOfOrder() => true;

        public void SetScorer(Scorer scorer) => this.scorer = scorer;

        public void SetNextReader(AtomicReaderContext context) => values = context.AtomicReader.GetBinaryDocValues(FieldKeyValue);

        public void Collect(int doc)
        {
            if (values is null)
            {
                return;
            }
            values.Get(doc, scratch);
            string key = scratch.Utf8ToString();
            keys?.Add(key);
            if (scores is not null)
            {
                float score = scorer?.GetScore() ?? 0f;
                if (!scores.TryGetValue(key, out float existing) || score > existing)
                {
                    scores[key] = score;
                }
            }
        }
    }

    private void EnterOrThrow()
    {
        life.EnterReadLock();
        if (disposed)
        {
            life.ExitReadLock();
            throw new ObjectDisposedException(nameof(HandbookIndex));
        }
    }

    private bool TryEnter()
    {
        life.EnterReadLock();
        if (disposed)
        {
            life.ExitReadLock();
            return false;
        }
        return true;
    }

    /// <summary>How long <see cref="Dispose"/> waits for running operations before giving up (the index is then left to the GC).</summary>
    public static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Waits (at most <see cref="DisposeTimeout"/>) for running operations, then closes the SearcherManager, rolls the writer back
    /// (nothing to commit in RAM), and closes the directory and analyzers. When the wait times out (or the caller holds a read lock)
    /// nothing is closed: the in-memory index is left to the garbage collector. Idempotent; never blocks longer than the timeout.
    /// </summary>
    public void Dispose()
    {
        bool entered;
        try
        {
            entered = life.TryEnterWriteLock(DisposeTimeout);
        }
        catch (LockRecursionException)
        {
            entered = false;
        }
        if (!entered)
        {
            return;
        }
        try
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            TryDispose(searchers.Dispose);
            TryDispose(writer.Rollback);
            TryDispose(directory.Dispose);
            TryDispose(indexAnalyzer.Dispose);
            TryDispose(termAnalyzer.Dispose);
            entries.Clear();
            alwaysCandidates.Clear();
        }
        finally
        {
            life.ExitWriteLock();
        }
    }

    private static void TryDispose(Action dispose)
    {
        try
        {
            dispose();
        }
        catch (ObjectDisposedException)
        {
            // Lucene.NET 4.8 reports "already closed" as ObjectDisposedException (Java's AlreadyClosedException).
        }
    }
}
