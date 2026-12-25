using System.Runtime.ExceptionServices;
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

        JsObject o = target is JsWindowProxy proxy ? proxy.Window : target;
        if (o is ProxyObject)
        {
            throw Faults.Usage(new ArgumentException("A proxy cannot hold a deferred property.", nameof(target)));
        }

        Engine.RequireHostMayDefine(this, o);
        if (IsBuilding)
        {
            DefineDeferredCore(o, key, attributes, create);
            return;
        }

        Run(() =>
        {
            using Agent.HostChangeScope change = Engine.AgentInternal.EnterHostChange();
            DefineDeferredCore(o, key, attributes, create);
            return default(JsValue);
        });
    }

    private void DefineDeferredCore(JsObject o, JsValue key, JsAttributes attributes, Func<JsRealm, JsValue> create)
    {
        PropertyKey k = Ops.ToPropertyKey(key);
        if (!o.IsPlainStorage && o is JsArray && (k.TryGetIndex(out _) || k.String == "length"))
        {
            throw Faults.Usage(new ArgumentException("An element or the length of an array cannot be deferred.", nameof(key)));
        }

        o.DefineDeferred(k, new DeferredProperty(this, o, k, create), ToFlags(attributes));
    }
}

public sealed partial class ScriptEngine
{
    /// <summary>The checks of a definition that is not logged: a replay has it only if it runs the code that made it.</summary>
    internal void RequireHostMayDefine(JsRealm realm, JsObject target)
    {
        ThrowIfCapturing();
        _agent.ThrowIfAsking();
        Recorder rec = _recorder;
        bool runsInReplay = _configuring || rec.Suspended > 0 || rec.LiveDepth > 0 || (rec.InHostFn && !rec.HostFnNotRerun) || realm.IsBuilding;
        if (!runsInReplay && !rec.Replaying && (Recorder.TryGetId(target, out _) || ReferenceEquals(target, realm.Inner.Global)))
        {
            NoteNotReplayable("a deferred property was defined where a replay does not define it again");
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
            rec.Suspended--;
        }

        held.Throw();
        return default;
    }
}
