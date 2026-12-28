using System;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A WindowProxy exotic object (HTML 7.2.2): the object script sees as <c>window</c>, <c>self</c> and the top-level <c>this</c>. It forwards every
/// internal method to the Window it currently stands for, so a navigation can swap the Window (and its realm) while the proxy's identity stays.
/// Same-origin behavior only: there is no cross-origin restriction layer.
/// </summary>
internal sealed class JsWindowProxy : JsObject
{
    internal JsObject Window;

    // Told of each [[Get]] and [[Set]] before it is done; null, as nearly always, when no host asked.
    internal Action<JsValue>? Observer;
    private bool _observing;

    internal JsWindowProxy(JsObject window)
        : base((JsObject?)null)
    {
        Window = window;
        OverridesGet = true;
        OverridesSet = true;
        NoteMayDefer();
    }

    internal override bool IsPlainStorage => false;

    internal override string ClassName => Window.ClassName;

    // HTML 7.2.2.2: [[SetPrototypeOf]] is SetImmutablePrototype.
    internal override bool ImmutablePrototype => true;

    internal override JsObject? GetPrototypeOf()
    {
        // A walk up a prototype chain that comes round through here must still meet the limits.
        JsLegacyHostObject.Step(Agent.CurrentOrNull);
        return Window.GetPrototypeOf();
    }

    internal override bool IsExtensibleOp() => true;

    // HTML 7.2.2.4: [[PreventExtensions]] returns false.
    internal override bool PreventExtensions() => false;

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc) => Window.GetOwnProperty(key, out desc);

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc) => Window.DefineOwnProperty(key, desc);

    // A Window's prototype chain can lead to another proxy, so what walks it counts a level of nesting.
    internal override bool HasProperty(PropertyKey key)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            return Window.HasProperty(key);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value) => Window.TryGetOwn(key, receiver, out value);

    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            Observe(key);
            return Window.Get(key, receiver);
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
            Observe(key);
            return Window.Set(key, value, receiver);
        }
        finally
        {
            agent?.Ascend();
        }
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

    internal override bool Delete(PropertyKey key) => Window.Delete(key);

    internal override void OwnKeys(List<PropertyKey> keys) => Window.OwnKeys(keys);
}
