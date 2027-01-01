namespace RecursiveAI.OneEcma.Syntax;

/// <summary>Something a prepared source keeps to save work later and can let go of when memory is short.</summary>
internal interface IReleasable
{
    /// <summary>Lets go of it. Safe from any thread at any time; takes no lock, allocates nothing and does not throw.</summary>
    void Release();
}

// Every releasable of the process that is still alive. One is listed when it is made and held weakly, so that it goes with its
// source and the functions made from it. The list is changed only under the gate and read without it: an entry that is taken out
// keeps its link to the rest, so a reader on it goes on. Nothing here has an initializer, so that releasing runs no type
// initializer, which could allocate.
internal static class Releasables
{
    private static Listed? s_listed;
    private static int s_count;
    private static int s_pruneAt;

    private sealed class Listed(IReleasable item, Listed? next)
    {
        internal readonly WeakReference<IReleasable> Item = new(item);
        internal Listed? Next = next;
    }

    private static class Gate
    {
        internal static readonly Lock Lock = new();
    }

    internal static void List(IReleasable item)
    {
        lock (Gate.Lock)
        {
            if (s_count >= s_pruneAt)
            {
                Prune();
            }

            Volatile.Write(ref s_listed, new Listed(item, s_listed));
            s_count++;
        }
    }

    // Takes out the entries of items that are gone. Done again only once the list has doubled, so listing stays cheap.
    private static void Prune()
    {
        Listed? previous = null;
        for (Listed? entry = s_listed; entry is not null; entry = entry.Next)
        {
            if (entry.Item.TryGetTarget(out _))
            {
                previous = entry;
                continue;
            }

            if (previous is null)
            {
                Volatile.Write(ref s_listed, entry.Next);
            }
            else
            {
                Volatile.Write(ref previous.Next, entry.Next);
            }

            s_count--;
        }

        s_pruneAt = Math.Max(64, s_count * 2);
    }

    internal static void ReleaseAll()
    {
        for (Listed? entry = Volatile.Read(ref s_listed); entry is not null; entry = Volatile.Read(ref entry.Next))
        {
            if (entry.Item.TryGetTarget(out IReleasable? item))
            {
                item.Release();
            }
        }
    }
}
