using System.Runtime.CompilerServices;
namespace RecursiveAI.OneEcma;

/// <summary>A property descriptor with presence bits (ECMA-262 6.2.6).</summary>
internal struct PropertyDescriptor
{
    internal JsValue Value;
    internal JsValue Get;
    internal JsValue Set;
    internal bool HasValue;
    internal bool HasGet;
    internal bool HasSet;
    internal bool HasWritable;
    internal bool HasEnumerable;
    internal bool HasConfigurable;
    internal bool Writable;
    internal bool Enumerable;
    internal bool Configurable;

    internal readonly bool IsAccessor => HasGet || HasSet;

    internal readonly bool IsData => HasValue || HasWritable;

    internal readonly bool IsGeneric => !IsAccessor && !IsData;

    internal static PropertyDescriptor Data(JsValue v, PropFlags f) => new()
    {
        Value = v, HasValue = true, HasWritable = true, HasEnumerable = true, HasConfigurable = true,
        Writable = (f & PropFlags.Writable) != 0, Enumerable = (f & PropFlags.Enumerable) != 0, Configurable = (f & PropFlags.Configurable) != 0,
    };

    internal static PropertyDescriptor Accessor(JsValue g, JsValue s, PropFlags f) => new()
    {
        Get = g, Set = s, HasGet = true, HasSet = true, HasEnumerable = true, HasConfigurable = true,
        Enumerable = (f & PropFlags.Enumerable) != 0, Configurable = (f & PropFlags.Configurable) != 0,
    };

    internal readonly PropFlags ToFlags()
    {
        PropFlags f = 0;
        if (Writable)
        {
            f |= PropFlags.Writable;
        }

        if (Enumerable)
        {
            f |= PropFlags.Enumerable;
        }

        if (Configurable)
        {
            f |= PropFlags.Configurable;
        }

        if (IsAccessor)
        {
            f = (f & ~PropFlags.Writable) | PropFlags.Accessor;
        }

        return f;
    }
}

/// <summary>
/// An ECMAScript object with the ordinary internal methods of ECMA-262 10.1. Exotic objects derive and override
/// the virtual internal methods; fast paths in the interpreter check for the common ordinary case first.
/// </summary>
public class JsObject
{
    internal Shape Shape;
    internal JsValue[] Slots;
    internal bool Extensible = true;

    /// <summary>
    /// Whether this object is a Proxy exotic object (ECMA-262 10.5): one made by <c>new Proxy</c> or <c>Proxy.revocable</c>, in any realm,
    /// revoked or not. Runs no script and calls no trap, and does not look at the target. It is <see langword="false"/> for a window proxy
    /// (<see cref="JsRealm.NewWindowProxy"/>), guarded or not, which is a different kind of exotic object (HTML 7.2.2). A proxy whose target
    /// is a function is also callable, so a host that classifies values asks this before <see cref="JsRealm.IsCallable"/>.
    /// </summary>
    public bool IsProxy => this is ProxyObject;

    /// <summary>
    /// Whether this object is a Proxy exotic object that has been revoked (ECMA-262 28.2.2.1.1), after which its internal methods throw a
    /// TypeError. <see langword="false"/> for every other object, and for a proxy whose target is a revoked proxy. Runs no script.
    /// </summary>
    public bool IsRevokedProxy => this is ProxyObject { IsRevoked: true };

    // Few objects are prototypes, have private elements or are WeakMap keys, so all three live aside and cost the others one reference.
    private Rare? _rare;

    private sealed class Rare
    {
        internal Shape? ChildRoot;
        internal Shape? ApartRoot;
        internal Shape?[]? FunctionShapes;
        internal Dictionary<PrivateName, PrivateElement>? Privates;
        internal KeyData? WeakData;
    }

    /// <summary>The root shape of objects that have this one as their prototype.</summary>
    internal Shape? ChildRoot => _rare?.ChildRoot;

    internal Shape EnsureChildRoot()
    {
        NoteOwnState();
        return (_rare ??= new Rare()).ChildRoot ??= new Shape(null, default, 0, this, false);
    }

    /// <summary>The layouts of new functions with this prototype, one per variant (see <see cref="Realm.FunctionShape"/>).</summary>
    internal Shape?[] FunctionShapes => (_rare ??= new Rare()).FunctionShapes ??= new Shape?[4];

    /// <summary>
    /// The root shape of objects with this prototype whose reads are exotic (see <see cref="ReadsApart"/>). It is not
    /// <see cref="ChildRoot"/>, so no ordinary object ever has the shape of one of them.
    /// </summary>
    internal Shape EnsureApartRoot()
    {
        NoteOwnState();
        return (_rare ??= new Rare()).ApartRoot ??= new Shape(null, default, 0, this, false);
    }

    /// <summary>
    /// For the constructor of an object whose [[Get]] is its own: sets <see cref="OverridesGet"/> and moves the still empty object
    /// to shapes apart from those of ordinary objects. A site cache compares shapes only, so what it learnt from an ordinary object
    /// would otherwise answer for this one without asking it.
    /// </summary>
    private protected void ReadsApart()
    {
        OverridesGet = true;
        Shape = Shape.ApartRootFor(Shape.Proto);
    }

    /// <summary>The <c>WeakMap</c> values this object holds as a key, or null.</summary>
    internal KeyData? WeakData => _rare?.WeakData;

    internal KeyData EnsureWeakData() => (_rare ??= new Rare()).WeakData ??= new KeyData();

    /// <summary>One more than the number the record log gave this object when it first crossed to .NET, or 0. The recording engine owns it (an object lives in one agent); it holds no reference, so numbering never keeps an object alive.</summary>
    internal int RecordId;

    /// <summary>True while an own property is still deferred (see <see cref="ScriptFunction"/>). Anything that changes or lists own properties calls <see cref="Realize"/> first.</summary>
    internal bool Lazy;

    /// <summary>The number of own properties of an ordinary object, counting any that are still to be created on demand.</summary>
    internal int OwnPropertyCount
    {
        get
        {
            Shape.Pending?.Complete();
            return Shape.LiveCount;
        }
    }

    /// <summary>Creates the deferred own properties, so the object is an ordinary one again.</summary>
    internal virtual void Realize() => Shape.Pending?.Complete();

