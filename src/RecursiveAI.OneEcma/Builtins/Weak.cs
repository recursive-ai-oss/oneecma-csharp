using System.Diagnostics.CodeAnalysis;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Weak-reference bookkeeping for one engine (ECMA-262 9.10, 26.1, 26.2).
/// A WeakRef or FinalizationRegistry target is held strongly until the host asks for a collection point
/// (<see cref="Collect"/>, reached from <c>$262.gc()</c> or a host call). From its first point on it is held weakly, and the
/// runtime's own collections reclaim it once nothing else refers to it. A script cannot see that happen by itself: a target is
/// declared dead at a collection point, or by the <c>deref()</c> that finds it gone, and both go through the host, so a
/// replaying host can force the same outcome at the same moment. What a script observes therefore depends on the .NET
/// collector only through what is recorded.
///
/// A blocking collection of the whole heap costs time in proportion to what is alive, so a host's point never makes one. It
/// does not force a collection of the young generations either: that promotes whatever is in flight before its time, and a
/// script that keeps dropping targets then spends more on collections than the earlier release saves. A host's point declares
/// what the runtime's collections have reclaimed by then, and asks for a background collection of the whole heap once enough
/// has been allocated to pay for one (see <see cref="RequestBackgroundCollectionIfDue"/>).
/// </summary>
internal sealed class WeakTracker
{
    /// <summary>A background collection is asked for once this much has been allocated since the last full collection ...</summary>
    private const long FullCollectionFloor = 256L << 20;

    /// <summary>... or this many times what the heap then held, if that is more.</summary>
    private const int FullCollectionRatio = 2;

    private long _nextId = 1;
    private long _derefs;

    // Allocation and heap size when a full collection was last seen or asked for, and how many the process had then made.
    private long _fullAt;
    private long _heapAtFull;
    private int _fullCount = -1;
    private readonly List<WeakReference<WeakRefObject>> _refs = [];
    private readonly List<WeakReference<FinalizationRegistryObject>> _registries = [];

    /// <summary>[[KeptAlive]] (9.10.1): objects a WeakRef created or dereferenced in the current synchronous run.</summary>
    private readonly List<object> _kept = [];

    internal long NewId() => _nextId++;

    /// <summary>True once any WeakRef or FinalizationRegistry target has been made. It never goes back, so it does not depend on the garbage collector.</summary>
    internal bool HasTargets => _nextId > 1;

    internal void Track(WeakRefObject r) => _refs.Add(new WeakReference<WeakRefObject>(r));

    internal void Track(FinalizationRegistryObject r) => _registries.Add(new WeakReference<FinalizationRegistryObject>(r));

    /// <summary>AddToKeptObjects (9.10.2).</summary>
    internal void AddToKept(object target)
    {
        foreach (object o in _kept)
        {
            if (ReferenceEquals(o, target))
            {
                return;
            }
        }

        _kept.Add(target);
    }

    /// <summary>ClearKeptObjects (9.10.3): the host calls this when a synchronous run of script ends.</summary>
    internal void ClearKept() => _kept.Clear();

    /// <summary>
    /// WeakRefDeref (26.1.4.1) without AddToKeptObjects: the target, or null when it is dead. A target found reclaimed between
    /// collection points dies here, and the host records at which <c>deref()</c> it did.
    /// </summary>
    internal object? Deref(Agent agent, WeakSlot slot)
    {
        long deref = ++_derefs;
        if (slot.IsDead)
        {
            return null;
        }

        if (agent.Host.ReplayWeakDeref(deref, slot.Id))
        {
            slot.Kill();
            return null;
        }

        if (slot.TryGet(out object? target))
        {
            return target;
        }

        slot.Kill();
        agent.Host.WeakTargetDerefCollected(deref, slot.Id);
        return null;
    }

