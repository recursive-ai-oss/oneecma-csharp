using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Used when <see cref="EngineLimits.BoundWrapperChains"/> is set: which changed wrappers are held only through their realm's weak
/// table, and which are held strongly for now.
/// <para>
/// The weak table is what lets a wrapper live exactly as long as its .NET object. But when what script put on one wrapper leads, through
/// the host's own references, to the object of another one, and so on, the .NET collector follows that chain one link per pass over every
/// such table entry, with every thread stopped: quadratic in its length. The engine cannot see the host's references, so it cannot find
/// the chains. Instead it makes sure that few links in a row are ever weak: past <see cref="AllWeak"/> changed wrappers, they are taken
/// in blocks of <see cref="Block"/> neighbours, and each block is held strongly with probability 1/2, drawn again after every full
/// collection. A wrapper held strongly is marked from the start, which cuts the chain there, so a collection takes a number of passes
/// that grows with the logarithm of the chain length. The draw uses identity hashes, which script cannot observe, so it cannot aim its
/// links at the weak blocks.
/// </para>
/// <para>
/// Held does not mean kept for good: an object the host has dropped is collected after a later draw makes its wrapper weak again. Objects
/// that only lead to each other need to be weak at the same time, which is why neighbours are drawn together, and the blocks start
/// elsewhere each time. A large group of dropped objects that all lead to each other stays until the realm is released; that price is
/// why this is off unless a host asks for it.
/// </para>
/// Nothing here is observable by script except when a <c>WeakRef</c> is found dead, which the host's collection points decide.
/// </summary>
internal sealed class WrapperRetention(ScriptEngine engine)
{
    /// <summary>Up to this many changed wrappers are all weak.</summary>
    internal const int AllWeak = 64;

    /// <summary>The number of neighbours, in the order they changed, that are weak or held together.</summary>
    internal const int Block = 8;

    private struct Entry
    {
        internal WeakReference<JsHostObject> Weak;

        internal JsRealm Realm;

        // Set while the wrapper is held strongly: it is then in its realm's strong table instead of the weak one.
        internal JsHostObject? Held;

        internal readonly JsHostObject? Wrapper => Held ?? (Weak.TryGetTarget(out JsHostObject? w) ? w : null);
    }

    private Entry[] _entries = new Entry[16];
    private int _count;
    private int _fullCollections = GC.CollectionCount(GC.MaxGeneration);
    private uint _draw;

    // The block new wrappers are joining: how many it has, and whether it is weak.
    private int _joined;
    private bool _joiningWeak;

    /// <summary>A remembered wrapper got its first state of its own. False: it is no wrapper of this engine.</summary>
    internal bool Changed(JsHostObject wrapper)
    {
        if (engine.RealmRemembering(wrapper) is not { } realm)
        {
            return false;
        }

        Add(realm, wrapper);
        return true;
    }

    /// <summary>Takes on a wrapper that has state of its own; the weak table of its realm holds it.</summary>
    internal void Add(JsRealm realm, JsHostObject wrapper)
    {
        Tick();
        if (_count == _entries.Length)
        {
            // Drop the dead before growing: objects that die young must not make the list long.
            Compact(null);
            if (_count > _entries.Length / 2)
            {
                Array.Resize(ref _entries, _entries.Length * 2);
            }
        }

        ref Entry e = ref _entries[_count++];
        e = new Entry { Weak = new WeakReference<JsHostObject>(wrapper), Realm = realm };
        if (_count > AllWeak)
        {
            if (_joined++ % Block == 0)
            {
                _joiningWeak = DrawnWeak(wrapper);
            }

            if (!_joiningWeak)
            {
                Hold(ref e, wrapper);
            }
        }
    }

    /// <summary>Draws again if there was a full collection since the last draw.</summary>
    internal void Tick()
    {
        int full = GC.CollectionCount(GC.MaxGeneration);
        if (full != _fullCollections)
        {
            _fullCollections = full;
            Redraw();
        }
    }

    /// <summary>Lets go of everything belonging to a realm that no longer remembers wrappers.</summary>
    internal void Forget(JsRealm realm) => Compact(realm);

    private void Redraw()
    {
        Compact(null);
        _draw++;
        int n = _count;
        int start = (int)(_draw % (uint)Block);
        bool blockWeak = true;
        bool drawn = false;
        for (int i = 0; i < n; i++)
        {
            ref Entry e = ref _entries[i];
            if (e.Wrapper is not { } wrapper)
            {
                continue;
            }

            if (!drawn || (i + start) % Block == 0)
            {
                blockWeak = DrawnWeak(wrapper);
                drawn = true;
            }

            bool weak = n <= AllWeak || blockWeak;
            if (weak && e.Held is not null)
            {
                e.Realm.HoldWeakly(wrapper);
                e.Held = null;
            }
            else if (!weak && e.Held is null)
            {
                Hold(ref e, wrapper);
            }
        }
    }

    private static void Hold(ref Entry e, JsHostObject wrapper)
    {
        e.Held = wrapper;
        e.Realm.HoldStrongly(wrapper);
    }

    // Removes the dead, the wrappers another one has replaced for their object, and those of the released realm.
    private void Compact(JsRealm? released)
    {
        int live = 0;
        for (int i = 0; i < _count; i++)
        {
            Entry e = _entries[i];
            if (!ReferenceEquals(e.Realm, released) && e.Wrapper is { } wrapper && e.Realm.Remembers(wrapper))
            {
                _entries[live++] = e;
            }
        }

        Array.Clear(_entries, live, _count - live);
        _count = live;
    }

    private bool DrawnWeak(JsHostObject wrapper)
    {
        uint x = (uint)RuntimeHelpers.GetHashCode(wrapper) + (_draw * 0x9E3779B9u);
        x = (x ^ (x >> 16)) * 0x85EBCA6Bu;
        x = (x ^ (x >> 13)) * 0xC2B2AE35u;
        return ((x ^ (x >> 16)) >> 31) != 0;
    }
}