    /// <summary>Set by exotic subclasses that override <see cref="Get(PropertyKey, JsValue)"/> (Proxy, module namespaces, typed arrays).</summary>
    internal bool OverridesGet
    {
        get => (_traits & ExoticReads) != 0;
        set => _traits = (byte)(value ? _traits | ExoticReads : _traits & ~ExoticReads);
    }

    /// <summary>An array whose <c>length</c> was made read-only. Kept here because a field of its own would grow every array.</summary>
    protected bool LengthFrozen
    {
        get => (_traits & FrozenLength) != 0;
        set => _traits = (byte)(value ? _traits | FrozenLength : _traits & ~FrozenLength);
    }

    /// <summary>An array whose dense store belongs to a literal of constants and must be copied before a write (JsArray). Kept here for the same reason.</summary>
    protected bool ElementsShared
    {
        get => (_traits & SharedElements) != 0;
        set => _traits = (byte)(value ? _traits | SharedElements : _traits & ~SharedElements);
    }

    private const byte SharedElements = 64;
    private const byte ExoticReads = 1;
    private const byte FrozenLength = 2;
    private const byte SharedSlots = 4;
    private const byte DeferredSlots = 8;
    private const byte LazyAccessorSlots = 16;
    private const byte FixedPrototype = 32;
    private byte _traits;

    /// <summary>Set by exotic subclasses that override <see cref="Set"/>.</summary>
    internal bool OverridesSet
    {
        get => (_writes & ExoticWrites) != 0;
        set => _writes = (byte)(value ? _writes | ExoticWrites : _writes & ~ExoticWrites);
    }

    /// <summary>Set by <see cref="JsRealm.GuardObject"/>: every change of this object's own state is asked about first.</summary>
    internal bool Guarded
    {
        get => (_writes & GuardedWrites) != 0;
        set => _writes = (byte)(value ? _writes | GuardedWrites : _writes & ~GuardedWrites);
    }

    /// <summary><see cref="OverridesSet"/> or <see cref="Guarded"/>: a write to this object as receiver may not go straight to its storage, so no fast path and no inline cache may serve it.</summary>
    internal bool SlowWrite => (_writes & SlowWriteBits) != 0;

    /// <summary>The bits of <c>_writes</c> that make <see cref="SlowWrite"/>; optimized code tests the field itself.</summary>
    internal const int SlowWriteBits = ExoticWrites | GuardedWrites | WatchedWrites;

    private const byte ExoticWrites = 1;
    private const byte GuardedWrites = 2;
    private const byte WatchedWrites = 8;

    /// <summary>
    /// Set while a write has something to do first (see <see cref="OriginalMembers"/>): it then takes the way that finishes the object.
    /// </summary>
    internal bool WatchesWrites
    {
        set => _writes = (byte)(value ? _writes | WatchedWrites : _writes & ~WatchedWrites);
    }

    // Set, when the engine bounds wrapper chains, on a remembered wrapper until it first gets state of its own (see WrapperRetention). It
    // does not make writes slow: a write that skips every check only overwrites a property, and the property was added through one.
    private const byte UnchangedWrapper = 4;

    internal void AwaitChange() => _writes |= UnchangedWrapper;

