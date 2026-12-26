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
                List<Action> journal = agent.DeferredJournal ??= [];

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
                    Undo(agent, journal, Math.Max(mark, 0));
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

    private void Install(JsValue value, List<Action> journal)
    {
        int slot = _target.Shape.Lookup(_key, out PropFlags flags);
        if (slot >= 0 && ReferenceEquals(_target.Slots[slot].Ref, this))
        {
            _target.ReplaceSlot(slot, flags & ~PropFlags.Accessor, value);
            journal.Add(() => TakeBack(value));
        }
    }

    private void TakeBack(JsValue value)
    {
        int slot = _target.Shape.Lookup(_key, out PropFlags flags);
        if (slot >= 0 && (flags & PropFlags.Accessor) == 0 && Ops.SameValue(_target.Slots[slot], value))
        {
            _target.ReplaceSlot(slot, flags | PropFlags.Accessor, new JsValue(this, 0));
        }
    }

    /// <summary>
    /// Takes back what a failed delegate, and whatever it caused to be made, left behind, newest first: the interfaces and namespaces it
    /// defined, so they can be defined again, the wrappers it had a realm remember, which may have those interfaces' prototypes, and the
    /// deferred values made for it.
    /// </summary>
    private static void Undo(Agent agent, List<Action> journal, int mark)
    {
        // Taking a step back is not a step to take back.
        agent.DeferredJournal = null;
        for (int i = journal.Count - 1; i >= mark; i--)
        {
            journal[i]();
        }

        journal.RemoveRange(mark, journal.Count - mark);
        agent.DeferredJournal = journal;
    }
}

/// <summary>
/// The deferred properties of one <see cref="JsRealm.DefineDeferredData(JsObject, IReadOnlyList{string}, JsAttributes, Func{JsRealm, int, JsValue})"/>
/// call: a slot holds this and the index of its name, so that a property nobody reads costs no object of its own. The first that needs
/// the value puts a <see cref="DeferredProperty"/> in the slot, and all else is as for a property defined singly.
/// </summary>
internal sealed class DeferredList(JsRealm realm, IReadOnlyList<string> names, Func<JsRealm, int, JsValue> create, int firstNumber)
    : AccessorPair(null, null)
{
    internal DeferredProperty Materialize(JsObject holder, int slot)
    {
        int index = holder.Slots[slot].Payload;
        PropertyKey key = Ops.ToPropertyKey(JsValue.FromString(names[index]));
        var property = new DeferredProperty(realm, holder, key, Creator(index), firstNumber == 0 ? 0 : firstNumber + index);
        holder.KeepDeferred(slot, property);
        return property;
    }

    // A method of its own, so that the closure is allocated only here.
    private Func<JsRealm, JsValue> Creator(int index) => r => create(r, index);
}
