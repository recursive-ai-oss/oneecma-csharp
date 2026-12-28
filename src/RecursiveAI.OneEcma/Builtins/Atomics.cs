using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The Atomics namespace (ECMA-262 25.4). Operations on a SharedArrayBuffer take the block's monitor, so they are atomic across engines
/// running on different threads (29 Memory Model: every Atomics access is sequentially consistent here). A block that never left its
/// engine keeps single-agent behaviour: a <c>wait</c> that the host allows to block can only time out, and <c>waitAsync</c> waiters run
/// on virtual time (when the job queue drains the waiter with the earliest deadline times out), so a run stays deterministic and never
/// sleeps. Once a block has been shared with another engine, waits use real time: <c>wait</c> blocks the thread (when
/// <see cref="IJsHost.CanBlock"/> allows), <c>notify</c> wakes waiters of every engine, and a <c>waitAsync</c> promise settles through
/// the owning engine's event loop.
/// </summary>
internal static partial class AtomicsBuiltin
{
    internal sealed class Waiter
    {
        internal JsArrayBuffer Buffer = null!;
        internal int ByteIndex;
        internal PromiseObject Promise = null!;
        internal Realm Realm = null!;
        internal double Deadline;
        internal long Seq;
    }

    /// <summary>Per-engine wait state: virtual-time waiters (single-agent blocks) and the real waitAsync waiters this engine owns.</summary>
    internal sealed class WaitState
    {
        internal readonly List<Waiter> Waiters = [];
        internal double VirtualNow;
        internal long NextSeq;

        /// <summary>Real-time async waiters of this engine, touched under <see cref="Lock"/> (Dispose may run on another thread).</summary>
        internal readonly List<SharedWaiter> Shared = [];
        internal readonly object Lock = new();
        internal SharedWaiter? Blocked;
        internal bool Dead;
    }

    private static WaitState StateOf(Agent a) => a.AtomicsState ??= new WaitState();

    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    private static JsValue Num(double d) => JsValue.FromNumber(d);

    /// <summary>ValidateIntegerTypedArray (25.4.3.1).</summary>
    private static JsTypedArray ValidateInteger(JsValue v, bool waitable)
    {
        if (v.Ref is not JsTypedArray ta)
        {
            throw Errors.Type(Ops.DisplayValue(v) + " is not an integer typed array.");
        }

        if (ta.IsOutOfBounds)
        {
            throw ArrayBuffers.Detached("Atomics operation");
        }

        if (waitable)
        {
            if (ta.Kind is not (ElementKind.Int32 or ElementKind.BigInt64))
            {
                throw Errors.Type("[object " + ta.ClassName + "] is not an int32 or BigInt64 typed array.");
            }
        }
        else if (ta.Kind is ElementKind.Float16 or ElementKind.Float32 or ElementKind.Float64 or ElementKind.Uint8Clamped)
        {
            throw Errors.Type("[object " + ta.ClassName + "] is not an integer typed array.");
        }

        return ta;
    }

    /// <summary>ValidateAtomicAccess (25.4.3.2): the element index, as the checked ToIndex of the argument.</summary>
    private static int AccessIndex(JsTypedArray ta, JsValue requestIndex)
    {
        int length = ta.Length;
        double n = Ops.ToIntegerOrInfinity(requestIndex);
        if (n < 0 || n > 9007199254740991d || n >= length)
        {
            throw Errors.Range("Invalid atomic access index");
        }

        return (int)n;
    }

    /// <summary>RevalidateAtomicAccess (25.4.3.4): after the coercions the buffer may have shrunk or been detached.</summary>
    private static void Revalidate(JsTypedArray ta, int index)
    {
        if (ta.IsOutOfBounds)
        {
            throw ArrayBuffers.Detached("Atomics operation");
        }

        if (index >= ta.Length)
        {
            throw Errors.Range("Invalid atomic access index");
        }
    }

    /// <summary>The operand after argument coercion: ToBigInt for BigInt arrays, ToIntegerOrInfinity (as a Number) otherwise.</summary>
    private static JsValue Operand(JsTypedArray ta, JsValue v)
    {
        if (ta.IsBigInt)
        {
            return JsValue.FromBigInt(Builtins.ToBigInt(v));
        }

        return Num(Ops.ToIntegerOrInfinity(v) + 0.0);
    }

    private static JsValue Wrapped(JsTypedArray ta, JsValue operand)
    {
        // The raw-bytes round trip of the spec: the operand wraps to the element type before it is combined.
        Span<byte> tmp = stackalloc byte[8];
        ElementIo.Write(ta.Kind, tmp, operand, true);
        return ElementIo.Read(ta.Kind, tmp, true);
    }

