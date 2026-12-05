namespace RecursiveAI.OneEcma;

/// <summary>Attribute bits stored per property in a <see cref="Shape"/>.</summary>
[Flags]
internal enum PropFlags : byte
{
    None = 0,
    Writable = 1,
    Enumerable = 2,
    Configurable = 4,
    Accessor = 8,

    /// <summary>Writable, enumerable and configurable: what assignment creates.</summary>
    Default = 7,

    /// <summary>Writable and configurable, not enumerable: what built-in methods use.</summary>
    Hidden = 5,
}

/// <summary>A getter/setter pair stored in the slot of an accessor property.</summary>
internal sealed class AccessorPair
{
    internal JsObject? Getter;
    internal JsObject? Setter;

    internal AccessorPair(JsObject? g, JsObject? s)
    {
        Getter = g;
        Setter = s;
    }
}

/// <summary>
/// Contents an object creates on first use instead of at construction (built-in prototypes, namespaces and the global object).
/// The object starts with an empty dictionary shape carrying this hook; a lookup that misses calls <see cref="Resolve"/>, so every
/// reader that goes through <see cref="Shape.Lookup"/> sees the complete object without knowing the contents were deferred.
/// </summary>
internal abstract class PendingContents
{
    /// <summary>Creates whatever <paramref name="key"/> may name. Returns null when nothing changed, the same shape when it grew in place, or the object's new shape.</summary>
    internal abstract Shape? Resolve(Shape shape, PropertyKey key);

    /// <summary>Creates every deferred property (before the object's keys are listed or its shape is changed).</summary>
    internal abstract void Complete();
}

/// <summary>
/// A hidden class: the prototype plus the ordered keys and attributes of an object. Objects with the same
/// history share a shape, so a property site can cache "shape S has key K in slot N". The prototype is part of
/// the shape, so a cached prototype hit needs no walk. A shape in dictionary mode belongs to one object, is
/// mutated in place, and is never cached by a site.
/// </summary>
internal sealed class Shape
{

    private Dictionary<PropertyKey, int>? _map;
    private Dictionary<(PropertyKey, byte), Shape>? _transitions;

    // Most shapes have one successor, so the first one is kept inline and the dictionary is only built for a second.
    private Shape? _firstNext;

    /// <summary>Set on a dictionary shape whose contents are still being deferred (see <see cref="PendingContents"/>).</summary>
    internal PendingContents? Pending;
    private List<DictEntry>? _entries;
    private Dictionary<PropertyKey, int>? _dictIndex;
    private int _live;
    private byte _lookups;

    internal Shape(Shape? parent, PropertyKey key, PropFlags flags, JsObject? proto, bool dict)
    {
        Parent = parent;
        Key = key;
        Flags = flags;
        Proto = parent is null ? proto : parent.Proto;
        Count = parent is null ? 0 : parent.Count + 1;
        IsDictionary = dict;
        DigitKeys = (parent?.DigitKeys ?? 0) + (parent is not null && StartsWithDigit(key) ? 1 : 0);
    }

    private static bool StartsWithDigit(PropertyKey key) => key.Ref is string s && s.Length > 0 && s[0] is >= '0' and <= '9';

    /// <summary>
    /// How many live keys begin with a decimal digit. Zero means no integer-like key can exist, which lets array built-ins decide
    /// in O(1) that a prototype cannot intercept an index instead of listing its keys on every call.
    /// </summary>
    internal int DigitKeys { get; private set; }

    private struct DictEntry
    {
        internal PropertyKey Key;
        internal PropFlags Flags;
        internal bool Deleted;

        /// <summary>The slot still holds nothing: its value is created from the object's <see cref="MethodTable"/> the first time the key is found.</summary>
        internal bool Deferred;
    }

    /// <summary>
    /// Counts in-place changes of a dictionary shape that can alter what a lookup finds (a key added, removed or reconfigured, slots
    /// compacted, the prototype replaced). A cache that remembers a prototype-chain hit compares it along with the shape reference, since an
    /// ordinary shape is replaced by a new one on every such change and so stays at zero.
    /// </summary>
    internal int Version;

    internal Shape? Parent { get; }

    internal PropertyKey Key { get; }

    internal PropFlags Flags { get; }

    internal JsObject? Proto { get; private set; }

    /// <summary>Number of slots in use (including tombstones in dictionary mode).</summary>
    internal int Count { get; private set; }

    internal bool IsDictionary { get; }

    internal int LiveCount => IsDictionary ? _live : Count;

    /// <summary>An empty dictionary shape whose contents are created on demand by <paramref name="pending"/>.</summary>
    internal static Shape NewPending(JsObject? proto, PendingContents pending) => new(null, default, 0, proto, true)
    {
        Pending = pending,
    };

    internal static Shape RootFor(JsObject? proto) => proto is null ? (Agent.CurrentOrNull?.NullProtoRoot ?? new Shape(null, default, 0, null, false)) : proto.ChildRoot ??= new Shape(null, default, 0, proto, false);

