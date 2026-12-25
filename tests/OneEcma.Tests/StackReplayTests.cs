using System.Diagnostics;
using System.Globalization;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A run that the stack ended replays to the same end, whatever the thread of the replay: each program recurses through built-ins and
/// the engine's shorter ways around them, catches the RangeError where it arrives, and counts how far it came. The table runs in a
/// second process of this test executable, so that a form that exhausted a stack would fail one test only.
/// </summary>
public sealed class StackReplayTests
{
    private const string LogVariable = "ONEECMA_TEST_STACK_REPLAY_LOG";

    // What each level does before it recurses: ways of the engine that ask for stack, or go around a call that would.
    private static readonly string[] Steps =
    [
        "var [a, b] = [1, 2]",
        "var [...a] = [1, 2]; var b = [...a, ...[3]]",
        "for (var x of [1, 2]) { var [y] = [x] }",
        "var a = Math.max(...[1, 2]); var b = Math.max.apply(null, [1, 2])",
        "var a = '' + [1, [2]]; var b = `${{ toString() { return 's' } }}`",
        "var a = shared.x + [1].length; var b = [] instanceof Array",
        "var a = JSON.parse(JSON.stringify([{ t: { toJSON() { return 1 } } }]), (k, v) => v)",
        "var a = 'aa'.replace(/a/g, () => 'b') + /(?<n>x)/.exec('x').groups.n",
        "var a = [2, 1].toSorted((p, q) => p - q); var b = new Set([1]).union(new Set([2])).size",
        "var a = [1].values().map(v => v).filter(v => v).toArray(); var b = Object.fromEntries([['k', 1]])",
        "var a = eval('[1]'); var b = new Proxy({}, { get: () => 1 }).p",
        "var a = Reflect.get({ get g() { return 1 } }, 'g'); var b = [...new Map([[1, 2]])]",
    ];

    // How each level recurses.
    private static readonly string[] Calls =
    [
        "f()",
        "[1].map(f)",
        "var [p, q] = [[1].forEach(f), 2]",
        "f.call(null)",
        "f.apply(null, [...[]])",
        "Reflect.apply(f, null, [])",
        "new f()",
        "o.x",
        "o.x = 1",
        "'' + o",
        "p.x",
        "h()",
        "[2, 1].sort(f)",
        "Array.from([1], f)",
        "'a'.replace('a', f)",
        "eval('f()')",
        "for (var v of g()) {}",
        "var [z] = g()",
        "[...i]",
        "var [w] = i",
        "x instanceof k",
        "JSON.stringify(o)",
        "[o].join()",
        "new Promise(f)",
        "af()",
        "ag().next()",
        "Promise.resolve({ then: D < 100 ? f : 0 })",
        "new B()",
        "host(f)",
        "host(() => { var [c] = [3]; f() })",
        "keys(o); read(o)",
        "text(o); host(f)",
        "peek(f)",
        "peek(() => { var [c] = [3]; peek(f) })",
    ];

    private const string Setup =
        "var D = 0, E = 0, shared = { get x() { return 1 } };\n"
        + "var o = { get x() { return f() }, set x(v) { f() }, toString() { f(); return '' }, toJSON() { f() } };\n"
        + "var p = new Proxy({}, { get() { return f() } }), h = f.bind(), x = {}, k = { [Symbol.hasInstance]: f };\n"
        + "var i = { [Symbol.iterator]() { f(); return [1][Symbol.iterator]() } };\n"
        + "function* g() { f(); yield 1 }\n"
        + "async function af() { f() } async function* ag() { f() }\n"
        + "class A { y = f() } class B extends A { constructor(...r) { super(...r) } }\n";

