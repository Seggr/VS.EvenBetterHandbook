using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using EvenBetterHandbook.Core;
using Vintagestory.API.Datastructures;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// Collectible tags as load-independent text for the component cache key (TODO-0035): a <see cref="TagSet"/> holds tag handles, numbered
/// by the registry in registration order (different on every server start), so the key names them instead (<see cref="HandbookTagNames"/>).
/// <see cref="Create"/> reads the handle-to-name table once from the client's collectible tag registry: one
/// <c>SlowEnumerateTagNames</c> over a set of every possible handle (the registry walks its dictionary once), then each name's handle.
/// A set's handles are read through the public <see cref="TagSet.ToBytes"/> (count, then the handles, little endian). One instance per
/// key computation; not thread safe.
/// </summary>
internal sealed class HandbookTagTable
{
    private readonly HandbookTagNames names;
    private readonly MemoryStream buffer = new();
    private readonly BinaryWriter writer;

    private HandbookTagTable(HandbookTagNames names)
    {
        this.names = names;
        writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
    }

    /// <summary>Tag handles that had no name (each occurrence counts; it should not happen).</summary>
    public int Unknown => names.Unknown;

    /// <summary>The number of tags named.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Reads the handle-to-name table of <paramref name="registry"/> (the client's collectible tag registry, filled from the server's
    /// list before the world loads and unchanged afterwards). Throws what the registry throws (no cache key then).
    /// </summary>
    public static HandbookTagTable Create(ITagRegistry<TagSet> registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var table = new Dictionary<ushort, string>();
        var result = new HandbookTagTable(new HandbookTagNames(table));
        foreach (string name in registry.SlowEnumerateTagNames(EveryHandle()))
        {
            if (name is null || registry.TryCreateTagSet(out TagSet one, (IEnumerable<string>)new[] { name }) != TagRegistryError.None)
            {
                continue;
            }
            ushort[] handles = result.Handles(one);
            if (handles.Length == 1)
            {
                table.TryAdd(handles[0], name);
            }
        }
        result.Count = table.Count;
        return result;
    }

    /// <summary>The canonical text of <paramref name="set"/> (<see cref="HandbookTagNames.Set"/>), e.g. <c>hide,leather</c>.</summary>
    public string Set(TagSet set) => set.IsEmpty ? "" : names.Set(Handles(set));

    /// <summary>The canonical text of <paramref name="condition"/> (<see cref="HandbookTagNames.Condition"/>).</summary>
    public string Condition(ComplexTagCondition<TagSet> condition)
    {
        if (condition.conditions is not { } conditions)
        {
            return names.Condition(null, condition.isDisjunctive);
        }
        var list = new List<(ushort[]?, ushort[]?)>(conditions.Length);
        foreach (ComplexTagCondition<TagSet>.Condition c in conditions)
        {
            list.Add((Handles(c.RequiredTags), Handles(c.ForbiddenTags)));
        }
        return names.Condition(list, condition.isDisjunctive);
    }

    /// <summary>The handles of <paramref name="set"/>, read through its public serialization.</summary>
    private ushort[] Handles(TagSet set)
    {
        if (set.IsEmpty)
        {
            return Array.Empty<ushort>();
        }
        buffer.SetLength(0);
        set.ToBytes(writer);
        writer.Flush();
        ReadOnlySpan<byte> bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        if (bytes.Length < 2 + 2 * count)
        {
            throw new InvalidDataException("a tag set serialized " + bytes.Length + " bytes for " + count + " tags");
        }
        var handles = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            handles[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(2 + 2 * i));
        }
        return handles;
    }

    /// <summary>A tag set of every handle but 0 (the registry's handles start above its sentinels 0 and 1), made with <see cref="TagSet.FromBytes"/>.</summary>
    private static TagSet EveryHandle()
    {
        using var stream = new MemoryStream(2 + 2 * ushort.MaxValue);
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(ushort.MaxValue);
            for (int handle = 1; handle <= ushort.MaxValue; handle++)
            {
                w.Write((ushort)handle);
            }
        }
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        return TagSet.FromBytes(reader);
    }
}
