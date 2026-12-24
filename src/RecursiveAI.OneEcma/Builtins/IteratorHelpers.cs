namespace RecursiveAI.OneEcma;

/// <summary>An iterator helper object (27.1.2): a generator-like object produced by map, filter, take, drop, flatMap or Iterator.concat.</summary>
internal sealed class IteratorHelperObject : JsObject
{
    internal const int Start = 0;
    internal const int Suspended = 1;
    internal const int Running = 2;
    internal const int Completed = 3;

    internal HelperKind Kind;
    internal int State;
    internal IteratorRecord? Underlying;
    internal JsValue Fn;
    internal long Counter;
    internal double Remaining;
    internal bool Dropped;
    internal IteratorRecord? Inner;
    internal List<(JsValue Method, JsValue Iterable)>? Sources;
    internal int SourceIndex;

    /// <summary>chunks and windows: the buffer, its size, whether windows may end undersized, and whether the final partial result has been yielded.</summary>
    internal List<JsValue>? Buffer;
    internal int Size;
    internal bool AllowPartial;
    internal bool Drained;

    /// <summary>Iterator.zip and zipKeyed (27.1.3.4.1 IteratorZip): the iterators (null once exhausted in longest mode), those still open, the mode, the padding and the key list.</summary>
    internal IteratorRecord?[]? ZipIters;
    internal List<IteratorRecord>? Open;
    internal ZipMode Mode;
    internal JsValue[]? Padding;
    internal PropertyKey[]? ZipKeys;

    internal IteratorHelperObject(JsObject proto)
        : base(proto)
    {
    }

    /// <summary>%IteratorHelperPrototype%.next: GeneratorResume with the closure of the helper as a state machine.</summary>
    internal JsValue Next()
    {
        if (State == Running)
        {
            throw Errors.Type("Generator is already running");
        }

        if (State == Completed)
        {
            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        }

        State = Running;
        bool yielded = false;
        try
        {
            if (Step(out JsValue value))
            {
                yielded = true;
                return JsValue.FromObject(Ops.CreateIterResult(value, false));
            }

            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        }
        finally
        {
            State = yielded ? Suspended : Completed;
        }
    }

    /// <summary>%IteratorHelperPrototype%.return (27.1.2.1.2).</summary>
    internal JsValue Return()
    {
        if (State == Running)
        {
            throw Errors.Type("Generator is already running");
        }

        int was = State;
        if (was == Start)
        {
            // 27.1.2.1.2 step 5: the helper is completed before its iterators are closed, so a return() that calls next() sees it finished.
            State = Completed;
            if (Kind == HelperKind.Zip)
            {
                IteratorHelpers.CloseAllNormally(Open!);
            }
            else if (Underlying is not null)
            {
                Ops.IteratorClose(Underlying);
            }

            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        }

        State = Running;
        try
        {
            if (Kind == HelperKind.Zip)
            {
                // IteratorZip: a helper suspended at a yield closes every iterator still open, last first.
                if (was == Suspended)
                {
                    IteratorHelpers.CloseAllNormally(Open!);
                }
            }
            else if (was == Suspended)
            {
                // The closure resumes with a return completion at its Yield: the inner iterator closes first, then the outer.
                if (Kind == HelperKind.FlatMap && Inner is not null)
                {
                    JsException? abrupt = null;
                    try
                    {
                        Ops.IteratorClose(Inner);
                    }
                    catch (Exception e) when (Unwind.Note(e, ref abrupt))
                    {
                        throw; // the filter declines: never reached
                    }
                    finally
                    {
                        if (abrupt is not null)
                        {
                            Ops.IteratorCloseSilently(Underlying!);
                        }
                    }

                    Ops.IteratorClose(Underlying!);
                }
                else if (Kind == HelperKind.Concat)
                {
                    if (Inner is not null)
                    {
                        Ops.IteratorClose(Inner);
                    }
                }
                else if (!Underlying!.Done)
                {
                    // After the last partial chunk or window the underlying iterator has finished, and there is nothing left to close.
                    Ops.IteratorClose(Underlying!);
                }
            }
        }
        finally
        {
            State = Completed;
        }

        return JsValue.FromObject(Ops.CreateIterResult(default, true));
    }

    private void CloseUnderlyingAfterThrow() => Ops.IteratorCloseSilently(Underlying!);

