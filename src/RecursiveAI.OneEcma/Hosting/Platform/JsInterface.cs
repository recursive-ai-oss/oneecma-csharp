using RecursiveAI.OneEcma.Runtime;
using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma;

/// <summary>A regular or static operation of a platform interface (Web IDL 3.7.7): <paramref name="self"/> has passed the brand check.</summary>
/// <param name="self">The receiver, an instance of the interface (or of a derived one).</param>
/// <param name="args">The arguments as passed; read-only and valid only during the call. Convert them to their IDL types here.</param>
/// <returns>The result as a script value.</returns>
public delegate JsValue JsPlatformOperation(JsHostObject self, ReadOnlySpan<JsValue> args);

/// <summary>The getter of an attribute (Web IDL 3.7.6); <paramref name="self"/> has passed the brand check.</summary>
/// <param name="self">The receiver.</param>
/// <returns>The attribute's value as a script value.</returns>
public delegate JsValue JsPlatformGetter(JsHostObject self);

/// <summary>The setter of a writable attribute (Web IDL 3.7.6); <paramref name="self"/> has passed the brand check.</summary>
/// <param name="self">The receiver.</param>
/// <param name="value">The assigned script value; convert it to the attribute's IDL type here.</param>
public delegate void JsPlatformSetter(JsHostObject self, JsValue value);

/// <summary>Reads entry <paramref name="index"/> of a pair iterable's current list of value pairs (Web IDL 3.7.9). Returns false at the end.</summary>
/// <param name="self">The iterated object.</param>
/// <param name="index">The position, from 0.</param>
/// <param name="key">The key of the pair.</param>
/// <param name="value">The value of the pair.</param>
public delegate bool JsPairAt(JsHostObject self, int index, out JsValue key, out JsValue value);

/// <summary>Returns the backing Map or Set of a maplike or setlike object (Web IDL 3.7.11 and 3.7.12), made with <see cref="JsInterface.NewBackingMap"/> or <see cref="JsInterface.NewBackingSet"/>.</summary>
/// <param name="self">The object.</param>
public delegate JsObject JsBackingStore(JsHostObject self);

/// <summary>Extended attributes of an operation or attribute, as flags.</summary>
[Flags]
public enum JsExtendedAttributes
{
    /// <summary>A plain member, on the interface prototype object (or on the global object for a [Global] interface).</summary>
    None = 0,

    /// <summary>[LegacyUnforgeable]: an own, non-configurable property of every instance, sharing one function object per realm.</summary>
    Unforgeable = 1,

    /// <summary>[Replaceable] (attributes): assigning defines an own data property on the receiver instead of calling a setter.</summary>
    Replaceable = 2,

    /// <summary>[Unscopable]: the name is listed in the interface prototype object's <c>Symbol.unscopables</c>.</summary>
    Unscopable = 4,

    /// <summary>[LegacyLenientThis] (attributes): a receiver that is not an instance gives <c>undefined</c> instead of a TypeError.</summary>
    LenientThis = 8,

    /// <summary>[LegacyLenientSetter] (attributes): assigning to a read-only attribute does nothing, even in strict code.</summary>
    LenientSetter = 16,

    /// <summary>
    /// The operation's return type, or the attribute's type, is a promise type: an exception (the wrong <c>this</c>, a missing or
    /// unconvertible argument, anything the implementation throws) gives a promise of the function's realm rejected with it instead of
    /// being thrown (Web IDL 3.7.6 and 3.7.7). The implementation returns the promise itself on success. Setters are not affected, and
    /// resource limits and cancellation still end the run.
    /// </summary>
    ReturnsPromise = 32,
}

/// <summary>Everything the engine needs to create an interface object and its prototype (Web IDL 3.7.1 and 3.7.3).</summary>
public sealed class JsInterfaceDefinition
{
    /// <summary>Describes an interface.</summary>
    /// <param name="name">The interface identifier; also the name of the interface object and of the global property.</param>
    /// <param name="brand">The brand shared by every realm that defines this interface.</param>
    public JsInterfaceDefinition(string name, JsBrand brand)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(brand);
        Name = name;
        Brand = brand;
    }

    /// <summary>The interface identifier.</summary>
    public string Name { get; }

    /// <summary>The brand objects of this interface carry.</summary>
    public JsBrand Brand { get; }

    /// <summary>The inherited interface in the same realm: it supplies the interface object's and prototype's [[Prototype]]. Must have been defined already.</summary>
    public JsInterface? Parent { get; set; }

    /// <summary>Replaces the parent's prototype as the new prototype object's [[Prototype]] (default: the parent's prototype, or <c>Object.prototype</c>).</summary>
    public JsObject? PrototypeParent { get; set; }

    /// <summary>
    /// The constructor steps, or <see langword="null"/> for an interface without a constructor operation, whose interface object throws
    /// <c>Illegal constructor</c> when called or constructed. Receives <c>new.target</c>: use <see cref="JsInterface.NewObject(object, JsObject?)"/> with it so
    /// a script subclass's prototype is applied.
    /// </summary>
    public HostConstructor? Constructor { get; set; }

    /// <summary>The interface object's <c>length</c>: the length of the shortest constructor overload. Default 0.</summary>
    public int ConstructorLength { get; set; }

    /// <summary>[Global]: regular members become own properties of the (single) global object; with named properties a named properties object joins the prototype chain (3.7.4). Default false.</summary>
    public bool IsGlobal { get; set; }

    /// <summary>Define the interface object as a property of the global object ({ writable, configurable, not enumerable }; 3.7). Default true; false for [LegacyNoInterfaceObject].</summary>
    public bool ExposeOnGlobal { get; set; } = true;

    /// <summary>
    /// The indexed and named property behavior. On an ordinary interface its instances are legacy platform objects (3.9); on a [Global]
    /// interface it feeds the named properties object.
    /// </summary>
    public JsLegacyPlatformHandler? LegacyHandler { get; set; }

    /// <summary>
    /// Instances have the [[IsHTMLDDA]] internal slot of <c>document.all</c> (ECMA-262 B.3.6): <c>typeof</c> gives <c>"undefined"</c>,
    /// they convert to <see langword="false"/>, and <c>==</c> with <c>null</c> or <c>undefined</c> is <see langword="true"/>. Everything
    /// else treats them as the objects they are: <c>===</c>, <c>??</c>, <c>?.</c>, default values and property access. Applies to the
    /// instances of this interface only, not to those of interfaces derived from it. Default false.
    /// </summary>
    public bool IsHtmlDda { get; set; }

    /// <summary>
    /// The legacy caller operation (Web IDL 2.5.2): instances can be called, as <c>document.all("id")</c>. It receives the object that was
    /// called, whatever <c>this</c> the call had, and the arguments. A call is recorded and replayed like a call of an operation. Instances
    /// cannot be used with <c>new</c>, and <c>typeof</c> gives <c>"function"</c> for them unless <see cref="IsHtmlDda"/> is set. Applies to
    /// the instances of this interface only. Default <see langword="null"/>: instances cannot be called.
    /// </summary>
    public JsPlatformOperation? LegacyCaller { get; set; }

    /// <summary>
    /// Instances have the [[ErrorData]] internal slot, as Web IDL gives <c>DOMException</c>: <c>Error.isError</c> is true for them. Interfaces
    /// derived from this one have it too. Default false.
    /// </summary>
    public bool HasErrorData { get; set; }
}

