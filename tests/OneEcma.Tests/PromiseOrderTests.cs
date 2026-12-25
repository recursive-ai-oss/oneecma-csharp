namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The order of jobs in random mixtures of promises, await, thenables, async generators and the combinators, against what Node
/// printed for the same seeds (testdata/promise-order/record.js).
/// </summary>
public sealed class PromiseOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Folder = Path.Combine(RepoPaths.Root, "testdata", "promise-order");

    // Node goes on with next() here where ECMA-262 14.4.14 calls throw(): a return() resumption of yield* whose value rejects.
    private static readonly HashSet<int> NodeDiffers = [270, 294, 361];

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly Queue<HostJob> Jobs = new();

        public void EnqueuePromiseJob(HostJob job) => Jobs.Enqueue(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Enqueue(job);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JobsRunInTheOrderNodeRunsThem(bool hostQueue)
    {
        string source = File.ReadAllText(Path.Combine(Folder, "programs.js"));
        string[] expected = File.ReadAllLines(Path.Combine(Folder, "expected.txt"));
        for (int seed = 0; seed < expected.Length; seed++)
        {
            if (NodeDiffers.Contains(seed))
            {
                continue;
            }

            LoopHost? host = hostQueue ? new LoopHost() : null;
            var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ThrowOnUnhandledRejection = false });
            engine.Evaluate(source, "programs.js", Ct);
            engine.Evaluate($"var out; run({seed}, log => {{ out = log; }});", "run.js", Ct);
            while (host?.Jobs.TryDequeue(out HostJob? job) == true)
            {
                job.Run(Ct);
            }

            string actual = engine.ToDisplayString(engine.Evaluate("out", "out.js", Ct));
            if (actual != expected[seed]) { int d = 0; while (d < actual.Length && d < expected[seed].Length && actual[d] == expected[seed][d]) { d++; } Assert.Fail($"seed {seed} at {d}: expected [{expected[seed][Math.Max(0, d - 200)..Math.Min(expected[seed].Length, d + 100)]}] actual [{actual[Math.Max(0, d - 200)..Math.Min(actual.Length, d + 100)]}]"); }

            if (seed % 25 == 0)
            {
                Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
                ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = seed % 50 == 0, ThrowOnUnhandledRejection = false }, Ct);
                Assert.True(replay.Divergence is null, $"seed {seed}: {replay.Divergence}");
                Assert.Equal(expected[seed], replay.Engine.ToDisplayString(replay.Value));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuiltInHandlersKeepTheOrderNodeRunsThemIn(bool hostQueue)
    {
        string source = File.ReadAllText(Path.Combine(Folder, "builtins.js"));
        string[] expected = File.ReadAllLines(Path.Combine(Folder, "builtins.txt"));
        var names = new ScriptEngine();
        names.Evaluate(source, "builtins.js", Ct);
        for (int i = 0; i < expected.Length; i++)
        {
            LoopHost? host = hostQueue ? new LoopHost() : null;
            var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ThrowOnUnhandledRejection = false });
            engine.Evaluate(source, "builtins.js", Ct);
            engine.Evaluate($"var out; run(names[{i}], log => {{ out = log; }});", "run.js", Ct);
            while (host?.Jobs.TryDequeue(out HostJob? job) == true)
            {
                job.Run(Ct);
            }

            Assert.Equal(expected[i], engine.ToDisplayString(engine.Evaluate("out", "out.js", Ct)));
            Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
            ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = i % 2 == 0, ThrowOnUnhandledRejection = false }, Ct);
            Assert.True(replay.Divergence is null, $"case {i}: {replay.Divergence}");
            Assert.Equal(expected[i], replay.Engine.ToDisplayString(replay.Value));
        }
    }
}
