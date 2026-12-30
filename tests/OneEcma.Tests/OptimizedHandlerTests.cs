using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A throw under a <c>try</c> in an optimized function leaves for the interpreter's handler. Everything a host can see of the run and
/// of its replay must be as if the function had been interpreted: values, reports, stacks, steps, bytes and the record log.
/// </summary>
public sealed class OptimizedHandlerTests
{
    // Each warms f up without throwing, so that it is optimized before the first throw reaches it.
    public static TheoryData<string> Scripts => new()
    {
        // Thrown by an inlined callee, caught, rethrown as another error, and caught one level further out.
        "function thr(x) { if (x > 30) throw new Error('at ' + x); return x } function f(i) { var a = 'a' + i; try { try { a += thr(i) } finally { a += '.' } } catch (e) { if (i % 2) throw new RangeError(a + e.message); return e.stack + a } return a } var t = []; for (var i = 0; i < 60; i++) { try { t.push(f(i)) } catch (e) { t.push(e.stack) } } t.join()",
        // Thrown by the engine, with scopes entered inside the block and captured by a closure.
        "function f(o, i) { let outer = i + 1; var fs = []; try { let inner = i + 2; fs.push(() => outer + inner); return o.a.b + fs[0]() } catch (e) { let mine = e.message; fs.push(() => mine + outer) } return fs.map(g => g()).join('/') } var t = []; for (var i = 0; i < 60; i++) t.push(f(i < 40 ? { a: { b: i } } : i % 2 ? {} : null, i)); t.join()",
        // Nothing catches it: the report is made from a function that had a handler for something else.
        "function f(o) { var n = 0; try { n = o.items.length } catch (e) { } var total = n - n; for (var i = 0; i < o.items.length; i++) total += o.items[i].price; return total } for (var i = 0; i < 40; i++) f({ items: [{ price: i }] }); f({ lineItems: [] })",
        // Past a finally and out of the script.
        "var log = ''; function thr(x) { if (x > 30) { null.x } return x } function f(i) { try { return thr(i) } finally { log += ';' } } for (var i = 0; i < 60; i++) f(i)",
        // An async function calls it and awaits in its own handler.
        "function thr(x) { if (x % 9 == 8) throw new Error('n' + x); return x } function f(i) { try { return thr(i) } catch (e) { return e.stack } } var out = []; async function main() { for (var i = 0; i < 60; i++) { try { out.push(await f(i)) } catch (e) { out.push(e.message) } } } main(); out",
        // The stack overflows inside the try.
        "function f(n) { try { return f(n + 1) } catch (e) { return n > 0 ? n + e.constructor.name : 'x' } } var t = []; for (var i = 0; i < 12; i++) t.push(f(0)); t.join()",
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public void AHandlerReachedFromOptimizedCodeChangesNothing(string source)
    {
        var limits = new EngineLimits();
        string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
        foreach (int every in (int[])[0, 1, 3, 7])
        {
            Assert.Equal(interpreted, Optimized(source, limits, every, out List<OptData> made));
            Assert.True(made.Any(d => d.CatchPoints.Count > 0) || s_log.Any(line => line.EndsWith("Throw", StringComparison.Ordinal)), "no throw left optimized code: " + string.Join("; ", s_log));
        }
    }

    // Limits met before, inside and after handlers of code that is optimized by then.
    [Fact]
    public void ALimitUnderAHandlerIsMetAtTheSameInstruction()
    {
        const string source = "function thr(x) { if (x % 5 == 4) throw new Error('at ' + x); return x } function f(i) { var s = []; try { s.push(thr(i), { i: i }) } catch (e) { s.push(e.message, { e: e }) } finally { s.push([i]) } return s.length } var t = 0; for (var k = 0; k < 600; k++) t += f(k); t";
        List<EngineLimits> all = [];
        for (long fuel = 500; fuel < 12_000; fuel += 173)
        {
            all.Add(new EngineLimits { Fuel = fuel });
        }

        for (long bytes = 20_000; bytes < 200_000; bytes += 7_919)
        {
            all.Add(new EngineLimits { MaxAllocatedBytes = bytes });
        }

        int limited = 0;
        foreach (EngineLimits limits in all)
        {
            string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
            limited += interpreted.StartsWith("limit", StringComparison.Ordinal) ? 1 : 0;
            Assert.Equal(interpreted, Optimized(source, limits, 0, out _));
        }

        Assert.True(limited > 15, "too few limits met: " + limited);
    }

    private static readonly List<string> s_log = [];

    // An arrow reads its maker's `this`, which may not be there yet: the method needs a catch point at that read, and is still made.
    [Fact]
    public void AnArrowsReadOfThisUnderAHandlerIsCaught()
    {
        const string source = "var out = []; class A {} class B extends A { constructor(early) { var f = () => { try { return typeof this } catch (e) { return e.name } }; if (early) out.push(f()); super(); f(); } } for (var i = 0; i < 60; i++) new B(false); new B(true); out.join()";
        List<string> log = [];
        Assert.Equal(DeoptTests.Run(source, new EngineLimits(), deoptEvery: -1, out _), Optimized(source, new EngineLimits(), 0, out _, log));
        Assert.Contains(log, line => line.StartsWith("made f ", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.Contains("no catch point", StringComparison.Ordinal));
    }

    internal static string Optimized(string source, EngineLimits limits, int failEvery, out List<OptData> made, List<string>? log = null, bool leaves = true)
    {
        var backend = new Recording();
        made = backend.Data;
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Threshold = 8, StressEvery = failEvery, MaxInlineDepth = 3, InlineLeaves = leaves, Backend = backend, Log = log ?? s_log };
        try
        {
            return DeoptTests.Run(source, limits, deoptEvery: 0, out _);
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }
    }

    private sealed class Recording : IBackend
    {
        internal readonly List<OptData> Data = [];
        private readonly Backend _backend = new() { Background = false };

        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits IL.")]
        public Delegate? Compile(Graph graph, OptData data)
        {
            Delegate? method = _backend.Compile(graph, data);
            if (method is not null)
            {
                Data.Add(data);
            }

            return method;
        }
    }
}
