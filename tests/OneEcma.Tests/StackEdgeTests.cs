using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RecursiveAI.OneEcma.RegExp;
using RecursiveAI.OneEcma.Tests.Fixtures;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Operations that nest deeply by themselves, tried with every amount of stack left that the engine lets a script get down to: a script
/// recurses until it is refused, then runs the operation at each level on the way back. As in <see cref="LongChainTests"/>, the table runs
/// in a second process of this test executable, so that a case that exhausted a stack would fail one test only.
/// </summary>
public sealed class StackEdgeTests
{
    private const string LogVariable = "ONEECMA_TEST_STACK_EDGE_LOG";

    private const int Levels = 300;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Statements run at each level. K makes every pattern new, so that it is parsed and compiled there and not found in the cache.
    private static readonly (string Name, string Operation)[] Operations =
    [
        ("regexp-group", "new RegExp('(?:'.repeat(199) + 'a' + ')'.repeat(199) + K++).test('a')"),
        ("regexp-lookahead", "new RegExp('(?='.repeat(199) + 'a' + ')'.repeat(199) + K++).test('a')"),
        ("regexp-lookbehind", "new RegExp('(?<='.repeat(199) + 'a' + ')'.repeat(199) + K++).test('a')"),
        ("regexp-modifiers", "new RegExp('(?i:'.repeat(199) + 'a' + ')'.repeat(199) + K++).test('a')"),
        ("regexp-capture-star", "new RegExp('('.repeat(199) + 'a*' + ')*'.repeat(199) + K++)"),
        ("regexp-v-class", "new RegExp('['.repeat(199) + 'a' + ']'.repeat(199) + K++, 'v').test('a')"),
        ("regexp-literal", "eval('/' + '(?:'.repeat(199) + 'a' + ')'.repeat(199) + K++ + '/').test('a')"),
        ("regexp-too-deep", "try { new RegExp('(?:'.repeat(999) + 'a' + ')'.repeat(999) + K++) } catch (x) { if (!/too large/.test(x.message)) throw x }"),
        ("regexp-same-pattern", "new RegExp('(?='.repeat(20) + 'b' + ')'.repeat(20)).test('b')"),
        ("callee-text", "var a = [0]; try { eval('a' + '[a'.repeat(70) + '[0]' + ']'.repeat(70) + '()') } catch (x) { if (!(x instanceof TypeError)) throw x }"),
        ("error-named-by-errors", "var p = new Error(); for (var i = 0; i < 40; i++) { var e = new Error(); e.name = p; p = e } p.stack"),
        ("prototype-chain", "typed.x; 'x' in typed; typed.x = 1; errors.x; 'x' in errors; errors.stack"),
        ("bound-instanceof", "({}) instanceof bound"),
        ("recorded-host-result", "var v = []; for (var i = 0; i < 62; i++) v = [v]; host(v)"),
        ("schema-tool", "var v = {}; for (var i = 0; i < 20; i++) v = { a: v }; tool(v)"),
        ("host-data-in", "var t = { name: 'n', children: [] }; for (var i = 0; i < 30; i++) t = { name: 'n', children: [t] }; trees.count(t)"),
        ("host-data-out", "trees.build(30)"),
    ];

    private const string Setup = """
        var K = 1, N = 0, D = 0, wrong = [];
        var typed = new Uint8Array(0); for (var i = 0; i < 2000; i++) typed = Object.setPrototypeOf(new Uint8Array(0), typed);
        var errors = new Error(); for (var i = 0; i < 2000; i++) errors = Object.setPrototypeOf(new Error(), errors);
        var bound = function () {}; for (var i = 0; i < 2000; i++) { bound = bound.bind(); Object.defineProperty(bound, Symbol.hasInstance, { value: undefined }) }
        """;

