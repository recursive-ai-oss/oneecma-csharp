using System.Runtime.CompilerServices;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>A realm (ECMA-262 9.3): the intrinsics, the global object and the global lexical declarations.</summary>
internal sealed partial class Realm
{
    // Weak by site: a site belongs to its code, so the template object goes when the code does (an unloaded module, an old eval).
    private ConditionalWeakTable<TemplateSite, JsArray>? _templates;

    /// <summary>The buffers made in this realm since its host asked for them to be counted, or null. Weak: it keeps none alive.</summary>
    internal ConditionalWeakTable<JsArrayBuffer, object?>? TrackedBuffers;
    private Dictionary<string, Cell>? _globalLexicals;
    private Dictionary<string, ModuleRecord>? _modules;
    private WeakMapRegistry? _weakMaps;
    private bool _main;
    private IntrinsicTable? _intrinsics;
    private ErrorPrototypeTable? _errorPrototypes;

    /// <summary>Which areas of built-ins have been created (a bit per <see cref="Area"/>; set when creation starts, so a nested request returns at once).</summary>
    private uint _areas;

    /// <summary>
    /// The <c>WeakMap</c>s made by this realm's constructor, for <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/>; null for the main realm,
    /// which is never released, so that its maps cost nothing more, and once this realm is released, so that maps made from then
    /// on work like those of a live realm.
    /// </summary>
    internal WeakMapRegistry? WeakMaps => _main || IsReleased ? null : _weakMaps ??= new();

    /// <summary>Moves the entries of the maps made so far from their keys into them.</summary>
    internal void ReleaseWeakMaps() => _weakMaps?.Release();

    private JsValue[]?[]? _originals;

    /// <summary>Called by the area that made <paramref name="prototype"/>, once it has defined the members.</summary>
    internal void KeepOriginals(JsObject prototype, OriginalMembers members)
    {
        if (!MethodTable.TryKeep(prototype, members))
        {
            NoteOriginals(prototype, members);
        }
    }

    internal void NoteOriginals(JsObject prototype, OriginalMembers members)
        => (_originals ??= new JsValue[OriginalMembers.Count][])[members.Index] = members.Read(prototype);

    /// <summary>The members as <paramref name="prototype"/>, this realm's, was made with them. Runs no script.</summary>
    internal JsValue[] Originals(JsObject prototype, OriginalMembers members) => _originals?[members.Index] ?? members.Read(prototype);

    internal Dictionary<string, Cell> GlobalLexicals => _globalLexicals ??= new(StringComparer.Ordinal);

    /// <summary>True when any global lexical declaration exists (lets the common global read skip the dictionary).</summary>
    internal int GlobalLexicalCount => _globalLexicals?.Count ?? 0;

    internal bool HasGlobalLexicals => _globalLexicals is { Count: > 0 };

    /// <summary>The intrinsic objects by their spec names (<c>%Array.prototype%</c>); a name whose area is not created yet creates it.</summary>
    internal IntrinsicTable Intrinsics => _intrinsics ??= new IntrinsicTable(this);

    internal ErrorPrototypeTable ErrorPrototypes => _errorPrototypes ??= new ErrorPrototypeTable(this);

    internal Dictionary<string, ModuleRecord> Modules => _modules ??= new(StringComparer.Ordinal);

    internal bool HasModule(string id) => _modules?.ContainsKey(id) ?? false;

    // The modules that did not parse: the text each was made from, and the error every import of that text is given.
    internal Dictionary<string, (string Text, JsValue Error)>? BrokenModules { get; set; }

    // The named intrinsics. Those of an area that is not created yet read through the area gate; ObjectPrototype, FunctionPrototype and
    // Global exist from the start and fill themselves in on first use (see ShellContents and GlobalContents).
    private JsObject? _arrayPrototype;
    private JsObject? _stringPrototype;
    private JsObject? _numberPrototype;
    private JsObject? _booleanPrototype;
    private JsObject? _symbolPrototype;
    private JsObject? _bigIntPrototype;
    private JsObject? _errorPrototype;
    private JsObject? _iteratorPrototype;
    private JsObject? _arrayIteratorPrototype;
    private JsObject? _generatorPrototype;
    private JsObject? _generatorFunctionPrototype;
    private JsObject? _asyncFunctionPrototype;
    private JsObject? _asyncGeneratorPrototype;
    private JsObject? _asyncGeneratorFunctionPrototype;
    private JsObject? _asyncIteratorPrototype;
    private JsObject? _asyncFromSyncIteratorPrototype;
    private JsObject? _promisePrototype;
    private JsObject? _promiseConstructor;
    private JsObject? _throwTypeError;
    private JsObject? _evalFunction;
    private JsValue _arrayProtoValues;
    private Shape? _iterResultShape;

