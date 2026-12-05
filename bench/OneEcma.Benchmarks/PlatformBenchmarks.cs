using BenchmarkDotNet.Attributes;
using RecursiveAI.OneEcma.Tests.MiniDom;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// DOM-like host calls in a long-lived engine: an accessor, a method and an indexed read, 100,000 each, on this engine's platform objects
/// (branded interface, accessors on the prototype, a legacy platform object for the list) and on Jint's CLR interop of the same C# objects.
/// The member names differ because Jint exposes the CLR names (<c>NodeType</c>, <c>GetAttribute</c>, <c>Count</c>).
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 2, iterationCount: 10)]
public class PlatformBenchmarks : IDisposable
{
    private const string OneEcmaAccessor = "{ let n = 0; for (let i = 0; i < 100000; i++) { n += el.nodeType; } n }";
    private const string JintAccessor = "{ let n = 0; for (let i = 0; i < 100000; i++) { n += el.NodeType; } n }";
    private const string OneEcmaMethod = "{ let n = 0; for (let i = 0; i < 100000; i++) { if (el.getAttribute('k') === 'v') n++; } n }";
    private const string JintMethod = "{ let n = 0; for (let i = 0; i < 100000; i++) { if (el.GetAttribute('k') === 'v') n++; } n }";
    private const string OneEcmaIndexed = "{ let n = 0; for (let p = 0; p < 100; p++) { for (let i = 0; i < list.length; i++) { n += list[i].nodeType; } } n }";
    private const string JintIndexed = "{ let n = 0; for (let p = 0; p < 100; p++) { for (let i = 0; i < list.Count; i++) { n += list[i].NodeType; } } n }";

    private ScriptEngine _one = null!;
    private global::Jint.Engine _jint = null!;
    private bool _checked;

    /// <summary>
    /// False: one long-lived engine, as a page runtime has, whose record log fills up and stops growing after the first iterations.
    /// True: both engines are rebuilt before every iteration (not timed), so each measured run records into an empty log.
    /// </summary>
    [Params(false, true)]
    public bool Fresh { get; set; }

