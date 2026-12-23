using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace RecursiveAI.OneEcma.Benchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "verify")
        {
            // Runs every row once on both engines and compares with the reference Node; no timing.
            Environment.ExitCode = Verify();
            return;
        }

        if (args.Length >= 2 && args[0] == "micro")
        {
            // micro <script-dir> [reps] [name filter]: single scripts on both engines.
            Environment.ExitCode = MicroRuns.Scripts(args[1], args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 7, args.Length > 3 ? args[3] : string.Empty);
            return;
        }

        if (args.Length >= 4 && args[0] == "prepared")
        {
            // prepared <rounds> <prelude.js or -> <file or directory>...: later engines from text and from prepared sources.
            PreparedMeasure.Run(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), args[2] == "-" ? null : args[2], args[3..]);
            return;
        }

        if (args.Length >= 1 && args[0] == "weak")
        {
            WeakPauses.Run(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 1200, args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 1500);
            return;
        }

        if (args.Length >= 1 && args[0] == "micro-regex")
        {
            MicroRuns.Patterns(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 7);
            return;
        }

        // An optional trailing "friendly" selects friendly mode for the `once` and `loop` commands.
        ExecutionMode mode = args.Length > 0 && args[^1] == "friendly" ? ExecutionMode.Friendly : ExecutionMode.Fast;
        if (mode == ExecutionMode.Friendly)
        {
            args = args[..^1];
        }

        if (args.Length == 3 && args[0] == "once")
        {
            // One fresh-engine run of one row in this process, so an outer `time -v` reports its peak resident memory.
            (_, string src, _) = BenchWorkloads.All().First(x => x.Name == args[2]);
            string result;
            if (args[1] == "jint")
            {
                result = new Jint.Engine().Evaluate(src).ToString();
            }
            else
            {
                var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
                result = engine.ToDisplayString(engine.Evaluate(src));
            }

            Console.WriteLine(result.Length);
            return;
        }

        if (args.Length >= 2 && args[0] == "load")
        {
            // Load cost of large scripts: load <file>...
            LoadMeasure.Run(args[1..], 7);
            return;
        }

        if (args.Length == 1 && args[0] == "alloc")
        {
            // Bytes allocated by parse, parse + compile and a whole fresh-engine evaluation, per row, after a warm-up.
            ParseCompileBenchmarks.PrintAllocations();
            return;
        }

        if (args.Length == 4 && args[0] == "allocprof")
        {
            // Sampled allocation events by type: allocprof <row> parse|compile <rounds>.
            ParseCompileBenchmarks.ProfileAllocations(args[1], args[2], int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        if (args.Length == 1 && args[0] == "retain")
        {
            // Memory still live after many engines were created and dropped: a growing number means something outlives its engine.
            for (int round = 0; round < 3; round++)
            {
                long before = GC.GetTotalMemory(true);
                int g0 = GC.CollectionCount(0);
                int g1 = GC.CollectionCount(1);
                int g2 = GC.CollectionCount(2);
                for (int i = 0; i < 20000; i++)
                {
                    _ = new ScriptEngine();
                }

                Console.WriteLine($"collections gen0 {GC.CollectionCount(0) - g0} gen1 {GC.CollectionCount(1) - g1} gen2 {GC.CollectionCount(2) - g2}; live after {GC.GetTotalMemory(true) - before} B");
            }

            return;
        }

        if (args.Length == 1 && args[0] == "logsize")
        {
            // Size of the record log of each row: what recording keeps for a run that finishes.
            foreach ((string name, string source, _) in BenchWorkloads.All())
            {
                var engine = new ScriptEngine();
                engine.Evaluate(source);
                Console.WriteLine($"{name}: {engine.RecordLog.ToArray().Length} bytes, {engine.RecordLog.EventCount} events");
            }

            return;
        }

        if (args.Length >= 2 && args[0] == "cmp")
        {
            // Every kernel on both engines, alternating, fresh engine per run: fastest and median of N runs and their ratio (ours over Jint).
            int n = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
            foreach ((string name, string src, object expected) in BenchWorkloads.All())
            {
                // An optional third argument limits the run to those rows (comma separated).
                if (args.Length > 2 && !args[2].Split(',').Contains(name))
                {
                    continue;
                }

                if (BenchWorkloads.WhyOneEcmaCannotRun(src, expected) is not null)
                {
                    continue;
                }

                var one = new List<double>();
                var jint = new List<double>();
                for (int i = 0; i < n + 20; i++)
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    new ScriptEngine(new ScriptEngineOptions { Mode = mode }).Evaluate(src);
                    double a = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    new Jint.Engine().Evaluate(src);
                    double b = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (i >= 20)
                    {
                        one.Add(a);
                        jint.Add(b);
                    }
                }

                one.Sort();
                jint.Sort();
                string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                Console.WriteLine($"{name,-10} onecma min {F(one[0]),8} med {F(one[n / 2]),8} | jint min {F(jint[0]),8} med {F(jint[n / 2]),8} | ratio min {F(one[0] / jint[0])} med {F(one[n / 2] / jint[n / 2])}");
            }

            return;
        }

        if (args.Length == 3 && args[0] == "loop")
        {
            // One kernel, many fresh engines: a steady workload for an external sampling profiler.
            // A name that is a file path runs that script instead, and the mean time per run is printed.
            string source = File.Exists(args[1]) ? File.ReadAllText(args[1]) : BenchWorkloads.All().First(x => x.Name == args[1]).Source;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long bytes0 = GC.GetAllocatedBytesForCurrentThread();
            int count = int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++)
            {
                new ScriptEngine(new ScriptEngineOptions { Mode = mode }).Evaluate(source);
            }

            Console.WriteLine((clock.Elapsed.TotalMilliseconds / count).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " ms/run, " + ((GC.GetAllocatedBytesForCurrentThread() - bytes0) / count / 1024) + " KB/run");
            return;
        }

        if (args.Length == 3 && args[0] == "phases")
        {
            // Where one fresh-engine run of a row spends its time: realm creation, parsing, and compiling plus running. Medians in ms.
            string source = BenchWorkloads.All().First(x => x.Name == args[1]).Source;
            int count = int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
            var create = new List<double>();
            var parse = new List<double>();
            var run = new List<double>();
            for (int i = 0; i < count; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
                create.Add(clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                _ = RecursiveAI.OneEcma.Syntax.JsParser.Parse(source, new RecursiveAI.OneEcma.Syntax.ParseOptions());
                parse.Add(clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                engine.Evaluate(source);
                run.Add(clock.Elapsed.TotalMilliseconds);
            }

            static string Med(List<double> l) => l.OrderBy(x => x).ElementAt(l.Count / 2).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine($"{args[1]} {mode}: create {Med(create)} ms, parse {Med(parse)} ms, parse+compile+run {Med(run)} ms (median of {count}); first run {run[0]:F1} ms");
            return;
        }

        if (args.Length >= 1 && args[0] == "platform-min")
        {
            // The platform rows without BenchmarkDotNet: each row alternates the two engines and reports the fastest and the median of N runs, which a busy host disturbs far less than a mean.
            PlatformBenchmarks.RunMin(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 25);
            return;
        }

        if (args.Length >= 1 && args[0] == "host-parts")
        {
            // Where a host call spends its time: the same 100,000-iteration loop around calls of different kinds. Fastest of N runs, in ms.
            PlatformBenchmarks.RunParts(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 25);
            return;
        }

        if (args.Length == 4 && args[0] == "phases")
        {
            ParseCompileBenchmarks.PrintPhases(args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        if (args.Length == 2 && args[0] == "areas")
        {
            // Which built-in areas one run of a row creates, and the median microseconds each area costs to create in a fresh engine.
            (_, string areaSource, _) = BenchWorkloads.All().First(x => x.Name == args[1]);
            var probe = new ScriptEngine();
            probe.Evaluate(areaSource);
            Console.WriteLine("started: " + string.Join(" ", Enum.GetValues<Area>().Where(a => probe.RealmForTests.AreaStarted(a))));
            var costs = new List<double>[Enum.GetValues<Area>().Length];
            for (int i = 0; i < costs.Length; i++)
            {
                costs[i] = new List<double>();
            }

            for (int n = 0; n < 2000; n++)
            {
                var e = new ScriptEngine();
                foreach (Area a in Enum.GetValues<Area>().Where(a => probe.RealmForTests.AreaStarted(a)))
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    e.RealmForTests.EnsureArea(a);
                    costs[(int)a].Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
                }
            }

            foreach (Area a in Enum.GetValues<Area>().Where(a => probe.RealmForTests.AreaStarted(a)))
            {
                costs[(int)a].Sort();
                Console.WriteLine($"{a,-12} {costs[(int)a][costs[(int)a].Count / 2]:F2} us");
            }

            return;
        }

        if (args.Length == 3 && args[0] == "fresh-loop")
        {
            // Fresh-engine evaluations of one row for N seconds, a steady workload for an external sampling profiler.
            (_, string loopSource, _) = BenchWorkloads.All().First(x => x.Name == args[1]);
            var loopClock = System.Diagnostics.Stopwatch.StartNew();
            while (loopClock.Elapsed.TotalSeconds < int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture))
            {
                var e = new ScriptEngine();
                _ = e.ToDisplayString(e.Evaluate(loopSource));
            }

            return;
        }

        if (args.Length == 4 && args[0] == "phase-loop")
        {
            // One phase (parse, compile) of one row for N seconds, a steady workload for an external sampling profiler.
            var pc = new ParseCompileBenchmarks { Script = args[2] };
            pc.Setup();
            Func<int> phase = args[1] == "parse" ? pc.Parse : pc.ParseAndCompile;
            var phaseClock = System.Diagnostics.Stopwatch.StartNew();
            while (phaseClock.Elapsed.TotalSeconds < int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture))
            {
                _ = phase();
            }

            return;
        }

        if (args.Length == 4 && args[0] == "platform-seq")
        {
            PlatformBenchmarks.RunSeq(args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args[3] == "fresh");
            return;
        }

        if (args.Length == 3 && args[0] == "platform-loop")
        {
            // One platform row on this engine for N seconds, a steady workload for an external sampling profiler.
            PlatformBenchmarks.RunLoop(args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        if (args.Length >= 1 && args[0] == "longrun")
        {
            LongRun(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 12);
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }

    private static int Verify()
    {
        int bad = 0;
        foreach ((string name, string source, object expected) in BenchWorkloads.All())
        {
            string? why = BenchWorkloads.WhyOneEcmaCannotRun(source, expected);
            string jint;
            try
            {
                jint = BenchWorkloads.Matches(expected, new Jint.Engine().Evaluate(source).ToString()) ? "ok" : "DIFFERENT";
            }
            catch (Exception e)
            {
                jint = "ERROR " + e.GetType().Name + ": " + e.Message;
            }

            Console.WriteLine($"{name,-10} len={(expected as string)?.Length.ToString() ?? "num"} oneecma={why ?? "ok"}  jint={jint}");
            bad += why is null && jint == "ok" ? 0 : 1;
        }

        return bad;
    }

    /// <summary>
    /// Runs every kernel in sequence in this one process, round after round, the way a long-lived host would, and prints the
    /// time of each kernel per round (a fresh engine per run, then one engine reused) so a slowdown that grows with the process
    /// age shows as a trend down a column.
    /// </summary>
    private static void LongRun(int rounds)
    {
        // Jint running one kernel in the same process is the control: machine contention moves both, a real slowdown only ours.
        string controlSource = BenchScripts.All.First(x => x.Name == "props").Source;
        Console.WriteLine("round  mode  " + string.Join(" ", BenchScripts.All.Select(x => x.Name.PadLeft(9))) + "  jint-props");
        var shared = BenchScripts.All.ToDictionary(x => x.Name, _ => new ScriptEngine());
        for (int round = 0; round < rounds; round++)
        {
            foreach (bool reuse in new[] { false, true })
            {
                var cells = new List<string>();
                foreach ((string name, string source, _) in BenchScripts.All)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 3; i++)
                    {
                        (reuse ? shared[name] : new ScriptEngine()).Evaluate(source);
                    }

                    cells.Add((sw.Elapsed.TotalMilliseconds / 3).ToString("F1", System.Globalization.CultureInfo.InvariantCulture).PadLeft(9));
                }

                var control = System.Diagnostics.Stopwatch.StartNew();
                new global::Jint.Engine().Evaluate(controlSource);
                Console.WriteLine($"{round,5}  {(reuse ? "reuse" : "fresh")} {string.Join(" ", cells)} {control.Elapsed.TotalMilliseconds,11:F1}");
            }
        }
    }
}

/// <summary>Reference row so the harness has something to run; engine rows join it as the engine grows.</summary>
[MemoryDiagnoser]
public class StartupBenchmarks
{
    private readonly string _script = "let s = 0; for (let i = 0; i < 1000; i++) s += i; s";

    /// <summary>Evaluates a small loop in a fresh Jint engine.</summary>
    [Benchmark(Baseline = true)]
    public object? JintSmallLoop() => new Jint.Engine().Evaluate(_script).ToObject();
}