    internal JsObject ObjectPrototype = null!;
    internal JsObject FunctionPrototype = null!;
    internal JsObject Global = null!;

    internal JsObject ArrayPrototype { get => _arrayPrototype ?? Need(Area.Array, ref _arrayPrototype); set => _arrayPrototype = value; }
    internal JsObject StringPrototype { get => _stringPrototype ?? Need(Area.String, ref _stringPrototype); set => _stringPrototype = value; }
    internal JsObject NumberPrototype { get => _numberPrototype ?? Need(Area.Number, ref _numberPrototype); set => _numberPrototype = value; }
    internal JsObject BooleanPrototype { get => _booleanPrototype ?? Need(Area.Boolean, ref _booleanPrototype); set => _booleanPrototype = value; }
    internal JsObject SymbolPrototype { get => _symbolPrototype ?? Need(Area.Symbol, ref _symbolPrototype); set => _symbolPrototype = value; }
    internal JsObject BigIntPrototype { get => _bigIntPrototype ?? Need(Area.BigInt, ref _bigIntPrototype); set => _bigIntPrototype = value; }
    internal JsObject ErrorPrototype { get => _errorPrototype ?? Need(Area.Errors, ref _errorPrototype); set => _errorPrototype = value; }
    internal JsObject IteratorPrototype { get => _iteratorPrototype ?? Need(Area.Iterators, ref _iteratorPrototype); set => _iteratorPrototype = value; }
    internal JsObject ArrayIteratorPrototype { get => _arrayIteratorPrototype ?? Need(Area.Iterators, ref _arrayIteratorPrototype); set => _arrayIteratorPrototype = value; }
    internal JsObject AsyncIteratorPrototype { get => _asyncIteratorPrototype ?? Need(Area.Iterators, ref _asyncIteratorPrototype); set => _asyncIteratorPrototype = value; }
    internal JsObject GeneratorPrototype { get => _generatorPrototype ?? Need(Area.Generators, ref _generatorPrototype); set => _generatorPrototype = value; }
    internal JsObject GeneratorFunctionPrototype { get => _generatorFunctionPrototype ?? Need(Area.Generators, ref _generatorFunctionPrototype); set => _generatorFunctionPrototype = value; }
    internal JsObject AsyncFunctionPrototype { get => _asyncFunctionPrototype ?? Need(Area.Generators, ref _asyncFunctionPrototype); set => _asyncFunctionPrototype = value; }
    internal JsObject AsyncGeneratorPrototype { get => _asyncGeneratorPrototype ?? Need(Area.Generators, ref _asyncGeneratorPrototype); set => _asyncGeneratorPrototype = value; }
    internal JsObject AsyncGeneratorFunctionPrototype { get => _asyncGeneratorFunctionPrototype ?? Need(Area.Generators, ref _asyncGeneratorFunctionPrototype); set => _asyncGeneratorFunctionPrototype = value; }
    internal JsObject AsyncFromSyncIteratorPrototype { get => _asyncFromSyncIteratorPrototype ?? Need(Area.Generators, ref _asyncFromSyncIteratorPrototype); set => _asyncFromSyncIteratorPrototype = value; }
    internal JsObject PromisePrototype { get => _promisePrototype ?? Need(Area.Promise, ref _promisePrototype); set => _promisePrototype = value; }
    /// <summary>The body of this realm's own <c>Promise.prototype.then</c>, to tell it from any other function.</summary>
    internal NativeFn? PromiseThen;

    internal JsObject PromiseConstructor { get => _promiseConstructor ?? Need(Area.Promise, ref _promiseConstructor); set => _promiseConstructor = value; }
    internal JsObject ThrowTypeError { get => _throwTypeError ?? Need(Area.Function, ref _throwTypeError); set => _throwTypeError = value; }
    internal JsObject EvalFunction { get => _evalFunction ?? Need(Area.Globals, ref _evalFunction); set => _evalFunction = value; }

