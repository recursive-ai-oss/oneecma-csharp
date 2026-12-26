namespace RecursiveAI.OneEcma;

/// <summary>
/// The memory behind a SharedArrayBuffer (ECMA-262 25.2, 6.2.9 Shared Data Block), held by every engine whose buffer came from the same
/// block through structured clone. It owns the bytes, the current length of a growable buffer and the wait lists of Atomics.wait and
/// Atomics.waitAsync (29.8 WaiterList Records), all guarded by one monitor.
/// </summary>
internal sealed class SharedBlock
{
    private int _length;

    internal SharedBlock(byte[] bytes, int length)
    {
        Bytes = bytes;
        _length = length;
    }

    /// <summary>The bytes; as long as the maximum length for a growable buffer.</summary>
    internal byte[] Bytes { get; }

    /// <summary>The monitor of 29.8 (the critical section of the wait lists, and of every Atomics read-modify-write on this block).</summary>
    internal object Gate { get; } = new();

    /// <summary>Waiting agents in the order they began waiting; guarded by <see cref="Gate"/>.</summary>
    internal List<SharedWaiter> Waiters { get; } = [];

    /// <summary>True once the block has been handed to another engine; from then on waits use real time and cross-engine wake-ups.</summary>
    internal bool Multi => Volatile.Read(ref _multi);

    private bool _multi;

    internal void MarkMulti() => Volatile.Write(ref _multi, true);

    /// <summary>The current length in bytes.</summary>
    internal int Length => Volatile.Read(ref _length);

    /// <summary>SharedArrayBuffer.prototype.grow: lengths only increase (25.2.5.3 step 7).</summary>
    internal void Grow(int newLength)
    {
        lock (Gate)
        {
            if (newLength > _length)
            {
                Volatile.Write(ref _length, newLength);
            }
        }
    }
}

/// <summary>An agent waiting on one location of a shared block (a Waiter Record, 29.8 / 25.4.3.14).</summary>
internal sealed class SharedWaiter
{
    internal SharedWaiter(SharedBlock block, int byteIndex, Agent agent, PromiseObject? promise, double deadline)
    {
        Block = block;
        ByteIndex = byteIndex;
        Agent = agent;
        Promise = promise;
        Deadline = deadline;
    }

    internal SharedBlock Block { get; }

    internal int ByteIndex { get; }

    internal Agent Agent { get; }

    /// <summary>The realm that began the wait.</summary>
    internal Realm? Realm { get; init; }

    /// <summary>The promise of an Atomics.waitAsync waiter; null for a blocking Atomics.wait.</summary>
    internal PromiseObject? Promise { get; }

    /// <summary>Host monotonic milliseconds at which the wait times out; infinity for none.</summary>
    internal double Deadline { get; set; }

    /// <summary>Set under the block's gate when Atomics.notify removed this waiter.</summary>
    internal bool Notified { get; set; }
}
