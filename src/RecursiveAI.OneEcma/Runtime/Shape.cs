using System.Runtime.CompilerServices;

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
internal class AccessorPair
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
/// An accessor whose functions are made on first use. The slot holds this, which has neither function, and in the value's payload
/// which of its attributes the property is: whoever finds no getter or setter asks <see cref="JsObject.MakeAccessor"/>, which puts the
/// made pair in the slot, so a made accessor is read like any other. Making one changes no shape.
/// </summary>
internal abstract class LazyAccessor() : AccessorPair(null, null)
{
    /// <summary>The pair for <paramref name="index"/>, the same one at every call.</summary>
    internal abstract AccessorPair Make(int index);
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

    /// <summary>True while the object is still being built, when lookups mostly precede an add and say nothing about how the object will be used.</summary>
    internal virtual bool Building => false;
}

/// <summary>
/// A hidden class: the prototype plus the ordered keys and attributes of an object. Objects with the same
/// history share a shape, so a property site can cache "shape S has key K in slot N". The prototype is part of
/// the shape, so a cached prototype hit needs no walk. A shape in dictionary mode belongs to one object and grows
/// in place. Its identity changes (see <see cref="Reissue"/>) whenever an existing property moves, goes away or changes
/// attributes, so "shape S has key K in slot N" stays true of a dictionary shape too; only a claim that a key is
/// absent needs <see cref="Version"/> as well.
/// </summary>
internal sealed class Shape
{

    // Keyed by PropertyKey.Ref: a string compares by value and a symbol by reference under the default comparer, and the
    // framework has dictionary code over objects precompiled, unlike code over the PropertyKey struct.
    private Dictionary<object, int>? _map;
    // One shape per key; further shapes for the same key with other attributes hang off it through _sameKey.
    private Dictionary<object, Shape>? _transitions;
    private Shape? _sameKey;

    // Most shapes have one successor, so the first one is kept inline and the dictionary is only built for a second.
    private Shape? _firstNext;

    /// <summary>Set on a dictionary shape whose contents are still being deferred (see <see cref="PendingContents"/>).</summary>
    internal PendingContents? Pending;
    private DictStore? _entries;

    /// <summary>While set, the keys of this dictionary shape are the first <see cref="Count"/> keys of this process-wide layout and <c>_entries</c> is null.</summary>
    private SharedLayout? _shared;
    private int _live;
    private byte _lookups;

    /// <summary>
    /// One bit per key of an ordinary shape, chosen by <see cref="KeyBit"/>: a name whose bit is clear is none of the keys, so a lookup
    /// that finds nothing (an inherited or absent property) need not walk them. Not kept for a dictionary shape, which changes in place.
    /// </summary>
    private readonly ulong _keyBits;

    /// <summary>The bit of a name, from what is cheap to read of it; equal names give equal bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong KeyBit(object key) => key is string { Length: > 0 } s ? 1UL << ((s.Length << 3) + (s[0] * 5) + s[s.Length - 1]) : 1UL;

    private static long s_lastId;

    /// <summary>
    /// A number no other shape of the process has, never zero. Inline caches remember shapes by it where holding the shape itself
    /// would keep the prototype, and everything the prototype's methods close over, alive for as long as the code.
    /// </summary>
    internal readonly long Id = Interlocked.Increment(ref s_lastId);

    /// <summary>How the optimizing tier's feedback names this shape without keeping it.</summary>
    internal WeakReference<Shape>? Weak;

    internal Shape(Shape? parent, PropertyKey key, PropFlags flags, JsObject? proto, bool dict)
    {
        Parent = parent;
        Key = key;
        _keyBits = parent is null || dict ? 0 : parent._keyBits | KeyBit(key.Ref);
        Flags = flags;
        Proto = parent is null ? proto : parent.Proto;
        Count = parent is null ? 0 : parent.Count + 1;
        IsDictionary = dict;
        DigitKeys = (parent?.DigitKeys ?? 0) + (parent is not null && StartsWithDigit(key) ? 1 : 0);
    }

    private Shape(Shape from)
    {
        Flags = from.Flags;
        Key = from.Key;
        Proto = from.Proto;
        Count = from.Count;
        IsDictionary = from.IsDictionary;
        DigitKeys = from.DigitKeys;
        Version = from.Version;
        Pending = from.Pending;
        _entries = from._entries;
        _shared = from._shared;
        _live = from._live;
        _lookups = from._lookups;
    }

    /// <summary>
    /// The same dictionary shape under a new identity, taking over its storage; this one must not be used again. An object does this
    /// after removing, reconfiguring or moving a property, so that every site cache holding the old reference misses.
    /// </summary>
    internal Shape Reissue() => new(this);