    /// <summary>Runs a read-modify-write of one element; on a shared block it holds the block's monitor, so it is atomic across engines.</summary>
    private static T Atomically<T>(JsTypedArray ta, Func<T> body)
    {
        SharedBlock? block = ta.Buffer.Block;
        if (block is null)
        {
            return body();
        }

        lock (block.Gate)
        {
            return body();
        }
    }

    private static void SetupOp(Realm r, JsObject atomics, string name, Func<ElementKind, JsValue, JsValue, JsValue> combine)
    {
        r.Method(atomics, name, 3, (t, a, nt) =>
        {
            JsTypedArray ta = ValidateInteger(A(a, 0), false);
            int idx = AccessIndex(ta, A(a, 1));
            JsValue v = Operand(ta, A(a, 2));
            Revalidate(ta, idx);
            JsValue w = Wrapped(ta, v);
            return Atomically(ta, () =>
            {
                JsValue old = ta.GetElement(idx);
                ta.SetElementRaw(idx, combine(ta.Kind, old, w));
                return old;
            });
        });
    }

    private static JsValue Arith(ElementKind k, JsValue x, JsValue y, int op)
    {
        if (ElementIo.IsBig(k))
        {
            var bx = (BigInteger)x.Ref!;
            var by = (BigInteger)y.Ref!;
            return JsValue.FromBigInt(op switch
            {
                0 => bx + by,
                1 => bx - by,
                2 => bx & by,
                3 => bx | by,
                _ => bx ^ by,
            });
        }

        long lx = (long)x.Num;
        long ly = (long)y.Num;
        return Num(op switch
        {
            0 => lx + ly,
            1 => lx - ly,
            2 => lx & ly,
            3 => lx | ly,
            _ => lx ^ ly,
        });
    }

    internal static void Setup(Realm r)
    {
        JsObject atomics = r.NewObject();
        r.Global.DefineDirect("Atomics", JsValue.FromObject(atomics), PropFlags.Hidden);
        atomics.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Atomics"), PropFlags.Configurable);

        SetupOp(r, atomics, "add", (k, x, y) => Arith(k, x, y, 0));
        SetupOp(r, atomics, "sub", (k, x, y) => Arith(k, x, y, 1));
        SetupOp(r, atomics, "and", (k, x, y) => Arith(k, x, y, 2));
        SetupOp(r, atomics, "or", (k, x, y) => Arith(k, x, y, 3));
        SetupOp(r, atomics, "xor", (k, x, y) => Arith(k, x, y, 4));
        SetupOp(r, atomics, "exchange", (k, x, y) => y);

        // 25.4.6 Atomics.compareExchange ( typedArray, index, expectedValue, replacementValue )
        r.Method(atomics, "compareExchange", 4, (t, a, nt) =>
        {
            JsTypedArray ta = ValidateInteger(A(a, 0), false);
            int idx = AccessIndex(ta, A(a, 1));
            JsValue expected = Operand(ta, A(a, 2));
            JsValue replacement = Operand(ta, A(a, 3));
            Revalidate(ta, idx);
            JsValue wrappedExpected = Wrapped(ta, expected);
            return Atomically(ta, () =>
            {
                JsValue old = ta.GetElement(idx);

                // Compare as raw element bytes: the expected value wraps to the element type first.
                if (Ops.SameValue(old, wrappedExpected))
                {
                    ta.SetElementRaw(idx, replacement);
                }

                return old;
            });
        });

        // 25.4.9 Atomics.load ( typedArray, index )
        r.Method(atomics, "load", 2, (t, a, nt) =>
        {
            JsTypedArray ta = ValidateInteger(A(a, 0), false);
            int idx = AccessIndex(ta, A(a, 1));
            Revalidate(ta, idx);
            return Atomically(ta, () => ta.GetElement(idx));
        });

        // 25.4.11 Atomics.store ( typedArray, index, value )
        r.Method(atomics, "store", 3, (t, a, nt) =>
        {
            JsTypedArray ta = ValidateInteger(A(a, 0), false);
            int idx = AccessIndex(ta, A(a, 1));
            JsValue v = Operand(ta, A(a, 2));
            Revalidate(ta, idx);
            Atomically(ta, () =>
            {
                ta.SetElementRaw(idx, v);
                return 0;
            });
            return v;
        });

        // 25.4.12 Atomics.pause ( ): a hint that the caller is spin-waiting. The engine runs one agent, so there is nothing to wait for
        // and no argument is read.
        r.Method(atomics, "pause", 0, (t, a, nt) => default);

        // 25.4.8 Atomics.isLockFree ( size )
        r.Method(atomics, "isLockFree", 1, (t, a, nt) =>
        {
            double n = Ops.ToIntegerOrInfinity(A(a, 0));
            return Ops.Bool(n is 1 or 2 or 4 or 8);
        });

        r.Method(atomics, "wait", 4, (t, a, nt) => DoWait(r, false, a));
        r.Method(atomics, "waitAsync", 4, (t, a, nt) => DoWait(r, true, a));

        // 25.4.15 Atomics.notify ( typedArray, index, count )
        r.Method(atomics, "notify", 3, (t, a, nt) =>
        {
            JsTypedArray ta = ValidateInteger(A(a, 0), true);
            int idx = AccessIndex(ta, A(a, 1));
            double c = double.PositiveInfinity;
            if (!A(a, 2).IsUndefined)
            {
                c = Math.Max(Ops.ToIntegerOrInfinity(A(a, 2)), 0);
            }

            JsArrayBuffer buffer = ta.Buffer;
            if (!buffer.Shared)
            {
                return Num(0);
            }

            int byteIndex = ta.ByteOffset + (idx * ta.ElementSize);
            WaitState st = StateOf(r.Agent);
            int n = 0;
            for (int i = 0; i < st.Waiters.Count && n < c;)
            {
                Waiter w = st.Waiters[i];
                if (ReferenceEquals(w.Buffer.Block!.Gate, buffer.Block!.Gate) && w.ByteIndex == byteIndex)
                {
                    st.Waiters.RemoveAt(i);
                    n++;
                    PromiseObject p = w.Promise;
                    r.Agent.EnqueueJob(() => Promises.Fulfill(p, Ops.Str("ok")));
                }
                else
                {
                    i++;
                }
            }

            return Num(n + NotifyShared(r.Agent, buffer.Block!, byteIndex, c - n));
        });
    }

