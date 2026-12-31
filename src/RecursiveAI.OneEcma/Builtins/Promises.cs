namespace RecursiveAI.OneEcma;

internal class PromiseObject : JsObject
{
    internal byte State; // 0 pending, 1 fulfilled, 2 rejected
    internal bool IsHandled;
    private int _rejectedPc;

    // One field for two things that are never both there: while pending, the frame that awaits; once rejected, the code that threw.
    private object? _site;

    internal JsValue Result;
    /// <summary>What waits for a pending promise: one <see cref="PromiseJob"/>, or a list of them in the order they were added.</summary>
    internal object? Reactions;

    /// <summary>Where the reason of a rejected promise was thrown or passed to reject.</summary>
    internal ThrowPoint RejectedAt
    {
        get => State == 2 && _site is FunctionCode code ? new ThrowPoint(code, _rejectedPc) : default;
        set
        {
            _site = value.Code;
            _rejectedPc = value.Pc;
        }
    }

    /// <summary>
    /// The async function suspended on this promise while it is pending, for stitching async stack traces. Forgotten when the promise
    /// settles: the frame goes on, ends and may be reused.
    /// </summary>
    internal Frame? AwaitedBy
    {
        get => State == 0 ? (Frame?)_site : null;
        set => _site = value;
    }

    internal PromiseObject(JsObject proto)
        : base(proto)
    {
    }

    internal override string ClassName => "Promise";
}

/// <summary>A promise the host made while it tracks job contexts.</summary>
internal sealed class HostPromiseObject(JsObject proto) : PromiseObject(proto)
{
    /// <summary>The context it was made under.</summary>
    internal System.Runtime.CompilerServices.StrongBox<object?>? MadeUnder;
}

/// <summary>
/// A handler of the engine's own that stands for a built-in function. Where no one could ever hold that function it is not made, and
/// the reaction keeps this in its place.
/// </summary>
internal abstract class UnseenHandler
{
    /// <summary>The body of the function.</summary>
    internal abstract JsValue Handle(JsValue argument, bool rejection);
}

/// <summary>
/// A promise reaction, which becomes the job once its promise settles: one object for both, so that settling allocates nothing.
/// A reaction is added to one promise, once, and runs once.
/// </summary>
internal abstract class PromiseJob
{
    /// <summary>The realm that was running when the reaction was registered, for one whose job the engine does itself.</summary>
    internal Realm? NativeRealm;

    /// <summary>Bytes billed when this reaction was made; given back when it fires.</summary>
    internal int Charged;

    /// <summary>The allocation count <see cref="Charged"/> was added to.</summary>
    internal int ChargedTo;

    /// <summary>The host's job context when the reaction was registered.</summary>
    internal object? Context;

    /// <summary>What the promise settled with, from then on.</summary>
    internal JsValue Argument;
    internal bool Fulfilled;

    // Kept as two fields, so that the number packs with the others.
    private FunctionCode? _atCode;
    private int _atPc;

    internal ThrowPoint At
    {
        get => _atCode is null ? default : new ThrowPoint(_atCode, _atPc);
        set
        {
            _atCode = value.Code;
            _atPc = value.Pc;
        }
    }

    /// <summary>HTML's job realm: the realm of the function the job calls.</summary>
    internal virtual Realm? JobRealm => NativeRealm;

    /// <summary>PromiseReactionJob (27.2.2.1).</summary>
    internal void Run()
    {
        Agent? agent = Agent.CurrentOrNull;
        agent?.Release(Charged, ChargedTo);
        using Agent.JobContextScope context = agent?.EnterJobContext(Context) ?? default;
        React(agent ?? Agent.Current);
    }

    protected abstract void React(Agent agent);
}

/// <summary>A reaction with handlers of the engine's or the host's own, called in the realm that registered them.</summary>
internal sealed class NativeReaction(Action<JsValue> fulfilled, Action<JsValue> rejected) : PromiseJob
{
    protected override void React(Agent agent)
    {
        Realm saved = agent.Realm;
        agent.Realm = NativeRealm ?? saved;
        try
        {
            (Fulfilled ? fulfilled : rejected)(Argument);
        }
        finally
        {
            agent.Realm = saved;
        }
    }
}

/// <summary>Await's continuation: resumes the suspended frame. A frame waits for one thing at a time, so it keeps one and reuses it.</summary>
internal sealed class AwaitReaction(Frame frame) : PromiseJob
{
    /// <summary>Set when queuing this failed and the frame went on without it.</summary>
    internal bool Abandoned;