    [Fact]
    public async Task NestedOperationsEndInAValueOrARangeErrorAtAnyDepth()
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
                start.ArgumentList.Add(typeof(StackEdgeTests).Assembly.Location);
            }

            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(StackEdgeTests).FullName + "." + nameof(NestedOperationsEndInAValueOrARangeErrorAtAnyDepth));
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
        foreach (int stackKb in (int[])[256, 1024, 16384])
        {
            foreach ((string name, string operation) in Operations)
            {
                string id = $"{name} {stackKb}KB";
                Write("start " + id);
                string outcome = OnThread(stackKb, () => Run(operation, stackKb));
                if (outcome != "ok")
                {
                    Write($"wrong {id}: {outcome}");
                }
            }

            Write($"start host-compile {stackKb}KB");
            string host = OnThread(stackKb, () => CompileAtDepth());
            if (host != "ok")
            {
                Write($"wrong host-compile {stackKb}KB: {host}");
            }

            foreach (int hot in (int[])[100, 1_000, 2_500, 5_000, 10_000, 40_000, 160_000])
            {
                foreach (bool after in (bool[])[false, true])
                {
                    string id = $"further-form-of-a-cut-function {stackKb}KB after {hot} calls{(after ? ", with more to run on the way back" : "")}";
                    Write("start " + id);
                    string outcome = OnThread(stackKb, () => CompileCutFunctionAtDepth(stackKb, hot, after));
                    if (outcome != "ok")
                    {
                        Write($"wrong {id}: {outcome}");
                    }
                }
            }
        }

        Write("done");
    }

    private static string Run(string operation, int stackKb)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            ExplainErrors = false,
            // Out of reach, so that the thread's stack is what stops the recursion.
            Limits = new EngineLimits { MaxNativeDepth = 1_000_000, MaxCallDepth = 1_000_000, Fuel = long.MaxValue / 4, WallClockMs = 600_000, MaxAllocatedBytes = 1L << 40 },
            Configure = Install,
        });
        string script = Setup + "\nfunction op() { " + operation + "; }\n"
            + "function attempt() { try { op() } catch (x) { if (!(x instanceof RangeError)) wrong.push(N + ' levels up: ' + x) } }\n"
            + "function f() { D++; try { [1].map(f) } catch (x) { if (!(x instanceof RangeError)) throw x } if (N++ < " + Levels + ") attempt() }\n"
            // Once more with the stack free: nothing that failed for want of stack may have been kept. The smallest thread may not have
            // room for the deepest of these even then.
            + "f(); " + (stackKb > 256 ? "op()" : "attempt()") + "; wrong.slice(0, 3).join('; ') || 'ok'";
        try
        {
            return engine.Evaluate(script, cancellationToken: CancellationToken.None).ToString()!;
        }
        catch (Exception e)
        {
            return e.GetType().Name + ": " + e.Message.Split('\n')[0];
        }
    }

    private static void Install(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        JsExports.InstallAll(realm);
        realm.DefineData(realm.Global, "trees", realm.Wrap(new Trees()));
        // What a host function answers is recorded for replay, level by level.
        engine.DefineGlobalFunction("host", 1, (_, args) => args[0]);
        const string Schema = """{"$defs":{"n":{"type":"object","properties":{"a":{"anyOf":[{"$ref":"#/$defs/n"},{"type":"null"}]}}}},"$ref":"#/$defs/n"}""";
        realm.DefineData(realm.Global, "tool", JsValue.FromObject(JsonSchemaTools.Define(realm, "tool", Schema, (JsonElement input) => input.Clone())));
    }

    // The public pattern compiler and validator give their usual answer however little stack the caller has left.
    private static string CompileAtDepth()
    {
        string pattern = string.Concat(Enumerable.Repeat("(?=", 199)) + "a" + new string(')', 199);
        string result = "ok";
        int tried = 0;
        void Deeper()
        {
            if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                Deeper();
            }

            if (tried++ < Levels && (RegExpProgram.Compile(pattern, "").Program is null || RegExpValidator.Validate(pattern, "").Count != 0))
            {
                result = "refused " + tried + " levels up";
            }
        }

        Deeper();
        return result;
    }

    // A function compiled as several methods recurses 2,000 deep: past the end of a small thread's stack, where the interpreter takes
    // over and goes on, its frames being on the heap. Its form with direct call sites, several methods too, is asked for
    // after some number of calls, so at some depth, and with a compile threshold set it is compiled on this thread. With <after> the
    // function also has methods first entered, and so compiled, on the way back from the deepest call.
    private static string CompileCutFunctionAtDepth(int stackKb, int hot, bool after)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            ExplainErrors = false,
            CompileHotCode = true,
            CompileThreshold = 1,
            HotThreshold = hot,
            Limits = new EngineLimits { MaxNativeDepth = 1_000_000, MaxCallDepth = 1_000_000, Fuel = long.MaxValue / 4, WallClockMs = 600_000, MaxAllocatedBytes = 1L << 40 },
        });
        // The number makes the code this run's own: engines that run the same code share what is compiled.
        string own = (stackKb * 1_000_000L + hot * 2 + (after ? 1 : 0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string calls = string.Concat(Enumerable.Repeat("s += leaf(d, s); ", 150));
        string source = "function leaf(a, b) { return a > " + own + " ? 0 : b & 1; } "
            + "function big(d) { var s = 0; if (d > " + own + ") return; " + calls + "if (d < 2000) try { big(d + 1); } catch (x) { if (!(x instanceof RangeError)) throw x; } " + (after ? calls : "") + "return s; } "
            + "try { big(0); } catch (x) { if (!(x instanceof RangeError)) throw x; } big(0); 'ok'";
        try
        {
            string result = engine.Evaluate(source, cancellationToken: CancellationToken.None).ToString()!;
            bool cut = ((ScriptFunction)engine.Evaluate("big", cancellationToken: CancellationToken.None).Ref!).Code.Compiled?.Target is Jit.SplitCode { Direct: var direct } && (direct || stackKb < 16384);
            return cut ? result : "the function is not compiled as this test means it to be";
        }
        catch (Exception e)
        {
            return e.GetType().Name + ": " + e.Message.Split('\n')[0];
        }
    }

    private static string OnThread(int stackKb, Func<string> work)
    {
        string result = "";
        var thread = new Thread(() => result = work(), stackKb * 1024);
        thread.Start();
        thread.Join();
        return result;
    }
}
