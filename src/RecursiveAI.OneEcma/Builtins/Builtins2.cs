using System.Text;

namespace RecursiveAI.OneEcma;

internal static partial class Builtins
{
    private sealed class StringIteratorObject : JsObject
    {
        internal string? Text;
        internal int Pos;

        internal StringIteratorObject(JsObject proto)
            : base(proto)
        {
        }
    }

    // ---- Promise ------------------------------------------------------------------------------------------------------------

    private static void SetupPromise(Realm r)
    {
        var proto = r.NewObject();
        r.PromisePrototype = proto;
        NativeFunction ctor = r.Ctor("Promise", 1, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Promise constructor cannot be invoked without 'new'");
            }

            if (!Ops.IsCallable(A(a, 0)))
            {
                throw Errors.Type("Promise resolver " + Ops.DisplayValue(A(a, 0)) + " is not a function");
            }

            Agent.CurrentOrNull?.Alloc(Promises.PromiseBytes);
            var p = new PromiseObject(Ops.GetPrototypeFromConstructor(nt, x => x.PromisePrototype));
            (JsObject res, JsObject rej) = Promises.ResolvingFunctions(r, p);
            try
            {
                Ops.Call(A(a, 0), default, [JsValue.FromObject(res), JsValue.FromObject(rej)]);
            }
            catch (JsException e)
            {
                Promises.CallReject(JsValue.FromObject(rej), e.Value, e.Site);
            }

            return JsValue.FromObject(p);
        }, proto);
        r.PromiseConstructor = ctor;
        r.Getter(ctor, new PropertyKey(WellKnown.Species), "[Symbol.species]", (t, a, nt) => t);
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Promise"), PropFlags.Configurable);
        NativeFn then = (t, a, nt) =>
        {
            if (t.Ref is not PromiseObject p)
            {
                throw Errors.Type("Method Promise.prototype.then called on incompatible receiver " + Ops.DisplayValue(t));
            }

            return Promises.Then(r, p, Promises.Handler(A(a, 0)), Promises.Handler(A(a, 1)));
        };
        r.PromiseThen = then;
        r.Method(proto, "then", 2, then);
        r.Method(proto, "catch", 1, (t, a, nt) => Ops.Invoke(t, "then", [default, A(a, 0)]));
        r.Method(proto, "finally", 1, (t, a, nt) =>
        {
            if (t.Ref is not JsObject p)
            {
                throw Errors.Type("Promise.prototype.finally called on a non-object");
            }

            JsObject c = Ops.SpeciesConstructor(p, ctor);
            JsValue onFinally = A(a, 0);
            if (!Ops.IsCallable(onFinally))
            {
                return Ops.Invoke(t, "then", [onFinally, onFinally]);
            }

            var thenFinally = r.Fn(string.Empty, 1, (t2, a2, nt2) =>
            {
                JsValue result = Ops.Call(onFinally, default);
                JsObject promise = Promises.PromiseResolve(JsValue.FromObject(c), result);
                JsValue value = A(a2, 0);
                return Ops.Invoke(JsValue.FromObject(promise), "then", [JsValue.FromObject(r.Fn(string.Empty, 0, (t3, a3, nt3) => value))]);
            });
            var catchFinally = r.Fn(string.Empty, 1, (t2, a2, nt2) =>
            {
                // The reason passes through: it keeps the place it was thrown.
                ThrowPoint from = Agent.Current.ReactionReasonAt;
                JsValue result = Ops.Call(onFinally, default);
                JsObject promise = Promises.PromiseResolve(JsValue.FromObject(c), result);
                JsValue reason = A(a2, 0);
                return Ops.Invoke(JsValue.FromObject(promise), "then", [JsValue.FromObject(r.Fn(string.Empty, 0, (t3, a3, nt3) => throw new JsException(reason) { Site = from }))]);
            });
            return Ops.Invoke(t, "then", [JsValue.FromObject(thenFinally), JsValue.FromObject(catchFinally)]);
        });
        r.Method(ctor, "resolve", 1, (t, a, nt) =>
        {
            if (!t.IsObject)
            {
                throw Errors.Type("PromiseResolve called on non-object");
            }

            return JsValue.FromObject(Promises.PromiseResolve(t, A(a, 0)));
        });
        r.Method(ctor, "reject", 1, (t, a, nt) =>
        {
            PromiseCapability cap = Promises.NewCapability(t);
            Ops.Call(cap.Reject, default, [A(a, 0)]);
            return JsValue.FromObject(cap.Promise);
        });
        r.Method(ctor, "withResolvers", 0, (t, a, nt) =>
        {
            PromiseCapability cap = Promises.NewCapability(t);
            var o = r.NewObject();
            o.CreateDataProperty("promise", JsValue.FromObject(cap.Promise));
            o.CreateDataProperty("resolve", cap.Resolve);
            o.CreateDataProperty("reject", cap.Reject);
            return JsValue.FromObject(o);
        });
        foreach (string kind in new[] { "all", "allSettled", "any", "race" })
        {
            r.Method(ctor, kind, 1, (t, a, nt) => Combinator(r, kind, t, A(a, 0)));
        }
    }

    private static JsValue Combinator(Realm r, string kind, JsValue c, JsValue iterable)
    {
        PromiseCapability cap = Promises.NewCapability(c);
        bool ownPromise = ReferenceEquals(c.Ref, r.PromiseConstructor);
        try
        {
            JsValue resolveFn = ((JsObject)c.Ref!).Get("resolve");
            if (!Ops.IsCallable(resolveFn))
            {
                throw Errors.Type("Promise resolve or reject function is not callable");
            }

            IteratorRecord rec = Ops.GetIterator(iterable);
            var state = new CombinatorState(r, kind, cap);

            JsException? abrupt = null;
            try
            {
                while (Ops.IteratorStepValue(rec, out JsValue next))
                {
                    // Each element makes a promise, a pair of reaction functions and a list slot; charge for that work and memory, since the
                    // user's next() is only one call's worth of fuel.
                    Agent.Current.Charge(16);
                    Agent agent = Agent.Current;
                    agent.Alloc(kind == "race" ? 160 : 400);
                    object? onF;
                    object? onR;
                    if (kind == "race")
                    {
                        state.Values.Add(default);
                        JsValue np = Ops.Call(resolveFn, c, [next]);
                        Ops.Invoke(np, "then", [cap.Resolve, cap.Reject]);
                    }
                    else
                    {
                        var element = new CombinatorElement(state, state.Values.Count);
                        state.Values.Add(default);
                        JsValue np = Ops.Call(resolveFn, c, [next]);
                        state.Remaining++;
                        onF = kind == "any" ? cap.Resolve.Ref : element;
                        onR = kind == "all" ? cap.Reject.Ref : element;
                        // The element functions are billed here whether or not they are made, one at a time: a limit reached at the
                        // first leaves the second unbilled, and the polls fall where they did.
                        agent.Alloc(Realm.NativeFunctionBytes);
                        if (kind == "allSettled")
                        {
                            agent.Alloc(Realm.NativeFunctionBytes);
                        }

                        JsValue then = Ops.GetV(np, "then");
                        // The realm's own then on a promise hands a handler to nobody but the job, unless a host watches the jobs.
                        if (agent.JobHost is null && ownPromise && np.Ref is PromiseObject p && Promises.IsThen(then, out NativeFunction? intrinsic) && intrinsic.Realm == r)
                        {
                            Promises.CallThen(agent, intrinsic, p, onF, onR);
                        }
                        else
                        {
                            if (!Ops.IsCallable(then))
                            {
                                throw Errors.Type(Ops.DisplayValue(then) + " is not a function");
                            }

                            ((JsObject)then.Ref!).Call(np, [Function(onF!, false), Function(onR!, true)]);
                        }

                        JsValue Function(object handler, bool rejection)
                            => JsValue.FromObject(handler as JsObject ?? Promises.HandlerFunction(r, (UnseenHandler)handler, rejection));
                    }
                }

                if (kind != "race")
                {
                    state.Finish();
                }
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt is not null)
                {
                    if (!rec.Done)
                    {
                        Ops.IteratorCloseSilently(rec);
                    }
                }
            }
        }
        catch (JsException e)
        {
            Promises.CallReject(cap.Reject, e.Value, e.Site);
        }

        return JsValue.FromObject(cap.Promise);
    }

    private sealed class CombinatorState(Realm realm, string kind, PromiseCapability capability)
    {
        internal readonly Realm Realm = realm;
        internal readonly string Kind = kind;
        internal readonly PromiseCapability Capability = capability;
        internal readonly List<JsValue> Values = [];
        internal int Remaining = 1;

        internal void Finish()
        {
            if (--Remaining != 0)
            {
                return;
            }

            if (Kind == "any")
            {
                var err = Realm.NewError("AggregateError", "All promises were rejected");
                err.DefineDirect("errors", JsValue.FromObject(Ops.CreateArray(Values)), PropFlags.Hidden);
                Ops.Call(Capability.Reject, default, [JsValue.FromObject(err)]);
            }
            else
            {
                Ops.Call(Capability.Resolve, default, [JsValue.FromObject(Ops.CreateArray(Values))]);
            }
        }
    }

    /// <summary>The element functions of one value given to <c>all</c>, <c>allSettled</c> or <c>any</c> (27.2.4).</summary>
    private sealed class CombinatorElement(CombinatorState state, int index) : UnseenHandler
    {
        private bool _called;

        internal override JsValue Handle(JsValue argument, bool rejection)
        {
            if (_called)
            {
                return default;
            }

            _called = true;
            if (state.Kind == "allSettled")
            {
                var o = state.Realm.NewObject();
                o.CreateDataProperty("status", Ops.Str(rejection ? "rejected" : "fulfilled"));
                o.CreateDataProperty(rejection ? "reason" : "value", argument);
                argument = JsValue.FromObject(o);
            }

            state.Values[index] = argument;
            state.Finish();
            return default;
        }
    }

    // ---- generators ---------------------------------------------------------------------------------------------------------------

    private static void SetupGenerators(Realm r)
    {
        // %GeneratorFunction.prototype% and %GeneratorFunction.prototype.prototype%
        r.GeneratorFunctionPrototype = new JsObject(r.FunctionPrototype);
        r.GeneratorPrototype = new JsObject(r.IteratorPrototype);
        r.Method(r.GeneratorPrototype, "next", 1, (t, a, nt) => Generators.Resume(t, ResumeMode.Next, A(a, 0), "next"));
        r.Method(r.GeneratorPrototype, "return", 1, (t, a, nt) => Generators.Resume(t, ResumeMode.Return, A(a, 0), "return"));
        r.Method(r.GeneratorPrototype, "throw", 1, (t, a, nt) => Generators.Resume(t, ResumeMode.Throw, A(a, 0), "throw"));
        r.GeneratorPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Generator"), PropFlags.Configurable);
        r.GeneratorFunctionPrototype.DefineDirect("prototype", JsValue.FromObject(r.GeneratorPrototype), PropFlags.Configurable);
        r.GeneratorPrototype.DefineDirect("constructor", JsValue.FromObject(r.GeneratorFunctionPrototype), PropFlags.Configurable);
        r.GeneratorFunctionPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("GeneratorFunction"), PropFlags.Configurable);
        MakeFunctionCtor(r, "GeneratorFunction", "generator", r.GeneratorFunctionPrototype);

        r.AsyncGeneratorFunctionPrototype = new JsObject(r.FunctionPrototype);
        r.AsyncGeneratorPrototype = new JsObject(r.AsyncIteratorPrototype);
        r.Method(r.AsyncGeneratorPrototype, "next", 1, (t, a, nt) => Generators.AsyncEnqueue(t, ResumeMode.Next, A(a, 0)));
        r.Method(r.AsyncGeneratorPrototype, "return", 1, (t, a, nt) => Generators.AsyncEnqueue(t, ResumeMode.Return, A(a, 0)));
        r.Method(r.AsyncGeneratorPrototype, "throw", 1, (t, a, nt) => Generators.AsyncEnqueue(t, ResumeMode.Throw, A(a, 0)));
        r.AsyncGeneratorPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("AsyncGenerator"), PropFlags.Configurable);
        r.AsyncGeneratorFunctionPrototype.DefineDirect("prototype", JsValue.FromObject(r.AsyncGeneratorPrototype), PropFlags.Configurable);
        r.AsyncGeneratorPrototype.DefineDirect("constructor", JsValue.FromObject(r.AsyncGeneratorFunctionPrototype), PropFlags.Configurable);
        r.AsyncGeneratorFunctionPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("AsyncGeneratorFunction"), PropFlags.Configurable);
        MakeFunctionCtor(r, "AsyncGeneratorFunction", "asyncGenerator", r.AsyncGeneratorFunctionPrototype);

        r.AsyncFunctionPrototype = new JsObject(r.FunctionPrototype);
        r.AsyncFunctionPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("AsyncFunction"), PropFlags.Configurable);
        MakeFunctionCtor(r, "AsyncFunction", "async", r.AsyncFunctionPrototype);

        // %AsyncFromSyncIteratorPrototype% (27.1.4)
        r.AsyncFromSyncIteratorPrototype = new JsObject(r.AsyncIteratorPrototype);
        foreach (string m in new[] { "next", "return", "throw" })
        {
            r.Method(r.AsyncFromSyncIteratorPrototype, m, 1, (t, a, nt) => AsyncFromSync.Step((AsyncFromSyncObject)t.Ref!, m, a));
        }
    }

    private static void MakeFunctionCtor(Realm r, string name, string kind, JsObject proto)
    {
        var f = new NativeFunction(r, name, 1, (t, a, nt) => DynamicFunction(r, a, nt, kind), true, (JsObject)r.Intrinsics["%Function%"]);
        f.DefineDirect("prototype", JsValue.FromObject(proto), PropFlags.None);
        proto.DefineDirect("constructor", JsValue.FromObject(f), PropFlags.Configurable);
        r.Intrinsics["%" + name + "%"] = f;
        r.Intrinsics[kind] = f;
    }
}

