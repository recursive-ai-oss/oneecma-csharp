using BenchmarkDotNet.Attributes;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// The per-operation cost of the public host API as a page runtime uses it: reading a property, calling a function, constructing, and
/// creating the first wrapper of a .NET object (a platform object whose interface chain has an [Unforgeable] attribute). Each row does
/// 100,000 operations per invocation and reports the cost of one (<see cref="OperationsPerInvokeAttribute"/>).
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 5, iterationCount: 30, invocationCount: 1, launchCount: 1)]
public class HostApiBenchmarks
{
    private const int Ops = 100000;
    private static readonly JsBrand s_target = new("EventTarget");
    private static readonly JsBrand s_event = new("Event", s_target);

    private ScriptEngine _engine = null!;
    private JsRealm _realm = null!;
    private JsObject _object = null!;
    private JsValue _function;
    private JsValue _constructor;
    private JsInterface _eventInterface = null!;
    private readonly JsValue[] _args = [JsValue.FromNumber(1), JsValue.FromNumber(2)];

    /// <summary>
    /// True: a fresh engine whose record log is replayable, so every operation is logged (what a host sees by default).
    /// False: the log is made not replayable first (a read by a symbol-less non-string key does that), so nothing is recorded.
    /// </summary>
    [Params(true, false)]
    public bool Recording { get; set; }

    // A fresh engine before every iteration (not timed), so each measured run records into a small log.
    [IterationSetup]
    public void Setup()
    {
        _engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = long.MaxValue / 4, MaxAllocatedBytes = long.MaxValue / 4 },
        });
        _realm = _engine.MainRealm;
        _engine.Evaluate("var data = { id: 7, name: 'x' }; function add(a, b) { return a + b; } var Point = class { constructor(x, y) { this.x = x; this.y = y; } }");
        _object = _realm.Get(_engine.Global, "data").AsObject!;
        _function = _realm.Get(_engine.Global, "add");
        _constructor = _realm.Get(_engine.Global, "Point");

        JsInterface target = _realm.DefineInterface(new JsInterfaceDefinition("EventTarget", s_target));
        target.Attribute("ready", _ => JsValue.True);
        _eventInterface = _realm.DefineInterface(new JsInterfaceDefinition("Event", s_event) { Parent = target });
        _eventInterface.Attribute("isTrusted", _ => JsValue.True, null, JsExtendedAttributes.Unforgeable);
        _eventInterface.Attribute("type", _ => JsValue.FromString("click"));
        if (!Recording)
        {
            _ = _realm.Get(_object, JsValue.FromNumber(1));
        }
    }

    [Benchmark(OperationsPerInvoke = Ops)]
    public double Get()
    {
        double n = 0;
        for (int i = 0; i < Ops; i++)
        {
            n += _realm.Get(_object, "id").AsNumber;
        }

        return n;
    }

    // BASELINE-CUT-START
    [Benchmark(OperationsPerInvoke = Ops)]
    public double TryGetData()
    {
        double n = 0;
        for (int i = 0; i < Ops; i++)
        {
            _ = _realm.TryGetData(_object, "id", out JsValue v);
            n += v.AsNumber;
        }

        return n;
    }
    // BASELINE-CUT-END

    [Benchmark(OperationsPerInvoke = Ops)]
    public double Call()
    {
        double n = 0;
        for (int i = 0; i < Ops; i++)
        {
            n += _realm.Call(_function, default, _args).AsNumber;
        }

        return n;
    }

    [Benchmark(OperationsPerInvoke = Ops)]
    public int Construct()
    {
        int n = 0;
        for (int i = 0; i < Ops; i++)
        {
            n += _realm.Construct(_constructor, _args).IsObject ? 1 : 0;
        }

        return n;
    }

    [Benchmark(OperationsPerInvoke = Ops)]
    public int NewObject()
    {
        int n = 0;
        for (int i = 0; i < Ops; i++)
        {
            n += _eventInterface.NewObject(new object()).Brand is null ? 0 : 1;
        }

        return n;
    }
}
