using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RecursiveAI.OneEcma.Shootout;

/// <summary>One engine under test: a long-lived global realm that evaluates source text and returns the completion value as text.</summary>
internal interface IEngine : IDisposable
{
    string Evaluate(string code);
}

/// <summary>This engine, with the lifetime budgets lifted so that a long steady-state run measures speed rather than the limits.</summary>
internal sealed class OwnEngine : IEngine
{
    private readonly ScriptEngine _engine;

    public OwnEngine(ExecutionMode mode, bool compile = true, bool page = false) => _engine = new ScriptEngine(new ScriptEngineOptions
    {
        Mode = mode,
        CompileHotCode = compile,
        ExplainErrors = false,

        // A browser reports a rejection nobody handled and carries on; it does not fail the script that left it.
        ThrowOnUnhandledRejection = !page,
        Limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue },
    });

    public string Evaluate(string code)
    {
        JsValue v = _engine.Evaluate(code);
        return v.IsString ? v.AsString : _engine.ToDisplayString(v);
    }

    public void Dispose()
    {
    }
}

internal sealed class NilEngine : IEngine
{
    private readonly NiL.JS.Core.Context _context = new();

    public string Evaluate(string code) => _context.Eval(code).ToString()!;

    public void Dispose()
    {
    }
}

internal sealed class YantraEngine : IEngine
{
    private readonly Pump _pump = new();
    private readonly YantraJS.Core.JSContext _context;

    public YantraEngine()
    {
        // Its promises post their jobs to the current synchronization context, so the host supplies one and runs what was posted.
        SynchronizationContext.SetSynchronizationContext(_pump);
        _context = new();
    }

    public string Evaluate(string code)
    {
        string result = _context.Eval(code).ToString()!;
        _pump.Run();
        return result;
    }

    public void Dispose() => _context.Dispose();

    private sealed class Pump : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _posted = new();

        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public override SynchronizationContext CreateCopy() => this;

        public void Run()
        {
            while (_posted.TryDequeue(out var job))
            {
                job.Callback(job.State);
            }
        }
    }
}

internal sealed class JurassicEngine : IEngine
{
    private readonly Jurassic.ScriptEngine _engine = new();

    public string Evaluate(string code) => Convert.ToString(_engine.Evaluate(code), CultureInfo.InvariantCulture)!;

    public void Dispose()
    {
    }
}

internal sealed class JintEngine : IEngine
{
    private readonly Jint.Engine _engine = new();

    public string Evaluate(string code) => _engine.Evaluate(code).ToString();

    public void Dispose() => _engine.Dispose();
}

/// <summary>
/// One workload on one engine in this process. The script defines <c>__run()</c>, which does one iteration and returns a string (or
/// <c>"async"</c>, leaving the string in <c>__out</c> once the job queue has drained), and optionally <c>__check()</c>, which throws if
/// what the iterations built is wrong. A line starting with <c>R</c> reports what is known so far, so a timeout keeps the cold numbers.
/// </summary>
internal static class Child
{
    internal static IEngine Create(string name, bool page = false) => name switch
    {
        "oneecma" => new OwnEngine(ExecutionMode.Fast, page: page),
        "oneecma-interpreted" => new OwnEngine(ExecutionMode.Fast, compile: false, page: page),
        "oneecma-friendly" => new OwnEngine(ExecutionMode.Friendly, page: page),
        "jint" => new JintEngine(),
        "niljs" => new NilEngine(),
        "yantra" => new YantraEngine(),
        "jurassic" => new JurassicEngine(),
        _ => throw new ArgumentException("unknown engine " + name),
    };

