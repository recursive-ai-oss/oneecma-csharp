using System;
using System.Collections.Generic;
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

    // The host's indexed properties of the Window the proxy stands for (its child windows): a function of the index, and of whether only the
    // presence is asked, that answers undefined past the last. Null when the host gave none; dropped with the Window.
    internal JsObject? Indexed;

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

    // Whether the key is an array index that the indexed properties answer for where the running code reaches the Window itself, and if so
    // what is there: undefined for none. What a guard gave instead answers for its own indexes.
    private bool TryGetIndexed(JsObject here, PropertyKey key, out JsValue value)
    {
        if (Indexed is { } element && ReferenceEquals(here, Window) && key.TryGetIndex(out uint index))
        {
            value = element.Call(default, [JsValue.FromNumber(index), JsValue.FromBoolean(false)]);
            return true;
        }

        value = default;
        return false;
    }

    // As TryGetIndexed, for a caller that asks only whether there is a child window at the index: the host makes nothing for it.
    private bool TryHasIndexed(JsObject here, PropertyKey key, out bool present)
    {
        if (Indexed is { } element && ReferenceEquals(here, Window) && key.TryGetIndex(out uint index))
        {
            present = HasChild(element, index);
            return true;
        }

        present = false;
        return false;
    }

    private static bool HasChild(JsObject element, uint index) =>
        !element.Call(default, [JsValue.FromNumber(index), JsValue.FromBoolean(true)]).IsUndefined;

    // [[GetOwnProperty]] that does not look at the value (see JsObject.PeekOwnProperty).
    internal bool Peek(PropertyKey key, out PropertyDescriptor desc)
    {
        JsObject here = Here;
        if (TryHasIndexed(here, key, out bool present))
        {
            desc = present ? PropertyDescriptor.Data(default, PropFlags.Enumerable | PropFlags.Configurable) : default;
            return present;
        }

        return here.PeekOwnProperty(key, out desc);
    }

    // Whether the key is one the host answers for, so that nothing that must not run host code reads it.
    internal bool IsHostIndex(PropertyKey key) => Indexed is not null && key.TryGetIndex(out _);

    // Whether the key is an array index that cannot be written, defined or changed here.
    private bool IsIndex(JsObject here, PropertyKey key) => Indexed is not null && ReferenceEquals(here, Window) && key.TryGetIndex(out _);

    // HTML 7.2.3.5: an array index is a child window or nothing, whatever the Window has under that name.
    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        JsObject here = Here;
        if (TryGetIndexed(here, key, out JsValue child))
        {
            desc = child.IsUndefined ? default : PropertyDescriptor.Data(child, PropFlags.Enumerable | PropFlags.Configurable);
            return !child.IsUndefined;
        }

        return here.GetOwnProperty(key, out desc);
    }

    // HTML 7.2.3.6: an array index cannot be defined.
    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        JsObject here = Here;
        return !IsIndex(here, key) && here.DefineOwnProperty(key, desc);
    }

    // A Window's prototype chain can lead to another proxy, so what walks it counts a level of nesting.
    internal override bool HasProperty(PropertyKey key)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            JsObject here = Here;
            if (TryHasIndexed(here, key, out bool present))
            {
                return present || (here.GetPrototypeOf()?.HasProperty(key) ?? false);
            }

            return here.HasProperty(key);
        }
        finally
        {
            agent?.Ascend();
        }
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        JsObject here = Here;
        return TryGetIndexed(here, key, out value) ? !value.IsUndefined : here.TryGetOwn(key, receiver, out value);
    }

    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Descend();
        try
        {
            JsObject here = Heard(key);
            if (TryGetIndexed(here, key, out JsValue child))
            {
                // Past the last child the lookup goes on up the prototype chain, not to the Window's own properties.
                return !child.IsUndefined ? child : here.GetPrototypeOf()?.Get(key, receiver) ?? default;
            }

            return here.Get(key, receiver);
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
            // HTML 7.2.3.8: an array index cannot be set.
            JsObject here = Heard(key);
            return !IsIndex(here, key) && here.Set(key, value, receiver);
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

    // HTML 7.2.3.9: a child window's index cannot be deleted, and there is nothing to delete at any other index.
    internal override bool Delete(PropertyKey key)
    {
        JsObject here = Here;
        return TryHasIndexed(here, key, out bool present) ? !present : here.Delete(key);
    }

    // HTML 7.2.3.10: the indices of the child windows, then the Window's own keys.
    internal override void OwnKeys(List<PropertyKey> keys)
    {
        JsObject here = Here;
        if (Indexed is not { } element || !ReferenceEquals(here, Window))
        {
            here.OwnKeys(keys);
            return;
        }

        for (uint i = 0; i < uint.MaxValue && HasChild(element, i); i++)
        {
            Agent.CurrentOrNull?.Charge(1);
            keys.Add(new PropertyKey(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var own = new List<PropertyKey>();
        here.OwnKeys(own);
        foreach (PropertyKey key in own)
        {
            if (!key.TryGetIndex(out _))
            {
                keys.Add(key);
            }
        }
    }
}
