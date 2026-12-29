using System.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Recursion through built-ins, accessors and constructors ends in the RangeError recursion between script functions ends in, as deep
/// as the thread's stack allows, and a replay on another thread ends at the same level. The table runs in a second process of this test
/// executable, so that a form that exhausted a stack would fail one test only.
/// </summary>
public sealed class DeepRecursionTests
{
    private const string LogVariable = "ONEECMA_TEST_DEEP_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each defines f, which calls itself through something other than a plain call and counts its levels in D.
    private static readonly (string Name, string Source)[] Forms =
    [
        ("map", "function f() { D++; [1].map(f) }"),
        ("forEach", "function f() { D++; [1].forEach(f) }"),
        ("sort", "function f() { D++; [2, 1].sort(f) }"),
        ("reduce", "function f() { D++; [1, 2].reduce(f) }"),
        ("call", "function f() { D++; f.call(null) }"),
        ("apply", "function f() { D++; f.apply(null, []) }"),
        ("reflect-apply", "function f() { D++; Reflect.apply(f, null, []) }"),
        ("reflect-construct", "function f() { D++; Reflect.construct(f, []) }"),
        ("new", "function f() { D++; new f() }"),
        ("field", "class C { x = (D++, new C()) } function f() { new C() }"),
        ("getter", "var o = { get x() { D++; return o.x } }; function f() { o.x }"),
        ("setter", "var o = { set x(v) { D++; o.x = v } }; function f() { o.x = 1 }"),
        ("to-string", "var o = { toString() { D++; return '' + o } }; function f() { '' + o }"),
        ("to-json", "var o = { toJSON() { D++; return JSON.stringify(o) } }; function f() { JSON.stringify(o) }"),
        ("replace", "function f() { D++; 'a'.replace('a', f) }"),
        ("eval", "function f() { D++; eval('f()') }"),
        ("generator", "function* g() { D++; for (var x of g()) {} } function f() { g().next() }"),
        ("spread", "var o = { [Symbol.iterator]() { D++; return [...o] } }; function f() { [...o] }"),
        ("array-from", "function f() { D++; Array.from([1], f) }"),
        ("proxy", "var p = new Proxy({}, { get() { D++; return p.x } }); function f() { p.x }"),
        ("bound", "var h; function f() { D++; [1].map(h) } h = f.bind()"),
        ("host", "function f() { D++; host(f) }"),
        ("host-in-for-each", "function f() { D++; [1].forEach(function() { host(f) }) }"),
        ("host-of-built-in", "function f() { D++; host(() => Reflect.apply(f, null, [])) }"),
        ("host-getter", "var o = { get x() { D++; return read(o) } }; function f() { read(o) }"),
        ("host-proxy", "var p = new Proxy({}, { get() { D++; return read(p) } }); function f() { read(p) }"),
        ("host-constructor", "function f() { D++; make(f) }"),
        ("exported", "function f() { D++; api.run(f) }"),
        ("exported-and-host", "function f() { D++; api.run(() => host(f)) }"),
    ];

    // The recursion, the recursion again from a catch and a finally on the way out, and the depth reached.
    private static string Script(string form) =>
        "var D = 0, out;\n" + form + "\n"
        + "try { f(); out = 'returned' } catch (e) { out = e.name + ': ' + e.message }\n"
        + "var first = D, again = 0;\n"
        + "function retry() { try { f() } catch (e) { if (again++ < 2) retry(); else try { f() } catch (x) {} } finally { if (again++ < 4) try { f() } catch (x) {} } }\n"
        + "try { retry() } catch (e) {}\n"
        + "out + '|' + first";

