using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A pattern applied to an array literal (<c>[a, b] = [b, a]</c>) uses an array the realm keeps and no iterator object while iteration is
/// untouched. Script, the bill and the count of built-in calls must not tell; friendly mode always makes both objects.
/// </summary>
public sealed class LiteralDestructuringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string AIP = "var AIP = Object.getPrototypeOf([][Symbol.iterator]()); var log = [];";

    private static readonly (string Source, string Expected)[] Scripts =
    [
        ("var a = 1, b = 2; for (var i = 0; i < 9; i++) [a, b] = [b, a]; a + ',' + b", "2,1"),
        ("var e = [5, 6]; var i = 0, t = 1; [e[i], e[t]] = [e[t], e[i]]; e.join()", "6,5"),
        ("let [a, b, c] = [1, 2]; const [d] = [3, 4]; var [, f = 'f', ...g] = [1, void 0, 3, 4]; [a, b, c, d, f, g.join('+')].join()", "1,2,,3,f,3+4"),
        ("var r = []; for (var i = 0; i < 3; i++) { var [x, ...y] = [i, i, i]; r.push(x, y.join('')); y.push(9); } r.join()", "0,00,1,11,2,22"),
        // A pattern inside a pattern, and one run by a setter while the outer one is open.
        ("var a, b, c, d; var o = { set v(x) { [c, d] = [x, x + 1]; } }; [o.v, [a, b]] = [10, [20, 30]]; [a, b, c, d].join()", "20,30,10,11"),
        ("function f(n) { var x, y; [x, y = n ? f(n - 1) : 'end'] = [n]; return x + ' ' + y; } f(3)", "3 2 1 0 end"),
        ("var x, y; try { [x, y.z] = [1, 2]; } catch (e) {} var [p, q] = [3, 4]; [x, p, q].join()", "1,3,4"),
        ("try { var [[a]] = [5]; } catch (e) { e.message }", "number 5 is not iterable (cannot read property Symbol(Symbol.iterator))"),
        ("try { let [a, b = c, c] = [1]; } catch (e) { e.message }", "Cannot access 'c' before initialization"),
        // A generator suspended inside the pattern while another pattern runs, resumed and returned.
        ("function* g() { var a, b; [a = yield 'y', b] = [void 0, 'b']; yield a + b; } var i = g(); i.next(); var [p, q] = [1, 2]; [i.next('A').value, p, q].join()", "Ab,1,2"),
        ("function* g() { var a, b; [a = yield, b] = [void 0, 1]; } var i = g(); i.next(); var [p, q] = [1, 2]; [i.return('r').value, p, q].join()", "r,1,2"),
        // Everything a script can change to see the iteration.
        (AIP + "AIP.return = function () { log.push('return', this.next().value, this.next().done); return {}; }; var [a] = [1, 2]; var [b] = [3, 4]; [a, b, log.join()].join()", "1,3,return,2,true,return,4,true"),
        (AIP + "var kept; var o = { set v(x) { AIP.return = function () { kept = this; return {}; }; } }; [o.v] = [1, 2]; delete AIP.return; var [z] = [7]; [kept.next().value, z].join()", "2,7"),
        (AIP + "var kept; Object.defineProperty(AIP, 'return', { configurable: true, get() { kept = this; } }); var [a] = [1, 2]; delete AIP.return; var [z, w] = [7, 8]; [a, kept.next().value, z, w].join()", "1,2,7,8"),
        (AIP + "Object.prototype.return = function () { log.push('r'); return {}; }; var [a] = [1]; var [b, c] = [1]; log.join()", "r"),
        (AIP + "Object.setPrototypeOf(AIP, new Proxy({}, { get(t, k) { log.push(String(k)); } })); var [a] = [1]; log.join()", "return"),
        (AIP + "var next = AIP.next; AIP.next = function () { log.push('n'); return next.call(this); }; var [a, b] = [1, 2]; [a, b, log.join('')].join()", "1,2,nn"),
        (AIP + "var o = { set v(x) { AIP.next = function () { throw new Error('too late'); }; } }; var b; [o.v, b] = [1, 2]; b", "2"),
        ("var kept, it = Array.prototype[Symbol.iterator]; Array.prototype[Symbol.iterator] = function () { kept = this; return it.call(this); }; var [a] = [1]; var first = kept; var [b] = [2]; [first.join(), kept.join(), first === kept].join()", "1,2,false"),
        ("var [a] = [1]; Object.defineProperty(Array.prototype, Symbol.iterator, { get() { return function () { return { next() { return { done: false, value: 'mine' }; } }; }; } }); var [b] = [1]; a + b", "1mine"),
        // An iterator kept by return, handed back for a later literal, is never taken for the realm's own.
        (
            """
            var kept, out = [];
            var AIP = Object.getPrototypeOf([][Symbol.iterator]()), values = Array.prototype[Symbol.iterator];
            AIP.return = function () { kept = this; return {}; };
            (function () { let [a] = [1, 2]; out.push(a); })();
            delete AIP.return;
            Array.prototype[Symbol.iterator] = function () { return kept; };
            (function () { let [b] = [3]; out.push(b); })();
            Array.prototype[Symbol.iterator] = values;
            var seen = [];
            var o = { set v(x) { seen.push(JSON.stringify(kept.next())); } };
            (function () { [o.v, o.w] = [10, 20]; })();
            out.push(seen.join(), o.w);
            out.join('|')
            """, "1|2|{\"done\":true}|20"),
        // The same through a getter for return, with a next of its own.
        (
            """
            var kept, out = [];
            var AIP = Object.getPrototypeOf([][Symbol.iterator]()), values = Array.prototype[Symbol.iterator];
            Object.defineProperty(AIP, 'return', { configurable: true, get() { kept = this; return undefined; } });
            (function () { let [a] = [1, 2]; out.push(a); })();
            delete AIP.return;
            kept.next = function () { return { done: false, value: 'other' }; };
            Array.prototype[Symbol.iterator] = function () { return kept; };
            (function () { let [b] = [3]; out.push(b); })();
            Array.prototype[Symbol.iterator] = values;
            (function () { let [y, z] = [10, 20]; out.push(y, z); })();
            out.join('|')
            """, "1|other|10|20"),
        // The same after a target that throws.
        (
            """
            var kept, out = [];
            var AIP = Object.getPrototypeOf([][Symbol.iterator]()), values = Array.prototype[Symbol.iterator];
            AIP.return = function () { kept = this; return {}; };
            var o = { set v(x) { throw new Error('t'); } };
            try { (function () { [o.v, o.w] = [1, 2]; })(); } catch (e) { out.push(e.message); }
            delete AIP.return;
            Array.prototype[Symbol.iterator] = function () { return kept; };
            (function () { let [b] = [3]; out.push(b); })();
            Array.prototype[Symbol.iterator] = values;
            kept.next = function () { return { done: false, value: 'other' }; };
            (function () { let [y, z] = [10, 20]; out.push(y, z); })();
            out.join('|')
            """, "t|2|10|20"),
    ];

    public static TheoryData<int> Indexes()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Scripts.Length; i++)
        {
            data.Add(i);
        }

        return data;
    }

    private static (string Value, long Billed, long Calls) Run(string source, ExecutionMode mode, bool compile)
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileHotCode = compile, CompileThreshold = compile ? 1 : 0 });
        string value = e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
        return (value, e.AgentInternal.Allocated, e.AgentInternal.NativeCalls);
    }

    [Theory]
    [MemberData(nameof(Indexes))]
    public void NoWayOfRunningTells(int index)
    {
        (string source, string expected) = Scripts[index];
        var friendly = Run(source, ExecutionMode.Friendly, compile: false);
        Assert.Equal(expected, friendly.Value);
        var fast = Run(source, ExecutionMode.Fast, compile: false);
        Assert.Equal(friendly.Value, fast.Value);
        Assert.Equal(friendly.Calls, fast.Calls);
        Assert.Equal(friendly.Billed, fast.Billed);
        Assert.Equal(fast, Run(source, ExecutionMode.Fast, compile: true));
    }

    [Theory]
    [InlineData(2_000_000)]
    [InlineData(2_000_040)]
    [InlineData(2_000_100)]
    public void TheAllocationLimitIsReachedAtTheSamePlace(long bytes)
    {
        const string Source = "var a = 1, b = 2; for (var i = 0; ; i++) [a, b] = [b, a];";
        static string Stop(ExecutionMode mode, long bytes)
        {
            var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode, ExplainErrors = false, Limits = new EngineLimits { MaxAllocatedBytes = bytes } });
            var x = Assert.Throws<JsLimitException>(() => e.Evaluate(Source, "t.js", Ct));
            return x.Report!.ToString()!;
        }

        Assert.Equal(Stop(ExecutionMode.Friendly, bytes), Stop(ExecutionMode.Fast, bytes));
    }
}
