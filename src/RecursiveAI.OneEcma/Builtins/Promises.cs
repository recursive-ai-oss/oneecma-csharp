namespace RecursiveAI.OneEcma;

internal sealed class PromiseObject : JsObject
{
    internal int State; // 0 pending, 1 fulfilled, 2 rejected
    internal JsValue Result;
    internal List<Reaction>? Reactions;
    internal bool IsHandled;

    /// <summary>Where the reason of a rejected promise was thrown or passed to reject.</summary>
    internal ThrowPoint RejectedAt;

    /// <summary>For a promise the host made while it tracks job contexts: the context it was made under.</summary>
    internal System.Runtime.CompilerServices.StrongBox<object?>? MadeUnder;

    /// <summary>The async function suspended on this promise, for stitching async stack traces.</summary>
    internal Frame? AwaitedBy;

    internal PromiseObject(JsObject proto)
        : base(proto)
    {
    }

    internal override string ClassName => "Promise";
}

internal sealed class Reaction
{
    internal PromiseCapability? Capability;
    internal JsValue OnFulfilled;
    internal JsValue OnRejected;
    internal Action<JsValue>? NativeFulfilled;
    internal Action<JsValue>? NativeRejected;

    /// <summary>The handlers as the host that owns the job queue captured them (HostMakeJobCallback); null when the engine runs its own queue.</summary>
    internal HostJobCallback? FulfilledJob;
    internal HostJobCallback? RejectedJob;

    /// <summary>For native handlers, the realm that was running when they were registered: the realm of the job that calls them.</summary>
    internal Realm? NativeRealm;

    /// <summary>Bytes billed when this reaction was made; given back when it fires.</summary>
    internal int Charged;

    /// <summary>The allocation count <see cref="Charged"/> was added to.</summary>
    internal int ChargedTo;

    /// <summary>The host's job context when the reaction was registered.</summary>
    internal object? Context;
}

internal sealed class PromiseCapability
{
    internal JsObject Promise = null!;
    internal JsValue Resolve;
    internal JsValue Reject;
}

/// <summary>Promise abstract operations (ECMA-262 27.2.1 to 27.2.5).</summary>
internal static class Promises
{
    internal const int PromiseBytes = 112;

    internal const int ReactionBytes = 96;

    /// <summary>What a reaction's result capability keeps alive besides its promise: the record and the two resolving functions.</summary>
    internal const int CapabilityBytes = 64 + (2 * 192);

    internal static PromiseObject NewPromise(Realm r)
    {
        Agent.CurrentOrNull?.Alloc(PromiseBytes);
        return new(r.PromisePrototype);
    }

    /// <summary>What the two resolving functions of one pair share. They read it from the function being called, so neither needs a delegate of its own.</summary>
    private sealed class Resolving(PromiseObject promise)
    {
        internal readonly PromiseObject Promise = promise;
        internal bool Already;
    }

    private static readonly NativeFn ResolveFunction = static (t, a, nt) =>
    {
        var pair = (Resolving)((NativeFunction)Agent.Current.CurrentNative!).State!;
        if (!pair.Already)
        {
            pair.Already = true;
            ResolveWith(pair.Promise, Ops.Arg(a, 0));
        }

        return default;
    };

    private static readonly NativeFn RejectFunction = static (t, a, nt) =>
    {
        var pair = (Resolving)((NativeFunction)Agent.Current.CurrentNative!).State!;
        if (!pair.Already)
        {
            pair.Already = true;
            Reject(pair.Promise, Ops.Arg(a, 0));
        }

        return default;
    };

    /// <summary>CreateResolvingFunctions (27.2.1.3).</summary>
    internal static (JsObject Resolve, JsObject Reject) ResolvingFunctions(Realm r, PromiseObject p)
    {
        var pair = new Resolving(p);
        NativeFunction resolve = r.AnonymousFn(ResolveFunction);
        NativeFunction reject = r.AnonymousFn(RejectFunction);
        resolve.State = pair;
        reject.State = pair;
        return (resolve, reject);
    }

