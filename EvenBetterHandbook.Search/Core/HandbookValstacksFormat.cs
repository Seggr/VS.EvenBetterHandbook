using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>The outcome of <see cref="HandbookValstacksFormat.Read"/> (statuses as for shards: <see cref="HandbookShardReadStatus"/>).</summary>
/// <param name="Status">What happened (<see cref="HandbookShardReadStatus.WrongOwner"/> is never returned).</param>
/// <param name="Cache">The cache when <paramref name="Status"/> is <see cref="HandbookShardReadStatus.Ok"/>, else null.</param>
/// <param name="Error">A short reason when the read failed (for the log), else null.</param>
public sealed record HandbookValstacksReadResult(HandbookShardReadStatus Status, HandbookValstacksCache? Cache, string? Error)
{
    /// <summary>Whether the cache was read.</summary>
    public bool Success => Status == HandbookShardReadStatus.Ok && Cache is not null;

    /// <summary>Whether the file itself is unusable and should be deleted (every failure except <see cref="HandbookShardReadStatus.IoError"/>).</summary>
    public bool ShouldDelete => Status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError);
}

/// <summary>
/// The file format of the meal recipe ingredient matching cache (<see cref="HandbookValstacksCache"/>; pure; DES-0003 step 2), stored in
/// the handbook cache's context directory next to the shards, in the same robust style as <see cref="HandbookShardFormat"/>.
/// <para>
/// Layout: uncompressed header = the magic <c>EBHV</c>, the format version (int32 LE), the context hash (uint64 LE); then a gzip stream
/// of <see cref="BinaryWriter"/> values: the matching key (uint64), the universe count (int32) and fingerprints (uint64 each), the
/// recipe count (int32), per recipe its code (length-prefixed UTF-8), ingredient count (int32), per ingredient its hash (uint64), match
/// count (int32) and per match the stack index as a 7-bit encoded delta from the previous one (the first from -1; always &gt; 0) and the
/// stack size (7-bit encoded int32); then the end marker <c>END!</c> (int32). The gzip stream must end with its complete trailer.
/// </para>
/// Writing to a temporary file and renaming it is the caller's job.
/// </summary>
public static class HandbookValstacksFormat
{
    /// <summary>The current format. Bump on any change of the layout or of what the stored matching means.</summary>
    public const int FormatVersion = 1;

    /// <summary>The file name in the context directory.</summary>
    public const string FileName = "recipe-valstacks.ebhvalstacks";

    /// <summary>
    /// The file name of the A Culinary Artillery pre-fill's matching cache (TODO-0025): the same format, its own matching key (the recipes
    /// are resolved by ACA's resolve, so their matches are kept apart from the meal / pie recipes').
    /// </summary>
    public const string AcaFileName = "recipe-valstacks-aca.ebhvalstacks";

    /// <summary>
    /// The file name of the matches of an unfinished build, next to the finished cache <paramref name="fileName"/>. The same layout with
    /// another magic (<c>EBHW</c>), so that neither is ever read as the other.
    /// </summary>
    public static string PartialFileName(string fileName) => Path.ChangeExtension(fileName, ".ebhvalpart");

    /// <summary>The header size in bytes: magic, format version, context hash.</summary>
    public const int HeaderSize = 16;

    /// <summary>
    /// Largest universe / recipe / match count accepted when reading (damage guard); <see cref="Write"/> refuses a cache that exceeds it.
    /// </summary>
    public const int MaxCount = 4_000_000;

    /// <summary>Largest ingredient count of one recipe accepted when reading (damage guard).</summary>
    public const int MaxIngredients = 4096;

    /// <summary>
    /// Largest capacity reserved up front from a count read from the file: a damaged count must not allocate more than the data that is
    /// actually there; lists grow past it as elements are read.
    /// </summary>
    private const int MaxInitialCapacity = 65536;

    private static readonly byte[] Magic = "EBHV"u8.ToArray();
    private static readonly byte[] PartialMagic = "EBHW"u8.ToArray();
    private const int EndMarker = 0x21444E45; // "END!"

