namespace RecursiveAI.OneEcma;

/// <summary>
/// The indexed and named property behavior of a legacy platform object (Web IDL 3.9): <c>NodeList[i]</c>, <c>HTMLCollection["id"]</c>,
/// <c>DOMStringMap</c>, <c>Storage</c>. A host subclasses it once per interface and passes it to <see cref="JsInterfaceDefinition.LegacyHandler"/>;
/// the engine implements [[GetOwnProperty]], [[Set]], [[DefineOwnProperty]], [[Delete]], [[PreventExtensions]] and [[OwnPropertyKeys]] over it.
/// </summary>
/// <remarks>
/// <para>The members are the interface's special operations. Override <see cref="SupportsIndexed"/> or <see cref="SupportsNamed"/> to turn the
/// behavior on; the flags must not change after the interface is defined. Methods run on the engine's thread and may throw any .NET exception
/// (it reaches script as an <c>Error</c> naming the exception type) or a <see cref="JsException"/>.</para>
/// <para>Answers are not written to the record log. A getter must answer from state that script can change only through recorded calls.</para>
/// </remarks>
public abstract class JsLegacyPlatformHandler
{
    /// <summary>Whether the interface has an indexed property getter. Default false.</summary>
    public virtual bool SupportsIndexed => false;

    /// <summary>Whether the interface has a named property getter. Default false.</summary>
    public virtual bool SupportsNamed => false;

    /// <summary>Whether the interface has an indexed property setter. Default false (indexed properties are then read-only).</summary>
    public virtual bool HasIndexedSetter => false;

    /// <summary>Whether the interface has a named property setter. Default false.</summary>
    public virtual bool HasNamedSetter => false;

    /// <summary>Whether the interface has a named property deleter. Default false.</summary>
    public virtual bool HasNamedDeleter => false;

    /// <summary>[LegacyOverrideBuiltIns]: named properties win over the prototype chain's properties. Default false.</summary>
    public virtual bool OverrideBuiltIns => false;

    /// <summary>[LegacyUnenumerableNamedProperties]: named properties are not enumerable. Default false.</summary>
    public virtual bool UnenumerableNamed => false;

    /// <summary>The number of supported property indices when they are <c>0 … length-1</c>. Default 0.</summary>
    /// <param name="self">The object.</param>
    public virtual uint IndexedLength(JsHostObject self) => 0;

    /// <summary>Whether <paramref name="index"/> is a supported property index. Default: below <see cref="IndexedLength"/>. Override for sparse indices (and then also <see cref="GetSupportedIndices"/>).</summary>
    /// <param name="self">The object.</param>
    /// <param name="index">The index.</param>
    public virtual bool IsSupportedIndex(JsHostObject self, uint index) => index < IndexedLength(self);

    /// <summary>Adds the supported property indices in ascending order. Default: <c>0 … length-1</c>.</summary>
    /// <param name="self">The object.</param>
    /// <param name="indices">Receives the indices.</param>
    public virtual void GetSupportedIndices(JsHostObject self, List<uint> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        uint n = IndexedLength(self);
        for (uint i = 0; i < n; i++)
        {
            indices.Add(i);
        }
    }

    /// <summary>The indexed property getter. Returns false when <paramref name="index"/> is not supported.</summary>
    /// <param name="self">The object.</param>
    /// <param name="index">The index.</param>
    /// <param name="value">The property value, a script value (wrap platform objects with <see cref="JsInterface.NewObject(object, JsObject?)"/> or the realm's wrapper cache).</param>
    public virtual bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
    {
        value = default;
        return false;
    }

    /// <summary>The indexed property setter; <paramref name="creating"/> is true when the index is not a supported index. Convert <paramref name="value"/> to the IDL type here (a failed conversion throws a TypeError).</summary>
    /// <param name="self">The object.</param>
    /// <param name="index">The index.</param>
    /// <param name="value">The script value.</param>
    /// <param name="creating">Whether the index is new.</param>
    public virtual void SetIndexed(JsHostObject self, uint index, JsValue value, bool creating) => throw new NotSupportedException("The interface has no indexed property setter.");

