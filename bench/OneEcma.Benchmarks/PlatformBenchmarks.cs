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
    public void Setup() => Build();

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
