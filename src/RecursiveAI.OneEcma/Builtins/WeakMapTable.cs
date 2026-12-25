using System.Runtime.InteropServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The entries of one <c>WeakMap</c>. Each key holds its own value through ordinary references, and the map holds weak handles to
/// those holders so that its finalizer can clear them when it dies. A
/// <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey, TValue}"/> cannot be used: when values lead to further keys,
/// the .NET collector follows such a chain of its entries in quadratic time, with every thread stopped.
/// <para>
/// An entry dies with its key. It also goes when the map dies, unless its value leads back to the map: the key keeps the value,
/// and so the map, as <c>ConditionalWeakTable</c> does too.
/// </para>
/// </summary>
internal sealed class WeakMapTable
{
    private static long _lastId;

    // What a key knows this map by: a number, so that the key does not keep the map alive.
    private readonly long _id = Interlocked.Increment(ref _lastId);

    // Made with the first entry, so that an empty map costs no finalization.
    private Holders? _holders;

    // A well-known symbol is shared by every engine of the process, so nothing of one engine may be kept on it.
    private Dictionary<JsSymbol, JsValue>? _permanent;

    private static bool Permanent(object key) => key is JsSymbol s && WellKnown.Contains(s);

    private static object? Slot(object key) => key is JsObject o ? o.WeakData : ((JsSymbol)key).WeakData;

    internal bool TryGetValue(object key, out JsValue value)
    {
        bool found;
        if (Permanent(key))
        {
            value = default;
            found = _permanent is not null && _permanent.TryGetValue((JsSymbol)key, out value);
        }
        else if (Slot(key) is KeyData data)
        {
            found = data.TryGetValue(_id, out value);
        }
        else
        {
            value = default;
            found = false;
        }

        // The finalizer must not clear the entry while it is being read.
        GC.KeepAlive(this);
        return found;
    }

    /// <summary>Adds or replaces the entry of <paramref name="key"/>. A new entry is billed like a Map entry.</summary>
    internal void Set(object key, JsValue value)
    {
        if (!TryGetValue(key, out _))
        {
            // Before anything changes: the memory limit may end the run here.
            Agent.CurrentOrNull?.Alloc(80);
        }

        if (Permanent(key))
        {
            (_permanent ??= [])[(JsSymbol)key] = value;
            return;
        }

        KeyData data = key is JsObject o ? KeyData.Of(ref o.WeakData) : KeyData.Of((JsSymbol)key);
        if (!data.TryReplace(_id, value))
        {
            // The handle first: an entry the finalizer does not know of would outlive the map.
            (_holders ??= new Holders(_id)).Add(data);
            data.Add(_id, value);
        }

        GC.KeepAlive(this);
    }

    internal bool Remove(object key)
    {
        bool removed = Permanent(key)
            ? _permanent is not null && _permanent.Remove((JsSymbol)key)
            : Slot(key) is KeyData data && data.Remove(_id);
        GC.KeepAlive(this);
        return removed;
    }

    /// <summary>The weak handles to the keys' holders, one for each pair of this map and a key that ever had an entry.</summary>
    private sealed class Holders(long id)
    {
        private GCHandle[] _handles = new GCHandle[4];
        private int _count;
        private bool _finalized;

        // A host's finalizer can bring a dead map back, also while this object's finalizer is running: hence the lock.
        internal void Add(KeyData data)
        {
            lock (this)
            {
                if (_count == _handles.Length)
                {
                    Compact();
                }

                _handles[_count] = GCHandle.Alloc(data, GCHandleType.Weak);
                _count++;
                if (_finalized)
                {
                    _finalized = false;
                    GC.ReRegisterForFinalize(this);
                }
            }
        }

        // Drops the handles of keys that have died, and doubles the room if more than half are still in use.
        private void Compact()
        {
            int live = 0;
            for (int i = 0; i < _count; i++)
            {
                if (_handles[i].Target is null)
                {
                    _handles[i].Free();
                }
                else
                {
                    _handles[live++] = _handles[i];
                }
            }

            Array.Clear(_handles, live, _count - live);
            _count = live;
            if (live > _handles.Length / 2)
            {
                Array.Resize(ref _handles, _handles.Length * 2);
            }
        }

        // Runs on the finalizer thread, while the keys' engines may be running: see KeyData.Clear. Nothing here allocates, and an
        // exception would end the process.
        ~Holders()
        {
            lock (this)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (_handles[i].Target is KeyData data)
                    {
                        data.Clear(id);
                    }

                    _handles[i].Free();
                }

                _count = 0;
                _finalized = true;
            }
        }
    }
}

/// <summary>
/// The <c>WeakMap</c> values held by one key: the first in fields of its own, further ones in a dictionary that goes when it empties.
/// A map keeps its place for as long as it lives, also after <c>delete</c>, so there is one handle per map and key. The key keeps
/// this holder for good.
/// <para>
/// Threads: an object key belongs to one engine, which alone reads and adds; the finalizer of a dead map only removes that map's
/// place, which the engine no longer touches. The first place is handed over by writing the map number last, and the dictionary is
/// reached under a lock on this holder. A symbol can be handed to engines on several threads: see <see cref="SharedKeyData"/>.
/// </para>
/// </summary>
internal class KeyData
{
    // The first place: the map's number, negated after delete, or 0 when free.
    private long _map;
    private JsValue _value;

    // Null, the ChildRoot, or the further places (which then carry the ChildRoot). Written under a lock on this holder.
    private object? _more;

