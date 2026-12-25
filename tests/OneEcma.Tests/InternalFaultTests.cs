using System.Text.Json;
using RecursiveAI.OneEcma.Tests.Fixtures;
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

    private sealed class Mine() : Exception("mine");

    private sealed class BrokenHost : DefaultHost
    {
        internal readonly Exception Thrown = new Mine();

        public override double NextRandom() => throw Thrown;
    }

    [Fact]
    public void AHostCallbackThatThrowsIsNotReportedAsAFaultOfTheEngine()
    {
        var host = new BrokenHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => engine.Evaluate("try { Math.random(); } catch (x) {}", cancellationToken: Ct));

        Assert.Same(host.Thrown, e.InnerException);
        Assert.False(engine.HasFaulted);
    }

    private sealed class JobHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly Queue<HostJob> Jobs = new();

        public void EnqueuePromiseJob(HostJob job) => Jobs.Enqueue(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Enqueue(job);
    }

    // Inside a host function every exception the host's own code threw keeps its type, so the function can catch it.
    [Theory]
    [InlineData("host hook")]
    [InlineData("settled callback")]
    [InlineData("installer")]
    public void AHostExceptionKeepsItsTypeInsideAHostFunction(string way)
    {
        var host = new BrokenHost();
        ScriptEngine engine = Make(options: new ScriptEngineOptions { Host = host });
        Exception? seen = null;
        engine.DefineGlobalFunction("host", 0, (_, _) =>
        {
            try
            {
                switch (way)
                {
                    case "host hook":
                        engine.Evaluate("Math.random()", cancellationToken: Ct);
                        break;
                    case "settled callback":
                        JsPromise p = engine.MainRealm.NewPromise();
                        p.OnSettled((_, _) => throw host.Thrown);
                        p.Resolve(default);
                        engine.RunJobs(Ct);
                        break;
                    default:
                        engine.MainRealm.Install(new JsHostType(typeof(Mine), "M", _ => throw host.Thrown));
                        break;
                }
            }
            catch (Mine e)
            {
                seen = e;
                throw;
            }

            return default;
        });
        engine.Evaluate("var seen = 'no'; try { host(); } catch (x) { seen = x.message; }", cancellationToken: Ct);

        Assert.Same(host.Thrown, seen);
        Assert.Equal("Mine: mine", Seen(engine));
        Assert.False(engine.HasFaulted);
    }

    [Fact]
    public void ASettledCallbackThatThrowsIsTheHostsFault()
    {
        var engine = new ScriptEngine();
        JsPromise p = engine.MainRealm.NewPromise();
        p.OnSettled((_, _) => throw new Mine());
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() =>
        {
            p.Resolve(default);
            engine.RunJobs(Ct);
        });

        Assert.IsType<Mine>(e.InnerException);
        Assert.False(engine.HasFaulted);
    }

    [Theory]
    [InlineData("NullReferenceException")]
    [InlineData("KeyNotFoundException")]
    public void AFaultInAJobOfTheHostsQueueIsAFault(string name)
    {
        var host = new JobHost();
        ScriptEngine engine = Make(Fault(name), new ScriptEngineOptions { Host = host });
        engine.Evaluate("Promise.resolve().then(() => boom())", cancellationToken: Ct);

        Assert.Throws<JsInternalException>(() =>
        {
            while (host.Jobs.TryDequeue(out HostJob? job))
            {
                job.Run(Ct);
            }
        });
        Assert.True(engine.HasFaulted);
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("dictionary")]
    public void AFaultWhileArgumentsAreConvertedCannotBeCaught(string way)
    {
        ScriptEngine engine = Make(Fault("KeyNotFoundException"));
        JsRealm realm = engine.MainRealm;
        realm.DefineData(engine.Global, "tool", JsValue.FromObject(JsonSchemaTools.Define(realm, "tool", "{}", x => x)));
        JsExports.InstallAll(realm);
        string call = way == "tool" ? "tool({ get a() { return boom(); } })" : "MathBox.join([], { get a() { return boom(); } })";

        Assert.Throws<JsInternalException>(() => engine.Evaluate("var seen = 'no'; try { " + call + " } catch (x) { seen = 'caught'; }", cancellationToken: Ct));
        Assert.Equal("no", Seen(engine));
        Assert.True(engine.HasFaulted);
    }

    /// <summary>A host that only writes down which member was called.</summary>
    public class Spy : System.Reflection.DispatchProxy
    {
        internal List<string> Calls { get; } = [];

        /// <inheritdoc/>
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add(targetMethod!.Name);
            System.Reflection.ParameterInfo[] parameters = targetMethod.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].IsOut)
                {
                    args![i] = Activator.CreateInstance(parameters[i].ParameterType.GetElementType()!);
                }
            }

            Type result = targetMethod.ReturnType;
            return result.IsValueType && result != typeof(void) ? Activator.CreateInstance(result) : null;
        }
    }

    // A member the decorator does not pass on would leave the host's own unused, without a word, when the interface has a default.
    [Fact]
    public void EveryMemberOfTheHostIsForwarded()
    {
        IJsHost spy = System.Reflection.DispatchProxy.Create<IJsHost, Spy>();
        var marking = new MarkingHost(spy);
        System.Reflection.MethodInfo[] members = typeof(IJsHost).GetMethods();

        Assert.All(members, member =>
        {
            var calls = ((Spy)spy).Calls;
            calls.Clear();
            member.Invoke(marking, new object?[member.GetParameters().Length]);
            Assert.Equal([member.Name], calls);
        });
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
