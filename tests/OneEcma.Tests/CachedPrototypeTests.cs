using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// What a property site remembers about prototypes: it answers as a full lookup would, and it does not keep a prototype, and with it
/// what the prototype's methods close over, alive once the program has dropped it.
/// </summary>
[Collection(nameof(ManagedMemorySensitive))]
public sealed class CachedPrototypeTests
{
    // Each call makes its own classes, so each call meets the shared sites of use() with new shapes and new prototypes.
    private const string Classes = """
        function use(o) { o.near(); o.far(); o.missing; o.both = 1; o.added = 2; o.viaSetter = 3; return o.near() + o.far() + o.got; }
        function make() {
            var data = { n: 1 };
            class A { far() { return data.n; } set viaSetter(v) { this.seen = v; } get got() { return data.n; } }
            class B extends A { constructor() { super(); this.both = 0; } near() { return data.n; } }
            for (var i = 0; i < 4; i++) use(new B());
            return data;
        }
        """;

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 1)]
    public void ADroppedPrototypeIsNotKept(ExecutionMode mode, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter });
        engine.Evaluate(Classes, cancellationToken: TestContext.Current.CancellationToken);
        WeakReference first = Make(engine);

        // Fewer than the four walks and four other shapes a site remembers, so that nothing has pushed the first call out.
        Make(engine);
        Make(engine);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(first.IsAlive);
    }

    // The same with the optimizing tier on: what only records what sites met, and what has made optimized methods from it.
    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(2)]
    public void TheOptimizingTierDoesNotKeepADroppedPrototype(int optimizeAfter)
    {
        Jit.Opt.OptSettings.ForThisThread = new Jit.Opt.OptSettings { LoopsOnly = false, Threshold = optimizeAfter, Backend = new Jit.Opt.Backend { Background = false } };
        try
        {
            ADroppedPrototypeIsNotKept(ExecutionMode.Fast, 1);
        }
        finally
        {
            Jit.Opt.OptSettings.ForThisThread = null;
        }
    }

    // A function of the page, optimized on what it met in a frame: the frame's prototypes and built-ins are in its guards. Releasing
    // the frame lets go of them, and the function is optimized again for whoever calls it next.
    [Fact]
    public void ReleasingARealmLetsGoOfWhatOptimizedCodeGuardedOn()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var log = new List<string>();
        var settings = new Jit.Opt.OptSettings { LoopsOnly = false, Threshold = 20, KnownThreshold = 5, Backend = new Jit.Opt.Backend { Background = false }, Log = log };
        Jit.Opt.OptSettings.ForThisThread = settings;
        ScriptEngine engine;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1 });
        }
        finally
        {
            Jit.Opt.OptSettings.ForThisThread = null;
        }

        JsValue use = engine.Evaluate("function use(o) { o.list.push(1); return o.far() + o.list.length + (Array.isArray(o.list) ? 1 : 0); } use", cancellationToken: ct);
        FunctionCode code = ((ScriptFunction)use.Ref!).Code;
        WeakReference[] frame = UseInAFrame(engine, use);
        Assert.Contains(log, l => l.StartsWith("made use", StringComparison.Ordinal));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(frame, w => Assert.False(w.IsAlive));

        log.Clear();
        JsValue result = engine.Evaluate(
            "var own = { list: [], far() { return 2; } }, last; for (var i = 0; i < 100; i++) { own.list.length = 0; last = use(own); } last", cancellationToken: ct);
        Assert.Equal(4, result.AsNumber);
        Assert.Contains(log, l => l.StartsWith("made use", StringComparison.Ordinal));
        Assert.IsType<Jit.Opt.OptData>(code.Free!.Target);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] UseInAFrame(ScriptEngine engine, JsValue use)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("""
            var data = { n: 1 };
            class A { far() { return data.n; } }
            var o = new A(); o.list = [];
            """, "frame.js", ct);
        WeakReference[] made = [new(frame.Get(frame.Global, "data").AsObject), new(frame.Global)];
        engine.SetProperty(engine.Global, "theirs", frame.Get(frame.Global, "o"));
        engine.Evaluate("for (var i = 0; i < 100; i++) use(theirs); theirs = undefined;", cancellationToken: ct);
        Assert.IsType<Jit.Opt.OptData>(((ScriptFunction)use.Ref!).Code.Free!.Target);
        engine.ReleaseRealm(frame);
        return made;
    }

    // A call site's record of its callee: a function the host or the engine makes anew, such as the one that resolves a promise,
    // holds what it was made for.
    [Fact]
    public void TheOptimizingTierDoesNotKeepADroppedCallee()
    {
        Jit.Opt.OptSettings.ForThisThread = new Jit.Opt.OptSettings { LoopsOnly = false, Threshold = int.MaxValue, RecordAfter = 0 };
        try
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = int.MaxValue });
            engine.Evaluate("""
                function use(f, v) { f(v); f.call(null, v); f.bind(null)(v); }
                function make() { var data = {}; new Promise(function (resolve) { use(resolve, data); }); return data; }
                """, cancellationToken: TestContext.Current.CancellationToken);
            WeakReference first = Make(engine);
            Make(engine);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(first.IsAlive);
        }
        finally
        {
            Jit.Opt.OptSettings.ForThisThread = null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Make(ScriptEngine engine) => new(engine.Evaluate("make()", cancellationToken: TestContext.Current.CancellationToken).AsObject);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RememberedWalksFollowChangesToThePrototypes(int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = ExecutionMode.Fast, CompileThreshold = compileAfter });
        JsValue result = engine.Evaluate("""
            var log = [];
            function read(o) { return o.p; }
            function write(o, v) { o.q = v; return o; }
            function thrice(o) { read(o); read(o); log.push(read(o)); }
            var top = { p: 'top' }, mid = Object.create(top), a = Object.create(mid), b = Object.create(mid), one = Object.create({ p: 'one' });
            thrice(a); thrice(one); thrice(b); thrice(a); thrice(one);
            top.p = 'changed'; thrice(a);
            mid.p = 'mid'; thrice(a); thrice(b);
            delete mid.p; thrice(a);
            Object.setPrototypeOf(mid, { p: 'other' }); thrice(a); thrice(b);
            Object.defineProperty(Object.getPrototypeOf(mid), 'p', { get() { return 'getter'; }, configurable: true }); thrice(a);
            var proto = {}, make = () => Object.create(proto);
            for (var i = 0; i < 4; i++) write(make(), i);
            log.push(Object.keys(write(make(), 9)).join(), write(make(), 8).q);
            Object.defineProperty(proto, 'q', { set(v) { this.r = v * 2; }, configurable: true });
            log.push(write(make(), 7).r);
            for (var i = 0; i < 4; i++) write(make(), i);
            log.push(write(make(), 6).r);
            Object.defineProperty(proto, 'q', { value: 0, writable: false });
            log.push(write(make(), 5).q);
            log.join()
            """, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("top,one,top,top,one,changed,mid,mid,changed,other,other,getter,q,8,14,12,0", result.AsString);
    }

    // A site that adds a property through a remembered walk finds the next shape by its number, both where it is the shape's first
    // successor and where an earlier object led elsewhere first.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARememberedAddTakesTheRecordedStepAmongSeveral(int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = ExecutionMode.Fast, CompileThreshold = compileAfter });
        JsValue result = engine.Evaluate("""
            function add(o) { o.added = 1; return Object.keys(o).join() + ':' + Object.getOwnPropertyDescriptor(o, 'added').writable; }
            class First {}
            class Later {}
            class Flags {}
            var other = new Later(); other.other = 0;
            var fixedOne = Object.defineProperty(new Flags(), 'added', { value: 0 });
            var log = [];
            for (var i = 0; i < 6; i++) log.push(add(new First()), add(new Later()), add(new Flags()));
            log.push(Object.keys(other).join(), fixedOne.added);
            [...new Set(log)].join(' ')
            """, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("added:true other 0", result.AsString);
    }

    [Fact]
    public void ASuccessorIsFoundByItsNumber()
    {
        Shape root = Shape.RootFor(null);
        Shape first = root.Add("a", PropFlags.Default);
        Shape sameKey = root.Add("a", PropFlags.Enumerable);
        Shape otherKey = root.Add("b", PropFlags.Default);
        Assert.Same(first, root.Added("a", first.Id));
        Assert.Same(sameKey, root.Added("a", sameKey.Id));
        Assert.Same(otherKey, root.Added("b", otherKey.Id));
        Assert.Null(root.Added("b", long.MaxValue));
    }
}
