namespace RecursiveAI.OneEcma;

/// <summary>The signature of a built-in function body.</summary>
/// <param name="thisValue">The this value.</param>
/// <param name="args">The arguments; indexes past the end read as undefined through <see cref="Ops.Arg"/>.</param>
/// <param name="newTarget">The new.target for a construct call, null for a plain call.</param>
internal delegate JsValue NativeFn(JsValue thisValue, ReadOnlySpan<JsValue> args, JsObject? newTarget);

/// <summary>Base of all callable objects (ECMA-262 10.2).</summary>
internal abstract class JsFunction : JsObject
{
    internal Realm Realm;

    protected JsFunction(Shape shape, Realm realm)
        : base(shape, true)
    {
        Realm = realm;
    }

    private protected JsFunction(Shape shape, JsValue[] shared, Realm realm)
        : base(shape, shared)
    {
        Realm = realm;
    }

    internal override string ClassName => "Function";

    internal override bool IsCallable => true;
}

/// <summary>Built-ins that compiled code calls directly, by a form of their own (Builtins/ShortForms.cs), marked where they are defined.</summary>
internal enum KnownBuiltin : byte
{
    None,
    CharCodeAt,

    /// <summary><c>Function.prototype.call</c>.</summary>
    FunctionCall,

    /// <summary><c>Reflect.set</c>, which has no short form: it is named to be told apart (<see cref="Agent.NativeDepthReached"/>).</summary>
    ReflectSet,

    // From here on each has a method of its name in Builtins.ShortForms.
    IsArray,
    ObjectIs,
    HasOwnProperty,
    MapGet,
    MapHas,
    MapSet,
    SetHas,
    WeakMapGet,
    WeakMapHas,
    WeakMapSet,
    StringIndexOf,
    StringIncludes,
    StringStartsWith,
    StringConstructor,
    Trim,
    ArrayIndexOf,
    ArrayIncludes,
    ArrayPush,
    ArrayConstructor,
    GetPrototypeOf,
    IsExtensible,
    Keys,
    ReflectGet,
    Clz32,
}

/// <summary>A built-in function implemented in C#.</summary>
internal sealed class NativeFunction : JsFunction
{
    private readonly NativeFn _fn;

    /// <summary>The delegate behind the function, so the interpreter can recognise a few hot built-ins by reference.</summary>
    internal NativeFn Fn => _fn;

    /// <summary>Set for the built-ins compiled code has a shorter way to call.</summary>
    internal readonly KnownBuiltin Known;
    private readonly bool _ctor;

    /// <summary>How the optimizing tier's feedback names this function without keeping it.</summary>
    internal WeakReference<object>? Weak;

    /// <summary>The name the function was created with; Function.prototype.toString shows it even after the "name" property is redefined.</summary>
    internal readonly string InitialName;

    internal NativeFunction(Realm realm, string name, int length, NativeFn fn, bool isConstructor = false, JsObject? proto = null, KnownBuiltin known = KnownBuiltin.None)
        : base(Realm.FunctionShape(proto ?? realm.FunctionPrototype, 0), realm)
    {
        _fn = fn;
        _ctor = isConstructor;
        InitialName = name;
        Known = known;
        Slots[0] = JsValue.FromNumber(length);
        Slots[1] = JsValue.FromString(name);
    }

    /// <summary>A nameless built-in whose two slots are shared until one of them is written (see <see cref="Realm.AnonymousFn"/>).</summary>
    internal NativeFunction(Realm realm, NativeFn fn, JsValue[] shared)
        : base(Realm.FunctionShape(realm.FunctionPrototype, 0), shared, realm)
    {
        _fn = fn;
        InitialName = string.Empty;
    }

    /// <summary>What a function the engine makes many of keeps for itself, instead of a delegate that closes over it.</summary>
    internal object? State;

    /// <summary>True for %ThrowTypeError% (10.2.4), the accessor behind the restricted <c>caller</c> and <c>arguments</c> properties.</summary>
    internal bool IsThrowTypeError;

    internal override bool IsConstructor => _ctor;

