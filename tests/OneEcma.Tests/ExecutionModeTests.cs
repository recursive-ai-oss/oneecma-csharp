using System.Text;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Fast and friendly mode are the same language with the same limits and the same reports: every golden case and a set of scripts
/// that stress the hand-off from the lean run to the explaining replay render byte for byte alike in both modes.
/// </summary>
public sealed class ExecutionModeTests
{
    private static string Golden => Path.Combine(RepoPaths.Root, "testdata", "golden");

    private static readonly RenderOptions Compact = new() { Compact = true };

    public static IEnumerable<TheoryDataRow<string>> GoldenCases()
    {
        foreach (string prefix in new[] { "run-*", "lim-*", "host-*", "ref-*" })
        {
            foreach (string d in Directory.GetDirectories(Golden, prefix).Order(StringComparer.Ordinal))
            {
                yield return new TheoryDataRow<string>(Path.GetFileName(d));
            }
        }
    }

    /// <summary>Everything a user can see of a failure: both text layouts, the JSON report and the stack the script saw.</summary>
    private static string Describe(Diagnostic? report, string? scriptSawStack = null)
    {
        Assert.NotNull(report);
        var sb = new StringBuilder();
        sb.Append(DiagnosticRenderer.Render(report)).Append("\n--compact--\n");
        sb.Append(DiagnosticRenderer.Render(report, Compact)).Append("\n--json--\n");
        sb.Append(DiagnosticJson.Render([report]));
        if (scriptSawStack is not null)
        {
            sb.Append("\n--stack--\n").Append(scriptSawStack);
        }

        return sb.ToString();
    }