internal sealed class AsyncFromSyncObject : JsObject
{
    internal IteratorRecord Sync = null!;

    internal AsyncFromSyncObject(JsObject proto)
        : base(proto)
    {
    }
}

/// <summary>CreateAsyncFromSyncIterator (27.1.6).</summary>
internal static class AsyncFromSync
{
    internal static IteratorRecord Create(IteratorRecord sync)
    {
        Realm r = Agent.Current.Realm;
        var o = new AsyncFromSyncObject(r.AsyncFromSyncIteratorPrototype) { Sync = sync };
        return new IteratorRecord(o, o.Get("next"));
    }

    internal static JsValue Step(AsyncFromSyncObject o, string method, ReadOnlySpan<JsValue> args)
    {
        Realm r = Agent.Current.Realm;
        // Its resolving functions would be seen by nobody.
        PromiseObject promise = Promises.NewPromise(r);
        IteratorRecord sync = o.Sync;
        try
        {
            JsValue result;
            if (method == "next")
            {
                result = args.Length > 0 ? Ops.Call(sync.Next, JsValue.FromObject(sync.Iterator), [args[0]]) : Ops.Call(sync.Next, JsValue.FromObject(sync.Iterator));
            }
            else
            {
                JsValue m = Ops.GetMethod(JsValue.FromObject(sync.Iterator), method);
                if (m.IsUndefined)
                {
                    if (method == "return")
                    {
                        Promises.SettleAsResolvingFunction(Agent.Current, r, promise, false, JsValue.FromObject(Ops.CreateIterResult(Ops.Arg(args, 0), true)));
                        return JsValue.FromObject(promise);
                    }

                    // 27.1.4.4 step 8: close the sync iterator (an error from return() wins), then reject with a TypeError.
                    Ops.IteratorClose(sync);
                    throw Errors.Type("The iterator does not provide a 'throw' method");
                }

                result = args.Length > 0 ? ((JsObject)m.Ref!).Call(JsValue.FromObject(sync.Iterator), [args[0]]) : ((JsObject)m.Ref!).Call(JsValue.FromObject(sync.Iterator), default);
            }

            if (result.Ref is not JsObject ro)
            {
                throw Errors.Type("Iterator result " + Ops.DisplayValue(result) + " is not an object");
            }

            bool done = Ops.ToBoolean(ro.Get("done"));
            JsValue value = ro.Get("value");
            bool closeOnRejection = method != "return";
            JsObject vw;
            JsException? abrupt2 = null;
            try
            {
                vw = Promises.PromiseResolve(JsValue.FromObject(r.PromiseConstructor), value);
            }
            catch (Exception e) when ((!done && closeOnRejection) && Unwind.Note(e, ref abrupt2))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt2 is not null)
                {
                    // 27.1.5.4 step 7: a failing PromiseResolve closes the sync iterator before the rejection.
                    Ops.IteratorCloseSilently(sync);
                }
            }

