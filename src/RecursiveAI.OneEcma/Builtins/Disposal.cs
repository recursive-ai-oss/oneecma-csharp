namespace RecursiveAI.OneEcma;

/// <summary>A DisposableStack or AsyncDisposableStack instance (ECMA-262 27.3, 27.4): its state and [[DisposableResourceStack]].</summary>
internal sealed class DisposableStackObject : JsObject
{
    internal DisposableStackObject(JsObject proto, bool async)
        : base(proto)
    {
        Async = async;
        Record.Holder = this;
    }

    /// <summary>What a stack object is billed.</summary>
    internal const int Bytes = 128;

    internal bool Async { get; }

    /// <summary>[[DisposableState]] or [[AsyncDisposableState]] is disposed.</summary>
    internal bool Disposed;

    internal DisposeRecord Record = new();

    internal override string ClassName => Async ? "AsyncDisposableStack" : "DisposableStack";
}

internal static partial class Builtins
{
    /// <summary>The SuppressedError DisposeResources makes when a second error follows the first (7.5.4).</summary>
    internal static JsError NewSuppressedError(Realm r, JsValue error, JsValue suppressed)
    {
        // V8 words the message; the specification leaves it out.
        JsError e = r.NewError("SuppressedError", "An error was suppressed during disposal");
        e.DefineDirect("error", error, PropFlags.Hidden);
        e.DefineDirect("suppressed", suppressed, PropFlags.Hidden);
        return e;
    }

    private static void SetupDisposal(Realm r)
    {
        SetupSuppressedError(r);
        SetupDisposableStack(r, async: false);
        SetupDisposableStack(r, async: true);
    }

    /// <summary>The disposal methods on the iterator prototypes. They belong to the iterator area, so a script that looks them up finds them.</summary>
    private static void SetupIteratorDisposal(Realm r)
    {
        // 27.1.3.3.17 Iterator.prototype[%Symbol.dispose%]
        r.Method(r.IteratorPrototype, WellKnown.Dispose, "[Symbol.dispose]", 0, (t, a, nt) =>
        {
            JsValue ret = Ops.GetMethod(t, new PropertyKey("return"));
            if (!ret.IsUndefined)
            {
                Ops.Call(ret, t);
            }

            return default;
        });

        // 27.1.4.1 %AsyncIteratorPrototype%[%Symbol.asyncDispose%]
        r.Method(r.AsyncIteratorPrototype, WellKnown.AsyncDispose, "[Symbol.asyncDispose]", 0, (t, a, nt) =>
        {
            PromiseObject p = Promises.NewPromise(r);
            try
            {
                JsValue ret = Ops.GetMethod(t, new PropertyKey("return"));
                if (ret.IsUndefined)
                {
                    Promises.ResolveWith(p, default);
                }
                else
                {
                    JsValue result = Ops.Call(ret, t);
                    var wrapper = (PromiseObject)Promises.PromiseResolve(JsValue.FromObject((JsObject)r.Intrinsics["%Promise%"]), result);
                    Promises.ThenNative(wrapper, _ => Promises.ResolveWith(p, default), err => Promises.Reject(p, err, wrapper.RejectedAt));
                }
            }
            catch (JsException e)
            {
                Promises.Reject(p, e.Value, e.Site);
            }

            return JsValue.FromObject(p);
        });
    }

    // ---- SuppressedError (20.5.8) --------------------------------------------------------------------

    private static void SetupSuppressedError(Realm r)
    {
        var proto = new JsObject(r.ErrorPrototype);
        r.ErrorPrototypes["SuppressedError"] = proto;
        var ctor = new NativeFunction(r, "SuppressedError", 3, (t, a, nt) =>
        {
            JsObject newTarget = nt ?? (JsObject)r.Intrinsics["%SuppressedError%"];
            JsObject p = Ops.GetPrototypeFromConstructor(newTarget, rr => rr.ErrorPrototypes["SuppressedError"]);
            var e = new JsError(p);
            string? msg = A(a, 2).IsUndefined ? null : Ops.ToStr(A(a, 2));
            // `message`, `error` and `suppressed` are defined in that order, with the captured stack ahead of them.
            r.InitError(e, null, nt);
            if (msg is not null)
            {
                e.DefineDirect("message", Ops.Str(msg), PropFlags.Hidden);
            }

            e.DefineDirect("error", A(a, 0), PropFlags.Hidden);
            e.DefineDirect("suppressed", A(a, 1), PropFlags.Hidden);
            return JsValue.FromObject(e);
        }, true, (JsObject)r.Intrinsics["%Error%"]);
        ctor.DefineDirect("prototype", JsValue.FromObject(proto), PropFlags.None);
        proto.DefineDirect("constructor", JsValue.FromObject(ctor), PropFlags.Hidden);
        r.Global.DefineDirect("SuppressedError", JsValue.FromObject(ctor), PropFlags.Hidden);
        r.Intrinsics["%SuppressedError%"] = ctor;
        Realm.Value(proto, "name", Ops.Str("SuppressedError"));
        Realm.Value(proto, "message", Ops.Str(string.Empty));
    }

    // ---- DisposableStack and AsyncDisposableStack (27.3, 27.4) -----------------------------------------