    /// <summary>DoWait (25.4.3.14).</summary>
    private static JsValue DoWait(Realm r, bool isAsync, ReadOnlySpan<JsValue> a)
    {
        JsTypedArray ta = ValidateInteger(A(a, 0), true);
        JsArrayBuffer buffer = ta.Buffer;
        if (!buffer.Shared)
        {
            throw Errors.Type("[object " + ta.ClassName + "] is not a shared typed array.");
        }

        int idx = AccessIndex(ta, A(a, 1));
        long v = ta.Kind == ElementKind.BigInt64
            ? unchecked((long)ElementIo.ToUInt64(Builtins.ToBigInt(A(a, 2))))
            : Ops.ToInt32(A(a, 2));
        double q = Ops.ToNumber(A(a, 3));
        double timeout = double.IsNaN(q) || q == double.PositiveInfinity ? double.PositiveInfinity : q == double.NegativeInfinity ? 0 : Math.Max(q, 0);
        if (!isAsync && !r.Agent.Host.CanBlock)
        {
            throw Errors.Type("Atomics.wait cannot be called in this context");
        }

        SharedBlock block = buffer.Block!;
        int byteIndex = ta.ByteOffset + (idx * ta.ElementSize);
        if (block.Multi)
        {
            return DoWaitShared(r, isAsync, ta, idx, byteIndex, v, timeout);
        }

        JsValue current = ta.GetElement(idx);
        long w = ta.Kind == ElementKind.BigInt64 ? unchecked((long)ElementIo.ToUInt64((BigInteger)current.Ref!)) : (int)current.Num;
        if (v != w)
        {
            return isAsync ? Result(r, false, Ops.Str("not-equal")) : Ops.Str("not-equal");
        }

        if (isAsync && timeout == 0)
        {
            return Result(r, false, Ops.Str("timed-out"));
        }

        if (!isAsync)
        {
            if (double.IsPositiveInfinity(timeout))
            {
                throw Errors.Type("Atomics.wait would block forever: no other agent can notify it");
            }

            // No other agent exists to notify, so the wait runs out its timeout; virtual time passes at once.
            StateOf(r.Agent).VirtualNow += timeout;
            return Ops.Str("timed-out");
        }

        WaitState st = StateOf(r.Agent);
        PromiseObject promise = Promises.NewPromise(r);
        st.Waiters.Add(new Waiter
        {
            Buffer = buffer,
            ByteIndex = byteIndex,
            Promise = promise,
            Realm = r,
            Deadline = st.VirtualNow + timeout,
            Seq = st.NextSeq++,
        });
        Agent owner = r.Agent; // the hook outlives the realm, so it must not capture it
        owner.IdleHook = () => ExpireOne(owner);
        return Result(r, true, JsValue.FromObject(promise));
    }