    /// <summary>
    /// The named property getter. Returns false when <paramref name="name"/> is not a supported property name. The engine does not call it for a name the
    /// object or its prototype chain plainly has and so hides (3.9.7). It may call it before it knows whether the name is visible, so it
    /// must have no side effects.
    /// </summary>
    /// <param name="self">The object.</param>
    /// <param name="name">The property name (never an array index when the interface supports indexed properties).</param>
    /// <param name="value">The property value.</param>
    public virtual bool TryGetNamed(JsHostObject self, string name, out JsValue value)
    {
        value = default;
        return false;
    }

    /// <summary>Whether <paramref name="name"/> is a supported property name. Default: <see cref="TryGetNamed"/> succeeds. Override when finding the value is costly.</summary>
    /// <param name="self">The object.</param>
    /// <param name="name">The name.</param>
    public virtual bool IsSupportedName(JsHostObject self, string name) => TryGetNamed(self, name, out _);

    /// <summary>Adds the supported property names, in the interface's order and without duplicates.</summary>
    /// <param name="self">The object.</param>
    /// <param name="names">Receives the names.</param>
    public virtual void GetSupportedNames(JsHostObject self, List<string> names)
    {
    }

    /// <summary>The named property setter; <paramref name="creating"/> is true when the name is not supported yet.</summary>
    /// <param name="self">The object.</param>
    /// <param name="name">The name.</param>
    /// <param name="value">The script value, to convert to the IDL type.</param>
    /// <param name="creating">Whether the name is new.</param>
    public virtual void SetNamed(JsHostObject self, string name, JsValue value, bool creating) => throw new NotSupportedException("The interface has no named property setter.");

    /// <summary>The named property deleter. Returns false when the deletion failed (a strict-mode TypeError).</summary>
    /// <param name="self">The object.</param>
    /// <param name="name">The name.</param>
    public virtual bool DeleteNamed(JsHostObject self, string name) => false;
}

/// <summary>
/// A platform object with indexed and/or named properties (Web IDL 3.9). Its internal methods follow the spec's algorithms, so
/// <c>Object.getOwnPropertyDescriptor</c>, <c>in</c>, <c>delete</c>, <c>Object.keys</c> and strict-mode failures behave as in a browser.
/// </summary>
internal sealed class JsLegacyHostObject : JsHostObject
{
    internal readonly JsLegacyPlatformHandler Handler;
    private readonly bool _indexed;
    private readonly bool _named;
    private readonly bool _override;
    private readonly bool _global;

    internal JsLegacyHostObject(JsObject? proto, object target, JsLegacyPlatformHandler handler, bool isGlobal)
        : base(proto, target)
    {
        Handler = handler;
        _indexed = handler.SupportsIndexed;
        _named = handler.SupportsNamed;
        _override = handler.OverrideBuiltIns;
        _global = isGlobal;

        // Named properties can shadow or be shadowed by identifier-named properties, so such a site must not cache a slot.
        // Indexed-only objects behave like ordinary objects for every identifier-named property.
        if (_named)
        {
            ReadsApart();
        }

        OverridesSet = true;
    }

    internal override bool IsPlainStorage => !_named;

    private string Where => (Interface?.Name ?? Brand?.Name ?? "platform object");

