namespace RecursiveAI.OneEcma;

/// <summary>
/// The identity of a platform interface, shared by every realm: what a Web IDL brand check ("does this object implement
/// <c>Element</c>?") compares. A brand names its parent, so an object branded <c>HTMLDivElement</c> also passes a check for
/// <c>HTMLElement</c>, <c>Element</c> and <c>Node</c>. Create one per interface, once, and keep it in a static field.
/// </summary>
public sealed class JsBrand
{
    private readonly JsBrand[] _chain;

    /// <summary>Creates the brand of an interface.</summary>
    /// <param name="name">The interface name, used in error messages (<c>Element</c>).</param>
    /// <param name="parent">The brand of the interface this one inherits from, or <see langword="null"/>.</param>
    public JsBrand(string name, JsBrand? parent = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Parent = parent;
        _chain = new JsBrand[(parent?._chain.Length ?? 0) + 1];
        parent?._chain.CopyTo(_chain, 0);
        _chain[^1] = this;
    }

    /// <summary>The interface name.</summary>
    public string Name { get; }

    /// <summary>The brand of the inherited interface, or <see langword="null"/>.</summary>
    public JsBrand? Parent { get; }

    /// <summary>Whether an object branded <see langword="this"/> implements the interface <paramref name="other"/> (the same brand or one of its descendants). Constant time.</summary>
    /// <param name="other">The interface to test for.</param>
    public bool Implements(JsBrand other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ReferenceEquals(this, other) || (other._chain.Length <= _chain.Length && ReferenceEquals(_chain[other._chain.Length - 1], other));
    }

    internal bool ImplementsFast(JsBrand other) => ReferenceEquals(this, other) || (other._chain.Length <= _chain.Length && ReferenceEquals(_chain[other._chain.Length - 1], other));

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>
/// An object that stands for a .NET object in script: a platform object when it has a <see cref="Brand"/>. Script reads and writes reach the
/// target only through the members its prototype exposes. Created by <see cref="JsRealm.NewHostObject"/> or <see cref="JsInterface.NewObject(object, JsObject?)"/>.
/// </summary>
public class JsHostObject : JsObject
{
    internal JsHostObject(JsObject? proto, object target)
        : base(proto)
    {
        Target = target;
    }

    /// <summary>The .NET object this script object stands for.</summary>
    public object Target { get; }

    /// <summary>The interface this object is an instance of, or <see langword="null"/> for an object made with <see cref="JsRealm.NewHostObject"/>.</summary>
    public JsBrand? Brand { get; internal set; }

    /// <summary>The interface (in this object's realm) it was created from, or <see langword="null"/>.</summary>
    public JsInterface? Interface { get; internal set; }

    internal override bool IsHtmlDda => Interface is { IsHtmlDda: true };

    internal override bool IsCallable => Interface?.LegacyCallerFunction is not null;

    internal override string TypeOfName => IsHtmlDda ? "undefined" : base.TypeOfName;

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args)
        => Interface?.LegacyCallerFunction is { } caller ? caller.Call(JsValue.FromObject(this), args) : base.Call(thisValue, args);

    // Get below is the ordinary one with a cache.
    internal override bool WalksOn(PropertyKey key) => true;

    /// <summary>
    /// OrdinaryGet (10.1.8.1) with a cache for what a platform object is read for all day: an attribute or an operation that lives on one of its
    /// interface prototypes, up to five objects away. The ordinary walk hashes the name once per prototype; the cache is valid while the shapes of
    /// the receiver and of every prototype up to the holder are the ones it saw (a shape changes when a property is added, removed or
    /// reconfigured, or when a prototype changes), and it reads the slot again each time, so a redefined getter or a new method value is seen.
    /// </summary>
    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        if (Interface is { } iface && key.Ref is string name && !OverridesGet)
        {
            MemberCache cache = iface.Members;
            if (cache.Find(this, name) is { } hit)
            {
                return Read(hit, receiver);
            }

            // A name nothing has (a library's own mark looked for on every element) would otherwise be looked up on every
            // prototype, twice. A subclass may have properties its shape does not list, so only a plain platform object asks.
            bool plain = GetType() == typeof(JsHostObject);
            if (plain && cache.IsAbsent(this, name))
            {
                return default;
            }

            // The receiver's own property (a Window's global, an expando on a node) is one lookup away and never in the cache.
            if (TryGetOwn(key, receiver, out JsValue own))
            {
                return own;
            }

            if (cache.TryFill(this, iface, name, key, rememberAbsent: plain) is { } filled)
            {
                return Read(filled, receiver);
            }
        }

        return base.Get(key, receiver);
    }

    private protected static JsValue Read(MemberCache.Entry e, JsValue receiver)
    {
        JsValue v = e.Holder!.Slots[e.Slot];
        if (!e.IsAccessor)
        {
            return v;
        }

        var pair = (AccessorPair)v.Ref!;
        return pair.Getter is { } getter ? getter.Call(receiver, default) : e.Holder.ReadWithoutGetter(e.Slot, pair, receiver);
    }
}

/// <summary>The members found on the interface prototypes of one interface, by name, with the shapes they were found under.</summary>
internal sealed class MemberCache
{
    private const int Capacity = 8;

    /// <summary>The longest chain a hit is remembered for, the receiver and the holder included.</summary>
    private const int MaxDepth = 8;

    internal readonly Entry[] Entries = new Entry[Capacity];
    internal int Count;
    private int _next;