    /// <summary>Called by whatever can make this object lead to another one: a new property, prototype, private element or weak-map value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void NoteOwnState()
    {
        // The test is inlined: every property that is added passes here, with the setting off too.
        if ((_writes & UnchangedWrapper) != 0)
        {
            FirstOwnState();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void FirstOwnState()
    {
        // Left set when the object's engine is not the one running, so that a later change is still noticed.
        if (Agent.CurrentOrNull?.Retention is { } retention && retention.Changed((JsHostObject)this))
        {
            _writes = (byte)(_writes & ~UnchangedWrapper);
        }
    }

    // One byte for both, so that asking "may this write go straight to storage" stays one test and objects do not grow.
    private byte _writes;

    /// <summary>Asks the host, when this object is guarded, about a change that is about to be made; a refusal throws.</summary>
    internal void AskBeforeChange(JsMutationKind kind, JsValue key = default)
    {
        if (Guarded)
        {
            Agent.Current.AskGuard(this, kind, key);
        }
    }

    /// <summary>The same for a change that names a property.</summary>
    internal void AskBeforeChange(JsMutationKind kind, PropertyKey key)
    {
        if (Guarded)
        {
            Agent.Current.AskGuard(this, kind, key.ToValue());
        }
    }

    internal JsObject(Shape shape)
    {
        Shape = shape;
        Slots = shape.Count == 0 ? [] : new JsValue[Math.Max(shape.Count, 4)];
    }

    /// <summary>Creates an object whose slot array is exactly as long as the shape needs; for objects that rarely gain properties.</summary>
    internal JsObject(Shape shape, bool exactSlots)
    {
        Shape = shape;
        Slots = shape.Count == 0 ? [] : new JsValue[exactSlots ? shape.Count : Math.Max(shape.Count, 4)];
    }

    /// <summary>
    /// An object whose first slots hold what many others hold too, in an array they all use until one of them writes to its own.
    /// Every write to an existing slot that can reach such an object asks for <see cref="OwnSlots"/> first: redefinition, deletion
    /// and reuse of a deleted slot. Cached and plain assignments need not, as none of the shared properties is writable until redefined.
    /// </summary>
    private protected JsObject(Shape shape, JsValue[] shared)
    {
        Shape = shape;
        Slots = shared;
        _traits = SharedSlots;
    }

    private protected void OwnSlots()
    {
        if ((_traits & SharedSlots) != 0)
        {
            _traits &= unchecked((byte)~SharedSlots);
            Slots = (JsValue[])Slots.Clone();
        }
    }

    internal JsObject(JsObject? proto)
        : this(Shape.RootFor(proto))
    {
    }

    /// <summary>
    /// The keys of a plain object (no subclass, so no exotic behaviour) whose shape has <see cref="Shape.PlainKeys"/>. While the object
    /// keeps that shape, key <c>i</c> is an own enumerable data property with its value in slot <c>i</c>.
    /// </summary>
    internal string[]? PlainKeys => !Lazy && GetType() == typeof(JsObject) ? Shape.PlainKeys : null;

    /// <summary>The builtinTag used by Object.prototype.toString and class checks.</summary>
    internal virtual string ClassName => "Object";

    /// <summary>The <c>typeof</c> result.</summary>
    internal virtual string TypeOfName => IsCallable ? "function" : "object";

    internal virtual bool IsCallable => false;

    internal virtual bool IsConstructor => false;

    internal JsObject? Proto => Shape.Proto;

    /// <summary>[[IsHTMLDDA]] (B.3.6): only the host test object has it.</summary>
    internal virtual bool IsHtmlDda => false;

    internal virtual bool IsArrayExotic() => false;

    internal virtual bool ProxyTarget(out JsObject? target, out bool revoked)
    {
        target = null;
        revoked = false;
        return false;
    }

    // ---- private elements (7.3.26 and following) ---------------------------------------------

    internal Dictionary<PrivateName, PrivateElement>? Privates => _rare?.Privates;

    private Dictionary<PrivateName, PrivateElement> EnsurePrivates() => (_rare ??= new Rare()).Privates ??= new Dictionary<PrivateName, PrivateElement>();

    internal bool PrivateHas(PrivateName n) => Privates is not null && Privates.ContainsKey(n);

    internal void PrivateFieldAdd(PrivateName n, JsValue v)
    {
        NoteOwnState();
        if (!EnsurePrivates().TryAdd(n, new PrivateElement { Kind = 0, Value = v }))
        {
            throw Errors.Type("Cannot initialize " + n.Description + " twice on the same object");
        }
    }

    internal void PrivateAddMethod(PrivateMethodDef m)
    {
        NoteOwnState();
        Dictionary<PrivateName, PrivateElement> privates = EnsurePrivates();
        // A getter and a setter of one name arrive as two definitions and merge; a slot that is already filled is a double initialization.
        if (privates.TryGetValue(m.Name, out PrivateElement? ex) && ex.Kind == 2 && m.Method is null
            && ((m.Getter is not null && ex.Getter is null) || (m.Setter is not null && ex.Setter is null)))
        {
            ex.Getter ??= m.Getter;
            ex.Setter ??= m.Setter;
            return;
        }

        PrivateElement e = m.Method is not null ? new PrivateElement { Kind = 1, Value = JsValue.FromObject(m.Method) } : new PrivateElement { Kind = 2, Getter = m.Getter, Setter = m.Setter };
        if (!privates.TryAdd(m.Name, e))
        {
            throw Errors.Type("Cannot initialize private methods of class twice on the same object");
        }
    }

    /// <summary>CreateDataPropertyOrThrow for object literal members, with a fast path for new keys on plain objects.</summary>
    internal void DefineLiteralProperty(PropertyKey key, JsValue v)
    {
        if (IsPlainStorage && Extensible && Shape.Lookup(key, out _) < 0)
        {
            AddProperty(key, v, PropFlags.Default);
            return;
        }

        CreateDataPropertyOrThrow(key, v);
    }

    // ---- calls (functions and callable proxies override) -----------------------------------

    internal virtual JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => throw Errors.Type("object is not a function");

    internal virtual JsValue Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) => throw Errors.Type("object is not a constructor");

    // ---- internal methods (ECMA-262 10.1) --------------------------------------------------

    internal virtual JsObject? GetPrototypeOf() => Shape.Proto;

    /// <summary>OrdinarySetPrototypeOf (10.1.2.1).</summary>
    internal virtual bool SetPrototypeOf(JsObject? p)
    {
        JsObject? current = GetPrototypeOf();
        if (ReferenceEquals(p, current))
        {
            return true;
        }

        if (!Extensible || ImmutablePrototype)
        {
            return false;
        }

        // Step 8: refuse cycles; stop only where [[GetPrototypeOf]] is not the ordinary one. Typed arrays, errors and platform objects
        // have exotic reads and an ordinary prototype.
        int links = 0;
        for (JsObject? q = p; q is not null; q = q is ProxyObject or JsWindowProxy ? null : q.Shape.Proto)
        {
            Agent.Link(ref links);
            if (ReferenceEquals(q, this))
            {
                return false;
            }
        }

        AskBeforeChange(JsMutationKind.SetPrototype);
        NoteOwnState();
        Shape = Shape.WithProto(p, apart: OverridesGet);
        return true;
    }

    /// <summary>True for objects with an immutable prototype (Object.prototype, 10.4.7, and those the host fixed).</summary>
    internal virtual bool ImmutablePrototype => (_traits & FixedPrototype) != 0;

    internal void FixPrototype() => _traits |= FixedPrototype;

    internal virtual bool IsExtensibleOp() => Extensible;

    /// <summary>Whether a report or a suggestion leaves the object unread: reading it would run a trap, or a guard's stand-in.</summary>
    internal bool IsOpaque => this is ProxyObject or JsWindowProxy { Guard: not null };

    internal virtual bool PreventExtensions()
    {
        AskBeforeChange(JsMutationKind.PreventExtensions);
        Extensible = false;
        return true;
    }

    // ---- accessors whose functions are made on first use (see LazyAccessor) -------------------

    internal void NoteLazyAccessors() => _traits |= LazyAccessorSlots;

    /// <summary>
    /// Whether this is an own accessor whose functions are not made yet. On a window proxy the window answers, guard or none: it says
    /// only whether something is still to be made, and whoever reads the property goes through the proxy.
    /// </summary>
    internal bool IsUnmadeAccessor(PropertyKey key)
    {
        if ((_traits & LazyAccessorSlots) == 0)
        {
            return this is JsWindowProxy proxy && proxy.Window.IsUnmadeAccessor(key);
        }

        int slot = Shape.Lookup(key, out PropFlags f);
        return slot >= 0 && (f & PropFlags.Accessor) != 0 && Slots[slot].Ref is LazyAccessor;
    }

    /// <summary>Whether this is an own property of which something is not made yet, so that it is there and nothing need be made to know it.</summary>
    internal bool HasUnmade(PropertyKey key) => IsDeferred(key) || IsUnmadeAccessor(key);

    /// <summary>Makes the functions of the accessor in <paramref name="slot"/> and keeps them there.</summary>
    internal AccessorPair MakeAccessor(int slot, LazyAccessor lazy)
    {
        int index = Slots[slot].Payload;
        AccessorPair pair = lazy.Make(index);

        // Making runs the host's factory: write only into the slot that still waits for this.
        if (slot < Slots.Length && ReferenceEquals(Slots[slot].Ref, lazy) && Slots[slot].Payload == index)
        {
            OwnSlots();
            Slots[slot] = new JsValue(pair, 0);
        }

        return pair;
    }

    /// <summary>[[Get]] of an accessor with no getter in its slot: undefined, unless something there is still to be made.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal JsValue ReadWithoutGetter(int slot, AccessorPair pair, JsValue receiver)
    {
        if (pair is LazyAccessor lazy)
        {
            return MakeAccessor(slot, lazy).Getter is { } getter ? getter.Call(receiver, default) : default;
        }

        if (pair is DeferredList list)
        {
            return list.Materialize(this, slot).Read(receiver);
        }

        return pair is DeferredProperty deferred ? deferred.Read(receiver) : default;
    }

    /// <summary>The setter of the accessor in <paramref name="slot"/> that has none there: the one still to be made, if any.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal JsObject? MakeSetter(int slot, AccessorPair pair) => pair is LazyAccessor lazy ? MakeAccessor(slot, lazy).Setter : null;

    // ---- deferred data properties (see DeferredProperty) -------------------------------------

    /// <summary>True once a deferred property was defined here (on a window proxy: always, its window may have some).</summary>
    internal bool MayDefer => (_traits & DeferredSlots) != 0;

    private protected void NoteMayDefer() => _traits |= DeferredSlots;

    /// <summary>Whether this is an own property whose value is not made yet. On a window proxy the window answers, as for <see cref="IsUnmadeAccessor"/>, and so does every index the host answers for.</summary>
    internal bool IsDeferred(PropertyKey key)
    {
        if ((_traits & DeferredSlots) == 0)
        {
            return false;
        }

        if (this is JsWindowProxy proxy)
        {
            // A child window at an index is the host's to make, like a deferred value.
            return proxy.IsHostIndex(key) || proxy.Window.IsDeferred(key);
        }

        int slot = Shape.Lookup(key, out PropFlags f);
        return slot >= 0 && (f & PropFlags.Accessor) != 0 && Slots[slot].Ref is DeferredProperty or DeferredList;
    }

    /// <summary>
    /// [[GetOwnProperty]] for a caller that asks whether the property is there and what its attributes are, and never looks at the
    /// value: a deferred property is described as the data property it is, with no value, and is not made.
    /// </summary>
    internal bool PeekOwnProperty(PropertyKey key, out PropertyDescriptor desc)
        => (_traits & (DeferredSlots | LazyAccessorSlots)) == 0 ? GetOwnProperty(key, out desc) : PeekDeferred(key, out desc);

    /// <summary>For a proxy's invariant checks, which compare values only where the property can no longer change.</summary>
    internal bool PeekForInvariant(PropertyKey key, out PropertyDescriptor desc)
    {
        bool has = PeekOwnProperty(key, out desc);
        return has && !desc.Configurable && !desc.Writable && (IsDeferred(key) || IsUnmadeAccessor(key)) ? GetOwnProperty(key, out desc) : has;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool PeekDeferred(PropertyKey key, out PropertyDescriptor desc)
    {
        if (this is JsWindowProxy proxy)
        {
            // The proxy answers for its array indexes itself.
            return proxy.Peek(key, out desc);
        }

        if (IsUnmadeAccessor(key))
        {
            Shape.Lookup(key, out PropFlags a);
            desc = PropertyDescriptor.Accessor(default, default, a);
            return true;
        }

        if (!IsDeferred(key))
        {
            return GetOwnProperty(key, out desc);
        }

        Shape.Lookup(key, out PropFlags f);
        desc = PropertyDescriptor.Data(default, f & ~PropFlags.Accessor);
        return true;
    }

    /// <summary>Gives an existing slot other attributes and another content.</summary>
    internal void ReplaceSlot(int slot, PropFlags flags, JsValue value)
    {
        if (flags != Shape.FlagsOfSlot(slot))
        {
            if (!Shape.IsDictionary)
            {
                Shape = Shape.ToDictionary();
            }

            Shape.SetFlags(slot, flags);
            Shape = Shape.Reissue();
        }

        OwnSlots();
        Slots[slot] = value;
    }

    /// <summary>Keeps in its slot what a <see cref="DeferredList"/> entry became, so that the property has one from then on.</summary>
    internal void KeepDeferred(int slot, DeferredProperty property)
    {
        OwnSlots();
        Slots[slot] = new JsValue(property, 0);
    }

    /// <summary>
    /// Defines <paramref name="key"/> as a data property whose value is made on first use. <paramref name="placeholder"/> is what the slot
    /// holds until then: a <see cref="DeferredProperty"/>, or a <see cref="DeferredList"/> and the index of this property in it.
    /// </summary>
    internal void DefineDeferred(PropertyKey key, JsValue placeholder, PropFlags flags)
    {
        _traits |= DeferredSlots;
        if (IsPlainStorage && Extensible && Shape.Lookup(key, out _) < 0)
        {
            ChargeNewProperty();
            AddProperty(key, placeholder, flags | PropFlags.Accessor);
            return;
        }

        this.DefinePropertyOrThrow(key, PropertyDescriptor.Data(default, flags));
        int slot = Shape.Lookup(key, out _);
        if (slot < 0)
        {
            throw Errors.Type("Cannot redefine property: " + key.ToString());
        }

        ReplaceSlot(slot, flags | PropFlags.Accessor, placeholder);
    }

    /// <summary>ValidateAndApplyPropertyDescriptor where the current value is not made yet: only a change that names a value can touch it.</summary>
    private bool DefineOverDeferred(PropertyKey key, in PropertyDescriptor desc, PropertyDescriptor current)
    {
        if (!desc.IsAccessor && !desc.HasValue)
        {
            if (!current.Configurable
                && ((desc.HasConfigurable && desc.Configurable) || (desc.HasEnumerable && desc.Enumerable != current.Enumerable)
                    || (desc.HasWritable && desc.Writable && !current.Writable)))
            {
                return false;
            }

            current.Writable = desc.HasWritable ? desc.Writable : current.Writable;
            current.Enumerable = desc.HasEnumerable ? desc.Enumerable : current.Enumerable;
            current.Configurable = desc.HasConfigurable ? desc.Configurable : current.Configurable;
            int slot = Shape.Lookup(key, out _);
            ReplaceSlot(slot, current.ToFlags() | PropFlags.Accessor, Slots[slot]);
            return true;
        }

        // A frozen property takes only the value it has, so that value is needed to answer.
        if (!current.Configurable && !current.Writable)
        {
            GetOwnProperty(key, out current);
        }

        return ValidateAndApply(key, IsExtensibleOp(), desc, true, current);
    }

    /// <summary>
    /// ValidateAndApplyPropertyDescriptor where the current functions are not made yet: they are made only if the change keeps one of
    /// them or has to be compared with them.
    /// </summary>
    private bool DefineOverUnmadeAccessor(PropertyKey key, in PropertyDescriptor desc, PropertyDescriptor current)
    {
        // Attributes alone (as Object.freeze changes them) leave the functions for later.
        if (desc.IsGeneric)
        {
            if (!current.Configurable && ((desc.HasConfigurable && desc.Configurable) || (desc.HasEnumerable && desc.Enumerable != current.Enumerable)))
            {
                return false;
            }

            current.Enumerable = desc.HasEnumerable ? desc.Enumerable : current.Enumerable;
            current.Configurable = desc.HasConfigurable ? desc.Configurable : current.Configurable;
            int slot = Shape.Lookup(key, out _);
            ReplaceSlot(slot, current.ToFlags() | PropFlags.Accessor, Slots[slot]);
            return true;
        }

        if (!current.Configurable || (desc.IsAccessor && !(desc.HasGet && desc.HasSet)))
        {
            GetOwnProperty(key, out current);
        }

        return ValidateAndApply(key, IsExtensibleOp(), desc, true, current);
    }

    /// <summary>OrdinaryGetOwnProperty (10.1.5.1).</summary>
    internal virtual bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        int slot = Shape.Lookup(key, out PropFlags f);
        if (slot < 0)
        {
            desc = default;
            return false;
        }

        if ((f & PropFlags.Accessor) != 0)
        {
            object? content = Slots[slot].Ref;
            if (content is DeferredList list)
            {
                content = list.Materialize(this, slot);
            }

            if (content is DeferredProperty deferred)
            {
                deferred.Make();
                return GetOwnProperty(key, out desc);
            }

            if (content is LazyAccessor lazy)
            {
                MakeAccessor(slot, lazy);
                return GetOwnProperty(key, out desc);
            }
        }

        desc = DescriptorFor(slot, f);
        return true;
    }

    internal PropertyDescriptor DescriptorFor(int slot, PropFlags f)
    {
        if ((f & PropFlags.Accessor) != 0)
        {
            var pair = (AccessorPair)Slots[slot].Ref!;
            return PropertyDescriptor.Accessor(pair.Getter is null ? default : JsValue.FromObject(pair.Getter), pair.Setter is null ? default : JsValue.FromObject(pair.Setter), f);
        }

        return PropertyDescriptor.Data(Slots[slot], f);
    }

    /// <summary>OrdinaryDefineOwnProperty (10.1.6.1).</summary>
    internal virtual bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        AskBeforeChange(JsMutationKind.DefineProperty, key);
        return OrdinaryDefineOwnProperty(key, desc);
    }

