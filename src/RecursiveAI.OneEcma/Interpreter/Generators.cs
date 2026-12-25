namespace RecursiveAI.OneEcma;

internal sealed class JsGenerator : JsObject
{
    /// <summary>Null once the generator has completed: the frame may by then run another call.</summary>
    internal Frame? Frame;
    internal readonly FunctionCode Code;
    internal bool Running;

    internal JsGenerator(JsObject proto, Frame frame)
        : base(proto)
    {
        Frame = frame;
        Code = frame.Code;
    }

    internal override string ClassName => "Generator";
}

internal sealed class AsyncRequest
{
    internal ResumeMode Mode;
    internal JsValue Value;
    /// <summary>The promise the call returned; only the engine ever settles it, so no resolving functions are made.</summary>
    internal PromiseObject Promise = null!;

    internal Realm Realm = null!;

    /// <summary>The host's job context of the call that made the request.</summary>
    internal object? Context;
}

internal sealed class JsAsyncGenerator : JsObject
{
    /// <summary>Null once the generator has completed: the frame may by then run another call.</summary>
    internal Frame? Frame;
    internal readonly Realm Realm;
    internal bool Executing;
    internal bool AwaitingReturn;
    internal Queue<AsyncRequest> Queue = new();

    internal JsAsyncGenerator(JsObject proto, Frame frame)
        : base(proto)
    {
        Frame = frame;
        Realm = frame.Realm;
    }

    internal override string ClassName => "AsyncGenerator";
}

internal enum YieldStarKind
{
    Done,
    Yield,
    Await,
    Return,
    ReturnNow,
}

internal readonly struct YieldStarResult
{
    internal YieldStarResult(YieldStarKind k, JsValue v)
    {
        Kind = k;
        Value = v;
    }

    internal YieldStarKind Kind { get; }

    internal JsValue Value { get; }
}

/// <summary>Generator objects, async generator queues and the await continuation (27.5, 27.6, 27.7).</summary>
internal static class Generators
{
    internal static JsValue Create(Frame f)
    {
        Realm r = f.Realm;
        bool isAsync = f.Code.IsAsync;
        JsObject fallback = isAsync ? r.AsyncGeneratorPrototype : r.GeneratorPrototype;
        JsObject proto = f.Func is { } fn && fn.Get("prototype").Ref is JsObject po ? po : fallback;
        Agent.Current.Alloc(isAsync ? 256 : 128); // the generator object (and for async generators its request queue)
        if (isAsync)
        {
            var g = new JsAsyncGenerator(proto, f);
            f.Owner = g;
            return JsValue.FromObject(g);
        }

        var gen = new JsGenerator(proto, f);
        f.Owner = gen;
        return JsValue.FromObject(gen);
    }

    // ---- sync generators -----------------------------------------------------------------------------