    // Reached from native code only, so this is where one built-in calling another is counted.
    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Agent a = Agent.Current;
        a.Descend();
        try
        {
            return Call(a, thisValue, args);
        }
        finally
        {
            a.Ascend();
        }
    }

    /// <summary>
    /// The rest of a call from compiled code whose step and number are counted: the short form it went to (Builtins/ShortForms.cs) has
    /// declined. No built-in is current there.
    /// </summary>
    internal JsValue CallCounted(Agent a, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        // The ordinary call counts itself and looks at the alarm, which may have rung since the site did.
        a.NativeCalls--;
        Profiling.NotBuiltin(a, this);
        if (!Vm.Jit.CalledThrough(a))
        {
            return Call(a, thisValue, args);
        }

        a.DescendCounted();
        try
        {
            return Call(a, thisValue, args);
        }
        finally
        {
            a.Ascend();
        }
    }

    /// <summary>Call for a caller that already holds the current agent (the interpreter loop), saving a thread-static read per native call.</summary>
    internal JsValue Call(Agent a, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        a.EnterNative();
        Profiling.Builtin(a, this);
        NativeFunction? prev = a.CurrentNative;
        if (prev is null && ReferenceEquals(a.Realm, Realm))
        {
            // The common call, made from script: nothing to save, and what is put back is a constant, which needs no write barrier.
            a.CurrentNative = this;
            a.CurrentNativeThis = thisValue;
            a.CurrentNativeNew = false;
            JsValue fast = _fn(thisValue, args, null);
            // Not restored when _fn throws: the interpreter clears it where it catches, and entry points reset it.
            a.CurrentNative = null;
            a.CurrentNativeThis = default;
            return fast;
        }

        JsValue prevThis = a.CurrentNativeThis;
        bool prevNew = a.CurrentNativeNew;
        a.CurrentNative = this;
        a.CurrentNativeThis = thisValue;
        a.CurrentNativeNew = false;
        JsValue result;
        if (ReferenceEquals(a.Realm, Realm))
        {
            result = _fn(thisValue, args, null);
        }
        else
        {
            Realm saved = a.Realm;
            a.Realm = Realm;
            try
            {
                result = _fn(thisValue, args, null);
            }
            finally
            {
                a.Realm = saved;
            }
        }

        a.CurrentNative = prev;
        a.CurrentNativeThis = prevThis;
        a.CurrentNativeNew = prevNew;
        return result;
    }

    internal override JsValue Construct(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        Agent a = Agent.Current;
        a.EnterNative();
        Profiling.Builtin(a, this);
        a.Descend();
        Realm saved = a.Realm;
        NativeFunction? prev = a.CurrentNative;
        JsValue prevThis = a.CurrentNativeThis;
        bool prevNew = a.CurrentNativeNew;
        a.CurrentNative = this;
        a.CurrentNativeThis = default;
        a.CurrentNativeNew = true;
        a.Realm = Realm;
        try
        {
            JsValue result = _fn(default, args, newTarget);
            a.CurrentNative = prev;
            a.CurrentNativeThis = prevThis;
            a.CurrentNativeNew = prevNew;
            return result;
        }
        finally
        {
            a.Realm = saved;
            a.Ascend();
        }
    }
}

/// <summary>A function whose body is bytecode (ECMA-262 10.2): ordinary, arrow, method, accessor, class constructor, generator, async.</summary>
internal sealed class ScriptFunction : JsFunction
{
    internal FunctionCode Code;
    internal Env? Env;
    internal ThisContext? OuterThis;

    internal bool IsClassConstructor => Code.Kind is FunctionKind.ClassConstructor or FunctionKind.DerivedConstructor;

    internal bool IsDerived => Code.Kind == FunctionKind.DerivedConstructor;

    // Only methods, class constructors and functions of a module have any of these, so other functions, closures above all, carry one
    // reference for them.
    private Parts? _parts;

    /// <summary>
    /// What few functions have. The one a module holds (<see cref="ModuleRecord.FunctionParts"/>) is shared by all its functions that
    /// have nothing else, and is copied before a function writes to it.
    /// </summary>
    internal sealed class Parts
    {
        internal ModuleRecord? Module;
        internal bool Shared;
        internal JsObject? HomeObject;
        internal List<ClassFieldDef>? Fields;
        internal List<PrivateMethodDef>? PrivateMethods;
    }

    private Parts OwnParts() => _parts is { Shared: false } own ? own : _parts = new Parts { Module = _parts?.Module };