    /// <summary>The remembered hit for <paramref name="name"/> that holds for <paramref name="receiver"/> and its prototypes as they are now.</summary>
    internal Entry? Find(JsObject receiver, string name)
    {
        for (int i = 0; i < Count; i++)
        {
            Entry e = Entries[i];
            if (e.Holder is not null && string.Equals(e.Name, name, StringComparison.Ordinal) && e.Matches(receiver))
            {
                return e;
            }
        }

        return null;
    }

    /// <summary>
    /// Names that <see cref="TryFill"/> found on no object of a chain: <see cref="Entry.Holder"/> is null and the chain ends
    /// at the last prototype. Kept apart, so that they never push out a member.
    /// </summary>
    private readonly Entry?[] _absent = new Entry?[2];
    private int _nextAbsent;

    internal bool IsAbsent(JsObject receiver, string name)
    {
        foreach (Entry? e in _absent)
        {
            if (e is not null && string.Equals(e.Name, name, StringComparison.Ordinal) && e.Matches(receiver))
            {
                return true;
            }
        }

        return false;
    }

    internal void Clear()
    {
        Array.Clear(_absent);
        _nextAbsent = 0;
        Array.Clear(Entries);
        Count = 0;
        _next = 0;
    }

    internal sealed class Entry
    {
        internal string Name = string.Empty;
        internal Shape[] Chain = [];
        internal int[] Versions = [];
        internal JsObject? Holder;
        internal int Slot;
        internal bool IsAccessor;

        /// <summary>Whether the receiver and the prototypes behind it still have the shapes this entry was made under.</summary>
        internal bool Matches(JsObject receiver)
        {
            JsObject? o = receiver;
            Shape[] chain = Chain;
            for (int i = 0; i < chain.Length; i++)
            {
                if (o is null || !ReferenceEquals(o.Shape, chain[i]) || o.Shape.Version != Versions[i])
                {
                    return false;
                }

                o = o.Shape.Proto;
            }

            return true;
        }
    }

    /// <summary>
    /// Looks the name up along the prototype chain and, when it is found on an interface prototype of <paramref name="iface"/> with only
    /// plain objects, or deferred ones whose lookups settle, between, remembers where. Returns null when the name is not cacheable (an
    /// index, found elsewhere, or another kind of object or other deferred object on the way), and allocates nothing then: a name that cannot be cached is asked for again on every read.
    /// </summary>
    /// <remarks>
    /// <paramref name="rememberAbsent"/>: the caller's answer for a name nowhere on the chain is undefined, and it asks
    /// <see cref="IsAbsent"/> first. A receiver with named properties may not ask for this: one can appear without its shape
    /// changing.
    /// </remarks>
    internal Entry? TryFill(JsObject receiver, JsInterface iface, string name, PropertyKey key, bool rememberAbsent = false)
    {
        // An index can be a property that no shape lists (an element of an array, a character of a String object, a platform object's
        // indexed property).
        if (name.Length > 0 && char.IsAsciiDigit(name[0]))
        {
            return null;
        }

        JsObject? o = receiver;
        bool deferred = false;
        for (int depth = 1; o is not null && depth <= MaxDepth; depth++)
        {
            // A receiver with named properties may be asked: its caller has already found that it does not have the name itself.
            // Behind it, only objects of the plain kind are passed, as interface prototypes are: an array, a proxy or any other kind may
            // have a property its shape does not list, such as an array's length.
            // A dictionary grows in place, so the entry notes versions too. Of the deferred objects only those whose lookups settle what
            // they find will do (functions made on first use).
            if (depth > 1 && o.GetType() != typeof(JsObject) && o is not ObjectPrototypeObject)
            {
                return null;
            }

            // A deferred object lists all its keys, or takes a new shape when it creates them, so a miss on it can be
            // remembered; a member found behind one that does not settle cannot.
            if (o.Lazy && o.Shape.Pending is not MethodTable)
            {
                if (!rememberAbsent)
                {
                    return null;
                }

                deferred = true;
            }

            int slot = o.Shape.Lookup(key, out PropFlags flags);
            if (slot >= 0)
            {
                if (deferred || ReferenceEquals(o, receiver) || !IsInterfacePrototype(iface, o))
                {
                    return null;
                }

                Entry e = Snapshot(receiver, name, depth);
                e.Holder = o;
                e.Slot = slot;
                e.IsAccessor = (flags & PropFlags.Accessor) != 0;
                Entries[_next] = e;
                _next = (_next + 1) % Capacity;
                Count = Math.Min(Count + 1, Capacity);
                return e;
            }

            o = o.Shape.Proto;
            if (o is null && rememberAbsent)
            {
                _absent[_nextAbsent] = Snapshot(receiver, name, depth);
                _nextAbsent = (_nextAbsent + 1) % _absent.Length;
            }
        }

        return null;
    }

    /// <summary>An entry with the shapes of the first <paramref name="depth"/> objects of the chain as they are now.</summary>
    private static Entry Snapshot(JsObject receiver, string name, int depth)
    {
        var chain = new Shape[depth];
        var versions = new int[depth];
        JsObject? link = receiver;
        for (int i = 0; i < depth; i++)
        {
            chain[i] = link!.Shape;
            versions[i] = link.Shape.Version;
            link = link.Shape.Proto;
        }

        return new Entry { Name = name, Chain = chain, Versions = versions };
    }

    private static bool IsInterfacePrototype(JsInterface iface, JsObject o)
    {
        for (JsInterface? i = iface; i is not null; i = i.Parent)
        {
            if (ReferenceEquals(i.Prototype, o))
            {
                return true;
            }
        }

        return false;
    }
}
