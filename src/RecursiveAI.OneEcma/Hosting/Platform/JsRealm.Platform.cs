using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>Creates the global object of a host-defined realm (ECMA-262 9.6 InitializeHostDefinedRealm); see <see cref="ScriptEngineOptions.CreateGlobal"/>.</summary>
/// <param name="realm">The realm being created. Its object, function and array prototypes exist; the other built-ins and the global object do not yet.</param>
/// <returns>The global object, usually made with <see cref="JsInterface.NewObject(object, JsObject?)"/> of a [Global] interface.</returns>
public delegate JsObject JsGlobalFactory(JsRealm realm);

public sealed partial class JsRealm
{
    private Dictionary<JsBrand, JsInterface>? _interfacesTable;
    private Dictionary<JsBrand, JsInterface> _interfaces => _interfacesTable ??= [];

    /// <summary>Empties the member cache of every interface of this realm; the next read fills it again.</summary>
    internal void ForgetFoundMembers()
    {
        if (_interfacesTable is { } interfaces)
        {
            foreach (JsInterface i in interfaces.Values)
            {
                i.Members.Clear();
            }
        }
    }

    private List<Action>? _pending;

    /// <summary>
    /// Runs <paramref name="action"/> now, or, while a <see cref="JsGlobalFactory"/> is still running, once the realm is complete: the global object is set
    /// and the built-ins can be reached. Use it from a factory for whatever needs <see cref="Global"/> or a built-in such as <c>Map</c>. Actions run in the order
    /// they were added; an action added by an action runs immediately.
    /// </summary>
    /// <param name="action">The work to do.</param>
    public void WhenReady(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_pending is null)
        {
            action();
        }
        else
        {
            _pending.Add(action);
        }
    }

    /// <summary>True while the <see cref="JsGlobalFactory"/> of a host-defined realm runs: the global object and most built-ins do not exist yet.</summary>
    internal bool IsBuilding => _pending is not null;

    /// <summary>Refuses an operation that needs the finished realm, with a message that says what to do instead of failing deep inside.</summary>
    internal void RequireReady(string what)
    {
        if (_pending is not null)
        {
            throw Faults.Usage(new InvalidOperationException(what + " needs the realm's built-ins, which do not exist while the global factory runs. Do it after the factory returns, or in JsRealm.WhenReady."));
        }
    }

    internal T RunReady<T>(string what, Func<T> body)
    {
        RequireReady(what);
        return Run(body);
    }

    internal void BeginHostDefined() => _pending = [];

    internal void MarkReady()
    {
        List<Action>? p = _pending;
        _pending = null;
        if (p is not null)
        {
            foreach (Action a in p)
            {
                try
                {
                    a();
                }
                catch (Exception e) when (Faults.NoteHost(e, nameof(WhenReady)))
                {
                    throw; // the filter declines: never reached
                }
            }
        }
    }

    // The wrappers the engine holds strongly for now (see WrapperRetention); none of them is in the weak table.
    private Dictionary<object, JsHostObject>? _held;

    /// <summary>
    /// Records the wrapper just made for a target, unless wrappers are no longer remembered. <paramref name="unchanged"/>: it has a
    /// prototype the realm holds anyway and nothing of its own that could lead to another wrapper, until script or the host changes it.
    /// </summary>
    internal void Remember(object target, JsHostObject wrapper, bool unchanged)
    {
        if (Engine.WrappersReleased)
        {
            // A replay still remembers wrappers, so it would not see this new one.
            Engine.NoteNotReplayable("a .NET object was wrapped after ReleaseWrappers");
        }
        else if (!_realm.IsReleased)
        {
            if (Engine.AgentInternal.DeferredJournal is { } journal)
            {
                Journal(journal, target);
            }

            // An object that holds its wrappers is not entered in the table: an entry there is what a chain is made of.
            if (target is IJsWrapperHolder holder)
            {
                (_holdings ??= new()).Hold(holder, wrapper);
            }
            else
            {
                (_wrapperTable ??= new()).AddOrUpdate(target, wrapper);
                if (Engine.AgentInternal.Retention is { } retention)
                {
                    _held?.Remove(target);
                    if (unchanged)
                    {
                        wrapper.AwaitChange();
                        retention.Tick();
                    }
                    else
                    {
                        retention.Add(this, wrapper);
                    }
                }
            }
        }
    }

    // A method of its own: a lambda in Remember would allocate its closure for every wrapper, journal or not.
    private void Journal(List<Action> journal, object target)
    {
        TryFindRemembered(target, out JsHostObject? before);
        journal.Add(() => Restore(target, before));
    }

    // What the realm remembered for the target before a deferred value's delegate, which then failed, had it remember another.
    private void Restore(object target, JsHostObject? before)
    {
        if (before is not null)
        {
            Remember(target, before, unchanged: false);
        }
        else if (target is IJsWrapperHolder holder)
        {
            _holdings?.Forget(holder);
        }
        else
        {
            _wrapperTable?.Remove(target);
            _held?.Remove(target);
        }
    }

    // The target types of wrappers the realm was asked not to remember. Wrap must never serve such a type: it would not find the
    // wrapper the host holds and would make another.
    private HashSet<Type>? _unrememberedTypes;
    private Type? _lastUnremembered;

    internal void NoteUnremembered(Type type)
    {
        // With a resolver, Wrap asks the host for the object it kept, so it may serve such a type.
        // Hosts make many objects of one type in a row; that costs one comparison.
        if (_hasResolver || type == _lastUnremembered)
        {
            return;
        }

        if (_hostTypesTable is { } hostTypes)
        {
            foreach (Type installed in hostTypes.Keys)
            {
                if (installed.IsAssignableFrom(type))
                {
                    throw UnrememberedAndInstalled(type, installed);
                }
            }
        }

        (_unrememberedTypes ??= []).Add(type);
        _lastUnremembered = type;
    }

    /// <summary>The other order: refuses to install a type that would make <see cref="Wrap"/> serve targets wrapped without being remembered.</summary>
    private void RequireNoneUnremembered(Type installing)
    {
        if (!_hasResolver && _unrememberedTypes is { } types)
        {
            foreach (Type type in types)
            {
                if (installing.IsAssignableFrom(type))
                {
                    throw UnrememberedAndInstalled(type, installing);
                }
            }
        }
    }

    private static InvalidOperationException UnrememberedAndInstalled(Type type, Type installed) => new(
        "A platform object for the .NET type " + type.FullName + " cannot be left unremembered in a realm where " + installed.FullName
        + " is installed: JsRealm.Wrap would make a second object for the same target. Set a resolver first (JsRealm.SetWrapperResolver), "
        + "create it with remember: true, or do not install the type.");

    // The host's answers for the objects whose wrappers it keeps itself; see SetWrapperResolver.
    private Func<object, JsHostObject?>? _resolver;
    private Func<JsRealm, bool>? _sharesWrappersWith;

    // Stays set when a release drops the delegates.
    private bool _hasResolver;

    // Set while the resolver or the predicate runs.
    private bool _resolving;

    /// <summary>
    /// Lets a host that keeps wrappers itself (made with <see cref="JsInterface.NewObject(object, JsObject?, bool)"/> and
    /// <c>remember: false</c>, so that the realm has no weak table entry for them) still have them found by <see cref="Wrap"/>,
    /// <see cref="TryGetWrapper"/> and <see cref="GetWrapper"/> of this realm. Each of them asks <paramref name="resolve"/> first; when it returns
    /// null, the realm looks among the wrappers it remembers itself, as it does without a resolver.
    /// <para>
    /// What the host guarantees:
    /// </para>
    /// <list type="bullet">
    /// <item>For one .NET object, the resolver returns the same wrapper for as long as script could still see it (at most the object's life):
    /// script's added properties live on it. It returns null only for an object it keeps no wrapper for; it must keep the wrapper before
    /// anything can ask for it.</item>
    /// <item>The wrapper is a platform object made by <see cref="JsInterface.NewObject(object, JsObject?, bool)"/> for that very object, by an
    /// interface of this realm, or of a realm that <paramref name="sharesWrappersWith"/> accepts.</item>
    /// <item>It is the interface the host means script to see. The engine does not compare it with the object's .NET type, installed
    /// types included: it has no mapping from a .NET type to a <see cref="JsInterface"/>, and the table too hands out whatever
    /// <c>NewObject</c> made. A wrapper of the wrong interface has that interface's prototype and passes its brand checks.</item>
    /// <item>It is called on the thread that calls the lookup. It must only look the wrapper up: no script, and no <see cref="Wrap"/>,
    /// <see cref="TryGetWrapper"/> or <see cref="GetWrapper"/> of this realm, which throw while it runs.</item>
    /// <item>Whatever it keeps a wrapper in is let go when the realm is released, or the wrapper keeps the realm and its engine alive.</item>
    /// </list>
    /// <para>
    /// The engine checks each answer and refuses, with an <see cref="InvalidOperationException"/> from the lookup, a wrapper of another
    /// .NET object (a copy of an object may carry its original's field), an object that is not a platform object, a wrapper of another
    /// engine, a wrapper of another realm unless <paramref name="sharesWrappersWith"/> returns true for that realm, and even then a
    /// wrapper of a released realm: the resolver returns null for one. An exception the resolver or the predicate throws passes to the
    /// caller of the lookup.
    /// </para>
    /// <para>
    /// An answer is ignored, as null is, when this realm is released while the delegates run, and when its interface was taken back
    /// because the deferred value's delegate that defined it failed (<see cref="DefineDeferredData(JsObject, JsValue, JsAttributes, Func{JsRealm, JsValue})"/>).
    /// The engine cannot take back a wrapper the host stored during such a delegate: one made by an interface that stays is still
    /// served, where the table would have forgotten it.
    /// </para>
    /// <para>
    /// After <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/> of this realm, or <see cref="ScriptEngine.ReleaseWrappers"/>, the realm drops the
    /// resolver and no longer asks it; a lookup after <c>ReleaseWrappers</c> makes the run not replayable, since a replay would still
    /// ask. The resolver's answers are not part of the record log: a host function that a replay runs again must find the replay
    /// realm's own wrappers, from a resolver set on that realm. While a resolver is set, a type installed with <see cref="Install"/> may
    /// have objects made with <c>remember: false</c>.
    /// </para>
    /// </summary>
    /// <param name="resolve">The wrapper the host keeps for the object in this realm, or null.</param>
    /// <param name="sharesWrappersWith">
    /// Which other realms of this engine may own a wrapper that this realm hands out, as the same-origin documents of a web page share a
    /// node's object. Null, the default: none. Script of this realm gets that realm's object, with its prototypes, so accept only realms
    /// whose objects script of this one may reach.
    /// </param>
    /// <exception cref="InvalidOperationException">The realm already has a resolver (it cannot be replaced or removed), or the engine is in use on another thread.</exception>
    public void SetWrapperResolver(Func<object, JsHostObject?> resolve, Func<JsRealm, bool>? sharesWrappersWith = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        Engine.CheckThread();
        if (_hasResolver)
        {
            throw Faults.Usage(new InvalidOperationException("The realm already has a wrapper resolver."));
        }

        _hasResolver = true;
        if (!_realm.IsReleased && !Engine.WrappersReleased)
        {
            _resolver = resolve;
            _sharesWrappersWith = sharesWrappersWith;
        }
    }

    private void ForgetResolver()
    {
        _resolver = null;
        _sharesWrappersWith = null;
    }

    // The wrapper this realm gives out for the target: the host's, else one the realm remembers.
    private bool TryFindWrapper(object target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsHostObject? wrapper)
    {
        if (_resolver is { } resolve)
        {
            if ((wrapper = Resolve(resolve, target)) is not null)
            {
                return true;
            }
        }
        else if (_hasResolver && Engine.WrappersReleased)
        {
            Engine.NoteNotReplayable("a wrapper was looked up after ReleaseWrappers in a realm with a wrapper resolver");
        }

        return TryFindRemembered(target, out wrapper);
    }

    // What the host keeps is a way for an object of one realm to reach another, so every answer is checked.
    private JsHostObject? Resolve(Func<object, JsHostObject?> resolve, object target)
    {
        if (_resolving)
        {
            throw Faults.Usage(new InvalidOperationException(
                "The wrapper resolver led back to Wrap, TryGetWrapper or GetWrapper of its own realm. It may only look the wrapper up."));
        }

        _resolving = true;
        try
        {
            JsHostObject? found = resolve(target);
            string? refused = found is null ? null : WhyRefused(found, target);

            // Both delegates are the host's code, and either may have released this realm.
            if (_realm.IsReleased || Engine.WrappersReleased)
            {
                return null;
            }

            if (refused is not null)
            {
                throw Faults.Usage(new InvalidOperationException("The wrapper resolver returned " + refused + " for a " + target.GetType().FullName + "."));
            }

            return found is { Interface.Withdrawn: true } ? null : found;
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(SetWrapperResolver)))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            _resolving = false;
        }
    }

    private string? WhyRefused(JsHostObject found, object target)
    {
        if (!ReferenceEquals(found.Target, target))
        {
            return "a wrapper of another .NET object";
        }

        if (found.Interface is not { } made)
        {
            return "an object that JsInterface.NewObject did not make";
        }

        if (ReferenceEquals(made.Realm, this))
        {
            return null;
        }

        if (!ReferenceEquals(made.Realm.Engine, Engine))
        {
            return "a wrapper of another engine";
        }

        if (_sharesWrappersWith?.Invoke(made.Realm) != true)
        {
            return "a wrapper of another realm";
        }

        // Asked last: the predicate itself may have released it.
        return made.Realm.IsReleased ? "a wrapper of a released realm" : null;
    }

    // The wrapper this realm remembers for the target, from the object itself or from the table.
    internal bool TryFindRemembered(object target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsHostObject? wrapper)
    {
        if (target is IJsWrapperHolder holder)
        {
            wrapper = _holdings?.Find(holder);
            return wrapper is not null;
        }

        if (_wrapperTable is not null && _wrapperTable.TryGetValue(target, out wrapper))
        {
            return true;
        }

        wrapper = null;
        return _held is not null && _held.TryGetValue(target, out wrapper);
    }

    // ---- interfaces ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates an interface object and interface prototype object (Web IDL 3.7.1 and 3.7.3) and, unless
    /// <see cref="JsInterfaceDefinition.ExposeOnGlobal"/> is false, a property of the global object for it. Add members to the result, then create instances.
    /// May be called inside a <see cref="JsGlobalFactory"/>: the global property is then defined when the realm is complete.
    /// </summary>
    /// <param name="definition">The interface.</param>
    /// <returns>The interface in this realm.</returns>
    /// <exception cref="InvalidOperationException">The brand is already defined in this realm.</exception>
    public JsInterface DefineInterface(JsInterfaceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (_interfaces.ContainsKey(definition.Brand))
        {
            throw Faults.Usage(new InvalidOperationException("The interface '" + definition.Name + "' is already defined in this realm."));
        }

        JsInterface iface = Run(() => new JsInterface(this, definition));
        _interfaces[definition.Brand] = iface;
        Engine.AgentInternal.DeferredJournal?.Add(() =>
        {
            _interfaces.Remove(definition.Brand);
            iface.Withdrawn = true;
        });
        return iface;
    }

    /// <summary>The interface with this brand in this realm, or <see langword="null"/>.</summary>
    /// <param name="brand">The brand.</param>
    public JsInterface? GetInterface(JsBrand brand)
    {
        ArgumentNullException.ThrowIfNull(brand);
        return _interfaces.TryGetValue(brand, out JsInterface? i) ? i : null;
    }

    // ---- wrappers (one C# object, one script object per realm) ---------------------------------------------------

    /// <summary>The platform object that stands for <paramref name="target"/> in this realm, if one was created (<see cref="JsInterface.NewObject(object, JsObject?)"/> and <see cref="NewHostObject"/> both remember it; an object made with <c>remember: false</c> is found only through the resolver of <see cref="SetWrapperResolver"/>).</summary>
    /// <param name="target">The .NET object.</param>
    /// <param name="wrapper">The wrapper.</param>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread, or the wrapper resolver broke its contract (<see cref="SetWrapperResolver"/>).</exception>
    public bool TryGetWrapper(object target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsHostObject? wrapper)
    {
        ArgumentNullException.ThrowIfNull(target);
        Engine.CheckThread();
        return TryFindWrapper(target, out wrapper);
    }

    /// <summary>Whether this is still the wrapper the realm gives out for its target.</summary>
    internal bool Remembers(JsHostObject wrapper) => TryFindRemembered(wrapper.Target, out JsHostObject? found) && ReferenceEquals(found, wrapper);

    /// <summary>Lets go of what a released realm held strongly.</summary>
    internal void ForgetHeld()
    {
        _held = null;
        Engine.AgentInternal.Retention?.Forget(this);
    }

    /// <summary>Moves a wrapper from the weak table to the strong one.</summary>
    internal void HoldStrongly(JsHostObject wrapper)
    {
        (_held ??= new(ReferenceEqualityComparer.Instance))[wrapper.Target] = wrapper;
        _wrapperTable?.Remove(wrapper.Target);
    }

    /// <summary>Moves a wrapper back to the weak table.</summary>
    internal void HoldWeakly(JsHostObject wrapper)
    {
        (_wrapperTable ??= new()).AddOrUpdate(wrapper.Target, wrapper);
        _held?.Remove(wrapper.Target);
    }

    /// <summary>
    /// The wrapper of <paramref name="target"/> in this realm, created with <paramref name="create"/> the first time. Each realm keeps its own wrapper,
    /// so one .NET object seen from two realms (same-origin frames) has two script objects with the right prototypes; keep the .NET object's
    /// per-realm creation in the host, here.
    /// After <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/> of this realm, or <see cref="ScriptEngine.ReleaseWrappers"/>, no wrapper is kept:
    /// every call runs <paramref name="create"/> and <see cref="TryGetWrapper"/> returns false. A resolver (<see cref="SetWrapperResolver"/>) is asked first.
    /// </summary>
    /// <param name="target">The .NET object.</param>
    /// <param name="create">Makes the wrapper (call <see cref="JsInterface.NewObject(object, JsObject?)"/> of the most derived interface).</param>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread, or the wrapper resolver broke its contract (<see cref="SetWrapperResolver"/>).</exception>
    public JsHostObject GetWrapper(object target, Func<JsHostObject> create)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(create);
        Engine.CheckThread();
        return TryFindWrapper(target, out JsHostObject? w) ? w : create();
    }

    /// <summary>Whether the value is a constructor (has [[Construct]]), as <c>customElements.define</c> and similar checks need.</summary>
    /// <param name="value">Any script value.</param>
    public static bool IsConstructor(JsValue value) => value.Ref is JsObject { IsConstructor: true };

    /// <summary>The realm a function was created in (ECMA-262 7.3.24 GetFunctionRealm: bound functions and proxies are followed).</summary>
    /// <param name="function">A function or a constructor, such as a <c>new.target</c>.</param>
    /// <exception cref="JsException">A TypeError: the function is, or is bound to or a proxy of, a revoked proxy.</exception>
    public JsRealm RealmOf(JsObject function)
    {
        ArgumentNullException.ThrowIfNull(function);
        // The state goes in by value, so that asking allocates nothing.
        return Engine.Guard((Engine, function), static s => s.Engine.HostRealmFor(Ops.GetFunctionRealm(s.function)), default, _realm);
    }

    /// <summary>
    /// The realm a proxy was made in: that of the <c>Proxy</c> constructor or <c>Proxy.revocable</c> that was called, whatever the realms of
    /// its target and handler. It is still known after the proxy is revoked, when <see cref="RealmOf"/> throws. Web IDL leaves a proxy's
    /// associated realm open; a host that calls a revoked proxy as a callback can use this one, so that the TypeError is of that realm
    /// (from inside a host function through that realm's <c>Reflect.apply</c> or <c>Reflect.get</c>, see <see cref="Call"/>).
    /// Runs no script. A script picks this realm by picking which <c>Proxy</c> it calls, so it is no ground for an access check.
    /// The proxy does not keep that realm alive, and once the realm is released the answer is <see langword="null"/>: a host then treats the
    /// callback as one of a discarded document, or calls it in the realm it was given in.
    /// </summary>
    /// <param name="value">Any object.</param>
    /// <returns>The realm; <see langword="null"/> when the object is not a proxy, or the realm has been released.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread.</exception>
    public JsRealm? RealmOfProxy(JsObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value is ProxyObject { MadeIn: { } made }
            ? Engine.Guard((Engine, made), static s => s.Engine.HostRealmFor(s.made), default, _realm)
            : null;
    }

    /// <summary>Sets the prototype of <paramref name="target"/> (the [[SetPrototypeOf]] internal method); returns false when the object refuses. HTML 3.2.3 uses it to upgrade an element to its custom element class.</summary>
    /// <param name="target">The object.</param>
    /// <param name="prototype">The new prototype, or <see langword="null"/>.</param>
    public bool SetPrototypeOf(JsObject target, JsObject? prototype)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Run(() => target.SetPrototypeOf(prototype));
    }

    // ---- the global object and WindowProxy -----------------------------------------------------------------------

    /// <summary>
    /// The realm's [[GlobalThisValue]] (ECMA-262 9.3): the value of <c>globalThis</c>, of the top-level <c>this</c> and of <c>this</c> in a sloppy function called
    /// without a receiver. It is <see cref="Global"/> unless <see cref="SetGlobalThisValue"/> installed a window proxy.
    /// </summary>
    public JsObject GlobalThisValue => _realm.GlobalThis;

    /// <summary>
    /// Makes <paramref name="value"/> the realm's [[GlobalThisValue]] and the value of the <c>globalThis</c> property (if that still holds the old value).
    /// Name resolution still finds bindings on <see cref="Global"/>; only what script can observe as "the global" changes.
    /// </summary>
    /// <param name="value">A window proxy from <see cref="NewWindowProxy"/>, or any object.</param>
    public void SetGlobalThisValue(JsObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        JsObject old = _realm.GlobalThis;
        _realm.GlobalThis = value;
        if (_realm.Global.GetOwnProperty("globalThis", out PropertyDescriptor d) && !d.IsAccessor && d.Value.Ref == old)
        {
            _realm.Global.DefineDirect("globalThis", JsValue.FromObject(value), PropFlags.Hidden);
        }
    }

    /// <summary>
    /// Creates a WindowProxy (HTML 7.2.2): an exotic object that forwards all its internal methods to <paramref name="window"/> (same-origin behavior),
    /// and whose target can be swapped with <see cref="SetWindowProxyTarget"/> so a navigation keeps the proxy's identity. Brand checks of
    /// operations see through it, so <c>window.alert()</c> and <c>alert.call(window)</c> work on the proxy. Not charged beyond a small fixed size.
    /// </summary>
    /// <param name="window">The Window (a platform object of a [Global] interface) the proxy stands for.</param>
    public JsObject NewWindowProxy(JsObject window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Engine.ChargeAllocation(96);
        return new JsWindowProxy(window);
    }

    /// <summary>Points a window proxy at another Window: the proxy keeps its identity, its properties become the new Window's (HTML 7.2.2.1 "set the window of a WindowProxy").</summary>
    /// <param name="proxy">An object made by <see cref="NewWindowProxy"/>.</param>
    /// <param name="window">The new Window, usually the global object of a realm created for the navigation.</param>
    /// <exception cref="ArgumentException"><paramref name="proxy"/> is not a window proxy.</exception>
    public static void SetWindowProxyTarget(JsObject proxy, JsObject window)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        ArgumentNullException.ThrowIfNull(window);
        if (proxy is not JsWindowProxy wp)
        {
            throw Faults.Usage(new ArgumentException("The object is not a window proxy.", nameof(proxy)));
        }

        wp.Window = window;
        wp.Indexed = null;
    }

    /// <summary>
    /// Gives a window proxy its array index properties, the child windows of HTML 7.2.3: an index reads as what <paramref name="element"/>
    /// returns for it, as a property that is enumerable and configurable but not writable, and cannot be set, defined or deleted. Past the
    /// last child there is no own property, whatever the Window has under that name, and a read goes on up the prototype chain. They belong
    /// to the Window the proxy stands for: <see cref="SetWindowProxyTarget"/> drops them.
    /// </summary>
    /// <param name="proxy">An object made by <see cref="NewWindowProxy"/>.</param>
    /// <param name="element">
    /// A function called with an index and a boolean that returns the child at the index, or <c>undefined</c> when the index is not below the
    /// number of children (every index below it must return a value). When the boolean is true only the presence is asked (<c>in</c>,
    /// <c>hasOwnProperty</c>, listing keys, <c>delete</c>): any value but <c>undefined</c> will do and the function should make nothing.
    /// Listing the proxy's keys calls it once per child and once more. Error explanations and other looks that run no host code skip the
    /// indexes. Null takes the properties away.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="proxy"/> is not a window proxy, or <paramref name="element"/> is not a function.</exception>
    public static void SetWindowProxyIndexedProperties(JsObject proxy, JsObject? element)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (proxy is not JsWindowProxy wp)
        {
            throw Faults.Usage(new ArgumentException("The object is not a window proxy.", nameof(proxy)));
        }

        if (element is { IsCallable: false })
        {
            throw Faults.Usage(new ArgumentException("The object is not a function.", nameof(element)));
        }

        wp.Indexed = element;
    }

    /// <summary>
    /// Asks to hear of each [[Get]] and [[Set]] made through a window proxy, before it is done: HTML's cross-origin opener policy reporting
    /// watches the accesses of one window to another. Accesses through the global object itself and by bare name are not heard of,
    /// nor are those a guard (<see cref="GuardWindowProxy"/>) turns away.
    /// </summary>
    /// <param name="proxy">An object made by <see cref="NewWindowProxy"/>.</param>
    /// <param name="observer">
    /// Called with the property key, a string or a symbol, on the thread that runs the script; null to stop. It may read state (the call
    /// stack, say) and must not change what script can observe. What it throws is thrown to the accessing script, a .NET exception as an
    /// <c>Error</c>; an <see cref="OutOfMemoryException"/> or <see cref="InsufficientExecutionStackException"/> ends the run with a
    /// <see cref="JsLimitException"/>, which script cannot catch. Accesses it makes through the same proxy are not told of.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="proxy"/> is not a window proxy.</exception>
    public static void ObserveWindowProxy(JsObject proxy, Action<JsValue>? observer)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (proxy is not JsWindowProxy wp)
        {
            throw Faults.Usage(new ArgumentException("The object is not a window proxy.", nameof(proxy)));
        }

        wp.Observer = observer;
    }

    /// <summary>
    /// Restricts what code of other realms reaches through a window proxy (HTML 7.2.3, cross-origin objects): a host whose documents of
    /// different origin-domains share an engine sets this, as <c>document.domain</c> requires. Each internal method of the proxy, and each
    /// brand check of an operation or accessor called on it, first asks <paramref name="standIn"/> about the current realm (ECMA-262 9.3):
    /// null lets it through to the window, any other object receives it in the window's place. So a realm turned away sees the same proxy,
    /// with the stand-in's properties, prototype and refusals. Code of the window's own realm is not asked about. Nothing is remembered:
    /// the answer may change from one access to the next. A location object is restricted the same way, through a proxy made with
    /// <see cref="NewWindowProxy"/> over it.
    /// </summary>
    /// <remarks>
    /// Only the proxy is restricted. The window itself, and every other object of its realm, must not reach a realm that is turned away.
    /// The host's own reads count as code of the realm that ran last, so a host should read the target rather than the proxy.
    /// An engine that is being recorded cannot be replayed once a guard is set.
    /// </remarks>
    /// <param name="proxy">An object made by <see cref="NewWindowProxy"/>.</param>
    /// <param name="standIn">
    /// Called on the thread that runs the script, with the current realm; null to lift the restriction. It should return the same object
    /// for the same realm, and must not read through <paramref name="proxy"/>. What it throws is thrown to the accessing script, a .NET
    /// exception as an <c>Error</c>; nothing of the window is reached then. To refuse with an error of the realm's own, such as a
    /// <c>SecurityError</c> <c>DOMException</c>, throw a <see cref="JsException"/> that holds it.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="proxy"/> is not a window proxy.</exception>
    public void GuardWindowProxy(JsObject proxy, Func<JsRealm, JsObject?>? standIn)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (proxy is not JsWindowProxy wp)
        {
            throw Faults.Usage(new ArgumentException("The object is not a window proxy.", nameof(proxy)));
        }

        if (standIn is not null)
        {
            Engine.NoteNotReplayable("a window proxy was guarded");
        }

        wp.Guard = standIn;
    }

    /// <summary>The Window a window proxy currently stands for, or <see langword="null"/> when <paramref name="proxy"/> is not a window proxy.</summary>
    /// <param name="proxy">Any object.</param>
    public static JsObject? GetWindowProxyTarget(JsObject proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return (proxy as JsWindowProxy)?.Window;
    }
}