    /// <summary>
    /// On the root shape of a prototype: the length of the longest chain of ordinary shapes grown from it, to size the slots of the next
    /// object. Object.prototype's and Function.prototype's roots serve unrelated objects, so they remember nothing.
    /// </summary>
    internal int SlotHint;

    /// <summary>Most slots allocated ahead on the strength of <see cref="SlotHint"/>.</summary>
    private const int MaxSlotHint = 64;

    private Shape Child(PropertyKey key, PropFlags flags)
    {
        if (Count < MaxSlotHint && Proto is { } proto && proto is not (ObjectPrototypeObject or FunctionPrototypeObject) && proto.ChildRoot is { } root && root.SlotHint <= Count)
        {
            root.SlotHint = Count + 1;
        }

        return new Shape(this, key, flags, null, false);
    }

    /// <summary>
    /// Whether <see cref="Lookup(PropertyKey, out PropFlags)"/> finds the key. Scripts mostly ask about a name taken from the object itself
    /// (for-in, Object.keys), which is the very string the shape holds, so a small shape is first asked by reference.
    /// </summary>
    internal bool Has(PropertyKey key)
    {
        if (Count <= 8 && !IsDictionary)
        {
            for (Shape? s = this; s is not null; s = s.Parent)
            {
                if (ReferenceEquals(s.Key.Ref, key.Ref))
                {
                    return s.Parent is not null;
                }
            }
        }

        return Lookup(key, out _) >= 0;
    }

    /// <summary>One more than the <see cref="Version"/> at which this shape was found to have no enumerable string key; 0 when it was not.</summary>
    private int _quiet;

    /// <summary>True when no live key is an enumerable string. Every for-in asks it of Object.prototype, so a yes is remembered.</summary>
    internal bool HasNoEnumerableStringKeys => _quiet == Version + 1 || FindNoEnumerableStringKeys();

    private bool FindNoEnumerableStringKeys()
    {
        if (IsDictionary)
        {
            for (int i = 0; i < Count; i++)
            {
                if (!IsDeleted(i) && KeyAt(i).Ref is string && (FlagsOfSlot(i) & PropFlags.Enumerable) != 0)
                {
                    return false;
                }
            }
        }
        else
        {
            for (Shape? c = this; c is not null && c.Parent is not null; c = c.Parent)
            {
                if (c.Key.Ref is string && (c.Flags & PropFlags.Enumerable) != 0)
                {
                    return false;
                }
            }
        }

        _quiet = Version + 1;
        return true;
    }

    private string[]? _plain;
    private bool _notPlain;

    /// <summary>
    /// The keys of an ordinary shape whose properties are all enumerable data properties named by strings, none of them integer-like,
    /// so that key <c>i</c> is in slot <c>i</c> and enumeration order is slot order. Null for every other shape.
    /// </summary>
    /// <summary>The string key of the first data property an object of this shape was given next, or null: a guess at the next one.</summary>
    internal string? NextKey => _firstNext is { Flags: PropFlags.Default } next ? next.Key.Ref as string : null;

    internal string[]? PlainKeys
    {
        get
        {
            if (_plain is null && !_notPlain)
            {
                if (IsDictionary || DigitKeys != 0)
                {
                    return null;
                }

                var keys = Count == 0 ? [] : new string[Count];
                _plain = keys;
                for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
                {
                    if (s.Key.Ref is not string name || (s.Flags & (PropFlags.Enumerable | PropFlags.Accessor)) != PropFlags.Enumerable)
                    {
                        _notPlain = true;
                        break;
                    }

                    keys[s.Count - 1] = name;
                }
            }

            return _notPlain ? null : _plain;
        }
    }

    // More keys than this and the list is made for each caller: every shape on the way to a large object may be asked for its own.
    private const int MaxSharedKeys = 32;

    private JsValue[]? _keyValues;

    /// <summary>
    /// <see cref="PlainKeys"/> as values, one store for every array of them, so it must never be written; null when there are none or
    /// too many to keep.
    /// </summary>
    internal JsValue[]? SharedKeyValues(string[] keys)
    {
        if (_keyValues is null && keys.Length is > 0 and <= MaxSharedKeys)
        {
            var values = new JsValue[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                values[i] = JsValue.FromString(keys[i]);
            }

            _keyValues = values;
        }

        return _keyValues;
    }

    private static bool StartsWithDigit(PropertyKey key) => key.Ref is string s && s.Length > 0 && s[0] is >= '0' and <= '9';