    internal JsValue ArrayProtoValues
    {
        get
        {
            if (_arrayProtoValues.Ref is null)
            {
                EnsureArea(Area.Array);
            }

            return _arrayProtoValues;
        }
        set => _arrayProtoValues = value;
    }

    /// <summary>The shape of <c>{ value, done }</c> iterator results, created on first use.</summary>
    private Shape? _stringWrapperShape;

    /// <summary>Properties of primitives' prototypes recently read by a computed name; made at the first such read.</summary>
    internal PrimitiveRead[]? PrimitiveReads;

    /// <summary>The layout every wrapper object of a string primitive starts with.</summary>
    internal Shape StringWrapperShape => _stringWrapperShape ??= JsStringObject.LengthShape(StringPrototype);

    internal Shape IterResultShape => _iterResultShape ??= Shape.RootFor(ObjectPrototype).Add("value", PropFlags.Default).Add("done", PropFlags.Default);

    /// <summary>The array prototype when it exists already (a host-defined realm makes it before the global object), without creating the Array area.</summary>
    internal JsObject? ArrayPrototypeIfMade => _arrayPrototype;

    private JsObject Need(Area area, ref JsObject? field)
    {
        EnsureArea(area);
        return field ?? throw new InvalidOperationException("The built-ins of area " + area + " did not create the requested intrinsic.");
    }
    /// <summary>The host-side view of this realm (created on first use for realms made by script).</summary>
    internal JsRealm? HostRealm;

    /// <summary>Set by <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/>.</summary>
    internal bool IsReleased;

    /// <summary>Set with <see cref="IsReleased"/> when the host asked for this realm's promise jobs to go on (<see cref="ReleasedRealmJobs.RunPromiseJobs"/>).</summary>
    internal bool KeepsPromiseJobs;

    /// <summary>Whether a job that calls a function of this realm is dropped; a clean-up job of a released realm always is.</summary>
    internal bool DropsJob(bool cleanup) => IsReleased && (cleanup || !KeepsPromiseJobs);

    private JsObject? _globalThis;

    /// <summary>The realm's [[GlobalThisValue]] (9.3): the global object unless the host installed a WindowProxy-like stand-in.</summary>
    internal JsObject GlobalThis
    {
        get => _globalThis ?? Global;
        set => _globalThis = value;
    }

    internal Realm(Agent agent)
    {
        Agent = agent;
    }

    internal Agent Agent { get; }

    /// <summary>The shape of a new function object: length, name and (variant 1 or 2) prototype, cached on the prototype, so that the cache goes when the prototype does.</summary>
    internal static Shape FunctionShape(JsObject proto, int variant)
    {
        Shape?[] variants = proto.FunctionShapes;
        if (variants[variant] is { } cached)
        {
            return cached;
        }

        Shape s = Shape.RootFor(proto).Add("length", PropFlags.Configurable).Add("name", PropFlags.Configurable);
        if (variant == 1)
        {
            s = s.Add("prototype", PropFlags.Writable);
        }
        else if (variant == 2)
        {
            s = s.Add("prototype", PropFlags.None);
        }
        else if (variant == 3)
        {
            // A function whose prototype object is not created yet: the slot is marked as an accessor so that no cached or direct slot
            // read ever treats it as a data property, and the function replaces this shape with variant 1 when the property is first used.
            s = s.Add("prototype", PropFlags.Writable | PropFlags.Accessor);
        }

        variants[variant] = s;
        return s;
    }

    internal JsArray GetTemplateObject(TemplateSite t)
    {
        if (_templates is not null && _templates.TryGetValue(t, out JsArray? a))
        {
            return a;
        }

        var cooked = new JsArray(ArrayPrototype);
        var raw = new JsArray(ArrayPrototype);
        for (int i = 0; i < t.Raw.Count; i++)
        {
            cooked.Push(t.Cooked[i] is null ? default : JsValue.FromString(t.Cooked[i]!));
            raw.Push(JsValue.FromString(t.Raw[i]));
        }

        FreezeArray(raw);
        cooked.DefineDirect("raw", JsValue.FromObject(raw), PropFlags.None);
        FreezeArray(cooked);
        (_templates ??= new()).Add(t, cooked);
        return cooked;
    }