    internal static JsValue Resume(JsValue thisValue, ResumeMode mode, JsValue value, string method)
    {
        if (thisValue.Ref is not JsGenerator g)
        {
            throw Errors.Type(method + " method called on incompatible receiver " + Ops.DisplayValue(thisValue));
        }

        if (g.Running)
        {
            throw Errors.Type("Generator is already running");
        }

        Frame? f = g.Frame;
        if (f is { State: FrameState.SuspendedStart } && mode != ResumeMode.Next)
        {
            f.State = FrameState.Completed;
            g.Frame = f = null;
        }

        if (f is null || f.State == FrameState.Completed)
        {
            if (mode == ResumeMode.Throw)
            {
                throw new JsException(value);
            }

            return JsValue.FromObject(Ops.CreateIterResult(mode == ResumeMode.Return ? value : default, true));
        }

        f.Mode = mode;
        f.Sent = value;
        g.Running = true;
        Exception? abrupt = null;
        try
        {
            JsValue v = Vm.RunEntry(Agent.Current, f);
            if (f.State == FrameState.SuspendedYield)
            {
                if (f.RawYield)
                {
                    f.RawYield = false;
                    return v;
                }

                return JsValue.FromObject(Ops.CreateIterResult(v, false));
            }

            g.Frame = null;
            Release(f);
            return JsValue.FromObject(Ops.CreateIterResult(v, true));
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt is not null && !(abrupt is JsException && StaysSuspended(f)))
            {
                f.State = FrameState.Completed;
                g.Frame = null;
            }

            g.Running = false;
        }
    }

    // A resumption refused before the body ran (no stack, or past the call depth) leaves the generator where it was, so a later
    // next() goes on from there. Earlier versions completed it, and their recordings replay that way.
    private static bool StaysSuspended(Frame f)
        => f.State is FrameState.SuspendedStart or FrameState.SuspendedYield && Agent.Current.NewResumption();

    // ---- yield* (15.5.5 YieldExpression : yield * AssignmentExpression) -----------------------------

    internal static YieldStarResult YieldStarStep(Frame f, JsValue[] st, ref int sp, bool isAsync)
    {
        var iter = (JsObject)st[sp - 3].Ref!;
        JsValue next = st[sp - 2];
        JsValue received = st[sp - 1];

        // yield* starts as a next(), whatever resumption the body handled before it (15.5.5 step 6). Earlier versions went on with it.
        if (f.ModeSpent)
        {
            f.ModeSpent = false;
            if (Agent.Current.NewResumption())
            {
                f.Mode = ResumeMode.Next;
            }
        }

        ResumeMode mode = f.Mode;
        JsValue inner;
        bool unwrapped = false;
        if (f.AwaitedInStar && f.StarUnwrap)
        {
            // 27.6.3.7: the awaited return value comes back as a return completion, a rejection as a throw completion.
            f.AwaitedInStar = false;
            f.StarUnwrap = false;
            mode = f.Mode == ResumeMode.Throw ? ResumeMode.Throw : ResumeMode.Return;
            unwrapped = true;
        }

        if (f.AwaitedInStar)
        {
            f.AwaitedInStar = false;
            if (f.Mode == ResumeMode.Throw)
            {
                // The awaited inner result was rejected: that is an abrupt completion of the yield* itself (15.5.5 step 7.a.vi).
                f.Mode = ResumeMode.Next;
                throw new JsException(received) { Site = f.SentFrom };
            }

            inner = received;
            mode = f.StarMode;
        }
        else
        {
            if (isAsync && mode == ResumeMode.Return && !unwrapped)
            {
                // 27.6.3.7 step 2: AsyncGeneratorYield awaits a return resumption before yield* sees it.
                f.StarUnwrap = true;
                return new YieldStarResult(YieldStarKind.Await, received);
            }

            f.Mode = ResumeMode.Next;
            switch (mode)
            {
                case ResumeMode.Next:
                    inner = Ops.Call(next, JsValue.FromObject(iter), [received]);
                    break;
                case ResumeMode.Throw:
                    {
                        JsValue th = Ops.GetMethod(JsValue.FromObject(iter), "throw");
                        if (th.IsUndefined)
                        {
                            Ops.IteratorClose(new IteratorRecord(iter, next));
                            throw Errors.Type("The iterator does not provide a 'throw' method");
                        }

                        inner = ((JsObject)th.Ref!).Call(JsValue.FromObject(iter), [received]);
                        break;
                    }

                default:
                    {
                        JsValue rt = Ops.GetMethod(JsValue.FromObject(iter), "return");
                        if (rt.IsUndefined)
                        {
                            sp -= 3;
                            st[sp++] = received;
                            return new YieldStarResult(YieldStarKind.Return, received);
                        }

                        inner = ((JsObject)rt.Ref!).Call(JsValue.FromObject(iter), [received]);
                        break;
                    }
            }

            if (isAsync)
            {
                f.StarMode = mode;
                return new YieldStarResult(YieldStarKind.Await, inner);
            }
        }

        if (inner.Ref is not JsObject io)
        {
            throw Errors.Type("Iterator result " + Ops.DisplayValue(inner) + " is not an object");
        }

        bool done = Ops.ToBoolean(io.Get("done"));
        if (done)
        {
            JsValue value = io.Get("value");
            sp -= 3;
            st[sp++] = value;
            if (mode != ResumeMode.Return)
            {
                return new YieldStarResult(YieldStarKind.Done, value);
            }

            // 14.4.14 step 7.c.viii: an async yield* returns what the inner return() answered without awaiting it. Where there is no
            // inner return(), above, the value is awaited.
            bool asItIs = isAsync && Agent.Current.NewResumption(LogTag.DelegatedReturn);
            return new YieldStarResult(asItIs ? YieldStarKind.ReturnNow : YieldStarKind.Return, value);
        }

        if (isAsync)
        {
            return new YieldStarResult(YieldStarKind.Yield, io.Get("value"));
        }

        f.RawYield = true;
        return new YieldStarResult(YieldStarKind.Yield, inner);
    }

    // ---- await ------------------------------------------------------------------------------------------

    /// <summary>
    /// Await (6.2.3.1): suspend the frame until the promise settles, then resume it from a job. A value that cannot be turned into a
    /// promise throws here and now, with the frame running again. <paramref name="returned"/> is the operand stack when the value is
    /// the one a <c>return</c> brought to an async <c>yield*</c>: ECMA-262 AsyncGeneratorUnwrapYieldResumption hands an abrupt one to
    /// <c>yield*</c> as a throw resumption, so this returns false and the instruction runs again with the reason as what it received.
    /// </summary>
    internal static bool AwaitInFrame(Frame f, JsValue v, JsValue[]? returned = null, int sp = 0)
    {
        Agent agent = Agent.Current;
        PromiseObject? p = null;
        if (v.Ref is JsObject)
        {
            // The frame is made a running one again once the calls inside have unwound, and not in an exception filter, which runs
            // before that.
            try
            {
                p = Promises.ForAwait(f.Realm, v);
            }
            catch (JsException e)
            {
                if (!agent.NewResumption())
                {
                    ThrowLater(f, e.Value, e.Site);
                    return true;
                }

                Unsuspend(agent, f);
                if (returned is null)
                {
                    throw;
                }

                f.Mode = ResumeMode.Throw;
                returned[sp - 1] = e.Value;
                return false;
            }

            if (p.State == 0)
            {
                p.AwaitedBy = f;
            }
        }

        // Both can reach host code that throws, possibly after it has the job. The frame goes on, so that job must find nothing to
        // resume: by the time it runs the frame may be another call's.
        bool outer = agent.QueuingAwait;
        agent.QueuingAwait = true;
        f.Queuing = true;
        try
        {
            if (p is null)
            {
                Promises.ResumeWith(agent.Realm, v, f);
            }
            else
            {
                Promises.ThenResume(agent.Realm, p, f);
            }
        }
        catch
        {
            if (f.Resumption is { } reaction)
            {
                reaction.Abandoned = true;
                f.Resumption = null;
            }

            if (p is not null && ReferenceEquals(p.AwaitedBy, f))
            {
                p.AwaitedBy = null;
            }

            Unsuspend(agent, f);
            throw;
        }
        finally
        {
            agent.QueuingAwait = outer;
            f.Queuing = false;
        }

        return true;
    }

    // The frame did not suspend after all: the await instruction throws in it.
    private static void Unsuspend(Agent agent, Frame f)
    {
        f.State = FrameState.Running;
        f.StarUnwrap = false;
        agent.CallDepth++;
    }

    // How earlier versions threw an abrupt PromiseResolve, one job late; kept for the replay of their recordings.
    private static void ThrowLater(Frame f, JsValue reason, ThrowPoint at)
    {
        bool abandoned = false;
        try
        {
            Agent.Current.EnqueueJob(
                () =>
                {
                    if (!abandoned)
                    {
                        ResumeFrame(f, ResumeMode.Throw, reason, at);
                    }
                },
                f.Realm);
        }
        catch
        {
            abandoned = true;
            Unsuspend(Agent.Current, f);
            throw;
        }
    }

    internal static void ResumeFrame(Frame f, ResumeMode mode, JsValue value, ThrowPoint from = default)
    {
        f.Mode = mode;
        f.Sent = value;
        f.SentFrom = from;
        Agent ag = Agent.Current;
        switch (f.Owner)
        {
            case JsAsyncGenerator g:
                if (RunAsyncGenerator(g))
                {
                    Drain(g);
                }

                break;
            case ModuleRecord m:
                ModuleLoader.ResumeModule(m);
                break;
            default:
                // Async function: the promise settles inside Run.
                Vm.RunEntry(ag, f);
                if (f.State == FrameState.Completed)
                {
                    Release(f);
                }

                break;
        }
    }

    // Nothing refers to a completed frame any more. A traced replay reuses nothing: what it records is keyed by frame.
    private static void Release(Frame f)
    {
        if (Agent.Current.Trace is null)
        {
            f.IsEntry = false;
            Frame.Recycle(f);
        }
    }

    // ---- async generators ---------------------------------------------------------------------------------

    internal static JsValue AsyncEnqueue(JsValue thisValue, ResumeMode mode, JsValue value)
    {
        Realm r = Agent.Current.Realm;
        PromiseObject promise = Promises.NewPromise(r);
        if (thisValue.Ref is not JsAsyncGenerator g)
        {
            JsValue error = JsValue.FromObject(r.NewError("TypeError", "next method called on incompatible receiver " + Ops.DisplayValue(thisValue)));
            Promises.SettleAsResolvingFunction(Agent.Current, r, promise, true, error);
            return JsValue.FromObject(promise);
        }

        g.Queue.Enqueue(new AsyncRequest { Mode = mode, Value = value, Promise = promise, Realm = r, Context = Agent.Current.CaptureJobContext() });
        if (!g.Executing && !g.AwaitingReturn)
        {
            Drain(g);
        }

        return JsValue.FromObject(promise);
    }

    private static void Answer(AsyncRequest req, bool reject, JsValue value, ThrowPoint at = default)
        => Promises.SettleAsResolvingFunction(Agent.Current, req.Realm, req.Promise, reject, value, at);

    private static void Drain(JsAsyncGenerator g)
    {
        while (g.Queue.Count > 0 && !g.Executing && !g.AwaitingReturn)
        {
            AsyncRequest req = g.Queue.Peek();
            Frame? f = g.Frame;

            // A queued request is served on behalf of whoever made it, not of the work that happened to finish the one before.
            using Agent.JobContextScope context = Agent.Current.EnterJobContext(req.Context);
            if (f is { State: FrameState.SuspendedStart } && req.Mode != ResumeMode.Next)
            {
                f.State = FrameState.Completed;
                g.Frame = f = null;
            }

            if (f is null)
            {
                if (req.Mode == ResumeMode.Return)
                {
                    g.AwaitingReturn = true;
                    PromiseObject p;
                    try
                    {
                        p = Promises.ForAwait(g.Realm, req.Value);
                    }
                    catch (JsException e)
                    {
                        g.AwaitingReturn = false;
                        g.Queue.Dequeue();
                        Answer(req, true, e.Value, e.Site);
                        continue;
                    }

                    Promises.ThenNative(
                        p,
                        v =>
                        {
                            g.AwaitingReturn = false;
                            g.Queue.Dequeue();
                            Answer(req, false, JsValue.FromObject(Ops.CreateIterResult(v, true)));
                            Drain(g);
                        },
                        e =>
                        {
                            g.AwaitingReturn = false;
                            g.Queue.Dequeue();
                            Answer(req, true, e);
                            Drain(g);
                        });
                    return;
                }

                g.Queue.Dequeue();
                if (req.Mode == ResumeMode.Throw)
                {
                    Answer(req, true, req.Value);
                }
                else
                {
                    Answer(req, false, JsValue.FromObject(Ops.CreateIterResult(default, true)));
                }

                continue;
            }

            f.Mode = req.Mode;
            f.Sent = req.Value;
            f.SentFrom = default;
            if (!RunAsyncGenerator(g))
            {
                return;
            }
        }
    }

    // True when the request at the head of the queue is answered, so the caller goes on with the next one. The caller's loop does that,
    // not this method: a queue is as long as the script made it.
    private static bool RunAsyncGenerator(JsAsyncGenerator g)
    {
        Frame f = g.Frame!;
        g.Executing = true;
        AsyncRequest req = g.Queue.Peek();
        JsValue v;
        try
        {
            v = Vm.RunEntry(Agent.Current, f);
        }
        catch (JsException e)
        {
            if (!StaysSuspended(f))
            {
                f.State = FrameState.Completed;
                g.Frame = null;
            }

            g.Executing = false;
            g.Queue.Dequeue();
            Answer(req, true, e.Value, e.Site);
            return true;
        }

        if (f.State == FrameState.Awaiting)
        {
            return false;
        }

        g.Executing = false;
        g.Queue.Dequeue();
        bool done = f.State != FrameState.SuspendedYield;
        if (done)
        {
            // Before answering: a then getter on the result object can ask the generator again.
            g.Frame = null;
            Release(f);
        }

        Answer(req, false, JsValue.FromObject(Ops.CreateIterResult(v, done)));
        return true;
    }
}