    private static ScriptEngine NewEngine(ExecutionMode mode, EngineLimits? limits, List<string> output)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Mode = mode,
            Limits = limits ?? new EngineLimits { Fuel = 200_000_000, MaxAllocatedBytes = 256L << 20 },
            Configure = e =>
            {
                e.DefineGlobalFunction("print", 1, (_, a) =>
                {
                    output.Add(a.Length > 0 ? e.ToDisplayString(a[0]) : string.Empty);
                    return JsValue.Undefined;
                });
                e.DefineGlobalFunction("fetchOrder", 1, (_, a) =>
                {
                    JsRealm realm = e.MainRealm;
                    JsObject order = realm.NewObject();
                    realm.DefineData(order, "id", a.Length > 0 ? a[0] : default);
                    realm.DefineData(order, "lineItems", JsValue.FromObject(realm.NewArray([JsValue.FromNumber(1), JsValue.FromNumber(2)])));
                    return JsValue.FromObject(order);
                });
                e.DefineGlobalFunction("callBack", 1, (_, a) => a.Length > 0 && a[0].IsObject ? e.MainRealm.Call(a[0], default, [JsValue.FromNumber(7)]) : default);
                e.Evaluate("globalThis.console = { log: print, error: print, warn: print, info: print };", "setup.js");
            },
        });
        return engine;
    }

    /// <summary>Runs <paramref name="source"/> and returns what it printed plus the report of its failure (or the value of a success).</summary>
    private static string RunBoth(ExecutionMode mode, string source, bool asyncBody, EngineLimits? limits = null)
    {
        var output = new List<string>();
        ScriptEngine engine = NewEngine(mode, limits, output);
        string outcome;
        var ct = TestContext.Current.CancellationToken;
        try
        {
            JsValue v = asyncBody ? engine.EvaluateAsyncBody(source, "case.js", ct) : engine.Evaluate(source, "case.js", ct);
            outcome = "ok " + engine.ToDisplayString(v);
        }
        catch (JsException e)
        {
            outcome = "threw\n" + Describe(e.Report);
        }
        catch (JsLimitException e)
        {
            outcome = "limit\n" + Describe(e.Report);
        }

        return outcome + "\n--output--\n" + string.Join('\n', output);
    }

    private static void AssertSame(string source, bool asyncBody = false, EngineLimits? limits = null)
    {
        string fast = RunBoth(ExecutionMode.Fast, source, asyncBody, limits);
        string friendly = RunBoth(ExecutionMode.Friendly, source, asyncBody, limits);
        Assert.Equal(friendly, fast);
    }

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public async Task GoldenCaseRendersTheSameInBothModes(string id)
    {
        string source = File.ReadAllText(Path.Combine(Golden, id, "case.js"));
        var texts = new List<string>();
        foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
        {
            texts.Add(await RunGolden(id, source, mode));
        }

        Assert.Equal(texts[1], texts[0]);
    }

    private static async Task<string> RunGolden(string id, string source, ExecutionMode mode)
    {
        var ct = TestContext.Current.CancellationToken;
        if (id.StartsWith("host-", StringComparison.Ordinal))
        {
            JsException? e = await new HostFixture(mode).RunAsync(source);
            return Describe(e?.Report);
        }

        if (id.StartsWith("ref-", StringComparison.Ordinal))
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
            engine.DefineGlobalFunction("print", 1, (_, _) => JsValue.Undefined);
            engine.DefineGlobalFunction("getOrder", 1, (_, a) =>
            {
                JsRealm realm = engine.MainRealm;
                JsObject order = realm.NewObject();
                realm.DefineData(order, "id", a[0]);
                var lines = new List<JsValue>();
                foreach (int price in (ReadOnlySpan<int>)[5, 7, 9])
                {
                    JsObject line = realm.NewObject();
                    realm.DefineData(line, "price", JsValue.FromNumber(price));
                    lines.Add(JsValue.FromObject(line));
                }

                realm.DefineData(order, "lineItems", JsValue.FromObject(realm.NewArray(lines.ToArray())));
                realm.DefineData(order, "total", JsValue.FromNumber(21));
                return JsValue.FromObject(order);
            });
            engine.Evaluate("globalThis.api = { getOrder };", "setup.js", ct);
            var ex = Assert.Throws<JsException>(() =>
            {
                engine.Evaluate(source, "checkout.js", ct);
                engine.RunJobs(ct);
            });
            return Describe(ex.Report);
        }

        var plain = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Limits = new EngineLimits { Fuel = 200_000_000, MaxAllocatedBytes = 256L << 20 } });
        plain.DefineGlobalFunction("print", 1, (_, _) => JsValue.Undefined);
        plain.Evaluate("globalThis.console = { log() {}, error() {}, warn() {}, info() {} };", "setup.js");
        try
        {
            plain.Evaluate(source, "case.js", ct);
            return "completed";
        }
        catch (JsException e)
        {
            return Describe(e.Report);
        }
        catch (JsLimitException e)
        {
            return Describe(e.Report);
        }
    }

    // ---- the hand-off from the lean run to the replay ----------------------------------------------------

    public static IEnumerable<TheoryDataRow<string, string, bool>> HandOff() =>
    [
        new("async stack across await", """
            async function load(id) { await null; const o = await fetchOrder(id); return o.items.length; }
            async function main() { const n = await load(3); print(n); }
            main();
            """, false),
        new("async body top level", """
            const o = await fetchOrder(1);
            const rows = o.lineItems.map(x => x * 2);
            print(rows.join());
            return o.items.length;
            """, true),
        new("promise reaction chain", """
            Promise.resolve({ a: 1 }).then(v => v.b.c).then(() => print('never'));
            """, false),
        new("callback from native array method", """
            const rows = [{ p: 1 }, { p: 2 }, {}];
            function total(list) { return list.map(r => r.p.toFixed(2)); }
            total(rows);
            """, false),
        new("callback from a host function", """
            function work(n) { let acc = 0; for (let i = 0; i < n; i++) { acc += i; } return acc.nope.length; }
            callBack(work);
            """, false),
        new("host call result used wrongly", """
            const o = fetchOrder(9);
            const first = o.lineItems[0];
            print(first);
            print(o.items[0]);
            """, false),
        new("caught then rethrown", """
            function risky(x) { return x.deep.value; }
            function guard(x) { try { return risky(x); } catch (e) { print('caught ' + e.message); throw e; } finally { print('cleanup'); } }
            guard({});
            """, false),
        new("caught and replaced", """
            function parse(s) { try { return JSON.parse(s); } catch (e) { throw new TypeError('bad input: ' + e.message, { cause: e }); } }
            parse('{oops');
            """, false),
        new("inside a generator", """
            function* gen(o) { let i = 0; while (true) { yield o.list[i++]; } }
            const g = gen({});
            g.next();
            """, false),
        new("inside a generator after yields", """
            function* gen(xs) { for (const x of xs) { const y = yield x; print('got ' + y); } return xs.missing.length; }
            const g = gen([1, 2]);
            g.next(); g.next('a'); g.next('b'); g.next('c');
            """, false),
        new("async generator", """
            async function* pages(n) { for (let p = 0; p < n; p++) { yield { p }; } throw new RangeError('no more pages'); }
            async function run() { for await (const x of pages(2)) { print(x.p); } }
            run();
            """, false),
        new("temporal dead zone", """
            function f() { const a = b + 1; let b = 2; return a; }
            f();
            """, false),
        new("const assignment", """
            function f() { const k = 1; for (let i = 0; i < 3; i++) { k = i; } }
            f();
            """, false),
        new("not a function through a local", """
            function f(opts) { const cb = opts.onDone; cb(1); }
            f({ onDone: 'x' });
            """, false),
        new("undefined local used as object", """
            function f(items) { let best; for (const it of items) { if (it > 1) { best = it; } } return best.toString(); }
            f([0, 1]);
            """, false),
        new("destructuring a missing property", """
            function f(cfg) { const { server: { port } } = cfg; return port; }
            f({});
            """, false),
        new("frame locals of a deep stack", """
            function a(n, label) { const doubled = n * 2; return b(doubled, { label }); }
            function b(m, extra) { let sq = m * m; return c(sq, extra.label.length, extra.label.nothing.deep); }
            function c(x, y, z) { return x + y + z; }
            a(3, 'hello');
            """, false),
        new("switch scoping", """
            function f(k) { switch (k) { case 1: let v = 'one'; return v; case 2: return v; } }
            print(f(1)); f(2);
            """, false),
        new("recursion depth", """
            function r(n) { return r(n + 1) + 1; }
            r(0);
            """, false),
        new("uncaught custom error object", """
            function f(n) { if (n > 2) { throw { code: n, why: 'big' }; } return f(n + 1); }
            f(0);
            """, false),
        new("unhandled rejection", """
            async function f(rows) { for (const r of rows) { if (!r.ok) { throw new Error('row ' + r.id + ' failed'); } } }
            f([{ id: 1, ok: true }, { id: 2 }]);
            """, false),
    ];

    [Theory]
    [MemberData(nameof(HandOff))]
    public void HandOffRendersTheSameInBothModes(string name, string source, bool asyncBody)
    {
        _ = name;
        AssertSame(source, asyncBody);
    }

    // ---- limits hit mid-run: the same step, the same report ------------------------------------------------

    [Fact]
    public void FuelRunsOutAtTheSameStep()
    {
        const string Script = """
            function spin(n) { let s = 0; for (let i = 0; i < n; i++) { s += i; mark(i); } return s; }
            function outer() { return [1, 2, 3].map(x => spin(1e9)); }
            outer();
            """;
        AssertLimitStep(Script, new EngineLimits { Fuel = 1_000_003 });
    }

    [Fact]
    public void MemoryRunsOutAtTheSameStep()
    {
        const string Script = """
            function grow() { const keep = []; for (let i = 0; i < 1e9; i++) { keep.push(() => i); mark(i); } }
            grow();
            """;
        AssertLimitStep(Script, new EngineLimits { MaxAllocatedBytes = 6L << 20 });
    }

    [Fact]
    public void MemoryRunsOutAtTheSameStepInsideCalls()
    {
        const string Script = """
            function make(i) { const o = { i, tag: 'row' + i }; const f = () => o; return f; }
            function grow() { const keep = []; for (let i = 0; i < 1e9; i++) { keep.push(make(i)); mark(i); } }
            grow();
            """;
        AssertLimitStep(Script, new EngineLimits { MaxAllocatedBytes = 6L << 20 });
    }

    [Fact]
    public void MemoryRunsOutAtTheSameStepInAnAsyncFunction()
    {
        const string Script = """
            async function grow() { const keep = []; for (let i = 0; i < 1e9; i++) { { const row = { i }; keep.push(row); } mark(i); await null; } }
            grow();
            """;
        AssertLimitStep(Script, new EngineLimits { MaxAllocatedBytes = 6L << 20 });
    }

    [Fact]
    public void CallDepthEndsTheSameWay()
    {
        AssertSame("function r(n) { let a = n; mark2(a); return r(n + 1); } function mark2() {} r(0);");
    }

    private static void AssertLimitStep(string script, EngineLimits limits)
    {
        var seen = new List<string>();
        foreach (ExecutionMode mode in (ReadOnlySpan<ExecutionMode>)[ExecutionMode.Fast, ExecutionMode.Friendly])
        {
            string last = "never";
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Limits = limits });
            engine.DefineGlobalFunction("mark", 1, (_, a) =>
            {
                last = engine.ToDisplayString(a[0]);
                return JsValue.Undefined;
            });
            string report;
            try
            {
                engine.Evaluate(script, "case.js", TestContext.Current.CancellationToken);
                engine.RunJobs(TestContext.Current.CancellationToken);
                report = "completed";
            }
            catch (JsLimitException e)
            {
                report = Describe(e.Report);
            }

            seen.Add(last + "\n" + report);
        }

        Assert.NotEqual("never\ncompleted", seen[0]);
        Assert.Equal(seen[1], seen[0]);
    }

    // ---- what each mode compiles to ----------------------------------------------------------------------

    private static (int SlotOps, int LocalOps, int PushScopes) Ops(ExecutionMode mode, string functionSource)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        engine.Evaluate(functionSource, "ops.js", TestContext.Current.CancellationToken);
        var fn = (ScriptFunction)engine.Global.Slots[engine.Global.Shape.Lookup("f", out _)].Ref!;
        if (fn.Code.Pending is not null)
        {
            Compiler.CompilePending(fn.Code);
        }


        int slot = 0, local = 0, scopes = 0;
        foreach (Instr i in fn.Code.Ops)
        {
            switch (i.Op)
            {
                case Op.LoadSlot or Op.StoreSlot or Op.InitSlot or Op.LoadSlotChecked or Op.StoreSlotChecked:
                    slot++;
                    break;
                case Op.LoadLocal or Op.StoreLocal:
                    local++;
                    break;
                case Op.PushScope:
                    scopes++;
                    break;
            }
        }

        return (slot, local, scopes);
    }

    [Fact]
    public void FastModeKeepsUncapturedBindingsInTheFrame()
    {
        const string F = "function f(a, b) { let t = a + b; for (let i = 0; i < 3; i++) { const sq = i * i; t += sq; } return t; }";
        (int slotsFast, int localsFast, int scopesFast) = Ops(ExecutionMode.Fast, F);
        (int slotsFriendly, _, int scopesFriendly) = Ops(ExecutionMode.Friendly, F);
        Assert.Equal(0, slotsFast);
        Assert.Equal(0, scopesFast);
        Assert.True(localsFast > 6);
        Assert.True(slotsFriendly > 6);
        Assert.True(scopesFriendly >= 2);
    }

    [Fact]
    public void ABindingAnInnerFunctionReadsStaysInAnEnvironment()
    {
        const string F = "function f(a) { let t = a; return function () { return t + 1; }; }";
        (int slots, _, int scopes) = Ops(ExecutionMode.Fast, F);
        Assert.True(slots >= 2);
        Assert.True(scopes >= 1);
    }
}
