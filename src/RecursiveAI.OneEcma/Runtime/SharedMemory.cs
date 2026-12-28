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
        _waits = new WaitList();
    }

    /// <summary>
    /// The same data block at another length, for a host's second SharedArrayBuffer over it: the wait lists and the critical section
    /// are the block's, so a wait on one buffer is woken through the other.
    /// </summary>
    internal SharedBlock(SharedBlock whole, int length)
    {
        Bytes = whole.Bytes;
        _length = length;
        _waits = whole._waits;
    }

    private readonly WaitList _waits;

    private sealed class WaitList
    {
        internal readonly object Gate = new();
        internal readonly List<SharedWaiter> Waiters = [];
        internal bool Multi;
    }

    /// <summary>The bytes; as long as the maximum length for a growable buffer.</summary>
    internal byte[] Bytes { get; }

    /// <summary>The monitor of 29.8 (the critical section of the wait lists, and of every Atomics read-modify-write on this block).</summary>
    internal object Gate => _waits.Gate;

    /// <summary>Waiting agents in the order they began waiting; guarded by <see cref="Gate"/>.</summary>
    internal List<SharedWaiter> Waiters => _waits.Waiters;

    /// <summary>True once the block has been handed to another engine; from then on waits use real time and cross-engine wake-ups.</summary>
    internal bool Multi => Volatile.Read(ref _waits.Multi);

    internal void MarkMulti() => Volatile.Write(ref _waits.Multi, true);

    /// <summary>The current length in bytes.</summary>
    internal int Length => Volatile.Read(ref _length);

    /// <summary>
    /// What the length <c>grow</c> is given has to be a multiple of: 1, or the page size for a host's block that grows by pages. It is
    /// the block's, so every agent's buffer over it is held to it.
    /// </summary>
    internal int GrowthStep { get; set; } = 1;

    /// <summary>Adds bytes if the new length is no more than <paramref name="limit"/> and the block holds it, as one step.</summary>
    internal bool TryAdd(int delta, long limit, out int previous)
    {
        lock (Gate)
        {
            previous = _length;
            if (delta > Math.Min(limit, Bytes.Length) - previous)
            {
                return false;
            }

            Volatile.Write(ref _length, previous + delta);
            return true;
        }
    }

    /// <summary>SharedArrayBuffer.prototype.grow: lengths only increase (25.2.5.3 step 7).</summary>
    internal void Grow(int newLength)
    {
        // Whatever a buffer's maxByteLength says, the length never passes the bytes there are.
        if (newLength > Bytes.Length)
        {
            throw Errors.Range("SharedArrayBuffer.prototype.grow: Invalid length parameter");
        }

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
