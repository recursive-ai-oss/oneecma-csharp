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

/// <summary>
/// Where a disposal error came from: the resource's name and its declaration. <see cref="AtDeclaration"/> is true when the declaration
/// itself was rejected (the value cannot be disposed), false when the error was thrown while the resource was being disposed.
/// </summary>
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

    internal bool AtDeclaration { get; init; }

    /// <summary>What to say beside the primary underline of a rejected declaration.</summary>
    internal string? Label { get; init; }

    /// <summary>How to fix a rejected declaration.</summary>
    internal string? Help { get; init; }
}

/// <summary>
/// A [[DisposableResourceStack]] together with the completion that DisposeResources (7.5.4) is folding errors into. A scope with
/// <c>using</c> declarations owns one for as long as it runs; DisposableStack and AsyncDisposableStack objects own one for good.
/// </summary>
internal sealed class DisposeRecord
{
    internal readonly List<DisposableResource> Resources = [];

    /// <summary>What one entry of a stack object is billed. A <c>using</c> declaration's entries are not: the source bounds them, and its record is billed.</summary>
    internal const int EntryBytes = 80;

    /// <summary>The stack object that has this record, for its guard; null for a <c>using</c> declaration's, which script cannot hold.</summary>
    internal JsObject? Holder;

    /// <summary>outputCompletion is a throw completion.</summary>
    internal bool HasError;

    /// <summary>Where <see cref="Error"/> was thrown.</summary>
    internal ThrowPoint ErrorFrom;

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
            BeforeAdd(value);
            Resources.Add(new DisposableResource { Async = true, Name = name, Code = code, Start = start, End = end });
            return;
        }

        var site = new DisposableResource { Value = value, Async = async, Name = name, Code = code, Start = start, End = end };
        JsValue method = GetDisposeMethod(value, async, site, out bool wrap);
        if (method.IsUndefined)
        {
            string subject = name is null ? "this object" : "`" + name + "`";
            string have = async ? "has neither `[Symbol.asyncDispose]()` nor `[Symbol.dispose]()`" : "has no `[Symbol.dispose]()` method";
            string help = !async && HasCallable(value, WellKnown.AsyncDispose)
                ? subject + " only has `[Symbol.asyncDispose]()`: declare it with `await using` inside an async function"
                : "give " + subject + " a `[Symbol.dispose]() { ... }` method that releases the resource, or use null or undefined to skip it";
            throw Fail(site, WellKnown.Dispose + " is not a function", subject + " " + have, help);
        }

        site.Method = method;
        site.WrapSync = wrap;

        // After the method was read, which may run a getter, and on whichever stack has the record by now.
        BeforeAdd(value);
        Resources.Add(site);
    }

    // The guard first, so that a refused entry is not billed.
    private void BeforeAdd(JsValue value)
    {
        if (Holder is { } holder)
        {
            holder.AskBeforeChange(JsMutationKind.AddEntry, value);
            Agent.Current.Alloc(EntryBytes);
        }
    }

    /// <summary>A TypeError for a declaration that cannot be disposed, carrying what the report needs to explain it.</summary>
    private static JsException Fail(in DisposableResource site, string message, string label, string help)
    {
        JsException ex = Errors.Type(message);
        if (ex.Value.Ref is JsError je)
        {
            je.Disposal = new DisposalOrigin(site.Name, site.Code, site.Start, site.End, site.Async) { AtDeclaration = true, Label = label, Help = help };
        }

        return ex;
    }

    /// <summary>True when the value has a callable data property under <paramref name="key"/>, found without running getters or proxy traps.</summary>
    private static bool HasCallable(JsValue value, JsSymbol key)
    {
        int links = 0;
        for (JsObject? o = value.Ref as JsObject; o is not null && o is not ProxyObject; o = o.Proto)
        {
            Agent.Link(ref links);
            if (o.GetOwnProperty(new PropertyKey(key), out PropertyDescriptor d))
            {
                return d.HasValue && Ops.IsCallable(d.Value);
            }
        }

        return false;
    }

    /// <summary>AddDisposableResource with an explicit method (the value is undefined).</summary>
    internal void AddMethod(JsValue method, bool async) => Resources.Add(new DisposableResource { Method = method, Async = async });

    /// <summary>GetDisposeMethod (7.5.3).</summary>
    private static JsValue GetDisposeMethod(JsValue value, bool async, in DisposableResource site, out bool wrapSync)
    {
        wrapSync = false;
        if (!value.IsObject)
        {
            string subject = site.Name is null ? "this value" : "`" + site.Name + "`";
            throw Fail(site, "An object is expected with `using` declarations", subject + " is " + Ops.KindText(value) + ", but `" + (async ? "await using" : "using") + "` needs an object",
                "use an object with a `[Symbol.dispose]()` method, or null or undefined to skip the resource");
        }

        if (!async)
        {
            return GetMethodNamed(value, WellKnown.Dispose, site);
        }

        JsValue asyncMethod = GetMethodNamed(value, WellKnown.AsyncDispose, site);
        if (!asyncMethod.IsUndefined)
        {
            return asyncMethod;
        }

        JsValue syncMethod = GetMethodNamed(value, WellKnown.Dispose, site);
        wrapSync = !syncMethod.IsUndefined;
        return syncMethod;
    }

    /// <summary>GetMethod (7.3.11) that names the symbol, not the value, when the property is not callable.</summary>
    private static JsValue GetMethodNamed(JsValue value, JsSymbol key, in DisposableResource site)
    {
        JsValue f = Ops.GetV(value, new PropertyKey(key));
        if (f.IsNullish)
        {
            return default;
        }

        if (!Ops.IsCallable(f))
        {
            string subject = site.Name is null ? "the object" : "`" + site.Name + "`";
            throw Fail(site, key.ToString() + " is not a function", subject + "[" + key.Description + "] is " + Ops.KindText(f) + ", not a function",
                "make it a method: `[" + key.Description + "]() { ... }`");
        }

        return f;
    }

    /// <summary>Folds a throw completion into outputCompletion: a second error becomes the <c>error</c> of a SuppressedError that carries the first as <c>suppressed</c>.</summary>
    internal void Merge(JsValue thrown, ThrowPoint at, in DisposableResource res)
    {
        ErrorFrom = at;
        if (thrown.Ref is JsError je && je.Disposal is null && res.Code is not null)
        {
            je.Disposal = new DisposalOrigin(res.Name, res.Code, res.Start, res.End, res.Async);
        }

        if (HasError)
        {
            JsError se = Builtins.NewSuppressedError(Agent.Current.Realm, thrown, Error);
            if (res.Code is not null)
            {
                se.Disposal = new DisposalOrigin(res.Name, res.Code, res.Start, res.End, res.Async);
            }

            Error = JsValue.FromObject(se);
            // The SuppressedError is the engine's own: it leaves from where disposal ends.
            ErrorFrom = default;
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
                Merge(e.Value, e.Site, res);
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
    internal void MergeAwaited(JsValue thrown, ThrowPoint at) => Merge(thrown, at, _pending);

    /// <summary>Throws outputCompletion when it is a throw completion.</summary>
    internal void ThrowIfError()
    {
        if (HasError)
        {
            throw new JsException(Error) { Site = ErrorFrom };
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
