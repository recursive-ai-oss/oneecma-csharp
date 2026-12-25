using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A .NET function reached from script finds the promised stack free, however script recursed to get there: each case recurses as far as
/// it is allowed and calls a host function that uses that much at every level on the way. A broken promise is a stack overflow, which .NET
/// cannot catch, so the cases run in a second process of this test executable. Set <c>ONEECMA_STACK_SWEEP=full</c> for every thread size.
/// </summary>
public sealed class HostStackTests
{
    private const string LogVariable = "ONEECMA_TEST_HOST_STACK_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What a host function uses, by the size of the thread: what the documentation promises for the default limits.
    private static readonly (int ThreadKb, int HostKb)[] Quick = [(256, 64), (1024, 400), (1536, 512), (4096, 1024)];
    private static readonly (int ThreadKb, int HostKb)[] Full = [(256, 64), (512, 192), (1024, 400), (1536, 512), (2048, 1024), (4096, 1024), (8192, 1024), (16384, 1024)];

    // The script's way to recurse: "rec" is what f does to call itself. host() is called once at every level.
    private static readonly (string Name, string Rec)[] Forms =
    [
        ("plain", "f()"),
        ("method", "o.m()"),
        ("wide", "wide()"),
        ("for-each", "[1].forEach(f)"),
        ("map", "[1].map(f)"),
        ("sort", "[2,1].sort(function(){ if (!this.x) f(); return 0 })"),
        ("reduce", "[1,2].reduce(f)"),
        ("replace", "'a'.replace('a', f)"),
        ("replace-regexp", "'a'.replace(/a/, f)"),
        ("call", "f.call()"),
        ("apply", "f.apply(null, [])"),
        ("reflect-apply", "Reflect.apply(f, null, [])"),
        ("reflect-construct", "Reflect.construct(f, [])"),
        ("new", "new f()"),
        ("bound", "b()"),
        ("getter", "({ get a() { f() } }).a"),
        ("setter", "({ set a(v) { f() } }).a = 1"),
        ("to-string", "'' + { toString: f }"),
        ("value-of", "+{ valueOf: f }"),
        ("to-primitive", "`${ { [Symbol.toPrimitive]: f } }`"),
        ("to-json", "JSON.stringify({ toJSON: f })"),
        ("json-reviver", "JSON.parse('1', f)"),
        ("proxy-get", "new Proxy({}, { get: f }).x"),
        ("proxy-apply", "new Proxy(f, { apply: function(t) { t() } })()"),
        ("proxy-has", "'x' in new Proxy({}, { has: f })"),
        ("iterator", "[...{ [Symbol.iterator]() { f(); return [][Symbol.iterator]() } }]"),
        ("iterator-helper", "[1].values().map(f).toArray()"),
        ("generator", "(function*() { f() })().next()"),
        ("async", "(async function() { f() })()"),
        ("promise-executor", "new Promise(f)"),
        ("thenable", "Promise.resolve({ get then() { f() } })"),
        ("array-from", "Array.from([1], f)"),
        ("set-for-each", "new Set([1]).forEach(f)"),
        ("has-instance", "1 instanceof { [Symbol.hasInstance]: f }"),
        ("eval", "eval('f()')"),
        ("function-ctor", "Function('f', 'f()')(f)"),
        ("field", "new (class { x = f() })()"),
        ("tagged", "f``"),
        ("mixed", "d % 3 === 0 ? [1].forEach(f) : d % 3 === 1 ? f() : Reflect.apply(f, null, [])"),
        ("deep-then-built-ins", "d < 3000 ? f() : [1].forEach(f)"),
        ("wide-after-narrow", "d < 400 ? f() : wide()"),
        ("host-calls-back", "back(f)"),
        ("host-calls-back-for-each", "[1].forEach(function() { back(f) })"),
        ("host-constructor", "new Back(f)"),
        ("exported", "api.run(f)"),
        ("host-rethrows", "again(f)"),
        ("host-getter", "d % 2 ? f() : (holder.fn = f, holder.run)"),
    ];

