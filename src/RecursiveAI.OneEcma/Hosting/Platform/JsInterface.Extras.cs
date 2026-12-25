namespace RecursiveAI.OneEcma;

/// <summary>One step of an async iterable (Web IDL 3.7.10): the end of the iteration, a value, or a key and value pair.</summary>
public readonly struct JsAsyncItem
{
    private JsAsyncItem(bool end, JsValue key, JsValue value)
    {
        IsEnd = end;
        Key = key;
        Value = value;
    }

    /// <summary>The end of iteration: the iterator finishes with <c>{ value: undefined, done: true }</c>.</summary>
    public static JsAsyncItem End => new(true, default, default);

    /// <summary>The next value of a value async iterable (<c>async iterable&lt;V&gt;</c>).</summary>
    /// <param name="value">The value as a script value, already converted to its IDL type.</param>
    public static JsAsyncItem Of(JsValue value) => new(false, default, value);

    /// <summary>The next pair of a pair async iterable (<c>async iterable&lt;K, V&gt;</c>).</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public static JsAsyncItem Of(JsValue key, JsValue value) => new(false, key, value);

    /// <summary>Whether this is the end of the iteration.</summary>
    public bool IsEnd { get; }

    /// <summary>The key of a pair; undefined for a value item.</summary>
    public JsValue Key { get; }

    /// <summary>The value.</summary>
    public JsValue Value { get; }
}

/// <summary>The "initialization steps" of an async iterable (3.7.10): runs when <c>values()</c> (or <c>keys()</c>, <c>entries()</c>) creates the iterator.</summary>
/// <param name="self">The iterated platform object.</param>
/// <param name="args">The arguments of the call, as declared (<c>async iterable&lt;V&gt;(optional ReadableStreamIteratorOptions options)</c>); convert them here and throw a TypeError for a bad one, which makes the call itself throw.</param>
/// <returns>The iterator's state, passed to the later steps, or <see langword="null"/>.</returns>
public delegate object? JsAsyncIteratorInitialize(JsHostObject self, ReadOnlySpan<JsValue> args);

/// <summary>The "get the next iteration result" steps of an async iterable (3.7.10). The engine never has two running for one iterator: calls to <c>next()</c> and <c>return()</c> queue up.</summary>
/// <param name="self">The iterated platform object.</param>
/// <param name="state">What the initialization steps returned.</param>
/// <returns>A task for the next item or the end; a fault or a thrown <see cref="JsException"/> rejects the promise of <c>next()</c> and finishes the iterator.</returns>
public delegate Task<JsAsyncItem> JsAsyncNext(JsHostObject self, object? state);

/// <summary>The "asynchronous iterator return" steps (3.7.10): runs once, when <c>return(reason)</c> is called on an iterator that has not finished.</summary>
/// <param name="self">The iterated platform object.</param>
/// <param name="state">What the initialization steps returned.</param>
/// <param name="reason">The argument of <c>return</c>.</param>
/// <returns>A task that completes when the cleanup is done; a fault rejects the promise of <c>return()</c>.</returns>
public delegate Task JsAsyncReturn(JsHostObject self, object? state, JsValue reason);

/// <summary>An <c>async iterable</c> declaration of an interface (Web IDL 3.7.10); pass it to <see cref="JsInterface.AsyncIterable"/>.</summary>
public sealed class JsAsyncIterableDefinition
{
    /// <summary>Describes an async iterable.</summary>
    /// <param name="next">The "get the next iteration result" steps.</param>
    public JsAsyncIterableDefinition(JsAsyncNext next)
    {
        ArgumentNullException.ThrowIfNull(next);
        Next = next;
    }

    /// <summary>The "get the next iteration result" steps.</summary>
    public JsAsyncNext Next { get; }

    /// <summary>The "initialization steps", or <see langword="null"/>.</summary>
    public JsAsyncIteratorInitialize? Initialize { get; set; }

    /// <summary>The "asynchronous iterator return" steps, or <see langword="null"/> (then <c>return()</c> just finishes the iterator).</summary>
    public JsAsyncReturn? Return { get; set; }

    /// <summary>Whether the declaration is <c>async iterable&lt;K, V&gt;</c> (adds <c>keys</c> and <c>entries</c>, and makes <c>@@asyncIterator</c> <c>entries</c>). Default false: <c>async iterable&lt;V&gt;</c>.</summary>
    public bool IsPair { get; set; }