    /// <summary>Calls a reject function, telling the promise it rejects where <paramref name="reason"/> was thrown.</summary>
    internal static void CallReject(JsValue reject, JsValue reason, ThrowPoint at)
    {
        Agent agent = Agent.Current;
        ThrowPoint saved = agent.RejectingAt;
        agent.RejectingAt = at;
        try
        {
            Ops.Call(reject, default, [reason]);
        }
        finally
        {
            agent.RejectingAt = saved;
        }
    }

    /// <summary>The promise resolve function body (27.2.1.3.2).</summary>
    internal static void ResolveWith(PromiseObject p, JsValue resolution)
    {
        if (p.State != 0)
        {
            return;
        }

        if (ReferenceEquals(resolution.Ref, p))
        {
            Reject(p, JsValue.FromObject(Agent.Current.Realm.NewError("TypeError", "Chaining cycle detected for promise #<Promise>")));
            return;
        }

        if (resolution.Ref is not JsObject ro)
        {
            Fulfill(p, resolution);
            return;
        }

        JsValue then;
        try
        {
            then = ro.Get("then");
        }
        catch (JsException e)
        {
            Reject(p, e.Value, e.Site);
            return;
        }

        if (!Ops.IsCallable(then))
        {
            Fulfill(p, resolution);
            return;
        }

        EnqueueThenableJob(p, resolution, then);
    }

    // A method of its own, so that resolving with anything else allocates no closure.
    private static void EnqueueThenableJob(PromiseObject p, JsValue resolution, JsValue then)
    {
        Realm realm = Agent.Current.Realm;
        HostJobCallback? thenJob = Agent.Current.JobHost?.Make((JsObject)then.Ref!, realm);
        Agent.Current.EnqueueJob(() =>
        {
            // NewPromiseResolveThenableJob (27.2.2.2): the call goes through HostCallJobCallback (9.5)
            (JsObject res, JsObject rej) = ResolvingFunctions(realm, p);
            try
            {
                JsValue[] resolvers = [JsValue.FromObject(res), JsValue.FromObject(rej)];
                if (thenJob is not null)
                {
                    Agent.Current.JobHost!.Call(thenJob, resolution, resolvers);
                }
                else
                {
                    ((JsObject)then.Ref!).Call(resolution, resolvers);
                }
            }
            catch (JsException e)
            {
                CallReject(JsValue.FromObject(rej), e.Value, e.Site);
            }
        }, ScriptEngine.RealmOfCallee(then));
    }

    internal static void Fulfill(PromiseObject p, JsValue v)
    {
        List<Reaction>? rs = p.Reactions;
        p.Reactions = null;
        p.Result = v;
        p.State = 1;
        if (rs is not null)
        {
            foreach (Reaction r in rs)
            {
                EnqueueReaction(r, v, true);
            }
        }
    }

    /// <summary>Rejects <paramref name="p"/>. Without <paramref name="at"/>, the site is the running script's call that rejected it.</summary>
    internal static void Reject(PromiseObject p, JsValue reason, ThrowPoint at = default)
    {
        if (p.State != 0)
        {
            return;
        }

        if (at.IsNone && Agent.CurrentOrNull is { } agent)
        {
            at = agent.RejectingAt.IsNone ? ThrowPoint.At(agent.Frame) : agent.RejectingAt;
        }

        p.RejectedAt = at;

        List<Reaction>? rs = p.Reactions;
        p.Reactions = null;
        p.Result = reason;
        p.State = 2;
        if (!p.IsHandled)
        {
            Agent.Current.Host.PromiseRejectionTracker(p, false);
            Agent.Current.UnhandledRejections.Add(p);
        }

        if (rs is not null)
        {
            foreach (Reaction r in rs)
            {
                EnqueueReaction(r, reason, false, p.RejectedAt);
            }
        }
    }

