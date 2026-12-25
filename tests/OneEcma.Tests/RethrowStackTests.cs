using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A run can end while script and .NET functions are nested in each other, and those functions may catch what passes and throw it again.
/// Handlers that did so within one .NET exception dispatch used to keep every earlier dispatch on the stack, until the process ended in a
/// stack overflow. Each case nests to one depth, ends the run one way, and lets the exception out through one kind of handler. A failure
/// is a dead process, so the cases run in a second process of this test executable.
/// Set <c>ONEECMA_STACK_SWEEP=full</c> for every depth of every case, <c>ONEECMA_STACK_SHARD=i/n</c> for a part of them and
/// <c>ONEECMA_STACK_FILTER</c> for the cases whose name contains the text.
/// </summary>
public sealed class RethrowStackTests
{
    private const string LogVariable = "ONEECMA_TEST_RETHROW_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What a .NET function does with what its call into the engine throws.
    private static readonly string[] Handlers =
        ["rethrow", "rethrow-variable", "dispatch-info", "log", "filter", "nested", "finally-throws", "using-throws", "wrap", "wrap-all", "replace-script-error", "none"];

    // How the .NET function calls back into the engine, and what script does between two of them.
    private static readonly string[] Paths =
    [
        "call", "engine-call", "evaluate", "get", "set", "construct", "to-number", "host-constructor", "exported", "async", "host-only", "host-accessor",
        "for-each", "getter", "proxy", "sort", "replace", "iterator", "to-primitive", "generator", "super", "await-getter", "await-thenable", "yield-star", "async-gen", "bound-chain", "compiled-loop", "job-callback", "async-function", "promise", "bound", "mixed",
    ];

    // How the run ends at the bottom.
    private static readonly string[] Ends =
        ["fuel", "allocation", "wall-clock", "terminate", "interrupt", "cancel", "native-depth", "throw", "host-throws", "fault", "out-of-memory", "stack", "return"];

    private static readonly int[] Sizes = [256, 512, 1024, 1536, 2048, 4096, 8192, 16384];

    // Leaving n levels must cost in proportion to n. Three times the depth allocates about three times as much; a boundary that copies
    // the stack trace gathered so far would make it about nine times.
    [Theory]
    [InlineData("call", "none")]
    [InlineData("call", "rethrow")]
    [InlineData("for-each", "none")]
    [InlineData("exported", "rethrow")]
    [InlineData("getter", "log")]
    public void LeavingADeepRecursionCostsInProportionToItsDepth(string path, string handler)
    {
        static long Allocated(string path, string handler, int depth)
        {
            long bytes = 0;
            string? wrong = null;
            bool reached = false;
            var thread = new Thread(
                () =>
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    wrong = Run(65536, false, 1, handler, path, "fuel", depth, out reached);
                    bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                },
                64 << 20);
            thread.Start();
            thread.Join();
            Assert.Null(wrong);
            Assert.True(reached);
            return bytes;
        }