    /// <summary>The key's <see cref="JsObject.ChildRoot"/>, which shares the object's field.</summary>
    internal Shape? ChildRoot
    {
        get
        {
            // Read once: the finalizer may replace the places with the root they carry.
            object? more = Volatile.Read(ref _more);
            return more as Shape ?? (more as Further)?.ChildRoot;
        }

        set
        {
            lock (this)
            {
                if (_more is Further places)
                {
                    places.ChildRoot = value;
                }
                else
                {
                    _more = value;
                }
            }
        }
    }

    /// <summary>The number of maps that have a place here.</summary>
    internal int Places
    {
        get
        {
            lock (this)
            {
                return (_map == 0 ? 0 : 1) + (_more is Further places ? places.Count : 0);
            }
        }
    }

    /// <summary>True while a dictionary for further places is kept.</summary>
    internal bool HasFurtherPlaces => Volatile.Read(ref _more) is Further;

    /// <summary>The data in an object's field, made if it is not there yet.</summary>
    internal static KeyData Of(ref object? slot)
    {
        if (slot is not KeyData data)
        {
            data = new KeyData();

            // An object that is a prototype already keeps its shape root here.
            if (slot is Shape root)
            {
                data.ChildRoot = root;
            }

            slot = data;
        }

        return data;
    }

    /// <summary>The data of a symbol, made if it is not there yet; engines on several threads may ask at once.</summary>
    internal static KeyData Of(JsSymbol symbol)
    {
        if (symbol.WeakData is KeyData data)
        {
            return data;
        }

        var made = new SharedKeyData();
        return Interlocked.CompareExchange(ref symbol.WeakData, made, null) as KeyData ?? made;
    }

    internal bool TryGetValue(long map, out JsValue value)
    {
        if (this is SharedKeyData)
        {
            lock (this)
            {
                return Read(map, out value);
            }
        }

        return Read(map, out value);
    }

    /// <summary>Stores the value in the map's place; false when the map has none yet.</summary>
    internal bool TryReplace(long map, JsValue value)
    {
        if (this is SharedKeyData)
        {
            lock (this)
            {
                return Replace(map, value);
            }
        }

        return Replace(map, value);
    }

    /// <summary>Gives the map, which has none, a place.</summary>
    internal void Add(long map, JsValue value)
    {
        if (this is SharedKeyData)
        {
            lock (this)
            {
                Insert(map, value);
            }
        }
        else
        {
            Insert(map, value);
        }
    }

    internal bool Remove(long map)
    {
        if (this is SharedKeyData)
        {
            lock (this)
            {
                return Delete(map);
            }
        }

        return Delete(map);
    }

    /// <summary>Frees the place of a map that has died. Called on the finalizer thread.</summary>
    internal void Clear(long map)
    {
        if (this is SharedKeyData)
        {
            lock (this)
            {
                Free(map);
            }
        }
        else
        {
            Free(map);
        }
    }

    private bool Read(long map, out JsValue value)
    {
        long first = Volatile.Read(ref _map);
        if (first == map || first == -map)
        {
            value = _value;
            return first == map;
        }

        if (Volatile.Read(ref _more) is Further)
        {
            lock (this)
            {
                if (_more is Further places && places.TryGetValue(map, out Entry entry))
                {
                    value = entry.Value;
                    return entry.Present;
                }
            }
        }

        value = default;
        return false;
    }

    private bool Replace(long map, JsValue value)
    {
        long first = Volatile.Read(ref _map);
        if (first == map || first == -map)
        {
            _value = value;
            Volatile.Write(ref _map, map);
            return true;
        }

        if (Volatile.Read(ref _more) is Further)
        {
            lock (this)
            {
                if (_more is Further places && places.ContainsKey(map))
                {
                    places[map] = new Entry(value, true);
                    return true;
                }
            }
        }

        return false;
    }

    private void Insert(long map, JsValue value)
    {
        if (Volatile.Read(ref _map) == 0)
        {
            _value = value;
            Volatile.Write(ref _map, map);
            return;
        }

        lock (this)
        {
            if (_more is not Further places)
            {
                places = new Further { ChildRoot = (Shape?)_more };
                _more = places;
            }

            places.Add(map, new Entry(value, true));
            places.Peak = Math.Max(places.Peak, places.Count);
        }
    }

    private bool Delete(long map)
    {
        long first = Volatile.Read(ref _map);
        if (first == map || first == -map)
        {
            _value = default;
            Volatile.Write(ref _map, -map);
            return first == map;
        }

        if (Volatile.Read(ref _more) is Further)
        {
            lock (this)
            {
                if (_more is Further places && places.TryGetValue(map, out Entry entry))
                {
                    places[map] = default;
                    return entry.Present;
                }
            }
        }

        return false;
    }

    private void Free(long map)
    {
        long first = Volatile.Read(ref _map);
        if (first == map || first == -map)
        {
            _value = default;
            Volatile.Write(ref _map, 0);
            return;
        }

        lock (this)
        {
            if (_more is not Further places || !places.Remove(map))
            {
                return;
            }

            if (places.Count == 0)
            {
                _more = places.ChildRoot;
            }
            else if (places.Count < places.Peak / 4)
            {
                // The room that many dead maps leave behind is given back.
                try
                {
                    places.TrimExcess();
                    places.Peak = places.Count;
                }
                catch (OutOfMemoryException)
                {
                    // The room stays; an exception here would end the process.
                }
            }
        }
    }

    private readonly record struct Entry(JsValue Value, bool Present);

    private sealed class Further : Dictionary<long, Entry>
    {
        internal Shape? ChildRoot;
        internal int Peak;
    }
}

/// <summary>
/// The holder of a symbol. A host can give one symbol to engines that run on different threads, each with maps of its own, so every
/// use of it takes the lock.
/// </summary>
internal sealed class SharedKeyData : KeyData;
