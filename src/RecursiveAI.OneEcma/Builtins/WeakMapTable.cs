using System.Runtime.CompilerServices;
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
/// <para>
/// That would keep a released realm in memory for as long as a long-lived object is a key in one of its maps. So the maps of a
/// released realm hold their entries themselves, in an ordinary dictionary from a token of the key to the value: no key leads to such
/// a map any more. A token refers to nothing, so keys die as before; only the value of a dead key stays until the map dies. (The
/// key's holder would not do: it has the key's values in other maps, which would then outlive the key, and keep it if they refer to
/// it.)
/// </para>
/// </summary>
internal sealed class WeakMapTable
{
    private static long _lastId;

    // One token for each key that ever had an entry in a released realm's map. A ConditionalWeakTable may be used here: a token
    // leads nowhere, so no chain can form.
    private static readonly ConditionalWeakTable<KeyData, object> Tokens = [];

    private static object TokenOf(KeyData data) => Tokens.GetValue(data, static _ => new object());

    // What a key knows this map by: a number, so that the key does not keep the map alive.
    private readonly long _id = Interlocked.Increment(ref _lastId);

    // Before the first entry: the registry of the map's realm, or null if that realm is never released. Then the Holders, made only now so that an empty map costs no
    // finalization. Once the realm is released: the Dictionary<object, JsValue> from key tokens to values.
    private object? _state;

    // A well-known symbol is shared by every engine of the process, so nothing of one engine may be kept on it.
    private Dictionary<JsSymbol, JsValue>? _permanent;

    /// <param name="registry">The registry of the realm whose <c>WeakMap</c> constructor makes the map.</param>
    internal WeakMapTable(WeakMapRegistry? registry) => _state = registry;

    // The map's own entries, once its realm is released; only the map's engine reaches them.
    private Dictionary<object, JsValue>? Own => _state as Dictionary<object, JsValue>;

    private static bool Permanent(object key) => key is JsSymbol s && WellKnown.Contains(s);

    private static KeyData? Slot(object key) => key is JsObject o ? o.WeakData : ((JsSymbol)key).WeakData;

    internal bool TryGetValue(object key, out JsValue value)
    {
        bool found;
        if (Permanent(key))
        {
            value = default;
            found = _permanent is not null && _permanent.TryGetValue((JsSymbol)key, out value);
        }
        else if (Slot(key) is { } data)
        {
            if (Own is { } own)
            {
                return own.TryGetValue(TokenOf(data), out value);
            }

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
            Agent.CurrentOrNull?.Alloc(OrderedTable.EntryBytes);
        }

        SetBilled(key, value);
    }

    /// <summary><see cref="Set"/> for an entry that is there or has been billed.</summary>
    internal void SetBilled(object key, JsValue value)
    {

        if (Permanent(key))
        {
            (_permanent ??= [])[(JsSymbol)key] = value;
            return;
        }

        (key as JsObject)?.NoteOwnState();
        KeyData data = key is JsObject o ? o.EnsureWeakData() : KeyData.Of((JsSymbol)key);
        if (Own is { } own)
        {
            own[TokenOf(data)] = value;
        }
        else if (!data.TryReplace(_id, value))
        {
            if (_state is not Holders holders)
            {
                if (_state is WeakMapRegistry registry)
                {
                    if (registry.Released)
                    {
                        _state = new Dictionary<object, JsValue> { [TokenOf(data)] = value };
                        return;
                    }

                    registry.Add(this);
                }

                _state = holders = new Holders(_id);
            }

            // The handle first: an entry the finalizer does not know of would outlive the map.
            holders.Add(data);
            data.Add(_id, value);
        }

        GC.KeepAlive(this);
    }

    internal bool Remove(object key)
    {
        bool removed = Permanent(key)
            ? _permanent is not null && _permanent.Remove((JsSymbol)key)
            : Slot(key) is { } data && (Own is { } own ? own.Remove(TokenOf(data)) : data.Remove(_id));
        GC.KeepAlive(this);
        return removed;
    }

    /// <summary>
    /// Moves the entries from the keys into the map, at the release of its realm. Time is linear in the keys that ever had an entry.
    /// Nothing is running in another thread that reaches this map: a release is an operation of the map's engine.
    /// </summary>
    internal void TakeFromKeys()
    {
        if (_state is Holders holders)
        {
            var own = new Dictionary<object, JsValue>(holders.Count);
            holders.TakeFromKeys(own);
            _state = own;
        }
    }