    internal int Lookup(PropertyKey key, out PropFlags flags)
    {
        if (IsDictionary)
        {
            if (TryFindEntry(key, out int i))
            {
                flags = _entries![i].Flags;
                if (Pending is MethodTable methods)
                {
                    methods.Found(this, i);
                }

                return i;
            }

            if (Pending is not null)
            {
                // A miss on an object whose properties are created on demand: let it create what the key names, then look again.
                Shape? now = Pending.Resolve(this, key);
                if (now is not null)
                {
                    return ReferenceEquals(now, this) ? LookupDictionary(key, out flags) : now.Lookup(key, out flags);
                }
            }

            flags = 0;
            return -1;
        }

        // A large shape builds its key index only once it is looked up repeatedly. Built-in objects add dozens of keys one at a
        // time and look each shape up once, so indexing every intermediate shape costs far more than the walk it saves.
        if (Count <= 8 || (_map is null && _lookups++ < 4))
        {
            for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
            {
                if (s.Key.Equals(key))
                {
                    flags = s.Flags;
                    return s.Count - 1;
                }
            }

            flags = 0;
            return -1;
        }

        if (_map is null)
        {
            var m = new Dictionary<PropertyKey, int>(Count, PropertyKeyComparer.Instance);
            for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
            {
                m[s.Key] = ((s.Count - 1) << 4) | (int)s.Flags;
            }

            _map = m;
        }

        if (_map.TryGetValue(key, out int packed))
        {
            flags = (PropFlags)(packed & 15);
            return packed >> 4;
        }

        flags = 0;
        return -1;
    }

    /// <summary>Finds a key of a dictionary shape. Until the key index exists the first few lookups scan the entries.</summary>
    private bool TryFindEntry(PropertyKey key, out int slot)
    {
        if (_dictIndex is null && _entries is { Count: > 0 } entries && (_lookups < 8 || Pending is MethodTable { Open: true }))
        {
            if (_lookups < 8)
            {
                _lookups++;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                DictEntry e = entries[i];
                if (!e.Deleted && e.Key.Equals(key))
                {
                    slot = i;
                    return true;
                }
            }

            slot = -1;
            return false;
        }

        if (_dictIndex is null && _entries is not { Count: > 0 })
        {
            slot = -1;
            return false;
        }

        return EnsureIndex().TryGetValue(key, out slot);
    }

    private Dictionary<PropertyKey, int> EnsureIndex()
    {
        if (_dictIndex is null)
        {
            int n = _entries?.Count ?? 0;
            var m = new Dictionary<PropertyKey, int>(n + 4, PropertyKeyComparer.Instance);
            for (int i = 0; i < n; i++)
            {
                if (!_entries![i].Deleted)
                {
                    m[_entries[i].Key] = i;
                }
            }

            _dictIndex = m;
        }

        return _dictIndex;
    }

    private int LookupDictionary(PropertyKey key, out PropFlags flags)
    {
        if (TryFindEntry(key, out int i))
        {
            flags = _entries![i].Flags;
            if (Pending is MethodTable methods)
            {
                methods.Found(this, i);
            }

            return i;
        }

        flags = 0;
        return -1;
    }

    private PropFlags FlagsAt(int slot)
    {
        Shape s = this;
        while (s.Count - 1 != slot)
        {
            s = s.Parent!;
        }

        return s.Flags;
    }

    /// <summary>The shape after adding <paramref name="key"/> (in place for a dictionary shape).</summary>
    internal Shape Add(PropertyKey key, PropFlags flags)
    {
        if (IsDictionary)
        {
            // A shape that starts out empty and pending allocates its table when the first property arrives.
            _entries ??= [];
            Version++;
            EnsureIndex()[key] = _entries.Count;
            _entries.Add(new DictEntry { Key = key, Flags = flags });
            Count++;
            _live++;
            if (StartsWithDigit(key))
            {
                DigitKeys++;
            }

            return this;
        }

        if (Count >= 128)
        {
            return ToDictionary().Add(key, flags);
        }

        Shape? next;
        if (_transitions is null)
        {
            if (_firstNext is null)
            {
                return _firstNext = new Shape(this, key, flags, null, false);
            }

            if (_firstNext.Flags == flags && _firstNext.Key.Equals(key))
            {
                return _firstNext;
            }

            _transitions = new Dictionary<(PropertyKey, byte), Shape> { [(_firstNext.Key, (byte)_firstNext.Flags)] = _firstNext };
        }
        else if (_transitions.TryGetValue((key, (byte)flags), out next))
        {
            return next;
        }

        next = new Shape(this, key, flags, null, false);
        _transitions[(key, (byte)flags)] = next;
        return next;
    }

