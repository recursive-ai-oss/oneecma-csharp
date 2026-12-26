using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

public sealed partial class JsRealm
{
    /// <summary>
    /// Defines a data property whose value <paramref name="create"/> makes when it is first needed: at the first read, or at
    /// <c>Object.getOwnPropertyDescriptor</c>. Until then the property is there with its attributes for <c>in</c>, <c>hasOwnProperty</c>,
    /// key listings (in the order of definition) and attribute changes, none of which make the value; a write or a <c>delete</c> before the
    /// first read means it is never made. The value is made once. If <paramref name="create"/> throws, the reader gets the error (a .NET
    /// exception as an <c>Error</c>, as from a host function), the interfaces defined during the attempt are forgotten, and the next read
    /// calls it again. Reading the property from inside its own <paramref name="create"/> is a <c>TypeError</c>.
    /// <para>The work counts against the limits of the script that caused it; when .NET code causes it and no script is running, what it
    /// allocates is not counted. <paramref name="create"/> is not recorded: a replay runs it again, so it must depend only on the realm, what
    /// <see cref="ScriptEngineOptions.Configure"/> builds and the recorded host interfaces. For the same reason call this where a replay
    /// calls it too (<c>Configure</c>, a <see cref="JsGlobalFactory"/>, another <paramref name="create"/>, a platform member or a function
    /// made with <c>runAgainInReplay</c>); elsewhere, on an object script can reach, it marks the record log not replayable.</para>
    /// </summary>
    /// <param name="target">The object. A window proxy stands for its current window.</param>
    /// <param name="name">The property name.</param>
    /// <param name="attributes">Attributes of the property.</param>
    /// <param name="create">Makes the value; it is given this realm.</param>
    /// <exception cref="JsException">The property exists and cannot be redefined, or the object is not extensible.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> is a proxy, or the property is an element or the length of an array.</exception>
    public void DefineDeferredData(JsObject target, string name, JsAttributes attributes, Func<JsRealm, JsValue> create)
    {
        ArgumentNullException.ThrowIfNull(name);
        DefineDeferredData(target, JsValue.FromString(name), attributes, create);
    }

    /// <summary>Defines a deferred data property by key (a string or symbol value); see <see cref="DefineDeferredData(JsObject, string, JsAttributes, Func{JsRealm, JsValue})"/>.</summary>
    /// <param name="target">The object.</param>
    /// <param name="key">A string or a symbol.</param>
    /// <param name="attributes">Attributes of the property.</param>
    /// <param name="create">Makes the value; it is given this realm.</param>
    /// <exception cref="JsException">The property exists and cannot be redefined, or the object is not extensible.</exception>
    /// <exception cref="ArgumentException">The key is not a string or symbol, the target is a proxy, or the property is an element or the length of an array.</exception>
    public void DefineDeferredData(JsObject target, JsValue key, JsAttributes attributes, Func<JsRealm, JsValue> create)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(create);
        if (!key.IsString && !key.IsSymbol)
        {
            throw Faults.Usage(new ArgumentException("A property key is a string or a symbol.", nameof(key)));
        }

        JsObject o = DeferralTarget(target);
        int number = Engine.NumberDeferredDefinition(this, o);
        if (IsBuilding)
        {
            DefineDeferredCore(o, key, attributes, create, number);
            return;
        }