    internal Frame Frame => frame;

    protected override void React(Agent agent)
    {
        if (Abandoned)
        {
            return;
        }

        // Read everything first: the frame may await again, with this same object, before it gives control back.
        JsValue value = Argument;
        bool fulfilled = Fulfilled;
        ThrowPoint at = At;
        Realm saved = agent.Realm;
        Realm realm = NativeRealm ?? saved;
        // The frame keeps this object between awaits, and after it ends: nothing of this one may stay behind.
        Argument = default;
        Context = null;
        NativeRealm = null;
        At = default;
        agent.Realm = realm;
        try
        {
            Generators.ResumeFrame(frame, fulfilled ? ResumeMode.Next : ResumeMode.Throw, value, fulfilled ? default : at);
        }
        finally
        {
            agent.Realm = saved;
        }
    }
}

/// <summary>A reaction of <c>then</c>.</summary>
internal sealed class Reaction : PromiseJob
{
    /// <summary>
    /// The <see cref="PromiseCapability"/> of the promise <c>then</c> returned, or that promise itself when <c>then</c> made it with
    /// %Promise%: its resolving functions would be seen by nobody, so none are made and the job settles it itself, as they would in the
    /// realm of that call (<see cref="PromiseJob.NativeRealm"/>).
    /// </summary>
    internal object? Target;

    /// <summary>Each handler is a function, an <see cref="UnseenHandler"/> or null.</summary>
    internal object? OnFulfilled;
    internal object? OnRejected;

    /// <summary>The handlers as the host that owns the job queue captured them (HostMakeJobCallback); null when the engine runs its own queue.</summary>
    internal (HostJobCallback? Fulfilled, HostJobCallback? Rejected)? Captured;

    // A reaction with no handler runs no script and has no job realm.
    internal override Realm? JobRealm => (Fulfilled ? OnFulfilled : OnRejected) switch
    {
        JsObject f => ScriptEngine.RealmOfCallee(JsValue.FromObject(f)),
        null => null,
        _ => NativeRealm,
    };

