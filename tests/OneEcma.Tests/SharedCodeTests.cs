using System.Reflection;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Engines and realms that run one prepared source share its bytecode and nothing that running it writes.</summary>
public sealed class SharedCodeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each evaluation changes what it can reach and answers from what it found, so anything carried over from another one shows.
    private const string Workload = """
        function constant() { return [1, 'two', 3n, true, null, -4]; }
        function written() { const a = constant(); const was = a.join(); a[0] = 'dirty'; a.push(1); return was; }
        const sites = [];
        const tag = s => s;
        function site() { return tag`a${1}b`; }
        function read(o) { return o.inherited + o.own; }
        function reads() { const p = { inherited: 1 }; const o = Object.create(p); o.own = 2; let t = 0; for (let i = 0; i < 50; i++) t += read(o); return t; }
        function outer(a) { let kept = a; function inner(b) { return { x: kept, y: b }; } { function hoisted() { return kept; } } return inner(1).x + inner(2).y + hoisted(); }
        function mapped(x, y) { arguments[0] = 9; delete arguments[1]; return x + y + arguments.length; }
        function lazy(x) { return arguments.length > 1 ? arguments[1] : x; }
        class Box { #v = 0; tag = `${'f'}`; static n = [5, 6]; add(n) { this.#v += n; return this; } get v() { return this.#v; } }
        function* gen(n) { for (let i = 0; i < n; i++) yield [i, 7]; }
        const named = function self(n) { return n ? self(n - 1) : 0; };
        function scoped(code) { var y = 1; eval(code); return typeof added + y; }
        function message(o) { try { o.deeply.missing.call(); } catch (e) { return e.message; } }
        function trace() { return new Error('t').stack; }
        let out = [];
        for (let i = 0; i < 40; i++) {
          out = [written(), site() === site(), site().raw.join(), reads(), outer(i), mapped(1, 2), lazy(3, 4), new Box().add(2).v, new Box().tag,
            Box.n.push(1), [...gen(2)].join(), named(3), scoped('var added = 1'), scoped(''), message({ deeply: {} }), trace()];
        }
        globalThis.site = site;
        out.join('|')
        """;

    private static ScriptEngine Make(ExecutionMode mode, int compileAfter)
        => new(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter });

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void EveryEvaluationStartsAsTheFirst(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine text = Make(mode, compileAfter);
        string expected = text.ToDisplayString(text.Evaluate(Workload, "w.js", Ct));
        PreparedSource prepared = PreparedSource.Script(Workload, "w.js", Ct);
        var engines = new List<ScriptEngine>();
        for (int i = 0; i < 5; i++)
        {
            ScriptEngine engine = Make(mode, compileAfter);
            engines.Add(engine);
            Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(prepared, Ct)));
            Assert.Equal(expected, engine.ToDisplayString(engine.CreateRealm().Evaluate(prepared, Ct)));
            if (i == 2)
            {
                PreparedSource.ReleaseReparsedBodies();
            }
        }

        Assert.NotEmpty(prepared.Parsed!.Shared!.Templates);
        AssertNeverRun(prepared);
        GC.KeepAlive(engines);
    }

    [Fact]
    public void EvaluatingAgainMakesNewTemplateObjects()
    {
        PreparedSource prepared = PreparedSource.Script("var s = globalThis.s || []; function f() { return (t => t)`x`; } s.push(f()); s", "t.js", Ct);
        var engine = new ScriptEngine();
        for (int i = 0; i < 4; i++)
        {
            engine.Evaluate(prepared, Ct);
        }

        Assert.Equal("4", engine.ToDisplayString(engine.Evaluate("new Set(s).size", cancellationToken: Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    public async Task EnginesOnSeveralThreadsShareOneSource(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine text = Make(mode, compileAfter);
        string expected = text.ToDisplayString(text.Evaluate(Workload, "w.js", Ct));
        for (int round = 0; round < 5; round++)
        {
            PreparedSource prepared = PreparedSource.Script(Workload, "w.js", Ct);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
                () =>
                {
                    ScriptEngine engine = Make(mode, compileAfter);
                    Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(prepared, Ct)));
                    Assert.Equal(expected, engine.ToDisplayString(engine.CreateRealm().Evaluate(prepared, Ct)));
                },
                Ct)));
        }
    }

    // A realm that finds a literal's pattern already compiled is billed as the one that compiled it, and matches with its own state.
    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void LiteralPatternsCompiledElsewhereAreBilledAndMatchTheSame(ExecutionMode mode, int compileAfter)
    {
        const string Source = """
            function f() { const g = /a(?<n>b+)/g, r = []; let m; while ((m = g.exec('abb ab abbb'))) r.push(m.groups.n, g.lastIndex); return r.join(); }
            let s; for (let i = 0; i < 30; i++) s = f(); s + '|' + /x\d{2}/.test('x42') + (() => /[q-s]+$/u.exec('aqrs')[0])()
            """;
        PreparedSource prepared = PreparedSource.Script(Source, "r.js", Ct);
        var seen = new List<(string, long, long)>();
        for (int i = 0; i < 5; i++)
        {
            ScriptEngine engine = Make(mode, compileAfter);
            long allocated = engine.AgentInternal.Allocated, fuel = engine.AgentInternal.Fuel;
            string result = engine.ToDisplayString(engine.Evaluate(prepared, Ct));
            seen.Add((result, engine.AgentInternal.Allocated - allocated, fuel - engine.AgentInternal.Fuel));
        }

        Assert.Equal("bb,3,b,6,bbb,11|trueqrs", seen[0].Item1);
        Assert.All(seen, s => Assert.Equal(seen[0], s));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] RunAndRelease(ScriptEngine engine, PreparedSource prepared)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate(prepared, Ct);
        var made = new[] { new WeakReference(frame), new WeakReference(frame.Global), new WeakReference(frame.Get(frame.Global, "site").AsObject) };
        engine.ReleaseRealm(frame);
        return made;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheSharedCodeDoesNotKeepARealm(int compileAfter)
    {
        PreparedSource prepared = PreparedSource.Script(Workload, "w.js", Ct);
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = compileAfter });
        var made = new List<WeakReference>();
        for (int i = 0; i < 4; i++)
        {
            made.AddRange(RunAndRelease(engine, prepared));
        }

        engine.RunJobs(Ct);
        for (int i = 0; i < 20 && made.Any(m => m.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(i * 5);
        }

        Assert.All(made, m => Assert.False(m.IsAlive));
        GC.KeepAlive(engine);
        GC.KeepAlive(prepared);
    }

    // The fields a template may have set: what compiling gives a function. Anything else is written by running it, and has to be as
    // new. A field added to FunctionCode fails here until it is known which of the two it is.
    private static readonly HashSet<string> SetByCompiling =
    [
        "Name", "InferredName", "StackName", "Length", "Strict", "IsAsync", "IsGenerator", "Kind", "Source", "SrcStart", "SrcEnd",
        "HasParamExpressions", "UsesOuterThis", "UnboundSelfName", "Detached", "Unobservable", "IsClassMember", "ModuleId", "Host",
        "Pending", "Body", "Ops", "SpanStart", "SpanEnd", "Pos", "ValueSpans", "Consts", "Names", "LazyText", "Functions", "Scopes",
        "Tables", "Caches", "Literals", "NumLocals", "BindingLocals", "StackSize", "LazyArgumentsMap", "FuncScope",
    ];

    private static void AssertNeverRun(PreparedSource prepared)
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var fresh = new FunctionCode();
        var left = new Stack<FunctionCode>(prepared.Parsed!.Shared!.Templates);
        int compiled = 0;
        while (left.TryPop(out FunctionCode? code))
        {
            foreach (FieldInfo field in typeof(FunctionCode).GetFields(Fields))
            {
                if (!SetByCompiling.Contains(field.Name))
                {
                    Assert.True(Equals(field.GetValue(fresh), field.GetValue(code)), code.Name + ": " + field.Name + " was written on a template");
                }
            }

            Assert.All(code.Caches, Assert.Null);
            Assert.All(code.Scopes, s => Assert.True(s.FreeEnvs is null && s.FreeCount == 0 && s.Extra is null && s.Base is null));
            foreach (FunctionCode nested in code.Functions)
            {
                left.Push(nested);
            }

            if (code.Body is { } body)
            {
                compiled++;
                left.Push(body);
            }
        }

        Assert.True(compiled > 5);
    }
}