    /// <summary>The <c>length</c> of <c>values</c>, <c>keys</c> and <c>entries</c>: the number of required declared arguments. Default 0.</summary>
    public int Length { get; set; }
}

public sealed partial class JsInterface
{
    /// <summary>
    /// Defines a legacy factory function (3.8, [LegacyFactoryFunction]): a function such as <c>Image</c> that must be called with <c>new</c> and
    /// creates instances of this interface. Its <c>prototype</c> is the interface prototype object ({ not writable, not enumerable, not configurable }),
    /// and it is a property of the global object ({ writable, configurable, not enumerable }). Calling it without <c>new</c> throws a TypeError.
    /// </summary>
    /// <param name="name">The function's name, such as <c>Image</c>.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="construct">The steps; use <see cref="NewObject(object, JsObject?)"/> with the <c>new.target</c> it receives. A .NET exception becomes a script <c>Error</c>.</param>
    /// <returns>The function object.</returns>
    public JsObject LegacyFactoryFunction(string name, int length, HostConstructor construct) => LegacyFactoryFunction(name, length, construct, true);

    /// <summary>
    /// Defines a legacy factory function as <see cref="LegacyFactoryFunction(string, int, HostConstructor)"/> does, and with
    /// <paramref name="exposeOnGlobal"/> false leaves the global object alone, so that the host can define the property itself, for
    /// instance with <see cref="JsRealm.DefineDeferredData(JsObject, string, JsAttributes, Func{JsRealm, JsValue})"/>.
    /// </summary>
    /// <param name="name">The function's name.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="construct">The steps.</param>
    /// <param name="exposeOnGlobal">Whether to define the global property.</param>
    /// <returns>The function object, a new one at each call.</returns>
    public JsObject LegacyFactoryFunction(string name, int length, HostConstructor construct, bool exposeOnGlobal)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(construct);
        Realm.Engine.ChargeAllocation(256);
        // Like an interface constructor, a factory function is a recorded host call whose receiver slot carries new.target.
        NativeFn call = HostCalls.Wrap((nt, a) => construct(a, (JsObject)nt.Ref!), name + " constructor", live: true);
        var f = new NativeFunction(Realm.Inner, name, length, (_, a, nt) =>
        {
            if (nt is null)
            {
                throw JsPlatform.IllegalConstructor(name, true);
            }

            return call(JsValue.FromObject(nt), a, null);
        }, true);
        f.DefineDirect("prototype", JsValue.FromObject(Prototype), PropFlags.None);
        if (exposeOnGlobal)
        {
            Realm.WhenReady(() => Realm.Inner.Global.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden));
        }

        return f;
    }

    /// <summary>
    /// Declares an async iterable (3.7.10). <c>values</c> and <c>@@asyncIterator</c> are defined (a pair declaration adds <c>keys</c> and <c>entries</c>,
    /// and <c>@@asyncIterator</c> is <c>entries</c>). Each call creates an async iterator object whose prototype is <c>%Name AsyncIterator%</c>, inheriting
    /// from <c>%AsyncIteratorPrototype%</c>, with <c>next</c> and <c>return</c> that return promises. Calls on one iterator run one at a time, in order;
    /// a rejection or the end finishes it; the steps run through <see cref="JsMarshal.FromTask{T}"/>, so they are recorded and a task failure
    /// reports with the .NET type.
    /// </summary>
    /// <param name="definition">The declaration and its host steps.</param>
    public void AsyncIterable(JsAsyncIterableDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Realm.WhenReady(() =>
        {
            Realm engineRealm = Realm.Inner;
            string iterName = Name + " AsyncIterator";
            var iterProto = new JsObject(engineRealm.AsyncIteratorPrototype);
            iterProto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString(iterName), PropFlags.Configurable);

            JsValue Illegal(string member, JsValue t)
            {
                // 3.7.10.2: a receiver that is not the iterator gives a rejected promise, not a throw.
                JsPromise p = Realm.NewPromise();
                p.Reject(JsPlatform.IllegalInvocation(iterName, member, t, Realm.Engine.DetailedIllegalInvocation).Value);
                return p.Value;
            }

            iterProto.DefineDirect("next", JsValue.FromObject(engineRealm.Fn("next", 0, HostCalls.Wrap((t, _) =>
            {
                if (t.Ref is not PlatformAsyncIteratorObject it || !ReferenceEquals(it.Owner, this))
                {
                    return Illegal("next", t);
                }

                return JsMarshal.FromTask(Realm, iterName + ".next", () => NextAfter(it, definition), (_, item) =>
                    JsValue.FromObject(item.IsEnd ? Ops.CreateIterResult(default, true) : Ops.CreateIterResult(it.Kind switch
                    {
                        0 => item.Key,
                        1 => item.Value,
                        _ => JsValue.FromObject(JsArray.FromList(engineRealm.ArrayPrototype, [item.Key, item.Value])),
                    }, false)));
            }, iterName + ".next"))), PropFlags.Default);

            iterProto.DefineDirect("return", JsValue.FromObject(engineRealm.Fn("return", 1, HostCalls.Wrap((t, a) =>
            {
                if (t.Ref is not PlatformAsyncIteratorObject it || !ReferenceEquals(it.Owner, this))
                {
                    return Illegal("return", t);
                }

                JsValue reason = Arg(a, 0);
                return JsMarshal.FromTask(Realm, iterName + ".return", () => ReturnAfter(it, definition, reason), (_, _) =>
                    JsValue.FromObject(Ops.CreateIterResult(reason, true)));
            }, iterName + ".return"))), PropFlags.Default);

            JsObject Make(JsHostObject self, int kind, ReadOnlySpan<JsValue> args)
            {
                object? state = definition.Initialize?.Invoke(self, args);
                Realm.Engine.ChargeAllocation(128);
                return new PlatformAsyncIteratorObject(iterProto, this, self, kind, state);
            }

            JsObject values = Operation("values", definition.Length, (self, a) => JsValue.FromObject(Make(self, 1, a)));
            JsObject iteratorFunction = values;
            if (definition.IsPair)
            {
                Operation("keys", definition.Length, (self, a) => JsValue.FromObject(Make(self, 0, a)));
                iteratorFunction = Operation("entries", definition.Length, (self, a) => JsValue.FromObject(Make(self, 2, a)));
            }

            Prototype.DefineDirect(new PropertyKey(WellKnown.AsyncIterator), JsValue.FromObject(iteratorFunction), PropFlags.Hidden);
        });
    }

    // Calls to next() and return() of one iterator wait for the one before (3.7.10.2: the "ongoing promise"). A failure of the earlier call is the
    // earlier caller's to handle; the later call only waits for it to be over.
    private static async Task<JsAsyncItem> NextAfter(PlatformAsyncIteratorObject it, JsAsyncIterableDefinition def)
    {
        Task? before = it.Ongoing;
        TaskCompletionSource<JsAsyncItem> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        it.Ongoing = mine.Task;
        try
        {
            await WaitFor(before);
            if (it.Finished)
            {
                mine.SetResult(JsAsyncItem.End);
                return JsAsyncItem.End;
            }

            JsAsyncItem item = await def.Next(it.Target, it.State);
            if (item.IsEnd)
            {
                it.Finished = true;
            }

            mine.SetResult(item);
            return item;
        }
        catch (Exception e)
        {
            it.Finished = true;
            mine.SetException(e);
            throw;
        }
    }

    private static async Task<int> ReturnAfter(PlatformAsyncIteratorObject it, JsAsyncIterableDefinition def, JsValue reason)
    {
        Task? before = it.Ongoing;
        TaskCompletionSource<int> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        it.Ongoing = mine.Task;
        try
        {
            await WaitFor(before);
            if (!it.Finished)
            {
                it.Finished = true;
                if (def.Return is { } r)
                {
                    await r(it.Target, it.State, reason);
                }
            }

            mine.SetResult(0);
            return 0;
        }
        catch (Exception e)
        {
            mine.SetException(e);
            throw;
        }
    }

    private static async Task WaitFor(Task? before)
    {
        if (before is null)
        {
            return;
        }

        try
        {
            await before;
        }
        catch (Exception)
        {
            // Reported to whoever made that call.
        }
    }
}

/// <summary>A default asynchronous iterator object (3.7.10.1).</summary>
internal sealed class PlatformAsyncIteratorObject : JsObject
{
    internal readonly JsInterface Owner;
    internal readonly JsHostObject Target;
    internal readonly int Kind;
    internal readonly object? State;
    internal Task? Ongoing;
    internal bool Finished;

    internal PlatformAsyncIteratorObject(JsObject proto, JsInterface owner, JsHostObject target, int kind, object? state)
        : base(proto)
    {
        Owner = owner;
        Target = target;
        Kind = kind;
        State = state;
    }
}
