using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Collects items and hands them on in batches of <see cref="Size"/> (pure). The batch list passed to the sink is reused: the sink must
/// copy what it keeps (the indexer's <c>Enqueue</c> does).
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed class HandbookBatcher<T>
{
    private readonly List<T> batch;
    private readonly Action<IReadOnlyList<T>> sink;

    /// <summary>A batcher of <paramref name="size"/> (at least 1) items per batch.</summary>
    public HandbookBatcher(int size, Action<IReadOnlyList<T>> sink)
    {
        Size = Math.Max(1, size);
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        batch = new List<T>(Math.Min(Size, 4096));
    }

    /// <summary>Items per batch.</summary>
    public int Size { get; }

    /// <summary>Items waiting for the next batch.</summary>
    public int Count => batch.Count;

    /// <summary>Batches handed on so far.</summary>
    public int Batches { get; private set; }

    /// <summary>Adds <paramref name="item"/>; hands the batch on when it is full. Returns whether a batch was handed on.</summary>
    public bool Add(T item)
    {
        batch.Add(item);
        if (batch.Count < Size)
        {
            return false;
        }
        Flush();
        return true;
    }

    /// <summary>Hands on the waiting items (nothing when empty). Returns whether a batch was handed on.</summary>
    public bool Flush()
    {
        if (batch.Count == 0)
        {
            return false;
        }
        try
        {
            sink(batch);
            Batches++;
        }
        finally
        {
            batch.Clear();
        }
        return true;
    }

    /// <summary>Drops the waiting items.</summary>
    public void Clear() => batch.Clear();
}
