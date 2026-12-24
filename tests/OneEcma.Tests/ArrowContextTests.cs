using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An arrow function reads its creator's <c>this</c>, <c>super</c>, <c>new.target</c> and <c>arguments</c> after the creating call
/// has returned and its frame has been reused, without keeping anything else of that call alive.
/// </summary>
public class ArrowContextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each case builds arrows many times over, so that frames are reused and the functions get compiled, then calls all of them.
    public static TheoryData<string, string> Cases() => new()
    {
        { "function f() { return () => this.v; } var a = [], o = []; for (var i = 0; i < 40; i++) a.push(f.call({ v: i })); a[0]() + a[39]()", "39" },
        { "function F() { return () => new.target === F; } var a = new F(), b = F(); for (var i = 0; i < 40; i++) { new F(); F(); } [a(), b()].join()", "true,false" },
        { "function f(x) { return () => () => arguments[0] + arguments.length; } var a = f(5, 0), b = f(7); for (var i = 0; i < 40; i++) f(i)()(); [a()(), b()()].join()", "7,8" },
        { "function f() { return () => () => eval('this.v'); } var a = f.call({ v: 'a' }); for (var i = 0; i < 40; i++) f.call({ v: i })()(); a()()", "a" },
        { "function f() { return eval('() => this.v'); } var a = f.call({ v: 'e' }); for (var i = 0; i < 40; i++) f.call({ v: i })(); a()", "e" },
        { "function f() { var g = eval('(function () { return 1; }), () => () => this.v'); return g(); } var a = f.call({ v: 'n' }); for (var i = 0; i < 40; i++) f.call({ v: i })(); a()", "n" },
        { "function f() { return (x = this.v) => x; } var a = f.call({ v: 'd' }); for (var i = 0; i < 40; i++) f.call({ v: i })(); a()", "d" },
        { "function f() { return () => class { [this.k]() { return 'key'; } }; } var C = f.call({ k: 'm' })(); new C().m()", "key" },
        { "var o = { __proto__: { h() { return 'h' + this.v; } }, v: 1, m() { return () => super.h(); } }; var a = o.m(); for (var i = 0; i < 40; i++) o.m()(); a()", "h1" },
        // Before and after super() returns: the arrow made first sees the object that a later super() call binds.
        { "class A {} class B extends A { constructor() { const early = () => this; super(); this.early = early; this.late = () => this; } } var t = 0; for (var i = 0; i < 40; i++) { var b = new B(); t += b.early() === b && b.late() === b; } t", "40" },
        { "class A {} class B extends A { constructor() { const early = () => this; try { early(); } catch (e) { var m = e.name; } super(); this.m = m + (early() === this); } } var r; for (var i = 0; i < 40; i++) r = new B().m; r", "ReferenceErrortrue" },
        { "class A { constructor(x) { this.x = x; } } class B extends A { constructor(i) { const init = () => super(i); const get = () => this.x; init(); this.y = get() + this.x; try { init(); } catch (e) { this.again = e.name; } } } var r; for (var i = 0; i < 40; i++) r = new B(i); r.y + r.again", "78ReferenceError" },
        { "class A {} class B extends A { constructor() { var g = eval('() => this'); eval('super()'); this.ok = g() === this; } } var r; for (var i = 0; i < 40; i++) r = new B().ok; r", "true" },
        { "class A {} class B extends A { constructor() { (() => eval('super()'))(); this.ok = (() => this)() instanceof B; } } var r; for (var i = 0; i < 40; i++) r = new B().ok; r", "true" },
        { "class A {} class B extends A { constructor() { const a = () => this; const b = () => super(); b(); return undefined; } } var r; for (var i = 0; i < 40; i++) r = new B() instanceof B; r", "true" },
        { "class A {} class B extends A { x = 3; constructor() { const s = () => super(); s(); this.y = this.x + 1; } } var r; for (var i = 0; i < 40; i++) r = new B().y; r", "4" },
        { "class A { hi() { return 'hi'; } } class B extends A { constructor() { super(); return () => [super.hi(), new.target.name, this.constructor.name]; } } var a = new B(); for (var i = 0; i < 40; i++) new B(); a().join()", "hi,B,B" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ArrowsReadTheirCreatorsBindingsInBothTiersAndInReplay(string source, string expected)
    {
        foreach (int threshold in (int[])[0, 1, 17])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = threshold > 0, CompileThreshold = threshold });
            Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, cancellationToken: Ct)));
        }

        // A traced replay must reach the same result and bill the same: end in an error to have one made.
        var replayed = new ScriptEngine();
        JsException error = Assert.Throws<JsException>(() => replayed.Evaluate(source + "; null.x", cancellationToken: Ct));
        Assert.DoesNotContain("explanation unavailable", error.Report!.ToString(), StringComparison.Ordinal);
    }

    // The object is only passed as an argument no parameter names, so nothing but the call's registers ever holds it.
    [Theory]
    [InlineData("(function () { return () => 1; })(t)")]
    [InlineData("(function () { return () => this; }).call({}, t)")]
    [InlineData("[0].map(function () { return () => this; }.bind({}, t))[0]")]
    [InlineData("new (class { constructor() { this.get = () => this; } })(t).get")]
    [InlineData("new (class extends Object { constructor() { super(); this.get = () => this; } })(t).get")]
    public void AnArrowDoesNotKeepTheFrameItWasMadeInAlive(string make)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { InstallTest262Host = true });
        engine.Evaluate("var arrow, weak, t = { big: 1 }; weak = new WeakRef(t); arrow = " + make + "; t = null;", "a.js", Ct);
        Assert.Equal("true,function", engine.ToDisplayString(engine.Evaluate("$262.gc(); [weak.deref() === undefined, typeof arrow].join()", "b.js", Ct)));
    }
}

/// <summary>Arrow functions of one source start out sharing their property values: a change to one must not show on the others.</summary>
public class ArrowPropertyTests
{
    [Theory]
    [InlineData("Object.defineProperty(a, 'name', { value: 'x' })", "x,f,2")]
    [InlineData("Object.defineProperty(a, 'name', { writable: true }); a.name = 'y'", "y,f,2")]
    [InlineData("Object.defineProperty(a, 'length', { get: () => 9 })", "f,f,9")]
    [InlineData("delete a.name", ",f,2")]
    [InlineData("delete a.name; a.z = 1; Object.defineProperty(a, 'name', { value: 'again' })", "again,f,2")]
    [InlineData("delete a.length; delete a.name; for (let i = 0; i < 9; i++) a['p' + i] = i", ",f,0")]
    public void ChangingOneLeavesTheOthersAlone(string change, string expected)
    {
        var engine = new ScriptEngine();
        string source = "var mk = () => { const f = (x, y) => 0; return f; }; var a = mk(), b = mk(); " + change
            + "; var c = mk(); if (b.name + b.length !== 'f2' || c.name + c.length !== 'f2') throw new Error(b.name + b.length); [a.name, b.name, a.length].join()";
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken)));
    }
}