        Run(() =>
        {
            using Agent.HostChangeScope change = Engine.AgentInternal.EnterHostChange();
            DefineDeferredCore(o, key, attributes, create, number);
            return default(JsValue);
        });
    }

    /// <summary>
    /// Defines many deferred data properties at once, observably the same as calling
    /// <see cref="DefineDeferredData(JsObject, string, JsAttributes, Func{JsRealm, JsValue})"/> for each name in order, with a delegate that
    /// calls <paramref name="create"/> with the name's index: order, attributes, when values are made, limits and replays are as described
    /// there. A property whose value is not needed costs the realm no object of its own, and one list and one delegate can serve every realm.
    /// </summary>
    /// <param name="target">The object. A window proxy stands for its current window.</param>
    /// <param name="names">The property names. The list is kept and must not change.</param>
    /// <param name="attributes">Attributes of all of the properties.</param>
    /// <param name="create">Makes the value of the property named by <c>names[index]</c>; it is given this realm and the index.</param>
    /// <exception cref="JsException">A property exists and cannot be redefined, or the object is not extensible; those before it stay defined.</exception>
    /// <exception cref="ArgumentException">A name is null, <paramref name="target"/> is a proxy, or a property is an element or the length of an array.</exception>
    public void DefineDeferredData(JsObject target, IReadOnlyList<string> names, JsAttributes attributes, Func<JsRealm, int, JsValue> create)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(create);
        JsObject o = DeferralTarget(target);
        int count = names.Count;
        for (int i = 0; i < count; i++)
        {
            if (names[i] is not { } name)
            {
                throw Faults.Usage(new ArgumentException("A name is null.", nameof(names)));
            }

            if (o is JsArray)
            {
                RequireNoElement(o, Ops.ToPropertyKey(JsValue.FromString(name)), nameof(names));
            }
        }

        int first = 0;
        for (int i = 0; i < count; i++)
        {
            int number = Engine.NumberDeferredDefinition(this, o);
            first = i == 0 ? number : first;
        }

        if (count == 0)
        {
            return;
        }

        var list = new DeferredList(this, names, create, first);
        if (IsBuilding)
        {
            DefineDeferredList(o, names, count, attributes, list);
            return;
        }

        Run(() =>
        {
            using Agent.HostChangeScope change = Engine.AgentInternal.EnterHostChange();
            DefineDeferredList(o, names, count, attributes, list);
            return default(JsValue);
        });
    }

    private void DefineDeferredList(JsObject o, IReadOnlyList<string> names, int count, JsAttributes attributes, DeferredList list)
    {
        PropFlags flags = ToFlags(attributes);
        for (int i = 0; i < count; i++)
        {
            PropertyKey key = Ops.ToPropertyKey(JsValue.FromString(names[i]));
            o.DefineDeferred(key, new JsValue(list, i), flags);

            // A replay looks definitions up by number, so it makes each property's own object at once.
            if (Engine.ReplaysDeferred)
            {
                Engine.RememberForReplay(list.Materialize(o, o.Shape.Lookup(key, out _)));
            }
        }
    }

    private static JsObject DeferralTarget(JsObject target)
    {
        JsObject o = target is JsWindowProxy proxy ? proxy.Window : target;
        return o is ProxyObject ? throw Faults.Usage(new ArgumentException("A proxy cannot hold a deferred property.", nameof(target))) : o;
    }

    private static void RequireNoElement(JsObject o, PropertyKey k, string parameter)
    {
        if (!o.IsPlainStorage && o is JsArray && (k.TryGetIndex(out _) || k.String == "length"))
        {
            throw Faults.Usage(new ArgumentException("An element or the length of an array cannot be deferred.", parameter));
        }
    }

    private void DefineDeferredCore(JsObject o, JsValue key, JsAttributes attributes, Func<JsRealm, JsValue> create, int number)
    {
        PropertyKey k = Ops.ToPropertyKey(key);
        RequireNoElement(o, k, nameof(key));
        var property = new DeferredProperty(this, o, k, create, number);
        o.DefineDeferred(k, new JsValue(property, 0), ToFlags(attributes));
        Engine.RememberForReplay(property);
    }
}

public sealed partial class ScriptEngine
{
    // Definitions are not logged, so a replay knows one only by the order in which the code it runs again makes them.
    private int _deferredDefinitions;
    private Dictionary<int, DeferredProperty>? _deferredForReplay;