            var unwrap = new Unwrap(sync, done);
            bool close = !done && closeOnRejection;
            Agent agent = Agent.Current;
            // Billed one at a time, as when both were made.
            agent.Alloc(Realm.NativeFunctionBytes);
            if (close)
            {
                agent.Alloc(Realm.NativeFunctionBytes);
            }

            bool made = agent.JobHost is not null;
            Promises.PerformThen(
                (PromiseObject)vw,
                made ? Promises.HandlerFunction(r, unwrap, false) : unwrap,
                !close ? null : made ? Promises.HandlerFunction(r, unwrap, true) : unwrap,
                promise);
        }
        catch (JsException e)
        {
            Promises.SettleAsResolvingFunction(Agent.Current, r, promise, true, e.Value, e.Site);
        }

        return JsValue.FromObject(promise);
    }

    /// <summary>The two reactions of a step: one makes the iterator result of the awaited value, one closes the sync iterator on a rejection.</summary>
    private sealed class Unwrap(IteratorRecord sync, bool done) : UnseenHandler
    {
        internal override JsValue Handle(JsValue argument, bool rejection)
        {
            if (rejection)
            {
                Ops.IteratorCloseSilently(sync);
                throw new JsException(argument);
            }

            return JsValue.FromObject(Ops.CreateIterResult(argument, done));
        }
    }
}