    public static int Run(string engineName, string file, double warmMs, double measureMs, bool coldOnly)
    {
        var report = new Measurement();
        try
        {
            if (file.EndsWith(".site", StringComparison.Ordinal))
            {
                return RunSite(engineName, File.ReadAllLines(file), report);
            }

            string source = File.ReadAllText(file);
            long allocated = GC.GetTotalAllocatedBytes(precise: true);
            long t0 = Stopwatch.GetTimestamp();
            using IEngine engine = Create(engineName);
            engine.Evaluate(source);
            long t1 = Stopwatch.GetTimestamp();
            string first = Once(engine);
            long t2 = Stopwatch.GetTimestamp();
            report.LoadMs = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
            report.FirstMs = Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds;
            report.ColdAllocBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            report.Result = Hash(first);
            Emit(report);
            if (coldOnly)
            {
                return 0;
            }

            string last = first;
            long warm = Stopwatch.GetTimestamp();
            for (int i = 0; i < 2 || (Stopwatch.GetElapsedTime(warm).TotalMilliseconds < warmMs && i < 2000); i++)
            {
                last = Once(engine);
            }

            var times = new List<double>();
            long start = Stopwatch.GetTimestamp();
            allocated = GC.GetTotalAllocatedBytes(precise: true);
            TimeSpan paused = GC.GetTotalPauseDuration();
            while (times.Count < 3 || (Stopwatch.GetElapsedTime(start).TotalMilliseconds < measureMs && times.Count < 2000))
            {
                long a = Stopwatch.GetTimestamp();
                last = Once(engine);
                double d = Stopwatch.GetElapsedTime(a).TotalMilliseconds;
                times.Add(d);
                if (d > 1000 || times.Count == 3)
                {
                    Summarize(report, times, GC.GetTotalAllocatedBytes(precise: true) - allocated);
                    Emit(report);
                }
            }

            Summarize(report, times, GC.GetTotalAllocatedBytes(precise: true) - allocated);
            report.SteadyGcPercent = 100 * (GC.GetTotalPauseDuration() - paused).TotalMilliseconds / Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            engine.Evaluate("typeof __check === 'function' && __check()");
            report.SteadyResult = Hash(last);
            report.Done = true;
            Emit(report);
            return 0;
        }
        catch (Exception e)
        {
            // Any failure is a row in the table, never the end of the run.
            string message = e.GetType().Name + ": " + e.Message;
            report.Error = message.Length > 600 ? message[..600] : message;
            Emit(report);
            return 1;
        }
    }

    // A page: its scripts run one after another in one realm, and a script that fails does not stop the ones after it, as in a
    // browser. The first file is the environment stand-in and is not counted.
    private static int RunSite(string engineName, string[] files, Measurement report)
    {
        string[] sources = files.Select(File.ReadAllText).ToArray();
        using IEngine engine = Create(engineName, page: true);
        engine.Evaluate(sources[0]);
        int ran = 0;
        long ranChars = 0, allChars = 0;
        var errors = new List<string>();
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 1; i < sources.Length; i++)
        {
            allChars += sources[i].Length;
            try
            {
                engine.Evaluate(sources[i]);
                ran++;
                ranChars += sources[i].Length;
            }
            catch (Exception e)
            {
                string text = $"#{i}: {e.GetType().Name}: {e.Message}".ReplaceLineEndings(" ");
                errors.Add(text.Length > 160 ? text[..160] : text);
            }

            report.LoadMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            report.Result = $"{ran} of {sources.Length - 1} scripts, {100 * ranChars / Math.Max(1, allChars)}% of characters run so far";
            Emit(report);
        }

        report.Result = $"{ran} of {sources.Length - 1} scripts, {100 * ranChars / Math.Max(1, allChars)}% of characters | {string.Join(" | ", errors.Take(4))}";
        report.Done = true;
        Emit(report);
        return 0;
    }

    private static string Once(IEngine engine)
    {
        string result = engine.Evaluate("__run()");
        return result == "async" ? engine.Evaluate("String(__out)") : result;
    }

    private static void Summarize(Measurement m, List<double> times, long allocated)
    {
        var sorted = times.ToArray();
        Array.Sort(sorted);
        m.SteadyMs = sorted[sorted.Length / 2];
        m.Iterations = sorted.Length;
        m.SteadyAllocBytes = allocated / sorted.Length;
    }

    private static string Hash(string s) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16] + ":" + (s.Length > 120 ? s[..120] : s);

    private static void Emit(Measurement m)
    {
        m.PeakRssKb = PeakRssKb();
        Console.WriteLine("R " + JsonSerializer.Serialize(m, ShootoutJson.Default.Measurement));
        Console.Out.Flush();
    }

    private static long PeakRssKb()
    {
        const string Status = "/proc/self/status";
        if (File.Exists(Status))
        {
            foreach (string line in File.ReadLines(Status))
            {
                if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
                {
                    return long.Parse(line.AsSpan(6, line.Length - 8).Trim(), CultureInfo.InvariantCulture);
                }
            }
        }

        using var self = Process.GetCurrentProcess();
        return self.PeakWorkingSet64 / 1024;
    }
}
