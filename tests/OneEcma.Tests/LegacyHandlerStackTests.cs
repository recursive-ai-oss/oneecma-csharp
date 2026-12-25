using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A legacy platform handler may answer by reading another platform object through the engine, and script may choose which one, as long a
/// chain of them as it likes. No script function runs between two levels, so each handler call has to see to the stack itself: the chain
/// must end in a RangeError that script can catch, and every handler on the way must find the promised reserve free. A failure is a dead
/// process, so the cases run in a second process of this test executable. Set <c>ONEECMA_STACK_SWEEP=full</c> for every thread size and many depths, and
/// <c>ONEECMA_STACK_SHARD=i/n</c> for a part of those cases.
/// </summary>
public sealed class LegacyHandlerStackTests
{
    private const string LogVariable = "ONEECMA_TEST_LEGACY_STACK_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What each handler call uses, by the size of the thread: what the documentation promises for the default limits.
    private static readonly (int ThreadKb, int HostKb)[] Quick = [(256, 64), (1024, 400), (4096, 1024)];
    private static readonly (int ThreadKb, int HostKb)[] Full = [(256, 64), (512, 192), (1024, 400), (1536, 512), (2048, 1024), (4096, 1024), (8192, 1024)];

    // How long the chain is; the last is more than the thread of any row has room for.
    private static readonly int[] Depths = [1, 5, 10, 20, 30, 45, 70, 100, 150, 220, 320, 500, 800, 1500, 3000];

    // What script does to the head of the chain; the handler does the same to the next object.
    private static readonly (string Name, string Script, bool Indexed)[] Operations =
    [
        ("get", "o.x", false),
        ("descriptor", "Object.getOwnPropertyDescriptor(o, 'x')", false),
        ("in", "'x' in o", false),
        ("set", "o.x = 1", false),
        ("define", "Object.defineProperty(o, 'x', { value: 1 })", false),
        ("delete", "delete o.x", false),
        ("keys", "Object.keys(o)", false),
        ("index-get", "o[0]", true),
        ("index-in", "0 in o", true),
        ("index-set", "o[0] = 1", true),
        ("index-define", "Object.defineProperty(o, 0, { value: 1 })", true),
        ("index-delete", "delete o[0]", true),
        ("index-keys", "Object.keys(o)", true),

        // With the handler's own IsSupportedIndex left out, the chain goes through IndexedLength.
        ("length-in", "0 in o", true),
        ("length-delete", "delete o[0]", true),
    ];