    internal static void FreezeArray(JsArray a)
    {
        var keys = new List<PropertyKey>();
        a.OwnKeys(keys);
        foreach (PropertyKey k in keys)
        {
            if (a.GetOwnProperty(k, out PropertyDescriptor d))
            {
                var nd = new PropertyDescriptor { HasConfigurable = true, Configurable = false };
                if (!d.IsAccessor)
                {
                    nd.HasWritable = true;
                    nd.Writable = false;
                }

                a.DefineOwnProperty(k, nd);
            }
        }

        a.PreventExtensions();
    }

    // ---- errors -------------------------------------------------------------------------------

    internal JsError NewError(string kind, string? message)
    {
        JsObject proto = ErrorPrototypes.TryGetValue(kind, out JsObject? p) ? p : ErrorPrototype;
        var e = new JsError(proto);
        InitError(e, message);
        return e;
    }

    /// <param name="e">The error object.</param>
    /// <param name="message">The message, or null for none.</param>
    /// <param name="skipUntil">The <c>new.target</c> of the construction: V8 leaves the frames of a subclass constructor out of the trace, so frames up to and including this function's are dropped.</param>
    internal void InitError(JsError e, string? message, JsObject? skipUntil = null)
    {
        if (message is not null)
        {
            e.DefineDirect("message", JsValue.FromString(message), PropFlags.Hidden);
        }

        // V8 captures the frames when the error is created and formats `stack` ("Name: message" then one line per frame) when it is
        // first read, so the text is rendered once now and again on the first read, which sees a name or message set in between.
        e.Frames = Agent.CaptureFrames(10, skipUntil);
        string stackText = Errors.FormatStack(Errors.Header(e), e.Frames);
        // The error object, its captured frames and the stack text (rendered twice, see above).
        Agent.Alloc(256 + (96L * e.Frames.Count) + (4L * stackText.Length));
        e.DefineDirect("stack", JsValue.FromString(stackText), PropFlags.Hidden);
        e.StackPending = true;
        if (Agent.AskingGuard)
        {
            Agent.GuardError = e;
        }
    }

    // ---- helpers for defining built-ins -----------------------------------------------------------

    /// <summary>Estimated bytes of a function object made while a script runs: the object, its two property slots, the delegate and the state it captures.</summary>
    internal const int NativeFunctionBytes = 192;

    /// <summary>A function object whose cost the caller bills itself (the resolving functions of a promise are billed with the reaction that retains them).</summary>
    internal NativeFunction FnUncharged(string name, int length, NativeFn fn) => new(this, name, length, fn);

    private JsValue[]? _anonymousSlots;

    /// <summary>A nameless built-in of one parameter, not charged: all of them start with one array for <c>length</c> and <c>name</c>.</summary>
    internal NativeFunction AnonymousFn(NativeFn fn) => new(this, fn, _anonymousSlots ??= [JsValue.FromNumber(1), JsValue.FromString(string.Empty)]);

    /// <summary>A built-in function created at run time (resolving functions, a revoker, a promise combinator's element function), charged to the allocation budget.</summary>
    internal NativeFunction Fn(string name, int length, NativeFn fn)
    {
        Agent.CurrentOrNull?.Alloc(NativeFunctionBytes);
        return new(this, name, length, fn);
    }

    /// <summary>
    /// Defines a built-in method. While an area is being built the function object is not made: it is created when the key is first found
    /// (see <see cref="MethodTable"/>). A caller that needs the function object itself uses <c>MethodNow</c>.
    /// </summary>
    internal void Method(JsObject target, string name, int length, NativeFn fn, KnownBuiltin known = KnownBuiltin.None)
    {
        if (!MethodTable.TryAdd(this, target, new PropertyKey(name), name, length, fn, PropFlags.Hidden, known))
        {
            MethodNow(target, name, length, fn, known);
        }
    }

    /// <summary>Like <see cref="Method(JsObject, string, int, NativeFn, KnownBuiltin)"/> for a name the area may already have defined: the new code takes the place of the old, and neither function object is created until a script finds it.</summary>
    internal void MethodReplacing(JsObject target, string name, int length, NativeFn fn)
    {
        if (!MethodTable.TryDefineOrReplace(this, target, name, length, fn))
        {
            MethodNow(target, name, length, fn);
        }
    }

