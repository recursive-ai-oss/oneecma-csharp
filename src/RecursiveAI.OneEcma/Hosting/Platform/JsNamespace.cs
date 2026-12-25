using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>
/// A namespace (Web IDL 3.13): a plain object with operations, read-only attributes and constants, such as <c>console</c> or <c>CSS</c>. Its
/// [[Prototype]] is <c>Object.prototype</c> and its <c>Symbol.toStringTag</c> is the namespace's name. Create one with
/// <see cref="JsRealm.DefineNamespace"/>; members can be added by several callers (partial namespaces) at any time.
/// </summary>
public sealed class JsNamespace
{
    internal JsNamespace(JsRealm realm, string name, JsObject obj)
    {
        Realm = realm;
        Name = name;
        ScriptObject = obj;
    }

    /// <summary>The realm the namespace lives in.</summary>
    public JsRealm Realm { get; }

    /// <summary>The namespace identifier.</summary>
    public string Name { get; }

    /// <summary>The namespace object script sees.</summary>
    public JsObject ScriptObject { get; }

    /// <summary>
    /// Defines an operation (3.13.1): a method with { writable, enumerable, configurable }. There is no receiver check: <c>const { log } = console; log()</c>
    /// works, as it does for <c>console</c>. The call is recorded like any host function, as <c>Name.operation</c>.
    /// </summary>
    /// <param name="name">The operation identifier.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="operation">The implementation.</param>
    /// <returns>The function object.</returns>
    public JsObject Operation(string name, int length, HostFunction operation) => Operation(name, length, operation, JsExtendedAttributes.None);

    /// <summary>Defines an operation that may return a promise; see <see cref="Operation(string, int, HostFunction)"/>.</summary>
    /// <param name="name">The operation identifier.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="operation">The implementation.</param>
    /// <param name="flags">None or <see cref="JsExtendedAttributes.ReturnsPromise"/>.</param>
    /// <returns>The function object.</returns>
    /// <exception cref="ArgumentException"><paramref name="flags"/> has another flag.</exception>
    public JsObject Operation(string name, int length, HostFunction operation, JsExtendedAttributes flags)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(operation);
        JsPlatform.RequireOnlyReturnsPromise(flags);
        NativeFunction f = Realm.Inner.Fn(name, length, JsPlatform.Returning(Realm.Inner, flags, HostCalls.Wrap(operation, Name + "." + name, live: true)));
        ScriptObject.DefineDirect(name, JsValue.FromObject(f), PropFlags.Default);
        return f;
    }

    /// <summary>Defines a read-only attribute (3.13.2): an accessor with { enumerable, configurable } whose getter is named <c>get name</c>. Namespaces have no writable attributes.</summary>
    /// <param name="name">The attribute identifier.</param>
    /// <param name="getter">The getter.</param>
    public void Attribute(string name, HostFunction getter) => Attribute(name, getter, JsExtendedAttributes.None);

    /// <summary>Defines a read-only attribute that may be of a promise type; see <see cref="Attribute(string, HostFunction)"/>.</summary>
    /// <param name="name">The attribute identifier.</param>
    /// <param name="getter">The getter.</param>
    /// <param name="flags">None or <see cref="JsExtendedAttributes.ReturnsPromise"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="flags"/> has another flag.</exception>
    public void Attribute(string name, HostFunction getter, JsExtendedAttributes flags)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(getter);
        JsPlatform.RequireOnlyReturnsPromise(flags);
        NativeFunction g = Realm.Inner.Fn("get " + name, 0, JsPlatform.Returning(Realm.Inner, flags, HostCalls.Wrap(getter, Name + "." + name, live: true)));
        ScriptObject.DefineAccessorDirect(name, g, null, PropFlags.Enumerable | PropFlags.Configurable);
    }

    /// <summary>Defines a constant (3.13.3): { writable false, enumerable, configurable false }.</summary>
    /// <param name="name">The constant identifier.</param>
    /// <param name="value">The value.</param>
    public void Constant(string name, JsValue value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ScriptObject.DefineDirect(name, value, PropFlags.Enumerable);
    }

    /// <inheritdoc/>
    public override string ToString() => "namespace " + Name;
}

public sealed partial class JsRealm
{
    private Dictionary<string, JsNamespace>? _namespacesTable;
    private Dictionary<string, JsNamespace> _namespaces => _namespacesTable ??= [];

    /// <summary>
    /// Creates a namespace object (Web IDL 3.13) and, unless <paramref name="exposeOnGlobal"/> is false, defines it as a property of the global object
    /// ({ writable, configurable, not enumerable }). Its <c>Symbol.toStringTag</c> is <paramref name="name"/> ({ configurable } only).
    /// May be called inside a <see cref="JsGlobalFactory"/>: the global property is then defined when the realm is complete.
    /// </summary>
    /// <param name="name">The namespace identifier, such as <c>console</c>.</param>
    /// <param name="exposeOnGlobal">Whether to define the global property. Default true.</param>
    /// <returns>The namespace; add its members.</returns>
    /// <exception cref="InvalidOperationException">The namespace is already defined in this realm.</exception>
    public JsNamespace DefineNamespace(string name, bool exposeOnGlobal = true)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_namespaces.ContainsKey(name))
        {
            throw Faults.Usage(new InvalidOperationException("The namespace '" + name + "' is already defined in this realm."));
        }

        Engine.ChargeAllocation(192);
        var obj = new JsObject(_realm.ObjectPrototype);
        obj.DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString(name), PropFlags.Configurable);
        var ns = new JsNamespace(this, name, obj);
        _namespaces[name] = ns;
        Engine.AgentInternal.DeferredJournal?.Add(() => _namespaces.Remove(name));
        if (exposeOnGlobal)
        {
            WhenReady(() => _realm.Global.DefineDirect(name, JsValue.FromObject(obj), PropFlags.Hidden));
        }

        return ns;
    }

    /// <summary>The namespace with this identifier in this realm, or <see langword="null"/>.</summary>
    /// <param name="name">The namespace identifier.</param>
    public JsNamespace? GetNamespace(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _namespaces.TryGetValue(name, out JsNamespace? n) ? n : null;
    }

    /// <summary>
    /// Defines the interface object of a callback interface that has constants, such as <c>NodeFilter</c> (Web IDL 3.7.1): a function object with a
    /// <c>name</c>, a <c>length</c> of 0 and the constants, no <c>prototype</c>, which throws <c>Illegal constructor</c> when called or constructed.
    /// Defined as a property of the global object ({ writable, configurable, not enumerable }). A callback interface without constants has no
    /// interface object, so nothing is defined for it.
    /// </summary>
    /// <param name="name">The interface identifier.</param>
    /// <param name="constants">The constants and their values, in order.</param>
    /// <param name="exposeOnGlobal">Whether to define the global property. Default true.</param>
    /// <returns>The interface object.</returns>
    public JsObject DefineCallbackInterface(string name, IEnumerable<KeyValuePair<string, JsValue>> constants, bool exposeOnGlobal = true)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(constants);
        Engine.ChargeAllocation(256);
        var ctor = new NativeFunction(_realm, name, 0, (_, _, nt) => throw JsPlatform.IllegalConstructor(name, false));
        foreach (KeyValuePair<string, JsValue> c in constants)
        {
            ctor.DefineDirect(c.Key, c.Value, PropFlags.Enumerable);
        }

        if (exposeOnGlobal)
        {
            WhenReady(() => _realm.Global.DefineDirect(name, JsValue.FromObject(ctor), PropFlags.Hidden));
        }

        return ctor;
    }
}