    [Fact]
    public async Task RecursionThroughBuiltInsIsCatchableAtAnyStackSizeAndReplays()
    {
        if (Environment.GetEnvironmentVariable(LogVariable) is { } childLog)
        {
            RunTable(childLog);
            return;
        }

        string log = Environment.GetEnvironmentVariable("ONEECMA_TEST_DEEP_KEEP") ?? Path.GetTempFileName();
        await File.WriteAllTextAsync(log, "", Ct);
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            start.ArgumentList.Add(typeof(DeepRecursionTests).Assembly.Location);
        }

        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(DeepRecursionTests).FullName + "." + nameof(RecursionThroughBuiltInsIsCatchableAtAnyStackSizeAndReplays));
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

    private static void RunTable(string log)
    {
        void Write(string line) => File.AppendAllText(log, line + "\n");
        // 0 is the size the system gives a new thread
        int[] sizes = [256, 1024, 0, 16384];
        foreach (bool compiled in (bool[])[false, true])
        {
            foreach (int stackKb in sizes)
            {
                foreach ((string name, string form) in Forms)
                {
                    string id = $"{name} {stackKb}KB {(compiled ? "compiled" : "interpreted")}";
                    Write("start " + id);
                    Run(Write, id, Script(form), stackKb, compiled);
                }
            }
        }

        Write("done");
    }

    private static void Run(Action<string> write, string id, string script, int stackKb, bool compiled)
    {
        ScriptEngine? engine = null;
        var clock = Stopwatch.StartNew();
        string outcome = OnThread(stackKb, () =>
        {
            engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = new EngineLimits { MaxCallDepth = 3000 }, Configure = Install });
            return engine.Evaluate(script, cancellationToken: CancellationToken.None).ToString()!;
        });
        write($"depth {id} {outcome} {clock.ElapsedMilliseconds}ms");
        string[] parts = outcome.Split('|');
        bool small = stackKb is > 0 and < 1024;
        if (parts.Length != 2 || parts[0] != "RangeError: Maximum call stack size exceeded")
        {
            write($"wrong {id}: {outcome}");
            return;
        }

        // Only that recursion is not cut off absurdly early: how much stack a level takes depends on how far the runtime has optimized
        // the engine by then, which on a busy machine can be hardly at all.
        int least = stackKb >= 16384 ? 200 : 8;
        if (!small && int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) < least)
        {
            write($"wrong {id}: only {parts[1]} levels");
        }

        if (!engine!.RecordLog.IsReplayable)
        {
            write($"wrong {id}: {engine.RecordLog.NotReplayableReason}");
            return;
        }

        // On a thread with less stack than the run had, and on one with more.
        foreach (int replayKb in (int[])[256, 32768])
        {
            string replayed = OnThread(replayKb, () =>
            {
                ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = new EngineLimits { MaxCallDepth = 3000 }, Configure = Install }, CancellationToken.None);
                return r.Divergence ?? r.Value.ToString()!;
            });
            if (replayed != outcome)
            {
                write($"wrong {id}: replay on {replayKb}KB gave {replayed}");
            }
        }
    }

    private static string OnThread(int stackKb, Func<string> work)
    {
        string result = "";
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    result = e.GetType().Name + ": " + e.Message.Split('\n')[0];
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        return result;
    }

    /// <summary>Host functions that call back into script, and an exported class whose method does.</summary>
    internal static void Install(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        void Define(string name, HostFunction function) => realm.DefineData(realm.Global, name, JsValue.FromObject(realm.NewFunction(name, 1, function)));
        Define("host", (_, a) => realm.Call(a[0], default));
        Define("read", (_, a) => realm.Get(a[0].AsObject!, "x"));
        Define("make", (_, a) => realm.Construct(a[0]));
        JsExports.InstallAll(realm);
        realm.DefineData(realm.Global, "api", realm.Wrap(new RecursionApi()));
    }

    [Theory]
    [InlineData(256)]
    [InlineData(1024)]
    [InlineData(0)]
    [InlineData(16384)]
    public void AHostFunctionThatRecursesGetsARangeErrorAndTheEngineGoesOn(int stackKb)
    {
        string outcome = OnThread(stackKb, () =>
        {
            var engine = new ScriptEngine();
            engine.DefineGlobalFunction("host", 1, (_, a) => engine.MainRealm.Call(a[0], JsValue.Undefined));
            string first = engine.Evaluate("var d = 0; function f() { d++; host(f) } try { f() } catch (e) { e.name }", cancellationToken: CancellationToken.None).ToString()!;
            return first + " " + engine.Evaluate("host(() => [1, 2].map(x => x + 1).join())", cancellationToken: CancellationToken.None);
        });
        Assert.Equal("RangeError 2,3", outcome);
    }

    // No script frame anywhere: a host function that is handed itself recurses in .NET and the engine alone.
    [Fact]
    public void AHostFunctionHandedItselfEndsInARangeError()
    {
        var engine = new ScriptEngine();
        engine.DefineGlobalFunction("self", 1, (_, a) => engine.MainRealm.Call(a[0], JsValue.Undefined, a[0]));
        Assert.Equal("RangeError", engine.Evaluate("try { self(self) } catch (e) { e.name }", cancellationToken: Ct).ToString());
    }

    [Theory]
    [InlineData("function f() { D++; [1].map(f) }")]
    [InlineData("function f() { D++; host(f) }")]
    [InlineData("function f() { D++; api.run(f) }")]
    public void AHostsOwnNativeDepthStillEndsTheRun(string form)
    {
        // On a thread with room for the count whatever the system's default is.
        string outcome = OnThread(16384, () =>
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 50 }, Configure = Install });
            try
            {
                return engine.Evaluate("var D = 0; " + form + " try { f() } catch (x) {}", cancellationToken: CancellationToken.None).ToString()!;
            }
            catch (JsLimitException e)
            {
                return e.Kind.ToString();
            }
        });
        Assert.Equal(nameof(LimitKind.NativeDepth), outcome);
    }

    // A recording of an engine whose count was 120 by default, as released versions had it, replayed with today's limits.
    [Theory]
    [InlineData("function f() { [1].map(f) } f()")]
    [InlineData("function f() { [1].map(f) } try { f() } catch (x) {} 'caught'")]
    [InlineData("function f() { host(f) } try { f() } catch (x) {} 'caught'")]
    public void ARunThatEndedAtTheOldCountDivergesOrEndsTheSameWithoutIt(string script)
    {
        // The count must be what ends the run, so the recording needs a thread with room for 120 levels whatever the system gives a
        // thread by default. What the replay's thread has must not matter.
        ScriptEngine? engine = null;
        string recorded = OnThread(16384, () =>
        {
            engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { MaxNativeDepth = 120 }, Configure = Install });
            return engine.Evaluate(script, cancellationToken: CancellationToken.None).ToString()!;
        });
        Assert.StartsWith(nameof(JsLimitException), recorded, StringComparison.Ordinal);
        foreach (int replayKb in (int[])[256, 16384])
        {
            string Replayed(EngineLimits limits) => OnThread(replayKb, () =>
                ScriptEngine.Replay(engine!.RecordLog, new ReplayOptions { Limits = limits, Configure = Install }, CancellationToken.None).Divergence ?? "same");
            Assert.Equal("same", Replayed(new EngineLimits { MaxNativeDepth = 120 }));
            Assert.NotEqual("same", Replayed(new EngineLimits()));
        }
    }

    // How deep such a recursion goes before the stack ends it differs between the tiers, as their frames do. Script sees the same
    // error either way, and each recording replays to what it recorded.
    [Theory]
    [InlineData("function down(n) { return n === 0 ? 0 : 1 + [n - 1].map(down1)[0] } function down1(n) { return down(n) } var f = () => down(100000)")]
    [InlineData("class A { constructor(n) { if (n > 0) this.next = new B(n - 1) } } class B extends A {} var f = () => new B(100000)")]
    public void RecursionTheStackEndsIsTheSameErrorInBothTiers(string setup)
    {
        foreach (int stackKb in (int[])[1024, 8192])
        {
            foreach (int threshold in (int[])[0, 1, 17])
            {
                ScriptEngine? engine = null;
                string outcome = OnThread(stackKb, () =>
                {
                    engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, CompileHotCode = threshold > 0, CompileThreshold = threshold });
                    return engine.Evaluate(setup + "; try { f(); 'returned' } catch (e) { e.name + ': ' + e.message }", cancellationToken: CancellationToken.None).ToString()!;
                });
                Assert.Equal("RangeError: Maximum call stack size exceeded", outcome);
                ReplayResult replay = ScriptEngine.Replay(engine!.RecordLog, new ReplayOptions { Trace = false }, Ct);
                Assert.Null(replay.Divergence);
                Assert.Equal(outcome, replay.Value.ToString());
            }
        }
    }

    [Fact]
    public void AnUncaughtOneIsExplained()
    {
        var engine = new ScriptEngine();
        var e = Assert.Throws<JsException>(() => engine.Evaluate("function f() { [1].forEach(f) }\nf();", "deep.js", Ct));
        Assert.Equal("RangeError", e.Report!.Kind);
        Assert.DoesNotContain("explanation unavailable", e.Report.ToString(), StringComparison.Ordinal);
    }
}

/// <summary>An exported method that calls the script function it is given.</summary>
[JsExport]
public sealed class RecursionApi
{
    /// <summary>Calls <paramref name="next"/>.</summary>
    public void Run(Action next)
    {
        Calls++;
        next?.Invoke();
    }

    /// <summary>How often <see cref="Run"/> was called.</summary>
    public int Calls { get; private set; }
}
