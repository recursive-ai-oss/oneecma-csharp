using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>What the optimizing tier is told about a site, from the interpreter and from compiled code, and that telling it changes nothing.</summary>
public class FeedbackTests
{
    // 0: the threshold is never reached, so the interpreter records. 1: compiled at the first call, so that compiled code records.
    public static TheoryData<int> Tiers() => [0, 1];

    private static ScriptEngine Engine(int tier, bool on = true)
    {
        OptSettings.ForThisThread = on ? new OptSettings { LoopsOnly = false, Threshold = int.MaxValue, RecordAfter = 0, MaxInlineDepth = 1, Feedback = RecordedFeedback.Instance } : null;
        try
        {
            return new ScriptEngine(new ScriptEngineOptions
            {
                CompileHotCode = true,
                CompileThreshold = tier == 0 ? int.MaxValue : 1,
                HotThreshold = tier > 0 ? int.MaxValue : 0,
            });
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }
    }

    private static JsValue Run(ScriptEngine engine, string source) => engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);

    private static FunctionCode Code(ScriptEngine engine, string name) => ((ScriptFunction)Run(engine, name).Ref!).Code;

    private static List<SiteFeedback> Sites(FunctionCode code, params Op[] ops)
    {
        var found = new List<SiteFeedback>();
        for (int pc = 0; pc < code.Ops.Length; pc++)
        {
            if (ops.Contains(Jit.Analysis.Plain(code.Ops[pc].Op)))
            {
                found.Add(RecordedFeedback.Instance.At(code, pc));
            }
        }

        return found;
    }

    private static SiteFeedback Site(FunctionCode code, params Op[] ops) => Assert.Single(Sites(code, ops));

    [Theory]
    [MemberData(nameof(Tiers))]
    public void CallTargetsAreCounted(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, "function a() { return 1; } function b() { return 2; } function call(f) { return f(-1); } call(b); call(a); call(a); call(Math.abs);");

        SiteFeedback site = Site(Code(engine, "call"), Op.Call);
        Assert.True(site.Ran);
        Assert.False(site.Megamorphic);
        Assert.Equal(3, site.Targets!.Length);
        Assert.Equal((Code(engine, "a"), 2), (site.Targets[0].Code, site.Targets[0].Count));
        Assert.Contains(site.Targets, t => ReferenceEquals(t.Code, Code(engine, "b")));
        Assert.Contains(site.Targets, t => t.Builtin is not null && t.Code is null);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void ConstructorsAreTargetsAndFiveCalleesAreTooMany(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, "function P() {} function make() { return new P(); } make();");
        Run(engine, "function many(f) { return f(); } many(() => 1); many(() => 2); many(() => 3); many(() => 4); many(() => 5);");

        Assert.Same(Code(engine, "P"), Assert.Single(Site(Code(engine, "make"), Op.New).Targets!).Code);
        SiteFeedback many = Site(Code(engine, "many"), Op.Call);
        Assert.True(many.Megamorphic);
        Assert.Empty(many.Targets!);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void EveryShapeOfAPropertySiteIsKept(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, 
            "function read(o) { return o.x; } function write(o) { o.x = 2; } var proto = { x: 1 };" +
            "var own = { x: 1 }, other = { y: 0, x: 1 }, inherits = Object.create(proto);" +
            "for (let i = 0; i < 3; i++) { read(own); read(other); read(inherits); write(own); write(other); }");

        SiteFeedback read = Site(Code(engine, "read"), Op.GetProp);
        Assert.Equal(3, read.Properties!.Length);
        Assert.False(read.Megamorphic);
        Assert.Equal(2, read.Properties.Count(p => p.Holder is null));
        SeenProperty inherited = Assert.Single(read.Properties, p => p.Holder is not null);
        Assert.Same(inherited.Holder!.Shape, inherited.HolderShape);
        Assert.Equal(2, Site(Code(engine, "write"), Op.SetProp, Op.SetPropStrict).Properties!.Length);

        Run(engine, "read({ a: 0, x: 1 }); read({ b: 0, x: 1 });");
        Assert.True(Site(Code(engine, "read"), Op.GetProp).Megamorphic);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void ObjectsNoCacheHoldsGiveNoShapes(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, 
            "function read(o) { return o.x; } function write(o) { o.x = 2; } var p = new Proxy({ x: 1 }, {});" +
            "for (let i = 0; i < 3; i++) { read(p); write(p); }");

        SiteFeedback read = Site(Code(engine, "read"), Op.GetProp);
        Assert.True(read.Ran);
        Assert.Null(read.Properties);
        Assert.Null(Site(Code(engine, "write"), Op.SetProp, Op.SetPropStrict).Properties);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void OperandTypesAreWhatLeftTheNumberPath(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, 
            "function add(a, b) { return a + b; } function sub(a, b) { return a - b; } function less(a, b) { if (a < b) return 1; return 0; }" +
            "function numbers(a, b) { return a * b; } function same(a, b) { return a === b; }" +
            "add('s', 1); add(undefined, null); sub({}, true); less('a', 'b'); numbers(2, 3); same(1, 2);");

        SiteFeedback add = Site(Code(engine, "add"), Op.Add);
        Assert.Equal((TypeSet.String | TypeSet.Undefined, TypeSet.Number | TypeSet.Null), (add.Left, add.Right));
        SiteFeedback sub = Site(Code(engine, "sub"), Op.Sub);
        Assert.Equal((TypeSet.Object, TypeSet.Boolean), (sub.Left, sub.Right));
        SiteFeedback less = Site(Code(engine, "less"), Op.Lt);
        Assert.Equal((TypeSet.String, TypeSet.String), (less.Left, less.Right));
        SiteFeedback numbers = Site(Code(engine, "numbers"), Op.Mul);
        Assert.Equal((TypeSet.Number, TypeSet.Number), (numbers.Left, numbers.Right));
        Assert.Equal(TypeSet.Any, Site(Code(engine, "same"), Op.StrictEq).Left);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void ElementSitesRecordWhatIsNotAnArrayWithANumber(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, 
            "function get(o, k) { return o[k]; } function set(o, k) { o[k] = 1; } function array(o, k) { return o[k]; } function method(o, k) { return o[k](); } function fixed(o) { return o['a']; }" +
            "get({ x: 1 }, 'x'); get('abc', 0); set(new Uint8Array(1), 0); set(function () {}, Symbol()); array([1], 0); method({ m() {} }, 'm'); fixed({ a: 1 });");
        Assert.Equal(TypeSet.String, Site(Code(engine, "method"), Op.GetElemMethod).Right);
        Assert.Equal(TypeSet.Object, Site(Code(engine, "fixed"), Op.GetElem).Left);

        SiteFeedback get = Site(Code(engine, "get"), Op.GetElem);
        Assert.Equal((TypeSet.Object | TypeSet.String, TypeSet.String | TypeSet.Number), (get.Left, get.Right));
        SiteFeedback set = Site(Code(engine, "set"), Op.SetElem, Op.SetElemStrict);
        Assert.Equal((TypeSet.Object | TypeSet.Function, TypeSet.Number | TypeSet.Symbol), (set.Left, set.Right));
        SiteFeedback array = Site(Code(engine, "array"), Op.GetElem);
        Assert.Equal((TypeSet.Array, TypeSet.Number), (array.Left, array.Right));
    }

    // With the tiers taking over as they do by themselves: the sites of a function that ends up frameless were seen on the way
    // there, and that is enough to inline what they call.
    [Theory]
    [InlineData(100, 200)]
    [InlineData(1, 50)]
    [InlineData(1000, 3)]
    public void TheBuilderInlinesWhatAFunctionCalledOnItsWayToCompiledCode(int compile, int hot)
    {
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Threshold = int.MaxValue, MaxInlineDepth = 1 };
        ScriptEngine engine;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = compile, HotThreshold = hot });
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        Run(engine,
            "function double(x) { return x * 2; } var o = { bump: function (x) { return x + 1; } };" +
            "function f(i) { return double(i) + o.bump(i) + Math.abs(-i); }" +
            "var t = 0; for (let i = 0; i < 20000; i++) t += f(i);");

        FunctionCode f = Code(engine, "f");
        List<SiteFeedback> calls = Sites(f, Op.Call);
        Assert.Equal(3, calls.Count);
        Assert.Same(Code(engine, "double"), Assert.Single(calls[0].Targets!).Code);
        Assert.Same(Code(engine, "o.bump"), Assert.Single(calls[1].Targets!).Code);
        Assert.NotNull(Assert.Single(calls[2].Targets!).Builtin);

        Graph graph = Assert.IsType<Graph>(Builder.Build(f, RecordedFeedback.Instance, maxInlineDepth: 3));
        Assert.Equal(2, graph.Blocks.SelectMany(b => b.Nodes).Count(n => n.Op == IrOp.EnterInline));
    }

    // Code compiled before the interpreter has run it at all, as code taken over from another realm is, and calls that go
    // from one frameless function straight to another.
    [Fact]
    public void CompiledCallSitesNoteTheirCalleesWithoutTheInterpreter()
    {
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Threshold = int.MaxValue, MaxInlineDepth = 1 };
        ScriptEngine engine;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1, HotThreshold = 1 });
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        Run(engine,
            "function g(x) { return x + 1; } function h(x) { return x + 2; } function f(c, i) { return c(i) + Math.abs(i); }" +
            "var t = 0; for (let i = 0; i < 100; i++) t += f(g, i); for (let i = 0; i < 100; i++) t += f(h, i);");

        FunctionCode f = Code(engine, "f");
        Assert.NotNull(f.Free);
        List<SiteFeedback> calls = Sites(f, Op.Call);
        Assert.Equal([Code(engine, "g"), Code(engine, "h")], calls[0].Targets!.Select(t => t.Code!).OrderBy(c => c.Name));
        Assert.All(calls[0].Targets!, t => Assert.InRange(t.Count, 90, 100));
        Assert.NotNull(Assert.Single(calls[1].Targets!).Builtin);
    }

    private const string Mixed =
        "function P(x) { this.x = x; } P.prototype.get = function () { return this.x; };" +
        "function f(p, i) { var o = { k: i }; return p.get() + o['k'] + ('s' + i < 's5' ? 1 : 0) + [i][0]; }" +
        "var t = ''; for (let i = 0; i < 40; i++) t += f(new P(i), i); t";

    [Theory]
    [MemberData(nameof(Tiers))]
    public void NothingIsRecordedWithTheTierOff(int tier)
    {
        ScriptEngine engine = Engine(tier, on: false);
        Run(engine, Mixed);

        FunctionCode f = Code(engine, "f");
        for (int pc = 0; pc < f.Ops.Length; pc++)
        {
            Assert.Null(f.CallsAt(pc));
            Assert.Equal(TypeSet.None, f.LeftTypes(pc));
        }

        Assert.All(f.Caches, c => Assert.Null(c?.Seen));
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void RecordingChangesNoResultBillOrRecording(int tier)
    {
        ScriptEngine off = Engine(tier, on: false);
        ScriptEngine on = Engine(tier);

        Assert.Equal(Run(off, Mixed).ToString(), Run(on, Mixed).ToString());
        Assert.Equal(off.AgentInternal.Allocated, on.AgentInternal.Allocated);
        Assert.Equal(off.AgentInternal.FuelRemaining, on.AgentInternal.FuelRemaining);
        Assert.Equal(off.RecordLog.ToArray(), on.RecordLog.ToArray());
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void CallAndApplyNameTheFunctionTheyRun(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine,
            "function a(x) { return x; } function b(x) { return x; }" +
            "function call(f) { return f.call(null, 1); } function apply(f) { return f.apply(null, [1]); } function both(f) { return f.call(null); }" +
            "function bound(f) { return f.call(null); }" +
            "call(a); call(a); apply(Math.abs); both(a); both(b); bound(a.bind(null)); bound(a);");

        SiteFeedback call = Site(Code(engine, "call"), Op.Call);
        Assert.NotNull(Assert.Single(call.Targets!).Builtin);
        Assert.Equal((Code(engine, "a"), 2), (call.Forwarded!.Value.Code, call.Forwarded.Value.Count));
        Assert.NotNull(Site(Code(engine, "apply"), Op.Call).Forwarded!.Value.Builtin);
        Assert.Null(Site(Code(engine, "both"), Op.Call).Forwarded);
        Assert.Null(Site(Code(engine, "bound"), Op.Call).Forwarded);
    }

    // Each evaluation makes its functions anew, as each frame that loads a script does.
    [Fact]
    public void CallsOfAllCodeWithOneBytecodeCountTowardsOptimizing()
    {
        var settings = new OptSettings { LoopsOnly = false, Threshold = 50, KnownThreshold = 10, Backend = new Backend(), Log = [], MaxInlineDepth = 3 };
        OptSettings.ForThisThread = settings;
        ScriptEngine engine;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1, HotThreshold = 1 });
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        const string source = "(function () { function f(x) { return x + 1; } (function () { for (var i = 0; i < 40; i++) f(i); })(); return f; })()";
        FunctionCode first = ((ScriptFunction)Run(engine, source).Ref!).Code;
        Assert.IsNotType<OptData>(first.Free?.Target);
        FunctionCode second = ((ScriptFunction)Run(engine, source).Ref!).Code;
        Assert.NotSame(first, second);
        Assert.Same(first.Share, second.Share);
        Assert.IsType<OptData>(second.Free?.Target);

        // A guess that failed in one is not made in the other.
        (second.FailedGuesses ??= []).Add(1);
        Assert.Contains(1, first.FailedGuesses!);
    }

    // Every call with a note costs, so a function that is never optimized stops making them.
    [Fact]
    public void CompiledCodeStopsNotingAfterEnoughCalls()
    {
        ScriptEngine engine = Engine(1);
        Run(engine, "function a() {} function call(f) { f(); } for (let i = 0; i < 2000; i++) call(a);");

        FunctionCode code = Code(engine, "call");
        Assert.True(code.CallsSettled);
        SeenTarget target = Assert.Single(Site(code, Op.Call).Targets!);
        Assert.Same(Code(engine, "a"), target.Code);
        Assert.InRange(target.Count, 1, 600);
    }

    // Code run a handful of times costs no notes: it says little, and most code is like that.
    [Fact]
    public void TheInterpreterRecordsNothingForAFunctionsFirstCalls()
    {
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Threshold = int.MaxValue, MaxInlineDepth = 1 };
        ScriptEngine engine;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = int.MaxValue });
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        Run(engine, "function a() {} function few(f, s) { f(); return s + 1; } function often(f, s) { f(); return s + 1; }" +
            "for (let i = 0; i < 5; i++) few(a, 'x'); for (let i = 0; i < 50; i++) often(a, 'x');");

        Assert.False(Site(Code(engine, "few"), Op.Call).Ran);
        Assert.Equal(TypeSet.Number, Site(Code(engine, "few"), Op.Add).Left);
        Assert.Same(Code(engine, "a"), Assert.Single(Site(Code(engine, "often"), Op.Call).Targets!).Code);
        Assert.Equal(TypeSet.String, Site(Code(engine, "often"), Op.Add).Left);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void TypeNotesStopWhenTheyTellNothingNew(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, "function add(a) { return a + 1; } for (let i = 0; i < 3000; i++) add('s'); add(null);");

        // What came after the allowance was spent is not noted: a guard made without it fails once.
        Assert.Equal(TypeSet.String, Site(Code(engine, "add"), Op.Add).Left);
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void BoundFunctionsNameWhatTheyLeadTo(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine,
            "function a(x) { return x; } function b() {}" +
            "function one(f) { return f(1); } function two(f) { return f(1); } function mixed(f) { return f(1); }" +
            "var bound = a.bind(null).bind(null); one(bound); one(a.bind(2)); two(Math.abs.bind(null)); mixed(a.bind(null)); mixed(b.bind(null));");

        SiteFeedback one = Site(Code(engine, "one"), Op.Call);
        Assert.True(one.Ran);
        Assert.Empty(one.Targets!);
        Assert.Equal((Code(engine, "a"), 2), (one.Bound!.Value.Code, one.Bound.Value.Count));
        Assert.NotNull(Site(Code(engine, "two"), Op.Call).Bound!.Value.Builtin);
        Assert.Null(Site(Code(engine, "mixed"), Op.Call).Bound);
    }

    // A site that has had one shape keeps no list beside its cache; one that gets a second starts one with both.
    [Theory]
    [MemberData(nameof(Tiers))]
    public void AListOfShapesStartsAtTheSecondShape(int tier)
    {
        ScriptEngine engine = Engine(tier);
        Run(engine, "function read(o) { return o.x; } var one = { x: 1 }; for (let i = 0; i < 3; i++) read(one);");
        FunctionCode read = Code(engine, "read");
        Assert.All(read.Caches, c => Assert.Null(c?.Seen));
        Shape first = Assert.Single(Site(read, Op.GetProp).Properties!).Receiver;

        Run(engine, "read({ y: 0, x: 1 });");
        Assert.Contains(Site(read, Op.GetProp).Properties!, p => ReferenceEquals(p.Receiver, first));
        Assert.Equal(2, Site(read, Op.GetProp).Properties!.Length);
    }
}