    private static bool IsFault(Exception e) => e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException);

    // ---- host hooks, with .NET exceptions turned into script errors ---------------------------------

    internal bool TryGetIndexedFast(uint index, out JsValue value)
    {
        if (!_indexed)
        {
            value = default;
            return false;
        }

        try
        {
            return Handler.TryGetIndexed(this, index, out value);
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " indexed property getter");
        }
    }

    /// <summary>Fast path of an indexed write: false when the generic algorithm has to run.</summary>
    internal bool TrySetIndexedFast(uint index, JsValue value)
    {
        if (!_indexed || !Handler.HasIndexedSetter)
        {
            return false;
        }

        InvokeIndexedSetter(index, value);
        return true;
    }

    private void InvokeIndexedSetter(uint index, JsValue value)
    {
        if (Guarded)
        {
            AskBeforeChange(JsMutationKind.DefineProperty, new PropertyKey(index.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)));
        }

        try
        {
            bool creating = !Handler.IsSupportedIndex(this, index);
            Handler.SetIndexed(this, index, value, creating);
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " indexed property setter");
        }
    }

    private void InvokeNamedSetter(string name, JsValue value)
    {
        if (Guarded)
        {
            AskBeforeChange(JsMutationKind.DefineProperty, new PropertyKey(name));
        }

        try
        {
            bool creating = !Handler.IsSupportedName(this, name);
            Handler.SetNamed(this, name, value, creating);
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " named property setter");
        }
    }

    private bool SupportedName(string name)
    {
        try
        {
            return Handler.IsSupportedName(this, name);
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " named property getter");
        }
    }

    private bool TryNamed(string name, out JsValue value)
    {
        try
        {
            return Handler.TryGetNamed(this, name, out value);
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " named property getter");
        }
    }

    // ---- Web IDL 3.9.7 ---------------------------------------------------------------------------------

    private enum NameSight
    {
        /// <summary>The object or an object below plainly has the name: a named property would not show.</summary>
        Hidden,

        /// <summary>Nothing hides the name: a named property shows if the name is supported.</summary>
        Visible,

        /// <summary>Only the named property visibility algorithm, run for a supported name, can tell.</summary>
        Unknown,
    }

    /// <summary>
    /// Steps 2 to 5 of the visibility algorithm (3.9.7), taken before step 1 where no script can see the order: a name such as
    /// <c>length</c> or <c>item</c> that the interface has then costs no call of the named getter, which may search the whole
    /// collection. Only objects that answer for themselves are asked. Past any other one, such as a proxy, whose traps would
    /// show that they were asked for a name that is not supported, the answer is <see cref="NameSight.Unknown"/>.
    /// </summary>
    private NameSight LookFirst(string name)
    {
        if (HasUnmade(name) || base.GetOwnProperty(name, out _))
        {
            return NameSight.Hidden;
        }

        if (_override)
        {
            return NameSight.Visible;
        }

        Agent? agent = Agent.CurrentOrNull;
        for (JsObject? p = GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
        {
            Step(agent);
            if (p is JsNamedPropertiesObject)
            {
                continue;
            }

            if (p.OverridesGet)
            {
                return NameSight.Unknown;
            }

            if (p.PeekOwnProperty(name, out _))
            {
                return NameSight.Hidden;
            }
        }

        return NameSight.Visible;
    }

    /// <summary>The named property getter for a name that shows on this object (3.9.7); the getter is not called for a name plainly hidden.</summary>
    private bool TryVisibleNamed(string name, out JsValue value)
    {
        value = default;
        NameSight sight = LookFirst(name);
        return sight != NameSight.Hidden && TryNamed(name, out value) && (sight == NameSight.Visible || NamedVisible(name));
    }

    /// <summary><see cref="TryVisibleNamed"/> for a caller that needs no value.</summary>
    private bool VisibleName(string name)
    {
        NameSight sight = LookFirst(name);
        return sight != NameSight.Hidden && SupportedName(name) && (sight == NameSight.Visible || NamedVisible(name));
    }

    /// <summary>The named property visibility algorithm (3.9.7), for a name already known to be supported.</summary>
    private bool NamedVisible(string name)
    {
        if (HasUnmade(name) || base.GetOwnProperty(name, out _))
        {
            return false;
        }

        if (_override)
        {
            return true;
        }

        // A prototype's own answer can walk its chain in turn, as a proxy's does, so this can nest.
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            return !HeldBelow(GetPrototypeOf(), name, agent);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    /// <summary>
    /// Whether <paramref name="name"/> is an own property of <paramref name="start"/> or of an object behind it, named properties objects
    /// aside: the walk of the named property visibility algorithm (3.9.7). Each step is charged as work, so that fuel, the clock and
    /// cancellation reach it whatever the chain is made of.
    /// </summary>
    /// <remarks>
    /// A platform object that supports the name is never asked whether the name is visible on it. It either has the property or does not show
    /// it because something further down has it, and both answer this walk. Asking would walk the rest of the chain once here and once more
    /// when this walk goes on, which doubles the work with every such object.
    /// </remarks>
    /// <remarks>
    /// A Proxy with a trap for either question runs script instead, which may ask the platform object behind it, and that walks the
    /// rest of the chain again: twice the work with every such object, or worse. So while one walk is under way, what the walks inside it
    /// found is kept and not worked out again. The traps of one walk are all called; those inside a repeated inner walk are not.
    /// </remarks>
    internal static bool HeldBelow(JsObject? start, string name, Agent? agent)
    {
        if (agent is null || !Bills(agent))
        {
            return Walk(start, name, agent);
        }

        if (agent.VisibilityWalks > 0 && start is not null && agent.VisibilityFound?.TryGetValue((start, name), out bool found) == true)
        {
            Step(agent);
            return found;
        }

        agent.VisibilityWalks++;
        try
        {
            found = Walk(start, name, agent);
            if (agent.VisibilityWalks > 1 && start is not null)
            {
                agent.Alloc(64);
                (agent.VisibilityFound ??= [])[(start, name)] = found;
            }

            return found;
        }
        finally
        {
            if (--agent.VisibilityWalks == 0)
            {
                agent.VisibilityFound = null;
            }
        }
    }

    private static bool Walk(JsObject? start, string name, Agent? agent)
    {
        bool quiet = agent is not null && !Bills(agent);
        for (JsObject? p = start; p is not null; p = p.GetPrototypeOf())
        {
            Step(agent);

            // Proxies, window proxies and the objects with named properties all override [[Get]]; the rest answer for themselves.
            if (!p.OverridesGet)
            {
                if (p.PeekOwnProperty(name, out _))
                {
                    return true;
                }

                continue;
            }

            if (p is JsNamedPropertiesObject)
            {
                continue;
            }

            // A proxy may answer with script, which a report must not run; the name then counts as hidden.
            if (quiet && p is ProxyObject)
            {
                return true;
            }

            if (Forwarded(p, agent) is JsLegacyHostObject { _named: true } below && !(below._indexed && PropertyKey.TryParseIndex(name, out _)))
            {
                if (below.SupportedName(name) || below.HasOrdinaryOwn(name))
                {
                    return true;
                }
            }
            else if (p.PeekOwnProperty(name, out _))
            {
                return true;
            }
        }

        return false;
    }

    // The object that answers both [[GetOwnProperty]] and [[GetPrototypeOf]] for <paramref name="o"/> with no script of its own in between:
    // a window proxy's window, the target of a proxy without traps for the two, or else the object itself.
    private static JsObject Forwarded(JsObject o, Agent? agent)
    {
        while (true)
        {
            if (o is JsWindowProxy window)
            {
                o = window.Here;
            }
            else if (o is ProxyObject proxy && proxy.TryForwardWalk(agent, out JsObject? target))
            {
                o = target;
            }
            else
            {
                return o;
            }

            Step(agent);
        }
    }

    // What a report or the tracer of a replay reads is no part of the run and costs it nothing: a replay must spend what the run spent.
    internal static void Step(Agent? agent, int units = 1)
    {
        if (agent is not null && Bills(agent))
        {
            agent.Charge(units);
        }
    }

    private static bool Bills(Agent agent) => agent is { Diagnosing: false, Observing: 0 };

    private bool HasOrdinaryOwn(string name) => HasUnmade(name) || base.GetOwnProperty(name, out _);

    /// <summary>LegacyPlatformObjectGetOwnProperty (3.9.7).</summary>
    private bool LegacyGetOwn(PropertyKey key, bool ignoreNamed, out PropertyDescriptor desc)
    {
        if (key.Ref is string s)
        {
            if (_indexed && PropertyKey.TryParseIndex(s, out uint index))
            {
                if (TryGetIndexedFast(index, out JsValue v))
                {
                    PropFlags f = PropFlags.Enumerable | PropFlags.Configurable | (Handler.HasIndexedSetter ? PropFlags.Writable : 0);
                    desc = PropertyDescriptor.Data(v, f);
                    return true;
                }

                ignoreNamed = true;
            }

            if (_named && !ignoreNamed && TryVisibleNamed(s, out JsValue nv))
            {
                PropFlags f = PropFlags.Configurable | (Handler.UnenumerableNamed ? 0 : PropFlags.Enumerable) | (Handler.HasNamedSetter ? PropFlags.Writable : 0);
                desc = PropertyDescriptor.Data(nv, f);
                return true;
            }
        }

        return base.GetOwnProperty(key, out desc);
    }

    // ---- internal methods (3.9.1 to 3.9.6) ----------------------------------------------------------------

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc) => LegacyGetOwn(key, false, out desc);

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (key.Ref is string s)
        {
            if (_indexed && PropertyKey.TryParseIndex(s, out uint index))
            {
                if (TryGetIndexedFast(index, out value))
                {
                    return true;
                }

                return base.TryGetOwn(key, receiver, out value);
            }

            if (_named && TryVisibleNamed(s, out value))
            {
                return true;
            }
        }

        return base.TryGetOwn(key, receiver, out value);
    }

    // With named properties, the object is asked first, as the standard has it; only a name it does not have goes on to the prototypes,
    // where the interface's members are found through the cache.
    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        if (!_named || Interface is not { } iface || key.Ref is not string name || Shape.Proto is not { OverridesGet: false } proto
            || (_indexed && PropertyKey.TryParseIndex(name, out _)))
        {
            return base.Get(key, receiver);
        }

        // A remembered member says that the object has no property of its own by that name and that a prototype has one, which
        // hides a named property of that name (3.9.7) unless the interface overrides built-ins. So the answer is the one the walk
        // below would give, made without it. The walk of the visibility algorithm is charged per prototype it passes; so is this.
        MemberCache cache = iface.Members;
        if (!_override && cache.Find(this, name) is { Holder: not null } hit)
        {
            Agent? agent = Agent.CurrentOrNull;
            for (int link = 1; link < hit.Chain.Length; link++)
            {
                Step(agent);
            }

            return Read(hit, receiver);
        }

        if (TryGetOwn(key, receiver, out JsValue value))
        {
            return value;
        }

        return (cache.Find(this, name) is { Holder: not null } remembered ? remembered : cache.TryFill(this, iface, name, key)) is { } member ? Read(member, receiver) : proto.Get(key, receiver);
    }

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver)
    {
        if (key.Ref is string s && ReferenceEquals(receiver.Ref, this))
        {
            if (_indexed && Handler.HasIndexedSetter && PropertyKey.TryParseIndex(s, out uint index))
            {
                InvokeIndexedSetter(index, value);
                return true;
            }

            if (_named && Handler.HasNamedSetter)
            {
                InvokeNamedSetter(s, value);
                return true;
            }
        }

        // OrdinarySetWithOwnDescriptor (10.1.9.2) with the descriptor of 3.9.7 (named properties ignored).
        bool found = LegacyGetOwn(key, true, out PropertyDescriptor own);
        if (!found)
        {
            JsObject? parent = GetPrototypeOf();
            if (parent is not null)
            {
                // The parent may be another platform object, and so on up a chain of any length.
                Agent? agent = Agent.CurrentOrNull;
                agent?.Descend();
                try
                {
                    return parent.Set(key, value, receiver);
                }
                finally
                {
                    agent?.Ascend();
                }
            }

            own = PropertyDescriptor.Data(default, PropFlags.Default);
        }

        if (own.IsAccessor)
        {
            if (own.Set.AsObject is not JsObject setter)
            {
                return false;
            }

            setter.Call(receiver, [value]);
            return true;
        }

        if (!own.Writable || receiver.Ref is not JsObject r)
        {
            return false;
        }

        if (r.GetOwnProperty(key, out PropertyDescriptor existing))
        {
            if (existing.IsAccessor || !existing.Writable)
            {
                return false;
            }

            return r.DefineOwnProperty(key, new PropertyDescriptor { Value = value, HasValue = true });
        }

        return r.DefineOwnProperty(key, PropertyDescriptor.Data(value, PropFlags.Default));
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        if (key.Ref is string s)
        {
            if (_indexed && PropertyKey.TryParseIndex(s, out uint index))
            {
                if (!desc.IsData || !Handler.HasIndexedSetter)
                {
                    return false;
                }

                InvokeIndexedSetter(index, desc.Value);
                return true;
            }

            if (_named && !_global && !(Interface?.IsUnforgeableName(s) ?? false))
            {
                bool creating = !SupportedName(s);
                if (_override || !(HasUnmade(key) || base.GetOwnProperty(key, out _)))
                {
                    if (!creating && !Handler.HasNamedSetter)
                    {
                        return false;
                    }

                    if (Handler.HasNamedSetter)
                    {
                        if (!desc.IsData)
                        {
                            return false;
                        }

                        InvokeNamedSetter(s, desc.Value);
                        return true;
                    }
                }
            }
        }

        return base.DefineOwnProperty(key, desc);
    }

    internal override bool Delete(PropertyKey key)
    {
        if (key.Ref is string s)
        {
            if (_indexed && PropertyKey.TryParseIndex(s, out uint index))
            {
                return !Handler.IsSupportedIndex(this, index);
            }

            if (_named && !_global && VisibleName(s))
            {
                if (!Handler.HasNamedDeleter)
                {
                    return false;
                }

                AskBeforeChange(JsMutationKind.DeleteProperty, key);
                try
                {
                    return Handler.DeleteNamed(this, s);
                }
                catch (Exception e) when (IsFault(e))
                {
                    throw HostErrors.FromException(e, Where + " named property deleter");
                }
            }
        }

        return base.Delete(key);
    }

    internal override bool PreventExtensions() => false;

    internal override void OwnKeys(List<PropertyKey> keys)
    {
        try
        {
            if (_indexed)
            {
                var indices = new List<uint>();
                Handler.GetSupportedIndices(this, indices);
                Step(Agent.CurrentOrNull, indices.Count >> 3);
                foreach (uint i in indices)
                {
                    keys.Add(new PropertyKey(Ops.NumberToStr(i)));
                }
            }

            if (_named)
            {
                var names = new List<string>();
                Handler.GetSupportedNames(this, names);
                Step(Agent.CurrentOrNull, names.Count >> 3);
                foreach (string n in names)
                {
                    if (NamedVisible(n))
                    {
                        keys.Add(new PropertyKey(n));
                    }
                }
            }
        }
        catch (Exception e) when (IsFault(e))
        {
            throw HostErrors.FromException(e, Where + " supported property names");
        }

        base.OwnKeys(keys);
    }
}