    /// <summary>
    /// The checks of a definition, and the number the record log knows it by: the same in the recording and in a replay for a definition
    /// a replay makes again, and 0 for one it does not.
    /// </summary>
    internal int NumberDeferredDefinition(JsRealm realm, JsObject target)
    {
        ThrowIfCapturing();
        _agent.ThrowIfAsking();
        Recorder rec = _recorder;
        if (_configuring || rec.Rebuilding > 0 || (!rec.HostFnNotRerun && (rec.Replaying ? rec.LiveDepth > 0 : rec.InHostFn)))
        {
            return ++_deferredDefinitions;
        }

        if (!rec.Replaying && (Recorder.TryGetId(target, out _) || ReferenceEquals(target, realm.Inner.Global)))
        {
            NoteNotReplayable("a deferred property was defined where a replay does not define it again");
        }

        return 0;
    }

    /// <summary>Whether this engine replays a log, and so has to know every deferred property by its number.</summary>
    internal bool ReplaysDeferred => _recorder.Replaying;

    internal void RememberForReplay(DeferredProperty property)
    {
        if (_recorder.Replaying && property.Number > 0)
        {
            (_deferredForReplay ??= [])[property.Number] = property;
        }
    }

    /// <summary>
    /// Logs that a delegate is about to run, so that a replay runs it here too, also where what caused it was .NET code that the replay
    /// does not run. In a replay, consumes that event when the replay got here by itself.
    /// </summary>
    internal void NoteDeferredMade(int number)
    {
        Recorder rec = _recorder;
        if (_configuring || rec.Rebuilding > 0)
        {
            return;
        }

        if (rec.Replaying)
        {
            if (rec.Reader!.HasMore && rec.Reader.Peek == LogTag.DeferredMade)
            {
                rec.Reader.Tag();
                if ((int)rec.Reader.Varint() != number)
                {
                    rec.Divergence ??= "the replay made a deferred value where the recorded run made another";
                    throw new ReplayDivergedException(rec.Divergence);
                }
            }
        }
        else if (number == 0)
        {
            NoteNotReplayable("a deferred value was made whose definition a replay does not repeat");
        }
        else if (rec.Log.IsReplayable)
        {
            rec.Log.Tag(LogTag.DeferredMade);
            rec.Log.Varint((ulong)number);
        }
    }

    /// <summary>Runs the delegate of a <see cref="LogTag.DeferredMade"/> event that is next, for a replay that does not run its cause.</summary>
    internal void ReplayDeferredMade(LogReader reader)
    {
        if (_deferredForReplay is null || !_deferredForReplay.TryGetValue((int)reader.PeekVarintAfterTag(), out DeferredProperty? property))
        {
            throw _recorder.Diverged("a deferred property that is defined", LogTag.DeferredMade);
        }

        try
        {
            property.Make();
        }
        catch (JsException)
        {
            // It went to the .NET code that read the value.
        }
        catch (JsLimitException e) when (!TraceState.IsBudget(e) && reader.Peek is not (LogTag.CutState or LogTag.EntryEnd))
        {
            // The .NET code that read the value took it and went on. Where the call ends here instead, the limit ended the host
            // function too: it has to leave the replay, which would otherwise ask for a call that left no event.
        }
    }

    /// <summary>
    /// Runs the delegate of a deferred property. It is part of the host's world, like a global factory: nothing it does is logged, and
    /// a replay runs it again at the same place.
    /// </summary>
    internal JsValue CreateDeferred(JsRealm realm, Func<JsRealm, JsValue> create, PropertyKey key)
    {
        Recorder rec = _recorder;
        rec.Suspended++;
        rec.Rebuilding++;
        bool notRerun = rec.HostFnNotRerun;
        rec.HostFnNotRerun = false;
        ExceptionDispatchInfo held;
        try
        {
            return create(realm);
        }
        catch (Exception e) when (e is JsException or JsLimitException or JsInternalException or OperationCanceledException or ReplayDivergedException)
        {
            held = Unwind.Hold(e);
        }
        catch (Exception e)
        {
            held = Unwind.Hold(HostErrors.FromException(e, key.ToString() + " (deferred)"));
        }
        finally
        {
            rec.HostFnNotRerun = notRerun;
            rec.Rebuilding--;
            rec.Suspended--;
        }

        held.Throw();
        return default;
    }
}
