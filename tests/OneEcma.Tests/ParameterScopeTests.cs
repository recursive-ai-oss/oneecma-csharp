namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function with default values keeps its parameters and body bindings in its frame when nothing can capture them. Both execution modes
/// must answer alike; friendly mode always makes the two environments.
/// </summary>
public class ParameterScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source, ExecutionMode mode)
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    [Theory]
    [InlineData("function f(a, b = a + 1) { return a + ',' + b; } [f(1), f(1, 5), f(2)].join(';')", "1,2;1,5;2,3")]
    [InlineData("var x = 'outer'; function f(a = x) { var x = 'inner'; return a + ',' + x; } f()", "outer,inner")]
    [InlineData("function f(a, b = 0) { var a; var first = a; a = 'body'; return [first, a, b].join(); } f('arg'); f('again')", "again,body,0")]
    [InlineData("function f(a = 1) { let c; var v; var was = [c, v]; c = v = a; return was.join('|') + c + v; } f(2); f(3)", "|33")]
    [InlineData("function f(a = b, b = 1) { return b; } f(0); try { f() } catch (e) { e.name + ': ' + e.message }", "ReferenceError: Cannot access 'b' before initialization")]
    [InlineData("function f(a = a) {} f(1); f(2); try { f() } catch (e) { e.message }", "Cannot access 'a' before initialization")]
    [InlineData("function f(a = (b = 2), b) {} try { f() } catch (e) { e.message }", "Cannot access 'b' before initialization")]
    [InlineData("function f(a = 1) { try { c; } catch (e) { return e.message + a; } let c; } f()", "Cannot access 'c' before initialization1")]
    [InlineData("function f({ k } = { k: 'd' }, [m, n = k] = ['m']) { return k + m + n; } [f(), f({ k: 'K' }, [1, 2])].join()", "dmd,K12")]
    [InlineData("function f(a, ...r) { var [p = a] = r; return p; } function g(a = 0, [b] = [a]) { return b; } f(1) + f(1, 2) + g(7)", "10")]
    [InlineData("function f(a = 1) { var arguments; return typeof arguments + arguments.length; } f() + f(2, 3)", "object0object2")]
    [InlineData("function f(a = arguments.length) { a += arguments.length; return a; } [f(), f(5, 6)].join()", "0,7")]
    [InlineData("function f(n, d = n) { if (n) f(n - 1); return d; } f(3)", "3")]
    [InlineData("function* g(a = 1) { let t = a; yield t; t++; yield t + a; } [...g(), ...g(5)].join()", "1,3,5,11")]
    [InlineData("class C { m(a = this.v) { return a; } constructor() { this.v = 'v'; } } new C().m()", "v")]
    [InlineData("function f(a = () => b, b = 2) { return a(); } f()", "2")]
    [InlineData("var x = 'o'; function f(a = () => x) { var x = 'i'; return a() + x; } f()", "oi")]
    [InlineData("function f(a = eval('var z = 3; z')) { return a; } f()", "3")]
    [InlineData("function f() { try { throw {}; } catch ({ p = q, q = 1 }) { return p; } } try { String(f()) } catch (e) { e.message }", "Cannot access 'q' before initialization")]
    [InlineData("var r = []; for (var i = 0; i < 3; i++) { try { try { throw i ? {} : { p: 0 }; } catch ({ p = q, q = 1 }) { r.push(p, q); } } catch (e) { r.push(e.name); } } r.join()", "0,1,ReferenceError,ReferenceError")]
    [InlineData("try { throw {}; } catch ({ p = () => q, q = 'late' }) { p() }", "late")]
    [InlineData("function f() { try { throw {}; } catch ({ p = q, q = 1 }) { return eval('p'); } } try { f() } catch (e) { e.message }", "Cannot access 'q' before initialization")]
    [InlineData("function f() { try { throw { p: 1 }; } catch ({ p }) { eval('var p = 2'); return p; } } f()", "2")]
    public void BothModesAgree(string source, string expected)
    {
        Assert.Equal(expected, Eval(source, ExecutionMode.Fast));
        Assert.Equal(expected, Eval(source, ExecutionMode.Friendly));
    }

    // The bill must not depend on where the bindings live: an explanation replays in friendly mode under the same limit.
    [Theory]
    [InlineData("function f(a = 1) { var v = a; return v; } for (var i = 0; i < 100000; i++) f();")]
    [InlineData("function* f(a = 1, b = a) { var v = b; yield v; } for (var i = 0; i < 100000; i++) f().next();")]
    [InlineData("async function f(a = 1) { var v = a; await v; } for (var i = 0; i < 100000; i++) f();")]
    public void BothModesStopAtTheSamePlace(string source)
    {
        static string Stop(string source, ExecutionMode mode)
        {
            var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode, ExplainErrors = false, Limits = new EngineLimits { MaxAllocatedBytes = 3_000_000 } });
            var thrown = Record.Exception(() => e.Evaluate(source + " 'done'", "t.js", Ct));
            return thrown is null ? "done, i = " + e.Evaluate("i", "i.js", Ct) : thrown.Message;
        }

        Assert.Equal(Stop(source, ExecutionMode.Friendly), Stop(source, ExecutionMode.Fast));
    }
}