    /// <summary>The weak handles to the keys' holders, one for each pair of this map and a key that ever had an entry.</summary>
    private sealed class Holders(long id) : WeakHandles
    {
        internal void TakeFromKeys(Dictionary<object, JsValue> own)
        {
            lock (this)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (this[i] is KeyData data)
                    {
                        // Not one whose entry was deleted.
                        if (data.TryGetValue(id, out JsValue value))
                        {
                            own.Add(TokenOf(data), value);
                        }

                        data.Clear(id);
                    }
                }

                FreeAll();
            }
        }

        // On the finalizer thread, while the keys' engines may be running: see KeyData.Clear.
        protected override void Dying(object target) => ((KeyData)target).Clear(id);
    }
}

/// <summary>
/// The maps of one realm that have entries on their keys, held weakly: the ones whose entries the release of the realm takes back.
/// </summary>
internal sealed class WeakMapRegistry : WeakHandles
{
    /// <summary>True once the realm is released: a map that had no entry then holds its own from the first one.</summary>
    internal bool Released { get; private set; }

    internal void Release()
    {
        Released = true;
        lock (this)
        {
            for (int i = 0; i < Count; i++)
            {
                (this[i] as WeakMapTable)?.TakeFromKeys();
            }

            FreeAll();
        }
    }
}

/// <summary>
/// A growing list of weak handles that its finalizer frees. Dead targets are dropped when the list is full.
/// </summary>
internal abstract class WeakHandles
{
    private GCHandle[] _handles = new GCHandle[4];
    private bool _finalized;

    internal int Count { get; private set; }

    protected object? this[int i] => _handles[i].Target;

    // A host's finalizer can bring a dead map back, also while this object's finalizer is running: hence the lock.
    internal void Add(object target)
    {
        lock (this)
        {
            if (Count == _handles.Length)
            {
                Compact();
            }

            _handles[Count] = GCHandle.Alloc(target, GCHandleType.Weak);
            Count++;
            if (_finalized)
            {
                _finalized = false;
                GC.ReRegisterForFinalize(this);
            }
        }
    }

    /// <summary>For each target that is still alive when the list itself dies. Must not allocate or throw.</summary>
    protected virtual void Dying(object target)
    {
    }

    /// <summary>Frees every handle. The caller holds the lock.</summary>
    protected void FreeAll()
    {
        for (int i = 0; i < Count; i++)
        {
            _handles[i].Free();
        }

        Count = 0;
    }

    // Drops the handles of targets that have died, and doubles the room if more than half are still in use.
    private void Compact()
    {
        int live = 0;
        for (int i = 0; i < Count; i++)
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

        Array.Clear(_handles, live, Count - live);
        Count = live;
        if (live > _handles.Length / 2)
        {
            Array.Resize(ref _handles, _handles.Length * 2);
        }
    }

    // Runs on the finalizer thread. Nothing here allocates, and an exception would end the process.
    ~WeakHandles()
    {
        lock (this)
        {
            for (int i = 0; i < Count; i++)
            {
                if (_handles[i].Target is { } target)
                {
                    Dying(target);
                }
            }

            FreeAll();
            _finalized = true;
        }
    }
}

/// <summary>
/// The <c>WeakMap</c> values held by one key: the first in fields of its own, further ones in a dictionary that goes when it empties.
/// A map keeps its place for as long as it lives, also after <c>delete</c>, so there is one handle per map and key. The key keeps
/// this holder for good.
/// <para>
/// Threads: an object key belongs to one engine, which alone reads and adds; the finalizer of a dead map only removes that map's
/// place, which the engine no longer touches, and so does the release of the map's realm, on the engine's own thread. The first place is handed over by writing the map number last, and the dictionary is
/// reached under a lock on this holder. A symbol can be handed to engines on several threads: see <see cref="SharedKeyData"/>.
/// </para>
/// </summary>
internal class KeyData
{
    // The first place: the map's number, negated after delete, or 0 when free.
    private long _map;
    private JsValue _value;

    // Null, or the further places. Written under a lock on this holder.
    private Further? _more;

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

    /// <summary>The data of a symbol, made if it is not there yet; engines on several threads may ask at once.</summary>
    internal static KeyData Of(JsSymbol symbol)
    {
        if (symbol.WeakData is { } data)
        {
            return data;
        }

        var made = new SharedKeyData();
        return Interlocked.CompareExchange(ref symbol.WeakData, made, null) ?? made;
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
                places = new Further();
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
                _more = null;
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
        internal int Peak;
    }
}

/// <summary>
/// The holder of a symbol. A host can give one symbol to engines that run on different threads, each with maps of its own, so every
/// use of it takes the lock.
/// </summary>
internal sealed class SharedKeyData : KeyData;