    private static void EnqueueReaction(Reaction r, JsValue arg, bool fulfilled, ThrowPoint at = default)
    {
        // HTML's job realm: the realm of the function the job calls; a reaction with no handler runs no script and has none.
        Realm? jobRealm = (fulfilled ? r.NativeFulfilled : r.NativeRejected) is not null ? r.NativeRealm : ScriptEngine.RealmOfCallee(fulfilled ? r.OnFulfilled : r.OnRejected);
        Agent.Current.EnqueueCaptured(() => RunReaction(r, arg, fulfilled, at), jobRealm);
    }

    /// <summary>PromiseReactionJob (27.2.2.1).</summary>
    private static void RunReaction(Reaction r, JsValue arg, bool fulfilled, ThrowPoint at)
    {
        Agent.CurrentOrNull?.Release(r.Charged, r.ChargedTo);
        using Agent.JobContextScope context = Agent.CurrentOrNull?.EnterJobContext(r.Context) ?? default;
        if (fulfilled ? r.NativeFulfilled is not null : r.NativeRejected is not null)
        {
            Agent agent = Agent.Current;
            Realm saved = agent.Realm;
            agent.Realm = r.NativeRealm ?? saved;
            try
            {
                (fulfilled ? r.NativeFulfilled : r.NativeRejected)!(arg);
            }
            finally
            {
                agent.Realm = saved;
            }

            return;
        }

        JsValue handler = fulfilled ? r.OnFulfilled : r.OnRejected;
        PromiseCapability? cap = r.Capability;
        JsValue result;
        bool threw = false;
        if (handler.IsUndefined)
        {
            result = arg;
            threw = !fulfilled;
        }
        else
        {
            Agent agent = Agent.Current;
            agent.ReactionReasonAt = at;
            // A built-in as the handler of a rejection passes the reason on (the resolving functions that adopt a promise).
            ThrowPoint outer = agent.RejectingAt;
            agent.RejectingAt = !fulfilled && handler.Ref is NativeFunction ? at : default;
            try
            {
                // 27.2.2.1 step: HostCallJobCallback (9.5) when the host captured the handler
                HostJobCallback? captured = fulfilled ? r.FulfilledJob : r.RejectedJob;
                result = captured is not null
                    ? agent.JobHost!.Call(captured, default, [arg])
                    : ((JsObject)handler.Ref!).Call(default, [arg]);
            }
            catch (JsException e)
            {
                result = e.Value;
                threw = true;
                at = e.Site;
            }
            finally
            {
                agent.RejectingAt = outer;
            }
        }

        if (cap is null)
        {
            return;
        }

        if (threw)
        {
            CallReject(cap.Reject, result, at);
        }
        else
        {
            Ops.Call(cap.Resolve, default, [result]);
        }
    }

    /// <summary>PerformPromiseThen (27.2.5.4.1).</summary>
    internal static void PerformThen(PromiseObject p, JsValue onFulfilled, JsValue onRejected, PromiseCapability? cap)
    {
        int charged = ReactionBytes + (cap is null ? 0 : CapabilityBytes);
        Agent.CurrentOrNull?.Alloc(charged);
        var r = new Reaction
        {
            Charged = charged,
            ChargedTo = Agent.CurrentOrNull?.AllocationBudget ?? 0,
            Capability = cap,
            OnFulfilled = Ops.IsCallable(onFulfilled) ? onFulfilled : default,
            OnRejected = Ops.IsCallable(onRejected) ? onRejected : default,
        };
        if (Agent.CurrentOrNull?.JobHost is { } jobs)
        {
            // 27.2.5.4.1 PerformPromiseThen: HostMakeJobCallback (9.5) for each handler
            Realm realm = Agent.Current.Realm;
            r.FulfilledJob = r.OnFulfilled.Ref is JsObject f ? jobs.Make(f, realm) : null;
            r.RejectedJob = r.OnRejected.Ref is JsObject j ? jobs.Make(j, realm) : null;
        }

        AddReaction(p, r);
    }