    internal JsObject? HomeObject
    {
        get => _parts?.HomeObject;
        set => OwnParts().HomeObject = value;
    }

    internal List<ClassFieldDef>? Fields
    {
        get => _parts?.Fields;
        set => OwnParts().Fields = value;
    }

    internal List<PrivateMethodDef>? PrivateMethods
    {
        get => _parts?.PrivateMethods;
        set => OwnParts().PrivateMethods = value;
    }

    /// <summary>The module the function was made in, or null. It is given once, before anything else can be.</summary>
    internal ModuleRecord? Module
    {
        get => _parts?.Module;
        set
        {
            if (value is null)
            {
                return;
            }

            if (_parts is null)
            {
                _parts = value.FunctionParts;
            }
            else
            {
                OwnParts().Module = value;
            }
        }
    }

    /// <summary>Estimated bytes of a script function object: fields, three property slots and the shape reference.</summary>
    internal const int ClosureBytes = 224;

    /// <summary>Estimated bytes of the <c>prototype</c> object made when it is first needed (10.2.5 MakeConstructor).</summary>
    internal const int PrototypeObjectBytes = 160;

    /// <summary>True for a sloppy function declared or expressed with <c>function</c> (not an arrow, method, class, generator or async function), the kind that may report its caller.</summary>
    internal bool HasLegacyCaller => !Code.Strict && Code.Kind == FunctionKind.Normal && !Code.IsAsync && !Code.IsGenerator && !IsClassConstructor;

    /// <summary>The function that is calling this one right now, or null when it is not running, was called from non-function code, or the caller is strict.</summary>
    internal JsValue LegacyCaller()
    {
        // The activations, innermost first: the frames, and between them the records of frameless calls.
        Agent ag = Agent.Current;
        int depth = ag.CallDepth;
        bool found = false;
        for (Frame? fr = ag.Frame; fr is not null; fr = fr.Caller)
        {
            for (; depth > fr.Depth; depth--)
            {
                if (found)
                {
                    return ag.Acts[depth].Func is { } above && !above.Code.Strict ? JsValue.FromObject(above) : JsValue.Null;
                }

                found = ReferenceEquals(ag.Acts[depth].Func, this);
            }

            depth = fr.Depth - 1;

            // Code run by eval is no frame of its own here: neither the running function nor its caller.
            if (fr.Code.Kind == FunctionKind.Eval)
            {
                continue;
            }

            if (found)
            {
                return fr.Func is { } caller && !caller.Code.Strict ? JsValue.FromObject(caller) : JsValue.Null;
            }

            found = ReferenceEquals(fr.Func, this);
        }

        return JsValue.Null;
    }

    internal ScriptFunction(Realm realm, FunctionCode code, Env? env, JsObject proto, bool withPrototype, bool readOnlyPrototype = false)
        : base(Realm.FunctionShape(proto, withPrototype ? (readOnlyPrototype ? 2 : 1) : 0), realm)
    {
        Code = code;
        Env = env;
        Created();
        Slots[0] = JsValue.FromNumber(code.Length);
        Slots[1] = JsValue.FromString(code.Name);
    }

    /// <summary>
    /// A plain function whose <c>prototype</c> is still to be made. Until it is, every closure of one code holds the same three values,
    /// so <paramref name="shared"/> is one array for all of them, as for arrow functions; see <see cref="Realize"/>.
    /// </summary>
    internal ScriptFunction(Realm realm, FunctionCode code, Env? env, JsObject proto, JsValue[] shared)
        : base(Realm.FunctionShape(proto, 3), shared, realm)
    {
        Lazy = true;
        Code = code;
        Env = env;
        Created();
    }

    /// <summary>
    /// An arrow function. Its own properties are <c>length</c> and <c>name</c>, the same for every closure of one code, so they all
    /// start with the same array of values (see <see cref="JsObject(Shape, JsValue[])"/>).
    /// </summary>
    internal ScriptFunction(Realm realm, FunctionCode code, Env? env, JsObject proto)
        : base(Realm.FunctionShape(proto, 0), code.ArrowSlots ??= [JsValue.FromNumber(code.Length), JsValue.FromString(code.Name)], realm)
    {
        Code = code;
        Env = env;
        Created();
    }