/// <summary>
/// An interface in one realm: its interface object, its prototype object and the members defined on them (Web IDL 3.7). Create one with
/// <see cref="JsRealm.DefineInterface"/>, add members, then create instances with <see cref="NewObject(object, JsObject?)"/>. Members may be added until the
/// first instance is created; unforgeable members are installed on instances when they are created.
/// </summary>
public sealed partial class JsInterface
{
    private readonly JsInterfaceDefinition _def;
    private readonly LoggedHandler? _logged;

    /// <summary>The members of this interface's prototypes that instances were read for, with the shapes they were found under (see <see cref="JsHostObject"/>).</summary>
    internal MemberCache Members { get; } = new();
    private NativeFn? _construct;
    private readonly List<InstanceMember> _instanceMembers = [];
    private readonly HashSet<string> _unforgeableNames = [];
    private JsObject? _unscopables;
    private JsHostObject? _globalObject;

    private sealed class InstanceMember
    {
        internal PropertyKey Key;
        internal JsValue Value;
        internal PropFlags Flags;
        internal bool Accessor;
    }

    internal JsInterface(JsRealm realm, JsInterfaceDefinition def)
    {
        Realm = realm;
        _def = def;
        _logged = def.LegacyHandler is { } legacy ? new LoggedHandler(legacy, def.Name) : null;
        IsHtmlDda = def.IsHtmlDda;
        HasErrorData = def.HasErrorData || def.Parent is { HasErrorData: true };
        if (def.LegacyCaller is { } caller)
        {
            LegacyCallerFunction = realm.Inner.Fn(def.Name, 0, HostCalls.Wrap((t, a) => caller((JsHostObject)t.Ref!, a), def.Name + " legacy caller", live: true));
        }

        Parent = def.Parent;
        if (def.Parent is not null && !ReferenceEquals(def.Parent.Realm, realm))
        {
            throw Faults.Usage(new ArgumentException("The parent interface belongs to another realm.", nameof(def)));
        }

        Realm engineRealm = realm.Inner;
        JsObject protoParent = def.PrototypeParent ?? def.Parent?.Prototype ?? engineRealm.ObjectPrototype;
        if (def.IsGlobal && _logged is { SupportsNamed: true } named)
        {
            NamedPropertiesObject = new JsNamedPropertiesObject(protoParent, named, realm, def.Name);
            // Web IDL 3.7.4: its class string. The object refuses every change, so this is set past [[DefineOwnProperty]].
            NamedPropertiesObject.DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString(def.Name + "Properties"), PropFlags.Configurable);
            protoParent = NamedPropertiesObject;
        }

