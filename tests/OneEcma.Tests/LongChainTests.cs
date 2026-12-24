using System.Collections.Concurrent;
using System.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Long chains built at run time (<see cref="LongChainCases"/>), on threads with little stack. As in <see cref="DeepSourceTests"/>, the
/// table runs in a second process of this test executable, so that a case that exhausted a stack would fail one test only.
/// </summary>
public sealed class LongChainTests
{
    private const string LogVariable = "ONEECMA_TEST_LONG_CHAIN_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LongChainsEndInAValueOrAnError()
    {
        if (Environment.GetEnvironmentVariable(LogVariable) is { } childLog)
        {
            RunTable(childLog);
            return;
        }

        string log = Path.GetTempFileName();
        try
        {
            string host = Environment.ProcessPath!;
            var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileNameWithoutExtension(host) == "dotnet")
            {
                start.ArgumentList.Add(typeof(LongChainTests).Assembly.Location);
            }

            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(LongChainTests).FullName + "." + nameof(LongChainsEndInAValueOrAnError));
            start.Environment[LogVariable] = log;
            start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
            using Process child = Process.Start(start)!;
            Task<string> output = child.StandardOutput.ReadToEndAsync(Ct);
            Task<string> errors = child.StandardError.ReadToEndAsync(Ct);
            await child.WaitForExitAsync(Ct);
            string[] lines = await File.ReadAllLinesAsync(log, Ct);
            var open = new List<string>();
            foreach (string line in lines)
            {
                if (line.StartsWith("start ", StringComparison.Ordinal))
                {
                    open.Add(line[6..]);
                }
                else if (line.StartsWith("end ", StringComparison.Ordinal))
                {
                    open.Remove(line[4..]);
                }
            }

