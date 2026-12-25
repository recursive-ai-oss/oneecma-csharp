namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A block scope that nothing holds is used again by the next block of its kind. Each script holds one in some way, runs the same
/// block again and then looks. A block has a scope record only where something in it may capture it, hence the closures made on a
/// path that is rarely or never taken.
/// </summary>
public class BlockScopeReuseTests
{
    public static TheoryData<string, string, int> Cases()
    {
        (string Script, string Expected)[] cases =
        [
            // closures: on the block itself, and on one inside it that reads the outer block
            ("function f() { var keep = []; for (var i = 0; i < 20; i++) { const x = i; if (i % 3 === 0) keep.push(() => x); } return keep.map(g => g()).join(); } f()", "0,3,6,9,12,15,18"),
            ("function f() { var keep = []; for (var i = 0; i < 12; i++) { const a = i; if (a < 0) keep.push(() => a); { const b = a * 10; if (i % 5 === 0) keep.push(() => a + b); } } return keep.map(g => g()).join(); } f()", "0,55,110"),
            ("function f() { var keep = []; for (var i = 0; i < 9; i++) { const c = i; class K { static v() { return c; } } if (i % 4 === 0) keep.push(K); } return keep.map(k => k.v()).join(); } f()", "0,4,8"),
            // a mapped arguments object, in and after blocks
            ("function f(p) { var a; for (var i = 0; i < 8; i++) { const x = i; if (i < 0) (() => x); if (i === 3) a = arguments; p = x; } return a[0] + ',' + p; } f(-1) + ';' + f(-1)", "7,7;7,7"),
            // direct eval: a closure it makes, and one that reads without keeping
            ("function f() { var keep, t = 0; for (var i = 0; i < 10; i++) { const x = i; t += eval('x'); if (i === 4) keep = eval('(function () { return x; })'); } return keep() + ',' + t; } f()", "4,45"),
            ("function f() { var keep, t = []; for (var i = 0; i < 6; i++) { { let y = i; if (i === 2) eval('keep = () => y++'); } } t.push(keep(), keep()); return t.join(); } f()", "2,3"),
            // handlers: the catch and finally blocks read the scope of the try after inner blocks were left and reused
            ("function f() { var out = []; for (var i = 0; i < 6; i++) { const x = i; if (i < 0) (() => x); try { { const z = x + 1; if (z < 0) (() => z); } { const z = x + 2; if (z < 0) (() => z); if (i % 2) throw z; } out.push(x); } catch (e) { const w = e * 10; if (w < 0) (() => w); out.push(x + ':' + w); } finally { out.push('f' + x); } } return out.join(); } f()", "0,f0,1:30,f1,2,f2,3:50,f3,4,f4,5:70,f5"),
            // return and break that leave through a finally with blocks of its own
            ("var log = []; function r(i) { const q = i; if (i < 0) (() => q); for (;;) { const x = q; if (i < 0) (() => x); try { const y = x * 2; if (i < 0) (() => y); return x + y; } finally { const w = x + 1; if (i < 0) (() => w); log.push(w); } } } [r(1), r(2), r(3), log].join()", "3,6,9,2,3,4"),
            ("function f() { var out = [], keep; for (var i = 0; i < 6; i++) { a: { const x = i; if (i === 1) keep = () => x; try { const y = x + 100; if (i < 0) (() => y); if (i % 2) break a; out.push(y); } finally { const w = x + 1000; if (i < 0) (() => w); out.push(w, x); } } } return out.join() + ';' + keep(); } f()", "100,1000,0,1001,1,102,1002,2,1003,3,104,1004,4,1005,5;1"),
            // recursion inside the block, so calls of one function use the same free list at once
            ("function d(n) { let s = 0; for (let k = 0; k < 2; k++) { const v = n * 10 + k; if (n < 0) (() => v); if (n > 0) s += d(n - 1); s += v; } return s; } d(3) + ',' + d(3)", "235,235"),
            // suspended generators: two interleaved, with other blocks run between the steps
            ("function h(i) { const t = i; if (i < 0) (() => t); return t; } function* g(n) { { const a = n; if (n < 0) (() => a); yield a; { const b = a + 1; if (n < 0) (() => b); yield b; } h(99); yield a; } { const c = n + 7; if (n < 0) (() => c); h(98); yield c; } } var p = g(10), q = g(20), out = []; for (var i = 0; i < 4; i++) { out.push(p.next().value, h(i), q.next().value); } out.join()", "10,0,20,11,1,21,10,2,20,17,3,27"),
            ("function* g() { for (var i = 0; i < 3; i++) { const x = i; if (i < 0) (() => x); try { { const y = x; if (y < 0) (() => y); } yield x; } finally { const z = x + 50; if (z < 0) (() => z); yield z; } yield x; } } [...g()].join()", "0,50,0,1,51,1,2,52,2"),
            // async functions across await
            ("var out = []; async function f(n) { for (var i = 0; i < 3; i++) { const x = n + i; if (n < 0) (() => x); await 0; { const y = x * 2; if (n < 0) (() => y); await 0; out.push(y); } out.push(x); } } f(10); f(20); out", "20,10,40,20,22,11,42,21,24,12,44,22"),
        ];

        var data = new TheoryData<string, string, int>();
        foreach ((string script, string expected) in cases)
        {
            data.Add(script, expected, 0);
            data.Add(script, expected, 1);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AHeldScopeKeepsItsValues(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        var ct = TestContext.Current.CancellationToken;

        JsValue result = engine.Evaluate(script, cancellationToken: ct);

        // What async functions wrote is read once the jobs have run.
        if (script.EndsWith(" out", StringComparison.Ordinal))
        {
            result = engine.Evaluate("out.join()", cancellationToken: ct);
        }

        Assert.Equal(expected, result.ToString());
    }
}