    /// <summary>Adds a key to a dictionary shape whose value is created later (see <see cref="MethodTable"/>); returns its slot.</summary>
    internal int AddDeferred(PropertyKey key, PropFlags flags)
    {
        // The key index is built when a lookup needs it: an object that is only ever asked for one method never pays for a hash table.
        _entries ??= new List<DictEntry>(16);
        int slot = _entries.Count;
        if (_dictIndex is not null)
        {
            _dictIndex[key] = slot;
        }

        _entries.Add(new DictEntry { Key = key, Flags = flags, Deferred = true });
        Count++;
        _live++;
        return slot;
    }

    internal bool IsDeferred(int slot) => _entries![slot].Deferred;

    internal void ClearDeferred(int slot)
    {
        DictEntry e = _entries![slot];
        e.Deferred = false;
        _entries[slot] = e;
    }

    /// <summary>
    /// The ordinary shape with the same keys, attributes and prototype, in the same slot order, or null when a deleted slot makes the
    /// orders differ. A built-in object leaves dictionary mode this way once it is used enough for inline caches to matter.
    /// </summary>
    internal Shape? ToChain()
    {
        if (!IsDictionary || _live != Count)
        {
            return null;
        }

        Shape r = RootFor(Proto);
        foreach (DictEntry e in _entries ?? [])
        {
            r = r.Add(e.Key, e.Flags);
        }

        return r;
    }

    /// <summary>Keys in creation order (live properties only).</summary>
    internal void CollectKeys(List<PropertyKey> into)
    {
        if (IsDictionary)
        {
            foreach (DictEntry e in _entries ?? [])
            {
                if (!e.Deleted)
                {
                    into.Add(e.Key);
                }
            }

            return;
        }

        int start = into.Count;
        for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
        {
            into.Add(s.Key);
        }

        into.Reverse(start, into.Count - start);
    }

    internal PropertyKey KeyAt(int slot)
    {
        if (IsDictionary)
        {
            return _entries![slot].Key;
        }

        Shape s = this;
        while (s.Count - 1 != slot)
        {
            s = s.Parent!;
        }

        return s.Key;
    }

    internal PropFlags FlagsOfSlot(int slot) => IsDictionary ? _entries![slot].Flags : FlagsAt(slot);

    internal bool IsDeleted(int slot) => IsDictionary && _entries![slot].Deleted;

    /// <summary>A private dictionary-mode copy with the same keys, attributes and prototype.</summary>
    internal Shape ToDictionary(bool lazyIndex = false)
    {
        var d = new Shape(null, default, 0, Proto, true)
        {
            _entries = new List<DictEntry>(lazyIndex ? Math.Max(16, Count + 8) : Count + 4),
            _dictIndex = lazyIndex ? null : new Dictionary<PropertyKey, int>(Count + 4, PropertyKeyComparer.Instance),
        };
        var keys = new List<PropertyKey>(Count);
        var flags = new List<PropFlags>(Count);
        for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
        {
            keys.Add(s.Key);
            flags.Add(s.Flags);
        }

        for (int i = keys.Count - 1; i >= 0; i--)
        {
            if (d._dictIndex is not null)
            {
                d._dictIndex[keys[i]] = d._entries.Count;
            }

            d._entries.Add(new DictEntry { Key = keys[i], Flags = flags[i] });
        }

        d.Count = d._entries.Count;
        d._live = d.Count;
        d.DigitKeys = DigitKeys;
        return d;
    }

    internal void SetFlags(int slot, PropFlags flags)
    {
        Version++;
        DictEntry e = _entries![slot];
        e.Flags = flags;
        _entries[slot] = e;
    }

    internal void Remove(int slot)
    {
        Version++;
        DictEntry e = _entries![slot];
        e.Deleted = true;
        _entries[slot] = e;
        EnsureIndex().Remove(e.Key);
        _live--;
        if (StartsWithDigit(e.Key))
        {
            DigitKeys--;
        }
    }

    internal bool NeedsCompaction => IsDictionary && _entries is { Count: > 16 } && _live * 2 < _entries.Count;

    /// <summary>Drops tombstones; returns the old slot index for each new slot.</summary>
    internal int[] Compact()
    {
        Version++;
        var map = new List<int>(_live);
        var ne = new List<DictEntry>(_live);
        EnsureIndex().Clear();
        for (int i = 0; i < _entries!.Count; i++)
        {
            if (!_entries[i].Deleted)
            {
                _dictIndex![_entries[i].Key] = ne.Count;
                ne.Add(_entries[i]);
                map.Add(i);
            }
        }

        _entries = ne;
        Count = ne.Count;
        return [.. map];
    }

    /// <summary>The shape with the same properties and another prototype.</summary>
    internal Shape WithProto(JsObject? proto)
    {
        if (IsDictionary)
        {
            Version++;
            Proto = proto;
            return this;
        }

        var keys = new List<PropertyKey>(Count);
        var flags = new List<PropFlags>(Count);
        for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
        {
            keys.Add(s.Key);
            flags.Add(s.Flags);
        }

        Shape r = RootFor(proto);
        for (int i = keys.Count - 1; i >= 0; i--)
        {
            r = r.Add(keys[i], flags[i]);
        }

        return r;
    }
}