    /// <summary>
    /// A host-defined collection point. Releases every target to the collector (or, when the host replays a
    /// recorded run, applies the recorded outcome), marks the dead ones, and queues cleanup jobs for registries
    /// that now hold dead cells.
    /// </summary>
    /// <param name="agent">The engine's agent.</param>
    /// <param name="everything">True when script asked (<c>$262.gc()</c>): every unreachable target dies now, however old, after a blocking collection.</param>
    internal void Collect(Agent agent, bool everything)
    {
        agent.HoldCodesWeakly();
        IReadOnlyList<long>? replay = agent.Host.ReplayWeakCollection();
        var live = new List<WeakRefObject>();
        foreach (WeakReference<WeakRefObject> w in _refs)
        {
            if (w.TryGetTarget(out WeakRefObject? o))
            {
                live.Add(o);
            }
        }

        var regs = new List<FinalizationRegistryObject>();
        foreach (WeakReference<FinalizationRegistryObject> w in _registries)
        {
            if (w.TryGetTarget(out FinalizationRegistryObject? o))
            {
                regs.Add(o);
            }
        }

        // A dead WeakRef has nothing left to find.
        _refs.RemoveAll(static w => !w.TryGetTarget(out WeakRefObject? o) || o.Slot.IsDead);
        _registries.RemoveAll(static w => !w.TryGetTarget(out _));

        var dead = new List<long>();
        if (replay is null)
        {
            // Targets in [[KeptAlive]] are released too: the kept list itself holds them for as long as it must.
            foreach (WeakRefObject o in live)
            {
                o.Slot.Release();
            }

            foreach (FinalizationRegistryObject reg in regs)
            {
                foreach (FinalizationCell c in reg.Cells)
                {
                    c.Slot.Release();
                }
            }

            if (everything)
            {
                CollectEverything();
            }

            bool weak = false;
            foreach (WeakRefObject o in live)
            {
                if (o.Slot.Reclaim())
                {
                    dead.Add(o.Slot.Id);
                }

                weak |= !o.Slot.IsDead;
            }

            foreach (FinalizationRegistryObject reg in regs)
            {
                foreach (FinalizationCell c in reg.Cells)
                {
                    if (c.Slot.Reclaim())
                    {
                        dead.Add(c.Slot.Id);
                    }

                    weak |= !c.Slot.IsDead;
                }
            }

            if (weak && !everything)
            {
                RequestBackgroundCollectionIfDue(agent.Host);
            }

            dead.Sort();
            agent.Host.WeakTargetsCollected(dead);
        }
        else
        {
            var ids = new HashSet<long>(replay);
            foreach (WeakRefObject o in live)
            {
                if (ids.Contains(o.Slot.Id))
                {
                    o.Slot.Kill();
                }
            }

            foreach (FinalizationRegistryObject reg in regs)
            {
                foreach (FinalizationCell c in reg.Cells)
                {
                    if (ids.Contains(c.Slot.Id))
                    {
                        c.Slot.Kill();
                    }
                }
            }
        }

        foreach (FinalizationRegistryObject reg in regs)
        {
            reg.ScheduleCleanup(agent);
        }
    }

    // One collection is enough: a weak reference that does not track resurrection is cleared by the collection that finds
    // its target unreachable, so there are no finalizers to wait for.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectEverything() => GC.Collect(GC.MaxGeneration);

    /// <summary>
    /// Old targets are reclaimed only by a collection of the whole heap. The runtime makes them on its own as a heap grows;
    /// for one that does not, this asks the host for one (by default a background collection) once the process
    /// has allocated enough since the last full one. A later point declares what it found. A process without concurrent
    /// collection is left to the runtime, since the request would block.
    /// </summary>
    private void RequestBackgroundCollectionIfDue(IJsHost host)
    {
        int count = GC.CollectionCount(GC.MaxGeneration);
        long allocated = GC.GetTotalAllocatedBytes();
        if (count == _fullCount)
        {
            if (allocated - _fullAt < Math.Max(FullCollectionFloor, FullCollectionRatio * _heapAtFull))
            {
                return;
            }

            if (GCSettings.LatencyMode != GCLatencyMode.Batch)
            {
                host.CollectForWeakReferences();
            }
        }

        _fullCount = GC.CollectionCount(GC.MaxGeneration);
        _fullAt = allocated;
        _heapAtFull = GC.GetTotalMemory(false);
    }
}

/// <summary>A target held strongly (until its first collection point), weakly (from then on), or dead.</summary>
internal sealed class WeakSlot
{
    private object? _strong;
    private WeakReference<object>? _weak;

    internal WeakSlot(long id, object target)
    {
        Id = id;
        _strong = target;
    }

    internal long Id { get; }

    internal bool IsDead { get; private set; }

    /// <summary>The target; false once it has died or the collector has reclaimed it.</summary>
    internal bool TryGet([NotNullWhen(true)] out object? target)
    {
        target = _strong;
        return target is not null || (_weak is not null && _weak.TryGetTarget(out target));
    }