    private static long ElementBits(JsTypedArray ta, int idx)
    {
        JsValue current = ta.GetElement(idx);
        return ta.Kind == ElementKind.BigInt64 ? unchecked((long)ElementIo.ToUInt64((BigInteger)current.Ref!)) : (int)current.Num;
    }

    /// <summary>Hands a block to another engine: waits on it use real time from now on, and this engine's run can no longer be replayed alone.</summary>
    internal static void ShareBlock(Agent agent, SharedBlock block)
    {
        block.MarkMulti();
        agent.Recorder?.Log.MarkNotReplayable("it shares a SharedArrayBuffer with another agent, whose writes the log does not contain");
    }

    /// <summary>DoWait on a block shared with other engines (25.4.3.14 steps 17-34, with real time and the WaiterList of 29.8).</summary>
    private static JsValue DoWaitShared(Realm r, bool isAsync, JsTypedArray ta, int idx, int byteIndex, long expected, double timeout)
    {
        Agent agent = r.Agent;
        SharedBlock block = ta.Buffer.Block!;
        WaitState st = StateOf(agent);
        PromiseObject? promise = isAsync ? Promises.NewPromise(r) : null;
        SharedWaiter waiter;
        lock (block.Gate)
        {
            if (ElementBits(ta, idx) != expected)
            {
                return isAsync ? Result(r, false, Ops.Str("not-equal")) : Ops.Str("not-equal");
            }

            if (isAsync && timeout == 0)
            {
                return Result(r, false, Ops.Str("timed-out"));
            }

            double deadline = double.IsPositiveInfinity(timeout) ? double.PositiveInfinity : agent.PollClock() + timeout;
            waiter = new SharedWaiter(block, byteIndex, agent, promise, deadline) { Realm = r };
            block.Waiters.Add(waiter);
        }

        if (isAsync)
        {
            lock (st.Lock)
            {
                st.Shared.Add(waiter);
            }

            // The waiter keeps the engine's event loop alive until it settles (a notify from another engine, or the deadline).
            agent.Engine.BeginHostOperation();
            agent.Engine.WatchWaitDeadline();
            return Result(r, true, JsValue.FromObject(promise!));
        }

        st.Blocked = waiter;
        try
        {
            lock (block.Gate)
            {
                while (!waiter.Notified)
                {
                    // Termination, cancellation and the wall clock end a blocked wait like any other run.
                    agent.CheckInterrupts(waiting: true);
                    double left = waiter.Deadline - agent.PollClock();
                    if (left <= 0)
                    {
                        break;
                    }

                    Monitor.Wait(block.Gate, (int)Math.Min(left, 25));
                }

                if (waiter.Notified)
                {
                    return Ops.Str("ok");
                }

                block.Waiters.Remove(waiter);
                return Ops.Str("timed-out");
            }
        }
        finally
        {
            st.Blocked = null;
            lock (block.Gate)
            {
                block.Waiters.Remove(waiter);
            }
        }
    }

    /// <summary>Atomics.notify on a shared block (25.4.15 step 12 onward): wakes up to <paramref name="count"/> waiters of the location in the order they began waiting.</summary>
    private static int NotifyShared(Agent self, SharedBlock block, int byteIndex, double count)
    {
        if (!block.Multi || count <= 0)
        {
            return 0;
        }

        int n = 0;
        List<SharedWaiter>? settle = null;
        lock (block.Gate)
        {
            for (int i = 0; i < block.Waiters.Count && n < count;)
            {
                SharedWaiter w = block.Waiters[i];
                if (w.ByteIndex != byteIndex)
                {
                    i++;
                    continue;
                }

                block.Waiters.RemoveAt(i);
                w.Notified = true;
                n++;
                if (w.Promise is not null)
                {
                    (settle ??= []).Add(w);
                }
            }

            if (n > 0)
            {
                Monitor.PulseAll(block.Gate);
            }
        }

        // Queuing the resolutions can run host code (the job-queue hook), so it happens outside the block's monitor.
        if (settle is not null)
        {
            foreach (SharedWaiter w in settle)
            {
                Settle(self, w, w.Promise!, "ok");
            }
        }

        return n;
    }

