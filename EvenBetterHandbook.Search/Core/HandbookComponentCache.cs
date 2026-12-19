using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>What a <see cref="HandbookComponentRef"/> points at.</summary>
public enum HandbookComponentRefKind : byte
{
    /// <summary>No page (the ingredient only names something).</summary>
    None = 0,

    /// <summary>Every page of a collectible (its handbook stacks' page codes).</summary>
    Collectible = 1,

    /// <summary>
    /// A recipe output stack: its own page code when the handbook has that page, else every page of its collectible (the component scan's
    /// <c>OutputPages</c>).
    /// </summary>
    Output = 2,

    /// <summary>One fixed page code (a meal / pie recipe page).</summary>
    Page = 3,
}

/// <summary>
/// Where a recipe link of the component index goes (pure; DES-0003 step 4): resolved to page codes only when the index is made
/// (<see cref="HandbookComponentRecipes.Replay"/>), so the links do not depend on the handbook stacks' page codes, which can change from load
/// to load (stacks whose attributes are random, e.g. vanilla's cluttered bookshelves). <see cref="Collectible"/> is an index into the
/// component scan's collectible table (the world's collectibles in registry order), -1 when none; <see cref="Code"/> is the output's own page
/// code (<see cref="HandbookComponentRefKind.Output"/>, null when it had none) or the fixed page code (<see cref="HandbookComponentRefKind.Page"/>).
/// </summary>
public readonly record struct HandbookComponentRef(HandbookComponentRefKind Kind, int Collectible, string? Code)
{
    /// <summary>No page.</summary>
    public static HandbookComponentRef None => new(HandbookComponentRefKind.None, -1, null);
}

/// <summary>One recipe of the component index (pure): the output's pages and name, and per ingredient its pages and name, in scan order.</summary>
public sealed record HandbookComponentRecipe(HandbookComponentRef Output, string? OutputName,
    IReadOnlyList<(HandbookComponentRef Ref, string? Name)> Ingredients);

/// <summary>
/// The recipe links a component scan found (pure; DES-0003 step 4), in the order it found them, over a collectible table of
/// <see cref="CollectibleCount"/> entries. <see cref="Replay"/> turns them into the component index for the current page codes: the same
/// <see cref="HandbookComponentIndex.AddRecipe"/> calls in the same order, so the index (names, their order, the per-direction cap) is the
/// one the scan itself made. With <see cref="Key"/> (the scan inputs' hash) it is the component cache of a context.
/// </summary>
public sealed record HandbookComponentRecipes(ulong Key, int CollectibleCount, IReadOnlyList<HandbookComponentRecipe> Recipes)
{
    /// <summary>
    /// The frozen component index: per recipe <see cref="HandbookComponentIndex.AddRecipe"/> with the output's pages, its name and per
    /// ingredient its pages and name. <paramref name="collectiblePages"/> gives the page codes of a collectible table index (empty when it has
    /// none); <paramref name="isPage"/> whether a page code is one of the handbook stacks' pages.
    /// </summary>
    public HandbookComponentIndex Replay(Func<int, IEnumerable<string?>> collectiblePages, Func<string, bool> isPage)
    {
        ArgumentNullException.ThrowIfNull(collectiblePages);
        ArgumentNullException.ThrowIfNull(isPage);
        var index = new HandbookComponentIndex();
        foreach (HandbookComponentRecipe recipe in Recipes)
        {
            var ingredients = new List<(IEnumerable<string?>, string?)>(recipe.Ingredients.Count);
            foreach ((HandbookComponentRef reference, string? name) in recipe.Ingredients)
            {
                ingredients.Add((Pages(reference, collectiblePages, isPage), name));
            }
            index.AddRecipe(Pages(recipe.Output, collectiblePages, isPage), recipe.OutputName, ingredients);
        }
        return index.Freeze();
    }

    /// <summary>The page codes <paramref name="reference"/> stands for now.</summary>
    public static IEnumerable<string?> Pages(HandbookComponentRef reference, Func<int, IEnumerable<string?>> collectiblePages, Func<string, bool> isPage)
    {
        switch (reference.Kind)
        {
            case HandbookComponentRefKind.Collectible:
                return reference.Collectible >= 0 ? collectiblePages(reference.Collectible) : Array.Empty<string?>();
            case HandbookComponentRefKind.Output:
                if (reference.Code is { } code && isPage(code))
                {
                    return new string?[] { code };
                }
                return reference.Collectible >= 0 ? collectiblePages(reference.Collectible) : Array.Empty<string?>();
            case HandbookComponentRefKind.Page:
                return new string?[] { reference.Code };
            default:
                return Array.Empty<string?>();
        }
    }
}