        realm.Engine.ChargeAllocation(256);
        Prototype = new JsObject(protoParent);
        var ctor = new NativeFunction(engineRealm, def.Name, def.ConstructorLength, ConstructorSteps, true, def.Parent?.Constructor);
        ctor.DefineDirect("prototype", JsValue.FromObject(Prototype), PropFlags.None);
        Prototype.DefineDirect("constructor", JsValue.FromObject(ctor), PropFlags.Hidden);
        Prototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString(def.Name), PropFlags.Configurable);
        Constructor = ctor;
        if (def.ExposeOnGlobal)
        {
            realm.WhenReady(() => engineRealm.Global.DefineDirect(def.Name, JsValue.FromObject(ctor), PropFlags.Hidden));
        }
    }

    /// <summary>The realm this interface lives in.</summary>
    public JsRealm Realm { get; }

    // Set when the deferred value's delegate that defined this interface failed, and the realm forgot it.
    internal bool Withdrawn;

    /// <summary>The interface identifier.</summary>
    public string Name => _def.Name;

    /// <summary>The brand of instances.</summary>
    public JsBrand Brand => _def.Brand;

    /// <summary>The inherited interface, or <see langword="null"/>.</summary>
    public JsInterface? Parent { get; }

    /// <summary>The interface prototype object: regular operations and attributes live here.</summary>
    public JsObject Prototype { get; }

    /// <summary>The interface object (the constructor function script sees).</summary>
    public JsObject Constructor { get; }

    /// <summary>Whether the interface is [Global].</summary>
    public bool IsGlobal => _def.IsGlobal;

    /// <summary>The named properties object between the prototype and its parent, for a [Global] interface with named properties; otherwise null.</summary>
    public JsObject? NamedPropertiesObject { get; }

    /// <summary>The legacy platform object behavior of instances, or <see langword="null"/>.</summary>
    public JsLegacyPlatformHandler? LegacyHandler => _def.LegacyHandler;

    internal bool IsHtmlDda { get; }

    internal bool HasErrorData { get; }

    /// <summary>The function behind <see cref="JsInterfaceDefinition.LegacyCaller"/>; script never sees it, the instances are what is called.</summary>
    internal NativeFunction? LegacyCallerFunction { get; }

    internal bool IsUnforgeableName(string name)
    {
        for (JsInterface? i = this; i is not null; i = i.Parent)
        {
            if (i._unforgeableNames.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    // ---- interface object (3.7.1) ------------------------------------------------------------------------

    /// <summary>A regular operation as the record log and reports know it. Most operations of a realm are never called, so all else waits for a call.</summary>
    private sealed class OperationSite : HostCalls.Site
    {
        private readonly JsInterface _interface;
        private readonly string _name;
        private readonly Func<int, JsPlatformOperation>? _factory;
        private readonly int _index;
        private JsPlatformOperation? _operation;
        private HostFunction? _run;

        internal OperationSite(JsInterface owner, string name, JsPlatformOperation operation)
        {
            _interface = owner;
            _name = name;
            _operation = operation;
            Live = true;
        }

        internal OperationSite(JsInterface owner, string name, Func<int, JsPlatformOperation> factory, int index)
        {
            _interface = owner;
            _name = name;
            _factory = factory;
            _index = index;
            Live = true;
        }

        private protected override string MakeMember() => _interface.Name + "." + _name;

        internal JsValue Body(JsValue t, ReadOnlySpan<JsValue> a, JsObject? newTarget) => HostCalls.Invoke(_run ??= Run, this, t, a);

        private JsValue Run(JsValue t, ReadOnlySpan<JsValue> a)
        {
            JsHostObject self = _interface.Receive(t, _name);
            _operation ??= _factory!(_index) ?? throw new InvalidOperationException("The factory gave no operation.");
            return _operation(self, a);
        }
    }

    /// <summary>
    /// An attribute's getter. Script reads attributes in loops, so a read that goes into no log runs the getter from one frame, without
    /// the argument list and the delegates a recorded call takes (see <see cref="HostCalls.Direct"/>).
    /// </summary>
    private sealed class AttributeSite : HostCalls.Site
    {
        private readonly JsInterface _interface;
        private readonly string _name;
        private readonly JsPlatformGetter _getter;
        private readonly bool _lenient;
        private HostFunction? _logged;

        internal AttributeSite(JsInterface owner, string name, JsPlatformGetter getter, bool lenient)
            : base(owner.Name + "." + name)
        {
            _interface = owner;
            _name = name;
            _getter = getter;
            _lenient = lenient;
            Live = true;
        }

        internal JsValue Body(JsValue t, ReadOnlySpan<JsValue> a, JsObject? newTarget)
        {
            Agent agent = Agent.Current;
            return HostCalls.IsUnlogged(agent, out _)
                ? HostCalls.Direct(agent, this, new Unlogged(this, t))
                : HostCalls.Invoke(_logged ??= Logged, this, t, a);
        }

        private JsValue Logged(JsValue t, ReadOnlySpan<JsValue> a) => Get(t);

        // 3.7.6: the receiver must implement the interface, unless the attribute is [LegacyLenientThis].
        private JsValue Get(JsValue t)
            => _lenient ? (_interface.ReceiveOrNull(t) is { } self ? _getter(self) : default) : _getter(_interface.Receive(t, _name));

        private readonly struct Unlogged(AttributeSite site, JsValue thisValue) : IHostCall
        {
            public JsValue Run(Agent agent) => site.Get(thisValue);
        }
    }

    private JsValue ConstructorSteps(JsValue thisValue, ReadOnlySpan<JsValue> args, JsObject? newTarget)
    {
        if (_def.Constructor is null)
        {
            throw JsPlatform.IllegalConstructor(Name, false);
        }

        if (newTarget is null)
        {
            throw JsPlatform.IllegalConstructor(Name, true);
        }

        // A constructor is a recorded host call (its receiver slot carries new.target): it can read the host's state and call back into script,
        // and a replay runs it again, matched with the log, because what it returns is a platform object.
        _construct ??= HostCalls.Wrap((nt, a) => _def.Constructor!(a, (JsObject)nt.Ref!), Name + " constructor", live: true);
        return _construct(JsValue.FromObject(newTarget), args, null);
    }

    /// <summary>
    /// The prototype for an object created for <paramref name="newTarget"/>: its <c>prototype</c> property, or, when that is not an object,
    /// this interface's prototype in the realm of <paramref name="newTarget"/> (Web IDL 3.7.1 "internally create a new object implementing I").
    /// </summary>
    /// <param name="newTarget">The <c>new.target</c> a constructor received.</param>
    public JsObject PrototypeFor(JsObject newTarget)
    {
        ArgumentNullException.ThrowIfNull(newTarget);
        return Ops.GetPrototypeFromConstructor(newTarget, this, static (r, self) => self.Realm.Engine.HostRealmFor(r).GetInterface(self.Brand)?.Prototype ?? self.Prototype);
    }

    /// <summary>Whether <paramref name="newTarget"/> is this interface's own interface object, not a script subclass (HTML 3.2.3 HTMLConstructor step 2).</summary>
    /// <param name="newTarget">The <c>new.target</c> a constructor received.</param>
    public bool IsActiveFunction(JsObject newTarget) => ReferenceEquals(newTarget, Constructor);

    // ---- instances ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates a platform object for <paramref name="target"/>: branded with this interface, with this interface's prototype (or the one
    /// <paramref name="newTarget"/> asks for), its unforgeable properties installed, and remembered as <paramref name="target"/>'s wrapper in this
    /// realm. An interface with a <see cref="JsInterfaceDefinition.LegacyHandler"/> (and not [Global]) creates a legacy platform object.
    /// The creation is charged to the memory limit.
    /// <para>A host that keeps the wrapper itself can skip the remembering with <see cref="NewObject(object, JsObject?, bool)"/>.</para>
    /// </summary>
    /// <param name="target">The .NET object the wrapper stands for.</param>
    /// <param name="newTarget">The <c>new.target</c> of a constructor call, or <see langword="null"/>.</param>
    /// <returns>The new object.</returns>
    public JsHostObject NewObject(object target, JsObject? newTarget = null) => NewObject(target, newTarget, remember: true);

    /// <summary>
    /// Creates a platform object as <see cref="NewObject(object, JsObject?)"/> does and, with <paramref name="remember"/> false, does not remember
    /// it as <paramref name="target"/>'s wrapper. That saves an entry in a weak table for every object, for a host that keeps the wrapper itself
    /// (in a field of <paramref name="target"/>, say).
    /// <para>
    /// The host then does what the table did. The engine holds no link from the target to the object: without a resolver
    /// (<see cref="JsRealm.SetWrapperResolver"/>, which lets the lookups ask the host for it) <see cref="JsRealm.TryGetWrapper"/> returns
    /// false for it, <see cref="JsRealm.GetWrapper"/> runs its factory and <see cref="JsRealm.Wrap"/> knows nothing of it, so wherever the target
    /// goes back to script the host must pass the object it kept. It keeps one object per target and per realm (keyed by <see cref="JsRealm"/>,
    /// which also keeps the engine of a replay apart from the recording one), for as long as script could still see it, since its added properties
    /// live on it; and it drops it when the realm is released, or the kept object keeps the realm alive.
    /// </para>
    /// </summary>
    /// <param name="target">The .NET object the wrapper stands for.</param>
    /// <param name="newTarget">The <c>new.target</c> of a constructor call, or <see langword="null"/>.</param>
    /// <param name="remember">Whether the realm remembers the new object as <paramref name="target"/>'s wrapper.</param>
    /// <returns>The new object.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="remember"/> is false and the type of <paramref name="target"/> is installed in this realm as an exported .NET type
    /// (<see cref="JsRealm.Install"/>) and the realm has no wrapper resolver, so <see cref="JsRealm.Wrap"/> would make a second object for it.
    /// </exception>
    public JsHostObject NewObject(object target, JsObject? newTarget, bool remember)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!remember)
        {
            Realm.NoteUnremembered(target.GetType());
        }

        JsObject proto = newTarget is null ? Prototype : PrototypeFor(newTarget);
        // Web IDL 3.7.3: the unforgeable members of every inherited interface are own properties of the instance too, base interfaces first.
        // A member a derived interface redefines under the same key replaces the inherited one.
        JsInterface[] chain = _chain ??= BuildChain();

        int members = 0;
        foreach (JsInterface i in chain)
        {
            members += i._instanceMembers.Count;
        }

        Realm.Engine.ChargeAllocation(64 + (32L * members));
        JsHostObject o = _logged is { } h && !_def.IsGlobal ? new JsLegacyHostObject(proto, target, h, false) : new JsHostObject(proto, target);
        o.Brand = Brand;
        o.Interface = this;

        // Every instance gets the same unforgeable properties in the same order, so the shape they end up with is the same too: the first
        // instance is built member by member and its shape and slots become the layout later instances start from. A different prototype
        // (a script subclass), a member added since, or a shape that is not a plain transition chain builds member by member again.
        InstanceLayout? layout = _layout;
        if (layout is not null && layout.Members == members && ReferenceEquals(layout.Proto, proto))
        {
            o.Shape = layout.Shape;
            o.Slots = (JsValue[])layout.Slots.Clone();
            if (layout.LazyAccessors)
            {
                o.NoteLazyAccessors();
            }
        }
        else
        {
            for (int c = 0; c < chain.Length; c++)
            {
                foreach (InstanceMember m in chain[c]._instanceMembers)
                {
                    if (c < chain.Length - 1 && HasLaterMember(chain, c, m))
                    {
                        continue;
                    }

                    Install(o, m);
                }
            }

            if (members > 0 && !_def.IsGlobal && !o.Shape.IsDictionary && o.Shape.Count > 0 && o.Shape.Count < SharedLayoutLimit)
            {
                _layout = new InstanceLayout(proto, members, o.Shape, (JsValue[])o.Slots.Clone(), o.Slots.Any(v => v.Ref is LazyAccessor));
            }
        }

        if (_def.IsGlobal)
        {
            _globalObject ??= o;
        }

        if (remember)
        {
            Realm.Remember(target, o, unchanged: ReferenceEquals(proto, Prototype));
        }

        return o;
    }

    // The interfaces from the root of the inheritance chain down to this one. The parent is fixed when the interface is created.
    private JsInterface[]? _chain;
    private InstanceLayout? _layout;

    // An object with this many own properties or more bills each further property (see JsObject.ChargeNewProperty), so it is never shared.
    private const int SharedLayoutLimit = 32;

    private sealed record InstanceLayout(JsObject Proto, int Members, Shape Shape, JsValue[] Slots, bool LazyAccessors);

    private JsInterface[] BuildChain()
    {
        var chain = new List<JsInterface>();
        for (JsInterface? i = this; i is not null; i = i.Parent)
        {
            chain.Insert(0, i);
        }

        return [.. chain];
    }

    private static bool HasLaterMember(JsInterface[] chain, int level, InstanceMember m)
    {
        for (int j = level + 1; j < chain.Length; j++)
        {
            foreach (InstanceMember other in chain[j]._instanceMembers)
            {
                if (other.Key.Equals(m.Key))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void Install(JsObject o, InstanceMember m)
    {
        if (m.Accessor)
        {
            o.DefineAccessorDirect(m.Key, m.Value, m.Flags);
        }
        else
        {
            o.DefineDirect(m.Key, m.Value, m.Flags);
        }
    }

    // ---- brand checks (3.7.6, 3.7.7) ------------------------------------------------------------------------

    /// <summary>Whether a script value is an instance of this interface (or of a derived one).</summary>
    /// <param name="value">Any script value.</param>
    public bool IsInstance(JsValue value) => Unwrap(value) is { Brand: { } b } && b.ImplementsFast(Brand);

    /// <summary>Returns the platform object if <paramref name="value"/> is an instance of this interface.</summary>
    /// <param name="value">Any script value.</param>
    /// <param name="instance">The instance.</param>
    public bool TryGetInstance(JsValue value, [NotNullWhen(true)] out JsHostObject? instance)
    {
        if (Unwrap(value) is { Brand: { } b } r && b.ImplementsFast(Brand))
        {
            instance = r;
            return true;
        }

        instance = null;
        return false;
    }

    /// <summary>The .NET object behind <paramref name="value"/>, if it is an instance of this interface and its target is a <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The expected .NET type.</typeparam>
    /// <param name="value">Any script value.</param>
    /// <param name="target">The target.</param>
    public bool TryGetTarget<T>(JsValue value, [NotNullWhen(true)] out T? target)
        where T : class
    {
        if (TryGetInstance(value, out JsHostObject? h) && h.Target is T t)
        {
            target = t;
            return true;
        }

        target = null;
        return false;
    }

    /// <summary>
    /// Converts an argument that must be an instance of this interface (Web IDL 3.2.? interface types). Throws a TypeError whose report names the
    /// member, the argument path, the interface and what was passed.
    /// </summary>
    /// <param name="value">The argument.</param>
    /// <param name="member">The member being called, such as <c>Node.appendChild</c>.</param>
    /// <param name="signature">The member's signature, or empty.</param>
    /// <param name="argumentPath">The argument's path, such as <c>child</c> or <c>options.root</c>.</param>
    /// <returns>The instance.</returns>
    /// <exception cref="JsException">The value is not an instance.</exception>
    public JsHostObject RequireInstance(JsValue value, string member, string signature, string argumentPath)
    {
        if (TryGetInstance(value, out JsHostObject? h))
        {
            return h;
        }

        throw JsPlatform.ArgumentType(Realm, member, signature, argumentPath, JsMarshal.An(Name) + " object", value, "pass an object created by the platform that implements " + Name);
    }

    /// <summary>The platform object a receiver stands for: itself, or the window a window proxy currently forwards to (HTML 7.2.2.1).</summary>
    private static JsHostObject? Unwrap(JsValue v) => v.Ref is JsHostObject h ? h : v.Ref is JsWindowProxy { Here: JsHostObject w } ? w : null;

    private JsHostObject Receive(JsValue t, string name)
    {
        if (t.Ref is JsHostObject h && h.Brand is { } b && b.ImplementsFast(Brand))
        {
            return h;
        }

        return ReceiveSlow(t) ?? throw JsPlatform.IllegalInvocation(Name, name, t, Realm.Engine.DetailedIllegalInvocation);
    }

    private JsHostObject? ReceiveSlow(JsValue t)
    {
        if (t.Ref is JsWindowProxy { Here: JsHostObject r } && r.Brand is { } rb && rb.ImplementsFast(Brand))
        {
            return r;
        }

        // 3.7.7: a null or undefined this is the realm's global object, which then has to implement the interface.
        if (t.IsNullish && Realm.Inner.Global is JsHostObject g && g.Brand is { } gb && gb.ImplementsFast(Brand))
        {
            return g;
        }

        return null;
    }

    // ---- members ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Defines a regular operation (3.7.7): a method with { writable, enumerable, configurable } on the prototype, or an own property of instances
    /// when [Unforgeable] or when the interface is [Global]. A call whose <c>this</c> is not an instance throws <c>Illegal invocation</c>
    /// (with <see cref="JsExtendedAttributes.ReturnsPromise"/>, returns a promise rejected with it).
    /// </summary>
    /// <param name="name">The operation identifier.</param>
    /// <param name="length">The function's <c>length</c>: the number of required arguments of the shortest overload.</param>
    /// <param name="operation">The implementation.</param>
    /// <param name="flags">[LegacyUnforgeable], [Unscopable] and <see cref="JsExtendedAttributes.ReturnsPromise"/>.</param>
    /// <returns>The function object.</returns>
    public JsObject Operation(string name, int length, JsPlatformOperation operation, JsExtendedAttributes flags = JsExtendedAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(operation);
        NativeFunction f = Realm.Inner.Fn(name, length, JsPlatform.Returning(Realm.Inner, flags, new OperationSite(this, name, operation).Body));
        Place(new PropertyKey(name), JsValue.FromObject(f), default, false, flags);
        return f;
    }

    /// <summary>
    /// Defines many regular operations at once, observably the same as calling <see cref="Operation"/> for each name in order with
    /// <c>lengths[index]</c> and the implementation <paramref name="factory"/> gives for the index, except that nothing is returned and
    /// that both the function and the implementation are made only when needed: the function when script (or the host) first reaches the
    /// property's value or lists the object's keys, the implementation at the first call on an instance. An operation nobody reaches costs
    /// the realm no object of its own, and the lists and the factory can serve every realm.
    /// <para>The factory only makes the delegate: it must not use the realm, and as it is not recorded it must give the same behavior
    /// every time, also in a replay. It is called at most once per index and realm unless it fails: if it throws or gives null, that call
    /// throws (a .NET exception as an <c>Error</c>) and the next one asks again.</para>
    /// <para>The allocation limit is charged here as for <see cref="Operation"/> calls.</para>
    /// </summary>
    /// <param name="names">The operation identifiers. The list is kept and must not change.</param>
    /// <param name="lengths">Each function's <c>length</c>, in the order of <paramref name="names"/>. The list is kept and must not change.</param>
    /// <param name="factory">Gives the implementation for an index into <paramref name="names"/>.</param>
    /// <param name="flags">Extended attributes of all of them, as for <see cref="Operation"/>.</param>
    /// <exception cref="ArgumentException">A name is null, or the lists differ in length.</exception>
    public void Operations(IReadOnlyList<string> names, IReadOnlyList<int> lengths, Func<int, JsPlatformOperation> factory, JsExtendedAttributes flags = JsExtendedAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(lengths);
        ArgumentNullException.ThrowIfNull(factory);
        if (lengths.Count != names.Count)
        {
            throw Faults.Usage(new ArgumentException("There is not one length for each name.", nameof(lengths)));
        }

        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] is null)
            {
                throw Faults.Usage(new ArgumentException("A name is null.", nameof(names)));
            }
        }

        var batch = new OperationList(this, names, lengths, factory, flags);
        for (int i = 0; i < names.Count; i++)
        {
            Agent.CurrentOrNull?.Alloc(RecursiveAI.OneEcma.Realm.NativeFunctionBytes);
            Place(new PropertyKey(names[i]), new JsValue(batch, i), default, false, flags);
        }
    }

    /// <summary>The operations of one <see cref="Operations"/> call.</summary>
    private sealed class OperationList(
        JsInterface owner, IReadOnlyList<string> names, IReadOnlyList<int> lengths, Func<int, JsPlatformOperation> factory, JsExtendedAttributes flags)
        : LazyFunctions
    {
        internal override NativeFunction Make(int index)
        {
            Realm realm = owner.Realm.Inner;
            string name = names[index];
            return new NativeFunction(realm, name, lengths[index], JsPlatform.Returning(realm, flags, new OperationSite(owner, name, factory, index).Body));
        }
    }

    /// <summary>
    /// Defines a regular attribute (3.7.6): an accessor with { enumerable, configurable } whose getter is named <c>get name</c>. Without
    /// <paramref name="setter"/> the attribute is read-only (assignment is ignored, or a TypeError in strict code).
    /// </summary>
    /// <param name="name">The attribute identifier.</param>
    /// <param name="getter">The getter.</param>
    /// <param name="setter">The setter, or <see langword="null"/> for a read-only attribute.</param>
    /// <param name="flags">[LegacyUnforgeable], [Replaceable], [LegacyLenientThis], [LegacyLenientSetter], [Unscopable] and
    /// <see cref="JsExtendedAttributes.ReturnsPromise"/> (for the getter).</param>
    public void Attribute(string name, JsPlatformGetter getter, JsPlatformSetter? setter = null, JsExtendedAttributes flags = JsExtendedAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(getter);
        ChargeFunctions(setter is not null || (flags & (JsExtendedAttributes.Replaceable | JsExtendedAttributes.LenientSetter)) != 0);
        Place(new PropertyKey(name), default, new JsValue(new LazyAttribute(this, name, getter, setter, flags), 0), true, flags);
    }

    /// <summary>
    /// Defines many regular attributes at once, observably the same as calling <see cref="Attribute"/> for each name in order, except that
    /// <paramref name="factory"/> gives the getter and setter of an attribute only when a function of it is first needed (a read, a write,
    /// <c>Object.getOwnPropertyDescriptor</c>). <c>in</c>, key listings, <c>delete</c>, a change of attributes alone and a redefinition that
    /// replaces both functions do not call it. It is called once per index and the functions made then are the ones the property keeps.
    /// <para>The factory only makes the two delegates: it must not use the realm, and as it is not recorded it must give the same
    /// behavior every time, also in a replay. If it throws, the script that needed the functions gets the error (a .NET exception as an
    /// <c>Error</c>), nothing is kept, and the next use calls it again.</para>
    /// <para>The allocation limit is charged here as for <see cref="Attribute"/> calls with a setter each, also for an attribute that
    /// turns out to be read-only.</para>
    /// </summary>
    /// <param name="names">The attribute identifiers. The list is kept and must not change; one list can serve every realm.</param>
    /// <param name="factory">Gives, for an index into <paramref name="names"/>, the getter and the setter (<see langword="null"/> for a
    /// read-only attribute; ignored with [Replaceable]).</param>
    /// <param name="flags">Extended attributes of all of them, as for <see cref="Attribute"/>.</param>
    /// <exception cref="ArgumentException">A name is null.</exception>
    public void Attributes(IReadOnlyList<string> names, Func<int, (JsPlatformGetter Getter, JsPlatformSetter? Setter)> factory, JsExtendedAttributes flags = JsExtendedAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(factory);
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] is null)
            {
                throw Faults.Usage(new ArgumentException("A name is null.", nameof(names)));
            }
        }

        var batch = new LazyAttributeList(this, names, factory, flags);
        for (int i = 0; i < names.Count; i++)
        {
            ChargeFunctions(true);
            Place(new PropertyKey(names[i]), default, new JsValue(batch, i), true, flags);
        }
    }

    // Billed where the attribute is defined, whenever the functions are made: making them can then not reach a limit.
    private static void ChargeFunctions(bool setter)
    {
        Agent.CurrentOrNull?.Alloc(RecursiveAI.OneEcma.Realm.NativeFunctionBytes);
        if (setter)
        {
            Agent.CurrentOrNull?.Alloc(RecursiveAI.OneEcma.Realm.NativeFunctionBytes);
        }
    }

    /// <summary>The getter and setter functions of an attribute, in this interface's realm.</summary>
    internal AccessorPair MakeAttribute(string name, JsPlatformGetter getter, JsPlatformSetter? setter, JsExtendedAttributes flags)
    {
        string member = Name + "." + name;
        bool lenient = (flags & JsExtendedAttributes.LenientThis) != 0;
        var g = new NativeFunction(Realm.Inner, "get " + name, 0, JsPlatform.Returning(Realm.Inner, flags, new AttributeSite(this, name, getter, lenient).Body));
        NativeFunction? s = null;
        if ((flags & JsExtendedAttributes.Replaceable) != 0)
        {
            // 3.7.6: CreateDataPropertyOrThrow(jsValue, id, V).
            s = new NativeFunction(Realm.Inner, "set " + name, 1, (t, a, _) =>
            {
                // 3.7.6: a null or undefined this is the realm's global object, as for any setter.
                if ((t.IsNullish ? ReceiveSlow(t) : t.Ref) is not JsObject target)
                {
                    throw JsPlatform.IllegalInvocation(Name, name, t, Realm.Engine.DetailedIllegalInvocation);
                }

                if (!lenient)
                {
                    _ = Receive(t, name);
                }

                target.CreateDataPropertyOrThrow(new PropertyKey(name), Arg(a, 0));
                return default;
            });
        }
        else if (setter is not null)
        {
            s = new NativeFunction(Realm.Inner, "set " + name, 1, HostCalls.Wrap((t, a) =>
            {
                if (lenient && ReceiveOrNull(t) is null)
                {
                    return default;
                }

                JsHostObject self = lenient ? ReceiveOrNull(t)! : Receive(t, name);
                setter(self, a.Length > 0 ? a[0] : default);
                return default;
            }, member, live: true));
        }
        else if ((flags & JsExtendedAttributes.LenientSetter) != 0)
        {
            s = new NativeFunction(Realm.Inner, "set " + name, 1, (_, _, _) => default);
        }

        return new AccessorPair(g, s);
    }

    private JsHostObject? ReceiveOrNull(JsValue t)
    {
        if (t.Ref is JsHostObject h && h.Brand is { } b && b.ImplementsFast(Brand))
        {
            return h;
        }

        return ReceiveSlow(t);
    }

    /// <summary>Defines a constant (3.7.5) on the interface object and the prototype: { writable false, enumerable, configurable false }.</summary>
    /// <param name="name">The constant identifier.</param>
    /// <param name="value">The value.</param>
    public void Constant(string name, JsValue value)
    {
        ArgumentNullException.ThrowIfNull(name);
        // Constants come in groups, on both objects (Web IDL 3.7.5).
        DeferMembers(Constructor, ref _constructorDeferred);
        Define(Constructor, name, value, PropFlags.Enumerable);
        DefineOnPrototype(name, value, PropFlags.Enumerable);
    }

    /// <summary>Defines a static operation (3.7.7) on the interface object. <c>this</c> is whatever the caller passed; there is no brand check.</summary>
    /// <param name="name">The identifier.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="operation">The implementation.</param>
    /// <returns>The function object.</returns>
    public JsObject StaticOperation(string name, int length, HostFunction operation) => StaticOperation(name, length, operation, JsExtendedAttributes.None);

    /// <summary>Defines a static operation that may return a promise; see <see cref="StaticOperation(string, int, HostFunction)"/>.</summary>
    /// <param name="name">The identifier.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="operation">The implementation.</param>
    /// <param name="flags">None or <see cref="JsExtendedAttributes.ReturnsPromise"/>.</param>
    /// <returns>The function object.</returns>
    /// <exception cref="ArgumentException"><paramref name="flags"/> has another flag.</exception>
    public JsObject StaticOperation(string name, int length, HostFunction operation, JsExtendedAttributes flags)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(operation);
        JsPlatform.RequireOnlyReturnsPromise(flags);
        NativeFunction f = Realm.Inner.Fn(name, length, JsPlatform.Returning(Realm.Inner, flags, HostCalls.Wrap(operation, Name + "." + name, live: true)));
        Constructor.DefineDirect(name, JsValue.FromObject(f), PropFlags.Default);
        return f;
    }

    /// <summary>Defines a static attribute (3.7.6) on the interface object.</summary>
    /// <param name="name">The identifier.</param>
    /// <param name="getter">The getter.</param>
    /// <param name="setter">The setter, or <see langword="null"/> for a read-only attribute.</param>
    public void StaticAttribute(string name, HostFunction getter, HostFunction? setter = null) => StaticAttribute(name, getter, setter, JsExtendedAttributes.None);

    /// <summary>Defines a static attribute that may be of a promise type; see <see cref="StaticAttribute(string, HostFunction, HostFunction?)"/>.</summary>
    /// <param name="name">The identifier.</param>
    /// <param name="getter">The getter.</param>
    /// <param name="setter">The setter, or <see langword="null"/> for a read-only attribute.</param>
    /// <param name="flags">None or <see cref="JsExtendedAttributes.ReturnsPromise"/> (for the getter).</param>
    /// <exception cref="ArgumentException"><paramref name="flags"/> has another flag.</exception>
    public void StaticAttribute(string name, HostFunction getter, HostFunction? setter, JsExtendedAttributes flags)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(getter);
        string member = Name + "." + name;
        JsPlatform.RequireOnlyReturnsPromise(flags);
        NativeFunction g = Realm.Inner.Fn("get " + name, 0, JsPlatform.Returning(Realm.Inner, flags, HostCalls.Wrap(getter, member, live: true)));
        NativeFunction? s = setter is null ? null : Realm.Inner.Fn("set " + name, 1, HostCalls.Wrap(setter, member, live: true));
        Constructor.DefineAccessorDirect(name, g, s, PropFlags.Enumerable | PropFlags.Configurable);
    }

    // ---- storage ---------------------------------------------------------------------------------------------

    // A realm has hundreds of interfaces that script never touches: their members go into dictionaries (see MethodTable.Defer). Once
    // only, at the first member, so that an object script has had finished is not taken apart again.
    private bool _prototypeDeferred;
    private bool _constructorDeferred;

    private void DeferMembers(JsObject target, ref bool done)
    {
        if (!done)
        {
            done = true;
            MethodTable.Defer(Realm.Inner, target);
        }
    }

    private static void Define(JsObject target, PropertyKey key, JsValue value, PropFlags flags)
    {
        if (!MethodTable.TryAppend(target, key, value, flags))
        {
            target.DefineDirect(key, Made(value), flags);
        }
    }

    private static JsValue Made(JsValue value) => value.Ref is LazyFunctions list ? JsValue.FromObject(list.Make(value.Payload)) : value;

    private void DefineOnPrototype(PropertyKey key, JsValue value, PropFlags flags = PropFlags.Default)
    {
        DeferMembers(Prototype, ref _prototypeDeferred);
        Define(Prototype, key, value, flags);
    }

    private void DefineAccessorOnPrototype(PropertyKey key, JsValue pair, PropFlags flags)
    {
        DeferMembers(Prototype, ref _prototypeDeferred);
        if (!MethodTable.TryAppend(Prototype, key, pair, (flags & ~PropFlags.Writable) | PropFlags.Accessor))
        {
            Prototype.DefineAccessorDirect(key, pair, flags);
        }
        else if (pair.Ref is LazyAccessor)
        {
            Prototype.NoteLazyAccessors();
        }
    }

    private void Place(PropertyKey key, JsValue value, JsValue pair, bool accessor, JsExtendedAttributes flags)
    {
        bool unforgeable = (flags & JsExtendedAttributes.Unforgeable) != 0;
        PropFlags pf = PropFlags.Enumerable | (unforgeable ? 0 : PropFlags.Configurable | (accessor ? 0 : PropFlags.Writable));
        if (unforgeable || _def.IsGlobal)
        {
            // Instances get these as their own properties, so the function is needed now.
            value = Made(value);
            var m = new InstanceMember { Key = key, Value = accessor ? pair : value, Flags = pf, Accessor = accessor };
            _instanceMembers.Add(m);
            if (unforgeable && key.String is { } n)
            {
                _unforgeableNames.Add(n);
            }

            if (_globalObject is not null)
            {
                Install(_globalObject, m);
            }
        }
        else if (accessor)
        {
            DefineAccessorOnPrototype(key, pair, pf);
        }
        else
        {
            DefineOnPrototype(key, value, pf);
        }

        if ((flags & JsExtendedAttributes.Unscopable) != 0 && key.String is { } us)
        {
            if (_unscopables is null)
            {
                _unscopables = new JsObject((JsObject?)null);
                DefineOnPrototype(new PropertyKey(WellKnown.Unscopables), JsValue.FromObject(_unscopables), PropFlags.Configurable);
            }

            _unscopables.DefineDirect(us, JsValue.True, PropFlags.Default);
        }
    }

    // ---- iterable, maplike, setlike (3.7.9 to 3.7.12) -----------------------------------------------------------

    private static JsValue Arg(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    /// <summary>
    /// Declares a value iterable over the indexed properties (3.7.9: the interface has an indexed property getter and a <c>length</c> attribute):
    /// <c>@@iterator</c>, <c>entries</c>, <c>keys</c>, <c>values</c> and <c>forEach</c> are the <c>Array.prototype</c> functions themselves.
    /// </summary>
    public void ValueIterable() => Realm.WhenReady(() =>
    {
        // The intrinsics (3.7.9), not what Array.prototype holds now: script may have run and changed it.
        Realm engineRealm = Realm.Inner;
        JsValue[] original = engineRealm.Originals(engineRealm.ArrayPrototype, OriginalMembers.Array);
        DefineOnPrototype(new PropertyKey(WellKnown.Iterator), engineRealm.ArrayProtoValues, PropFlags.Hidden);
        for (int i = 0; i < original.Length; i++)
        {
            DefineOnPrototype(OriginalMembers.Array.Names[i], original[i], PropFlags.Default);
        }
    });

    /// <summary>
    /// Declares a pair iterable (3.7.9): <c>entries</c> (also <c>@@iterator</c>), <c>keys</c>, <c>values</c> and <c>forEach</c>, and the iterator
    /// prototype object <c>%Name Iterator%</c>. The list is read live by index, so changes while iterating are seen as the spec requires.
    /// </summary>
    /// <param name="pairAt">Reads the pair at an index.</param>
    public void PairIterable(JsPairAt pairAt)
    {
        ArgumentNullException.ThrowIfNull(pairAt);
        Realm.WhenReady(() =>
        {
            Realm engineRealm = Realm.Inner;
            var iterProto = new JsObject(engineRealm.IteratorPrototype);
            iterProto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString(Name + " Iterator"), PropFlags.Configurable);
            string iterName = Name + " Iterator";
            NativeFunction next = engineRealm.Fn("next", 0, (t, _, _) =>
            {
                if (t.Ref is not PlatformIteratorObject it || !ReferenceEquals(it.Owner, this))
                {
                    throw JsPlatform.IllegalInvocation(iterName, "next", t, Realm.Engine.DetailedIllegalInvocation);
                }

                bool has;
                JsValue key;
                JsValue value;
                try
                {
                    has = pairAt(it.Target, it.Index, out key, out value);
                }
                catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
                {
                    throw HostErrors.FromException(e, Name + " iterator");
                }

                if (!has)
                {
                    return JsValue.FromObject(Ops.CreateIterResult(default, true));
                }

                it.Index++;
                JsValue result = it.Kind switch
                {
                    0 => key,
                    1 => value,
                    _ => JsValue.FromObject(JsArray.FromList(engineRealm.ArrayPrototype, [key, value])),
                };
                return JsValue.FromObject(Ops.CreateIterResult(result, false));
            });
            iterProto.DefineDirect("next", JsValue.FromObject(next), PropFlags.Default);

            JsObject Make(JsHostObject self, int kind)
            {
                Realm.Engine.ChargeAllocation(96);
                return new PlatformIteratorObject(iterProto, this, self, kind);
            }

            JsObject entries = Operation("entries", 0, (self, _) => JsValue.FromObject(Make(self, 2)));
            Operation("keys", 0, (self, _) => JsValue.FromObject(Make(self, 0)));
            Operation("values", 0, (self, _) => JsValue.FromObject(Make(self, 1)));
            Operation("forEach", 1, (self, a) =>
            {
                JsValue callback = Arg(a, 0);
                if (!Ops.IsCallable(callback))
                {
                    throw JsPlatform.ArgumentType(Realm, Name + ".forEach", "forEach(callback, thisArg)", "callback", "a function", callback);
                }

                JsValue thisArg = Arg(a, 1);
                for (int i = 0; ; i++)
                {
                    if (!pairAt(self, i, out JsValue k, out JsValue v))
                    {
                        break;
                    }

                    Faults.Call(callback, thisArg, [v, k, JsValue.FromObject(self)]);
                }

                return default;
            });
            DefineOnPrototype(new PropertyKey(WellKnown.Iterator), JsValue.FromObject(entries), PropFlags.Hidden);
        });
    }

    /// <summary>Creates an empty <c>Map</c> of this realm to use as the backing store of a maplike object.</summary>
    public JsObject NewBackingMap() => Realm.RunReady("NewBackingMap", () => Ops.Construct(Realm.Inner.Intrinsics["%Map%"], []));

    /// <summary>Creates an empty <c>Set</c> of this realm to use as the backing store of a setlike object.</summary>
    public JsObject NewBackingSet() => Realm.RunReady("NewBackingSet", () => Ops.Construct(Realm.Inner.Intrinsics["%Set%"], []));

    /// <summary>
    /// Declares a maplike interface (3.7.11): <c>size</c>, <c>entries</c>, <c>keys</c>, <c>values</c>, <c>forEach</c>, <c>get</c>, <c>has</c>,
    /// <c>@@iterator</c> and, unless read-only, <c>set</c>, <c>delete</c> and <c>clear</c>, all working on the object's backing Map.
    /// Keys and values are stored as passed: convert them to their IDL types before calling a set operation of your own.
    /// </summary>
    /// <param name="backing">Returns the backing Map of an object.</param>
    /// <param name="readOnly">Whether the declaration is <c>readonly maplike</c>.</param>
    public void Maplike(JsBackingStore backing, bool readOnly = false) => CollectionLike(true, backing, readOnly);

    /// <summary>Declares a setlike interface (3.7.12): <c>size</c>, <c>entries</c>, <c>keys</c>, <c>values</c>, <c>forEach</c>, <c>has</c>, <c>@@iterator</c> and, unless read-only, <c>add</c>, <c>delete</c> and <c>clear</c>.</summary>
    /// <param name="backing">Returns the backing Set of an object.</param>
    /// <param name="readOnly">Whether the declaration is <c>readonly setlike</c>.</param>
    public void Setlike(JsBackingStore backing, bool readOnly = false) => CollectionLike(false, backing, readOnly);

    private void CollectionLike(bool isMap, JsBackingStore backing, bool readOnly)
    {
        ArgumentNullException.ThrowIfNull(backing);
        Realm.WhenReady(() =>
        {
            // The intrinsic functions: no change to Map.prototype or Set.prototype, before or after, affects the interface.
            Realm engineRealm = Realm.Inner;
            OriginalMembers members = isMap ? OriginalMembers.Map : OriginalMembers.Set;
            JsValue[] originals = engineRealm.Originals(engineRealm.Intrinsics[isMap ? "%Map.prototype%" : "%Set.prototype%"], members);
            JsValue Intrinsic(string n) => originals[Array.IndexOf(members.Names, n)];
            JsValue Run(JsValue fn, JsHostObject self, ReadOnlySpan<JsValue> a) => Faults.Call(fn, JsValue.FromObject(backing(self)), a);

            JsValue sizeGetter = Intrinsic("size");
            Attribute("size", self => Run(sizeGetter, self, default));
            JsValue entriesFn = Intrinsic("entries");
            JsValue keysFn = isMap ? Intrinsic("keys") : default;
            JsValue valuesFn = Intrinsic("values");
            JsValue forEachFn = Intrinsic("forEach");
            JsValue hasFn = Intrinsic("has");
            JsObject entries = Operation("entries", 0, (self, a) => Run(entriesFn, self, a));
            JsObject values = Operation("values", 0, (self, a) => Run(valuesFn, self, a));
            if (isMap)
            {
                Operation("keys", 0, (self, a) => Run(keysFn, self, a));
            }
            else
            {
                // 3.7.12.4: keys is the very function values is.
                DefineOnPrototype("keys", JsValue.FromObject(values), PropFlags.Default);
            }

            string forEachMember = Name + ".forEach";
            Operation("forEach", 1, (self, a) =>
            {
                JsValue callback = Arg(a, 0);
                if (!Ops.IsCallable(callback))
                {
                    throw JsPlatform.ArgumentType(Realm, forEachMember, "forEach(callback, thisArg)", "callback", "a function", callback);
                }

                JsValue thisArg = Arg(a, 1);
                JsValue wrapper = JsValue.FromObject(Realm.Inner.Fn(string.Empty, 3, (_, ca, _) =>
                {
                    // 3.7.11.6: the callback sees the interface object, not the backing store.
                    JsValue v = Arg(ca, 0);
                    JsValue k = Arg(ca, 1);
                    return Faults.Call(callback, thisArg, [v, k, JsValue.FromObject(self)]);
                }));
                Run(forEachFn, self, [wrapper]);
                return default;
            });
            string hasMember = Name + ".has";
            Operation("has", 1, (self, a) =>
            {
                if (a.Length < 1)
                {
                    throw JsPlatform.ArgumentsRequired(hasMember, "has(key)", 1, a.Length);
                }

                return Run(hasFn, self, a);
            });
            if (isMap)
            {
                JsValue getFn = Intrinsic("get");
                string getMember = Name + ".get";
                Operation("get", 1, (self, a) =>
                {
                    if (a.Length < 1)
                    {
                        throw JsPlatform.ArgumentsRequired(getMember, "get(key)", 1, a.Length);
                    }

                    return Run(getFn, self, a);
                });
            }

            if (!readOnly)
            {
                JsValue deleteFn = Intrinsic("delete");
                JsValue clearFn = Intrinsic("clear");
                if (isMap)
                {
                    JsValue setFn = Intrinsic("set");
                    string setMember = Name + ".set";
                    Operation("set", 2, (self, a) =>
                    {
                        if (a.Length < 2)
                        {
                            throw JsPlatform.ArgumentsRequired(setMember, "set(key, value)", 2, a.Length);
                        }

                        Run(setFn, self, a);
                        return JsValue.FromObject(self);
                    });
                }
                else
                {
                    JsValue addFn = Intrinsic("add");
                    string addMember = Name + ".add";
                    Operation("add", 1, (self, a) =>
                    {
                        if (a.Length < 1)
                        {
                            throw JsPlatform.ArgumentsRequired(addMember, "add(value)", 1, a.Length);
                        }

                        Run(addFn, self, a);
                        return JsValue.FromObject(self);
                    });
                }

                string delMember = Name + ".delete";
                Operation("delete", 1, (self, a) =>
                {
                    if (a.Length < 1)
                    {
                        throw JsPlatform.ArgumentsRequired(delMember, "delete(key)", 1, a.Length);
                    }

                    return Run(deleteFn, self, a);
                });
                Operation("clear", 0, (self, a) =>
                {
                    Run(clearFn, self, a);
                    return default;
                });
            }

            DefineOnPrototype(new PropertyKey(WellKnown.Iterator), JsValue.FromObject(isMap ? entries : values), PropFlags.Hidden);
        });
    }

    /// <inheritdoc/>
    public override string ToString() => "interface " + Name;
}

/// <summary>A default iterator object of a pair iterable (3.7.9.1).</summary>
internal sealed class PlatformIteratorObject : JsObject
{
    internal readonly JsInterface Owner;
    internal readonly JsHostObject Target;
    internal readonly int Kind;
    internal int Index;

    internal PlatformIteratorObject(JsObject proto, JsInterface owner, JsHostObject target, int kind)
        : base(proto)
    {
        Owner = owner;
        Target = target;
        Kind = kind;
    }
}