    [Fact]
    public async Task ChainsThroughEveryHandlerMemberEndInARangeError()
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
                start.ArgumentList.Add(typeof(LegacyHandlerStackTests).Assembly.Location);
            }

            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(LegacyHandlerStackTests).FullName + "." + nameof(ChainsThroughEveryHandlerMemberEndInARangeError));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARecordingWithThatRangeErrorIsMarkedNotReplayable(bool compiled)
    {
        string? message = null;
        var thread = new Thread(
            () =>
            {
                ScriptEngine engine = Create(new Store(false, false, 0), compiled);
                message = engine.Evaluate(Script(100_000, "o.x"), cancellationToken: CancellationToken.None).ToString();
                Assert.False(engine.RecordLog.IsReplayable);
                Assert.Contains("stack", engine.RecordLog.NotReplayableReason, StringComparison.Ordinal);
            },
            1024 << 10);
        thread.Start();
        thread.Join();
        Assert.Equal("RangeError", message);
    }

    [Fact]
    public void AShortChainAnswersAndReplays()
    {
        ScriptEngine engine = Create(new Store(false, false, 0), false);
        Assert.Equal("1", engine.Evaluate(Script(20, "o.x"), cancellationToken: Ct).ToString());
        Assert.True(engine.RecordLog.IsReplayable);
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = e => Define(e, new Store(false, false, 0)) }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal("1", replay.Value.ToString());
    }

    // A rejection on the way out of a recursion that ran out of stack happens where little is left. The host must hear of it all the same,
    // and so must the caller of Evaluate: nothing here recurses through the tracker.
    [Theory]
    [InlineData(256, false)]
    [InlineData(256, true)]
    [InlineData(1024, false)]
    public void ARejectionRightAfterTheStackRanOutReachesTheHost(int threadKb, bool compiled)
    {
        const string Source = "var reached = 0; function f() { new Promise(function (r) { r({ get then() { reached++; [1].map(f) } }) }) }"
            + " function pad(n) { if (n) return [1].map(function () { return pad(n - 1) }); return f() } pad(PAD)";
        var wrong = new List<string>();
        int rejected = 0;
        for (int padding = 0; padding < 48; padding++)
        {
            var thread = new Thread(
                () =>
                {
                    var host = new CountingTracker();
                    var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ExplainErrors = false, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = new EngineLimits { MaxNativeDepth = 100_000 } });
                    string outcome = "ok";
                    try
                    {
                        engine.Evaluate(Source.Replace("PAD", padding.ToString(CultureInfo.InvariantCulture)), cancellationToken: CancellationToken.None);
                    }
                    catch (Exception e)
                    {
                        outcome = e.Message;
                    }

                    // With much padding the stack may run out before any getter is there to reject the promise by throwing.
                    bool reached = engine.Evaluate("reached", cancellationToken: CancellationToken.None).AsNumber > 0;
                    rejected += host.Rejections > 0 ? 1 : 0;
                    if ((reached && host.Rejections == 0) || !outcome.Contains("RangeError", StringComparison.Ordinal))
                    {
                        wrong.Add($"padding {padding}: {host.Rejections} rejections, {outcome}");
                    }
                },
                threadKb << 10);
            thread.Start();
            thread.Join();
        }

        Assert.Empty(wrong);
        Assert.NotEqual(0, rejected);
    }

    // A call of the tracker that is refused for want of stack leaves the rejection listed as unhandled.
    [Fact]
    public void ARefusedTrackerCallLeavesTheRejectionUnhandled()
    {
        string outcome = "";
        var thread = new Thread(
            () =>
            {
                var host = new Tracker(false, 0);
                var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ExplainErrors = false });
                host.Realm = engine.MainRealm;
                try
                {
                    engine.Evaluate("var r = {}; for (var i = 0; i < 100000; i++) r = { next: r }; new Promise(function (resolve, reject) { reject(r) }); 'ok'", cancellationToken: CancellationToken.None);
                    outcome = "ok";
                }
                catch (JsException e)
                {
                    outcome = e.Message;
                }
            },
            1024 << 10);
        thread.Start();
        thread.Join();

        // The executor's reject throws the RangeError, which finds the promise settled and is dropped: what is left is the rejection.
        Assert.NotEqual("ok", outcome);
    }

    private sealed class CountingTracker : DefaultHost
    {
        public int Rejections { get; private set; }

        public override void PromiseRejectionTracker(JsObject promise, bool handled) => Rejections += handled ? 0 : 1;
    }

    private static void RunTable(string log)
    {
        void Write(string line) => File.AppendAllText(log, line + "\n");
        bool full = Environment.GetEnvironmentVariable("ONEECMA_STACK_SWEEP") == "full";
        string[] shard = (Environment.GetEnvironmentVariable("ONEECMA_STACK_SHARD") ?? "0/1").Split('/');
        int part = int.Parse(shard[0], CultureInfo.InvariantCulture), parts = int.Parse(shard[1], CultureInfo.InvariantCulture);
        int number = 0;
        foreach ((string at, int threadKb, int depth, bool deepest, Func<string> run) in Cases(full))
        {
            if (number++ % parts != part)
            {
                continue;
            }

            Write($"start {at}");
            string result = "";
            var thread = new Thread(
                () =>
                {
                    try
                    {
                        result = run();
                    }
                    catch (Exception e)
                    {
                        result = e.GetType().Name + ": " + e.Message;
                    }
                },
                threadKb << 10);
            thread.Start();
            thread.Join();

            // A short chain may answer; the longest must run out of stack.
            if (result.Contains("Exception", StringComparison.Ordinal) || (deepest && result != "RangeError"))
            {
                Write($"wrong {at}: {result}");
            }
        }

        Write("done");
    }

    private static IEnumerable<(string At, int ThreadKb, int Depth, bool Deepest, Func<string> Run)> Cases(bool full)
    {
        foreach ((int threadKb, int hostKb) in full ? Full : Quick)
        {
            // More levels than any of these threads has room for.
            int most = threadKb > 2048 ? 20_000 : 4_000;
            foreach (int depth in full ? (int[])[.. Depths, most] : [most])
            {
                foreach (bool rethrows in (bool[])[false, true])
                {
                    string size = $"depth {depth} {threadKb}KB{(rethrows ? " rethrows" : "")}";
                    foreach ((string name, string script, bool indexed) in Operations)
                    {
                        foreach (bool compiled in (bool[])[false, true])
                        {
                            yield return ($"{name} {size} {(compiled ? "compiled" : "interpreted")}", threadKb, depth, depth == most, () =>
                                Create(new Store(indexed, rethrows, hostKb, name.StartsWith("length", StringComparison.Ordinal)), compiled)
                                    .Evaluate(Script(depth, script), cancellationToken: CancellationToken.None).ToString()!);
                        }
                    }

                    // IJsHost's one member that is handed a script value: a tracker that rejects a promise for the next link of the reason.
                    yield return ($"rejection tracker {size}", threadKb, depth, depth == most, () => Reject(new Tracker(rethrows, hostKb), depth == most ? 100_000 : depth));
                }
            }
        }
    }

    private static string Reject(Tracker host, int links)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ExplainErrors = false, ThrowOnUnhandledRejection = false });
        host.Realm = engine.MainRealm;
        return engine.Evaluate($"var r = {{}}; for (var i = 0; i < {links}; i++) r = {{ next: r }}; try {{ Promise.reject(r); 'ok' }} catch (e) {{ e.name }}", cancellationToken: CancellationToken.None).ToString()!;
    }

    private static string Script(int levels, string operation)
        => $"var o = new Store(); for (var i = 0; i < {levels}; i++) o = new Store(o); try {{ String({operation}) }} catch (e) {{ e.name }}";

    private static ScriptEngine Create(Store handler, bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, ExplainErrors = false });
        Define(engine, handler);
        return engine;
    }

    private static void Define(ScriptEngine engine, Store handler)
    {
        JsRealm realm = engine.MainRealm;
        handler.Realm = realm;
        JsInterface store = null!;
        store = realm.DefineInterface(new JsInterfaceDefinition("Store", new JsBrand("Store"))
        {
            LegacyHandler = handler,
            Constructor = (args, newTarget) => JsValue.FromObject(store.NewObject(new Link(args.Length > 0 ? args[0].AsObject : null), newTarget)),
        });
    }

    private sealed record Link(JsObject? Next);

    private sealed class Tracker(bool rethrows, int hostKb) : DefaultHost
    {
        public JsRealm Realm { get; set; } = null!;

        public override void PromiseRejectionTracker(JsObject promise, bool handled)
        {
            Use(hostKb);
            if (handled || Realm.AsPromise(JsValue.FromObject(promise))!.Result.AsObject is not { } reason || Realm.Get(reason, "next").AsObject is not { } next)
            {
                return;
            }

            try
            {
                Realm.NewPromise().Reject(JsValue.FromObject(next));
            }
            catch when (rethrows)
            {
                throw;
            }
        }
    }

    // A store that answers every question from the store behind it.
    private sealed class Store(bool indexed, bool rethrows, int hostKb, bool byLength = false) : JsLegacyPlatformHandler
    {
        public JsRealm Realm { get; set; } = null!;

        public override bool SupportsIndexed => indexed;

        public override bool SupportsNamed => !indexed;

        public override bool HasIndexedSetter => true;

        public override bool HasNamedSetter => true;

        public override bool HasNamedDeleter => true;

        public override uint IndexedLength(JsHostObject self) => byLength ? Ask(() => Next(self) is { } n && !Realm.Has(n, "0") ? 0u : 1u) : 1;

        public override bool IsSupportedIndex(JsHostObject self, uint index) => byLength ? base.IsSupportedIndex(self, index) : Ask(() => index == 0 && (Next(self) is not { } n || Realm.Has(n, "0")));

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            value = Ask(() => Next(self) is { } n ? Realm.Get(n, "0") : JsValue.FromNumber(1));
            return index == 0;
        }

        public override void SetIndexed(JsHostObject self, uint index, JsValue value, bool creating) => Ask(() => Next(self) is { } n && Realm.Set(n, "0", value));

        public override void GetSupportedIndices(JsHostObject self, List<uint> indices)
        {
            Ask(() => Next(self) is { } n && Realm.OwnKeys(n).Count > 0);
            indices.Add(0);
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            value = default;
            if (name != "x")
            {
                return false;
            }

            value = Ask(() => Next(self) is { } n ? Realm.Get(n, "x") : JsValue.FromNumber(1));
            return true;
        }

        public override bool IsSupportedName(JsHostObject self, string name) => name == "x" && Ask(() => Next(self) is not { } n || Realm.Has(n, "x"));

        public override void SetNamed(JsHostObject self, string name, JsValue value, bool creating) => Ask(() => Next(self) is { } n && Realm.Set(n, name, value));

        public override bool DeleteNamed(JsHostObject self, string name) => Ask(() => Next(self) is not { } n || Realm.Delete(n, name));

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
            Ask(() => Next(self) is { } n && Realm.OwnKeys(n).Count > 0);
            names.Add("x");
        }

        private static JsObject? Next(JsHostObject self) => ((Link)self.Target).Next;

        // Uses what the documentation promises a handler, then asks the next object, in half the cases from behind a handler that rethrows.
        private T Ask<T>(Func<T> question)
        {
            if (hostKb > 0)
            {
                _ = Use(hostKb);
            }

            if (!rethrows)
            {
                return question();
            }

            try
            {
                return question();
            }
            catch
            {
                throw;
            }
        }

    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Use(int kilobytes)
    {
        Span<byte> block = stackalloc byte[896];
        block[kilobytes & 511] = 1;
        return kilobytes <= 1 ? block[5] : Use(kilobytes - 1) + block[7];
    }
}
