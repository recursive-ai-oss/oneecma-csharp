using BenchmarkDotNet.Attributes;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// Parse alone, and parse plus compile, on one warm process: what a small script costs before the first instruction runs.
/// Bytes per source character is the number to watch.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 2, iterationCount: 8)]
public class ParseCompileBenchmarks
{
    private string _source = string.Empty;

    /// <summary>The workload: the small mixed script, or a page bundle when its input is fetched.</summary>
    [ParamsSource(nameof(Workloads))]
    public string Script { get; set; } = "realistic";

    /// <summary>Rows available on this machine.</summary>
    public static IEnumerable<string> Workloads()
    {
        yield return "startup";
        yield return "realistic";
        foreach ((string name, _) in BundleWorkloads.All())
        {
            if (name is "preact" or "lodash")
            {
                yield return name;
            }
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        _source = Script == "realistic" ? Realistic : Script == "startup" ? "1 + 1;" : BundleWorkloads.All().First(x => x.Name == Script).Source;
        Console.WriteLine($"{Script}: {_source.Length} chars");
    }

    /// <summary>Lexing, parsing and scope analysis.</summary>
    [Benchmark]
    public int Parse() => JsParser.Parse(_source).Program.End;

    /// <summary>Parsing and compiling to bytecode.</summary>
    [Benchmark]
    public int ParseAndCompile()
    {
        ParseResult pr = JsParser.Parse(_source);
        return Compiler.CompileScript(pr.Program, pr.Source).Ops.Length;
    }

    internal static void PrintAllocations()
    {
        foreach (string name in Workloads())
        {
            var b = new ParseCompileBenchmarks { Script = name };
            b.Setup();
            long Measure(Func<int> f)
            {
                for (int i = 0; i < 20; i++)
                {
                    f();
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 20; i++)
                {
                    f();
                }

                return (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
            }

            long p = Measure(b.Parse);
            long pc = Measure(b.ParseAndCompile);
            long create = Measure(() => new ScriptEngine().GetHashCode());
            long whole = Measure(() => new ScriptEngine().Evaluate(b._source).GetHashCode());
            Console.WriteLine($"{name}: create engine {create} B, create+evaluate {whole} B, evaluate beyond parse+compile {whole - create - pc} B");
            Console.WriteLine($"{name}: chars {b._source.Length} parse {p} B ({p / (double)b._source.Length:F1}/char) compile {pc - p} B parse+compile {pc} B");
        }
    }

    /// <summary>Allocation by type from the runtime's sampled allocation events, for finding what a phase allocates.</summary>
    internal static void ProfileAllocations(string name, string phase, int rounds)
    {
        var b = new ParseCompileBenchmarks { Script = name };
        b.Setup();
        Func<int> f = phase == "parse" ? b.Parse : phase == "create" ? () => new ScriptEngine().GetHashCode() : phase == "run" ? () => new ScriptEngine().Evaluate(b._source).GetHashCode() : b.ParseAndCompile;
        for (int i = 0; i < 50; i++)
        {
            f();
        }

        using var listener = new AllocationListener();
        for (int i = 0; i < rounds; i++)
        {
            f();
        }

        listener.Print();
    }

    private sealed class AllocationListener : System.Diagnostics.Tracing.EventListener
    {
        private readonly Dictionary<string, long> _bytes = new();

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)1);
            }
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) == true && e.Payload is not null)
            {
                string type = e.Payload[e.PayloadNames!.IndexOf("TypeName")]?.ToString() ?? "?";
                lock (_bytes)
                {
                    _bytes[type] = _bytes.GetValueOrDefault(type) + 1;
                }
            }
        }

        internal void Print()
        {
            lock (_bytes)
            {
                foreach ((string t, long n) in _bytes.OrderByDescending(x => x.Value).Take(25))
                {
                    Console.WriteLine($"{n,6}  {t}");
                }
            }
        }
    }

    private const string Realistic = """
        const orders = [{ id: 1, items: [{ p: 10, q: 2 }, { p: 5, q: 1 }] }, { id: 2, items: [{ p: 7.5, q: 4 }] }];
        const totals = orders.map(o => ({ id: o.id, total: o.items.reduce((s, i) => s + i.p * i.q, 0) }));
        const best = totals.filter(t => t.total > 20).map(t => `#${t.id}:${t.total.toFixed(2)}`).join(',');
        JSON.parse(JSON.stringify({ best, n: Math.max(...totals.map(t => t.total)) })).n + best.length;
        """;
}