    /// <summary>Await's continuation: PerformPromiseThen with native handlers and no result capability.</summary>
    internal static void ThenNative(PromiseObject p, Action<JsValue> ok, Action<JsValue> err) => ThenNative(Agent.CurrentOrNull?.Realm, p, ok, err);

    /// <summary>A null <paramref name="realm"/> is for the host's own reactions, which are told of the outcome whatever is released.</summary>
    internal static void ThenNative(Realm? realm, PromiseObject p, Action<JsValue> ok, Action<JsValue> err)
    {
        Agent.CurrentOrNull?.Alloc(ReactionBytes);
        AddReaction(p, new Reaction { NativeRealm = realm, NativeFulfilled = ok, NativeRejected = err, Charged = ReactionBytes, ChargedTo = Agent.CurrentOrNull?.AllocationBudget ?? 0 });
    }

    private static void AddReaction(PromiseObject p, Reaction r)
    {
        // 27.2.5.4.1: the job this reaction becomes is set up here, whenever the promise settles.
        r.Context = Agent.CurrentOrNull?.CaptureJobContext();
        if (p.State == 0)
        {
            (p.Reactions ??= []).Add(r);
        }
        else if (p.State == 1)
        {
            EnqueueReaction(r, p.Result, true);
        }
        else
        {
            if (!p.IsHandled)
            {
                Agent.Current.Host.PromiseRejectionTracker(p, true);
                Agent.Current.UnhandledRejections.Remove(p);
            }

            EnqueueReaction(r, p.Result, false, p.RejectedAt);
        }

        p.IsHandled = true;
    }

    /// <summary>NewPromiseCapability (27.2.1.5).</summary>
    internal static PromiseCapability NewCapability(JsValue c)
    {
        Realm r = Agent.Current.Realm;
        if (ReferenceEquals(c.Ref, r.PromiseConstructor))
        {
            PromiseObject p = NewPromise(r);
            (JsObject res, JsObject rej) = ResolvingFunctions(r, p);
            return new PromiseCapability { Promise = p, Resolve = JsValue.FromObject(res), Reject = JsValue.FromObject(rej) };
        }

        if (!Ops.IsConstructor(c))
        {
            throw Errors.Type(Ops.DisplayValue(c) + " is not a constructor");
        }

        var cap = new PromiseCapability();
        var executor = r.FnUncharged(string.Empty, 2, (t, a, nt) =>
        {
            if (!cap.Resolve.IsUndefined || !cap.Reject.IsUndefined)
            {
                throw Errors.Type("Promise executor has already been invoked with non-undefined arguments");
            }

            cap.Resolve = Ops.Arg(a, 0);
            cap.Reject = Ops.Arg(a, 1);
            return default;
        });
        JsValue promise = ((JsObject)c.Ref!).Construct([JsValue.FromObject(executor)], (JsObject)c.Ref!);
        if (!Ops.IsCallable(cap.Resolve) || !Ops.IsCallable(cap.Reject))
        {
            throw Errors.Type("Promise resolve or reject function is not callable");
        }

        cap.Promise = (JsObject)promise.Ref!;
        return cap;
    }

    /// <summary>PromiseResolve (27.2.4.7.1).</summary>
    internal static JsObject PromiseResolve(JsValue c, JsValue x)
    {
        if (x.Ref is PromiseObject xp)
        {
            JsValue xc = xp.Get("constructor");
            if (Ops.SameValue(xc, c))
            {
                return xp;
            }
        }

        PromiseCapability cap = NewCapability(c);
        Ops.Call(cap.Resolve, default, [x]);
        return cap.Promise;
    }

    /// <summary>The abstract Await operation's promise step: PromiseResolve(%Promise%, value).</summary>
    internal static PromiseObject ForAwait(Realm r, JsValue v)
    {
        if (v.Ref is PromiseObject xp && ReferenceEquals(xp.Get("constructor").Ref, r.PromiseConstructor))
        {
            return xp;
        }

        PromiseObject p = NewPromise(r);
        ResolveWith(p, v);
        return p;
    }
}