/// <summary>
/// The named properties object of a [Global] interface that supports named properties (Web IDL 3.7.4): the object between the interface
/// prototype and its parent that exposes the realm's global object's named properties.
/// </summary>
internal sealed class JsNamedPropertiesObject : JsObject
{
    private readonly JsLegacyPlatformHandler _handler;
    private readonly JsRealm _realm;
    private readonly string _className;

    internal JsNamedPropertiesObject(JsObject proto, JsLegacyPlatformHandler handler, JsRealm realm, string interfaceName)
        : base(proto)
    {
        _handler = handler;
        _realm = realm;
        _className = interfaceName + "Properties";
        ReadsApart();
    }

    internal override string ClassName => _className;

    internal override bool ImmutablePrototype => true;

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (key.Ref is string s && _realm.Inner.Global is JsHostObject self && _handler.SupportsNamed)
        {
            bool supported;
            JsValue v = default;
            try
            {
                supported = _handler.TryGetNamed(self, s, out v) && Visible(s);
            }
            catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
            {
                throw HostErrors.FromException(e, _className + " named property getter");
            }

            if (supported)
            {
                desc = PropertyDescriptor.Data(v, PropFlags.Writable | PropFlags.Configurable | (_handler.UnenumerableNamed ? 0 : PropFlags.Enumerable));
                return true;
            }
        }

        return base.GetOwnProperty(key, out desc);
    }

    // A name shows here unless an object further up the prototype chain holds it. What the global object and the interface
    // prototypes below this object hold is not looked at: they answer a read first anyway, and browsers show the name here all
    // the same. Web IDL 3.7.4.1 words the check from the global object, which would hide it; this is a deliberate difference.
    private bool Visible(string name) =>
        _handler.OverrideBuiltIns || !JsLegacyHostObject.HeldBelow(GetPrototypeOf(), name, Agent.CurrentOrNull);

    internal override bool WalksOn(PropertyKey key) => true;

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (GetOwnProperty(key, out PropertyDescriptor d))
        {
            value = d.Value;
            return true;
        }

        value = default;
        return false;
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc) => false;

    internal override bool Delete(PropertyKey key) => false;

    internal override bool PreventExtensions() => false;
}
