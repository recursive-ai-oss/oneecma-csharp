namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Chains of platform objects with named properties (Web IDL 3.9.7): a lookup takes work in proportion to the chain, answers as the
/// standard's steps do, and meets the limits whatever stands between the objects.
/// </summary>
public sealed class PlatformChainTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Counter
    {
        public long Calls;
        public int Traps;
    }

    /// <summary>Every object supports the name "k".</summary>
    private sealed class NamedK(Counter counter) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            counter.Calls++;
            value = JsValue.FromNumber(1);
            return name == "k";
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names) => names.Add("k");
    }

    private static void Define(ScriptEngine engine, Counter counter)
    {
        JsRealm realm = engine.MainRealm;
        JsInterface item = realm.DefineInterface(new JsInterfaceDefinition("Item", new JsBrand("Item")) { LegacyHandler = new NamedK(counter) });
        engine.DefineGlobalFunction("item", 0, (_, _) => JsValue.FromObject(item.NewObject(new object())));
        engine.DefineGlobalFunction("windowProxy", 1, (_, a) => JsValue.FromObject(realm.NewWindowProxy(a[0].AsObject!)));
        engine.DefineGlobalFunction("trapped", 0, (_, _) =>
        {
            counter.Traps++;
            return default;
        });
    }

    private static ScriptEngine Engine(Counter counter, EngineLimits? limits = null)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits ?? new EngineLimits { Fuel = 50_000_000 } });
        Define(engine, counter);
        return engine;
    }

    private static string Chain(int length, string link) => $"var c = item(); for (var i = 1; i < {length}; i++) c = Object.setPrototypeOf(item(), {link});";

    private const string Plain = "c";
    private const string EmptyProxy = "new Proxy(c, {})";
    private const string GetProxy = "new Proxy(c, { get: (t, k, r) => Reflect.get(t, k, r) })";
    private const string Window = "windowProxy(c)";
    private const string TrappedProxy = "new Proxy(c, { getOwnPropertyDescriptor: (t, k) => { trapped(); return Reflect.getOwnPropertyDescriptor(t, k); } })";

    private static readonly (string Source, string Expected)[] Operations =
    [
        ("c.k", "1"),
        ("'k' in c", "true"),
        ("c.k = 2", "2"),
        ("delete c.k", "true"),
        ("c.hasOwnProperty('k')", "false"),
        ("Object.getOwnPropertyDescriptor(c, 'k')", "undefined"),
        ("Object.keys(c).length", "0"),
        ("var n = 0; for (var p in c) n++; n", "1"),
        ("Object.keys(Object.assign({}, c)).length", "0"),
        ("Object.keys({ ...c }).length", "0"),
        ("JSON.stringify(c)", "{}"),
        ("typeof c.absent", "undefined"),
    ];

    private static string Run(ScriptEngine engine, string source)
    {
        try
        {
            return engine.ToDisplayString(engine.Evaluate(source, "t.js", Ct));
        }
        catch (JsException e)
        {
            return e.Report!.Kind!;
        }
        catch (JsLimitException e) when (e.Kind == LimitKind.NativeDepth)
        {
            // Traps that call back into script nest on the host's stack.
            return "RangeError";
        }
    }

    [Theory]
    [InlineData(Plain)]
    [InlineData(EmptyProxy)]
    [InlineData(GetProxy)]
    [InlineData(Window)]
    public void EveryLookupOnAShortChainAsksEachObjectAFewTimesAtMost(string link)
    {
        const int length = 40;
        var counter = new Counter();
        ScriptEngine engine = Engine(counter);
        engine.Evaluate(Chain(length, link), "s.js", Ct);
        foreach ((string source, string expected) in Operations)
        {
            counter.Calls = 0;
            Assert.Equal(expected, Run(engine, source));
            Assert.InRange(counter.Calls, 0, 5 * length);
        }
    }

    [Theory]
    [InlineData(1_000, EmptyProxy)]
    [InlineData(1_000, GetProxy)]
    [InlineData(1_000, Window)]
    [InlineData(10_000, Plain)]
    public void EveryLookupOnALongChainEndsInAValueOrARangeError(int length, string link)
    {
        var counter = new Counter();
        ScriptEngine engine = Engine(counter);
        engine.Evaluate(Chain(length, link), "s.js", Ct);
        foreach ((string source, string expected) in Operations)
        {
            counter.Calls = 0;
            string result = Run(engine, source);
            // Past the bound on nesting, what forwards from object to object gives up; ordinary objects give up only for a write.
            Assert.True(result == expected || (result == "RangeError" && (link != Plain || source == "c.k = 2")), source + " gave " + result);
            Assert.InRange(counter.Calls, 0, 5 * length);
        }
    }

    // A trap for [[GetOwnProperty]] is script that may ask the object behind it, which walks the rest of the chain again. What one
    // lookup's inner walks find is kept, so the work stays polynomial; without that, 40 objects would take 2^40 traps.
    [Theory]
    [InlineData(TrappedProxy)]
    [InlineData("new Proxy(c, { getOwnPropertyDescriptor: (t, k) => { trapped(); Reflect.getOwnPropertyDescriptor(t, k); return undefined; } })")]
    public void TrapsBetweenTheObjectsDoNotDoubleTheWork(string link)
    {
        var counter = new Counter();
        ScriptEngine engine = Engine(counter);
        engine.Evaluate(Chain(40, link), "s.js", Ct);
        foreach ((string source, _) in Operations)
        {
            counter.Traps = 0;
            Run(engine, source);
            Assert.InRange(counter.Traps, 0, 40 * 40 * 40);
        }
    }

    [Theory]
    [InlineData("fuel")]
    [InlineData("clock")]
    [InlineData("cancel")]
    public void TrapsBetweenTheObjectsStopAtTheLimits(string stop)
    {
        var limits = new EngineLimits
        {
            Fuel = stop == "fuel" ? 200_000 : long.MaxValue / 2,
            WallClockMs = stop == "clock" ? 300 : 0,
        };
        var counter = new Counter();
        ScriptEngine engine = Engine(counter, limits);
        engine.Evaluate(Chain(40, TrappedProxy), "s.js", Ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        if (stop == "cancel")
        {
            cancel.CancelAfter(300);
        }

        Exception? e = Record.Exception(() => engine.Evaluate("for (;;) c.k", "t.js", cancel.Token));

        if (stop == "cancel")
        {
            Assert.IsType<OperationCanceledException>(e);
        }
        else
        {
            Assert.Equal(stop == "fuel" ? LimitKind.Fuel : LimitKind.WallClock, Assert.IsType<JsLimitException>(e).Kind);
        }
    }

    // The report of a limit previews the locals, and listing a platform object's names is work of the kind that ran out.
    [Theory]
    [InlineData("function f() { var c = item(); for (;;) {} } f()")]
    [InlineData("function f() { var c = item(), s = new String('x'.repeat(5000)); for (;;) {} } f()")]
    [InlineData("function f() { var c = item(); Object.setPrototypeOf(c, item()); for (;;) c.k; } f()")]
    [InlineData("function f() { var c = item(); Object.setPrototypeOf(c, new Proxy(item(), { getOwnPropertyDescriptor: (t, k) => { for (;;) {} } })); for (;;) {} } f()")]
    [InlineData("function f() { var c = item(); Object.setPrototypeOf(c, new Proxy(c, {})); for (;;) {} } f()")]
    public void AFuelLimitWithAPlatformObjectInALocalReplays(string source)
    {
        var limits = new EngineLimits { Fuel = 100_000 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, Configure = e => Define(e, new Counter()) });
        Assert.Equal(LimitKind.Fuel, Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "t.js", Ct)).Kind);

        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = limits, Configure = e => Define(e, new Counter()) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(LimitKind.Fuel, r.Limit!.Kind);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AFuelLimitInALookupIsReachedAtTheSamePointEveryTimeAndInAReplay(ExecutionMode mode)
    {
        const string source = "for (;;) c.k";
        var limits = new EngineLimits { Fuel = 100_000 };

        (ScriptEngine Engine, int Traps) Stopped(int compileAfter)
        {
            var counter = new Counter();
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                Limits = limits,
                Mode = mode,
                CompileHotCode = compileAfter > 0,
                CompileThreshold = Math.Max(compileAfter, 1),
                Configure = e => Define(e, counter),
            });
            engine.Evaluate(Chain(40, TrappedProxy), "s.js", Ct);
            Assert.Equal(LimitKind.Fuel, Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "t.js", Ct)).Kind);
            return (engine, counter.Traps);
        }

        (ScriptEngine recorded, int interpreted) = Stopped(0);
        Assert.Equal(interpreted, Stopped(1).Traps);

        var replayed = new Counter();
        Assert.True(recorded.RecordLog.IsReplayable, recorded.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(recorded.RecordLog.ToArray()), new ReplayOptions { Limits = limits, Configure = e => Define(e, replayed) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(LimitKind.Fuel, r.Limit!.Kind);
    }

    [Theory]
    [InlineData("var a = Error(), b = Error(); Object.setPrototypeOf(a, b);")]
    [InlineData("var a = new Uint8Array(1), b = new Uint8Array(1); Object.setPrototypeOf(a, b);")]
    [InlineData("var a = item(), b = item(); Object.setPrototypeOf(a, b);")]
    [InlineData("var a = item(), b = {}; Object.setPrototypeOf(a, b);")]
    public void APrototypeCycleThroughObjectsWithExoticReadsIsRefused(string setup)
    {
        ScriptEngine engine = Engine(new Counter());
        engine.Evaluate(setup, "s.js", Ct);
        Assert.Equal("false", Run(engine, "Reflect.setPrototypeOf(b, a)"));
        Assert.Equal("Cyclic __proto__ value", Run(engine, "try { Object.setPrototypeOf(b, a) } catch (e) { e.message }"));
        Assert.Equal("false", Run(engine, "'zz' in a"));
    }

    // A proxy is where the standard stops looking for a cycle, so one can be made through it; walking it must still end.
    [Theory]
    [InlineData("({}).isPrototypeOf(a)")]
    [InlineData("a instanceof Map")]
    [InlineData("for (var k in a) {}")]
    [InlineData("a.zz")]
    [InlineData("b.k")]
    [InlineData("'k' in b")]
    public void AWalkRoundACycleThroughAProxyEnds(string source)
    {
        ScriptEngine engine = Engine(new Counter(), new EngineLimits { Fuel = 200_000 });
        engine.Evaluate("var a = {}; Object.setPrototypeOf(a, new Proxy(a, {})); var b = item(); Object.setPrototypeOf(b, a);", "s.js", Ct);
        Exception? e = Record.Exception(() => engine.Evaluate(source, "t.js", Ct));
        Assert.True(e is null or JsLimitException || e is JsException { Report.Kind: "RangeError" }, e?.ToString());
    }

    // ---- the visibility algorithm against a transcription of it --------------------------------------------------------

    private enum Between
    {
        Nothing,
        Proxy,
        ProxyWithPrototypeTrap,
        ProxyWithDescriptorTrap,
        WindowProxy,
    }

    /// <summary>One object of a chain, and what stands between it and the object that has it as its prototype.</summary>
    private sealed record Link(bool Platform, bool Override, bool Indexed, bool Supports, bool SupportsIndex, bool Own, Between Between)
    {
        public bool Ready { get; set; }
    }

    private sealed class LinkHandler(bool overrideBuiltIns, bool indexed) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool SupportsIndexed => indexed;

        public override bool OverrideBuiltIns => overrideBuiltIns;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            var (at, link) = ((int, Link))self.Target;
            value = JsValue.FromNumber(300 + at);
            return index == 0 && link.SupportsIndex;
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            var (at, link) = ((int, Link))self.Target;
            value = JsValue.FromNumber(100 + at);

            // Not before the own property is defined, which a supported name would refuse.
            return link.Supports && link.Ready && name is "k" or "0";
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
            var (_, link) = ((int, Link))self.Target;
            if (link.Supports)
            {
                names.Add("k");
            }
        }
    }

    // [[GetOwnProperty]] of the object at a position: its value, or null when it has no such own property. Web IDL 3.9.7 as written.
    private static int? Own(IReadOnlyList<Link> chain, int at, string name)
    {
        Link link = chain[at];
        bool index = name == "0";
        int? ordinary = link.Own && !(index && link.Indexed) ? 200 + at : null;
        if (!link.Platform)
        {
            return ordinary;
        }

        if (link.Indexed && index)
        {
            return link.SupportsIndex ? 300 + at : null;
        }

        return link.Supports && Visible(chain, at, name) ? 100 + at : ordinary;
    }

    // The named property visibility algorithm, for a supported name.
    private static bool Visible(IReadOnlyList<Link> chain, int at, string name)
    {
        if (chain[at].Own)
        {
            return false;
        }

        if (chain[at].Override)
        {
            return true;
        }

        for (int below = at + 1; below < chain.Count; below++)
        {
            if (Own(chain, below, name) is not null)
            {
                return false;
            }
        }

        return true;
    }

    [Fact]
    public void RandomShortChainsAnswerAsTheStandardsStepsDo()
    {
        var random = new Random(1);
        for (int round = 0; round < 1_500; round++)
        {
            var chain = new List<Link>();
            int length = random.Next(1, 7);
            for (int i = 0; i < length; i++)
            {
                bool platform = random.Next(4) != 0;
                bool indexed = platform && random.Next(3) == 0;
                chain.Add(new Link(
                    platform,
                    platform && random.Next(4) == 0,
                    indexed,
                    platform && random.Next(3) != 0,
                    indexed && random.Next(2) == 0,
                    random.Next(6) == 0,
                    (Between)random.Next(5)));
            }

            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 5_000_000 } });
            JsRealm realm = engine.MainRealm;
            var interfaces = new Dictionary<(bool, bool), JsInterface>();
            foreach (bool o in (bool[])[false, true])
            {
                foreach (bool x in (bool[])[false, true])
                {
                    string label = $"Item{(o ? "Override" : "")}{(x ? "Indexed" : "")}";
                    interfaces[(o, x)] = realm.DefineInterface(new JsInterfaceDefinition(label, new JsBrand(label)) { LegacyHandler = new LinkHandler(o, x) });
                }
            }

            engine.DefineGlobalFunction("make", 1, (_, a) =>
            {
                int at = (int)a[0].AsNumber;
                Link link = chain[at];
                return JsValue.FromObject(link.Platform ? interfaces[(link.Override, link.Indexed)].NewObject((at, link)) : realm.NewObject());
            });
            engine.DefineGlobalFunction("ready", 1, (_, a) =>
            {
                chain[(int)a[0].AsNumber].Ready = true;
                return default;
            });
            engine.DefineGlobalFunction("windowProxy", 1, (_, a) => JsValue.FromObject(realm.NewWindowProxy(a[0].AsObject!)));

            string name = random.Next(4) == 0 ? "0" : "k";
            var script = new System.Text.StringBuilder("var top;");
            for (int i = length - 1; i >= 0; i--)
            {
                script.Append($"{{ const o = make({i});");
                if (chain[i].Own && !(name == "0" && chain[i].Indexed))
                {
                    script.Append($"Object.defineProperty(o, '{name}', {{ value: {200 + i}, configurable: true }});");
                }

                script.Append($"ready({i});");
                if (i < length - 1)
                {
                    script.Append("Object.setPrototypeOf(o, top);");
                }
                else
                {
                    script.Append("Object.setPrototypeOf(o, null);");
                }

                script.Append(i == 0 ? "top = o; }" : "top = " + (chain[i].Between switch
                {
                    Between.Proxy => "new Proxy(o, {})",
                    Between.ProxyWithPrototypeTrap => "new Proxy(o, { getPrototypeOf: t => Reflect.getPrototypeOf(t) })",
                    Between.ProxyWithDescriptorTrap => "new Proxy(o, { getOwnPropertyDescriptor: (t, k) => Reflect.getOwnPropertyDescriptor(t, k) })",
                    Between.WindowProxy => "windowProxy(o)",
                    _ => "o",
                }) + "; }");
            }

            int? own = Own(chain, 0, name);
            int? read = null;
            for (int i = 0; i < length && read is null; i++)
            {
                read = Own(chain, i, name);
            }

            string expected = $"{own?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} {(read is null ? "false" : "true")} {read?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}";
            script.Append($"var d = Object.getOwnPropertyDescriptor(top, '{name}'); [d ? d.value : '-', '{name}' in top, '{name}' in top ? top['{name}'] : '-'].join(' ')");
            string actual = engine.ToDisplayString(engine.Evaluate(script.ToString(), "t.js", Ct));
            Assert.True(expected == actual, $"round {round}, name {name}: {string.Join(", ", chain)}: expected '{expected}', got '{actual}'");
        }
    }
}