    internal NativeFunction MethodNow(JsObject target, string name, int length, NativeFn fn, KnownBuiltin known = KnownBuiltin.None)
    {
        var f = new NativeFunction(this, name, length, fn, known: known);
        target.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden);
        return f;
    }

    internal void Method(JsObject target, JsSymbol sym, string name, int length, NativeFn fn, PropFlags flags = PropFlags.Hidden)
    {
        if (!MethodTable.TryAdd(this, target, new PropertyKey(sym), name, length, fn, flags))
        {
            MethodNow(target, sym, name, length, fn, flags);
        }
    }

    internal NativeFunction MethodNow(JsObject target, JsSymbol sym, string name, int length, NativeFn fn, PropFlags flags = PropFlags.Hidden)
    {
        var f = new NativeFunction(this, name, length, fn);
        target.DefineDirect(new PropertyKey(sym), JsValue.FromObject(f), flags);
        return f;
    }

    internal void Getter(JsObject target, PropertyKey key, string name, NativeFn fn, NativeFn? setter = null)
    {
        var g = new NativeFunction(this, "get " + name, 0, fn);
        NativeFunction? s = setter is null ? null : new NativeFunction(this, "set " + name, 1, setter);
        target.DefineAccessorDirect(key, g, s, PropFlags.Configurable);
    }

    internal static void Value(JsObject target, string name, JsValue v, PropFlags flags = PropFlags.Hidden) => target.DefineDirect(name, v, flags);

    /// <summary>Creates a constructor function with its prototype object and links them.</summary>
    internal NativeFunction Ctor(string name, int length, NativeFn fn, JsObject prototype, JsObject? ctorProto = null, KnownBuiltin known = KnownBuiltin.None)
    {
        var f = new NativeFunction(this, name, length, fn, true, ctorProto, known);
        f.DefineDirect("prototype", JsValue.FromObject(prototype), PropFlags.None);
        prototype.DefineDirect("constructor", JsValue.FromObject(f), PropFlags.Hidden);
        Global.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden);
        Intrinsics["%" + name + "%"] = f;
        return f;
    }

    internal JsObject NewObject() => new(ObjectPrototype);

    /// <summary>CreateRealm (9.3.1) followed by SetDefaultGlobalBindings.</summary>
    internal static Realm Create(Agent agent, Func<Realm, JsObject>? globalFactory = null)
    {
        var r = new Realm(agent);
        Realm saved = agent.Realm;
        r._main = saved is null;
        agent.Realm = r;
        try
        {
            r.Initialize(globalFactory);
        }
        finally
        {
            if (saved is not null)
            {
                agent.Realm = saved;
            }
        }

        return r;
    }

    private void Initialize(Func<Realm, JsObject>? globalFactory)
    {
        var objectContents = new ShellContents(this, Area.Object);
        ObjectPrototype = new ObjectPrototypeObject(objectContents.NewShape(null));
        objectContents.Bind(ObjectPrototype);
        var functionContents = new ShellContents(this, Area.Function);
        FunctionPrototype = new FunctionPrototypeObject(this, functionContents.NewShape(ObjectPrototype));
        functionContents.Bind(FunctionPrototype);
        if (globalFactory is null)
        {
            Global = new GlobalObject(this, ObjectPrototype);
            return;
        }

        // InitializeHostDefinedRealm (9.6): the host makes the global object once the object, function and array prototypes exist and before the
        // other built-ins are installed on it. The array prototype is made now, so the factory can hand it out; the Array area fills it in later.
        var arrayContents = new ShellContents(this, Area.Array);
        var arrayPrototype = new JsArray(arrayContents.NewShape(ObjectPrototype));
        arrayContents.Bind(arrayPrototype);
        _arrayPrototype = arrayPrototype;
        JsObject host = globalFactory(this);
        Global = host;
        GlobalContents.Attach(this, host);
    }
}

internal sealed class ObjectPrototypeObject : JsObject
{
    internal ObjectPrototypeObject(Shape shape)
        : base(shape)
    {
    }

    internal override bool ImmutablePrototype => true;
}

internal sealed class FunctionPrototypeObject : JsFunction
{
    internal FunctionPrototypeObject(Realm realm, Shape shape)
        : base(shape, realm)
    {
    }

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => default;
}

/// <summary>A data property of a primitive's prototype: its name, the shape it was found in (by number, so no prototype is kept alive) and its slot.</summary>
internal readonly record struct PrimitiveRead(string Name, long ShapeId, int Slot)
{
    /// <summary>How many a realm remembers, a power of two.</summary>
    internal const int Count = 32;
}