    /// <summary>Resolves a waitAsync promise on its owner's thread: a job when the owner is the notifying engine, an event of its loop otherwise.</summary>
    private static void Settle(Agent notifier, SharedWaiter w, PromiseObject promise, string outcome)
    {
        void Run()
        {
            WaitState st = StateOf(w.Agent);
            lock (st.Lock)
            {
                st.Shared.Remove(w);
            }

            w.Agent.Engine.EndHostOperation();
            Promises.Fulfill(promise, Ops.Str(outcome));
        }

        if (ReferenceEquals(notifier, w.Agent))
        {
            notifier.EnqueueJob(Run);
        }
        else
        {
            w.Agent.Engine.Post(Run);
        }
    }

    /// <summary>Called by the engine's event loop: settles the real waitAsync waiters whose deadline has passed.</summary>
    internal static void ExpireDue(Agent agent)
    {
        WaitState? st = agent.AtomicsState;
        if (st is null || st.Shared.Count == 0)
        {
            return;
        }

        double now = agent.PollClock();
        SharedWaiter[] snapshot;
        lock (st.Lock)
        {
            snapshot = st.Shared.ToArray();
        }

        foreach (SharedWaiter w in snapshot)
        {
            if (w.Deadline > now)
            {
                continue;
            }

            bool timedOut;
            lock (w.Block.Gate)
            {
                timedOut = w.Block.Waiters.Remove(w);
            }

            if (timedOut)
            {
                // The job that settles it may wait in a host's queue: the deadline is over, so no timer is set for it again.
                w.Deadline = double.PositiveInfinity;

                Settle(agent, w, w.Promise!, "timed-out");
            }
        }
    }

    /// <summary>Whether a wait with a timeout is still to be timed out in virtual time, which a drain of the job queue does.</summary>
    internal static bool HasTimedWait(Agent agent)
        => agent.AtomicsState is { } st && st.Waiters.Exists(static w => !double.IsPositiveInfinity(w.Deadline));

    /// <summary>Milliseconds until the next real waitAsync deadline of the engine, or infinity.</summary>
    internal static double NextDeadline(Agent agent)
    {
        WaitState? st = agent.AtomicsState;
        if (st is null || st.Shared.Count == 0)
        {
            return double.PositiveInfinity;
        }

        double next = double.PositiveInfinity;
        lock (st.Lock)
        {
            foreach (SharedWaiter w in st.Shared)
            {
                next = Math.Min(next, w.Deadline);
            }
        }

        return next - agent.PollClock();
    }

    /// <summary>Wakes the engine's blocked <c>Atomics.wait</c>, if any, so it can see a termination request.</summary>
    internal static void WakeAgent(Agent agent)
    {
        SharedWaiter? w = agent.AtomicsState?.Blocked;
        if (w is not null)
        {
            lock (w.Block.Gate)
            {
                Monitor.PulseAll(w.Block.Gate);
            }
        }
    }

    /// <summary>Removes a disposed engine's waiters from every wait list, so a later notify does not count them.</summary>
    internal static void Leave(Agent agent)
    {
        WaitState? st = agent.AtomicsState;
        if (st is null)
        {
            return;
        }

        SharedWaiter[] snapshot;
        lock (st.Lock)
        {
            snapshot = st.Shared.ToArray();
            st.Shared.Clear();
            st.Dead = true;
        }

        foreach (SharedWaiter w in snapshot)
        {
            lock (w.Block.Gate)
            {
                w.Block.Waiters.Remove(w);
            }
        }
    }

    private static JsValue Result(Realm r, bool isAsync, JsValue value)
    {
        JsObject o = r.NewObject();
        o.CreateDataPropertyOrThrow("async", Ops.Bool(isAsync));
        o.CreateDataPropertyOrThrow("value", value);
        return JsValue.FromObject(o);
    }

    /// <summary>Idle hook: times out the finite-deadline waiter that is due first; waiters with no timeout stay pending.</summary>
    private static bool ExpireOne(Agent agent)
    {
        WaitState st = StateOf(agent);
        Waiter? next = null;
        foreach (Waiter w in st.Waiters)
        {
            if (!double.IsPositiveInfinity(w.Deadline) && (next is null || w.Deadline < next.Deadline || (w.Deadline == next.Deadline && w.Seq < next.Seq)))
            {
                next = w;
            }
        }

        if (next is null)
        {
            return false;
        }

        st.Waiters.Remove(next);
        st.VirtualNow = Math.Max(st.VirtualNow, next.Deadline);
        Promises.Fulfill(next.Promise, Ops.Str("timed-out"));
        return true;
    }
}
