using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

// Making these functions is not observable: they are billed where the attribute is defined and nothing is logged, so it does not
// matter when, or in which of a recording and its replay, something first asks for them.

/// <summary>One attribute of <see cref="JsInterface.Attribute"/>.</summary>
internal sealed class LazyAttribute(JsInterface owner, string name, JsPlatformGetter getter, JsPlatformSetter? setter, JsExtendedAttributes flags)
    : LazyAccessor
{
    // Kept: an unforgeable attribute is one property in the slots of many instances, which share the functions.
    private AccessorPair? _made;

    internal override AccessorPair Make(int index) => _made ??= owner.MakeAttribute(name, getter, setter, flags);
}

/// <summary>The attributes of one <see cref="JsInterface.Attributes"/> call; a slot holds this and the index of its name.</summary>
internal sealed class LazyAttributeList(
    JsInterface owner, IReadOnlyList<string> names, Func<int, (JsPlatformGetter Getter, JsPlatformSetter? Setter)> factory, JsExtendedAttributes flags)
    : LazyAccessor
{
    private Dictionary<int, AccessorPair>? _made;
    private HashSet<int>? _making;

    internal override AccessorPair Make(int index)
    {
        if (_made is not null && _made.TryGetValue(index, out AccessorPair? pair))
        {
            return pair;
        }

        string name = names[index];
        if (!(_making ??= []).Add(index))
        {
            throw Errors.Type("Cannot read property '" + name + "' while its functions are being made");
        }

        try
        {
            (JsPlatformGetter getter, JsPlatformSetter? setter) = owner.Realm.Engine.CreateAttribute(owner, factory, index, name);
            pair = owner.MakeAttribute(name, getter, setter, flags);
            (_made ??= []).Add(index, pair);
            return pair;
        }
        finally
        {
            _making.Remove(index);
        }
    }
}

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Runs the host's factory for one attribute. Like the delegate of a deferred value it is part of the host's world: nothing it
    /// does is logged or billed, and a replay runs it again.
    /// </summary>
    internal (JsPlatformGetter Getter, JsPlatformSetter? Setter) CreateAttribute(
        JsInterface owner, Func<int, (JsPlatformGetter Getter, JsPlatformSetter? Setter)> factory, int index, string name)
    {
        Agent agent = _agent;
        Agent? previous = Agent.Enter(agent);
        Realm saved = agent.Realm;
        agent.Realm = owner.Realm.Inner;
        try
        {
            if (!agent.HasHostRoom())
            {
                throw agent.StackRanOutBeforeHostCode();
            }

            string member = owner.Name + "." + name;
            Recorder rec = _recorder;
            (long, long?) billing = agent.SuspendAllocationBilling();
            rec.Suspended++;
            rec.Rebuilding++;
            bool notRerun = rec.HostFnNotRerun;
            rec.HostFnNotRerun = false;
            ExceptionDispatchInfo held;
            try
            {
                (JsPlatformGetter Getter, JsPlatformSetter? Setter) made = factory(index);
                if (made.Getter is not null)
                {
                    return made;
                }

                held = Unwind.Hold(HostErrors.FromException(new InvalidOperationException("The factory gave no getter."), member));
            }
            catch (Exception e) when (e is JsException or JsLimitException or JsInternalException or OperationCanceledException or ReplayDivergedException)
            {
                held = Unwind.Hold(e);
            }
            catch (Exception e)
            {
                held = Unwind.Hold(HostErrors.FromException(e, member));
            }
            finally
            {
                rec.HostFnNotRerun = notRerun;
                rec.Rebuilding--;
                rec.Suspended--;
                agent.ResumeAllocationBilling(billing);
            }

            held.Throw();
            return default;
        }
        finally
        {
            agent.Realm = saved;
            Agent.Leave(previous);
        }
    }
}
