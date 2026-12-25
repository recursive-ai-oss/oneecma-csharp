namespace RecursiveAI.OneEcma;

/// <summary>
/// A data property whose value is made when it is first needed (<see cref="JsRealm.DefineDeferredData(JsObject, JsValue, JsAttributes, Func{JsRealm, JsValue})"/>).
/// Until then its slot holds this, under the property's own attributes plus <see cref="PropFlags.Accessor"/>: every fast path and inline
/// cache already leaves an accessor to the slow code, so a property that is not deferred pays nothing. It is not an accessor to anything
/// that looks: <see cref="JsObject.PeekOwnProperty"/> describes it as the data property it is, and whatever needs the value makes it.
/// </summary>
internal sealed class DeferredProperty : AccessorPair
{
    private readonly JsRealm _realm;
    private readonly JsObject _target;
    private readonly PropertyKey _key;
    private readonly Func<JsRealm, JsValue> _create;
    private bool _making;

    internal DeferredProperty(JsRealm realm, JsObject target, PropertyKey key, Func<JsRealm, JsValue> create, int number)
        : base(null, null)
    {
        Number = number;
        _realm = realm;
        _target = target;
        _key = key;
        _create = create;
    }

    /// <summary>What the record log knows this definition by; 0 when a replay does not repeat it.</summary>
    internal int Number { get; }

    /// <summary>Makes the value and returns what a read of the property gives now.</summary>
    internal JsValue Read(JsValue receiver)
    {
        Make();
        return _target.TryGetOwn(_key, receiver, out JsValue v) ? v : default;
    }

    /// <summary>
    /// Runs the host's delegate and puts its value in the property. Afterwards the property no longer holds this, so whoever met it looks
    /// again. A property the delegate itself redefined or deleted stays as the delegate left it.
    /// </summary>
    internal void Make()
    {
        if (_making)
        {
            throw Errors.Type("Cannot read property '" + _key.ToString() + "' while its value is being made");
        }

        ScriptEngine engine = _realm.Engine;
        Agent agent = engine.AgentInternal;
        Agent? previous = Agent.Enter(agent);
        Realm saved = agent.Realm;
        agent.Realm = _realm.Inner;
        _making = true;
        try
        {
            // A derived value may need its parent, so this nests: it counts like any other recursion through host code.
            agent.Descend();
            try
            {
                if (!agent.HasHostRoom())
                {
                    throw agent.StackRanOutBeforeHostCode();
                }

                int mark = agent.DeferredJournal?.Count ?? -1;
                List<DeferredUndo> journal = agent.DeferredJournal ??= [];

                // .NET code that reaches the value while no script runs is not under a script's limits.
                bool unbilled = agent.Frame is null && agent.CurrentNative is null && mark < 0;
                (long, long?) billing = unbilled ? agent.SuspendAllocationBilling() : default;
                try
                {
                    engine.NoteDeferredMade(Number);
                    Install(engine.CreateDeferred(_realm, _create, _key), journal);
                }
                catch
                {
                    Undo(journal, Math.Max(mark, 0));
                    throw;
                }
                finally
                {
                    if (unbilled)
                    {
                        agent.ResumeAllocationBilling(billing);
                    }

                    if (mark < 0)
                    {
                        agent.DeferredJournal = null;
                    }
                }
            }
            finally
            {
                agent.Ascend();
            }
        }
        finally
        {
            _making = false;
            agent.Realm = saved;
            Agent.Leave(previous);
        }
    }

    private void Install(JsValue value, List<DeferredUndo> journal)
    {
        int slot = _target.Shape.Lookup(_key, out PropFlags flags);
        if (slot >= 0 && ReferenceEquals(_target.Slots[slot].Ref, this))
        {
            _target.ReplaceSlot(slot, flags & ~PropFlags.Accessor, value);
            journal.Add(new DeferredUndo(this, value, default, default));
        }
    }

    /// <summary>
    /// Takes back what a failed delegate, and whatever it caused to be made, left behind: the interfaces it defined, so they can be
    /// defined again, and the deferred values made for it, which may refer to those interfaces.
    /// </summary>
    private static void Undo(List<DeferredUndo> journal, int mark)
    {
        for (int i = journal.Count - 1; i >= mark; i--)
        {
            (DeferredProperty? property, JsValue value, JsRealm? realm, JsBrand? brand) = journal[i];
            if (property is null)
            {
                realm!.ForgetInterface(brand!);
                continue;
            }

            int slot = property._target.Shape.Lookup(property._key, out PropFlags flags);
            if (slot >= 0 && (flags & PropFlags.Accessor) == 0 && Ops.SameValue(property._target.Slots[slot], value))
            {
                property._target.ReplaceSlot(slot, flags | PropFlags.Accessor, new JsValue(property, 0));
            }
        }

        journal.RemoveRange(mark, journal.Count - mark);
    }
}

/// <summary>One thing to take back if a deferred value's delegate fails: a value made (<see cref="Property"/>) or an interface defined.</summary>
internal readonly record struct DeferredUndo(DeferredProperty? Property, JsValue Value, JsRealm? Realm, JsBrand? Brand);