    private void Created()
    {
        // 10.2.3 OrdinaryFunctionCreate: the object and its slots are billed when it is made.
        Agent.CurrentOrNull?.Alloc(ClosureBytes);
        Env?.MarkCaptured();
    }

    internal override bool IsConstructor => Code.Kind switch
    {
        FunctionKind.Normal => !Code.IsAsync && !Code.IsGenerator,
        FunctionKind.ClassConstructor or FunctionKind.DerivedConstructor => true,
        _ => false,
    };

    // ---- the deferred "prototype" property ------------------------------------------------------
    // OrdinaryFunctionCreate and MakeConstructor (ECMA-262 10.2.3, 10.2.5) give every ordinary function an own "prototype" holding
    // a fresh object whose "constructor" points back. Most closures never touch it, so the object is created the first time anything
    // can observe it: a lookup or definition of that key, a definition through [[DefineOwnProperty]], listing or deleting own keys,
    // changing the prototype or extensibility. Until then the slot is an accessor-flagged placeholder. An assignment that adds
    // another property leaves it in place: its position in the shape keeps it after "length" and "name" and before whatever was
    // added later, the order OrdinaryOwnPropertyKeys (10.1.11.1) lists them in.

    private static bool IsPrototypeKey(PropertyKey key) => key.Ref is string s && s == "prototype";

    internal override void Realize()
    {
        if (!Lazy)
        {
            return;
        }

        // Charged first: a refused charge must leave the function as it was, to be completed at the next use.
        Agent.CurrentOrNull?.Alloc(PrototypeObjectBytes);
        Lazy = false;
        var p = new JsObject(Realm.ObjectPrototype);
        p.AddProperty("constructor", JsValue.FromObject(this), PropFlags.Hidden);
        Shape lazy = Shape;
        if (lazy.IsDictionary)
        {
            // A dictionary shape belongs to this object alone; a new identity makes every cache look again.
            lazy.SetFlags(2, PropFlags.Writable);
            Shape = lazy.Reissue();
        }
        else
        {
            Shape = Realm.FunctionShape(lazy.Proto!, 1).Replay(lazy, lazy.Count - 3);
        }

        OwnSlots();
        Slots[2] = JsValue.FromObject(p);
    }

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (Lazy && IsPrototypeKey(key))
        {
            Realize();
        }

        return base.GetOwnProperty(key, out desc);
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (Lazy && IsPrototypeKey(key))
        {
            Realize();
        }

        return base.TryGetOwn(key, receiver, out value);
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        Realize();
        return base.DefineOwnProperty(key, desc);
    }

    internal override bool Delete(PropertyKey key)
    {
        Realize();
        return base.Delete(key);
    }

    internal override void OwnKeys(List<PropertyKey> keys)
    {
        Realize();
        base.OwnKeys(keys);
    }

    internal override bool SetPrototypeOf(JsObject? p)
    {
        Realize();
        return base.SetPrototypeOf(p);
    }

    internal override bool PreventExtensions()
    {
        Realize();
        return base.PreventExtensions();
    }

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => Vm.CallFunction(this, thisValue, args, null);

    internal override JsValue Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) => Vm.CallFunction(this, default, args, newTarget);
}

internal sealed class ClassFieldDef
{
    internal PropertyKey Key;
    internal PrivateName? Private;
    internal ScriptFunction? Init;
    /// <summary>For a computed field initialized with an anonymous function or class: the key that names each value.</summary>
    internal JsValue? NameFromKey;
}

internal sealed class PrivateMethodDef
{
    internal PrivateName Name = null!;
    internal JsObject? Method;
    internal JsObject? Getter;
    internal JsObject? Setter;
}

/// <summary>A Private Name (6.2.12): identity per class evaluation.</summary>
internal sealed class PrivateName
{
    internal PrivateName(string description) => Description = description;

    internal string Description { get; }
}

/// <summary>A bound function exotic object (10.4.1).</summary>
internal sealed class BoundFunction : JsFunction
{
    internal readonly JsObject Target;
    internal readonly JsValue BoundThis;
    internal readonly JsValue[] BoundArgs;

    // What a call needs from the whole chain under this link, found once when the link is made: nothing about a bound function
    // ever changes. A bound function of a bound function is then called in one step (10.4.1.1 applied again and again changes
    // only the arguments and the this value, and nothing can observe the steps in between), however long the chain. Arguments are
    // not copied from link to link, which would take memory with the square of the chain's length; instead the links that have
    // any are chained to each other.
    private readonly BoundFunction _innermost;