/// <summary>The outcome of <see cref="HandbookComponentCacheFormat.Read"/> (statuses as for shards).</summary>
public sealed record HandbookComponentCacheReadResult(HandbookShardReadStatus Status, HandbookComponentRecipes? Cache, string? Error)
{
    /// <summary>Whether the cache was read.</summary>
    public bool Success => Status == HandbookShardReadStatus.Ok && Cache is not null;

    /// <summary>Whether the file itself is unusable and should be deleted (every failure except <see cref="HandbookShardReadStatus.IoError"/>).</summary>
    public bool ShouldDelete => Status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError);
}

/// <summary>
/// The file format of the recipe component cache (<see cref="HandbookComponentRecipes"/> with its key; pure; DES-0003 step 4), stored in
/// the handbook cache's context directory, in the same robust style as <see cref="HandbookShardFormat"/> and
/// <see cref="HandbookValstacksFormat"/>.
/// <para>
/// Layout: uncompressed header = the magic <c>EBHK</c>, the format version (int32 LE), the context hash (uint64 LE); then a gzip stream of
/// <see cref="BinaryWriter"/> values: the key (uint64), the collectible count (int32), the string table (count int32, then each string
/// length-prefixed UTF-8), the recipe count (int32), per recipe its output reference, its output name, its ingredient count (int32) and per
/// ingredient its reference and name; a reference is its kind (byte), its collectible index + 1 and its code's string index + 1 (7-bit
/// encoded; 0: none), a name its string index + 1 (7-bit encoded; 0: null); then the end marker <c>END!</c> (int32). The gzip stream must end
/// with its complete trailer. Anything else (truncated, damaged, out-of-range indices, data after the end marker) is
/// <see cref="HandbookShardReadStatus.Corrupt"/>: the caller scans in full (cold path).
/// </para>
/// Writing to a temporary file and renaming it is the caller's job.
/// </summary>
public static class HandbookComponentCacheFormat
{
    /// <summary>The current format. Bump on any change of the layout or of what the stored links mean.</summary>
    public const int FormatVersion = 1;

    /// <summary>The file name in the context directory.</summary>
    public const string FileName = "components.ebhcomponents";

    /// <summary>
    /// The diagnostic dump of the last cache key computation (TODO-0035, <see cref="HandbookKeyTrace"/>), next to <see cref="FileName"/>.
    /// Not part of the cache: nothing reads it back except the section summary of the next miss's log line.
    /// </summary>
    public const string KeyDumpFileName = "components-key.txt";

    /// <summary>The dump before <see cref="KeyDumpFileName"/> (renamed when a new one is written), for diffing two loads.</summary>
    public const string KeyDumpPreviousFileName = "components-key.prev.txt";

    /// <summary>The header size in bytes: magic, format version, context hash.</summary>
    public const int HeaderSize = 16;

    /// <summary>
    /// Largest collectible / string / recipe / per-recipe ingredient count accepted when reading (damage guard); <see cref="Write"/> refuses
    /// a cache that exceeds it.
    /// </summary>
    public const int MaxCount = 8_000_000;

    /// <summary>
    /// Largest capacity reserved up front from a count read from the file: a damaged count must not allocate more than the data that is
    /// actually there; lists grow past it as elements are read.
    /// </summary>
    private const int MaxInitialCapacity = 65536;

    private static readonly byte[] Magic = "EBHK"u8.ToArray();
    private const int EndMarker = 0x21444E45; // "END!"