    // Ways into host code other than a plain call, made at every level.
    private static readonly (string Name, string Call)[] Calls =
    [
        ("call", "host()"),
        ("via-built-in", "[1].forEach(host)"),
        ("accessor", "holder.value; holder.value = 1"),
        ("constructor", "new Host()"),
        ("comparator", "[2,1].sort(host)"),
        ("to-json", "JSON.stringify({ toJSON: host })"),
        ("proxy-trap", "new Proxy({}, { get: host }).x"),
    ];

    // A function with 300 locals takes several kilobytes of stack at each compiled level. It recurses on its own, or with something else
    // for the last levels.
    private static readonly (string Name, int Last, string Step)[] LargeFrames =
    [
        ("alone", 0, "w(n - 1)"),
        ("proxy-apply", 30, "new Proxy(w, {})(n - 1)"),
        ("proxy-apply", 118, "new Proxy(w, {})(n - 1)"),
        ("proxy-get", 100, "new Proxy({}, { get: function() { w(n - 1) } }).x"),
        ("getter", 100, "({ get a() { w(n - 1) } }).a"),
        ("for-each", 100, "[n - 1].forEach(w)"),
    ];

    // What makes each level large: many locals, many values waiting on the operand stack, or many arguments. "R" is the recursion.
    private static readonly (string Name, int Locals, string Call)[] FrameShapes =
    [
        ("locals300", 300, "R"),
        ("locals50", 50, "R"),
        ("nest200", 0, string.Concat(Enumerable.Repeat("(n+", 200)) + "R" + new string(')', 200)),
        ("nestcall100", 0, string.Concat(Enumerable.Repeat("id(n,n,n,", 100)) + "R" + new string(')', 100)),
    ];

    // What the default limits promise depends on the thread; a function that needs more asks for it.
    private static readonly (int HostKb, int? Reserve)[] LargeFrameHosts = [(100, null), (200, null), (400, null), (512, null), (700, null), (1024, null), (700, 1280 << 10), (1024, 1280 << 10)];

    // A thread measured for one engine's reserve is measured further for an engine that asks for more.
    // Nested far deeper than the thread holds: how many levels fit depends on how the runtime has compiled the serializer by now.
    [Fact]
    public void ARefusedCloneSaysThatTheStackRanOut()
    {
        string message = "";
        var thread = new Thread(
            () =>
            {
                var engine = new ScriptEngine();
                JsRealm realm = engine.MainRealm;
                realm.DefineData(realm.Global, "clone", JsValue.FromObject(realm.NewFunction("clone", 1, (_, args) => engine.Deserialize(engine.Serialize(args[0], new StructuredCloneOptions { MaxDepth = int.MaxValue })))));
                message = engine.Evaluate("var v = []; for (var i = 0; i < 200000; i++) v = [v]; try { clone(v); 'cloned' } catch (x) { x.message }", cancellationToken: CancellationToken.None).ToString()!;
            },
            1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Contains("Not enough stack left", message, StringComparison.Ordinal);
        Assert.DoesNotContain("MaxDepth", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALargerReserveIsMeasuredForOnAThreadAlreadyInUse()
    {
        string? result = null;
        var thread = new Thread(
            () =>
            {
                new ScriptEngine().Evaluate("1", cancellationToken: CancellationToken.None);
                var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 1_000_000, MaxCallDepth = 1_000_000, HostStackReserve = 4 << 20 } });
                // Three of the four megabytes, where the default would leave one. How deep script gets says nothing: Linux may give a
                // new thread the larger stack of one that has ended, and frames shrink as the runtime optimizes the engine.
                engine.SetProperty(engine.Global, "host", JsValue.FromObject(engine.MainRealm.NewFunction("host", 0, (_, _) =>
                {
                    Use(3 << 10);
                    return default;
                })));
                result = engine.ToDisplayString(engine.Evaluate(
                    "var m; function f() { try { [1].forEach(f) } catch (x) { if (!m) { m = x.name; host() } } } f(); m",
                    cancellationToken: CancellationToken.None));
            },
            8 << 20);
        thread.Start();
        thread.Join();
        Assert.Equal("RangeError", result);
    }

