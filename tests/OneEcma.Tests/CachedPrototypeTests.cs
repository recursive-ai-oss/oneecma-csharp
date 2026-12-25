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
}