    /// <summary>Holds the target weakly from here on.</summary>
    internal void Release()
    {
        if (_strong is null)
        {
            return;
        }

        _weak = new WeakReference<object>(_strong);
        _strong = null;
    }

    /// <summary>At a collection point: true when the collector has reclaimed the target, which is then dead.</summary>
    internal bool Reclaim()
    {
        if (_weak is null || _weak.TryGetTarget(out _))
        {
            return false;
        }

        Kill();
        return true;
    }

    internal void Kill()
    {
        IsDead = true;
        _strong = null;
        _weak = null;
    }
}

/// <summary>[[WeakRefTarget]] holder (26.1).</summary>
internal sealed class WeakRefObject : JsObject
{
    internal readonly WeakSlot Slot;

    internal WeakRefObject(JsObject? proto, WeakSlot slot)
        : base(proto)
    {
        Slot = slot;
    }

    internal override string ClassName => "WeakRef";
}

/// <summary>A FinalizationRegistry cell (26.2): target, held value and unregister token.</summary>
internal sealed class FinalizationCell
{
    internal WeakSlot Slot = null!;
    internal JsValue HeldValue;

    /// <summary>The unregister token is only ever held weakly.</summary>
    internal WeakReference<object>? Token;

    /// <summary>The host's job context when the cell was registered.</summary>
    internal object? Context;
}

internal sealed class FinalizationRegistryObject : JsObject
{
    internal readonly JsObject Callback;
    internal readonly List<FinalizationCell> Cells = [];
    private bool _cleanupQueued;

    internal FinalizationRegistryObject(JsObject? proto, JsObject callback)
        : base(proto)
    {
        Callback = callback;
    }

    internal override string ClassName => "FinalizationRegistry";

    /// <summary>
    /// HostEnqueueFinalizationRegistryCleanupJob (9.13) plus CleanupFinalizationRegistry (26.2.4.1): one job per registry
    /// with dead cells, on the engine's job queue so its order is part of the recorded job order.
    /// </summary>
    internal void ScheduleCleanup(Agent agent)
    {
        if (_cleanupQueued || !Cells.Exists(static c => c.Slot.IsDead))
        {
            return;
        }

        _cleanupQueued = true;
        Realm? realm = ScriptEngine.RealmOfCallee(JsValue.FromObject(Callback));
        agent.EnqueueCaptured(() =>
        {
            // Queued before the realm was released, and kept in the queue with its promise jobs.
            if (realm?.IsReleased != true)
            {
                RunCleanup(agent);
            }
        }, realm, cleanup: true);
    }

    private void RunCleanup(Agent agent)
    {
        _cleanupQueued = false;
        try
        {
            while (true)
            {
                int i = Cells.FindIndex(static c => c.Slot.IsDead);
                if (i < 0)
                {
                    return;
                }

                FinalizationCell cell = Cells[i];
                Cells.RemoveAt(i);
                agent.Tick();

                // One job can clean cells registered by different parties: each callback runs under its own cell's context.
                using Agent.JobContextScope context = agent.EnterJobContext(cell.Context);
                Callback.Call(default, [cell.HeldValue]);
            }
        }
        finally
        {
            // A throwing callback leaves the remaining dead cells for a later job.
            ScheduleCleanup(agent);
        }
    }
}

internal static partial class Builtins
{
    /// <summary>CanBeHeldWeakly (9.12): objects and symbols that are not in the global registry.</summary>
    internal static bool CanBeHeldWeakly(JsValue v) => v.Ref is JsObject || (v.Ref is JsSymbol s && s.RegistryKey is null);

    // A WeakSet entry has no value, so its table's entries cannot chain (see WeakMapTable).
    private sealed class WeakValue;

    private sealed class JsWeakMap : JsObject
    {
        internal readonly WeakMapTable Table;

        internal JsWeakMap(JsObject? proto, WeakMapRegistry? registry)
            : base(proto)
        {
            Table = new(registry);
        }

        internal override string ClassName => "WeakMap";
    }

    private sealed class JsWeakSet : JsObject
    {
        internal readonly WeakKeyTable<WeakValue> Table = new();

        internal JsWeakSet(JsObject? proto)
            : base(proto)
        {
        }

        internal override string ClassName => "WeakSet";
    }

    private static void SetupWeak(Realm r)
    {
        SetupWeakMap(r);
        SetupWeakSet(r);
        SetupWeakRef(r);
        SetupFinalizationRegistry(r);
    }