    /// <summary>
    /// Writes <paramref name="cache"/> in context <paramref name="contextHash"/> to <paramref name="output"/> (left open). Throws
    /// <see cref="ArgumentException"/>, before writing anything, when the cache breaks the format's rules (a null recipe list, recipe or
    /// ingredient list; a negative collectible count; a collectible, recipe, per-recipe ingredient or distinct string count above
    /// <see cref="MaxCount"/>; an unknown reference kind; a collectible index outside the table, or one given to a
    /// <see cref="HandbookComponentRefKind.Page"/> / <see cref="HandbookComponentRefKind.None"/> reference; a page reference without a code;
    /// a string that is not valid UTF-16): <see cref="Read"/> would call such a file corrupt.
    /// </summary>
    public static void Write(Stream output, ulong contextHash, HandbookComponentRecipes cache)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(cache);
        Validate(cache);
        var strings = new List<string>();
        var stringIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        int Intern(string? text)
        {
            if (text is null)
            {
                return 0;
            }
            if (!stringIndex.TryGetValue(text, out int index))
            {
                index = strings.Count;
                strings.Add(text);
                stringIndex[text] = index;
            }
            return index + 1;
        }
        // The table first (so the stream can be written in one go).
        foreach (HandbookComponentRecipe recipe in cache.Recipes)
        {
            Intern(recipe.Output.Code);
            Intern(recipe.OutputName);
            foreach ((HandbookComponentRef reference, string? name) in recipe.Ingredients)
            {
                Intern(reference.Code);
                Intern(name);
            }
        }
        if (strings.Count > MaxCount)
        {
            throw new ArgumentException("the cache holds more than " + MaxCount.ToString(CultureInfo.InvariantCulture) + " distinct strings",
                nameof(cache));
        }
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], contextHash);
        output.Write(header);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(gzip, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write(cache.Key);
        writer.Write(cache.CollectibleCount);
        writer.Write(strings.Count);
        foreach (string text in strings)
        {
            writer.Write(text);
        }
        writer.Write(cache.Recipes.Count);
        foreach (HandbookComponentRecipe recipe in cache.Recipes)
        {
            WriteRef(writer, recipe.Output, stringIndex);
            writer.Write7BitEncodedInt(Index(recipe.OutputName, stringIndex));
            writer.Write(recipe.Ingredients.Count);
            foreach ((HandbookComponentRef reference, string? name) in recipe.Ingredients)
            {
                WriteRef(writer, reference, stringIndex);
                writer.Write7BitEncodedInt(Index(name, stringIndex));
            }
        }
        writer.Write(EndMarker);
        writer.Flush();
    }

    /// <summary>
    /// Reads a cache written by <see cref="Write"/>, expecting <paramref name="expectedContextHash"/>. Never throws for anything the stream
    /// or its bytes do; only a null <paramref name="input"/> throws.
    /// </summary>
    public static HandbookComponentCacheReadResult Read(Stream input, ulong expectedContextHash)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            int got = input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            if (got < 4 || !header[..4].SequenceEqual(Magic))
            {
                return Fail(HandbookShardReadStatus.NotAShard, "not an EvenBetterHandbook component cache file");
            }
            if (got < 8)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the component cache header is truncated");
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (version != FormatVersion)
            {
                return Fail(HandbookShardReadStatus.WrongVersion, "component cache format " + version.ToString(CultureInfo.InvariantCulture)
                    + ", expected " + FormatVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (got < HeaderSize)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the component cache header is truncated");
            }
            if (BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != expectedContextHash)
            {
                return Fail(HandbookShardReadStatus.WrongContext, "the component cache belongs to another context");
            }
            var compressed = new HandbookShardFormat.TrailerTrackingStream(input);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var content = new HandbookShardFormat.ChecksumReadStream(gzip);
            using var reader = new BinaryReader(content, new UTF8Encoding(false, true), leaveOpen: true);
            ulong key = reader.ReadUInt64();
            int collectibles = reader.ReadInt32();
            if (collectibles < 0 || collectibles > MaxCount)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad collectible count");
            }
            int stringCount = reader.ReadInt32();
            if (stringCount < 0 || stringCount > MaxCount)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad string count");
            }
            var strings = new List<string>(Math.Min(stringCount, MaxInitialCapacity));
            for (int i = 0; i < stringCount; i++)
            {
                strings.Add(reader.ReadString());
            }
            int recipeCount = reader.ReadInt32();
            if (recipeCount < 0 || recipeCount > MaxCount)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad recipe count");
            }
            var recipes = new List<HandbookComponentRecipe>(Math.Min(recipeCount, MaxInitialCapacity));
            for (int r = 0; r < recipeCount; r++)
            {
                if (ReadRef(reader, strings, collectibles) is not { } outputRef || !ReadString(reader, strings, out string? outputName))
                {
                    return Fail(HandbookShardReadStatus.Corrupt, "a damaged recipe");
                }
                int ingredientCount = reader.ReadInt32();
                if (ingredientCount < 0 || ingredientCount > MaxCount)
                {
                    return Fail(HandbookShardReadStatus.Corrupt, "bad ingredient count");
                }
                var ingredients = new List<(HandbookComponentRef, string?)>(Math.Min(ingredientCount, MaxInitialCapacity));
                for (int i = 0; i < ingredientCount; i++)
                {
                    if (ReadRef(reader, strings, collectibles) is not { } reference || !ReadString(reader, strings, out string? name))
                    {
                        return Fail(HandbookShardReadStatus.Corrupt, "a damaged ingredient");
                    }
                    ingredients.Add((reference, name));
                }
                recipes.Add(new HandbookComponentRecipe(outputRef, outputName, ingredients));
            }
            if (reader.ReadInt32() != EndMarker)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the component cache file is damaged (no end marker)");
            }
            if (content.ReadByte() >= 0)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the component cache file is damaged (data after the end marker)");
            }
            if (!compressed.HasTrailer(content.Crc32, content.Length))
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the component cache file is truncated (no gzip trailer)");
            }
            return new HandbookComponentCacheReadResult(HandbookShardReadStatus.Ok, new HandbookComponentRecipes(key, collectibles, recipes), null);
        }
        catch (Exception ex)
        {
            return Fail(HandbookShardFormat.IsPassingIoError(ex) ? HandbookShardReadStatus.IoError : HandbookShardReadStatus.Corrupt,
                ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static int Index(string? text, Dictionary<string, int> table) => text is null ? 0 : table[text] + 1;

    private static void WriteRef(BinaryWriter writer, HandbookComponentRef reference, Dictionary<string, int> table)
    {
        writer.Write((byte)reference.Kind);
        writer.Write7BitEncodedInt(reference.Collectible + 1);
        writer.Write7BitEncodedInt(Index(reference.Code, table));
    }

    private static HandbookComponentRef? ReadRef(BinaryReader reader, List<string> strings, int collectibles)
    {
        byte kind = reader.ReadByte();
        int collectible = reader.Read7BitEncodedInt() - 1;
        if (!ReadIndex(reader, strings, out string? code) || kind > (byte)HandbookComponentRefKind.Page || collectible < -1 || collectible >= collectibles)
        {
            return null;
        }
        var reference = new HandbookComponentRef((HandbookComponentRefKind)kind, collectible, code);
        return IsValid(reference, collectibles) ? reference : null;
    }

    private static bool ReadString(BinaryReader reader, List<string> strings, out string? text) => ReadIndex(reader, strings, out text);

    private static bool ReadIndex(BinaryReader reader, List<string> strings, out string? text)
    {
        int index = reader.Read7BitEncodedInt();
        text = null;
        if (index < 0 || index > strings.Count)
        {
            return false;
        }
        text = index == 0 ? null : strings[index - 1];
        return true;
    }

    /// <summary>Whether <paramref name="reference"/> follows the format's rules over a table of <paramref name="collectibles"/> entries.</summary>
    internal static bool IsValid(HandbookComponentRef reference, int collectibles)
    {
        if (reference.Collectible < -1 || reference.Collectible >= collectibles)
        {
            return false;
        }
        return reference.Kind switch
        {
            HandbookComponentRefKind.None => reference.Collectible == -1,
            HandbookComponentRefKind.Collectible => reference.Collectible >= 0,
            HandbookComponentRefKind.Output => true,
            HandbookComponentRefKind.Page => reference.Collectible == -1 && !string.IsNullOrEmpty(reference.Code),
            _ => false,
        };
    }

    /// <summary>Throws <see cref="ArgumentException"/> when <paramref name="cache"/> cannot be written (see <see cref="Write"/>).</summary>
    private static void Validate(HandbookComponentRecipes cache)
    {
        if (cache.Recipes is null || cache.CollectibleCount < 0)
        {
            throw new ArgumentException("the cache has no recipe list or a negative collectible count", nameof(cache));
        }
        if (cache.CollectibleCount > MaxCount || cache.Recipes.Count > MaxCount)
        {
            throw new ArgumentException("the cache's collectible or recipe count is above " + MaxCount.ToString(CultureInfo.InvariantCulture),
                nameof(cache));
        }
        foreach (HandbookComponentRecipe recipe in cache.Recipes)
        {
            if (recipe?.Ingredients is null)
            {
                throw new ArgumentException("a missing recipe or ingredient list", nameof(cache));
            }
            if (recipe.Ingredients.Count > MaxCount)
            {
                throw new ArgumentException("a recipe with more than " + MaxCount.ToString(CultureInfo.InvariantCulture) + " ingredients",
                    nameof(cache));
            }
            Check(recipe.Output, cache.CollectibleCount);
            CheckText(recipe.OutputName);
            foreach ((HandbookComponentRef reference, string? name) in recipe.Ingredients)
            {
                Check(reference, cache.CollectibleCount);
                CheckText(name);
            }
        }
    }

    private static void Check(HandbookComponentRef reference, int collectibles)
    {
        if (!IsValid(reference, collectibles))
        {
            throw new ArgumentException("a reference that breaks the format's rules: " + reference, nameof(reference));
        }
        CheckText(reference.Code);
    }

    private static void CheckText(string? text)
    {
        if (text is not null && !HandbookValstacksFormat.IsWritableCode(text))
        {
            throw new ArgumentException("a string that is not valid UTF-16 (a lone surrogate)", nameof(text));
        }
    }

    private static HandbookComponentCacheReadResult Fail(HandbookShardReadStatus status, string error) => new(status, null, error);
}
