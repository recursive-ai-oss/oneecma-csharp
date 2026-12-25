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

/// <summary>A built-in function implemented in C#.</summary>
internal sealed class NativeFunction : JsFunction
{
    private readonly NativeFn _fn;

    /// <summary>The delegate behind the function, so the interpreter can recognise a few hot built-ins by reference.</summary>
    internal NativeFn Fn => _fn;
    private readonly bool _ctor;

    /// <summary>The name the function was created with; Function.prototype.toString shows it even after the "name" property is redefined.</summary>
    internal readonly string InitialName;

    internal NativeFunction(Realm realm, string name, int length, NativeFn fn, bool isConstructor = false, JsObject? proto = null)
        : base(realm.FunctionShape(proto ?? realm.FunctionPrototype, 0), realm)
    {
        _fn = fn;
        _ctor = isConstructor;
        InitialName = name;
        Slots[0] = JsValue.FromNumber(length);
        Slots[1] = JsValue.FromString(name);
    }

    /// <summary>A nameless built-in whose two slots are shared until one of them is written (see <see cref="Realm.AnonymousFn"/>).</summary>
    internal NativeFunction(Realm realm, NativeFn fn, JsValue[] shared)
        : base(realm.FunctionShape(realm.FunctionPrototype, 0), shared, realm)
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

    /// <summary>Call for a caller that already holds the current agent (the interpreter loop), saving a thread-static read per native call.</summary>
    internal JsValue Call(Agent a, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        a.EnterNative();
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

    // Only methods and class constructors have these, so other functions, closures above all, carry one reference for them.
    private ClassParts? _class;

    private sealed class ClassParts
    {
        internal JsObject? HomeObject;
        internal List<ClassFieldDef>? Fields;
        internal List<PrivateMethodDef>? PrivateMethods;
    }

    internal JsObject? HomeObject
    {
        get => _class?.HomeObject;
        set => (_class ??= new ClassParts()).HomeObject = value;
    }

    internal List<ClassFieldDef>? Fields
    {
        get => _class?.Fields;
        set => (_class ??= new ClassParts()).Fields = value;
    }

    internal List<PrivateMethodDef>? PrivateMethods
    {
        get => _class?.PrivateMethods;
        set => (_class ??= new ClassParts()).PrivateMethods = value;
    }
    internal ModuleRecord? Module;

    /// <summary>Estimated bytes of a script function object: fields, three property slots and the shape reference.</summary>
    internal const int ClosureBytes = 224;

    /// <summary>Estimated bytes of the <c>prototype</c> object made when it is first needed (10.2.5 MakeConstructor).</summary>
    internal const int PrototypeObjectBytes = 160;

    /// <summary>True for a sloppy function declared or expressed with <c>function</c> (not an arrow, method, class, generator or async function), the kind that may report its caller.</summary>
    internal bool HasLegacyCaller => !Code.Strict && Code.Kind == FunctionKind.Normal && !Code.IsAsync && !Code.IsGenerator && !IsClassConstructor;

    /// <summary>The function that is calling this one right now, or null when it is not running, was called from non-function code, or the caller is strict.</summary>
    internal JsValue LegacyCaller()
    {
        for (Frame? fr = Agent.Current.Frame; fr is not null; fr = fr.Caller)
        {
            if (ReferenceEquals(fr.Func, this))
            {
                return fr.Caller?.Func is { } caller && !caller.Code.Strict ? JsValue.FromObject(caller) : JsValue.Null;
            }
        }

        return JsValue.Null;
    }

    internal ScriptFunction(Realm realm, FunctionCode code, Env? env, JsObject proto, bool withPrototype, bool readOnlyPrototype = false)
        : base(realm.FunctionShape(proto, withPrototype ? (readOnlyPrototype ? 2 : 1) : 0), realm)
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
        : base(realm.FunctionShape(proto, 3), shared, realm)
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
        : base(realm.FunctionShape(proto, 0), code.ArrowSlots ??= [JsValue.FromNumber(code.Length), JsValue.FromString(code.Name)], realm)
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
    // can observe it: a lookup or definition of that key, listing or deleting own keys, adding another property (it keeps its place
    // after "length" and "name"), changing the prototype or extensibility. Until then the slot is an accessor-flagged placeholder.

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
        Shape = Realm.FunctionShape(Shape.Proto!, 1);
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
    internal bool AnonymousFn;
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
    }

    private readonly bool _constructor;

    internal override bool IsConstructor => _constructor;

    // A bound function of a bound function is called in one step (10.4.1.1 applied again and again changes only the arguments and
    // the this value, and nothing can observe the steps in between), so a chain of them costs no stack. Every link is still work.
    private JsObject Unwrap(ReadOnlySpan<JsValue> args, out JsValue[] all, out JsValue thisValue, ref JsObject? newTarget)
    {
        int count = BoundArgs.Length + args.Length;
        BoundFunction innermost = this;
        while (innermost.Target is BoundFunction next)
        {
            Agent.Current.Tick();
            innermost = next;
            count += next.BoundArgs.Length;
        }

        all = count == 0 ? [] : new JsValue[count];
        int at = count - args.Length;
        args.CopyTo(all.AsSpan(at));
        for (BoundFunction link = this; ; link = (BoundFunction)link.Target)
        {
            at -= link.BoundArgs.Length;
            link.BoundArgs.CopyTo(all, at);
            if (ReferenceEquals(newTarget, link))
            {
                newTarget = link.Target;
            }

            if (ReferenceEquals(link, innermost))
            {
                break;
            }
        }

        thisValue = innermost.BoundThis;
        return innermost.Target;
    }

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        JsObject? none = null;
        JsObject target = Unwrap(args, out JsValue[] all, out JsValue boundThis, ref none);
        return target.Call(boundThis, all);
    }

    internal override JsValue Construct(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        JsObject? forwarded = newTarget;
        JsObject target = Unwrap(args, out JsValue[] all, out _, ref forwarded);
        return target.Construct(all, forwarded!);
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

    /// <summary>The name a platform error (a <c>DOMException</c>) reports under when its <c>name</c> is an accessor the report cannot read without running script.</summary>
    internal string? KindName;

    /// <summary>True until <c>stack</c> is first read: V8 formats the header ("Name: message") then, so a name or message set after construction shows.</summary>
    internal bool StackPending;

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
        StackPending = false;
        int s = Shape.Lookup("stack", out PropFlags f);
        if (s >= 0 && (f & PropFlags.Accessor) == 0 && Frames is not null)
        {
            Slots[s] = JsValue.FromString(Errors.FormatStack(Errors.Header(this), AllFrames()));
        }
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
