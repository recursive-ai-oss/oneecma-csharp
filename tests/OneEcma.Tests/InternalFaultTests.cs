using System.Text.Json;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>What leaves the engine when something other than the script fails.</summary>
public sealed class InternalFaultTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What a mistake in code raises, raised by one.
    private static Exception Raised(Action mistake) => Record.Exception(mistake)!;

    private static Exception NullFault() => Raised(() => _ = ((string)null!).Length);

    private static Exception RangeFault() => Raised(() =>
    {
        int[] none = [];
        _ = none[none.Length];
    });

    // A built-in that fails the way a bug in the engine would.
    private static ScriptEngine Make(Exception? fault = null, ScriptEngineOptions? options = null)
    {
        var engine = new ScriptEngine(options);
        Realm realm = engine.MainRealm.Inner;
        NativeFunction f = realm.Fn("boom", 0, (_, _, _) => throw fault ?? NullFault());
        realm.Global.DefineDirect("boom", JsValue.FromObject(f), PropFlags.Hidden);
        return engine;
    }

    private const string Caught = "var seen = 'no'; function f() { try { boom(); } catch (e) { seen = 'caught'; } finally { seen += ' finally'; } }";

    private static string Seen(ScriptEngine engine) => engine.ToDisplayString(engine.Evaluate("seen", cancellationToken: Ct));

    public static TheoryData<string> Faults => ["NullReferenceException", "IndexOutOfRangeException", "KeyNotFoundException", "InvalidOperationException", "ArgumentException", "InsufficientExecutionStackException"];

    private static Exception Fault(string name) => name switch
    {
        "NullReferenceException" => NullFault(),
        "IndexOutOfRangeException" => RangeFault(),
        "KeyNotFoundException" => new KeyNotFoundException("forced"),
        "InvalidOperationException" => new InvalidOperationException("forced"),
        "ArgumentException" => new ArgumentException("forced"),
        _ => new InsufficientExecutionStackException("forced"),
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public void AFaultKeepsTheOriginalAndScriptCannotCatchIt(string name)
    {
        Exception original = Fault(name);
        ScriptEngine engine = Make(original);
        engine.Evaluate(Caught, cancellationToken: Ct);
        Assert.False(engine.HasFaulted);

        JsInternalException e = Assert.Throws<JsInternalException>(() => engine.Evaluate("f()", cancellationToken: Ct));

        Assert.Same(original, e.InnerException);
        Assert.StartsWith("Internal engine error: " + name + ": ", e.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<InvalidOperationException>(e);
        Assert.True(engine.HasFaulted);
        Assert.Equal("no", Seen(engine));
        Assert.Equal(2, engine.Evaluate("1 + 1", cancellationToken: Ct).AsNumber);
    }

    [Theory]
    [InlineData("call")]
    [InlineData("job")]
    [InlineData("async body")]
    [InlineData("module")]
    [InlineData("getter")]
    public void EveryWayIntoScriptThrowsTheSameType(string way)
    {
        var options = new ScriptEngineOptions();
        var modules = new InMemoryModuleHost();
        modules.Add("m", "boom();");
        options.Host = modules;
        ScriptEngine engine = Make(options: options);
        engine.Evaluate(Caught + "; var o = { get x() { return boom(); } };", cancellationToken: Ct);

        Assert.Throws<JsInternalException>(() =>
        {
            switch (way)
            {
                case "call": engine.Call(engine.Evaluate("f", cancellationToken: Ct), default, cancellationToken: Ct); break;
                case "job": engine.Evaluate("Promise.resolve().then(f).catch(() => { seen = 'rejected'; })", cancellationToken: Ct); break;
                case "async body": engine.EvaluateAsyncBody("await 0; f();", cancellationToken: Ct); break;
                case "module": engine.EvaluateModule("m", Ct); break;
                default: engine.GetProperty(engine.GetProperty(engine.Global, "o").AsObject!, "x"); break;
            }
        });
        Assert.True(engine.HasFaulted);
    }

    [Theory]
    [InlineData("NullReferenceException")]
    [InlineData("KeyNotFoundException")]
    public void AFaultPassingThroughAHostFunctionStaysAFault(string name)
    {
        ScriptEngine engine = Make(Fault(name));
        engine.Evaluate(Caught, cancellationToken: Ct);
        engine.DefineGlobalFunction("host", 0, (_, _) => engine.Call(engine.GetProperty(engine.Global, "f"), default, cancellationToken: Ct));

        JsInternalException e = Assert.Throws<JsInternalException>(() => engine.Evaluate("try { host(); } catch (x) { seen = 'outer'; }", cancellationToken: Ct));

        Assert.Equal(name, e.InnerException!.GetType().Name);
        Assert.Equal("no", Seen(engine));
    }

    [Fact]
    public void AHostThatSwallowsAFaultStillLearnsOfIt()
    {
        ScriptEngine engine = Make();
        engine.DefineGlobalFunction("host", 0, (_, _) =>
        {
            try
            {
                engine.Evaluate("boom()", cancellationToken: Ct);
            }
            catch (InvalidOperationException)
            {
            }

            return default;
        });

        engine.Evaluate("host()", cancellationToken: Ct);

        Assert.True(engine.HasFaulted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultInAnAsyncHostFunctionEndsTheRun(bool afterAwait)
    {
        ScriptEngine engine = Make();
        JsObject tool = JsonSchemaTools.DefineAsync(engine.MainRealm, "tool", "{}", async _ =>
        {
            if (afterAwait)
            {
                await Task.Delay(1, Ct);
            }

            throw new JsInternalException("forced", NullFault());
        });
        engine.MainRealm.DefineData(engine.Global, "tool", JsValue.FromObject(tool));

        await Assert.ThrowsAsync<JsInternalException>(() => engine.EvaluateAsync("var seen = 'no'; tool({}).catch(() => { seen = 'caught'; })", cancellationToken: Ct));
        Assert.Equal("no", Seen(engine));
    }

    private sealed class BrokenHost : DefaultHost
    {
        internal readonly Exception Thrown = NullFault();

        public override double NextRandom() => throw Thrown;
    }

    [Fact]
    public void AHostCallbackThatThrowsIsNotReportedAsAFaultOfTheEngine()
    {
        var host = new BrokenHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => engine.Evaluate("try { Math.random(); } catch (x) {}", cancellationToken: Ct));

        Assert.Same(host.Thrown, e.InnerException);
        Assert.Equal("The host's NextRandom threw NullReferenceException: " + host.Thrown.Message, e.Message);
        Assert.False(engine.HasFaulted);
    }

    // A member the decorator left to the interface's default would hide the host's own.
    [Fact]
    public void EveryMemberOfTheHostIsForwarded()
    {
        System.Reflection.InterfaceMapping map = typeof(MarkingHost).GetInterfaceMap(typeof(IJsHost));
        Assert.All(map.TargetMethods, m => Assert.Equal(typeof(MarkingHost), m.DeclaringType));
    }

    // The handler docs/host-api.md shows.
    private static string Run(ScriptEngine engine, string source, CancellationToken cancellationToken)
    {
        try
        {
            return engine.ToDisplayString(engine.Evaluate(source, "t.js", cancellationToken));
        }
        catch (JsException)
        {
            return "script error";
        }
        catch (JsLimitException)
        {
            return "limit";
        }
        catch (OperationCanceledException)
        {
            return "cancelled";
        }
        catch (JsInternalException)
        {
            return "engine fault";
        }
        catch (InvalidOperationException)
        {
            return "host mistake";
        }
    }

    [Fact]
    public void OneHandlerTellsTheKindsApart()
    {
        ScriptEngine engine = Make(options: new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 100_000 } });
        Assert.Equal("2", Run(engine, "1 + 1", Ct));
        Assert.Equal("script error", Run(engine, "null.x", Ct));
        Assert.Equal("script error", Run(engine, "(", Ct));
        Assert.Equal("limit", Run(new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 1000 } }), "for (;;) {}", Ct));
        Assert.Equal("cancelled", Run(engine, "for (;;) {}", new CancellationToken(true)));
        Assert.Equal("engine fault", Run(engine, "boom()", Ct));
        Assert.Equal("host mistake", Run(new ScriptEngine(new ScriptEngineOptions { Host = new BrokenHost() }), "Math.random()", Ct));
        Assert.Throws<ArgumentNullException>(() => engine.Evaluate((string)null!, cancellationToken: Ct));
        Assert.Throws<ArgumentException>(() => engine.MainRealm.WriteBytes(engine.MainRealm.NewObject(), [1]));
    }
}