    [Fact]
    public async Task HostCodeFindsThePromisedStackAtEveryDepth()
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
                start.ArgumentList.Add(typeof(HostStackTests).Assembly.Location);
            }

            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(HostStackTests).FullName + "." + nameof(HostCodeFindsThePromisedStackAtEveryDepth));
            start.Environment[LogVariable] = log;
            start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
            using Process child = Process.Start(start)!;
            Task<string> output = child.StandardOutput.ReadToEndAsync(Ct);
            Task<string> errors = child.StandardError.ReadToEndAsync(Ct);
            await child.WaitForExitAsync(Ct);
            string[] lines = await File.ReadAllLinesAsync(log, Ct);
            string[] wrong = [.. lines.Where(l => l.StartsWith("wrong ", StringComparison.Ordinal))];
            Assert.True(wrong.Length == 0, string.Join('\n', wrong));
            string last = lines.LastOrDefault() ?? "";
            string text = await output + await errors;
            Assert.True(child.ExitCode == 0 && last == "done", $"The child process ended with {child.ExitCode} at: {last}\n{(text.Length > 4000 ? text[..4000] : text)}");
        }
        finally
        {
            File.Delete(log);
        }
    }

    private static void RunTable(string log)
    {
        void Write(string line) => File.AppendAllText(log, line + "\n");
        bool full = Environment.GetEnvironmentVariable("ONEECMA_STACK_SWEEP") == "full";
        foreach ((int threadKb, int hostKb) in full ? Full : Quick)
        {
            foreach (bool compiled in (bool[])[false, true])
            {
                string at = $"{threadKb}KB host={hostKb}KB {(compiled ? "compiled" : "interpreted")}";
                foreach ((string name, string rec) in Forms)
                {
                    Case($"{name} {at}", threadKb, hostKb, compiled, rec, "host()");
                }

                foreach ((string name, string call) in Calls)
                {
                    foreach (string rec in (string[])["f()", "[1].forEach(f)"])
                    {
                        Case($"{name} after {rec} {at}", threadKb, hostKb, compiled, rec, call);
                    }
                }
            }
        }

        foreach (int threadKb in full ? (int[])[256, 512, 1024, 1536, 2048, 4096, 8192, 16384] : [1536, 4096, 8192])
        {
            foreach ((int hostKb, int? reserve) in LargeFrameHosts)
            {
                // What a thread of this size cannot give is not asked of it.
                if (Math.Max(hostKb, 64) > Promised(threadKb, reserve))
                {
                    continue;
                }

                foreach (bool compiled in full ? (bool[])[false, true] : [true])
                {
                    foreach (((string name, int last, string step), (string frame, int locals, string call)) in
                        LargeFrames.SelectMany(f => FrameShapes.Where(s => full || f.Last == 0 || s.Locals == 300).Select(s => (f, s))))
                    {
                        string id = $"large-frames {frame} {name} last {last} {threadKb}KB host={hostKb}KB {(compiled ? "compiled" : "interpreted")}";
                        Write("start " + id);
                        string outcome = "";
                        var thread = new Thread(() => outcome = RunLargeFrames(step, last, locals, call, hostKb, reserve, compiled), threadKb * 1024);
                        thread.Start();
                        thread.Join();
                        Write((outcome == "ok" ? "" : "wrong ") + id + ": " + outcome);
                    }
                }
            }
        }

        // Nearly the whole default call depth with a getter of the host read at each level, on a large thread.
        foreach (bool compiled in (bool[])[false, true])
        {
            string id = $"large-frames locals100 to depth 9900 16384KB host=320KB {(compiled ? "compiled" : "interpreted")}";
            Write("start " + id);
            string outcome = "";
            var thread = new Thread(() => outcome = RunLargeFrames("w(n - 1)", 0, 100, "R", 320, null, compiled, 9900, "holder.value"), 16384 * 1024);
            thread.Start();
            thread.Join();
            Write((outcome == "ok" ? "" : "wrong ") + id + ": " + outcome);
        }

        foreach ((int threadKb, int hostKb) in full ? (((int, int)[])[(512, 192), (1024, 400), (1536, 512), (4096, 512), (8192, 512)]) : [(1024, 400), (1536, 512), (4096, 512)])
        {
            // The host first uses the engine from deep in its own code, then from a shallow point.
            foreach ((int entries, int leftKb) in ((int, int)[])[(1, 250), (2, 250), (3, 300), (8, 250), (2, 600)])
            {
                if (leftKb < threadKb)
                {
                    OnNewThread($"entered-deep-first {entries} entries with {leftKb}KB left {threadKb}KB host={hostKb}KB", threadKb, () =>
                    {
                        return RunDeepFirst(threadKb - leftKb, entries, hostKb);
                    });
                }
            }

            OnNewThread($"engine-in-engine {threadKb}KB host={hostKb}KB", threadKb, () => RunNested(hostKb));
            OnNewThread($"two-engines {threadKb}KB host={hostKb}KB", threadKb, () => RunPingPong(hostKb, "f()"));
            OnNewThread($"two-engines through built-ins {threadKb}KB host={hostKb}KB", threadKb, () => RunPingPong(hostKb, "[1].forEach(f)"));
        }

        Write("done");

        void OnNewThread(string id, int threadKb, Func<string> work)
        {
            if (Skipped(id))
            {
                return;
            }

            Write("start " + id);
            string outcome = "";
            var thread = new Thread(() => outcome = work(), threadKb * 1024);
            thread.Start();
            thread.Join();
            Write((outcome.StartsWith("ok", StringComparison.Ordinal) ? "" : "wrong ") + id + ": " + outcome);
        }

        static int Promised(int threadKb, int? reserve) => threadKb switch
        {
            256 => 64,
            512 => 192,
            1024 => 400,
            1536 => (reserve ?? 512 << 10) >> 10,
            _ => reserve >> 10 ?? 1024,
        };

        void Case(string id, int threadKb, int hostKb, bool compiled, string rec, string call)
        {
            if (Skipped(id))
            {
                return;
            }

            Write("start " + id);
            string outcome = "";
            var thread = new Thread(() => outcome = Run(rec, call, hostKb, compiled), threadKb * 1024);
            thread.Start();
            thread.Join();
            Write((outcome.StartsWith("ok ", StringComparison.Ordinal) ? "" : "wrong ") + id + ": " + outcome);
        }
    }

    // The deep entries are of the same engine, and nothing else enters an engine on the thread before the recursion.
    private static string RunDeepFirst(int heldKb, int entries, int hostKb)
    {
        // Set up on another thread: defining the host function enters the engine too.
        ScriptEngine engine = null!;
        var setup = new Thread(() =>
        {
            engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 1_000_000 }, ExplainErrors = false });
            engine.SetProperty(engine.Global, "host", JsValue.FromObject(engine.MainRealm.NewFunction("host", 0, (_, _) =>
            {
                Use(hostKb);
                return default;
            })));
        });
        setup.Start();
        setup.Join();
        EnterFromDeep(engine, heldKb, entries);
        return Ended(() => engine.Evaluate("function f() { try { [1].forEach(f) } catch (x) { if (!(x instanceof RangeError)) throw x } host() } f()", cancellationToken: CancellationToken.None));
    }

    // Enters an engine a few times with the host's own code holding that much of the stack.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int EnterFromDeep(ScriptEngine engine, int kilobytes, int entries)
    {
        Span<byte> block = stackalloc byte[896];
        block[kilobytes & 511] = 1;
        if (kilobytes > 1)
        {
            return EnterFromDeep(engine, kilobytes - 1, entries) + block[7];
        }

        for (int i = 0; i < entries; i++)
        {
            // With too little left the engine refuses, which is right; what matters is what the thread gives afterwards.
            try
            {
                engine.Evaluate("1", cancellationToken: CancellationToken.None);
            }
            catch (JsException e) when (e.Message.StartsWith("RangeError", StringComparison.Ordinal))
            {
            }
        }

        return block[5];
    }

    // A host function that runs script in a new engine, which is offered the same function.
    private static string RunNested(int hostKb)
    {
        int engines = 0;
        void Sandbox()
        {
            var engine = new ScriptEngine();
            engine.DefineGlobalFunction("sandbox", 0, (_, _) =>
            {
                Use(hostKb);
                if (engines++ < 4000)
                {
                    Sandbox();
                }

                return default;
            });
            engine.Evaluate("sandbox()", cancellationToken: CancellationToken.None);
        }

        string ended = Ended(Sandbox);
        return ended + " after " + engines + " engines";
    }

    // Two engines whose host functions call into each other, each using its stack first.
    private static string RunPingPong(int hostKb, string rec)
    {
        var first = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1 });
        var second = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1 });
        int calls = 0;
        JsValue resume = default;
        first.DefineGlobalFunction("ping", 1, (_, args) =>
        {
            Use(hostKb);
            resume = args[0];
            return calls++ < 4000 ? JsValue.FromNumber(second.Evaluate("pong()", cancellationToken: CancellationToken.None).AsNumber) : default;
        });
        second.DefineGlobalFunction("pong", 0, (_, _) =>
        {
            Use(hostKb);
            return first.MainRealm.Call(resume, default);
        });
        return Ended(() => first.Evaluate("function f() { try { ping(function() { " + rec + " }) } catch (x) { if (!(x instanceof RangeError)) throw x } return 1 } f()", cancellationToken: CancellationToken.None));
    }

    // A chain that stops in an error the application can catch is what is asked for.
    private static string Ended(Action run)
    {
        try
        {
            run();
            return "ok";
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            return "ok refused";
        }
    }

    // Hot first, so that the deep run is in compiled code from the start; then 997 calls deep, the host function at every level.
    private static string RunLargeFrames(string step, int last, int locals, string call, int hostKb, int? reserve, bool compiled, int depth = 997, string host = "host()")
    {
        var limits = new EngineLimits { MaxCallDepth = depth + 3, Fuel = long.MaxValue / 4, WallClockMs = 600_000, MaxAllocatedBytes = 1L << 40 };
        if (reserve is { } bytes)
        {
            limits.HostStackReserve = bytes;
        }

        long calls = 0;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            ExplainErrors = false,
            CompileHotCode = compiled,
            CompileThreshold = compiled ? 1 : 0,
            Limits = limits,
            Configure = e => Install(e, hostKb, () => calls++),
        });
        string other = last == 0 ? "w(n - 1)" : step;
        string plain = call.Replace("R", "w(n - 1)", StringComparison.Ordinal);
        string script = "function id(a, b, c, d) { return d }\nfunction w(n) { " + string.Concat(Enumerable.Range(0, locals).Select(i => $"var a{i} = n; "))
            + $"if (n > 0) {{ try {{ if (n <= {last}) {{ {other} }} else {{ {plain} }} }} catch (x) {{ if (!(x instanceof RangeError)) throw x }} }}"
            + " " + host + "; return n" + string.Concat(Enumerable.Range(0, locals).Select(i => $" + a{i}")) + " }\n"
            + "for (var i = 0; i < 50; i++) w(3); w(" + depth + "); 'ok'";
        try
        {
            string result = engine.Evaluate(script, cancellationToken: CancellationToken.None).ToString()!;
            return calls > 0 ? result : "no host call";
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            // An error the application catches is an allowed end.
            return calls > 0 ? "ok" : e.Message;
        }
    }

    private static bool Skipped(string id) =>
        Environment.GetEnvironmentVariable("ONEECMA_STACK_FILTER") is { } filter && !id.Contains(filter, StringComparison.Ordinal);

    private static string Run(string rec, string call, int hostKb, bool compiled)
    {
        long calls = 0;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            ExplainErrors = false,
            CompileHotCode = compiled,
            CompileThreshold = compiled ? 1 : 0,
            // The count of built-in re-entries is out of the way, so that the stack is what stops the recursion.
            Limits = new EngineLimits { MaxNativeDepth = 1_000_000, Fuel = long.MaxValue / 4, WallClockMs = 600_000, MaxAllocatedBytes = 1L << 40 },
            Configure = e => Install(e, hostKb, () => calls++),
        });

        // Recursion stops at the first refusal, or at a depth no thread here reaches through built-ins.
        string script = "var d = 0, max = 0, o = { m() { f() } }, refused = false;\n"
            + "function wide() { " + string.Concat(Enumerable.Range(0, 60).Select(i => $"var v{i} = d + {i}; ")) + "f(); return "
            + string.Join(" + ", Enumerable.Range(0, 60).Select(i => $"v{i}")) + " }\n"
            + "function f() { if (++d > max) max = d; try { if (d < 6000 && !refused) { " + rec + " } } catch (x) { if (!(x instanceof RangeError)) throw x; refused = true }\n"
            + "  try { " + call + " } catch (x) { if (!(x instanceof RangeError)) throw x } d-- }\n"
            + "var b = f.bind();\n"
            // Once with the stack free, so a host function can be called without any recursion; then deep; then deep again, which starts
            // from what the first time left behind.
            + "host(); f(); var first = max; d = 0; max = 0; refused = false; f(); first + ' ' + max";
        try
        {
            string depths = engine.Evaluate(script, cancellationToken: CancellationToken.None).ToString()!;
            return calls > 0 ? "ok " + depths : "no host call";
        }
        catch (Exception e)
        {
            // A promise that nothing handles carries the RangeError of the refused level out to the application, which may catch it.
            return e is JsException && calls > 0 && e.Message.Contains("Maximum call stack size exceeded", StringComparison.Ordinal)
                ? "ok refused"
                : e.GetType().Name + ": " + e.Message.Split('\n')[0];
        }
    }

    private static void Install(ScriptEngine engine, int hostKb, Action called)
    {
        JsRealm realm = engine.MainRealm;
        HostFunction host = (_, _) =>
        {
            called();
            Use(hostKb);
            return default;
        };
        realm.DefineData(realm.Global, "host", JsValue.FromObject(realm.NewFunction("host", 0, host)));
        realm.DefineData(realm.Global, "back", JsValue.FromObject(realm.NewFunction("back", 1, (_, args) =>
        {
            Use(16);
            return realm.Call(args[0], default);
        })));
        realm.DefineData(realm.Global, "Back", JsValue.FromObject(realm.NewConstructor("Back", 1, (args, _) =>
        {
            realm.Call(args[0], default);
            return JsValue.FromObject(realm.NewObject());
        }, out _)));
        realm.DefineData(realm.Global, "Host", JsValue.FromObject(realm.NewConstructor("Host", 0, (_, _) =>
        {
            called();
            Use(hostKb);
            return JsValue.FromObject(realm.NewObject());
        }, out _)));
        JsExports.InstallAll(realm);
        realm.DefineData(realm.Global, "api", realm.Wrap(new RecursionApi()));
        realm.DefineData(realm.Global, "again", JsValue.FromObject(realm.NewFunction("again", 1, (_, args) =>
        {
            try
            {
                return realm.Call(args[0], default);
            }
            catch (JsException)
            {
                Use(1);
                throw;
            }
        })));
        JsObject holder = realm.NewObject();
        realm.DefineAccessor(holder, "value", realm.NewFunction("value", 0, host), realm.NewFunction("value", 1, host));
        JsValue fn = default;
        realm.DefineAccessor(holder, "fn", null, realm.NewFunction("fn", 1, (_, args) =>
        {
            fn = args[0];
            return default;
        }));
        realm.DefineAccessor(holder, "run", realm.NewFunction("run", 0, (_, _) => realm.Call(fn, default)), null);
        realm.DefineData(realm.Global, "holder", JsValue.FromObject(holder));
    }

    // Takes kilobytes of stack, a kilobyte at a call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Use(int kilobytes)
    {
        Span<byte> block = stackalloc byte[896];
        block[kilobytes & 511] = 1;
        return kilobytes <= 1 ? block[5] : Use(kilobytes - 1) + block[7];
    }
}