    /// <summary>What a call of this function ends up running: the target under every link of the chain.</summary>
    internal JsObject Underlying => _innermost.Target;

    private readonly BoundFunction? _withArgs;
    private readonly int _linksBelow;
    private readonly int _boundCount;
    private readonly bool _constructor;

    internal BoundFunction(Realm realm, JsObject target, JsValue boundThis, JsValue[] boundArgs, JsObject? proto)
        : base(Shape.RootFor(proto), realm)
    {
        // 10.4.1.3 BoundFunctionCreate: the object plus a copy of the bound arguments.
        Agent.CurrentOrNull?.Alloc(192 + (boundArgs.Length * 16L));
        Target = target;
        BoundThis = boundThis;
        BoundArgs = boundArgs;
        // Kept, not asked of the target each time: the target may be bound too, any number of times over.
        _constructor = target.IsConstructor;
        if (target is BoundFunction next)
        {
            _innermost = next._innermost;
            _linksBelow = next._linksBelow + 1;
            _boundCount = next._boundCount + boundArgs.Length;
            _withArgs = boundArgs.Length > 0 ? this : next._withArgs;
        }
        else
        {
            _innermost = this;
            _boundCount = boundArgs.Length;
            _withArgs = boundArgs.Length > 0 ? this : null;
        }
    }

    internal override bool IsConstructor => _constructor;

    // The bound arguments of the whole chain, innermost first, then the caller's. The result may be the caller's own span or a
    // link's array: callees only read their arguments.
    private ReadOnlySpan<JsValue> Arguments(ReadOnlySpan<JsValue> args)
    {
        if (_withArgs is not { } first)
        {
            return args;
        }

        if (args.IsEmpty && first.BoundArgs.Length == _boundCount)
        {
            return first.BoundArgs;
        }

        var all = new JsValue[_boundCount + args.Length];
        int at = _boundCount;
        args.CopyTo(all.AsSpan(at));
        for (BoundFunction? link = first; link is not null; link = (link.Target as BoundFunction)?._withArgs)
        {
            at -= link.BoundArgs.Length;
            link.BoundArgs.CopyTo(all, at);
        }

        return all;
    }

    // Every link is still a step of work to the script, charged before anything else happens.
    private void ChargeLinks()
    {
        if (_linksBelow != 0)
        {
            Agent.Current.Ticks(_linksBelow);
        }
    }

    // 10.4.1.2 step 5, at every link in turn: a new.target that is one of the links from here down ends up as the innermost target.
    private bool IsLinkFromHere(JsObject candidate)
    {
        if (candidate is not BoundFunction other || !ReferenceEquals(other._innermost, _innermost) || other._linksBelow > _linksBelow)
        {
            return false;
        }

        BoundFunction link = this;
        for (int i = _linksBelow - other._linksBelow; i > 0; i--)
        {
            link = (BoundFunction)link.Target;
        }

        return ReferenceEquals(link, other);
    }

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        ChargeLinks();
        BoundFunction innermost = _innermost;
        return innermost.Target.Call(innermost.BoundThis, Arguments(args));
    }

    internal override JsValue Construct(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        ChargeLinks();
        JsObject target = _innermost.Target;
        ReadOnlySpan<JsValue> all = Arguments(args);
        return target.Construct(all, IsLinkFromHere(newTarget) ? target : newTarget);
    }
}

/// <summary>An error instance ([[ErrorData]]) with the frames captured when it was created.</summary>
internal sealed class JsError : JsObject
{
    internal List<StackFrameInfo>? Frames;

    /// <summary>The resource whose disposal threw this error, when it was thrown while a scope's resources were being disposed.</summary>
    internal DisposalOrigin? Disposal;

    /// <summary>A report the engine built for this error where it was raised (a module that cannot be found, an import that names a missing export); used instead of one rebuilt from the frames.</summary>
    internal Diagnostics.Diagnostic? Preset;

    /// <summary>.NET frames of the exception this error stands for, shown before the script frames in <c>stack</c>.</summary>
    internal List<StackFrameInfo>? LeadingHostFrames;

    /// <summary>What the host boundary adds to the report of this error (see <see cref="HostErrors"/>).</summary>
    internal HostErrorInfo? HostInfo;

