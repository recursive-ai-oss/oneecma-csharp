using System.Diagnostics;
using RecursiveAI.OneEcma.Shootout;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>Which part of the measurement the script is in.</summary>
internal enum Phase
{
    First,
    WarmUp,
    Warm,
}

/// <summary>One phase's totals: what the hooks counted and how long it took.</summary>
internal sealed class PhaseResult
{
    internal required Dictionary<FunctionCode, Profiling.Counts> Counts { get; init; }

    internal double Milliseconds { get; init; }

    internal long Instructions { get; init; }

    internal int Runs { get; init; }
}

internal static class Program
{
    private const string Usage = """
        usage: profile.sh <script.js | workload> [runs] [options]
          workload       a benchmark program: react-ssr, react-client, vue, preact-dom, ... (fetch with tools/bench-inputs/fetch.sh)
          runs           warm runs to measure (default 100)
          --warmup N     unmeasured runs between the first and the warm ones (default: as many as `runs`)
          --top N        functions described in detail (default 10)
          --call NAME    a function the script defines; one run is one call of it
          --inputs DIR   where the workloads' inputs are (default $ONEECMA_BENCH_INPUTS or ~/oneecma/bench-inputs)
          --no-counter   measure time only, as on a machine without hardware counters
          --friendly     run in ExecutionMode.Friendly
        """;

    private static int Main(string[] args)
    {
        string? target = null, call = null, inputs = null;
        int runs = 100, warmup = -1, top = 10;
        bool counter = true, friendly = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            bool value = i + 1 < args.Length;
            if (a == "--warmup" && value && int.TryParse(args[i + 1], out warmup))
            {
                i++;
            }
            else if (a == "--top" && value && int.TryParse(args[i + 1], out top))
            {
                i++;
            }
            else if (a == "--call" && value)
            {
                call = args[++i];
            }
            else if (a == "--inputs" && value)
            {
                inputs = args[++i];
            }
            else if (a == "--no-counter")
            {
                counter = false;
            }
            else if (a == "--friendly")
            {
                friendly = true;
            }
            else if (a.StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
            else if (target is null)
            {
                target = a;
            }
            else if (!int.TryParse(a, out runs) || runs < 1)
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
        }

        if (target is null)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        warmup = warmup < 0 ? runs : warmup;
        string source, name;
        if (File.Exists(target))
        {
            source = File.ReadAllText(target);
            name = target;
        }
        else if (Workloads.All.FirstOrDefault(w => w.Name == target) is { } workload)
        {
            inputs ??= Environment.GetEnvironmentVariable("ONEECMA_BENCH_INPUTS")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "oneecma", "bench-inputs");
            try
            {
                source = workload.Build(inputs);
            }
            catch (IOException e)
            {
                Console.Error.WriteLine($"cannot read the inputs of {target} in {inputs}: {e.Message}\nfetch them with tools/bench-inputs/fetch.sh, or name their directory with --inputs");
                return 2;
            }

            name = target + ".js";

            // The program is put together from several files; lines in the report are lines of this one, written beside the tool.
            string written = Path.Combine(AppContext.BaseDirectory, name);
            File.WriteAllText(written, source);
            Console.WriteLine("program: " + written);
            call ??= "__run";
        }
        else
        {
            Console.Error.WriteLine("no file or workload named " + target);
            return 2;
        }

        try
        {
            Measure(source, name, call, warmup, runs, top, counter, friendly);
            return 0;
        }
        catch (JsException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static void Measure(string source, string name, string? call, int warmup, int runs, int top, bool counter, bool friendly)
    {
        using var jit = new JitListener();
        using var instructions = counter ? InstructionCounter.ForCurrentThread() : null;
        using var sampler = new Sampler(instructions);
        var options = new ScriptEngineOptions
        {
            Mode = friendly ? ExecutionMode.Friendly : ExecutionMode.Fast,
            Limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, WallClockMs = 0 },
        };

        ScriptEngine NewEngine()
        {
            var engine = new ScriptEngine(options);
            sampler.Watch(engine);
            engine.DefineGlobalFunction("__print", 1, (_, a) =>
            {
                var parts = new string[a.Length];
                for (int i = 0; i < a.Length; i++)
                {
                    parts[i] = engine.ToDisplayString(a[i]);
                }

                Console.Error.WriteLine(string.Join(' ', parts));
                return JsValue.Undefined;
            });
            engine.Evaluate("if (typeof console === 'undefined') globalThis.console = { log: __print, error: __print, warn: __print, info: __print, debug: __print };", Report.Own);
            return engine;
        }

        // With a function to call, the script is loaded once and one run is one call; without, one run is the whole script in a new engine.
        PreparedSource? prepared = null;
        ScriptEngine? kept = null;
        void Run()
        {
            if (call is null)
            {
                NewEngine().Evaluate(prepared ??= PreparedSource.Script(source, name));
                return;
            }

            if (kept is null)
            {
                kept = NewEngine();
                kept.Evaluate(source, name);
            }

            kept.Evaluate(call + "()", Report.Own);
        }

        // The engine's own start is not the script's first run.
        NewEngine();
        Profiling.Functions = new(ReferenceEqualityComparer.Instance);

        PhaseResult Measured(Phase phase, int count)
        {
            sampler.Enter(phase);
            long i0 = instructions?.Read() ?? 0;
            long t0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                Run();
            }

            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            long executed = (instructions?.Read() ?? 0) - i0;
            sampler.Leave();
            var result = new PhaseResult { Counts = Profiling.Functions!, Milliseconds = ms, Instructions = executed, Runs = count };
            Profiling.Functions = new(ReferenceEqualityComparer.Instance);
            return result;
        }

        sampler.Start();
        PhaseResult first = Measured(Phase.First, 1);
        Measured(Phase.WarmUp, warmup);
        PhaseResult warm = Measured(Phase.Warm, runs);
        sampler.Stop();
        JitListener.Drain();
        new Report(sampler, jit, top, Console.Out).Write(name, first, warm, warmup, instructions is not null);
    }
}