    /// <summary>Runs the closure up to its next Yield. False means it returned.</summary>
    private bool Step(out JsValue value)
    {
        value = default;
        switch (Kind)
        {
            case HelperKind.Map:
            {
                if (!Ops.IteratorStepValue(Underlying!, out JsValue v))
                {
                    return false;
                }

                value = CallClosing(v);
                Counter++;
                return true;
            }

            case HelperKind.Filter:
                while (true)
                {
                    if (!Ops.IteratorStepValue(Underlying!, out JsValue v))
                    {
                        return false;
                    }

                    bool selected = Ops.ToBoolean(CallClosing(v));
                    Counter++;
                    if (selected)
                    {
                        value = v;
                        return true;
                    }
                }

            case HelperKind.Take:
                if (Remaining == 0)
                {
                    Ops.IteratorClose(Underlying!);
                    return false;
                }

                if (!double.IsPositiveInfinity(Remaining))
                {
                    Remaining--;
                }

                return Ops.IteratorStepValue(Underlying!, out value);

            case HelperKind.Drop:
                while (Remaining > 0)
                {
                    if (!double.IsPositiveInfinity(Remaining))
                    {
                        Remaining--;
                    }

                    if (!IteratorHelpers.StepOnly(Underlying!))
                    {
                        return false;
                    }
                }

                return Ops.IteratorStepValue(Underlying!, out value);

            case HelperKind.Chunks:
                if (Drained)
                {
                    return false;
                }

                while (true)
                {
                    if (!Ops.IteratorStepValue(Underlying!, out JsValue v))
                    {
                        if (Buffer!.Count > 0)
                        {
                            Drained = true;
                            value = IteratorHelpers.BufferArray(Buffer);
                            return true;
                        }

                        return false;
                    }

                    Agent.Current.Alloc(16);
                    Buffer!.Add(v);
                    if (Buffer.Count == Size)
                    {
                        value = IteratorHelpers.BufferArray(Buffer);
                        Buffer.Clear();
                        return true;
                    }
                }

            case HelperKind.Windows:
                if (Drained)
                {
                    return false;
                }

                while (true)
                {
                    if (!Ops.IteratorStepValue(Underlying!, out JsValue v))
                    {
                        if (AllowPartial && Buffer!.Count > 0 && Buffer.Count < Size)
                        {
                            Drained = true;
                            value = IteratorHelpers.BufferArray(Buffer);
                            return true;
                        }

                        return false;
                    }

                    if (Buffer!.Count == Size)
                    {
                        Buffer.RemoveAt(0);
                    }

                    Agent.Current.Alloc(16);
                    Buffer.Add(v);
                    if (Buffer.Count == Size)
                    {
                        value = IteratorHelpers.BufferArray(Buffer);
                        return true;
                    }
                }

            case HelperKind.Zip:
                return ZipStep(out value);

            case HelperKind.FlatMap:
                while (true)
                {
                    if (Inner is not null)
                    {
                        bool has;
                        JsValue iv;
                        JsException? abrupt2 = null;
                        try
                        {
                            has = Ops.IteratorStepValue(Inner, out iv);
                        }
                        catch (Exception e) when (Unwind.Note(e, ref abrupt2))
                        {
                            throw; // the filter declines: never reached
                        }
                        finally
                        {
                            if (abrupt2 is not null)
                            {
                                CloseUnderlyingAfterThrow();
                            }
                        }

                        if (has)
                        {
                            value = iv;
                            return true;
                        }

                        Inner = null;
                        Counter++;
                    }

                    if (!Ops.IteratorStepValue(Underlying!, out JsValue outer))
                    {
                        return false;
                    }

                    JsValue mapped = CallClosing(outer);
                    JsException? abrupt3 = null;
                    try
                    {
                        Inner = IteratorHelpers.GetIteratorFlattenable(mapped, false, "Iterator.prototype.flatMap");
                    }
                    catch (Exception e) when (Unwind.Note(e, ref abrupt3))
                    {
                        throw; // the filter declines: never reached
                    }
                    finally
                    {
                        if (abrupt3 is not null)
                        {
                            CloseUnderlyingAfterThrow();
                        }
                    }
                }

            default: // Concat
                while (true)
                {
                    if (Inner is null)
                    {
                        if (SourceIndex >= Sources!.Count)
                        {
                            return false;
                        }

                        (JsValue method, JsValue iterable) = Sources[SourceIndex++];
                        JsValue iter = Ops.Call(method, iterable);
                        if (iter.Ref is not JsObject io)
                        {
                            throw Errors.Type(Ops.DisplayValue(iterable) + " is not an object");
                        }

                        Inner = IteratorHelpers.Direct(io);
                    }

                    if (Ops.IteratorStepValue(Inner, out value))
                    {
                        return true;
                    }

                    Inner = null;
                }
        }
    }

    /// <summary>One turn of the IteratorZip closure (27.1.3.4.1): step every iterator once and yield the combined result.</summary>
    private bool ZipStep(out JsValue value)
    {
        value = default;
        IteratorRecord?[] iters = ZipIters!;
        List<IteratorRecord> open = Open!;
        int count = iters.Length;
        if (count == 0)
        {
            return false;
        }

        var results = new List<JsValue>(count);
        for (int i = 0; i < count; i++)
        {
            IteratorRecord? iter = iters[i];
            JsValue result;
            if (iter is null)
            {
                // Longest mode: this iterator is exhausted, so it contributes its padding.
                result = Padding![i];
            }
            else
            {
                bool has;
                JsValue v;
                JsException? abrupt4 = null;
                try
                {
                    has = Ops.IteratorStepValue(iter, out v);
                }
                catch (Exception e) when (Unwind.Note(e, ref abrupt4))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt4 is not null)
                    {
                        open.Remove(iter);
                        IteratorHelpers.CloseAllSilently(open);
                    }
                }

                if (!has)
                {
                    open.Remove(iter);
                    if (Mode == ZipMode.Shortest)
                    {
                        IteratorHelpers.CloseAllNormally(open);
                        return false;
                    }

                    if (Mode == ZipMode.Strict)
                    {
                        if (i != 0)
                        {
                            JsException mismatch = Errors.Type(IteratorHelpers.StrictLengthMessage(i));
                            IteratorHelpers.CloseAllSilently(open);
                            throw mismatch;
                        }

                        // The first iterator finished: every other one must finish too.
                        for (int k = 1; k < count; k++)
                        {
                            IteratorRecord other = iters[k]!;
                            bool stillOpen;
                            JsException? abrupt5 = null;
                            try
                            {
                                stillOpen = IteratorHelpers.StepOnly(other);
                            }
                            catch (Exception e) when (Unwind.Note(e, ref abrupt5))
                            {
                                throw; // the filter declines: never reached
                            }
                            finally
                            {
                                if (abrupt5 is not null)
                                {
                                    open.Remove(other);
                                    IteratorHelpers.CloseAllSilently(open);
                                }
                            }

                            if (stillOpen)
                            {
                                JsException mismatch = Errors.Type(IteratorHelpers.StrictLengthMessage(k));
                                IteratorHelpers.CloseAllSilently(open);
                                throw mismatch;
                            }

                            open.Remove(other);
                        }

                        return false;
                    }

                    if (open.Count == 0)
                    {
                        return false;
                    }

                    iters[i] = null;
                    v = Padding![i];
                }

                result = v;
            }