    /// <summary>The name a platform error (a <c>DOMException</c>) reports under when its <c>name</c> is an accessor the report cannot read without running script.</summary>
    internal string? KindName;

    /// <summary>True until <c>stack</c> is first read: V8 formats the header ("Name: message") then, so a name or message set after construction shows.</summary>
    internal bool StackPending;

    /// <summary>
    /// For an error the host made, which of them it was (from 1, per engine; 0 otherwise), and whether by <c>NewErrorObject</c>. A
    /// recording tells by this that a host function made the error it throws during that very call.
    /// </summary>
    internal long HostStamp;

    internal bool HostMadeWithPrototype;

    internal JsError(JsObject? proto)
        : base(proto)
    {
        ReadsApart();
    }

    private static bool IsStack(PropertyKey key) => key.String == "stack";

    /// <summary>The frames <c>stack</c> lists: the .NET frames of the exception this error stands for, then the script frames.</summary>
    internal IReadOnlyList<StackFrameInfo> AllFrames()
    {
        if (LeadingHostFrames is not { Count: > 0 } lead || Frames is null)
        {
            return Frames ?? [];
        }

        var all = new List<StackFrameInfo>(lead.Count + Frames.Count);
        all.AddRange(lead);
        all.AddRange(Frames);
        return all;
    }

    private void FormatStackNow()
    {
        int s = Shape.Lookup("stack", out PropFlags f);
        if (s >= 0 && (f & PropFlags.Accessor) == 0 && Frames is not null)
        {
            // A text that differs from the one rendered at creation is a new string script can keep: a long name or message set
            // since is copied into it.
            string text = Errors.FormatStack(Errors.Header(this), AllFrames());
            if (!Slots[s].IsString || Slots[s].AsString != text)
            {
                Agent.AllocCopy(text.Length);
                Slots[s] = JsValue.FromString(text);
            }
        }

        StackPending = false;
    }

    internal override bool WalksOn(PropertyKey key)
    {
        if (StackPending && IsStack(key))
        {
            FormatStackNow();
        }

        return true;
    }

    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        if (StackPending && IsStack(key))
        {
            FormatStackNow();
        }

        return base.Get(key, receiver);
    }

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (StackPending && IsStack(key))
        {
            FormatStackNow();
        }

        return base.GetOwnProperty(key, out desc);
    }

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver)
    {
        // A guarded error keeps the pending stack until the write is allowed, which DefineOwnProperty finds out.
        if (StackPending && !Guarded && IsStack(key))
        {
            StackPending = false;
        }

        return base.Set(key, value, receiver);
    }

    internal override bool Delete(PropertyKey key)
    {
        bool deleted = base.Delete(key);
        if (deleted && StackPending && IsStack(key))
        {
            // A stack added again after this is the script's own value, not one to format over.
            StackPending = false;
        }

        return deleted;
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        AskBeforeChange(JsMutationKind.DefineProperty, key);
        if (StackPending && IsStack(key))
        {
            StackPending = false;
        }

        return OrdinaryDefineOwnProperty(key, desc);
    }

    internal override string ClassName => "Error";
}

/// <summary>A Boolean, Number, Symbol or BigInt wrapper object.</summary>
internal sealed class JsPrimitiveObject : JsObject
{
    internal readonly JsValue Value;
    private readonly string _class;

    internal JsPrimitiveObject(JsObject? proto, JsValue value, string className)
        : base(proto)
    {
        Value = value;
        _class = className;
    }

    internal override string ClassName => _class;
}

/// <summary>A String exotic object (10.4.3).</summary>
internal sealed class JsStringObject : JsObject
{
    internal readonly string Value;

    internal JsStringObject(JsObject? proto, string value)
        : this(LengthShape(proto), value)
    {
    }

    /// <summary>For a shape made by <see cref="LengthShape"/>, which callers that wrap strings often keep.</summary>
    internal JsStringObject(Shape lengthShape, string value)
        : base(lengthShape, exactSlots: true)
    {
        Value = value;
        Slots[0] = JsValue.FromNumber(value.Length);
    }

    internal static Shape LengthShape(JsObject? proto) => Shape.RootFor(proto).Add("length", PropFlags.None);

    internal override string ClassName => "String";

