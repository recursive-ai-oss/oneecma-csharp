using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// What preparing saves a host that runs the same files in engine after engine: the time a later engine takes to evaluate them from
/// text and from prepared sources, and what the prepared sources hold.
/// </summary>
internal static class PreparedMeasure
{
    /// <summary>
    /// Runs <c>prepared &lt;rounds&gt; &lt;prelude.js or -&gt; &lt;file or directory&gt;...</c>. The files of one argument run in name order in one engine;
    /// a script that throws does not stop the next one. A <c>.mjs</c> file is run as a module.
    /// </summary>
    internal static void Run(int rounds, string? prelude, string[] arguments)
    {
        string setup = prelude is null ? string.Empty : File.ReadAllText(prelude);
        Console.WriteLine($"name, Mchars, ran | prepare ms | later engine: text ms, prepared ms | first engine on a new prepared ms | retained MB (fastest of {rounds})");
        foreach (string argument in arguments)
        {
            string[] files = Directory.Exists(argument) ? [.. Directory.GetFiles(argument).Order(StringComparer.Ordinal)] : [argument];
            (string Name, string Text)[] sources = [.. files.Select(f => (Path.GetFileName(f), File.ReadAllText(f)))];

            double text = double.MaxValue, prepare = double.MaxValue, first = double.MaxValue, later = double.MaxValue;
            int ran = 0;
            RunText(setup, sources);
            for (int i = 0; i < rounds; i++)
            {
                text = Math.Min(text, Time(() => ran = RunText(setup, sources)));
                PreparedSource[] prepared = [];
                prepare = Math.Min(prepare, Time(() => prepared = Prepare(sources)));
                first = Math.Min(first, Time(() => Check(ran, RunPrepared(setup, prepared))));
                later = Math.Min(later, Time(() => Check(ran, RunPrepared(setup, prepared))));
            }

            double chars = sources.Sum(s => (double)s.Text.Length);
            string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);
            Console.WriteLine($"{Path.GetFileName(argument)}, {(chars / 1e6).ToString("F2", CultureInfo.InvariantCulture)}, {ran}/{sources.Length} | {F(prepare)} | {F(text)}, {F(later)} | {F(first)} | {F(Retained(setup, sources) / 1e6)}");
        }
    }

    private static double Time(Action work)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long start = Stopwatch.GetTimestamp();
        work();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static void Check(int expected, int ran)
    {
        if (ran != expected)
        {
            throw new InvalidOperationException($"{ran} scripts ran prepared, {expected} as text");
        }
    }

    private static PreparedSource[] Prepare((string Name, string Text)[] sources)
        => [.. sources.Select(s => IsModule(s.Name) ? PreparedSource.Module(s.Text, s.Name) : PreparedSource.Script(s.Text, s.Name))];

    private static bool IsModule(string name) => name.EndsWith(".mjs", StringComparison.Ordinal);

    private static int RunText(string setup, (string Name, string Text)[] sources)
    {
        var host = new InMemoryModuleHost(1);
        foreach ((string name, string text) in sources.Where(s => IsModule(s.Name)))
        {
            host.Add(name, text);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ExplainErrors = false, ThrowOnUnhandledRejection = false });
        engine.Evaluate(setup);
        int ran = 0;
        foreach ((string name, string text) in sources)
        {
            ran += Runs(() => _ = IsModule(name) ? engine.EvaluateModule(name) : engine.Evaluate(text, name));
        }

        return ran;
    }

    private static int RunPrepared(string setup, PreparedSource[] sources)
    {
        var host = new InMemoryModuleHost(1);
        foreach (PreparedSource module in sources.Where(s => s.IsModule))
        {
            host.Add(module);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ExplainErrors = false, ThrowOnUnhandledRejection = false });
        engine.Evaluate(setup);
        int ran = 0;
        foreach (PreparedSource s in sources)
        {
            ran += Runs(() => _ = s.IsModule ? engine.EvaluateModule(s.Source.Name) : engine.Evaluate(s));
        }

        return ran;
    }

    private static int Runs(Action script)
    {
        try
        {
            script();
            return 1;
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            return 0;
        }
    }

    // Prepared sources that two engines have run, the engines dropped. In a method of its own so nothing else stays referenced.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Retained(string setup, (string Name, string Text)[] sources)
    {
        var held = new List<PreparedSource[]> { PreparedAndRun(setup, sources) };
        long before = GC.GetTotalMemory(true);
        held.Add(PreparedAndRun(setup, sources));
        held.Add(PreparedAndRun(setup, sources));
        long after = GC.GetTotalMemory(true);
        GC.KeepAlive(held);
        return (after - before) / 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PreparedSource[] PreparedAndRun(string setup, (string Name, string Text)[] sources)
    {
        PreparedSource[] prepared = Prepare(sources);
        RunPrepared(setup, prepared);
        RunPrepared(setup, prepared);
        return prepared;
    }
}