    private static void SetupDisposableStack(Realm r, bool async)
    {
        string name = async ? "AsyncDisposableStack" : "DisposableStack";
        var proto = r.NewObject();
        r.Intrinsics["%" + name + ".prototype%"] = proto;
        r.Ctor(name, 0, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor " + name + " requires 'new'");
            }

            JsObject p = Ops.GetPrototypeFromConstructor(nt, x => x.Intrinsics["%" + name + ".prototype%"]);
            r.Agent.Alloc(DisposableStackObject.Bytes);
            return JsValue.FromObject(new DisposableStackObject(p, async));
        }, proto);

        // RequireInternalSlot(this, [[DisposableState]]), then the disposed check the methods share.
        DisposableStackObject This(JsValue t, string method) =>
            t.Ref is DisposableStackObject s && s.Async == async ? s : throw Incompat(name + ".prototype." + method, t);

        DisposableStackObject Pending(JsValue t, string method)
        {
            DisposableStackObject s = This(t, method);
            if (s.Disposed)
            {
                // V8 says "DisposableStack" here for both classes.
                throw Errors.Make("ReferenceError", "Cannot call " + name + ".prototype." + method + " on an already-disposed DisposableStack");
            }

            return s;
        }

        r.Method(proto, "adopt", 2, (t, a, nt) =>
        {
            DisposableStackObject s = Pending(t, "adopt");
            JsValue value = A(a, 0);
            JsValue onDispose = A(a, 1);
            if (!Ops.IsCallable(onDispose))
            {
                throw Errors.Type(Ops.DisplayValue(onDispose) + " is not a function");
            }

            s.AskBeforeChange(JsMutationKind.AddEntry, value);
            r.Agent.Alloc(DisposeRecord.EntryBytes);
            NativeFunction closure = r.Fn(string.Empty, 0, (t2, a2, nt2) => Ops.Call(onDispose, default, [value]));
            s.Record.AddMethod(JsValue.FromObject(closure), async);
            return value;
        });
        r.Method(proto, "defer", 1, (t, a, nt) =>
        {
            DisposableStackObject s = Pending(t, "defer");
            JsValue onDispose = A(a, 0);
            if (!Ops.IsCallable(onDispose))
            {
                throw Errors.Type(Ops.DisplayValue(onDispose) + " is not a function");
            }

            s.AskBeforeChange(JsMutationKind.AddEntry, onDispose);
            r.Agent.Alloc(DisposeRecord.EntryBytes);
            s.Record.AddMethod(onDispose, async);
            return default;
        });
        NativeFunction disposeFn;
        if (async)
        {
            // 27.4.3.4: an async method, so a bad receiver rejects instead of throwing.
            disposeFn = r.MethodNow(proto, "disposeAsync", 0, (t, a, nt) =>
            {
                PromiseObject p = Promises.NewPromise(r);
                try
                {
                    if (t.Ref is not DisposableStackObject { Async: true } s)
                    {
                        throw Errors.Type("Receiver is not an AsyncDisposableStack");
                    }

                    if (s.Disposed)
                    {
                        Promises.ResolveWith(p, default);
                    }
                    else
                    {
                        // A refusal rejects the promise, as every error of this method does.
                        s.AskBeforeChange(JsMutationKind.ReleaseEntries);
                        s.Disposed = true;
                        RunDisposalAsync(r, s.Record, p);
                    }
                }
                catch (JsException e)
                {
                    Promises.Reject(p, e.Value, e.Site);
                }

                return JsValue.FromObject(p);
            });
        }
        else
        {
            disposeFn = r.MethodNow(proto, "dispose", 0, (t, a, nt) =>
            {
                DisposableStackObject s = This(t, "dispose");
                if (s.Disposed)
                {
                    return default;
                }

                s.AskBeforeChange(JsMutationKind.ReleaseEntries);
                s.Disposed = true;
                s.Record.RunSync();
                return default;
            });
        }

        r.Getter(proto, new PropertyKey("disposed"), "disposed", (t, a, nt) => JsValue.FromBoolean(This(t, "disposed").Disposed));
        r.Method(proto, "move", 0, (t, a, nt) =>
        {
            DisposableStackObject s = Pending(t, "move");
            s.AskBeforeChange(JsMutationKind.ReleaseEntries);
            r.Agent.Alloc(DisposableStackObject.Bytes);
            var moved = new DisposableStackObject((JsObject)r.Intrinsics["%" + name + ".prototype%"], async) { Record = s.Record };
            moved.Record.Holder = moved;
            s.Record = new DisposeRecord();
            s.Disposed = true;
            return JsValue.FromObject(moved);
        });
        r.Method(proto, "use", 1, (t, a, nt) =>
        {
            DisposableStackObject s = Pending(t, "use");
            s.Record.Add(A(a, 0), async);
            return A(a, 0);
        });
        proto.DefineDirect(new PropertyKey(async ? WellKnown.AsyncDispose : WellKnown.Dispose), JsValue.FromObject(disposeFn), PropFlags.Hidden);
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str(name), PropFlags.Configurable);
    }

    /// <summary>DisposeResources (7.5.4) for a stack that disposes asynchronously: awaits between resources and settles <paramref name="result"/>.</summary>
    internal static void RunDisposalAsync(Realm r, DisposeRecord record, PromiseObject result)
    {
        while (true)
        {
            if (!record.Step(out JsValue awaited))
            {
                if (record.HasError)
                {
                    Promises.Reject(result, record.Error, record.ErrorFrom);
                }
                else
                {
                    Promises.ResolveWith(result, default);
                }

                return;
            }

            PromiseObject p;
            try
            {
                p = Promises.ForAwait(r, awaited);
            }
            catch (JsException e)
            {
                record.MergeAwaited(e.Value, e.Site);
                continue;
            }

            Promises.ThenNative(p, _ => RunDisposalAsync(r, record, result), err =>
            {
                record.MergeAwaited(err, p.RejectedAt);
                RunDisposalAsync(r, record, result);
            });
            return;
        }
    }
}
