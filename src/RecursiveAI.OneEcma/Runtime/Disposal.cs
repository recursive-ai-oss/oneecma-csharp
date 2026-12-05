namespace RecursiveAI.OneEcma;

/// <summary>A DisposableResource Record (ECMA-262 7.5.1), plus where its <c>using</c> declaration sits so a failure can name it.</summary>
internal struct DisposableResource
{
    /// <summary>[[ResourceValue]].</summary>
    internal JsValue Value;

    /// <summary>[[DisposeMethod]]; undefined for an <c>await using</c> of null or undefined.</summary>
    internal JsValue Method;

    /// <summary>[[Kind]] is async-dispose.</summary>
    internal bool Async;

    /// <summary>The method is a synchronous <c>Symbol.dispose</c> used for an <c>await using</c> (the closure of GetDisposeMethod step 5).</summary>
    internal bool WrapSync;

    /// <summary>The declared name, or null for a resource added by a stack object.</summary>
    internal string? Name;

    /// <summary>The function whose source holds the declaration, and the declaration's span in it.</summary>
    internal FunctionCode? Code;

    internal int Start;
    internal int End;
}

/// <summary>Where an error thrown while disposing came from: the resource's name and its declaration.</summary>
internal sealed class DisposalOrigin
{
    internal DisposalOrigin(string? name, FunctionCode? code, int start, int end, bool async)
    {
        Name = name;
        Code = code;
        Start = start;
        End = end;
        Async = async;
    }

    internal string? Name { get; }

    internal FunctionCode? Code { get; }

    internal int Start { get; }

    internal int End { get; }

    internal bool Async { get; }
}

/// <summary>
/// A [[DisposableResourceStack]] together with the completion that DisposeResources (7.5.4) is folding errors into. A scope with
/// <c>using</c> declarations owns one for as long as it runs; DisposableStack and AsyncDisposableStack objects own one for good.
/// </summary>
internal sealed class DisposeRecord
{
    internal readonly List<DisposableResource> Resources = [];

    /// <summary>outputCompletion is a throw completion.</summary>
    internal bool HasError;

    internal JsValue Error;

    private bool _needsAwait;
    private bool _hasAwaited;
    private DisposableResource _pending;

    /// <summary>AddDisposableResource (7.5.2) for a value, with the declaration it came from when there is one.</summary>
    internal void Add(JsValue value, bool async, string? name = null, FunctionCode? code = null, int start = 0, int end = 0)
    {
        if (value.IsNullish)
        {
            if (!async)
            {
                return;
            }

            // The resource was evaluated: remember it so the disposal still performs an Await.
            Resources.Add(new DisposableResource { Async = true, Name = name, Code = code, Start = start, End = end });
            return;
        }

        JsValue method = GetDisposeMethod(value, async, out bool wrap);
        if (method.IsUndefined)
        {
            throw Errors.Type(WellKnown.Dispose + " is not a function");
        }

        Resources.Add(new DisposableResource { Value = value, Method = method, Async = async, WrapSync = wrap, Name = name, Code = code, Start = start, End = end });
    }

    /// <summary>AddDisposableResource with an explicit method (the value is undefined).</summary>
    internal void AddMethod(JsValue method, bool async) => Resources.Add(new DisposableResource { Method = method, Async = async });

    /// <summary>GetDisposeMethod (7.5.3).</summary>
    private static JsValue GetDisposeMethod(JsValue value, bool async, out bool wrapSync)
    {
        wrapSync = false;
        if (!value.IsObject)
        {
            throw Errors.Type("An object is expected with `using` declarations");
        }

        if (!async)
        {
            return GetMethodNamed(value, WellKnown.Dispose);
        }

        JsValue asyncMethod = GetMethodNamed(value, WellKnown.AsyncDispose);
        if (!asyncMethod.IsUndefined)
        {
            return asyncMethod;
        }

        JsValue syncMethod = GetMethodNamed(value, WellKnown.Dispose);
        wrapSync = !syncMethod.IsUndefined;
        return syncMethod;
    }

