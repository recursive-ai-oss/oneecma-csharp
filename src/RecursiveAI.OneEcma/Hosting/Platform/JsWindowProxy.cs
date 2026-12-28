using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A WindowProxy exotic object (HTML 7.2.2): the object script sees as <c>window</c>, <c>self</c> and the top-level <c>this</c>. It forwards every
/// internal method to the Window it currently stands for, so a navigation can swap the Window (and its realm) while the proxy's identity stays.
/// A host that restricts access sets <see cref="Guard"/>: code of a realm it turns away gets the object the host gives for that realm instead.
/// </summary>
internal sealed class JsWindowProxy : JsObject
{
    internal JsObject Window;

    // Told of each [[Get]] and [[Set]] before it is done; null, as nearly always, when no host asked.
    internal Action<JsValue>? Observer;
    private bool _observing;

    // Asked, for code of a realm other than the Window's, what that realm's code is to get: null for the Window itself, else the object
    // every internal method goes to. Null, as nearly always, when no host restricts access.
    internal Func<JsRealm, JsObject?>? Guard;
    private bool _guarding;

    internal JsWindowProxy(JsObject window)
        : base((JsObject?)null)
    {
        Window = window;
        OverridesGet = true;
        OverridesSet = true;
        NoteMayDefer();
    }

    // What the running code reaches through the proxy. Everything script can observe goes to this, never straight to Window.
    internal JsObject Here => Guard is null ? Window : AskGuard();

    internal override bool IsPlainStorage => false;

    internal override string ClassName => Window.ClassName;

    // HTML 7.2.2.2: [[SetPrototypeOf]] is SetImmutablePrototype.
    internal override bool ImmutablePrototype => true;

    internal override JsObject? GetPrototypeOf()
    {
        // A walk up a prototype chain that comes round through here must still meet the limits.
        JsLegacyHostObject.Step(Agent.CurrentOrNull);
        return Here.GetPrototypeOf();
    }

    internal override bool IsExtensibleOp() => true;

    // HTML 7.2.2.4: [[PreventExtensions]] returns false.
    internal override bool PreventExtensions() => false;

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc) => Here.GetOwnProperty(key, out desc);

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc) => Here.DefineOwnProperty(key, desc);

    // A Window's prototype chain can lead to another proxy, so what walks it counts a level of nesting.
    internal override bool HasProperty(PropertyKey key)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            return Here.HasProperty(key);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value) => Here.TryGetOwn(key, receiver, out value);

    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            return Heard(key).Get(key, receiver);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            return Heard(key).Set(key, value, receiver);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    // HTML 7.2.3.1 IsPlatformObjectSameOrigin, asked at each access because document.domain can change the answer at any time. The
    // Window's own code is not asked about. It fails closed: what the host throws reaches the script, and nothing of the Window does.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsObject AskGuard()
    {
        Func<JsRealm, JsObject?> guard = Guard!;
        if (Agent.CurrentOrNull is not { } agent || ReferenceEquals(agent.Realm.Global, Window))
        {
            return Window;
        }

        agent.Descend();
        bool nested = _guarding;
        _guarding = true;
        try
        {
            // A guard that reads through the proxy it guards would have no answer to give the inner read.
            return nested
                ? throw HostErrors.FromException(new InvalidOperationException("A window proxy guard read through the proxy it guards."), "window proxy guard")
                : guard(agent.Engine.HostRealmFor(agent.Realm)) ?? Window;
        }
        catch (InsufficientExecutionStackException)
        {
            throw agent.Limit(LimitKind.NativeDepth, "The stack ran out in a window proxy guard");
        }
        catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
        {
            throw HostErrors.FromException(e, "window proxy guard");
        }
        finally
        {
            _guarding = nested;
            agent.Ascend();
        }
    }

    // What the running code reaches, told to the observer only where that is the Window: a refused access is none the host hears of.
    private JsObject Heard(PropertyKey key)
    {
        JsObject here = Here;
        if (ReferenceEquals(here, Window))
        {
            Observe(key);
        }

        return here;
    }

    // The host's callback, inside the depth guard. What it reads through this proxy in turn is not told of again, and a .NET exception
    // of its own reaches the script as an Error rather than unwinding the interpreter. Running out of memory or of stack is no error of the
    // script's to catch: both end the run as limits.
    private void Observe(PropertyKey key)
    {
        if (Observer is not { } observer || _observing)
        {
            return;
        }

        _observing = true;
        try
        {
            observer(key.ToValue());
        }
        catch (InsufficientExecutionStackException) when (Agent.CurrentOrNull is { } running)
        {
            throw running.Limit(LimitKind.NativeDepth, "The stack ran out in a window proxy observer");
        }
        catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
        {
            throw HostErrors.FromException(e, "window proxy observer");
        }
        finally
        {
            _observing = false;
        }
    }

    internal override bool Delete(PropertyKey key) => Here.Delete(key);

    internal override void OwnKeys(List<PropertyKey> keys) => Here.OwnKeys(keys);
}