            string[] wrong = [.. lines.Where(l => l.StartsWith("wrong ", StringComparison.Ordinal))];
            Assert.True(wrong.Length == 0, string.Join('\n', wrong));
            string last = lines.LastOrDefault() ?? "";
            Assert.True(
                child.ExitCode == 0 && last == "done",
                $"The child process ended with {child.ExitCode} while running: {string.Join(", ", open)}\n{Head(await output)}\n{Head(await errors)}");
        }
        finally
        {
            File.Delete(log);
        }

        static string Head(string text) => text.Length > 4000 ? text[..4000] : text;
    }

    [Theory]
    [InlineData(300)]
    [InlineData(5000)]
    public void AModuleGraphOfAnyDepthIsEvaluated(int length)
    {
        foreach ((string name, Func<int, Dictionary<string, string>> modules) in LongChainCases.Graphs)
        {
            string outcome = OnThread(256, () => Evaluate(new ScriptEngine(Options(ExecutionMode.Fast, Host(modules(length)))), null));
            Assert.False(outcome.Contains("Maximum call stack", StringComparison.Ordinal), name + ": " + outcome);
        }
    }

    [Fact]
    public void TheBoundIsTheSameOnEveryThreadWithRoomForIt()
    {
        // The most proxies a property read goes through: a count, so two threads and a replay agree on it.
        const string Script = """
            function reads(n) { var p = {}; for (var i = 0; i < n; i++) p = new Proxy(p, {}); try { p.x; return true } catch (e) { if (e instanceof RangeError) return false; throw e } }
            var low = 1, high = 100000; while (high - low > 1) { var mid = (low + high) >> 1; if (reads(mid)) low = mid; else high = mid } low
            """;
        string a = OnThread(4096, () => new ScriptEngine().Evaluate(Script, cancellationToken: Ct).ToString()!);
        string b = OnThread(16384, () => new ScriptEngine().Evaluate(Script, cancellationToken: Ct).ToString()!);
        Assert.Equal("600", a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void AFailureAtTheBoundIsExplainedByItsReplay()
    {
        string report = OnThread(4096, () =>
        {
            var engine = new ScriptEngine(Options(ExecutionMode.Fast, null));
            JsException e = Assert.Throws<JsException>(() => engine.Evaluate("var it = [1].values();\nfor (var i = 0; i < 5000; i++) it = it.map(x => x);\nit.next();", "chain.js", Ct));
            return e.Message + "\n" + e.Report;
        });
        Assert.StartsWith("RangeError: Maximum call stack size exceeded", report, StringComparison.Ordinal);
        Assert.Contains("chain.js:3", report, StringComparison.Ordinal);
        Assert.DoesNotContain("explanation unavailable", report, StringComparison.Ordinal);
    }

    [Fact]
    public void ARunStoppedByTheThreadsStackIsExplainedLikeAnyOther()
    {
        string report = OnThread(256, () =>
        {
            var engine = new ScriptEngine(Options(ExecutionMode.Fast, null));
            JsException e = Assert.Throws<JsException>(() => engine.Evaluate(LongChainCases.Script("var it = [1].values(); for (var i = 0; i < N; i++) it = it.map(x => x); it.next()", 5000), "chain.js", Ct));
            Assert.Equal("2,3", engine.Evaluate("[1, 2].map(x => x + 1).join()", cancellationToken: Ct).ToString());
            return e.Report!.ToString()!;
        });
        Assert.Contains("chain.js", report, StringComparison.Ordinal);
        Assert.DoesNotContain("explanation unavailable", report, StringComparison.Ordinal);
    }

    [Fact]
    public void HostCodeMayHandleTheSameValues()
    {
        const string Deep = "var a = []; for (var i = 0; i < 100000; i++) a = [a]; a";
        string outcome = OnThread(256, () =>
        {
            var engine = new ScriptEngine(Options(ExecutionMode.Friendly, null));
            JsValue value = engine.Evaluate(Deep, cancellationToken: Ct);
            var clone = Assert.Throws<JsException>(() => engine.Clone(value, new StructuredCloneOptions { MaxDepth = int.MaxValue }));
            Assert.Contains("could not be cloned", clone.Report!.ToString()!, StringComparison.Ordinal);
            try
            {
                _ = value.ToString();
            }
            catch (JsException)
            {
            }

            return engine.Evaluate("1 + 1", cancellationToken: Ct).ToString()!;
        });
        Assert.Equal("2", outcome);
    }

    [Theory]
    // The inner iterator's return() ends in a limit that is not used up by being reached, so anything run after it would be seen.
    // One built-in calls the next with no script frame between them, which is where one exception passes several levels.
    [InlineData("Array.from(outer, Array.from.bind(Array, inner, () => { throw 1 }))")]
    [InlineData("new Map([[0, 0]]).forEach(Array.from.bind(Array, outer, Array.from.bind(Array, inner, () => { throw 1 })))")]
    public void NoScriptRunsOnTheWayOutAfterALimit(string nested)
    {
        const string Setup = """
            function deeper() { [0].forEach(deeper) }
            var inner = { [Symbol.iterator]() { return this }, next() { return { value: 1 } }, return() { deeper() } };
            var outer = { [Symbol.iterator]() { return this }, next() { return { value: 1 } }, return() { mark(); return {} } };

            """;
        int marks = 0;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            // A limit that a return() reaches and leaves in force, unlike the depth of the stack.
            Limits = new EngineLimits { MaxNativeDepth = 120 },
            Configure = host => host.MainRealm.DefineData(host.MainRealm.Global, "mark", JsValue.FromObject(host.MainRealm.NewFunction("mark", 0, (_, _) =>
            {
                marks++;
                return default;
            }))),
        });
        OnThread(4096, () =>
        {
            var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(Setup + nested, "chain.js", Ct));
            return limit.Message;
        });
        Assert.Equal(0, marks);
    }

    [Fact]
    public void AScriptErrorThroughAHostFunctionStaysTheSameValue()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Configure = host => host.MainRealm.DefineData(host.MainRealm.Global, "run", JsValue.FromObject(host.MainRealm.NewFunction("run", 1, (_, args) => host.MainRealm.Call(args[0], default)))),
        });
        JsValue same = engine.Evaluate("var thrown = new TypeError('t'); try { run(() => run(() => { throw thrown })) } catch (e) { e === thrown }", cancellationToken: Ct);
        Assert.Equal("true", same.ToString());
    }

    [Theory]
    [InlineData("f.name.length", "600001")]
    [InlineData("var o = { f: f }; o.g.h", "error")]
    [InlineData("throw f", "error")]
    [InlineData("f.x()", "error")]
    [InlineData("new Proxy(f, {}).y.z", "error")]
    public void TheNameOfALongBoundChainCanBeRead(string use, string expected)
    {
        string outcome = OnThread(256, () =>
        {
            var engine = new ScriptEngine(Options(ExecutionMode.Friendly, null));
            string script = "var f = function () {}; for (var i = 0; i < 100000; i++) f = f.bind(); " + use;
            try
            {
                return engine.Evaluate(script, "chain.js", Ct).ToString()!;
            }
            catch (JsException e)
            {
                Assert.NotEmpty(e.Report!.ToString()!);
                _ = e.Value.ToString();
                return "error";
            }
        });
        Assert.Equal(expected, outcome);
    }

    private static ScriptEngineOptions Options(ExecutionMode mode, IJsHost? host) => new()
    {
        Limits = new EngineLimits { WallClockMs = 3000, MaxAllocatedBytes = 256L << 20 },
        Mode = mode,
        Host = host,
    };

    private static InMemoryModuleHost Host(Dictionary<string, string> modules)
    {
        var host = new InMemoryModuleHost();
        foreach ((string name, string text) in modules)
        {
            host.Add(name, text);
        }

        return host;
    }

    private static string OnThread(int stackKb, Func<string> work)
    {
        string result = "";
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new InvalidOperationException(failure.Message, failure);
    }

    // Runs a script, or the graph's main module when there is no script, and says how it ended; then asks the engine to work again.
    private static string Evaluate(ScriptEngine engine, string? script)
    {
        string outcome = "ran";
        try
        {
            if (script is null)
            {
                engine.EvaluateModule("main", Ct);
            }
            else
            {
                engine.Evaluate(script, "chain.js", Ct);
            }
        }
        catch (JsException e)
        {
            outcome = "error " + e.Message.Split('\n')[0];
        }
        catch (Exception e) when (e.GetType().Name.EndsWith("LimitException", StringComparison.Ordinal))
        {
            // Limits are for the life of an engine: nothing more to ask of this one.
            return "limit";
        }
        catch (Exception e)
        {
            return "UNEXPECTED " + e.GetType().Name + " " + e.Message.Split('\n')[0];
        }

        try
        {
            string after = engine.Evaluate("[1, 2].map(x => x + 1).join()", cancellationToken: Ct).ToString()!;
            return after == "2,3" ? outcome : "UNEXPECTED afterwards: " + after;
        }
        catch (Exception e) when (e.GetType().Name.EndsWith("LimitException", StringComparison.Ordinal))
        {
            return outcome;
        }
        catch (Exception e)
        {
            return "UNEXPECTED afterwards: " + e.GetType().Name + " " + e.Message.Split('\n')[0];
        }
    }

    private static void RunTable(string log)
    {
        var gate = new Lock();
        void Write(string line)
        {
            lock (gate)
            {
                File.AppendAllText(log, line + "\n");
            }
        }

        void Run(IEnumerable<(string Name, int Links, int StackKb, ExecutionMode Mode)> cases, string tier)
        {
            Parallel.ForEach(
                cases,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8), CancellationToken = Ct },
                c =>
                {
                    string id = $"{c.Name} {c.Links} {c.StackKb}KB {c.Mode} {tier}";
                    Write("start " + id);
                    Func<int, Dictionary<string, string>>? graph = LongChainCases.Graphs.FirstOrDefault(g => g.Name == c.Name).Modules;
                    string script = graph is null ? LongChainCases.Script(LongChainCases.Scripts.First(s => s.Name == c.Name).Script, c.Links) : "";
                    string outcome = OnThread(c.StackKb, () => Evaluate(new ScriptEngine(Options(c.Mode, graph is null ? null : Host(graph(c.Links)))), graph is null ? script : null));
                    if (outcome.StartsWith("UNEXPECTED", StringComparison.Ordinal))
                    {
                        Write($"wrong {id}: {outcome}");
                    }

                    Write("end " + id);
                });
        }

        var interpreted = new List<(string, int, int, ExecutionMode)>();
        var compiled = new List<(string, int, int, ExecutionMode)>();
        foreach (string name in LongChainCases.Scripts.Select(s => s.Name))
        {
            interpreted.Add((name, 1000, 256, ExecutionMode.Fast));
            interpreted.Add((name, 20_000, 256, ExecutionMode.Fast));
            interpreted.Add((name, 20_000, 1024, ExecutionMode.Friendly));
            compiled.Add((name, 2000, 256, ExecutionMode.Fast));
        }

        foreach (string name in LongChainCases.Graphs.Select(g => g.Name))
        {
            interpreted.Add((name, 20_000, 256, ExecutionMode.Fast));
            interpreted.Add((name, 2000, 1024, ExecutionMode.Friendly));
        }

        Run(interpreted, "interpreted");

        // This process exists for the table, so the threshold for the second round can be set for all of it.
        ScriptEngine.DefaultCompileThreshold = 1;
        ScriptEngine.DefaultCompileInBackground = false;
        Run(compiled, "compiled");
        Write("done");
    }
}
