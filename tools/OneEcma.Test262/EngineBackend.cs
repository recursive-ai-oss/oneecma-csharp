using System.Text;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// Runs tests through the library's public entry points. Until the engine can run scripts with
/// host functions, anything it cannot do is reported as not implemented rather than failed.
/// </summary>
public sealed class EngineBackend(ExecutionMode mode = ExecutionMode.Fast, bool viaFactory = false, bool prepared = false) : ITestBackend
{
    public string Name => "engine";

    public bool SupportsParseOnly => true;

    public bool CanBlock => true;

    public bool HonorsCanBlockFlags => true;

    /// <summary>The tier the engines run in; by default the engine's own choice.</summary>
    public Tier? Tier { get; init; }

    /// <summary>Takes everything each run showed, keyed by test and mode, for comparing tiers. Tests with other agents are left out.</summary>
    public Action<string, string>? Observed { get; init; }

    public IReadOnlySet<string> UnsupportedFeatures { get; } = new HashSet<string>(StringComparer.Ordinal);

    public Task<BackendResult> RunAsync(PreparedTest test, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);
        if (test.ParseOnly)
        {
            return Task.Run(() => Run(test, timeout, mode, viaFactory, null, null, null, cancellationToken), cancellationToken);
        }

        return RunOnWatchedThread(test, timeout, cancellationToken);
    }

    /// <summary>Number of runs abandoned because they ignored the wall-clock limit (a native loop that never charges fuel).</summary>
    public static int Abandoned => Volatile.Read(ref s_abandoned);

    private static int s_abandoned;

    /// <summary>
    /// Runs one test on its own background thread with a generous stack. The engine polls its wall-clock limit only when it
    /// charges fuel, so a native loop that never does would hang the run; the watchdog gives up on that thread after the
    /// limit plus a grace period and reports a timeout. The abandoned thread is a background thread and dies with the process.
    /// Any exception that escapes the engine becomes a failed result instead of ending the run.
    /// </summary>
    private Task<BackendResult> RunOnWatchedThread(PreparedTest test, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<BackendResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                PreparedRoute? route = prepared ? new PreparedRoute() : null;
                if (route is not null)
                {
                    Run(test, timeout, mode, viaFactory, route, null, null, cancellationToken);
                }

                StringBuilder? seen = Observed is null || test.Source.Contains("$262.agent", StringComparison.Ordinal) ? null : new StringBuilder();
                BackendResult result = Run(test, timeout, mode, viaFactory, route, Tier, seen, cancellationToken);
                if (seen is not null)
                {
                    Observed!(test.FullPath + "|" + test.Mode, result + "\n" + seen);
                }

                tcs.TrySetResult(result);
            }
            catch (Exception e)
            {
                tcs.TrySetResult(new BackendResult(true, "runtime", "HarnessCrash", e.GetType().Name + ": " + e.Message));
            }
        }, 64 << 20)
        {
            IsBackground = true,
        };
        thread.Start();
        return WaitWithWatchdog(tcs.Task, timeout + TimeSpan.FromSeconds(5), cancellationToken);
    }

    private static async Task<BackendResult> WaitWithWatchdog(Task<BackendResult> task, TimeSpan limit, CancellationToken cancellationToken)
    {
        Task done = await Task.WhenAny(task, Task.Delay(limit, cancellationToken)).ConfigureAwait(false);
        if (ReferenceEquals(done, task))
        {
            return await task.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref s_abandoned);
        return new BackendResult(true, "runtime", "Limit", "native code ignored the wall-clock limit") with { TimedOut = true };
    }

    private static BackendResult Run(PreparedTest test, TimeSpan timeout, ExecutionMode mode, bool viaFactory, PreparedRoute? route, Tier? tier, StringBuilder? seen, CancellationToken cancellationToken)
    {
        if (test.ParseOnly)
        {
            var options = new ParseOptions { Goal = test.Mode == SourceMode.Module ? ParseGoal.Module : ParseGoal.Script };
            var result = JsParser.Parse(test.EffectiveSource, options, cancellationToken);
            if (viaFactory)
            {
                IReadOnlyList<Diagnostic>? viaDiagnostics = FactoryRoute.Check(test.EffectiveSource, "<anonymous>", options.Goal, cancellationToken);
                if (viaDiagnostics is not null)
                {
                    return viaDiagnostics.Count == 0 ? BackendResult.Passed : new BackendResult(true, "parse", viaDiagnostics[0].Kind, viaDiagnostics[0].Headline + " at " + viaDiagnostics[0].Position.Line + ":" + viaDiagnostics[0].Position.Column);
                }
            }

            if (!result.HasErrors)
            {
                return BackendResult.Passed;
            }

            Diagnostic d = result.Diagnostics[0];
            return new BackendResult(true, "parse", d.Kind, d.Headline + " at " + d.Position.Line + ":" + d.Position.Column);
        }

        var host = new TestHost(test, viaFactory, route, steady: seen is not null);
        var limits = new EngineLimits { MaxAllocatedBytes = 768L << 20, Fuel = 20_000_000_000L };
        if (seen is null)
        {
            // A wall clock limit reads the host's clock, which an observed run makes up: the watchdog thread stands in.
            limits.WallClockMs = timeout.TotalMilliseconds;
        }

        var cluster = new AgentCluster(timeout);
        var engineOptions = new ScriptEngineOptions { Host = host, Limits = limits, InstallTest262Host = true, ProperTailCalls = true, ThrowOnUnhandledRejection = false, Configure = cluster.InstallMain, Mode = mode };
        tier?.Apply(engineOptions);
        var log = new RecordLog();
        if (seen is not null)
        {
            engineOptions.Log = log;
        }

        var engine = new ScriptEngine(engineOptions);
        string phase = "runtime";
        try
        {
            foreach (HarnessScript h in test.Harness)
            {
                phase = "harness";
                Evaluate(engine, h.Source, h.Name, viaFactory, route, cancellationToken);
            }

            phase = "parse";
            if (test.Mode == SourceMode.Module)
            {
                phase = "parse";
                engine.EvaluateModule(test.FullPath, cancellationToken);
            }
            else
            {
                Evaluate(engine, test.EffectiveSource, Path.GetFileName(test.FullPath), viaFactory, route, cancellationToken);
            }

            if (test.IsAsync)
            {
                // Not just the job queue: Atomics.waitAsync promises settle through the engine's event loop when other agents notify them.
                engine.RunUntilIdle(cancellationToken);
                string? verdict = host.AsyncVerdict;
                if (verdict is null)
                {
                    return new BackendResult(true, "async", "Test262Error", "$DONE was never called");
                }

                if (verdict.Length > 0)
                {
                    return new BackendResult(true, "async", "Test262Error", verdict);
                }
            }

            return BackendResult.Passed;
        }
        catch (JsException e)
        {
            Diagnostic? r = e.Report;
            seen?.Append(r).Append('\n');
            string kind = r?.Kind ?? "Error";
            string p = phase == "harness" || r is null || r.Code == "runtime" ? "runtime" : r.Code == "link" ? "resolution" : "parse";
            return new BackendResult(true, p, kind, (r?.Headline ?? e.Message) + (r is { Stack.Count: > 0 } ? " at " + r.Source.Name + ":" + r.Position.Line : ""));
        }
        catch (JsLimitException e)
        {
            seen?.Append(e.Report).Append('\n');
            return new BackendResult(true, "runtime", "Limit", e.Message) with { TimedOut = e.Kind is LimitKind.WallClock or LimitKind.Cancelled };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new BackendResult(true, TimedOut: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new BackendResult(true, "runtime", e.GetType().Name, e.Message);
        }
        finally
        {
            seen?.Append(host.Printed).Append(TierRun.Bill(engine, log));
            cluster.Stop();
        }
    }

    /// <summary>Collects <c>print</c> output (for async tests) and serves module files next to the test.</summary>
    private static void Evaluate(ScriptEngine engine, string text, string name, bool viaFactory, PreparedRoute? route, CancellationToken cancellationToken)
    {
        if (route is not null)
        {
            engine.Evaluate(route.Script(text, name), cancellationToken);
        }
        else
        {
            FactoryRoute.Evaluate(engine, text, name, viaFactory, cancellationToken);
        }
    }

    private sealed class TestHost(PreparedTest test, bool viaFactory, PreparedRoute? route, bool steady) : DefaultHost(1), IJsHost
    {
        private double _now = 1_700_000_000_000;

        /// <summary>What script printed.</summary>
        public StringBuilder Printed { get; } = new();

        public override double CurrentTimeMs() => steady ? _now += 13 : base.CurrentTimeMs();

        public override double MonotonicMs() => steady ? _now += 1 : base.MonotonicMs();

        public override bool WantsWeakCollection() => !steady && base.WantsWeakCollection();

        private HostModule Module(string id, string text) => route?.Module(id, text) ?? FactoryRoute.Module(id, text, viaFactory);

        // The CanBlockIsFalse and CanBlockIsTrue flags say which [[CanBlock]] the main agent has; the host answers as the test asks.
        bool IJsHost.CanBlock => !test.Meta.HasFlag("CanBlockIsFalse");

        public string? AsyncVerdict { get; private set; }

        public override void Print(string text)
        {
            if (steady)
            {
                Printed.Append(text).Append('\n');
            }

            if (text.StartsWith("Test262:AsyncTestComplete", StringComparison.Ordinal))
            {
                AsyncVerdict = "";
            }
            else if (text.StartsWith("Test262:AsyncTestFailure:", StringComparison.Ordinal))
            {
                AsyncVerdict = text["Test262:AsyncTestFailure:".Length..];
            }
        }

        public override IReadOnlyList<string>? SupportedImportAttributes => ["type"];

        public override void HostLoadImportedModule(ModuleLoadRequest request)
        {
            string baseDir = Path.GetDirectoryName(request.ReferrerId ?? test.FullPath)!;
            string full = Path.GetFullPath(Path.IsPathRooted(request.Specifier) ? request.Specifier : Path.Combine(baseDir, request.Specifier));
            request.Attributes.TryGetValue("type", out string? type);
            if (!File.Exists(full))
            {
                request.NotFound();
            }
            else if (type == "json")
            {
                request.CompleteJson(full, File.ReadAllText(full));
            }
            else if (type == "text")
            {
                // CreateTextModule. The id is not the path alone: the same file may also be imported as script.
                request.CompleteSynthetic(full + "#text", JsValue.FromString(File.ReadAllText(full)));
            }
            else if (type is not null)
            {
                request.Fail("SyntaxError", "Unsupported import attribute type");
            }
            else
            {
                request.Complete(Module(full, File.ReadAllText(full)));
            }
        }

        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
        {
            string baseDir = Path.GetDirectoryName(referrerId ?? test.FullPath)!;
            string full = Path.GetFullPath(Path.IsPathRooted(specifier) ? specifier : Path.Combine(baseDir, specifier));
            return File.Exists(full) ? Module(full, File.ReadAllText(full)) : null;
        }
    }
}