            results.Add(result);
        }

        Agent.Current.Alloc(64 + (16L * count));
        value = ZipKeys is null ? JsValue.FromObject(Ops.CreateArray(results)) : IteratorHelpers.KeyedResult(ZipKeys, results);
        return true;
    }

    /// <summary>Calls the helper's function with (value, counter); a throw closes the underlying iterator first (IfAbruptCloseIterator).</summary>
    private JsValue CallClosing(JsValue v)
    {
        JsException? abrupt6 = null;
        try
        {
            return Ops.Call(Fn, default, [v, Ops.Num(Counter)]);
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt6))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt6 is not null)
            {
                CloseUnderlyingAfterThrow();
            }
        }
    }
}

internal enum HelperKind
{
    Map,
    Filter,
    Take,
    Drop,
    FlatMap,
    Concat,
    Chunks,
    Windows,
    Zip,
}

internal enum ZipMode
{
    Shortest,
    Longest,
    Strict,
}

/// <summary>The object %WrapForValidIteratorPrototype% inherits for (27.1.3.2.2.1): an iterator record behind an ordinary object.</summary>
internal sealed class WrapIteratorObject : JsObject
{
    internal IteratorRecord Iterated;

    internal WrapIteratorObject(JsObject proto, IteratorRecord iterated)
        : base(proto)
    {
        Iterated = iterated;
    }
}

