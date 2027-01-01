using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A group of built-ins that a realm creates together, the first time a script (or the engine on its behalf) reaches any of them.
/// The members are in the order the realm used to create them all up front, which is also the order that decides the key order of
/// shared objects: an area never adds to an object another area owns, except through the steps listed in <c>Builtins.FillArea</c>.
/// </summary>
internal enum Area : byte
{
    Basics,
    Object,
    Function,
    Errors,
    Symbol,
    Iterators,
    Array,
    String,

    // Boolean, Number, the URI functions and BigInt were one area; they are separate so a script that names only Number does not build the rest.
    // Creating them in this order gives the global object the key order the single area gave it.
    Boolean,
    Number,
    Uri,
    BigInt,
    Promise,
    Generators,
    Globals,
    MathJson,
    Collections,
    Weak,
    Disposal,
    Reflect,
    Date,
    Temporal,
    Proxy,
    BinaryData,
    Host,
    RegExp,
    Intl,
}

internal sealed partial class Realm
{
    /// <summary>True once the area's creation has started (it may still be running).</summary>
    internal bool AreaStarted(Area area) => (_areas & (1u << (int)area)) != 0;

    /// <summary>
    /// Creates the area's built-ins unless that already happened or is happening. The creation runs in this realm with this realm's
    /// agent current, whatever the caller was doing: the realm a cross-realm call reached, a host reading a property outside any run.
    /// Creation is the engine's own work and is not charged to the script's limits.
    /// </summary>
    internal void EnsureArea(Area area)
    {
        uint bit = 1u << (int)area;
        if ((_areas & bit) != 0)
        {
            return;
        }

        _areas |= bit;
        Agent? old = Agent.Enter(Agent);
        Realm saved = Agent.Realm;
        Agent.Realm = this;
        _fillDepth++;
        Area outerArea = _fillArea;
        int outerTables = _fillTables;
        _fillArea = area;
        _fillTables = 0;
        try
        {
            Builtins.FillArea(this, area);
        }
        finally
        {
            _fillArea = outerArea;
            _fillTables = outerTables;
            Agent.Realm = saved;
            Agent.Leave(old);
            if (--_fillDepth == 0 && _filled is not null)
            {
                // The objects built meanwhile keep methods outstanding; changes to them now go through Realize.
                List<MethodTable> tables = _filled;
                _filled = null;
                foreach (MethodTable t in tables)
                {
                    t.Seal();
                }
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="fill"/> as ordinary script-time code even when a lookup reached it in the middle of an area: the object it fills is not
    /// part of that area, and must neither take one of the area's shared-layout numbers nor leave deferred methods behind.
    /// </summary>
    internal void FillOutsideArea(JsObject target, Action<Realm, JsObject> fill)
    {
        int depth = _fillDepth;
        _fillDepth = 0;
        try
        {
            fill(this, target);
        }
        finally
        {
            _fillDepth = depth;
        }
    }

    private int _fillDepth;
    private Area _fillArea;
    private int _fillTables;

    /// <summary>
    /// The number of the next object an area gives deferred methods to, among the objects of the area being built: the same in every engine,
    /// so it names the object's <see cref="SharedLayout"/>. Negative when the area has made more objects than layouts are kept for.
    /// </summary>
    internal int NextTableId() => _fillTables < SharedLayout.TablesPerArea ? ((int)_fillArea * SharedLayout.TablesPerArea) + _fillTables++ : -1;
    private List<MethodTable>? _filled;

    /// <summary>True while an area is being built, which is when built-in methods are recorded instead of created.</summary>
    internal bool Filling => _fillDepth > 0;

    internal void NoteFilled(MethodTable table) => (_filled ??= []).Add(table);

    /// <summary>Creates every area, in the original order.</summary>
    internal void EnsureAllAreas()
    {
        for (int i = 0; i <= (int)Area.Intl; i++)
        {
            EnsureArea((Area)i);
        }
    }

    /// <summary>Test hook: marks every area as started without creating it, so a caller can create them one by one in an order of its choosing.</summary>
    internal void SuppressAreas() => _areas = uint.MaxValue;
}

/// <summary>
/// The contents of a built-in prototype that exist from the start but are filled in on first use: <c>Object.prototype</c> and
/// <c>Function.prototype</c>. The object holds a pending dictionary shape; the first lookup that reaches it (a hit on it is impossible
/// while it is empty) creates the area it belongs to, so a script that never looks anything up on it never pays for it.
/// </summary>
internal sealed class ShellContents : PendingContents
{
    private readonly Realm _realm;
    private JsObject _owner = null!;
    private readonly Area _area;
    private bool _begun;

    internal ShellContents(Realm realm, Area area)
    {
        _realm = realm;
        _area = area;
    }

    /// <summary>The empty pending shape the object is constructed with.</summary>
    internal Shape NewShape(JsObject? proto) => Shape.NewPending(proto, this);

    /// <summary>Ties this to the object that was constructed with <see cref="NewShape"/>.</summary>
    internal void Bind(JsObject owner)
    {
        _owner = owner;
        owner.Lazy = true;
    }

    internal override Shape? Resolve(Shape shape, PropertyKey key)
    {
        // Most misses on these two prototypes are lookups that walk the prototype chain for a name nobody defines (toJSON, then, a data key).
        // The names the area gives each of them are fixed, so a name outside them is absent without building the area.
        if (!_begun && !Defines(_area, key))
        {
            return null;
        }

        Complete();
        return _owner.Shape;
    }

    /// <summary>Whether the Object or Function area gives <c>Object.prototype</c> or <c>Function.prototype</c> this key. A test compares the lists with what the areas create.</summary>
    internal static bool Defines(Area area, PropertyKey key)
    {
        if (area != Area.Object && area != Area.Function)
        {
            return true;
        }

        if (key.Ref is string name)
        {
            return area == Area.Object
                ? name is "constructor" or "__defineGetter__" or "__defineSetter__" or "hasOwnProperty" or "__lookupGetter__" or "__lookupSetter__" or "isPrototypeOf"
                    or "propertyIsEnumerable" or "toString" or "valueOf" or "__proto__" or "toLocaleString"
                : name is "length" or "name" or "constructor" or "apply" or "bind" or "call" or "toString" or "caller" or "arguments";
        }

        return area == Area.Function && ReferenceEquals(key.Ref, WellKnown.HasInstance);
    }

    internal override void Complete()
    {
        if (_begun)
        {
            return;
        }

        _begun = true;
        JsObject o = _owner;
        o.Shape = Shape.RootFor(o.Shape.Proto);
        o.Lazy = false;
        if (o is FunctionPrototypeObject)
        {
            // ECMA-262 20.2.3: Function.prototype is a function with length 0 and name "", before anything else is added to it.
            o.AddProperty("length", JsValue.FromNumber(0), PropFlags.Configurable);
            o.AddProperty("name", JsValue.FromString(string.Empty), PropFlags.Configurable);
        }

        _realm.EnsureArea(_area);
    }
}

/// <summary>
/// An object whose properties are created the first time anything looks at it: a built-in object that almost no script reads, such as
/// <c>Array.prototype[@@unscopables]</c>. The object starts with an empty pending shape; any lookup, key listing or change fills it first,
/// the same way <see cref="ShellContents"/> does for <c>Object.prototype</c>, so a reader that goes through <see cref="Shape.Lookup"/> sees the whole object.
/// </summary>
internal sealed class DeferredContents : PendingContents
{
    private readonly Realm _realm;
    private readonly Action<Realm, JsObject> _fill;
    private JsObject _owner = null!;
    private bool _begun;

    private DeferredContents(Realm realm, Action<Realm, JsObject> fill)
    {
        _realm = realm;
        _fill = fill;
    }

    /// <summary>Makes the object; <paramref name="fill"/> defines its properties in <paramref name="realm"/> and should not capture anything (pass a static lambda).</summary>
    internal static JsObject Create(Realm realm, JsObject? proto, Action<Realm, JsObject> fill)
    {
        var contents = new DeferredContents(realm, fill);
        var o = new JsObject(Shape.NewPending(proto, contents));
        contents._owner = o;
        o.Lazy = true;
        return o;
    }

    internal override Shape? Resolve(Shape shape, PropertyKey key)
    {
        Complete();
        return _owner.Shape;
    }

    internal override void Complete()
    {
        if (_begun)
        {
            return;
        }

        _begun = true;
        JsObject o = _owner;
        o.Shape = Shape.RootFor(o.Shape.Proto);
        o.Lazy = false;
        _realm.FillOutsideArea(o, _fill);
    }
}

/// <summary>
/// A global object, the default one or a host's: its built-in properties are created area by area, when a lookup misses a name some
/// area defines. The shape stays in dictionary mode (a global read is a hash probe either way), and <see cref="AppendOwnKeys"/> lists
/// the built-ins first, in the order they were once all created in, whenever each of them was in fact made.
/// </summary>
internal sealed class GlobalContents : PendingContents
{
    private readonly Realm _realm;
    private HashSet<string>? _removed;

    internal GlobalContents(Realm realm)
    {
        _realm = realm;
    }

    internal override Shape? Resolve(Shape shape, PropertyKey key)
    {
        if (key.Ref is string name && AreaTables.GlobalArea(name, out Area area) && !_realm.AreaStarted(area))
        {
            _realm.EnsureArea(area);
            return shape;
        }

        return null;
    }

    internal override void Complete() => _realm.EnsureAllAreas();

    /// <summary>
    /// Notes that the property <paramref name="key"/> is being removed. A built-in that is deleted and defined again belongs after the
    /// others, as it did when they all existed from the start.
    /// </summary>
    internal void NoteRemoved(PropertyKey key)
    {
        if (key.Ref is string s && Rank(s) >= 0)
        {
            (_removed ??= new HashSet<string>(StringComparer.Ordinal)).Add(s);
        }
    }

    /// <summary>OrdinaryOwnPropertyKeys (10.1.11.1) of a global object whose areas have all been made.</summary>
    internal void AppendOwnKeys(Shape shape, List<PropertyKey> keys)
    {
        var all = new List<PropertyKey>(shape.LiveCount);
        shape.CollectKeys(all);
        AppendInCreationOrder(all, keys);
    }

    // Where a name stands among the built-ins, or -1 when it is an ordinary property: a name the engine gives only its test host is
    // the host's own on any other (a window's print).
    private int Rank(string name)
        => AreaTables.GlobalArea(name, out Area area) && (area != Area.Host || _realm.Agent.InstallTest262Host) ? AreaTables.GlobalRank(name) : -1;

    // The built-ins existed before anything a host or a script added, so they come first, in the order they were once all created in;
    // then every other name in the order it was added. AppendOrdered moves integer keys to the front and symbols to the end.
    private void AppendInCreationOrder(List<PropertyKey> present, List<PropertyKey> keys)
    {
        var builtin = new List<(int Rank, PropertyKey Key)>();
        var rest = new List<PropertyKey>(present.Count);
        foreach (PropertyKey k in present)
        {
            int rank = k.Ref is string s && (_removed is null || !_removed.Contains(s)) ? Rank(s) : -1;
            if (rank >= 0)
            {
                builtin.Add((rank, k));
            }
            else
            {
                rest.Add(k);
            }
        }

        builtin.Sort(static (a, b) => a.Rank.CompareTo(b.Rank));
        keys.EnsureCapacity(keys.Count + present.Count);
        var ordered = new List<PropertyKey>(present.Count);
        foreach ((int, PropertyKey Key) b in builtin)
        {
            ordered.Add(b.Key);
        }

        ordered.AddRange(rest);
        JsObject.AppendOrdered(ordered, keys);
    }

    /// <summary>
    /// The own keys of <paramref name="o"/> among which every enumerable one is, in <see cref="JsObject.OwnKeys"/> order: what a listing
    /// of enumerable properties alone needs. A global object answers it without making its built-ins, which are not enumerable, so
    /// that a host or a script that lists a window's properties does not pay for every built-in of every frame.
    /// </summary>
    internal static void CollectEnumerationKeys(JsObject o, List<PropertyKey> keys)
    {
        // Only an object that lists its keys as an ordinary one does: the exotic global of a host may have keys of its own.
        if (o.Shape.Pending is GlobalContents contents && (o is GlobalObject || o.GetType() == typeof(JsHostObject) || o.GetType() == typeof(JsObject)))
        {
            var present = new List<PropertyKey>(o.Shape.LiveCount);
            o.Shape.CollectKeys(present);
            var listed = new List<PropertyKey>(present.Count);
            foreach (PropertyKey k in present)
            {
                if (k.Ref is not string name || !AreaTables.GlobalArea(name, out Area area))
                {
                    listed.Add(k);
                }
                else if (o.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
                {
                    // An area not made yet may still define this name, and with other attributes.
                    if (!contents.IsSettled(area))
                    {
                        o.OwnKeys(keys);
                        return;
                    }

                    listed.Add(k);
                }
            }

            contents.AppendInCreationOrder(listed, keys);
            return;
        }

        o.OwnKeys(keys);
    }

    // Whether no area still to be made defines a name of this one: it is made already, or gives this agent nothing.
    private bool IsSettled(Area area) => _realm.AreaStarted(area) || (area == Area.Host && !_realm.Agent.InstallTest262Host);

    /// <summary>
    /// Makes a host-defined global object create the built-ins by area like the default one: its shape goes to dictionary mode with this
    /// as the hook, so a lookup of a built-in name that the object lacks creates the area that owns the name. A global that is already
    /// pending something else gets every area now.
    /// </summary>
    internal static void Attach(Realm realm, JsObject global)
    {
        Shape shape = global.Shape;
        if (shape.Pending is not null)
        {
            realm.EnsureAllAreas();
            return;
        }

        Shape dictionary = shape.IsDictionary ? shape : shape.ToDictionary();
        dictionary.Pending = new GlobalContents(realm);
        global.Shape = dictionary;
    }
}

/// <summary>The global object (ECMA-262 9.3.3 / 19.1).</summary>
internal sealed class GlobalObject : JsObject
{
    internal GlobalObject(Realm realm, JsObject objectPrototype)
        : base(Shape.NewPending(objectPrototype, new GlobalContents(realm)))
    {
    }
}

/// <summary>The intrinsics of a realm by spec name. A name that belongs to an area not created yet creates the area first.</summary>
internal sealed class IntrinsicTable
{
    private readonly Realm _realm;
    private readonly Dictionary<string, JsObject> _map = new(StringComparer.Ordinal);

    internal IntrinsicTable(Realm realm)
    {
        _realm = realm;
    }

    internal JsObject this[string name]
    {
        get => TryGetValue(name, out JsObject? o) ? o : throw new KeyNotFoundException("No intrinsic named " + name);
        set => _map[name] = value;
    }

    internal bool TryGetValue(string name, [NotNullWhen(true)] out JsObject? value)
    {
        if (_map.TryGetValue(name, out value))
        {
            return true;
        }

        if (AreaTables.IntrinsicArea(name, out Area area) && !_realm.AreaStarted(area))
        {
            _realm.EnsureArea(area);
            return _map.TryGetValue(name, out value);
        }

        value = null;
        return false;
    }

    internal JsObject? GetValueOrDefault(string name) => TryGetValue(name, out JsObject? o) ? o : null;

    /// <summary>The names created so far (after every area exists, all of them).</summary>
    internal IEnumerable<string> CreatedNames => _map.Keys;

}

/// <summary>The error prototypes of a realm by constructor name; the Error area creates them.</summary>
internal sealed class ErrorPrototypeTable
{
    private readonly Realm _realm;
    private readonly Dictionary<string, JsObject> _map = new(StringComparer.Ordinal);

    internal ErrorPrototypeTable(Realm realm)
    {
        _realm = realm;
    }

    private static Area AreaOf(string name) => name == "SuppressedError" ? Area.Disposal : Area.Errors;

    internal JsObject this[string name]
    {
        get
        {
            _realm.EnsureArea(AreaOf(name));
            return _map[name];
        }
        set => _map[name] = value;
    }

    /// <summary>The error type <paramref name="prototype"/> belongs to, among those made so far, or null.</summary>
    internal string? NameOf(JsObject prototype)
    {
        foreach ((string name, JsObject p) in _map)
        {
            if (ReferenceEquals(p, prototype))
            {
                return name;
            }
        }

        return null;
    }

    internal bool TryGetValue(string name, [NotNullWhen(true)] out JsObject? value)
    {
        _realm.EnsureArea(AreaOf(name));
        return _map.TryGetValue(name, out value);
    }
}