    /// <summary>
    /// How many live keys begin with a decimal digit. Zero means no integer-like key can exist, which lets array built-ins decide
    /// in O(1) that a prototype cannot intercept an index instead of listing its keys on every call.
    /// </summary>
    internal int DigitKeys { get; private set; }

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

    internal static Shape RootFor(JsObject? proto) => proto is null ? (Agent.CurrentOrNull?.NullProtoRoot ?? new Shape(null, default, 0, null, false)) : proto.ChildRoot ?? proto.EnsureChildRoot();

    /// <summary>The root for an object with exotic reads; without a prototype each such object gets its own.</summary>
    internal static Shape ApartRootFor(JsObject? proto) => proto is null ? new Shape(null, default, 0, null, false) : proto.EnsureApartRoot();

    internal int Lookup(PropertyKey key, out PropFlags flags)
    {
        if (IsDictionary)
        {
            if (TryFindEntry(key, out int i))
            {
                flags = FlagsOf(i);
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

        if ((_keyBits & KeyBit(key.Ref)) == 0)
        {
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
            var m = new Dictionary<object, int>(Count);
            for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
            {
                m[s.Key.Ref] = ((s.Count - 1) << 4) | (int)s.Flags;
            }

            _map = m;
        }

        if (_map.TryGetValue(key.Ref, out int packed))
        {
            flags = (PropFlags)(packed & 15);
            return packed >> 4;
        }

        flags = 0;
        return -1;
    }

    private PropertyKey KeyOf(int i) => _shared is not null ? _shared.Keys[i] : _entries!.KeyAt(i);

    private PropFlags FlagsOf(int i) => _shared is not null ? _shared.Flags[i] : _entries!.FlagsAt(i);

    /// <summary>Copies the keys this shape has added so far out of the shared layout, before anything that changes them.</summary>
    private void Unshare()
    {
        SharedLayout? s = _shared;
        if (s is null)
        {
            return;
        }

        var store = new DictStore(Math.Max(16, s.Keys.Length));
        for (int i = 0; i < Count; i++)
        {
            store.Add(s.Keys[i], s.Flags[i]);
        }

        Version++;
        _entries = store;
        _shared = null;
    }

    /// <summary>
    /// Adds <paramref name="key"/> to a shape that follows a shared layout when it is the key the layout has next; otherwise stops following it.
    /// </summary>
    private bool TryFollow(PropertyKey key, PropFlags flags)
    {
        SharedLayout? s = _shared;
        if (s is null)
        {
            return false;
        }

        int i = Count;
        if (i < s.Keys.Length && s.Flags[i] == flags && s.Keys[i].Equals(key))
        {
            Version++;
            Count++;
            _live++;
            if (StartsWithDigit(key))
            {
                DigitKeys++;
            }

            return true;
        }

        Unshare();
        return false;
    }

    /// <summary>Finds a key of a dictionary shape without telling the pending contents about it (a deferred method stays deferred).</summary>
    internal bool TryFindSlot(PropertyKey key, out int slot, out PropFlags flags)
    {
        if (IsDictionary && TryFindEntry(key, out slot))
        {
            flags = FlagsOf(slot);
            return true;
        }

        slot = -1;
        flags = 0;
        return false;
    }

    /// <summary>Finds a key of a dictionary shape. Until the key index exists the first few lookups scan the entries.</summary>
    private bool TryFindEntry(PropertyKey key, out int slot)
    {
        if (_shared is not null)
        {
            // Slots at or past Count are keys the layout has and this object has not added yet.
            if (_shared.TryGet(key, out slot) && slot < Count)
            {
                return true;
            }

            slot = -1;
            return false;
        }

        // A small dictionary is scanned until it has been looked up many times: a built-in object is created, looked up a few times and
        // dropped, and a key index (a hash table of its own) costs more than the scans it saves. While the area that owns the object is
        // still adding to it, lookups do not count.
        if (_entries is not { Count: > 0 } entries)
        {
            slot = -1;
            return false;
        }

        if (!entries.Indexed)
        {
            if (entries.Count <= 48 && (_lookups < 64 || Pending is { Building: true }))
            {
                if (_lookups < 64 && Pending is not { Building: true })
                {
                    _lookups++;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    if (!entries.IsDeleted(i) && entries.KeyAt(i).Equals(key))
                    {
                        slot = i;
                        return true;
                    }
                }

                slot = -1;
                return false;
            }

            entries.BuildIndex();
        }

        slot = entries.Find(key);
        return slot >= 0;
    }

    private int LookupDictionary(PropertyKey key, out PropFlags flags)
    {
        if (TryFindEntry(key, out int i))
        {
            flags = FlagsOf(i);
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

    /// <summary>
    /// The shape an earlier <see cref="Add"/> of <paramref name="key"/> led to, if it was numbered <paramref name="id"/>. No two shapes share
    /// a number, so the number alone says which one is meant; the key only says where to look beyond the first successor.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Shape? Added(object key, long id) => _firstNext is { } first && first.Id == id ? first : AddedLater(key, id);

    private Shape? AddedLater(object key, long id)
    {
        Shape? next = null;
        _transitions?.TryGetValue(key, out next);
        while (next is not null && next.Id != id)
        {
            next = next._sameKey;
        }

        return next;
    }

    /// <summary>
    /// The shape an earlier <see cref="Add"/> of <paramref name="key"/> as an assignment creates it led to, or null. A shape lists a key
    /// once, so there being one says that this shape does not have the key. Always null for a dictionary shape.
    /// </summary>
    internal Shape? Assigned(PropertyKey key)
    {
        if (_transitions is null)
        {
            return _firstNext is { Flags: PropFlags.Default } first && first.Key.Equals(key) ? first : null;
        }

        _transitions.TryGetValue(key.Ref, out Shape? next);
        while (next is not null && next.Flags != PropFlags.Default)
        {
            next = next._sameKey;
        }

        return next;
    }

    // The identity and version of a shape, ending its prototype chain, that was found not to list Key. Zero is no shape's identity.
    private long _clearId;
    private int _clearVersion;

    /// <summary>Records that a prototype with shape <paramref name="above"/>, which has no prototype itself, lacks this shape's <see cref="Key"/>.</summary>
    internal void NoteClearAbove(Shape above)
    {
        _clearId = above.Id;
        _clearVersion = above.Version;
    }

    /// <summary>
    /// Whether <see cref="NoteClearAbove"/> saw <paramref name="above"/> as it is now. Every change of what a shape lists or of its
    /// prototype gives an object another shape, or a dictionary shape another version.
    /// </summary>
    internal bool IsClearAbove(Shape above) => above.Id == _clearId && above.Version == _clearVersion;

    /// <summary>The shape after adding <paramref name="key"/> (in place for a dictionary shape).</summary>
    internal Shape Add(PropertyKey key, PropFlags flags)
    {
        if (IsDictionary)
        {
            if (_shared is not null && TryFollow(key, flags))
            {
                return this;
            }

            // A shape that starts out empty and pending allocates its table when the first property arrives.
            _entries ??= new DictStore();
            Version++;
            _entries.Add(key, flags);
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
                return _firstNext = Child(key, flags);
            }

            if (_firstNext.Flags == flags && _firstNext.Key.Equals(key))
            {
                return _firstNext;
            }

            _transitions = new Dictionary<object, Shape> { [_firstNext.Key.Ref] = _firstNext };
        }

        if (!_transitions.TryGetValue(key.Ref, out Shape? head))
        {
            next = Child(key, flags);
            _transitions[key.Ref] = next;
            return next;
        }

        for (next = head; next is not null; next = next._sameKey)
        {
            if (next.Flags == flags)
            {
                return next;
            }
        }

        next = Child(key, flags);
        next._sameKey = head._sameKey;
        head._sameKey = next;
        return next;
    }

    /// <summary>
    /// The shape after adding, in order, the last <paramref name="count"/> properties of <paramref name="from"/>, an ordinary
    /// (not dictionary) shape. The transitions taken are cached, so objects with one history end at one shape.
    /// </summary>
    internal Shape Replay(Shape from, int count)
    {
        if (count == 0)
        {
            return this;
        }

        var added = new Shape[count];
        for (int i = count - 1; i >= 0; i--, from = from.Parent!)
        {
            added[i] = from;
        }

        Shape s = this;
        foreach (Shape step in added)
        {
            s = s.Add(step.Key, step.Flags);
        }

        return s;
    }

    /// <summary>Adds a key to a dictionary shape whose value is created later (see <see cref="MethodTable"/>); returns its slot.</summary>
    internal int AddDeferred(PropertyKey key, PropFlags flags)
    {
        if (_shared is not null)
        {
            int next = Count;
            if (TryFollow(key, flags))
            {
                return next;
            }
        }

        // The key index is built when a lookup needs it: an object that is only ever asked for one method never pays for a hash table.
        Version++;
        _entries ??= new DictStore(16);
        int slot = _entries.Count;
        _entries.Add(key, flags);
        Count++;
        _live++;
        return slot;
    }

    /// <summary>True when this ordinary shape has exactly the first keys of <paramref name="layout"/>, with the same attributes.</summary>
    internal bool IsPrefixOf(SharedLayout layout)
    {
        if (IsDictionary || Count > layout.Keys.Length)
        {
            return false;
        }

        int i = Count;
        for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
        {
            i--;
            if (s.Flags != layout.Flags[i] || !s.Key.Equals(layout.Keys[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A dictionary-mode shape with this shape's keys that goes on following <paramref name="layout"/> (see <see cref="IsPrefixOf"/>).</summary>
    internal Shape ToSharedDictionary(SharedLayout layout)
    {
        var d = new Shape(null, default, 0, Proto, true)
        {
            _shared = layout,
            Count = Count,
            DigitKeys = DigitKeys,
        };
        d._live = Count;
        return d;
    }

    /// <summary>Publishes the keys of this dictionary shape as the layout for <paramref name="id"/>, when nothing was removed from it.</summary>
    internal void PublishLayout(int id)
    {
        if (_shared is not null || _entries is null || _live != Count || Count == 0)
        {
            return;
        }

        var keys = new PropertyKey[Count];
        var flags = new PropFlags[Count];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = _entries.KeyAt(i);
            flags[i] = _entries.FlagsAt(i);
        }

        SharedLayout.Publish(id, new SharedLayout(keys, flags));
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
        for (int i = 0; i < Count; i++)
        {
            r = r.Add(KeyOf(i), FlagsOf(i));
        }

        return r;
    }

    /// <summary>Keys in creation order (live properties only).</summary>
    internal void CollectKeys(List<PropertyKey> into)
    {
        if (IsDictionary)
        {
            if (_shared is not null)
            {
                for (int i = 0; i < Count; i++)
                {
                    into.Add(_shared.Keys[i]);
                }

                return;
            }

            for (int i = 0, n = _entries?.Count ?? 0; i < n; i++)
            {
                if (!_entries!.IsDeleted(i))
                {
                    into.Add(_entries.KeyAt(i));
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
            return KeyOf(slot);
        }

        Shape s = this;
        while (s.Count - 1 != slot)
        {
            s = s.Parent!;
        }

        return s.Key;
    }

    internal PropFlags FlagsOfSlot(int slot) => IsDictionary ? FlagsOf(slot) : FlagsAt(slot);

    internal bool IsDeleted(int slot) => IsDictionary && _shared is null && _entries!.IsDeleted(slot);

    /// <summary>A private dictionary-mode copy with the same keys, attributes and prototype.</summary>
    internal Shape ToDictionary(bool lazyIndex = false)
    {
        // The keys come off the chain last first.
        var keys = new Shape[Count];
        for (Shape? s = this; s is not null && s.Parent is not null; s = s.Parent)
        {
            keys[s.Count - 1] = s;
        }

        var entries = new DictStore(lazyIndex ? Math.Max(16, Count + 8) : Count + 4);
        foreach (Shape s in keys)
        {
            entries.Add(s.Key, s.Flags);
        }

        if (!lazyIndex)
        {
            entries.BuildIndex();
        }

        var d = new Shape(null, default, 0, Proto, true)
        {
            _entries = entries,
        };
        d.Count = d._entries.Count;
        d._live = d.Count;
        d.DigitKeys = DigitKeys;
        return d;
    }

    internal void SetFlags(int slot, PropFlags flags)
    {
        Unshare();
        Version++;
        _entries!.SetFlags(slot, flags);
    }

    internal void Remove(int slot)
    {
        Unshare();
        Version++;
        PropertyKey key = _entries!.KeyAt(slot);
        _entries.Remove(slot);
        _live--;
        if (StartsWithDigit(key))
        {
            DigitKeys--;
        }
    }

    internal bool NeedsCompaction => IsDictionary && _entries is { Count: > 16 } && _live * 2 < _entries.Count;

    /// <summary>Drops tombstones; returns the old slot index for each new slot.</summary>
    internal int[] Compact()
    {
        Unshare();
        Version++;
        var map = new int[_live];
        int moved = 0;
        var ne = new DictStore(_live);
        for (int i = 0; i < _entries!.Count; i++)
        {
            if (!_entries.IsDeleted(i))
            {
                ne.Add(_entries.KeyAt(i), _entries.FlagsAt(i));
                map[moved++] = i;
            }
        }

        ne.BuildIndex();
        _entries = ne;
        Count = ne.Count;
        return map;
    }

    /// <summary>The shape with the same properties and another prototype.</summary>
    internal Shape WithProto(JsObject? proto, bool apart)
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

        Shape r = apart ? ApartRootFor(proto) : RootFor(proto);
        for (int i = keys.Count - 1; i >= 0; i--)
        {
            r = r.Add(keys[i], flags[i]);
        }

        return r;
    }
}