    /// <summary>OrdinaryDefineOwnProperty for a caller that has asked the guard itself.</summary>
    internal bool OrdinaryDefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        bool has = PeekOwnProperty(key, out PropertyDescriptor current);
        if (has && IsDeferred(key))
        {
            return DefineOverDeferred(key, desc, current);
        }

        if (has && IsUnmadeAccessor(key))
        {
            return DefineOverUnmadeAccessor(key, desc, current);
        }

        return ValidateAndApply(key, IsExtensibleOp(), desc, has, current);
    }

    /// <summary>ValidateAndApplyPropertyDescriptor (10.1.6.3).</summary>
    internal bool ValidateAndApply(PropertyKey key, bool extensible, in PropertyDescriptor desc, bool has, in PropertyDescriptor current)
    {
        if (!has)
        {
            if (!extensible)
            {
                return false;
            }

            PropFlags f = desc.ToFlags();
            ChargeNewProperty();
            if (desc.IsAccessor)
            {
                AddProperty(key, new JsValue(new AccessorPair(desc.Get.AsObject, desc.Set.AsObject), 0), f | PropFlags.Accessor);
            }
            else
            {
                AddProperty(key, desc.HasValue ? desc.Value : default, f);
            }

            return true;
        }

        if (!current.Configurable)
        {
            if (desc.HasConfigurable && desc.Configurable)
            {
                return false;
            }

            if (desc.HasEnumerable && desc.Enumerable != current.Enumerable)
            {
                return false;
            }

            if (!desc.IsGeneric && desc.IsAccessor != current.IsAccessor)
            {
                return false;
            }

            if (current.IsAccessor)
            {
                if ((desc.HasGet && !Ops.SameValue(desc.Get, current.Get)) || (desc.HasSet && !Ops.SameValue(desc.Set, current.Set)))
                {
                    return false;
                }
            }
            else if (!current.Writable)
            {
                if (desc.HasWritable && desc.Writable)
                {
                    return false;
                }

                if (desc.HasValue && !Ops.SameValue(desc.Value, current.Value))
                {
                    return false;
                }
            }
        }

        bool enumerable = desc.HasEnumerable ? desc.Enumerable : current.Enumerable;
        bool configurable = desc.HasConfigurable ? desc.Configurable : current.Configurable;
        PropertyDescriptor result;
        if (desc.IsGeneric)
        {
            result = current;
            result.Enumerable = enumerable;
            result.Configurable = configurable;
        }
        else if (desc.IsAccessor)
        {
            result = PropertyDescriptor.Accessor(
                desc.HasGet ? desc.Get : (current.IsAccessor ? current.Get : default),
                desc.HasSet ? desc.Set : (current.IsAccessor ? current.Set : default),
                0);
            result.Enumerable = enumerable;
            result.Configurable = configurable;
        }
        else
        {
            result = PropertyDescriptor.Data(
                desc.HasValue ? desc.Value : (current.IsAccessor ? default : current.Value),
                0);
            result.Writable = desc.HasWritable ? desc.Writable : (!current.IsAccessor && current.Writable);
            result.Enumerable = enumerable;
            result.Configurable = configurable;
        }

        ReplaceProperty(key, result);
        return true;
    }

    // ---- storage primitives ----------------------------------------------------------------

    /// <summary>Property count from which each added property is charged to the allocation budget.</summary>
    private const int PropertyChargeFrom = 32;

    /// <summary>Estimated bytes per added property: a 16-byte slot, a shape or dictionary entry and the key.</summary>
    private const int PropertyBytes = 96;

    /// <summary>
    /// Bills the allocation budget for a property a script is about to add. An object that keeps gaining keys (a script using one as a
    /// map) costs a slot, a shape or dictionary entry and the key each time; small objects stay free, and built-in setup, which adds
    /// properties through <see cref="AddProperty"/> directly, is not billed.
    /// </summary>
    internal void ChargeNewProperty()
    {
        if (Shape.Count >= PropertyChargeFrom)
        {
            Agent.CurrentOrNull?.Alloc(PropertyBytes);
        }
    }

    /// <summary>Bills <paramref name="count"/> properties about to be added together; see <see cref="ChargeNewProperty"/>.</summary>
    internal void ChargeNewProperties(int count)
    {
        long billable = (long)Shape.Count + count - PropertyChargeFrom;
        if (billable > 0)
        {
            Agent.CurrentOrNull?.Alloc(Math.Min(billable, count) * PropertyBytes);
        }
    }

    /// <summary>Adds a property known to be absent.</summary>
    internal void AddProperty(PropertyKey key, JsValue value, PropFlags flags)
    {
        // A function still without its "prototype" object can take other properties as it is (see ScriptFunction).
        if (Lazy && this is not ScriptFunction)
        {
            Realize();
        }

        AppendOwn(key, value, flags);
    }

    /// <summary>The add itself, which leaves deferred contents as they are (see <see cref="MethodTable.TryAppend"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void AppendOwn(PropertyKey key, JsValue value, PropFlags flags)
    {
        NoteOwnState();
        int slot = Shape.Count;
        Shape root = Shape;
        Shape = Shape.Add(key, flags);
        if (slot >= Slots.Length)
        {
            GrowSlots(slot, root);
        }
        else
        {
            OwnSlots();
        }

        JsValue.Copy(ref Slots[slot], value);
    }

    /// <summary>
    /// Adds the property that <paramref name="next"/>, a transition of the current ordinary shape, appends. The caller has established
    /// that this object may add it (see <see cref="ChainHit.NextId"/>).
    /// </summary>
    internal void AppendProperty(Shape next, JsValue value)
    {
        NoteOwnState();
        int slot = Shape.Count;
        Shape root = Shape;
        Shape = next;
        if (slot >= Slots.Length)
        {
            GrowSlots(slot, root);
        }
        else
        {
            OwnSlots();
        }

        JsValue.Copy(ref Slots[slot], value);
    }

    /// <summary>
    /// Makes room for slot <paramref name="slot"/>. Objects built by one constructor share a root shape, which knows how many properties
    /// the longest of them has reached (see <see cref="Shape.SlotHint"/>), so the next one allocates its slots once and no larger.
    /// </summary>
    private void GrowSlots(int slot, Shape before)
    {
        // Either way the slots end up in an array of this object's own, so none are shared from here on.
        _traits &= unchecked((byte)~SharedSlots);
        if (Slots.Length == 0 && before is { Parent: null, IsDictionary: false, SlotHint: > 0 })
        {
            Slots = new JsValue[Math.Max(before.SlotHint, slot + 1)];
            return;
        }

        Array.Resize(ref Slots, Math.Max(4, Slots.Length * 2));
    }

    /// <summary>Overwrites an existing own property with the (complete) descriptor, changing attributes if needed.</summary>
    internal void ReplaceProperty(PropertyKey key, in PropertyDescriptor d)
    {
        if (Lazy)
        {
            Realize();
        }

        int slot = Shape.Lookup(key, out PropFlags old);
        PropFlags f = d.ToFlags();
        if (f != old)
        {
            if (!Shape.IsDictionary)
            {
                Shape = Shape.ToDictionary();
            }

            Shape.SetFlags(slot, f);
            Shape = Shape.Reissue();
        }

        OwnSlots();
        Slots[slot] = d.IsAccessor ? new JsValue(new AccessorPair(d.Get.AsObject, d.Set.AsObject), 0) : d.Value;
    }

    /// <summary>Creates or overwrites an own data property without any checks (used while building built-ins).</summary>
    internal void DefineDirect(PropertyKey key, JsValue value, PropFlags flags = PropFlags.Default)
    {
        if (Lazy)
        {
            Realize();
        }

        if (!Shape.IsDictionary)
        {
            MethodTable.TryBegin(this);
        }

        int slot = Shape.Lookup(key, out PropFlags old);
        if (slot < 0)
        {
            AddProperty(key, value, flags);
            return;
        }

        if (old != flags)
        {
            if (!Shape.IsDictionary)
            {
                Shape = Shape.ToDictionary();
            }

            Shape.SetFlags(slot, flags);
            Shape = Shape.Reissue();
        }

        OwnSlots();
        Slots[slot] = value;
    }

    internal void DefineAccessorDirect(PropertyKey key, JsObject? getter, JsObject? setter, PropFlags flags)
        => DefineAccessorDirect(key, new JsValue(new AccessorPair(getter, setter), 0), flags);

    /// <summary>As above, with what the slot holds already made: a pair, or a <see cref="LazyAccessor"/> and its index.</summary>
    internal void DefineAccessorDirect(PropertyKey key, JsValue pair, PropFlags flags)
    {
        if (Lazy)
        {
            Realize();
        }

        int slot = Shape.Lookup(key, out PropFlags old);
        flags = (flags & ~PropFlags.Writable) | PropFlags.Accessor;
        if (pair.Ref is LazyAccessor)
        {
            NoteLazyAccessors();
        }

        if (slot < 0)
        {
            AddProperty(key, pair, flags);
            return;
        }

        if (old != flags)
        {
            if (!Shape.IsDictionary)
            {
                Shape = Shape.ToDictionary();
            }

            Shape.SetFlags(slot, flags);
            Shape = Shape.Reissue();
        }

        OwnSlots();
        Slots[slot] = pair;
    }

    // ---- [[HasProperty]], [[Get]], [[Set]], [[Delete]], [[OwnPropertyKeys]] -------------------

    /// <summary>
    /// Asked of an object with <see cref="OverridesGet"/> met on the way up a prototype chain: true when it treats this key as an ordinary
    /// object does, so the walk goes on as a loop. Calling into it instead takes stack for every such object in a chain, and a script
    /// chooses how long a chain is.
    /// </summary>
    internal virtual bool WalksOn(PropertyKey key) => false;

    /// <summary>OrdinaryHasProperty (10.1.7.1).</summary>
    internal virtual bool HasProperty(PropertyKey key)
    {
        JsObject? o = this;
        int links = 0;
        while (o is not null)
        {
            if (o.OverridesGet && !ReferenceEquals(o, this) && !o.WalksOn(key))
            {
                return o.HasProperty(key);
            }

            if (o.PeekOwnProperty(key, out _))
            {
                return true;
            }

            o = o.GetPrototypeOf();
            Agent.Link(ref links);
        }

        return false;
    }

    /// <summary>Own-property lookup that applies getters; returns false when absent. The ordinary version of the [[Get]] step.</summary>
    internal virtual bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        int slot = Shape.Lookup(key, out PropFlags f);
        if (slot < 0)
        {
            value = default;
            return false;
        }

        if ((f & PropFlags.Accessor) == 0)
        {
            value = Slots[slot];
            return true;
        }

        var pair = (AccessorPair)Slots[slot].Ref!;
        JsObject? getter = pair.Getter;
        if (getter is NativeFunction { IsThrowTypeError: true } && key.String == "caller" && receiver.Ref is ScriptFunction legacy && legacy.HasLegacyCaller)
        {
            // Legacy Function caller extension (the "caller" feature): a sloppy function reports who is calling it.
            value = legacy.LegacyCaller();
            return true;
        }

        value = getter is not null ? getter.Call(receiver, default) : ReadWithoutGetter(slot, pair, receiver);
        return true;
    }

    /// <summary>OrdinaryGet (10.1.8.1), iterative along the prototype chain.</summary>
    internal virtual JsValue Get(PropertyKey key, JsValue receiver) => GetFrom(this, 0, key, receiver);

    /// <summary>The rest of [[Get]] for an ordinary object that has just been found to lack the key itself.</summary>
    internal JsValue GetInherited(PropertyKey key, JsValue receiver)
    {
        JsObject? o = Shape.Proto;
        int links = 0;
        Agent.Link(ref links);
        return GetFrom(o, links, key, receiver);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue GetFrom(JsObject? o, int links, PropertyKey key, JsValue receiver)
    {
        while (o is not null)
        {
            if (o.OverridesGet && !ReferenceEquals(o, this) && !o.WalksOn(key))
            {
                return o.Get(key, receiver);
            }

            if (o.TryGetOwn(key, receiver, out JsValue v))
            {
                return v;
            }

            o = o.Shape.Proto;
            Agent.Link(ref links);
        }

        return default;
    }

    internal JsValue Get(PropertyKey key) => Get(key, JsValue.FromObject(this));

    /// <summary>OrdinarySet (10.1.9.1) with OrdinarySetWithOwnDescriptor.</summary>
    internal virtual bool Set(PropertyKey key, JsValue value, JsValue receiver)
    {
        JsObject? o = this;
        PropertyDescriptor own = default;
        bool found = false;
        int links = 0;
        while (o is not null)
        {
            if (o.OverridesSet && !ReferenceEquals(o, this) && !(o is JsTypedArray && o.WalksOn(key)))
            {
                return o.Set(key, value, receiver);
            }

            if (o.PeekOwnProperty(key, out own))
            {
                found = true;
                break;
            }

            o = o.GetPrototypeOf();
            Agent.Link(ref links);
        }

        if (!found)
        {
            own = PropertyDescriptor.Data(default, PropFlags.Default);
        }

        if (own.IsAccessor)
        {
            // The look above makes nothing, so it has no setter yet for an accessor not made.
            if (found && o!.IsUnmadeAccessor(key))
            {
                o.GetOwnProperty(key, out own);
            }

            if (own.Set.AsObject is not JsObject setter)
            {
                return false;
            }

            setter.Call(receiver, [value]);
            return true;
        }

        if (!own.Writable)
        {
            return false;
        }

        if (receiver.Ref is not JsObject r)
        {
            return false;
        }

        if (ReferenceEquals(r, this) && found && ReferenceEquals(o, this) && !r.SlowWrite && r.IsPlainStorage)
        {
            // The property is data here, so an accessor flag means its value is not made: the write goes the long way, over it.
            int slot = Shape.Lookup(key, out PropFlags stored);
            if (slot >= 0 && (stored & PropFlags.Accessor) == 0)
            {
                OwnSlots();
                Slots[slot] = value;
                return true;
            }
        }

        if (r.PeekOwnProperty(key, out PropertyDescriptor existing))
        {
            if (existing.IsAccessor || !existing.Writable)
            {
                return false;
            }

            var vd = new PropertyDescriptor { Value = value, HasValue = true };
            return r.DefineOwnProperty(key, vd);
        }

        return r.DefineOwnProperty(key, PropertyDescriptor.Data(value, PropFlags.Default));
    }

    /// <summary>True when own properties live only in the shape and slots (no exotic [[GetOwnProperty]]).</summary>
    internal virtual bool IsPlainStorage => true;

    /// <summary>
    /// True for an ordinary object, and for the built-in exotic kinds that are empty right now (an array with no elements, a String
    /// object of the empty string), whose only own keys are the ones their shape lists.
    /// </summary>
    private bool HasOnlyShapeKeysOrNoElements() => this switch
    {
        JsArray a => a.IsDense && a.Count == 0,
        JsStringObject so => so.Value.Length == 0,
        _ => IsPlainStorage && (GetType() == typeof(JsObject) || this is ObjectPrototypeObject),
    };

    /// <summary>
    /// True when this is an ordinary object (no exotic keys, nothing deferred) that has no enumerable string-keyed own property, so a
    /// for-in walk reaching it would find nothing to yield (ECMA-262 14.7.5.9 EnumerateObjectProperties). False when unsure.
    /// </summary>
    internal bool HasNoEnumerableStringKeys()
    {
        if ((Lazy && Shape.Pending is null) || !HasOnlyShapeKeysOrNoElements())
        {
            return false;
        }

        return Shape.HasNoEnumerableStringKeys;
    }

    /// <summary>OrdinaryDelete (10.1.10.1).</summary>
    internal virtual bool Delete(PropertyKey key)
    {
        AskBeforeChange(JsMutationKind.DeleteProperty, key);
        return OrdinaryDelete(key);
    }

    /// <summary>OrdinaryDelete for a caller that has asked the guard itself.</summary>
    internal bool OrdinaryDelete(PropertyKey key)
    {
        int slot = Shape.Lookup(key, out PropFlags f);
        if (slot < 0)
        {
            return true;
        }

        if ((f & PropFlags.Configurable) == 0)
        {
            return false;
        }

        RemoveSlot(slot);
        return true;
    }

    internal void RemoveSlot(int slot)
    {
        if (Lazy)
        {
            Realize();
        }

        if (!Shape.IsDictionary)
        {
            // Most objects a property is deleted from are never looked up much again (a library detaching what it hung on a
            // discarded node), so the key index waits for the lookups that need it.
            Shape = Shape.ToDictionary(lazyIndex: true);
        }

        (Shape.Pending as GlobalContents)?.NoteRemoved(Shape.KeyAt(slot));
        Shape.Remove(slot);
        OwnSlots();
        Slots[slot] = default;
        if (Shape.NeedsCompaction)
        {
            // Allocated before the keys move, so that running out of memory cannot leave keys and values out of step.
            var ns = new JsValue[Math.Max(4, Shape.LiveCount * 2)];
            int[] map = Shape.Compact();
            for (int i = 0; i < map.Length; i++)
            {
                ns[i] = Slots[map[i]];
            }

            Slots = ns;
        }

        // Slots were removed or moved: caches that know the old shape must miss.
        Shape = Shape.Reissue();
    }

    /// <summary>OrdinaryOwnPropertyKeys (10.1.11.1): integer indices ascending, then strings, then symbols, each in creation order.</summary>
    internal virtual void OwnKeys(List<PropertyKey> keys)
    {
        if (Shape.Pending is { } pending)
        {
            pending.Complete();
            if (pending is GlobalContents global)
            {
                global.AppendOwnKeys(Shape, keys);
                return;
            }
        }

        if (Shape.DigitKeys == 0)
        {
            // No integer-like key exists, so creation order is the order; only symbols have to move behind the strings.
            int start = keys.Count;
            Shape.CollectKeys(keys);
            List<PropertyKey>? symbols = null;
            int w = start;
            for (int i = start; i < keys.Count; i++)
            {
                PropertyKey k = keys[i];
                if (k.Ref is string)
                {
                    keys[w++] = k;
                }
                else
                {
                    (symbols ??= []).Add(k);
                }
            }

            if (symbols is not null)
            {
                keys.RemoveRange(w, keys.Count - w);
                keys.AddRange(symbols);
            }

            return;
        }

        var all = new List<PropertyKey>(Shape.LiveCount);
        Shape.CollectKeys(all);
        AppendOrdered(all, keys);
    }

    internal static void AppendOrdered(List<PropertyKey> all, List<PropertyKey> keys)
    {
        List<(uint, PropertyKey)>? idx = null;
        foreach (PropertyKey k in all)
        {
            if (k.TryGetIndex(out uint i))
            {
                (idx ??= []).Add((i, k));
            }
        }

        if (idx is not null)
        {
            idx.Sort(static (a, b) => a.Item1.CompareTo(b.Item1));
            foreach ((uint, PropertyKey) p in idx)
            {
                keys.Add(p.Item2);
            }
        }

        foreach (PropertyKey k in all)
        {
            if (k.Ref is string && (idx is null || !k.TryGetIndex(out _)))
            {
                keys.Add(k);
            }
        }

        foreach (PropertyKey k in all)
        {
            if (k.IsSymbol)
            {
                keys.Add(k);
            }
        }
    }

    // ---- helpers ---------------------------------------------------------------------------

    internal bool CreateDataProperty(PropertyKey key, JsValue v) => DefineOwnProperty(key, PropertyDescriptor.Data(v, PropFlags.Default));

    internal void CreateDataPropertyOrThrow(PropertyKey key, JsValue v)
    {
        if (!CreateDataProperty(key, v))
        {
            throw Errors.Type("Cannot add property " + Ops.KeyText(key) + ", object is not extensible");
        }
    }

    internal void DefinePropertyOrThrow(PropertyKey key, in PropertyDescriptor d)
    {
        if (!DefineOwnProperty(key, d))
        {
            if (this is ProxyObject)
            {
                throw ProxyObject.Falsish("defineProperty", Ops.KeyText(key));
            }

            // V8 words a refused new property on a non-extensible object differently from a refused change to an existing one.
            throw Errors.Type(!PeekOwnProperty(key, out _) && !Extensible
                ? "Cannot define property " + Ops.KeyText(key) + ", object is not extensible"
                : "Cannot redefine property: " + Ops.KeyText(key));
        }
    }

    /// <summary>HasOwnProperty (ECMA-262 7.3.13): [[GetOwnProperty]] of which only whether there is one is wanted.</summary>
    internal bool HasOwnProperty(PropertyKey key)
    {
        // An ordinary object's [[GetOwnProperty]] (10.1.5) finds what its shape lists, so the shape answers without a descriptor being
        // built. Only the exact class: every other kind may override it. An accessor slot may hold something that is not made yet,
        // which asking the object for the property deals with.
        if (GetType() == typeof(JsObject))
        {
            int slot = Shape.Lookup(key, out PropFlags flags);
            if (slot < 0)
            {
                return false;
            }

            if ((flags & PropFlags.Accessor) == 0)
            {
                return true;
            }
        }

        return PeekOwnProperty(key, out _);
    }

    /// <summary>The Set abstract operation (7.3.4).</summary>
    internal void SetOrThrow(PropertyKey key, JsValue v, bool strict = true)
    {
        if (!Set(key, v, JsValue.FromObject(this)) && strict)
        {
            throw Errors.Type(Ops.SetFailureMessage(this, key));
        }
    }
}

/// <summary>A private field, method or accessor on one object. Kind 0 field, 1 method, 2 accessor.</summary>
internal sealed class PrivateElement
{
    internal int Kind;
    internal JsValue Value;
    internal JsObject? Getter;
    internal JsObject? Setter;
}