    internal override bool IsPlainStorage => false;

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (base.GetOwnProperty(key, out desc))
        {
            return true;
        }

        if (key.TryGetIndex(out uint i) && i < (uint)Value.Length)
        {
            desc = PropertyDescriptor.Data(JsValue.FromString(Ops.CharStr(Value[(int)i])), PropFlags.Enumerable);
            return true;
        }

        return false;
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (key.TryGetIndex(out uint i) && i < (uint)Value.Length)
        {
            value = JsValue.FromString(Ops.CharStr(Value[(int)i]));
            return true;
        }

        return base.TryGetOwn(key, receiver, out value);
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        if (key.TryGetIndex(out uint i) && i < (uint)Value.Length)
        {
            // 10.4.3.2 step 3: an existing string index is compatible only with an identical descriptor
            // (IsCompatiblePropertyDescriptor against {value: the character, writable: false, enumerable: true, configurable: false}).
            // Nothing is stored: the character is not a property of the object's storage.
            return !desc.IsAccessor
                && !(desc.HasConfigurable && desc.Configurable)
                && !(desc.HasEnumerable && !desc.Enumerable)
                && !(desc.HasWritable && desc.Writable)
                && !(desc.HasValue && !Ops.SameValue(desc.Value, JsValue.FromString(Ops.CharStr(Value[(int)i]))));
        }

        return base.DefineOwnProperty(key, desc);
    }

    internal override bool Delete(PropertyKey key) => key.TryGetIndex(out uint i) && i < (uint)Value.Length ? false : base.Delete(key);

    internal override void OwnKeys(List<PropertyKey> keys)
    {
        Agent.AllocIndexKeys(Value.Length);
        for (int i = 0; i < Value.Length; i++)
        {
            keys.Add(new PropertyKey(i.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)));
        }

        base.OwnKeys(keys);
    }
}

/// <summary>An arguments object (10.4.4); mapped when <see cref="MapEnv"/> is set.</summary>
internal sealed class JsArguments : JsObject
{
    internal Env? MapEnv;
    internal int[]? Map;

    internal JsArguments(JsObject? proto)
        : base(proto)
    {
    }

    internal override string ClassName => "Arguments";

    internal override bool IsPlainStorage => false;

    private bool IsMapped(PropertyKey key, out int slot)
    {
        slot = -1;
        if (Map is not null && key.TryGetIndex(out uint i) && i < (uint)Map.Length && Map[i] >= 0)
        {
            slot = Map[i];
            return true;
        }

        return false;
    }

    private void Unmap(PropertyKey key)
    {
        if (key.TryGetIndex(out uint i) && Map is not null && i < (uint)Map.Length)
        {
            Map[i] = -1;
        }
    }

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (!base.GetOwnProperty(key, out desc))
        {
            return false;
        }

        if (IsMapped(key, out int slot))
        {
            desc.Value = MapEnv!.Slots[slot];
        }

        return true;
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (IsMapped(key, out int slot))
        {
            value = MapEnv!.Slots[slot];
            return true;
        }

        return base.TryGetOwn(key, receiver, out value);
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        bool mapped = IsMapped(key, out int slot);
        PropertyDescriptor d = desc;
        if (mapped && desc.IsData && !desc.HasValue && desc.HasWritable && !desc.Writable)
        {
            d.Value = MapEnv!.Slots[slot];
            d.HasValue = true;
        }

        if (!base.DefineOwnProperty(key, d))
        {
            return false;
        }

        if (mapped)
        {
            if (desc.IsAccessor)
            {
                Unmap(key);
            }
            else
            {
                if (desc.HasValue)
                {
                    MapEnv!.Slots[slot] = desc.Value;
                }

                if (desc.HasWritable && !desc.Writable)
                {
                    Unmap(key);
                }
            }
        }

        return true;
    }

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver)
    {
        if (ReferenceEquals(receiver.Ref, this) && !Guarded && IsMapped(key, out int slot))
        {
            MapEnv!.Slots[slot] = value;
        }

        return base.Set(key, value, receiver);
    }

    internal override bool Delete(PropertyKey key)
    {
        bool mapped = IsMapped(key, out _);
        if (!base.Delete(key))
        {
            return false;
        }

        if (mapped)
        {
            Unmap(key);
        }

        return true;
    }
}