    /// <summary>GetMethod (7.3.11) that names the symbol, not the value, when the property is not callable.</summary>
    private static JsValue GetMethodNamed(JsValue value, JsSymbol key)
    {
        JsValue f = Ops.GetV(value, new PropertyKey(key));
        if (f.IsNullish)
        {
            return default;
        }

        if (!Ops.IsCallable(f))
        {
            throw Errors.Type(key.ToString() + " is not a function");
        }

        return f;
    }

    /// <summary>Folds a throw completion into outputCompletion: a second error becomes the <c>error</c> of a SuppressedError that carries the first as <c>suppressed</c>.</summary>
    internal void Merge(JsValue thrown, in DisposableResource res)
    {
        if (thrown.Ref is JsError je && je.Disposal is null && (res.Name is not null || res.Code is not null))
        {
            je.Disposal = new DisposalOrigin(res.Name, res.Code, res.Start, res.End, res.Async);
        }

        if (HasError)
        {
            JsError se = Builtins.NewSuppressedError(Agent.Current.Realm, thrown, Error);
            if (res.Name is not null || res.Code is not null)
            {
                se.Disposal = new DisposalOrigin(res.Name, res.Code, res.Start, res.End, res.Async);
            }

            Error = JsValue.FromObject(se);
        }
        else
        {
            HasError = true;
            Error = thrown;
        }
    }

    /// <summary>
    /// Runs DisposeResources (7.5.4) up to the next Await. Returns true with the value to await, after which the caller awaits it,
    /// merges a rejection with <see cref="Merge"/> and calls again; returns false when every resource has been disposed.
    /// </summary>
    internal bool Step(out JsValue awaitValue)
    {
        awaitValue = default;
        while (Resources.Count > 0)
        {
            DisposableResource res = Resources[^1];
            if (!res.Async && _needsAwait && !_hasAwaited)
            {
                // A synchronous resource after an await using of null: the spec awaits undefined once before disposing it.
                _needsAwait = false;
                return true;
            }

            Resources.RemoveAt(Resources.Count - 1);
            if (res.Method.IsUndefined)
            {
                // An await using of null or undefined: only the Await is owed.
                _needsAwait = true;
                continue;
            }

            _pending = res;
            JsValue result;
            try
            {
                result = Ops.Call(res.Method, res.Value);
            }
            catch (JsException e)
            {
                Merge(e.Value, res);
                if (res.Async && res.WrapSync)
                {
                    // The wrapper turns the throw into a rejected promise, which is awaited and rethrown; the error is already folded in.
                    _hasAwaited = true;
                    return true;
                }

                continue;
            }

            if (res.Async)
            {
                _hasAwaited = true;
                // A synchronous Symbol.dispose used by await using is not awaited as a promise: its result is dropped.
                awaitValue = res.WrapSync ? default : result;
                return true;
            }
        }

        if (_needsAwait && !_hasAwaited)
        {
            _hasAwaited = true;
            return true;
        }

        return false;
    }

    /// <summary>The awaited result of the resource <see cref="Step"/> last called rejected: fold the rejection into outputCompletion.</summary>
    internal void MergeAwaited(JsValue thrown) => Merge(thrown, _pending);

    /// <summary>Throws outputCompletion when it is a throw completion.</summary>
    internal void ThrowIfError()
    {
        if (HasError)
        {
            throw new JsException(Error);
        }
    }

    /// <summary>DisposeResources for a record that holds only synchronous resources.</summary>
    internal void RunSync()
    {
        while (Step(out _))
        {
        }

        ThrowIfError();
    }

    /// <summary>The value a record holds as the VM's local: a record is never visible to script.</summary>
    internal static JsValue Wrap(DisposeRecord r) => new(r, 0);
}