        // A limit passes through every level, where the interpreter would throw a script error anew at each.
        Allocated(path, handler, 200);
        long small = Allocated(path, handler, 700);
        long large = Allocated(path, handler, 2100);
        if (large >= small * 5)
        {
            Assert.Fail($"{small:N0} bytes at 700 levels, {large:N0} at 2100");
        }
    }

    // A limit reached thousands of levels down ends the run in the time and memory that unwinding those levels takes.
    [Theory]
    [InlineData("for-each", "fuel")]
    [InlineData("for-each", "wall-clock")]
    [InlineData("getter", "terminate")]
    [InlineData("exported", "cancel")]
    public void ALimitThreeThousandLevelsDownEndsTheRunPromptly(string path, string end)
    {
        long bytes = 0;
        string? wrong = null;
        bool reached = false;
        var clock = new Stopwatch();
        var thread = new Thread(
            () =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                clock.Start();
                wrong = Run(65536, false, 1, "none", path, end, 3000, out reached);
                clock.Stop();
                bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            },
            64 << 20);
        thread.Start();
        thread.Join();
        Assert.Null(wrong);
        Assert.True(reached);
        if (bytes >= 400_000_000 || clock.Elapsed >= TimeSpan.FromSeconds(20))
        {
            Assert.Fail($"{bytes:N0} bytes and {clock.Elapsed.TotalSeconds:F1} s");
        }
    }

    [Fact]
    public async Task HandlersThatThrowAgainDoNotOverflowTheStack()
    {
        if (Environment.GetEnvironmentVariable(LogVariable) is { } childLog)
        {
            RunTable(childLog);
            return;
        }

        string log = Path.GetTempFileName();
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            start.ArgumentList.Add(typeof(RethrowStackTests).Assembly.Location);
        }

        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(RethrowStackTests).FullName + "." + nameof(HandlersThatThrowAgainDoNotOverflowTheStack));
        start.Environment[LogVariable] = log;
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        using Process child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(Ct);
        Task<string> errors = child.StandardError.ReadToEndAsync(Ct);
        await child.WaitForExitAsync(Ct);
        string[] lines = await File.ReadAllLinesAsync(log, Ct);
        File.Delete(log);
        string[] wrong = [.. lines.Where(l => l.StartsWith("wrong ", StringComparison.Ordinal)).Take(30)];
        Assert.True(wrong.Length == 0, string.Join('\n', wrong));
        string last = lines.LastOrDefault() ?? "";
        string text = await output + await errors;
        Assert.True(child.ExitCode == 0 && last.StartsWith("done", StringComparison.Ordinal), $"The child process ended with {child.ExitCode} at: {last}\n{(text.Length > 3000 ? text[..3000] : text)}");
    }

    private static void RunTable(string log)
    {
        bool full = Environment.GetEnvironmentVariable("ONEECMA_STACK_SWEEP") == "full";
        string? filter = Environment.GetEnvironmentVariable("ONEECMA_STACK_FILTER");
        string[] shard = (Environment.GetEnvironmentVariable("ONEECMA_STACK_SHARD") ?? "0/1").Split('/');
        int part = int.Parse(shard[0], System.Globalization.CultureInfo.InvariantCulture);
        int parts = int.Parse(shard[1], System.Globalization.CultureInfo.InvariantCulture);
        using var writer = new StreamWriter(log) { AutoFlush = true };
        int number = 0;
        long runs = 0;
        foreach ((string name, int kb, bool compiled, int limit, string handler, string path, string end) in Cases(full))
        {
            if (number++ % parts != part || (filter is not null && !name.Contains(filter, StringComparison.Ordinal)))
            {
                continue;
            }

            writer.WriteLine("start " + name);

            // Every depth up to where the run no longer gets to the bottom: past the engine's own bound, or out of stack. With no bound
            // of its own a large thread goes thousands of levels deep, and a run costs its depth, so the steps grow there.
            int past = 0;
            foreach (int depth in Depths(full, kb, limit))
            {
                bool reached = false;
                string? wrong = null;
                var thread = new Thread(() => wrong = Run(kb, compiled, limit, handler, path, end, depth, out reached), kb << 10);
                thread.Start();
                thread.Join();
                runs++;
                if (wrong is not null)
                {
                    writer.WriteLine($"wrong {name} depth={depth}: {wrong}");
                    break;
                }

                // Three in a row: a short wall clock can end one run early.
                past = reached ? 0 : past + 1;
                if (past == 3)
                {
                    break;
                }
            }
        }

        writer.WriteLine($"done {runs} runs");
    }

    private static IEnumerable<int> Depths(bool full, int kb, int limit)
    {
        if (!full)
        {
            // The depths around which released versions overflowed.
            // Under the default limits also far past 120, where released versions ended recursion through built-ins: now only the
            // stack, MaxCallDepth and what the run is billed bound it.
            return limit == 0 ? [30, 55, 80, 95, 105, 110, 118, 125, 200, 500, 1000] : [200, 500, 1000];
        }

        // Released versions overflowed on 1 to 2 MiB threads, at single depths: every one of them there. Elsewhere every third.
        int step = kb is 1024 or 1536 or 2048 ? 1 : 3;
        IEnumerable<int> near = Enumerable.Range(0, 130 / step).Select(i => 1 + (i * step));
        IEnumerable<int> beyond = Enumerable.Range(0, 110 / (7 * step)).Select(i => 131 + (i * 7 * step));
        // Both kinds of limits go as deep as the stack allows; with the default ones in longer steps, as their cases are many more.
        return near.Concat(beyond).Concat(limit == 0 ? [300, 450, 650, 900, 1300, 1900, 2700, 3900] : Enumerable.Range(1, 16).Select(i => 240 + (i * 241)));
    }

    // limit 0: the default limits; limit 1: a host that has lifted the engine's own counts, so that only the stack bounds the depth.
    private static IEnumerable<(string Name, int Kb, bool Compiled, int Limit, string Handler, string Path, string End)> Cases(bool full)
    {
        static (string, int, bool, int, string, string, string) Case(int kb, bool compiled, int limit, string handler, string path, string end) =>
            ($"{kb}KB {(compiled ? "compiled" : "interpreted")}{(limit == 0 ? "" : " unbounded")} {handler} {path} {end}", kb, compiled, limit, handler, path, end);

        if (!full)
        {
            foreach (int kb in (int[])[1024, 1536, 2048, 4096])
            {
                foreach (string handler in (string[])["rethrow", "log", "nested", "wrap-all"])
                {
                    foreach (string end in (string[])["fuel", "wall-clock"])
                    {
                        yield return Case(kb, false, 0, handler, "call", end);
                    }
                }

                foreach (string path in Paths)
                {
                    yield return Case(kb, true, 0, "rethrow", path, "fuel");
                }

                foreach (string end in Ends)
                {
                    yield return Case(kb, false, 0, "rethrow", "call", end);
                }
            }

            foreach (int kb in (int[])[512, 1024, 1536, 2048, 4096, 8192])
            {
                foreach (bool c in (bool[])[false, true])
                {
                    foreach (string path in (string[])["super", "await-getter", "await-thenable", "yield-star", "async-gen", "bound-chain", "compiled-loop", "job-callback"])
                    {
                        foreach (string end in (string[])["fuel", "wall-clock", "terminate", "cancel"])
                        {
                            yield return Case(kb, c, 0, "rethrow", path, end);
                        }

                        yield return Case(kb, c, 0, "log", path, "fuel");
                    }
                }
            }

            yield return Case(8192, false, 1, "rethrow", "call", "fuel");
            yield break;
        }

        // Every handler with every way to end; with the default limits also every path with every way to end and every handler.
        foreach (int kb in Sizes)
        {
            foreach (bool compiled in (bool[])[false, true])
            {
                foreach (int limit in (int[])[0, 1])
                {
                    if (limit == 1 && kb is not (1024 or 2048 or 8192 or 16384))
                    {
                        continue;
                    }

                    foreach (string handler in Handlers)
                    {
                        foreach (string end in Ends)
                        {
                            yield return Case(kb, compiled, limit, handler, "call", end);
                        }
                    }

                    foreach (string path in Paths.Skip(1))
                    {
                        // Runs thousands of levels deep are long: without the engine's counts the paths end at the fuel limit only.
                        foreach (string end in limit == 0 ? Ends : ["fuel"])
                        {
                            yield return Case(kb, compiled, limit, "rethrow", path, end);
                        }

                        foreach (string handler in limit == 0 ? Handlers.Skip(1) : [])
                        {
                            yield return Case(kb, compiled, limit, handler, path, "fuel");
                        }
                    }
                }
            }
        }
    }

    // Returns what was wrong, or null. reached says whether the bottom of the recursion was.
    private static string? Run(int kb, bool compiled, int limit, string handler, string path, string end, int depth, out bool reached)
    {
        var limits = new EngineLimits();
        if (limit == 1)
        {
            limits.MaxNativeDepth = 1_000_000;
            limits.MaxCallDepth = 1_000_000;
        }

        if (end == "fuel")
        {
            limits.Fuel = 200_000;
        }
        else if (end == "allocation")
        {
            limits.MaxAllocatedBytes = 8 << 20;
        }
        else if (end == "wall-clock")
        {
            // Thousands of levels need longer to get to the bottom.
            limits.WallClockMs = depth > 1000 ? 2000 : 40;

            // Far more steps than the time allows, so that an empty compiled loop does not reach the step limit first.
            limits.Fuel = long.MaxValue / 4;
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compiled, ExplainErrors = false });
        using var cancel = new CancellationTokenSource();
        var state = new State { Depth = depth };
        Install(engine, handler, path, state, cancel);
        string bottom = end switch
        {
            "fuel" or "wall-clock" => "for (;;) {}",
            "allocation" => "var a = []; for (;;) a.push('x'.repeat(100000) + a.length)",
            "terminate" => "stop(); for (;;) {}",
            "interrupt" => "interrupt(); for (;;) {}",
            "cancel" => "cancel(); for (;;) {}",
            "native-depth" => "(function n() { [1].forEach(n) })()",
            "throw" => "throw new TypeError('bottom')",
            "host-throws" => "hostThrows()",
            "fault" => "fault()",
            "out-of-memory" => "outOfMemory()",
            "stack" => "(function n() { n() })()",
            _ => "return 1",
        };
        string source = "var LEAF = function () { reached(); " + bottom + " };\n" + Script(path) + "\nstart()";
        Exception? thrown = null;
        try
        {
            engine.Evaluate(source, cancellationToken: cancel.Token);
        }
        catch (Exception e)
        {
            thrown = e;
        }

        reached = state.Reached;
        if (!reached || handler is "wrap" or "wrap-all" or "replace-script-error" or "finally-throws" or "using-throws" || path is "promise" or "async" or "async-function" or "await-getter" or "await-thenable" or "async-gen")
        {
            // The handler or the path turns what passes into something else; that the process is still here is the point.
            return null;
        }

        // What the application gets is what ended the run, whatever it passed through.
        bool right = end switch
        {
            "fuel" => thrown is JsLimitException { Kind: LimitKind.Fuel },
            "allocation" => thrown is JsLimitException { Kind: LimitKind.Memory },
            "wall-clock" => thrown is JsLimitException { Kind: LimitKind.WallClock },
            "terminate" => thrown is JsLimitException { Kind: LimitKind.Terminated },
            "interrupt" => thrown is JsLimitException { Kind: LimitKind.Terminated },
            "cancel" => thrown is OperationCanceledException,
            "native-depth" => thrown is JsLimitException { Kind: LimitKind.NativeDepth } || thrown is JsException,
            "fault" => thrown is InvalidOperationException or JsException,
            "out-of-memory" => thrown is JsLimitException { Kind: LimitKind.Memory } or JsException,
            "return" => thrown is null,
            _ => thrown is JsException,
        };
        return right ? null : $"ended with {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}";
    }

    private sealed class State
    {
        internal int Depth;
        internal int Level;
        internal bool Reached;
    }

    // start() begins the recursion; next(x) is how one level of script reaches the .NET function, which calls NEXT again.
    private static string Script(string path) => path switch
    {
        "call" or "engine-call" or "async" or "exported" => "function f() { down(f) } function start() { down(f) }",
        "evaluate" => "function f() { down() } function start() { down() }",
        "get" => "var o = { get x() { down(o) } }; function start() { down(o) }",
        "set" => "var o = { set x(v) { down(o) } }; function start() { down(o) }",
        "construct" => "function F() { down(F) } function start() { down(F) }",
        "to-number" => "var o = { valueOf() { down(o); return 1 } }; function start() { down(o) }",
        "host-constructor" => "function f() { new Down(f) } function start() { new Down(f) }",
        "host-only" => "function start() { down(down) }",
        "host-accessor" => "function start() { holder.value }",
        "for-each" => "function f() { down(g) } function g() { [1].forEach(f) } function start() { down(g) }",
        "getter" => "var o = { get x() { down(g) } }; function g() { o.x } function start() { down(g) }",
        "proxy" => "var p = new Proxy({}, { get() { down(g) } }); function g() { p.x } function start() { down(g) }",
        "sort" => "function g() { [2, 1].sort(function () { down(g); return 0 }) } function start() { down(g) }",
        "replace" => "function g() { 'a'.replace('a', function () { down(g) }) } function start() { down(g) }",
        "iterator" => "function g() { [...{ [Symbol.iterator]() { down(g); return [][Symbol.iterator]() } }] } function start() { down(g) }",
        "to-primitive" => "function g() { +{ valueOf() { down(g); return 1 } } } function start() { down(g) }",
        "generator" => "function* gen() { down(g) } function g() { gen().next() } function start() { down(g) }",
        "async-function" => "function g() { (async function () { down(g) })() } function start() { down(g) }",
        "promise" => "function g() { new Promise(function () { down(g) }) } function start() { down(g) }",
        "super" => "class B { constructor(f) { down(f) } } class D extends B { constructor(f) { super(f) } } function g() { new D(g) } function start() { down(g) }",
        "await-getter" => "function g() { var p = Promise.resolve(); Object.defineProperty(p, 'constructor', { get() { down(g); return Promise } }); (async function () { await p })() } function start() { down(g) }",
        "await-thenable" => "function g() { (async function () { await { get then() { down(g) } } })() } function start() { down(g) }",
        "yield-star" => "function g() { (function* () { yield* { [Symbol.iterator]() { down(g); return [1][Symbol.iterator]() } } })().next() } function start() { down(g) }",
        "async-gen" => "async function* a() { down(g) } function g() { a().next() } function start() { down(g) }",
        "bound-chain" => "var b = down.bind(null).bind(null).bind(null); function g() { b(g) } function start() { b(g) }",
        "compiled-loop" => "function h(f) { down(f) } function m(f) { h(f) } function g() { m(g) } for (var i = 0; i < 20000; i++) m(function () {}); function start() { down(g) }",
        "job-callback" => "function g() { Promise.resolve().then(function () {}); down(g) } function start() { down(g) }",
        "bound" => "function g() { b() } var b = (function () { down(g) }).bind(); function start() { down(g) }",
        _ => "var n = 0, o = { get x() { down(g) } }, p = new Proxy({}, { get() { down(g) } });\n"
            + "function g() { switch (n++ % 6) { case 0: return [1].forEach(function () { down(g) }); case 1: return o.x; case 2: return p.x; case 3: return down(g); case 4: return down(g); default: return Reflect.apply(down, null, [g]) } }\n"
            + "function start() { down(g) }",
    };

    private static void Install(ScriptEngine engine, string handler, string path, State state, CancellationTokenSource cancel)
    {
        JsRealm realm = engine.MainRealm;
        void Define(string name, HostFunction function) => realm.DefineData(realm.Global, name, JsValue.FromObject(realm.NewFunction(name, 1, function)));

        // One level: the .NET function either reaches the bottom or calls back into the engine, under the handler.
        JsValue Level(Func<JsValue> into) => Handle(handler, () =>
        {
            if (++state.Level >= state.Depth)
            {
                return realm.Call(realm.Get(realm.Global, "LEAF"), default);
            }

            return into();
        });

        HostFunction down = null!;
        down = (_, args) =>
        {
            JsValue x = args.Length > 0 ? args[0] : default;
            switch (path)
            {
                case "engine-call":
                    return Level(() => engine.Call(x, default));
                case "evaluate":
                    return Level(() => engine.Evaluate("down()", cancellationToken: CancellationToken.None));
                case "get":
                    return Level(() => realm.Get(x.AsObject!, "x"));
                case "set":
                    return Level(() =>
                    {
                        realm.Set(x.AsObject!, "x", default);
                        return default;
                    });
                case "construct":
                    return Level(() => realm.Construct(x));
                case "to-number":
                    return Level(() => JsValue.FromNumber(realm.ToNumber(x)));
                case "host-only":
                    return Level(() => realm.Call(x, default, x));
                case "async":
                    // The part before the first await runs inside the script's call.
                    async Task Body()
                    {
                        Level(() => realm.Call(x, default));
                        await Task.CompletedTask;
                    }

                    return JsMarshal.FromTask(realm, "down", Body);
                default:
                    return Level(() => realm.Call(x, default));
            }
        };

        Define("down", down);
        JsObject constructor = realm.NewConstructor("Down", 1, (args, _) =>
        {
            JsValue x = args[0];
            Level(() => realm.Call(x, default));
            return JsValue.FromObject(realm.NewObject());
        }, out _);
        realm.DefineData(realm.Global, "Down", JsValue.FromObject(constructor));
        if (path == "exported")
        {
            // Replaces "down" with a generated binding that hands the script function over as a delegate.
            JsExports.InstallAll(realm);
            realm.DefineData(realm.Global, "api", realm.Wrap(new RethrowApi { Run = next => Level(() =>
            {
                next();
                return default;
            }) }));
            engine.Evaluate("var down = function (f) { api.down(f) }", cancellationToken: CancellationToken.None);
        }

        if (path == "host-accessor")
        {
            JsObject holder = realm.NewObject();
            realm.DefineData(realm.Global, "holder", JsValue.FromObject(holder));
            realm.DefineAccessor(holder, "value", realm.NewFunction("value", 0, (_, _) => Level(() => realm.Get(holder, "value"))), null);
        }

        Define("reached", (_, _) =>
        {
            state.Reached = true;
            return default;
        });
        Define("stop", (_, _) =>
        {
            engine.Terminate();
            return default;
        });
        Define("interrupt", (_, _) =>
        {
            engine.Interrupt();
            return default;
        });
        Define("cancel", (_, _) =>
        {
            cancel.Cancel();
            return default;
        });
        Define("hostThrows", (_, _) => throw new FormatException("the host's own"));

        // Built-ins of the test that fail as a fault in the engine or an exhausted heap would.
        Realm inner = realm.Inner;
        inner.Global.DefineDirect("fault", JsValue.FromObject(inner.Fn("fault", 0, (_, _, _) => throw new InvalidOperationException("forced"))), PropFlags.Hidden);
        inner.Global.DefineDirect("outOfMemory", JsValue.FromObject(inner.Fn("outOfMemory", 0, (_, _, _) => throw new InsufficientMemoryException("forced"))), PropFlags.Hidden);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue Handle(string handler, Func<JsValue> call)
    {
        switch (handler)
        {
            case "rethrow":
                try
                {
                    return call();
                }
                catch
                {
                    throw;
                }

            case "rethrow-variable":
                try
                {
                    return call();
                }
                catch (Exception e)
                {
#pragma warning disable CA2200 // Losing the stack trace is what some applications do.
                    throw e;
#pragma warning restore CA2200
                }

            case "dispatch-info":
                try
                {
                    return call();
                }
                catch (Exception e)
                {
                    ExceptionDispatchInfo.Capture(e).Throw();
                    throw;
                }

            case "log":
                try
                {
                    return call();
                }
                catch (Exception e)
                {
                    _ = e.ToString();
                    _ = (e as JsException)?.Report?.ToString();
                    throw;
                }

            case "filter":
                try
                {
                    return call();
                }
                catch (Exception e) when (e.Message.Length >= 0)
                {
                    throw;
                }

            case "nested":
                try
                {
                    try
                    {
                        try
                        {
                            return call();
                        }
                        catch
                        {
                            throw;
                        }
                    }
                    catch (Exception e) when (e.Message.Length >= 0)
                    {
                        throw;
                    }
                }
                catch
                {
                    throw;
                }

            case "finally-throws":
                bool done = false;
                try
                {
                    JsValue result = call();
                    done = true;
                    return result;
                }
                finally
                {
                    if (!done)
                    {
#pragma warning disable CA2219 // An application that does this exists.
                        throw new InvalidOperationException("from finally");
#pragma warning restore CA2219
                    }
                }

            case "using-throws":
                var closer = new Closer();
                using (closer)
                {
                    JsValue result = call();
                    closer.Done = true;
                    return result;
                }

            case "wrap":
                try
                {
                    return call();
                }
                catch (Exception e) when (e is not (JsLimitException or OperationCanceledException))
                {
                    throw new InvalidOperationException("wrapped", e);
                }

            case "wrap-all":
                try
                {
                    return call();
                }
                catch (Exception e)
                {
                    throw new InvalidOperationException("wrapped", e);
                }

            case "replace-script-error":
                try
                {
                    return call();
                }
                catch (JsException e)
                {
                    throw new JsException(e.Value);
                }

            default:
                return call();
        }
    }

    private sealed class Closer : IDisposable
    {
        internal bool Done;

        public void Dispose()
        {
            if (!Done)
            {
                throw new InvalidOperationException("from Dispose");
            }
        }
    }
}

/// <summary>An exported method that hands the script function it is given to the test.</summary>
[JsExport]
public sealed class RethrowApi
{
    internal Action<Action>? Run;

    /// <summary>Calls <paramref name="next"/>, under the test's handler.</summary>
    public void Down(Action next) => Run!(next);
}