    private static string Script(string step, string call) =>
        Setup + "function f() { D++; try { " + step + "; E++; " + call + " } catch (e) { E += 1000000 } }\nf();";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ARunTheStackEndedReplaysTheSameOnAnyThread(int part)
    {
        if (Environment.GetEnvironmentVariable(LogVariable) is { } childLog)
        {
            if (childLog.EndsWith("." + part, StringComparison.Ordinal))
            {
                RunTable(childLog, part);
            }

            return;
        }

        string log = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + "." + part);
        await File.WriteAllTextAsync(log, "", TestContext.Current.CancellationToken);
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            start.ArgumentList.Add(typeof(StackReplayTests).Assembly.Location);
        }

        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(StackReplayTests).FullName + "." + nameof(ARunTheStackEndedReplaysTheSameOnAnyThread));
        start.Environment[LogVariable] = log;
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        using Process child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await child.WaitForExitAsync(TestContext.Current.CancellationToken);
        string[] lines = await File.ReadAllLinesAsync(log, TestContext.Current.CancellationToken);
        string[] wrong = [.. lines.Where(l => l.StartsWith("wrong ", StringComparison.Ordinal))];
        Assert.True(wrong.Length == 0, wrong.Length + " wrong\n" + string.Join('\n', wrong.Take(60)));
        string last = lines.LastOrDefault() ?? "";
        string text = await output + await errors;
        Assert.True(child.ExitCode == 0 && last.StartsWith("done", StringComparison.Ordinal), $"The child process ended with {child.ExitCode} at: {last}\n{(text.Length > 4000 ? text[..4000] : text)}");
    }

    private static void RunTable(string log, int part)
    {
        void Write(string line)
        {
            lock (Calls)
            {
                File.AppendAllText(log, line + "\n");
            }
        }

        // Every call with several of the steps, so that each step meets many calls, on sizes that move where the stack ends.
        int[] sizes = [600, 1024, 1700, 4096];
        int cases = 0, replays = 0, unreplayable = 0;
        Parallel.For(0, Calls.Length * 6, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            int c = n / 6;
            string step = Steps[((n % 6 * 2) + c + part) % Steps.Length];
            string script = Script(step, Calls[c]);
            bool compiled = ((n + part) & 1) == 0;
            int size = sizes[(c + (n % 6) + part) % sizes.Length];
            string id = $"'{step}' then '{Calls[c]}' {size}KB {(compiled ? "compiled" : "interpreted")}";
            ScriptEngine? engine = null;
            string outcome = OnThread(size, () =>
            {
                engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = Limits(), Configure = Install });
                engine.Evaluate(script, cancellationToken: CancellationToken.None);
                return engine.Evaluate("D + ' ' + E", cancellationToken: CancellationToken.None).ToString()!;
            });
            Interlocked.Increment(ref cases);
            if (!outcome.Contains(' ', StringComparison.Ordinal) || !char.IsAsciiDigit(outcome[0]))
            {
                Write($"wrong {id}: {outcome}");
                return;
            }

            if (!engine!.RecordLog.IsReplayable)
            {
                Interlocked.Increment(ref unreplayable);
                Write($"note {id}: {engine.RecordLog.NotReplayableReason}");
                return;
            }

            foreach (int replayKb in (int[])[256, 1024, 16384])
            {
                foreach (bool trace in (bool[])[false, true])
                {
                    string replayed = OnThread(replayKb, () =>
                    {
                        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Limits = Limits(), Configure = Install }, CancellationToken.None);
                        return r.TraceBudgetExceeded ? outcome : r.Divergence ?? r.Value.ToString()!;
                    });
                    Interlocked.Increment(ref replays);
                    if (replayed != outcome)
                    {
                        Write($"wrong {id}: {outcome}, replay on {replayKb}KB trace={trace} gave {replayed}");
                    }
                }
            }
        });
        Write($"done {cases} runs {replays} replays {unreplayable} unreplayable");
    }

    private static EngineLimits Limits() => new() { MaxCallDepth = 1500 };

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

    private static void Install(ScriptEngine engine)
    {
        DeepRecursionTests.Install(engine);
        JsRealm realm = engine.MainRealm;
        void Define(string name, HostFunction function) => realm.DefineData(realm.Global, name, JsValue.FromObject(realm.NewFunction(name, 1, function)));

        // Host code that asks the engine for things the log does not hold, before it calls back.
        Define("keys", (_, a) =>
        {
            var own = realm.NewObject();
            realm.DefineData(own, "a", a[0]);
            return JsValue.Undefined;
        });
        JsObject hidden = realm.NewObject();
        JsObject getter = realm.Get(realm.Get(realm.Get(realm.Global, "Object").AsObject!, "prototype").AsObject!, "toString").AsObject!;
        realm.DefineAccessor(hidden, "g", getter, null, JsAttributes.Configurable);
        Define("peek", (_, a) =>
        {
            // A built-in the host reaches through an object of its own: no event, and a replay does not do it.
            realm.Get(hidden, "g");
            return realm.Call(a[0], default);
        });
        Define("text", (_, a) =>
        {
            GC.KeepAlive(engine.ToDisplayString(JsValue.FromObject(realm.NewObject())));
            return JsValue.Undefined;
        });
    }
}
