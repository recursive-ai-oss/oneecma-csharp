using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A platform interface can give its instances the [[IsHTMLDDA]] internal slot (ECMA-262 B.3.6) and a legacy caller, which together make
/// <c>document.all</c>.
/// </summary>
public sealed class HtmlDdaPlatformTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Items : JsLegacyPlatformHandler
    {
        public override bool SupportsIndexed => true;

        public override bool SupportsNamed => true;

        public override uint IndexedLength(JsHostObject self) => 2;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            value = JsValue.FromString("item" + index);
            return index < 2;
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            value = JsValue.FromString("named " + name);
            return name == "main";
        }
    }

    private static void Define(JsRealm realm)
    {
        JsInterface all = realm.DefineInterface(new JsInterfaceDefinition("HTMLAllCollection", new JsBrand("HTMLAllCollection"))
        {
            LegacyHandler = new Items(),
            IsHtmlDda = true,
            LegacyCaller = (self, args) => JsValue.FromString((self.Target is "the target" ? "called " : "wrong ") + (args.Length > 0 ? args[0].AsString : "")),
        });
        all.Attribute("length", _ => JsValue.FromNumber(2));
        realm.DefineData(realm.Global, "all", JsValue.FromObject(all.NewObject("the target")));

        // A subclass instance is an ordinary object, and so is an instance of an interface that only has a caller.
        JsInterface derived = realm.DefineInterface(new JsInterfaceDefinition("Derived", new JsBrand("Derived", all.Brand)) { Parent = all });
        realm.DefineData(realm.Global, "derived", JsValue.FromObject(derived.NewObject("other")));
        JsInterface caller = realm.DefineInterface(new JsInterfaceDefinition("Caller", new JsBrand("Caller")) { LegacyCaller = (_, _) => JsValue.FromNumber(1) });
        realm.DefineData(realm.Global, "callable", JsValue.FromObject(caller.NewObject("c")));
    }

    private static ScriptEngine NewEngine(ExecutionMode mode)
        => new(new ScriptEngineOptions { Mode = mode, Configure = e => Define(e.MainRealm) });

    // Each expression is tried on a global and on a local of a function, which fast mode keeps in the frame and tests with fused instructions.
    private static readonly (string Expression, string Expected)[] Cases =
    [
        ("typeof x", "undefined"),
        ("typeof x === 'undefined'", "true"),
        ("!x", "true"),
        ("!!x", "false"),
        ("Boolean(x)", "false"),
        ("x ? 'yes' : 'no'", "no"),
        ("(() => { if (x) return 'yes'; return 'no' })()", "no"),
        ("(() => { if (!x) return 'yes'; return 'no' })()", "yes"),
        ("(() => { while (x) return 'yes'; for (; x;) return 'yes'; return 'no' })()", "no"),
        ("(() => { let n = 0; do n++; while (x && n < 3); return n })()", "1"),
        ("x && 'and'", "[object HTMLAllCollection]"),
        ("x || 'or'", "or"),
        ("(() => { let y = x; y ||= 'or'; return y })()", "or"),
        ("(() => { let y = x; y &&= 'and'; return typeof y + (y === x) })()", "undefinedtrue"),
        ("(() => { let y = x; y ??= 'nullish'; return y === x })()", "true"),
        ("x == null", "true"),
        ("x == undefined", "true"),
        ("null == x", "true"),
        ("x != null", "false"),
        ("(() => { if (x == null) return 'yes'; return 'no' })()", "yes"),
        ("x === undefined", "false"),
        ("x === null", "false"),
        ("x == false", "false"),
        ("x == x", "true"),
        ("(() => { switch (x) { case undefined: return 'undefined'; case null: return 'null'; case x: return 'itself' } })()", "itself"),
        ("(x ?? 'nullish') === x", "true"),
        ("x?.length", "2"),
        ("x?.[1]", "item1"),
        ("x?.('a')", "called a"),
        ("((v = 'default') => v === x)(x)", "true"),
        ("(([v = 'default']) => v === x)([x])", "true"),
        ("(({ v = 'default' }) => v === x)({ v: x })", "true"),
        ("[x].filter(Boolean).length", "0"),
        ("x.length", "2"),
        ("x[0] + ',' + x['main'] + ',' + x.main", "item0,named main,named main"),
        ("x[5]", "undefined"),
        ("x('main')", "called main"),
        // Its prototype chain does not pass through Function.prototype, as in a browser.
        ("typeof x.call", "undefined"),
        ("Function.prototype.call.call(x, null, 'b')", "called b"),
        ("Function.prototype.bind.call(x, {})('c')", "called c"),
        ("String(x)", "[object HTMLAllCollection]"),
        ("Function.prototype.toString.call(x)", "function () { [native code] }"),
        ("(() => { try { new x() } catch (e) { return e.name } })()", "TypeError"),
        ("typeof derived + !!derived + (derived == null)", "objecttruefalse"),
        ("typeof callable + !!callable + callable() + (callable == null)", "functiontrue1false"),
    ];

    public static IEnumerable<TheoryDataRow<string, string, string>> AllCases()
    {
        foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
        {
            foreach ((string expression, string expected) in Cases)
            {
                yield return new TheoryDataRow<string, string, string>(mode.ToString(), "var x = all; " + expression, expected);
                yield return new TheoryDataRow<string, string, string>(mode.ToString(), "(function () { let x = all; return " + expression + " })()", expected);
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllCases))]
    public void BehavesAsDocumentAll(string mode, string source, string expected)
    {
        ScriptEngine engine = NewEngine(Enum.Parse<ExecutionMode>(mode));
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, cancellationToken: Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void RecordsAndReplaysValuesAndReports(ExecutionMode mode)
    {
        const string source = "var seen = [typeof all, !all, all == null, all[1], all.main, all('a'), all.length].join(); var gone; gone = all.nothing; gone.x";
        ScriptEngine engine = NewEngine(mode);
        JsException thrown = Assert.Throws<JsException>(() => engine.Evaluate(source, "t.js", Ct));
        string report = DiagnosticRenderer.Render(thrown.Report!);
        Assert.Contains("Cannot read properties of undefined (reading 'x')", report, StringComparison.Ordinal);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = e => Define(e.MainRealm) }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(report, DiagnosticRenderer.Render(replay.Exception!.Report!));
        Assert.Equal("undefined,true,true,item1,named main,called a,2", replay.Engine.ToDisplayString(replay.Engine.Evaluate("seen", cancellationToken: Ct)));
    }
}