/// <summary>The Iterator constructor, Iterator.from, Iterator.concat and Iterator.prototype helpers (ECMA-262 27.1).</summary>
internal static class IteratorHelpers
{
    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    internal static void Setup(Realm r)
    {
        JsObject proto = r.IteratorPrototype;
        NativeFunction? ctor = null;
        ctor = r.Ctor("Iterator", 0, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor Iterator requires 'new'");
            }

            if (ReferenceEquals(nt, ctor))
            {
                throw Errors.Type("Abstract class Iterator not directly constructable");
            }

            return JsValue.FromObject(Ops.OrdinaryCreateFromConstructor(nt, x => x.IteratorPrototype));
        }, proto);
        r.Intrinsics["%Iterator.prototype%"] = proto;

        // 27.1.3.3.1 and 27.1.3.3.14: "constructor" and @@toStringTag are accessors, for compatibility with code that assigns to them.
        r.Getter(proto, "constructor", "constructor", (t, a, nt) => JsValue.FromObject(ctor), (t, a, nt) =>
        {
            SetterThatIgnoresPrototypeProperties(t, proto, "constructor", A(a, 0), "Iterator.prototype.constructor");
            return default;
        });
        var tag = new PropertyKey(WellKnown.ToStringTag);
        r.Getter(proto, tag, "[Symbol.toStringTag]", (t, a, nt) => Ops.Str("Iterator"), (t, a, nt) =>
        {
            SetterThatIgnoresPrototypeProperties(t, proto, tag, A(a, 0), "Iterator.prototype[Symbol.toStringTag]");
            return default;
        });

        r.Method(ctor, "from", 1, (t, a, nt) => From(r, A(a, 0)));
        r.Method(ctor, "concat", 0, (t, a, nt) => Concat(r, a));
        r.Method(ctor, "zip", 1, (t, a, nt) => Zip(r, A(a, 0), A(a, 1), keyed: false));
        r.Method(ctor, "zipKeyed", 1, (t, a, nt) => Zip(r, A(a, 0), A(a, 1), keyed: true));

        // %WrapForValidIteratorPrototype% (27.1.3.2.2.1) and %IteratorHelperPrototype% (27.1.2.1) are only reached through Iterator.from and the
        // helper methods, so each is made when something first looks at it.
        r.Intrinsics["%WrapForValidIteratorPrototype%"] = DeferredContents.Create(r, proto, static (rr, wrap) =>
        {
            rr.Method(wrap, "next", 0, (t, a, nt) =>
            {
                if (t.Ref is not WrapIteratorObject w)
                {
                    throw Errors.Type("Method %WrapForValidIteratorPrototype%.next called on incompatible receiver " + Ops.DisplayValue(t));
                }

                return Ops.Call(w.Iterated.Next, JsValue.FromObject(w.Iterated.Iterator));
            });
            rr.Method(wrap, "return", 0, (t, a, nt) =>
            {
                if (t.Ref is not WrapIteratorObject w)
                {
                    throw Errors.Type("Method %WrapForValidIteratorPrototype%.return called on incompatible receiver " + Ops.DisplayValue(t));
                }

                JsObject iterator = w.Iterated.Iterator;
                JsValue ret = Ops.GetMethod(JsValue.FromObject(iterator), "return");
                if (ret.IsUndefined)
                {
                    return JsValue.FromObject(Ops.CreateIterResult(default, true));
                }

                return Ops.Call(ret, JsValue.FromObject(iterator));
            });
        });

        r.Intrinsics["%IteratorHelperPrototype%"] = DeferredContents.Create(r, proto, static (rr, helperProto) =>
        {
            rr.Method(helperProto, "next", 0, (t, a, nt) => t.Ref is IteratorHelperObject h
                ? h.Next()
                : throw Errors.Type("Method Iterator Helper.prototype.next called on incompatible receiver " + Ops.DisplayValue(t)));
            rr.Method(helperProto, "return", 0, (t, a, nt) => t.Ref is IteratorHelperObject h
                ? h.Return()
                : throw Errors.Type("Method Iterator Helper.prototype.return called on incompatible receiver " + Ops.DisplayValue(t)));
            helperProto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Iterator Helper"), PropFlags.Configurable);
        });

        r.Method(proto, "chunks", 1, (t, a, nt) => Chunked(r, t, A(a, 0), default, HelperKind.Chunks));
        r.Method(proto, "drop", 1, (t, a, nt) => TakeDrop(r, t, A(a, 0), HelperKind.Drop));
        r.Method(proto, "every", 1, (t, a, nt) => Eager(t, a, "every"));
        r.Method(proto, "filter", 1, (t, a, nt) => Lazy(r, t, A(a, 0), HelperKind.Filter, "filter"));
        r.Method(proto, "find", 1, (t, a, nt) => Eager(t, a, "find"));
        r.Method(proto, "flatMap", 1, (t, a, nt) => Lazy(r, t, A(a, 0), HelperKind.FlatMap, "flatMap"));
        r.Method(proto, "forEach", 1, (t, a, nt) => Eager(t, a, "forEach"));
        r.Method(proto, "includes", 1, (t, a, nt) => Includes(t, a));
        r.Method(proto, "join", 1, (t, a, nt) => Join(t, A(a, 0)));
        r.Method(proto, "map", 1, (t, a, nt) => Lazy(r, t, A(a, 0), HelperKind.Map, "map"));
        r.Method(proto, "reduce", 1, (t, a, nt) => Reduce(t, a));
        r.Method(proto, "some", 1, (t, a, nt) => Eager(t, a, "some"));
        r.Method(proto, "take", 1, (t, a, nt) => TakeDrop(r, t, A(a, 0), HelperKind.Take));
        r.Method(proto, "toArray", 0, (t, a, nt) => ToArray(t));
        r.Method(proto, "windows", 1, (t, a, nt) => Chunked(r, t, A(a, 0), A(a, 1), HelperKind.Windows));
    }

    /// <summary>SetterThatIgnoresPrototypeProperties (27.1.3.3.1.2 note).</summary>
    private static void SetterThatIgnoresPrototypeProperties(JsValue thisValue, JsObject home, PropertyKey p, JsValue v, string label)
    {
        if (thisValue.Ref is not JsObject o)
        {
            throw Errors.Type("set " + label + " called on non-object");
        }

        if (ReferenceEquals(o, home))
        {
            throw Errors.Type(Ops.ReadOnlyMessage(o, p));
        }

        if (!o.GetOwnProperty(p, out _))
        {
            o.CreateDataPropertyOrThrow(p, v);
        }
        else
        {
            ArrayAlgo.Set(o, p, v);
        }
    }

    /// <summary>GetIteratorDirect (7.4.4).</summary>
    internal static IteratorRecord Direct(JsObject o) => new(o, o.Get("next"));

    /// <summary>IteratorStep (7.4.9) without reading "value": true when the iterator produced another result.</summary>
    internal static bool StepOnly(IteratorRecord rec)
    {
        Agent.Current.Tick(); // as IteratorStepValue does: drop(1e15) over a built-in iterator runs no script
        JsException? abrupt7 = null;
        try
        {
            JsValue r = Ops.Call(rec.Next, JsValue.FromObject(rec.Iterator));
            if (r.Ref is not JsObject ro)
            {
                throw Errors.Type("Iterator result " + Ops.DisplayValue(r) + " is not an object");
            }

            if (Ops.ToBoolean(ro.Get("done")))
            {
                rec.Done = true;
                return false;
            }

            return true;
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt7))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt7 is not null)
            {
                rec.Done = true;
            }
        }
    }

    /// <summary>GetIteratorFlattenable (7.4.5). With <paramref name="iterateStrings"/> a string primitive is accepted, otherwise any primitive is rejected.</summary>
    internal static IteratorRecord GetIteratorFlattenable(JsValue obj, bool iterateStrings, string caller)
    {
        if (obj.Ref is not JsObject && !(iterateStrings && obj.IsString))
        {
            throw Errors.Type(caller + " called on non-object");
        }

        JsValue method = Ops.GetMethod(obj, new PropertyKey(WellKnown.Iterator));
        JsValue iterator = method.IsUndefined ? obj : Ops.Call(method, obj);
        if (iterator.Ref is not JsObject io)
        {
            throw Errors.Type(Ops.DisplayValue(obj) + " is not iterable");
        }

        return Direct(io);
    }

    private static JsValue From(Realm r, JsValue o)
    {
        IteratorRecord rec = GetIteratorFlattenable(o, true, "Iterator.from");
        if (Ops.OrdinaryHasInstance(JsValue.FromObject(r.Intrinsics["%Iterator%"]), JsValue.FromObject(rec.Iterator)))
        {
            return JsValue.FromObject(rec.Iterator);
        }

        return JsValue.FromObject(new WrapIteratorObject(r.Intrinsics["%WrapForValidIteratorPrototype%"], rec));
    }

    /// <summary>Iterator.concat ( ...items ) (27.1.3.2.1).</summary>
    private static JsValue Concat(Realm r, ReadOnlySpan<JsValue> items)
    {
        var sources = new List<(JsValue, JsValue)>();
        foreach (JsValue item in items)
        {
            if (item.Ref is not JsObject)
            {
                throw Errors.Type(Ops.DisplayValue(item) + " is not an object");
            }

            JsValue method = Ops.GetMethod(item, new PropertyKey(WellKnown.Iterator));
            if (method.IsUndefined)
            {
                throw Errors.Type(Ops.DisplayValue(item) + " is not iterable");
            }

            sources.Add((method, item));
        }

        return JsValue.FromObject(new IteratorHelperObject(r.Intrinsics["%IteratorHelperPrototype%"]) { Kind = HelperKind.Concat, Sources = sources });
    }

    // ---- chunks, windows, includes and join (27.1.3.3) --------------------------------------------------------

    private static bool IsIntegral(JsValue v) => v.IsNumber && double.IsFinite(v.Num) && Math.Floor(v.Num) == v.Num;

    /// <summary>Iterator.prototype.chunks (27.1.3.3.1) and windows (27.1.3.3.16): a bad argument closes the receiver, then throws.</summary>
    private static JsValue Chunked(Realm r, JsValue t, JsValue size, JsValue undersized, HelperKind kind)
    {
        string name = kind == HelperKind.Chunks ? "chunks" : "windows";
        string arg = kind == HelperKind.Chunks ? "chunkSize" : "windowSize";
        JsObject o = RequireObject(t, name);
        var closing = new IteratorRecord(o, default);
        if (!IsIntegral(size))
        {
            Ops.IteratorCloseSilently(closing);
            throw Errors.Type("Iterator.prototype." + name + " needs an integer " + arg + ", got " + Ops.DisplayValue(size));
        }

        if (size.Num < 1 || size.Num > uint.MaxValue)
        {
            Ops.IteratorCloseSilently(closing);
            throw Errors.Range("Iterator.prototype." + name + " needs " + arg + " between 1 and 4294967295, got " + Ops.NumberToStr(size.Num));
        }

        bool allowPartial = false;
        if (kind == HelperKind.Windows)
        {
            if (!undersized.IsUndefined)
            {
                string? u = undersized.IsString ? undersized.AsString : null;
                if (u is not ("only-full" or "allow-partial"))
                {
                    Ops.IteratorCloseSilently(closing);
                    throw Errors.Type("Iterator.prototype.windows needs undersized to be \"only-full\" or \"allow-partial\", got " + Ops.DisplayValue(undersized));
                }

                allowPartial = u == "allow-partial";
            }
        }

        IteratorRecord rec = Direct(o);
        return JsValue.FromObject(new IteratorHelperObject(r.Intrinsics["%IteratorHelperPrototype%"])
        {
            Kind = kind,
            Underlying = rec,
            Size = (int)Math.Min(size.Num, int.MaxValue),
            AllowPartial = allowPartial,
            Buffer = [],
        });
    }

    /// <summary>The Array a chunk or window yields: a copy, because the buffer keeps being used.</summary>
    internal static JsValue BufferArray(List<JsValue> buffer)
    {
        Agent.Current.Alloc(64 + (16L * buffer.Count));
        return JsValue.FromObject(Ops.CreateArray([.. buffer]));
    }

    /// <summary>Iterator.prototype.includes (27.1.3.3.9).</summary>
    private static JsValue Includes(JsValue t, ReadOnlySpan<JsValue> a)
    {
        JsObject o = RequireObject(t, "includes");
        var closing = new IteratorRecord(o, default);
        JsValue skippedElements = A(a, 1);
        double toSkip = 0;
        if (!skippedElements.IsUndefined)
        {
            if (!skippedElements.IsNumber || !(double.IsInfinity(skippedElements.Num) || IsIntegral(skippedElements)))
            {
                Ops.IteratorCloseSilently(closing);
                throw Errors.Type("Iterator.prototype.includes needs an integer or Infinity for skippedElements, got " + Ops.DisplayValue(skippedElements));
            }

            toSkip = skippedElements.Num;
        }

        if (toSkip < 0)
        {
            Ops.IteratorCloseSilently(closing);
            throw Errors.Range("Iterator.prototype.includes needs a skippedElements that is not negative, got " + Ops.NumberToStr(toSkip));
        }

        if (double.IsFinite(toSkip) && toSkip > ArrayAlgo.MaxSafeInteger)
        {
            Ops.IteratorCloseSilently(closing);
            throw Errors.Range("Iterator.prototype.includes needs a skippedElements of at most 9007199254740991, got " + Ops.NumberToStr(toSkip));
        }

        IteratorRecord rec = Direct(o);
        double skipped = 0;
        while (Ops.IteratorStepValue(rec, out JsValue value))
        {
            if (skipped < toSkip)
            {
                skipped++;
            }
            else if (Ops.SameValueZero(value, A(a, 0)))
            {
                // IteratorClose(iterated, NormalCompletion(true)): an error from return() replaces the result.
                Ops.IteratorClose(rec);
                return JsValue.True;
            }
        }

        return JsValue.False;
    }

    /// <summary>Iterator.prototype.join (27.1.3.3.10).</summary>
    private static JsValue Join(JsValue t, JsValue separator)
    {
        JsObject o = RequireObject(t, "join");
        var closing = new IteratorRecord(o, default);
        string sep = ",";
        if (!separator.IsUndefined)
        {
            JsException? abrupt8 = null;
            try
            {
                sep = Ops.ToStr(separator);
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt8))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt8 is not null)
                {
                    Ops.IteratorCloseSilently(closing);
                }
            }
        }

        IteratorRecord rec = Direct(o);
        var sb = new System.Text.StringBuilder();
        long charged = 0; // characters already billed to the allocation budget
        bool first = true;
        while (Ops.IteratorStepValue(rec, out JsValue value))
        {
            if (first)
            {
                first = false;
            }
            else
            {
                sb.Append(sep);
            }

            if (!value.IsNullish)
            {
                JsException? abrupt9 = null;
                try
                {
                    sb.Append(Ops.ToStr(value));
                }
                catch (Exception e) when (Unwind.Note(e, ref abrupt9))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt9 is not null)
                    {
                        Ops.IteratorCloseSilently(rec);
                    }
                }
            }

            ArrayAlgo.CheckStringLength(sb.Length);
            if (sb.Length > charged)
            {
                Agent.Current.Alloc((sb.Length - charged) * 2L);
                charged = sb.Length;
            }
        }

        Agent.Current.Alloc(sb.Length * 2L);
        return Ops.Str(sb.ToString());
    }

    // ---- joint iteration (27.1.3.2.4, 27.1.3.2.5, 27.1.3.4.1) -------------------------------------------------

    internal static string StrictLengthMessage(int index) =>
        "Iterator.zip in strict mode needs iterators of equal length, but iterator " + Ops.NumberToStr(index) + " ended at a different time";

    /// <summary>IteratorCloseAll (7.4.12) with a normal or return completion: errors from return() are thrown, the first one last-closed wins.</summary>
    internal static void CloseAllNormally(List<IteratorRecord> iters)
    {
        JsException? pending = null;
        for (int i = iters.Count - 1; i >= 0; i--)
        {
            if (pending is not null)
            {
                Ops.IteratorCloseSilently(iters[i]);
                continue;
            }

            try
            {
                Ops.IteratorClose(iters[i]);
            }
            catch (JsException e)
            {
                pending = e;
            }
        }

        if (pending is not null)
        {
            throw pending;
        }
    }

    /// <summary>
    /// IteratorCloseAll (7.4.12) with a throw completion: every iterator is closed and errors from return() are dropped. The caller lets
    /// its own error go on afterwards, rather than have it thrown again from here (see <see cref="Unwind"/>).
    /// </summary>
    internal static void CloseAllSilently(List<IteratorRecord> iters)
    {
        for (int i = iters.Count - 1; i >= 0; i--)
        {
            Ops.IteratorCloseSilently(iters[i]);
        }
    }

    /// <summary>The finishResults closure of Iterator.zipKeyed: a null-prototype object keyed by the original keys.</summary>
    internal static JsValue KeyedResult(PropertyKey[] keys, List<JsValue> results)
    {
        var obj = new JsObject((JsObject?)null);
        for (int i = 0; i < keys.Length; i++)
        {
            obj.CreateDataPropertyOrThrow(keys[i], results[i]);
        }

        return JsValue.FromObject(obj);
    }

    /// <summary>Iterator.zip and Iterator.zipKeyed: read the options, collect the iterators, then hand them to IteratorZip.</summary>
    private static JsValue Zip(Realm r, JsValue iterables, JsValue options, bool keyed)
    {
        string fn = keyed ? "Iterator.zipKeyed" : "Iterator.zip";
        if (iterables.Ref is not JsObject iterablesObj)
        {
            throw Errors.Type(fn + " called on non-object");
        }

        // GetOptionsObject, then GetStringOption(options, "mode", reject, shortest/longest/strict, shortest).
        JsObject? opts = null;
        if (!options.IsUndefined)
        {
            opts = options.Ref as JsObject ?? throw Errors.Type(Ops.DisplayValue(options) + " is not an object");
        }

        ZipMode mode = ZipMode.Shortest;
        JsValue modeValue = opts is null ? default : opts.Get("mode");
        if (!modeValue.IsUndefined)
        {
            string? m = modeValue.IsString ? modeValue.AsString : null;
            if (m is null)
            {
                throw Errors.Type(fn + " needs the mode option to be a string, got " + Ops.DisplayValue(modeValue));
            }

            mode = m switch
            {
                "shortest" => ZipMode.Shortest,
                "longest" => ZipMode.Longest,
                "strict" => ZipMode.Strict,
                _ => throw Errors.Type(fn + " needs the mode option to be \"shortest\", \"longest\" or \"strict\", got \"" + m + "\""),
            };
        }

        JsValue paddingOption = default;
        if (mode == ZipMode.Longest)
        {
            paddingOption = opts is null ? default : opts.Get("padding");
            if (!paddingOption.IsUndefined && paddingOption.Ref is not JsObject)
            {
                throw Errors.Type(fn + " needs the padding option to be an object, got " + Ops.DisplayValue(paddingOption));
            }
        }

        var iters = new List<IteratorRecord>();
        var padding = new List<JsValue>();
        PropertyKey[]? keys = null;
        if (!keyed)
        {
            IteratorRecord input = Ops.GetIterator(iterables);
            while (true)
            {
                JsValue next;
                JsException? abrupt10 = null;
                try
                {
                    if (!Ops.IteratorStepValue(input, out next))
                    {
                        break;
                    }
                }
                catch (Exception e) when (Unwind.Note(e, ref abrupt10))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt10 is not null)
                    {
                        CloseAllSilently(iters);
                    }
                }

                JsException? abrupt11 = null;
                try
                {
                    iters.Add(GetIteratorFlattenable(next, false, fn));
                }
                catch (Exception e) when (Unwind.Note(e, ref abrupt11))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt11 is not null)
                    {
                        var needClosing = new List<IteratorRecord> { input };
                        needClosing.AddRange(iters);
                        CloseAllSilently(needClosing);
                    }
                }
            }

            if (mode == ZipMode.Longest)
            {
                FillPaddingFromIterable(iters, padding, paddingOption);
            }
        }
        else
        {
            var keyList = new List<PropertyKey>();
            JsException? abrupt12 = null;
            try
            {
                var all = new List<PropertyKey>();
                iterablesObj.OwnKeys(all);
                foreach (PropertyKey key in all)
                {
                    if (iterablesObj.GetOwnProperty(key, out PropertyDescriptor desc) && desc.Enumerable)
                    {
                        JsValue value = iterablesObj.Get(key);
                        if (!value.IsUndefined)
                        {
                            keyList.Add(key);
                            iters.Add(GetIteratorFlattenable(value, false, fn));
                        }
                    }
                }

                if (mode == ZipMode.Longest)
                {
                    var opt = paddingOption.Ref as JsObject;
                    foreach (PropertyKey key in keyList)
                    {
                        padding.Add(opt is null ? default : opt.Get(key));
                    }
                }
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt12))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt12 is not null)
                {
                    CloseAllSilently(iters);
                }
            }

            keys = [.. keyList];
        }

        if (mode == ZipMode.Longest && paddingOption.IsUndefined)
        {
            for (int i = 0; i < iters.Count; i++)
            {
                padding.Add(default);
            }
        }

        Agent.Current.Alloc(160 + (32L * iters.Count));
        return JsValue.FromObject(new IteratorHelperObject(r.Intrinsics["%IteratorHelperPrototype%"])
        {
            Kind = HelperKind.Zip,
            ZipIters = [.. iters],
            Open = [.. iters],
            Mode = mode,
            Padding = [.. padding],
            ZipKeys = keys,
        });
    }

    /// <summary>Iterator.zip step: with an iterable padding option, take one padding value per iterator, then close the padding iterator if it has more.</summary>
    private static void FillPaddingFromIterable(List<IteratorRecord> iters, List<JsValue> padding, JsValue paddingOption)
    {
        if (paddingOption.IsUndefined)
        {
            return;
        }

        IteratorRecord paddingIter;
        JsException? abrupt13 = null;
        try
        {
            paddingIter = Ops.GetIterator(paddingOption);
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt13))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt13 is not null)
            {
                CloseAllSilently(iters);
            }
        }

        bool using_ = true;
        for (int i = 0; i < iters.Count; i++)
        {
            if (using_)
            {
                JsValue next;
                JsException? abrupt14 = null;
                try
                {
                    if (!Ops.IteratorStepValue(paddingIter, out next))
                    {
                        using_ = false;
                        padding.Add(default);
                        continue;
                    }
                }
                catch (Exception e) when (Unwind.Note(e, ref abrupt14))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt14 is not null)
                    {
                        CloseAllSilently(iters);
                    }
                }

                padding.Add(next);
            }
            else
            {
                padding.Add(default);
            }
        }

        if (using_)
        {
            JsException? abrupt15 = null;
            try
            {
                Ops.IteratorClose(paddingIter);
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt15))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt15 is not null)
                {
                    CloseAllSilently(iters);
                }
            }
        }
    }

    private static JsObject RequireObject(JsValue t, string method) =>
        t.Ref as JsObject ?? throw Errors.Type("Iterator.prototype." + method + " called on non-object");

    /// <summary>Step 4 of the helper methods: a non-callable argument closes the receiver and throws.</summary>
    private static void RequireCallable(JsObject o, JsValue f)
    {
        if (!Ops.IsCallable(f))
        {
            Ops.IteratorCloseSilently(new IteratorRecord(o, default));
            throw ArrayAlgo.NotFunction(f);
        }
    }

    private static JsValue Lazy(Realm r, JsValue t, JsValue fn, HelperKind kind, string name)
    {
        JsObject o = RequireObject(t, name);
        RequireCallable(o, fn);
        IteratorRecord rec = Direct(o);
        return JsValue.FromObject(new IteratorHelperObject(r.Intrinsics["%IteratorHelperPrototype%"]) { Kind = kind, Underlying = rec, Fn = fn });
    }

    private static JsValue TakeDrop(Realm r, JsValue t, JsValue limit, HelperKind kind)
    {
        string name = kind == HelperKind.Take ? "take" : "drop";
        JsObject o = RequireObject(t, name);
        var closing = new IteratorRecord(o, default);
        double numLimit;
        JsException? abrupt16 = null;
        try
        {
            numLimit = Ops.ToNumber(limit);
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt16))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt16 is not null)
            {
                Ops.IteratorCloseSilently(closing);
            }
        }

        // A finite limit beyond 2^53 - 1 is a RangeError as well (the conformance suite is newer than the edition text here).
        double integerLimit = double.IsNaN(numLimit) ? double.NaN : Ops.ToIntegerOrInfinity(Ops.Num(numLimit));
        if (double.IsNaN(integerLimit) || integerLimit < 0 || (double.IsFinite(numLimit) && numLimit > ArrayAlgo.MaxSafeInteger))
        {
            Ops.IteratorCloseSilently(closing);
            throw Errors.Range(Ops.ToStr(limit) + " must be positive");
        }

        IteratorRecord rec = Direct(o);
        return JsValue.FromObject(new IteratorHelperObject(r.Intrinsics["%IteratorHelperPrototype%"]) { Kind = kind, Underlying = rec, Remaining = integerLimit });
    }

    /// <summary>every, find, forEach and some (27.1.3.3.3, .5, .7, .10): they consume the iterator eagerly.</summary>
    private static JsValue Eager(JsValue t, ReadOnlySpan<JsValue> a, string name)
    {
        JsObject o = RequireObject(t, name);
        JsValue fn = A(a, 0);
        RequireCallable(o, fn);
        IteratorRecord rec = Direct(o);
        long counter = 0;
        while (true)
        {
            if (!Ops.IteratorStepValue(rec, out JsValue value))
            {
                return name switch { "every" => JsValue.True, "some" => JsValue.False, _ => default };
            }

            JsValue result;
            JsException? abrupt17 = null;
            try
            {
                result = Ops.Call(fn, default, [value, Ops.Num(counter)]);
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt17))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt17 is not null)
                {
                    Ops.IteratorCloseSilently(rec);
                }
            }

            switch (name)
            {
                case "every":
                    if (!Ops.ToBoolean(result))
                    {
                        Ops.IteratorClose(rec);
                        return JsValue.False;
                    }

                    break;
                case "some":
                    if (Ops.ToBoolean(result))
                    {
                        Ops.IteratorClose(rec);
                        return JsValue.True;
                    }

                    break;
                case "find":
                    if (Ops.ToBoolean(result))
                    {
                        Ops.IteratorClose(rec);
                        return value;
                    }

                    break;
            }

            counter++;
        }
    }

    private static JsValue Reduce(JsValue t, ReadOnlySpan<JsValue> a)
    {
        JsObject o = RequireObject(t, "reduce");
        JsValue reducer = A(a, 0);
        RequireCallable(o, reducer);
        IteratorRecord rec = Direct(o);
        JsValue acc;
        long counter;
        if (a.Length < 2)
        {
            if (!Ops.IteratorStepValue(rec, out acc))
            {
                throw Errors.Type("Reduce of a done iterator with no initial value");
            }

            counter = 1;
        }
        else
        {
            acc = a[1];
            counter = 0;
        }

        while (Ops.IteratorStepValue(rec, out JsValue value))
        {
            JsException? abrupt18 = null;
            try
            {
                acc = Ops.Call(reducer, default, [acc, value, Ops.Num(counter)]);
            }
            catch (Exception e) when (Unwind.Note(e, ref abrupt18))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (abrupt18 is not null)
                {
                    Ops.IteratorCloseSilently(rec);
                }
            }

            counter++;
        }

        return acc;
    }

    private static JsValue ToArray(JsValue t)
    {
        JsObject o = RequireObject(t, "toArray");
        IteratorRecord rec = Direct(o);
        var items = new List<JsValue>();
        while (Ops.IteratorStepValue(rec, out JsValue value))
        {
            Agent.Current.Alloc(16);
            items.Add(value);
        }

        return JsValue.FromObject(Ops.CreateArray(items));
    }
}