    protected override void React(Agent agent)
    {
        bool fulfilled = Fulfilled;
        ThrowPoint at = At;
        object? handler = fulfilled ? OnFulfilled : OnRejected;
        JsValue result;
        bool threw = false;
        if (handler is null)
        {
            result = Argument;
            threw = !fulfilled;
        }
        else
        {
            agent.ReactionReasonAt = at;
            // A built-in as the handler of a rejection passes the reason on (the resolving functions that adopt a promise).
            ThrowPoint outer = agent.RejectingAt;
            agent.RejectingAt = !fulfilled && handler is NativeFunction or UnseenHandler ? at : default;
            try
            {
                if (handler is UnseenHandler unseen)
                {
                    result = Promises.CallUnseen(agent, NativeRealm!, unseen, Argument, !fulfilled);
                }
                else
                {
                    // 27.2.2.1 step: HostCallJobCallback (9.5) when the host captured the handler
                    HostJobCallback? captured = fulfilled ? Captured?.Fulfilled : Captured?.Rejected;
                    result = captured is not null
                        ? agent.JobHost!.Call(captured, default, [Argument])
                        : ((JsObject)handler).Call(default, [Argument]);
                }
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

        if (Target is PromiseObject derived)
        {
            Promises.SettleAsResolvingFunction(agent, NativeRealm!, derived, threw, result, at);
        }
        else if (Target is PromiseCapability cap)
        {
            if (threw)
            {
                Promises.CallReject(cap.Reject, result, at);
            }
            else
            {
                Ops.Call(cap.Resolve, default, [result]);
            }
        }
    }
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

    /// <summary>The call of a built-in that handler stands for, counted as one: stops are recorded by the number of the call.</summary>
    internal static JsValue CallUnseen(Agent agent, Realm realm, UnseenHandler handler, JsValue argument, bool rejection)
    {
        agent.Descend();
        Realm saved = agent.Realm;
        NativeFunction? caller = agent.CurrentNative;
        JsValue callerThis = agent.CurrentNativeThis;
        bool settling = agent.Settling;
        try
        {
            agent.EnterNative();
            agent.CurrentNative = null;
            agent.Settling = true;
            agent.Realm = realm;
            return handler.Handle(argument, rejection);
        }
        finally
        {
            agent.CurrentNative = caller;
            agent.CurrentNativeThis = callerThis;
            agent.Settling = settling;
            agent.Realm = saved;
            agent.Ascend();
        }
    }

    private static readonly NativeFn FulfilmentFunction = static (t, a, nt) => HandlerOfCurrent().Handle(Ops.Arg(a, 0), false);
    private static readonly NativeFn RejectionFunction = static (t, a, nt) => HandlerOfCurrent().Handle(Ops.Arg(a, 0), true);

    private static UnseenHandler HandlerOfCurrent() => (UnseenHandler)((NativeFunction)Agent.Current.CurrentNative!).State!;

    /// <summary>The function <paramref name="handler"/> stands for, for where script or the host gets to see it. The caller bills it.</summary>
    internal static NativeFunction HandlerFunction(Realm r, UnseenHandler handler, bool rejection)
    {
        NativeFunction f = r.AnonymousFn(rejection ? RejectionFunction : FulfilmentFunction);
        f.State = handler;
        return f;
    }

    /// <summary>
    /// What calling a resolving function of <paramref name="p"/> does, for one that would never have been visible to script and so is not
    /// made. It counts as that call of a built-in all the same: stops are recorded by the number of the call.
    /// </summary>
    internal static void SettleAsResolvingFunction(Agent agent, Realm realm, PromiseObject p, bool reject, JsValue value, ThrowPoint at = default)
    {
        agent.Descend();
        Realm saved = agent.Realm;
        ThrowPoint rejecting = agent.RejectingAt;
        NativeFunction? caller = agent.CurrentNative;
        JsValue callerThis = agent.CurrentNativeThis;
        bool settling = agent.Settling;
        try
        {
            agent.EnterNative();

            // A stack leaves a resolving function out, as it does no built-in at all.
            // Host code reached from here is still called from a job that is running, as it was from the function.
            agent.CurrentNative = null;
            agent.Settling = true;
            agent.Realm = realm;
            if (reject)
            {
                agent.RejectingAt = at;
                Reject(p, value);
            }
            else
            {
                ResolveWith(p, value);
            }
        }
        finally
        {
            agent.RejectingAt = rejecting;
            agent.CurrentNative = caller;
            agent.CurrentNativeThis = callerThis;
            agent.Settling = settling;
            agent.Realm = saved;
            agent.Ascend();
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
        if (Agent.Current.JobHost is null && resolution.Ref is PromiseObject adopted && IsThen(then, out NativeFunction? intrinsic) && intrinsic.Realm == realm)
        {
            Agent agent = Agent.Current;
            agent.EnqueueCaptured(
                new AdoptPromiseJob(p, adopted, intrinsic) { NativeRealm = realm, Context = agent.CaptureJobContext() },
                intrinsic.Realm);
            return;
        }

        HostJobCallback? thenJob = Agent.Current.JobHost?.Make((JsObject)then.Ref!, realm);
        Agent current = Agent.Current;
        current.EnqueueCaptured(
            new ThenableJob(p, resolution, (JsObject)then.Ref!, thenJob) { NativeRealm = realm, Context = current.CaptureJobContext() },
            ScriptEngine.RealmOfCallee(then));
    }

    internal static void Fulfill(PromiseObject p, JsValue v)
    {
        object? waiting = p.Reactions;
        p.Reactions = null;
        p.Result = v;
        p.State = 1;
        p.AwaitedBy = null;
        if (waiting is not null)
        {
            EnqueueAll(waiting, v, true);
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
            at = agent.RejectingAt.IsNone ? agent.Here() : agent.RejectingAt;
        }

        p.RejectedAt = at;

        object? waiting = p.Reactions;
        p.Reactions = null;
        p.Result = reason;
        p.State = 2;
        if (!p.IsHandled)
        {
            // Listed first: the tracker may throw, into a resolving function that swallows it, and the rejection must still be reported.
            Agent.Current.UnhandledRejections.Add(p);
            Agent.Current.Host.PromiseRejectionTracker(p, false);
        }

        if (waiting is not null)
        {
            EnqueueAll(waiting, reason, false, p.RejectedAt);
        }
    }

    private static void EnqueueAll(object waiting, JsValue arg, bool fulfilled, ThrowPoint at = default)
    {
        if (waiting is PromiseJob one)
        {
            EnqueueReaction(one, arg, fulfilled, at);
            return;
        }

        foreach (PromiseJob r in (List<PromiseJob>)waiting)
        {
            EnqueueReaction(r, arg, fulfilled, at);
        }
    }

    private static void EnqueueReaction(PromiseJob r, JsValue arg, bool fulfilled, ThrowPoint at = default)
    {
        r.Argument = arg;
        r.Fulfilled = fulfilled;
        r.At = at;
        Agent.Current.EnqueueCaptured(r, r.JobRealm);
    }

    /// <summary>A handler as a reaction keeps it: the function, or nothing when the value is none.</summary>
    internal static object? Handler(JsValue v) => Ops.IsCallable(v) ? v.Ref : null;

    /// <summary>Whether <paramref name="then"/> is <c>Promise.prototype.then</c> of its realm.</summary>
    internal static bool IsThen(JsValue then, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out NativeFunction? intrinsic)
    {
        intrinsic = then.Ref is NativeFunction f && ReferenceEquals(f.Fn, f.Realm.PromiseThen) ? f : null;
        return intrinsic is not null;
    }

    /// <summary>The body of <c>Promise.prototype.then</c> (27.2.5.4) once the receiver is known to be a promise.</summary>
    internal static JsValue Then(Realm r, PromiseObject p, object? onFulfilled, object? onRejected)
    {
        JsObject ctor = r.PromiseConstructor;
        JsObject c = Ops.SpeciesConstructor(p, ctor);
        if (ReferenceEquals(c, ctor))
        {
            PromiseObject derived = NewPromise(r);
            PerformThen(p, onFulfilled, onRejected, derived);
            return JsValue.FromObject(derived);
        }

        PromiseCapability cap = NewCapability(JsValue.FromObject(c));
        // Functions of the engine's own are made after all: a promise of another constructor gets what it would have got.
        PerformThen(p, Made(r, onFulfilled, false), Made(r, onRejected, true), cap);
        return JsValue.FromObject(cap.Promise);

        static object? Made(Realm r, object? handler, bool rejection)
            => handler is UnseenHandler unseen ? HandlerFunction(r, unseen, rejection) : handler;
    }

    /// <summary>
    /// Calls <paramref name="then"/>, a realm's own <c>then</c>, on <paramref name="p"/> from inside the engine: what
    /// <c>Call</c> would do, but the handlers need not be functions and the promise returned is the caller's to drop.
    /// </summary>
    internal static void CallThen(Agent agent, NativeFunction then, PromiseObject p, object? onFulfilled, object? onRejected)
    {
        agent.Descend();
        Realm saved = agent.Realm;
        NativeFunction? caller = agent.CurrentNative;
        JsValue callerThis = agent.CurrentNativeThis;
        try
        {
            agent.EnterNative();
            agent.CurrentNative = then;
            agent.CurrentNativeThis = JsValue.FromObject(p);
            agent.Realm = then.Realm;
            Then(then.Realm, p, onFulfilled, onRejected);
        }
        finally
        {
            agent.CurrentNative = caller;
            agent.CurrentNativeThis = callerThis;
            agent.Realm = saved;
            agent.Ascend();
        }
    }

    /// <summary>PerformPromiseThen (27.2.5.4.1).</summary>
    internal static void PerformThen(PromiseObject p, object? onFulfilled, object? onRejected, object target)
    {
        const int charged = ReactionBytes + CapabilityBytes;
        Agent.CurrentOrNull?.Alloc(charged);
        var r = new Reaction
        {
            Charged = charged,
            ChargedTo = Agent.CurrentOrNull?.AllocationBudget ?? 0,
            Target = target,
            NativeRealm = target is PromiseObject ? Agent.Current.Realm : null,
            OnFulfilled = onFulfilled,
            OnRejected = onRejected,
        };
        if (Agent.CurrentOrNull?.JobHost is { } jobs)
        {
            // 27.2.5.4.1 PerformPromiseThen: HostMakeJobCallback (9.5) for each handler
            Realm realm = Agent.Current.Realm;
            HostJobCallback? fulfilled = onFulfilled is JsObject f ? jobs.Make(f, realm) : null;
            HostJobCallback? rejected = onRejected is JsObject j ? jobs.Make(j, realm) : null;
            r.Captured = (fulfilled, rejected);
        }

        AddReaction(p, r);
    }

    /// <summary>Await's continuation: PerformPromiseThen with native handlers and no result capability.</summary>
    internal static void ThenNative(PromiseObject p, Action<JsValue> ok, Action<JsValue> err) => ThenNative(Agent.CurrentOrNull?.Realm, p, ok, err);

    /// <summary>A null <paramref name="realm"/> is for the host's own reactions, which are told of the outcome whatever is released.</summary>
    internal static void ThenNative(Realm? realm, PromiseObject p, Action<JsValue> ok, Action<JsValue> err)
    {
        Agent.CurrentOrNull?.Alloc(ReactionBytes);
        AddReaction(p, new NativeReaction(ok, err) { NativeRealm = realm, Charged = ReactionBytes, ChargedTo = Agent.CurrentOrNull?.AllocationBudget ?? 0 });
    }

    /// <summary>Await on <paramref name="p"/>: PerformPromiseThen whose handlers resume <paramref name="f"/>.</summary>
    internal static void ThenResume(Realm realm, PromiseObject p, Frame f)
    {
        Agent agent = Agent.Current;
        agent.Alloc(ReactionBytes);
        AddReaction(p, Resumption(agent, realm, f));
    }

    /// <summary>
    /// Await on a value that is no object: the promise it would be wrapped in is fulfilled at once and seen by nobody, so only its bill
    /// and the job remain.
    /// </summary>
    internal static void ResumeWith(Realm realm, JsValue value, Frame f)
    {
        Agent agent = Agent.Current;
        agent.Alloc(PromiseBytes);
        agent.Alloc(ReactionBytes);
        AwaitReaction r = Resumption(agent, realm, f);
        r.Context = agent.CaptureJobContext();
        EnqueueReaction(r, value, true);
    }

    private static AwaitReaction Resumption(Agent agent, Realm realm, Frame f)
    {
        AwaitReaction r = f.Resumption ??= new AwaitReaction(f);
        r.NativeRealm = realm;
        r.Charged = ReactionBytes;
        r.ChargedTo = agent.AllocationBudget;
        return r;
    }

    private static void AddReaction(PromiseObject p, PromiseJob r)
    {
        // 27.2.5.4.1: the job this reaction becomes is set up here, whenever the promise settles.
        r.Context = Agent.CurrentOrNull?.CaptureJobContext();
        if (p.State == 0)
        {
            switch (p.Reactions)
            {
                case null:
                    p.Reactions = r;
                    break;
                case List<PromiseJob> list:
                    list.Add(r);
                    break;
                case var one:
                    p.Reactions = new List<PromiseJob> { (PromiseJob)one, r };
                    break;
            }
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

        Agent agent = Agent.Current;
        if (ReferenceEquals(c.Ref, agent.Realm.PromiseConstructor))
        {
            // Nobody would see the resolving functions.
            PromiseObject made = NewPromise(agent.Realm);
            SettleAsResolvingFunction(agent, agent.Realm, made, false, x);
            return made;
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

/// <summary>NewPromiseResolveThenableJob (27.2.2.2): calls the thenable's <c>then</c> with a pair of resolving functions of the promise.</summary>
internal sealed class ThenableJob(PromiseObject promise, JsValue resolution, JsObject then, HostJobCallback? captured) : PromiseJob
{
    internal JsObject Then => then;

    protected override void React(Agent agent)
    {
        // The resolving functions are of the realm that was running when the job was queued.
        (JsObject res, JsObject rej) = Promises.ResolvingFunctions(NativeRealm!, promise);
        try
        {
            JsValue[] resolvers = [JsValue.FromObject(res), JsValue.FromObject(rej)];

            // 27.2.2.2 step: the call goes through HostCallJobCallback (9.5) when the host captured then
            if (captured is not null)
            {
                agent.JobHost!.Call(captured, resolution, resolvers);
            }
            else
            {
                then.Call(resolution, resolvers);
            }
        }
        catch (JsException e)
        {
            Promises.CallReject(JsValue.FromObject(rej), e.Value, e.Site);
        }
    }
}

/// <summary>
/// NewPromiseResolveThenableJob (27.2.2.2) for a promise that is to be followed with the realm's own <c>then</c>, on the engine's own
/// queue: no one could hold the resolving functions, so none are made.
/// </summary>
internal sealed class AdoptPromiseJob(PromiseObject promise, PromiseObject adopted, NativeFunction then) : PromiseJob
{
    internal override Realm? JobRealm => then.Realm;

    protected override void React(Agent agent)
    {
        var follow = new Follow(promise);
        try
        {
            Promises.CallThen(agent, then, adopted, follow, follow);
        }
        catch (JsException e)
        {
            Promises.SettleAsResolvingFunction(agent, NativeRealm!, promise, true, e.Value, e.Site);
        }
    }

    // The pair of resolving functions of the promise; only one of the two is ever called.
    private sealed class Follow(PromiseObject promise) : UnseenHandler
    {
        internal override JsValue Handle(JsValue argument, bool rejection)
        {
            if (rejection)
            {
                Promises.Reject(promise, argument);
            }
            else
            {
                Promises.ResolveWith(promise, argument);
            }

            return default;
        }
    }
}