    /// <summary>
    /// Writes <paramref name="cache"/> in context <paramref name="contextHash"/> to <paramref name="output"/> (left open). Throws
    /// <see cref="ArgumentException"/>, before writing anything, when the cache breaks the format's rules (a null universe, recipe list,
    /// recipe, ingredient list, ingredient or match list; a null, duplicate or not valid UTF-16 recipe code; duplicate universe
    /// fingerprints; more than <see cref="MaxCount"/> universe fingerprints or recipes; more than <see cref="MaxIngredients"/> ingredients
    /// in a recipe; a match outside the universe, matches not strictly
    /// ascending): such a cache must never be written. <paramref name="partial"/>: the matches of an unfinished build
    /// (<see cref="PartialFileName"/>).
    /// </summary>
    public static void Write(Stream output, ulong contextHash, HandbookValstacksCache cache, bool partial = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(cache);
        Validate(cache);
        Span<byte> header = stackalloc byte[HeaderSize];
        (partial ? PartialMagic : Magic).CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], contextHash);
        output.Write(header);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(gzip, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write(cache.MatchingKey);
        writer.Write(cache.Universe.Count);
        foreach (ulong fingerprint in cache.Universe)
        {
            writer.Write(fingerprint);
        }
        writer.Write(cache.Recipes.Count);
        foreach (HandbookValstacksRecipe recipe in cache.Recipes)
        {
            writer.Write(recipe.Code);
            writer.Write(recipe.Ingredients.Count);
            foreach (HandbookValstacksIngredient ingredient in recipe.Ingredients)
            {
                writer.Write(ingredient.Hash);
                writer.Write(ingredient.Matches.Count);
                int previous = -1;
                foreach (HandbookValstackMatch match in ingredient.Matches)
                {
                    writer.Write7BitEncodedInt(match.Stack - previous);
                    writer.Write7BitEncodedInt(match.StackSize);
                    previous = match.Stack;
                }
            }
        }
        writer.Write(EndMarker);
        writer.Flush();
    }

    /// <summary>
    /// Reads a cache written by <see cref="Write"/>, expecting <paramref name="expectedContextHash"/>. Never throws for anything the stream
    /// or its bytes do: a file cut anywhere (also inside the gzip trailer), with data after the end marker, or breaking the format's rules
    /// is <see cref="HandbookShardReadStatus.Corrupt"/>; only a null <paramref name="input"/> throws. A finished cache is not read as a
    /// <paramref name="partial"/> one, nor the other way round.
    /// </summary>
    public static HandbookValstacksReadResult Read(Stream input, ulong expectedContextHash, bool partial = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            int got = input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            if (got < 4 || !header[..4].SequenceEqual(partial ? PartialMagic : Magic))
            {
                return Fail(HandbookShardReadStatus.NotAShard, "not an EvenBetterHandbook recipe cache file");
            }
            if (got < 8)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the recipe cache header is truncated");
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (version != FormatVersion)
            {
                return Fail(HandbookShardReadStatus.WrongVersion, "recipe cache format " + version.ToString(CultureInfo.InvariantCulture)
                    + ", expected " + FormatVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (got < HeaderSize)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the recipe cache header is truncated");
            }
            if (BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != expectedContextHash)
            {
                return Fail(HandbookShardReadStatus.WrongContext, "the recipe cache belongs to another context");
            }
            var compressed = new HandbookShardFormat.TrailerTrackingStream(input);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var content = new HandbookShardFormat.ChecksumReadStream(gzip);
            using var reader = new BinaryReader(content, new UTF8Encoding(false, true), leaveOpen: true);
            ulong key = reader.ReadUInt64();
            int universeCount = reader.ReadInt32();
            if (universeCount < 0 || universeCount > MaxCount)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad universe count " + universeCount.ToString(CultureInfo.InvariantCulture));
            }
            var universe = new List<ulong>(Math.Min(universeCount, MaxInitialCapacity));
            var seen = new HashSet<ulong>();
            for (int i = 0; i < universeCount; i++)
            {
                ulong fingerprint = reader.ReadUInt64();
                universe.Add(fingerprint);
                if (!seen.Add(fingerprint))
                {
                    return Fail(HandbookShardReadStatus.Corrupt, "a duplicate universe fingerprint");
                }
            }
            int recipeCount = reader.ReadInt32();
            if (recipeCount < 0 || recipeCount > MaxCount)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad recipe count " + recipeCount.ToString(CultureInfo.InvariantCulture));
            }
            var recipes = new List<HandbookValstacksRecipe>(Math.Min(recipeCount, MaxInitialCapacity));
            var codes = new HashSet<string>(StringComparer.Ordinal);
            for (int r = 0; r < recipeCount; r++)
            {
                string code = reader.ReadString();
                if (!codes.Add(code))
                {
                    return Fail(HandbookShardReadStatus.Corrupt, "a duplicate recipe code");
                }
                int ingredientCount = reader.ReadInt32();
                if (ingredientCount < 0 || ingredientCount > MaxIngredients)
                {
                    return Fail(HandbookShardReadStatus.Corrupt, "bad ingredient count " + ingredientCount.ToString(CultureInfo.InvariantCulture));
                }
                var ingredients = new HandbookValstacksIngredient[ingredientCount];
                for (int i = 0; i < ingredientCount; i++)
                {
                    ulong hash = reader.ReadUInt64();
                    int matchCount = reader.ReadInt32();
                    if (matchCount < 0 || matchCount > universeCount)
                    {
                        return Fail(HandbookShardReadStatus.Corrupt, "bad match count " + matchCount.ToString(CultureInfo.InvariantCulture));
                    }
                    var matches = new List<HandbookValstackMatch>(Math.Min(matchCount, MaxInitialCapacity));
                    long previous = -1;
                    for (int m = 0; m < matchCount; m++)
                    {
                        int delta = reader.Read7BitEncodedInt();
                        int size = reader.Read7BitEncodedInt();
                        long stack = previous + delta;
                        if (delta <= 0 || stack >= universeCount)
                        {
                            return Fail(HandbookShardReadStatus.Corrupt, "a match outside the universe");
                        }
                        matches.Add(new HandbookValstackMatch((int)stack, size));
                        previous = stack;
                    }
                    ingredients[i] = new HandbookValstacksIngredient(hash, matches);
                }
                recipes.Add(new HandbookValstacksRecipe(code, ingredients));
            }
            if (reader.ReadInt32() != EndMarker)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the recipe cache file is damaged (no end marker)");
            }
            if (content.ReadByte() >= 0)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the recipe cache file is damaged (data after the end marker)");
            }
            if (!compressed.HasTrailer(content.Crc32, content.Length))
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the recipe cache file is truncated (no gzip trailer)");
            }
            return new HandbookValstacksReadResult(HandbookShardReadStatus.Ok, new HandbookValstacksCache(key, universe, recipes), null);
        }
        catch (Exception ex)
        {
            return Fail(HandbookShardFormat.IsPassingIoError(ex) ? HandbookShardReadStatus.IoError : HandbookShardReadStatus.Corrupt,
                ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>Throws <see cref="ArgumentException"/> when <paramref name="cache"/> cannot be written (see <see cref="Write"/>).</summary>
    private static void Validate(HandbookValstacksCache cache)
    {
        if (cache.Universe is null || cache.Recipes is null)
        {
            throw new ArgumentException("the cache has no universe or no recipe list", nameof(cache));
        }
        if (cache.Universe.Count > MaxCount || cache.Recipes.Count > MaxCount)
        {
            throw new ArgumentException("the cache's universe or recipe count is above " + MaxCount.ToString(CultureInfo.InvariantCulture),
                nameof(cache));
        }
        var universe = new HashSet<ulong>();
        foreach (ulong fingerprint in cache.Universe)
        {
            if (!universe.Add(fingerprint))
            {
                throw new ArgumentException("the universe holds a fingerprint twice", nameof(cache));
            }
        }
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookValstacksRecipe recipe in cache.Recipes)
        {
            if (recipe?.Code is null || !codes.Add(recipe.Code))
            {
                throw new ArgumentException("a recipe without a code or a duplicate recipe code", nameof(cache));
            }
            if (!IsWritableCode(recipe.Code))
            {
                throw new ArgumentException("a recipe code that is not valid UTF-16 (a lone surrogate)", nameof(cache));
            }
            if (recipe.Ingredients is null)
            {
                throw new ArgumentException("no ingredient list in recipe " + recipe.Code, nameof(cache));
            }
            if (recipe.Ingredients.Count > MaxIngredients)
            {
                throw new ArgumentException("too many ingredients in recipe " + recipe.Code, nameof(cache));
            }
            foreach (HandbookValstacksIngredient ingredient in recipe.Ingredients)
            {
                if (ingredient?.Matches is null)
                {
                    throw new ArgumentException("a missing ingredient or ingredient match list in recipe " + recipe.Code, nameof(cache));
                }
                int previous = -1;
                foreach (HandbookValstackMatch match in ingredient.Matches)
                {
                    if (match.Stack <= previous || match.Stack >= cache.Universe.Count)
                    {
                        throw new ArgumentException("the matches of recipe " + recipe.Code + " are not ascending inside the universe", nameof(cache));
                    }
                    previous = match.Stack;
                }
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="code"/> can be written as a recipe code: well-formed UTF-16 (no lone surrogate), which the strict UTF-8
    /// encoding of <see cref="Write"/> requires.
    /// </summary>
    internal static bool IsWritableCode(string code)
    {
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (char.IsHighSurrogate(c) && i + 1 < code.Length && char.IsLowSurrogate(code[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }

    private static HandbookValstacksReadResult Fail(HandbookShardReadStatus status, string error) => new(status, null, error);
}
