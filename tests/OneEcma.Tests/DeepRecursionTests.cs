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
        int[] sizes = [256, 1024, 16384];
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
        bool small = stackKb < 1024;
        if (parts.Length != 2 || parts[0] != "RangeError: Maximum call stack size exceeded")
        {
            write($"wrong {id}: {outcome}");
            return;
        }

        // What the reserve for host code leaves of the thread; a level through a host function takes several kilobytes.
        bool host = id.StartsWith("host", StringComparison.Ordinal) || id.StartsWith("export", StringComparison.Ordinal);
        if (!small && int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) < (host ? 25 : 100))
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
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 50 }, Configure = Install });
        var e = Assert.Throws<JsLimitException>(() => engine.Evaluate("var D = 0; " + form + " try { f() } catch (x) {}", cancellationToken: Ct));
        Assert.Equal(LimitKind.NativeDepth, e.Kind);
    }

    // A recording of an engine whose count was 120 by default, as released versions had it, replayed with today's limits.
    [Theory]
    [InlineData("function f() { [1].map(f) } f()")]
    [InlineData("function f() { [1].map(f) } try { f() } catch (x) {} 'caught'")]
    [InlineData("function f() { host(f) } try { f() } catch (x) {} 'caught'")]
    public void ARunThatEndedAtTheOldCountDivergesOrEndsTheSameWithoutIt(string script)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { MaxNativeDepth = 120 }, Configure = Install });
        Assert.Throws<JsLimitException>(() => engine.Evaluate(script, cancellationToken: Ct));
        ReplayResult same = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = new EngineLimits { MaxNativeDepth = 120 }, Configure = Install }, Ct);
        Assert.Null(same.Divergence);
        ReplayResult today = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Install }, Ct);
        Assert.NotNull(today.Divergence);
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
