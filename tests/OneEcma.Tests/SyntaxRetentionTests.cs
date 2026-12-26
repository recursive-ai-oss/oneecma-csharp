using System.Reflection;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>After code has been compiled, an engine holds the syntax trees of the functions still to be compiled and no others.</summary>
public sealed class SyntaxRetentionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AFunctionNotYetCalledDoesNotKeepTheRestOfTheScript()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            """
            function retention_outer() {
              function retention_ran() { var x = 1; return x; }
              let y = 2;
              { function retention_inBlock() { return y; } retention_inBlock(); }
              function retention_never() { return y; }
              retention_ran();
              return retention_never;
            }
            var retention_kept = retention_outer();
            function retention_after() { return 0; }
            retention_after();
            """, cancellationToken: Ct);

        // "retention_never" has not been called: its tree alone is still needed.
        Assert.Equal(["retention_never"], Held(engine));
        Assert.Equal(2, engine.Evaluate("retention_kept()", cancellationToken: Ct).AsNumber);
        Assert.Empty(Held(engine));
    }

    [Fact]
    public void RunningATreeLeavesTheCallersTreeAsItWas()
    {
        const string text = "function f() { function g() {} return g; } f();";
        ParseResult parsed = JsParser.Parse(text, cancellationToken: Ct);
        var declaration = (FunctionDeclaration)parsed.Program.Body[0];
        Scope? around = declaration.Function.Scope.Parent;
        Assert.NotNull(around);

        new ScriptEngine().Evaluate(parsed.Program, new SourceText(text, "t.js"), Ct);

        Assert.Same(around, declaration.Function.Scope.Parent);
    }

    private const string Padding = "/* padding that makes the body long enough to be worth leaving out of the tree */";

    // Functions of every kind, long enough to have their bodies dropped, none of them called by the script.
    private static readonly string Definitions = $$"""
        class retention_Base { hello() { {{Padding}} return 'base'; } }
        class retention_Box extends retention_Base {
          #items = [1, 2, 3];
          constructor() { {{Padding}} super(); this.name = new.target.name; }
          hello() { {{Padding}} const total = () => this.#items.length + arguments.length; return super.hello() + total(); }
          get size() { {{Padding}} return this.#items.length; }
          static make() { {{Padding}} return new this(); }
        }
        function retention_outer(a) {
          {{Padding}}
          let seen = a;
          function retention_inner(b) { "use strict"; {{Padding}} return [this === undefined, seen + b]; }
          { function retention_block() { {{Padding}} return seen; } }
          const gen = function* retention_gen() { {{Padding}} yield seen; };
          return [...retention_inner(1), retention_block(), ...gen()];
        }
        const retention_arrow = async (x) => { {{Padding}} return await x + arguments_of(x).length; };
        function arguments_of() { {{Padding}} return arguments; }
        var retention_object = { retention_method(y) { {{Padding}} return y.missing.length; } };
        """;

    private const string Calls = """
        var box = retention_Box.make(), out = [box.name, box.hello(7, 8), box.size, ...retention_outer(10), ...retention_outer(20), retention_outer.toString()];
        retention_arrow(1).then(v => out.push(v));
        try { retention_object.retention_method({}); } catch (e) { out.push(e.message, e.stack); }
        out
        """;

    private static string Text(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source, "calls.js", Ct));

    [Fact]
    public void BodiesStillUncalledAreDroppedWhenTheEntryEndsAndCallingThemLaterChangesNothing()
    {
        // One engine runs a tree the test parsed, from which nothing is ever dropped; the other runs the text.
        var whole = new ScriptEngine();
        whole.Evaluate(JsParser.Parse(Definitions, cancellationToken: Ct).Program, new SourceText(Definitions, "definitions.js"), Ct);
        var later = new ScriptEngine();
        later.Evaluate(Definitions, "definitions.js", Ct);
        Assert.NotEmpty(Held(later));
        Assert.Empty(HeldWithBodies(later));

        Assert.Equal(Text(whole, Calls), Text(later, Calls));
        Assert.Contains("at Object.retention_method (definitions.js:", Text(later, Calls), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void DroppedBodiesBehaveTheSameOnceTheyAreCompiled(int compileAfter)
    {
        // Calls between the functions, a switch over strings, for-in, the arguments object and a throw, often enough to be compiled
        // and then to run without frames.
        string definitions = $$"""
            function retention_add(a, b) { {{Padding}} return a + b; }
            function retention_count() { {{Padding}} return arguments.length + (arguments[0] | 0); }
            function retention_pick(k) { {{Padding}} switch (k) { case 'a': return 1; case 'b': return 2; case 'c': return 3; default: return 0; } }
            function retention_keys(o) { {{Padding}} var s = ''; for (var k in o) { s += k; } return s; }
            function retention_fail(x) { {{Padding}} if (x > 40) { return x.a.b; } return x; }
            function retention_all(i) { {{Padding}} return [retention_add(i, 1), retention_count(i, 2), retention_pick('abc'[i % 3]), retention_keys({ p: 1, q: 2 }), retention_fail(i), Math.max(i, 3)].join(); }
            """;
        const string calls = "var out = []; for (var i = 0; i < 60; i++) { try { out.push(retention_all(i)); } catch (e) { out.push(e.stack); } } out.join(';')";
        ScriptEngine Make() => new(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = compileAfter, HotThreshold = compileAfter + 1 });

        var whole = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        whole.Evaluate(JsParser.Parse(definitions, cancellationToken: Ct).Program, new SourceText(definitions, "definitions.js"), Ct);
        var later = Make();
        later.Evaluate(definitions, "definitions.js", Ct);
        Assert.Empty(HeldWithBodies(later));

        string expected = Text(whole, calls);
        Assert.Contains("at retention_fail (definitions.js:", expected, StringComparison.Ordinal);
        Assert.Equal(expected, Text(later, calls));
        Assert.Equal(expected, Text(later, calls));
    }

    [Fact]
    public void AnEntryThatThrowsOrRunsOutOfItsBudgetDropsThemToo()
    {
        var engine = new ScriptEngine();
        Assert.Throws<JsException>(() => engine.Evaluate($"function retention_a() {{ {Padding} return 1; }} null.x", cancellationToken: Ct));
        Assert.Throws<JsLimitException>(() => engine.RunWithBudget(
            () => engine.Evaluate($"function retention_b() {{ {Padding} return 2; }} for (;;) {{}}", cancellationToken: Ct), freshAllocation: false));

        Assert.Empty(HeldWithBodies(engine));
        Assert.Equal(3, engine.Evaluate("retention_a() + retention_b()", cancellationToken: Ct).AsNumber);
    }

    [Fact]
    public void AnEvaluationInsideAnEntryDoesNotDropBodiesBeforeTheEntryEnds()
    {
        var engine = new ScriptEngine();
        int during = -1;
        engine.MainRealm.DefineData(engine.Global, "load", JsValue.FromObject(engine.MainRealm.NewFunction("load", 0, (_, _) =>
        {
            engine.Evaluate($"function retention_a() {{ {Padding} return 1; }}", cancellationToken: Ct);
            during = HeldWithBodies(engine).Count();
            return JsValue.Undefined;
        })));
        engine.Evaluate("load()", cancellationToken: Ct);

        Assert.Equal(1, during);
        Assert.Empty(HeldWithBodies(engine));
    }

    [Fact]
    public void ARunThatCallsDroppedBodiesReplays()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(Definitions, "definitions.js", Ct);
        string result = Text(engine, "String(" + "retention_outer(10))");

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);

        Assert.Null(replay.Divergence);
        Assert.Equal("true,11,10,10", result);
    }

    private static IEnumerable<string> HeldWithBodies(ScriptEngine engine) =>
        FunctionNodes(engine).Where(f => f.Body is BlockStatement { Body.Count: > 0 }).Select(f => f.Id?.Name ?? "").Where(n => n.StartsWith("retention_", StringComparison.Ordinal));

    // The walk can reach what other tests running at the same time hold, through objects the process shares, so the script's
    // functions are told apart by their names.
    private static IEnumerable<string> Held(ScriptEngine engine) =>
        FunctionNodes(engine).Select(f => f.Id?.Name ?? "").Where(n => n.StartsWith("retention_", StringComparison.Ordinal));

    // Every function node the engine still reaches.
    private static List<FunctionNode> FunctionNodes(object root)
    {
        var found = new List<FunctionNode>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Stack<object>([root]);
        while (queue.Count > 0)
        {
            object next = queue.Pop();
            if (next is string or Type or MemberInfo or Pointer || !seen.Add(next))
            {
                continue;
            }

            if (next is FunctionNode function)
            {
                found.Add(function);
            }

            if (next is Array array)
            {
                if (!array.GetType().GetElementType()!.IsPrimitive)
                {
                    foreach (object? item in array)
                    {
                        if (item is not null)
                        {
                            queue.Push(item);
                        }
                    }
                }

                continue;
            }

            for (Type? type = next.GetType(); type is not null; type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsPrimitive && !field.FieldType.IsPointer && field.GetValue(next) is { } value)
                    {
                        queue.Push(value);
                    }
                }
            }
        }

        return found;
    }
}