    [IterationSetup]
    public void Rebuild()
    {
        if (Fresh)
        {
            _jint.Dispose();
            Build();
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        Build();
        WarmUp();
    }

    /// <summary>
    /// Runs every row on both engines for a couple of seconds before BenchmarkDotNet starts measuring. One invocation of these rows takes
    /// 7 to 30 ms, so a warm-up of 15 iterations is a quarter of a second, and the runtime's tiered compiler needs about that long just to
    /// start promoting the host-call path (it waits for 100 ms without new methods being compiled, counts 30 calls, then compiles in the
    /// background). Measured without this, the first dozen or two iterations ran 2 to 3 times slower than the rest, which showed up as a
    /// bimodal mean and a large standard deviation. The same warm-up serves both engines.
    /// </summary>
    private void WarmUp()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 2.5)
        {
            Rebuild();
            _ = OneEcmaAccessorRead();
            _ = OneEcmaMethodCall();
            _ = OneEcmaIndexedRead();
            _ = JintAccessorRead();
            _ = JintMethodCall();
            _ = JintIndexedRead();
        }
    }

    private void Build()
    {
        var window = new DomWindow();
        for (int i = 0; i < 1000; i++)
        {
            window.Document.Body.Append(new DomDivElement());
        }

        DomHtmlElement el = window.Document.Body;
        el.Attributes["k"] = "v";
        _one = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = long.MaxValue / 4, MaxAllocatedBytes = long.MaxValue / 4 },
            CreateGlobal = r => MiniDomRuntime.Create(r, window).WindowObject,
        });
        _one.Evaluate("var el = document.body, list = document.body.childNodes;");
        _jint = new global::Jint.Engine();
        _jint.SetValue("el", el);
        _jint.SetValue("list", el.Children);
        if (_checked)
        {
            return;
        }

        _checked = true;
        foreach ((string a, string b) in new[] { (OneEcmaAccessor, JintAccessor), (OneEcmaMethod, JintMethod), (OneEcmaIndexed, JintIndexed) })
        {
            string x = _one.ToDisplayString(_one.Evaluate(a));
            string y = _jint.Evaluate(b).ToString();
            if (x != y)
            {
                throw new InvalidOperationException("The engines disagree: " + x + " vs " + y);
            }
        }
    }

    /// <summary>Runs every row N times per engine and prints the fastest and the median time and the bytes allocated, for both log modes.</summary>
    internal static void RunMin(int runs)
    {
        foreach (bool fresh in new[] { false, true })
        {
            var b = new PlatformBenchmarks { Fresh = fresh };
            b.Build();
            (string Name, Func<string> One, Func<string> Jint)[] rows =
            [
                ("accessor", b.OneEcmaAccessorRead, b.JintAccessorRead),
                ("method", b.OneEcmaMethodCall, b.JintMethodCall),
                ("indexed", b.OneEcmaIndexedRead, b.JintIndexedRead),
            ];
            foreach ((string name, Func<string> one, Func<string> jint) in rows)
            {
                var oneMs = new List<double>();
                var jintMs = new List<double>();
                long oneBytes = 0;
                long jintBytes = 0;
                for (int i = 0; i < runs; i++)
                {
                    foreach (bool useOne in new[] { true, false })
                    {
                        b.Rebuild();
                        GC.Collect();
                        long a0 = GC.GetAllocatedBytesForCurrentThread();
                        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                        _ = useOne ? one() : jint();
                        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        long bytes = GC.GetAllocatedBytesForCurrentThread() - a0;
                        (useOne ? oneMs : jintMs).Add(ms);
                        if (useOne)
                        {
                            oneBytes = bytes;
                        }
                        else
                        {
                            jintBytes = bytes;
                        }
                    }
                }

                oneMs.Sort();
                jintMs.Sort();
                string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                if (Environment.GetEnvironmentVariable("OE_ALL") is not null) { Console.WriteLine("   ours: " + string.Join(" ", oneMs.Select(v => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))); }
                Console.WriteLine($"fresh={fresh,-5} {name,-9} onecma min {F(oneMs[0]),7} med {F(oneMs[runs / 2]),7} ms {oneBytes / 1024,7} KB | jint min {F(jintMs[0]),7} med {F(jintMs[runs / 2]),7} ms {jintBytes / 1024,7} KB | ratio min {F(oneMs[0] / jintMs[0])} med {F(oneMs[runs / 2] / jintMs[runs / 2])}");
            }
        }
    }

    /// <summary>Each run of one row on one long-lived engine, in order, so a change of speed over time (log filling and closing, tiering) shows.</summary>
    internal static void RunSeq(string row, int runs, bool fresh)
    {
        var b = new PlatformBenchmarks { Fresh = fresh };
        b.Build();
        Func<string> run = row switch { "accessor" => b.OneEcmaAccessorRead, "method" => b.OneEcmaMethodCall, _ => b.OneEcmaIndexedRead };
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < runs; i++)
        {
            b.Rebuild();
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _ = run();
            sb.Append(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
        }

        Console.WriteLine($"{row} fresh={fresh}: {sb}");
    }

    internal static void RunLoop(string row, int seconds)
    {
        // A row name ending in "-fresh" rebuilds the engine before every run, so each run records into an empty log.
        bool fresh = row.EndsWith("-fresh", StringComparison.Ordinal);
        row = row.Replace("-fresh", string.Empty, StringComparison.Ordinal);
        var b = new PlatformBenchmarks { Fresh = fresh };
        b.Build();
        Func<string> run = row switch
        {
            "accessor" => b.OneEcmaAccessorRead,
            "method" => b.OneEcmaMethodCall,
            _ => b.OneEcmaIndexedRead,
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            b.Rebuild();
            _ = run();
        }
    }

    internal static void RunParts(int runs)
    {
        var window = new DomWindow();
        window.Document.Body.Attributes["k"] = "v";
        var one = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = long.MaxValue / 4, MaxAllocatedBytes = long.MaxValue / 4 },
            CreateGlobal = r => MiniDomRuntime.Create(r, window).WindowObject,
        });
        one.DefineGlobalFunction("hostNum", 1, (_, _) => JsValue.FromNumber(3));
        one.Evaluate("var el = document.body; var plain = { get x() { return 3; }, y: 3 }; class C { get z() { return 3; } m() { return 3; } } var inst = new C();");
        // Fill the log so the rows below measure the closed-log path, then again with an open one by making a new engine per row set.
        (string, string)[] rows =
        [
            ("empty loop", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += 3; } n }"),
            ("Math.abs", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += Math.abs(3); } n }"),
            ("script getter", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += plain.x; } n }"),
            ("script method", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += inst.m(); } n }"),
            ("host function", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += hostNum(i); } n }"),
            ("platform accessor", "{ let n = 0; for (let i = 0; i < 100000; i++) { n += el.nodeType; } n }"),
            ("platform method", "{ let n = 0; for (let i = 0; i < 100000; i++) { if (el.getAttribute('k') === 'v') n++; } n }"),
        ];
        for (int pass = 0; pass < 2; pass++)
        {
            Console.WriteLine(pass == 0 ? "-- log open at first, closes within the first runs" : "-- log closed");
            foreach ((string name, string src) in rows)
            {
                var times = new List<double>();
                for (int i = 0; i < runs; i++)
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    one.Evaluate(src);
                    times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                }

                times.Sort();
                Console.WriteLine($"{name,-18} min {times[0].ToString("F2", System.Globalization.CultureInfo.InvariantCulture),7} ms  med {times[runs / 2].ToString("F2", System.Globalization.CultureInfo.InvariantCulture),7} ms  (replayable={one.RecordLog.IsReplayable})");
            }
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _jint.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public string JintAccessorRead() => _jint.Evaluate(JintAccessor).ToString();

    [Benchmark]
    public string OneEcmaAccessorRead() => _one.ToDisplayString(_one.Evaluate(OneEcmaAccessor));

    [Benchmark]
    public string JintMethodCall() => _jint.Evaluate(JintMethod).ToString();

    [Benchmark]
    public string OneEcmaMethodCall() => _one.ToDisplayString(_one.Evaluate(OneEcmaMethod));

    [Benchmark]
    public string JintIndexedRead() => _jint.Evaluate(JintIndexed).ToString();

    [Benchmark]
    public string OneEcmaIndexedRead() => _one.ToDisplayString(_one.Evaluate(OneEcmaIndexed));
}