    private static void SetupWeakMap(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%WeakMap.prototype%"] = proto;
        r.Ctor("WeakMap", 0, (t, a, nt) =>
            ConstructCollection("WeakMap", nt, A(a, 0), static x => x.Intrinsics["%WeakMap.prototype%"], p => new JsWeakMap(p, r.WeakMaps), "set", true), proto);
        JsWeakMap This(JsValue t, string m) => t.Ref as JsWeakMap ?? throw Incompat(m, t);
        r.Method(proto, "delete", 1, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.delete");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                return Ops.Bool(false);
            }

            m.AskBeforeChange(JsMutationKind.DeleteEntry, A(a, 0));
            return Ops.Bool(m.Table.Remove(A(a, 0).Ref!));
        });
        r.Method(proto, "get", 1, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.get");
            return CanBeHeldWeakly(A(a, 0)) && m.Table.TryGetValue(A(a, 0).Ref!, out JsValue v) ? v : default;
        }, KnownBuiltin.WeakMapGet);
        r.Method(proto, "set", 2, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.set");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw Errors.Type("Invalid value used as weak map key");
            }

            m.AskBeforeChange(JsMutationKind.AddEntry, A(a, 0));
            m.Table.Set(A(a, 0).Ref!, A(a, 1));
            return t;
        }, KnownBuiltin.WeakMapSet);
        r.Method(proto, "has", 1, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.has");
            return Ops.Bool(CanBeHeldWeakly(A(a, 0)) && m.Table.TryGetValue(A(a, 0).Ref!, out _));
        }, KnownBuiltin.WeakMapHas);

        // 24.3.3.4 / 24.3.3.5 (ES2026 upsert)
        r.Method(proto, "getOrInsert", 2, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.getOrInsert");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw Errors.Type("Invalid value used as weak map key");
            }

            if (m.Table.TryGetValue(A(a, 0).Ref!, out JsValue v))
            {
                return v;
            }

            m.AskBeforeChange(JsMutationKind.AddEntry, A(a, 0));
            m.Table.Set(A(a, 0).Ref!, A(a, 1));
            return A(a, 1);
        });
        r.Method(proto, "getOrInsertComputed", 2, (t, a, nt) =>
        {
            JsWeakMap m = This(t, "WeakMap.prototype.getOrInsertComputed");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw Errors.Type("Invalid value used as weak map key");
            }

            if (!Ops.IsCallable(A(a, 1)))
            {
                throw Errors.Type(ValueText(A(a, 1)) + " is not a function");
            }

            if (m.Table.TryGetValue(A(a, 0).Ref!, out JsValue v))
            {
                return v;
            }

            JsValue value = Ops.Call(A(a, 1), default, [A(a, 0)]);
            m.AskBeforeChange(JsMutationKind.AddEntry, A(a, 0));
            m.Table.Set(A(a, 0).Ref!, value);
            return value;
        });
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("WeakMap"), PropFlags.Configurable);
    }

    private static void SetupWeakSet(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%WeakSet.prototype%"] = proto;
        r.Ctor("WeakSet", 0, (t, a, nt) =>
            ConstructCollection("WeakSet", nt, A(a, 0), static x => x.Intrinsics["%WeakSet.prototype%"], p => new JsWeakSet(p), "add", false), proto);
        JsWeakSet This(JsValue t, string m) => t.Ref as JsWeakSet ?? throw Incompat(m, t);
        var present = new WeakValue();
        r.Method(proto, "delete", 1, (t, a, nt) =>
        {
            JsWeakSet s = This(t, "WeakSet.prototype.delete");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                return Ops.Bool(false);
            }

            s.AskBeforeChange(JsMutationKind.DeleteEntry, A(a, 0));
            return Ops.Bool(s.Table.Remove(A(a, 0).Ref!));
        });
        r.Method(proto, "has", 1, (t, a, nt) =>
        {
            JsWeakSet s = This(t, "WeakSet.prototype.has");
            return Ops.Bool(CanBeHeldWeakly(A(a, 0)) && s.Table.TryGetValue(A(a, 0).Ref!, out _));
        });
        r.Method(proto, "add", 1, (t, a, nt) =>
        {
            JsWeakSet s = This(t, "WeakSet.prototype.add");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw Errors.Type("Invalid value used in weak set");
            }

            s.AskBeforeChange(JsMutationKind.AddEntry, A(a, 0));
            s.Table.AddOrUpdate(A(a, 0).Ref!, present);
            return t;
        });
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("WeakSet"), PropFlags.Configurable);
    }

    private static void SetupWeakRef(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%WeakRef.prototype%"] = proto;
        r.Ctor("WeakRef", 1, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor WeakRef requires 'new'");
            }

            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw Errors.Type("WeakRef: invalid target");
            }

            WeakTracker w = r.Agent.Weak;
            JsObject p = Ops.GetPrototypeFromConstructor(nt, x => x.Intrinsics["%WeakRef.prototype%"]);
            r.Agent.Alloc(160); // the WeakRef object, its slot and the tracker entry
            var wr = new WeakRefObject(p, new WeakSlot(w.NewId(), A(a, 0).Ref!));
            w.Track(wr);
            w.AddToKept(A(a, 0).Ref!);
            return JsValue.FromObject(wr);
        }, proto);
        r.Method(proto, "deref", 0, (t, a, nt) =>
        {
            if (t.Ref is not WeakRefObject wr)
            {
                throw Incompat("WeakRef.prototype.deref", t);
            }

            // 26.1.3.2 WeakRefDeref: a successful deref keeps the target alive until the current run ends.
            object? target = r.Agent.Weak.Deref(r.Agent, wr.Slot);
            if (target is null)
            {
                return default;
            }

            r.Agent.Weak.AddToKept(target);
            return target is JsObject o ? JsValue.FromObject(o) : JsValue.FromSymbol((JsSymbol)target);
        });
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("WeakRef"), PropFlags.Configurable);
    }

    private static void SetupFinalizationRegistry(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%FinalizationRegistry.prototype%"] = proto;
        r.Ctor("FinalizationRegistry", 1, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor FinalizationRegistry requires 'new'");
            }

            if (A(a, 0).Ref is not JsObject { IsCallable: true } cb)
            {
                throw Errors.Type("FinalizationRegistry: cleanup must be callable");
            }

            JsObject p = Ops.GetPrototypeFromConstructor(nt, x => x.Intrinsics["%FinalizationRegistry.prototype%"]);
            r.Agent.Alloc(160); // the registry, its cell list and the tracker entry
            var reg = new FinalizationRegistryObject(p, cb);
            r.Agent.Weak.Track(reg);
            return JsValue.FromObject(reg);
        }, proto);
        FinalizationRegistryObject This(JsValue t, string m) => t.Ref as FinalizationRegistryObject ?? throw Incompat(m, t);

        r.Method(proto, "register", 2, (t, a, nt) =>
        {
            FinalizationRegistryObject reg = This(t, "FinalizationRegistry.prototype.register");
            JsValue target = A(a, 0), held = A(a, 1), token = A(a, 2);
            if (!CanBeHeldWeakly(target))
            {
                throw Errors.Type("FinalizationRegistry.prototype.register: invalid target");
            }

            if (Ops.SameValue(target, held))
            {
                throw Errors.Type("FinalizationRegistry.prototype.register: target and holdings must not be same");
            }

            if (!CanBeHeldWeakly(token) && !token.IsUndefined)
            {
                throw Errors.Type("Invalid unregisterToken ('" + ValueText(token) + "')");
            }

            reg.AskBeforeChange(JsMutationKind.AddEntry, target);
            WeakTracker w = r.Agent.Weak;
            Agent.Current.Alloc(96);
            object? context = Agent.Current.CaptureJobContext();
            reg.Cells.Add(new FinalizationCell
            {
                Context = context,
                Slot = new WeakSlot(w.NewId(), target.Ref!),
                HeldValue = held,
                Token = CanBeHeldWeakly(token) ? new WeakReference<object>(token.Ref!) : null,
            });
            return default;
        });
        r.Method(proto, "unregister", 1, (t, a, nt) =>
        {
            FinalizationRegistryObject reg = This(t, "FinalizationRegistry.prototype.unregister");
            JsValue token = A(a, 0);
            if (!CanBeHeldWeakly(token))
            {
                throw Errors.Type("Invalid unregisterToken ('" + ValueText(token) + "')");
            }

            reg.AskBeforeChange(JsMutationKind.DeleteEntry, token);
            bool removed = reg.Cells.RemoveAll(c => c.Token is not null && c.Token.TryGetTarget(out object? o) && ReferenceEquals(o, token.Ref)) > 0;
            return Ops.Bool(removed);
        });
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("FinalizationRegistry"), PropFlags.Configurable);
    }
}
