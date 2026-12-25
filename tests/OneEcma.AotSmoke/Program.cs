using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Intl;
using RecursiveAI.OneEcma.TextServices;
using RecursiveAI.OneEcma.RegExp;
using RecursiveAI.OneEcma.SourceMaps;
using RecursiveAI.OneEcma.Text;

// Published with NativeAOT in CI: the build must produce no trim or AOT warnings and this must run.
// RegExp: loads the embedded Unicode table (a manifest resource) and runs a property escape and a case-folded match.
var re = RegExpProgram.Compile(@"^\p{Script=Greek}+(?<n>\w)\k<n>$", "iu");
var hit = re.Program?.Exec("αΑss", 0, false);
if (hit?.Match is null || hit.Match.End != 4)
{
    Console.Error.WriteLine("smoke: regexp failed");
    return 1;
}

if (!RecursiveAI.OneEcma.AotSmoke.TypeScriptSmoke.Run())
{
    return 1;
}

var engine = new ScriptEngine();
if (ScriptEngine.Check("let a = 1; function f(x) { return x + a; }").Count != 0)
{
    Console.Error.WriteLine("smoke: valid script reported errors");
    return 1;
}

var errors = ScriptEngine.Check("let a = ;\nlet ok = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];\nlet b = (1 + );");
string report = DiagnosticRenderer.RenderAll(errors);
if (errors.Count != 2 || !report.StartsWith("error[SyntaxError]: Unexpected token ';'", StringComparison.Ordinal))
{
    Console.Error.WriteLine("smoke: unexpected report\n" + report);
    return 1;
}

RepairResult repaired = ScriptEngine.CheckAndRepair("const row = [1, 2, 3]];\nconsole.log(\u201chi\u201d);\n");
string repairReport = DiagnosticRenderer.RenderRepairResult(repaired);
if (!repaired.Parses || repaired.Repairs.Count != 2
    || repaired.RepairedSource != "const row = [1, 2, 3];\nconsole.log(\"hi\");\n"
    || !repairReport.StartsWith("repair[R001]: removed an extra closing delimiter", StringComparison.Ordinal))
{
    Console.Error.WriteLine("smoke: unexpected repair\n" + repairReport);
    return 1;
}

// A program built in memory: no JavaScript text is parsed. Positions point into the host's own original text.
{
    const string original = "let n: number = 40;\nn + 2";
    var tree = RecursiveAI.OneEcma.Syntax.SyntaxFactory.Program(
        [
            RecursiveAI.OneEcma.Syntax.SyntaxFactory.VariableDeclaration(
                RecursiveAI.OneEcma.Syntax.VarKind.Let,
                [RecursiveAI.OneEcma.Syntax.SyntaxFactory.VariableDeclarator(RecursiveAI.OneEcma.Syntax.SyntaxFactory.Identifier("n", new Span(4, 5)), RecursiveAI.OneEcma.Syntax.SyntaxFactory.NumberLiteral(40, new Span(17, 19)), new Span(4, 19))],
                new Span(0, 20)),
            RecursiveAI.OneEcma.Syntax.SyntaxFactory.ExpressionStatement(
                RecursiveAI.OneEcma.Syntax.SyntaxFactory.BinaryExpression(
                    RecursiveAI.OneEcma.Syntax.BinaryOp.Add,
                    RecursiveAI.OneEcma.Syntax.SyntaxFactory.Identifier("n", new Span(20, 21)),
                    RecursiveAI.OneEcma.Syntax.SyntaxFactory.NumberLiteral(2, new Span(24, 25)),
                    new Span(20, 25)),
                null,
                new Span(20, 25)),
        ],
        false,
        new Span(0, original.Length));
    var builtEngine = new ScriptEngine();
    JsValue builtResult = builtEngine.Evaluate(tree, new SourceText(original, "smoke.ts"));
    if (builtEngine.ToDisplayString(builtResult) != "42")
    {
        Console.Error.WriteLine("smoke: built tree gave " + builtEngine.ToDisplayString(builtResult));
        return 1;
    }

    var bad = RecursiveAI.OneEcma.Syntax.SyntaxFactory.Program([RecursiveAI.OneEcma.Syntax.SyntaxFactory.ReturnStatement(null, new Span(0, 6))], false, new Span(0, original.Length));
    IReadOnlyList<Diagnostic> refused = ScriptEngine.Check(bad, new SourceText(original, "smoke.ts"));
    if (refused.Count != 1 || refused[0].Headline != "Illegal return statement" || refused[0].Source.Name != "smoke.ts")
    {
        Console.Error.WriteLine("smoke: built tree with a return at the top was not refused");
        return 1;
    }
}

// JSON report and source map: a one-segment map sends the error in generated code back to the original file.
string json = DiagnosticJson.Render(errors);
if (!json.StartsWith("{\"version\":1,\"format\":\"oneecma.report\"", StringComparison.Ordinal) || !json.Contains("\"headline\":\"Unexpected token ';'\"", StringComparison.Ordinal))
{
    Console.Error.WriteLine("smoke: unexpected json\n" + json);
    return 1;
}

SourceMap? map = SourceMap.Parse("{\"version\":3,\"sources\":[\"app.ts\"],\"sourcesContent\":[\"let a: number = ;\\n\"],\"names\":[],\"mappings\":\"AAAA\"}").Map;
IReadOnlyList<Diagnostic> generatedErrors = ScriptEngine.Check("let a = ;\n", new RecursiveAI.OneEcma.Syntax.ParseOptions { FileName = "app.js" });
Diagnostic mapped = SourceMapReports.Remap(generatedErrors[0], map!);
if (mapped.Source.Name != "app.ts" || mapped.Mapping is not { SpansAreOriginal: true } || !DiagnosticRenderer.Render(mapped).Contains("generated position: app.js:1:9", StringComparison.Ordinal))
{
    Console.Error.WriteLine("smoke: unexpected source map report\n" + DiagnosticRenderer.Render(mapped));
    return 1;
}

// Text services: normalization, collation (with a tailoring and numeric ordering) and segmentation.
if (Normalizer.Normalize("e\u0301", NormalizationForm.Nfc) != "\u00E9"
    || Normalizer.Normalize("\uFB01", NormalizationForm.Nfkd) != "fi"
    || !Normalizer.IsNormalized("abc", NormalizationForm.Nfd))
{
    Console.Error.WriteLine("smoke: normalization");
    return 1;
}

TextCollator spanish = TextCollator.Create("es");
TextCollator numeric = TextCollator.Create("en", new CollatorOptions { Numeric = true });
if (spanish.Compare("\u00F1", "nz") <= 0 || numeric.Compare("a2", "a10") >= 0 || spanish.GetSortKey("a").Length == 0)
{
    Console.Error.WriteLine("smoke: collation");
    return 1;
}

int words = 0;
int graphemes = 0;
foreach (TextSegment s in TextSegmenter.Enumerate("Hello, wor\u0301ld!", SegmentGranularity.Word))
{
    if (s.IsWordLike)
    {
        words++;
    }
}

foreach (TextSegment s in TextSegmenter.Enumerate("e\u0301\uD83C\uDDFA\uD83C\uDDF8", SegmentGranularity.Grapheme))
{
    graphemes++;
}

if (words != 2 || graphemes != 2)
{
    Console.Error.WriteLine($"smoke: segmentation {words} {graphemes}");
    return 1;
}

// Intl: locale data is an embedded resource, so this checks it loads under NativeAOT.
NumberFormatService german = NumberFormatService.Create(["de"], new NumberFormatOptions { Style = "currency", Currency = "EUR" }, "en-US");
string money = german.Format(DecimalNumber.FromDouble(1234.5));
DisplayNamesService names = DisplayNamesService.Create(["fr"], new DisplayNamesOptions { Type = "region" }, "en-US");
if (money != "1.234,50\u00A0\u20AC" || names.Of("US") != "\u00C9tats-Unis")
{
    Console.Error.WriteLine($"smoke: intl {money} {names.Of("US")}");
    return 1;
}

// Date-time and duration formatting: pattern matching over the embedded CLDR data, zone names, and the unit list.
DateTimeFormatService dtf = DateTimeFormatService.Create(["en-US"], new DateTimeFormatOptions { DateStyle = "full", TimeStyle = "long", TimeZone = "America/New_York" }, "en-US", "UTC", new FixedZone(-4 * 3600000, true));
string when = dtf.Format(1720105509123);
DateTimeFormatService range = DateTimeFormatService.Create(["de"], new DateTimeFormatOptions { Year = "numeric", Month = "long", Day = "numeric" }, "en-US", "UTC", new FixedZone(0, false));
string between = range.FormatRange(1720105509123, 1720105509123 + (3 * 86400000.0));
DurationFormatService dur = DurationFormatService.Create(["en"], new DurationFormatOptions { Style = "digital" }, "en-US");
string clock = dur.Format(DurationRecord.Create([null, null, null, null, 1, 2, 3, null, null, null]));
if (when != "Thursday, July 4, 2024 at 11:05:09 AM EDT" || between != "4.–7. Juli 2024" || clock != "1:02:03")
{
    Console.Error.WriteLine($"smoke: date-time {when} | {between} | {clock}");
    return 1;
}

// Dictionary word segmentation and a locale outside the six core ones, read from the embedded data.
var thai = new List<string>();
string thaiText = "ภาษาไทยเป็นภาษาราชการ";
foreach (TextSegment s in TextSegmenter.Enumerate(thaiText, SegmentGranularity.Word, dictionary: true))
{
    thai.Add(thaiText[s.Start..s.End]);
}

NumberFormatService hiNf = NumberFormatService.Create(["hi"], new NumberFormatOptions { NumberingSystem = "deva" }, "en-US");
if (thai.Count != 5 || hiNf.Format(1234567.5) != "१२,३४,५६७.५")
{
    Console.Error.WriteLine($"smoke: dictionary or locale data {thai.Count} {hiNf.Format(1234567.5)}");
    return 1;
}

// The interpreter runs scripts: closures, classes, generators, async functions, destructuring and error reports.
var runner = new ScriptEngine();
JsValue answer = runner.Evaluate(
    "class Counter { #n = 0; inc() { return ++this.#n; } }\n" +
    "function* gen() { yield 1; yield 2; }\n" +
    "const { a, ...rest } = { a: 40, b: 1, c: 1 };\n" +
    "let seen = 0; (async () => { await null; seen = 100; })();\n" +
    "const c = new Counter(); c.inc();\n" +
    "a + c.inc() + [...gen()].length - 2 + Object.keys(rest).length");
if (runner.ToDisplayString(answer) != "44" || runner.ToDisplayString(runner.Evaluate("seen")) != "100")
{
    Console.Error.WriteLine("smoke: evaluate gave " + runner.ToDisplayString(answer));
    return 1;
}

// Binary data: typed arrays over a resizable buffer, DataView, Atomics and base64.
// Type stripping: annotations and generics vanish, positions stay, and the result runs.
var strippedModule = ScriptEngine.StripTypes("const n: number = (41 as number);\nfunction id<U>(x: U): U { return x; }\nid<number>(n) + 1", new RecursiveAI.OneEcma.Syntax.TypeStripOptions { Module = false });
if (!strippedModule.Success || runner.ToDisplayString(runner.Evaluate(strippedModule.Code!)) != "42")
{
    Console.Error.WriteLine("smoke: strip gave " + strippedModule.Code);
    return 1;
}

JsValue binary = runner.Evaluate(
    "const rab = new ArrayBuffer(4, { maxByteLength: 8 }); const all = new Float16Array(rab); rab.resize(8);\n" +
    "const dv = new DataView(rab); dv.setUint16(0, 0x3c00, true);\n" +
    "[all.length, all[0], Atomics.add(new Int32Array(new SharedArrayBuffer(8)), 0, 5), new Uint8Array([72, 105]).toBase64()].join()");
if (runner.ToDisplayString(binary) != "4,1,0,SGk=")
{
    Console.Error.WriteLine("smoke: binary data gave " + runner.ToDisplayString(binary));
    return 1;
}

// Structured clone between two engines, shared memory, and a terminate from another thread.
var peer = new ScriptEngine();
SerializedValue sent = runner.Serialize(runner.Evaluate("({ n: 1n, d: new Date(5), m: new Map([[1, [2]]]), t: new Uint8Array([1, 2]), e: new RangeError('x') })"));
JsValue received = peer.Deserialize(SerializedValue.FromBytes(sent.ToArray()));
peer.SetProperty(peer.Global, "msg", received);
if (peer.ToDisplayString(peer.Evaluate("[msg.n, msg.d.getTime(), msg.m.get(1), msg.t, msg.e.name].join()")) != "1,5,2,1,2,RangeError")
{
    Console.Error.WriteLine("smoke: structured clone gave something else");
    return 1;
}

var stopper = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue / 2 } });
stopper.DefineGlobalFunction("go", 0, (_, _) =>
{
    var killer = new Thread(stopper.Terminate);
    killer.Start();
    return default;
});
try
{
    stopper.Evaluate("go(); for (;;) {}");
    Console.Error.WriteLine("smoke: terminate did not stop the loop");
    return 1;
}
catch (JsLimitException e) when (e.Kind == LimitKind.Terminated)
{
}

// The Intl objects of the JavaScript layer: option reading, services and locale data under NativeAOT.
JsValue intlJs = runner.Evaluate(
    "new Intl.NumberFormat('de', { style: 'currency', currency: 'EUR' }).format(1234.5) + '|'" +
    " + new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeZone: 'UTC' }).format(0) + '|'" +
    " + new Intl.Locale('en').maximize().toString() + '|' + new Intl.PluralRules('en').select(1)");
if (runner.ToDisplayString(intlJs) != "1.234,50\u00A0\u20AC|1 Jan 1970|en-Latn-US|one")
{
    Console.Error.WriteLine("smoke: intl script gave " + runner.ToDisplayString(intlJs));
    return 1;
}

// Host bindings: an exported service called from script, with a callback, a promise and boundary errors.
var hostEngine = new ScriptEngine();
RecursiveAI.OneEcma.AotSmoke.JsExports.InstallAll(hostEngine.MainRealm);
var smokeScheduler = new RecursiveAI.OneEcma.AotSmoke.Scheduler();
if (smokeScheduler is not IJsWrapperHolder)
{
    throw new InvalidOperationException("the generator gave a class that asks for it no field for its wrappers");
}

hostEngine.MainRealm.DefineData(hostEngine.Global, "scheduler", hostEngine.MainRealm.Wrap(smokeScheduler));
JsValue hosted = await hostEngine.EvaluateAsync(
    "(async () => { const planned = scheduler.plan({ name: 'build', cost: 4, mode: 'slow' });\n" +
    "const n = await scheduler.runAsync(job => job.cost, planned);\n" +
    "let message = ''; try { scheduler.plan({ name: 'x', cost: 'many' }); } catch (e) { message = e.message; }\n" +
    "return [planned.cost, planned.mode, n, message].join('|'); })()", "host.js");
string hostedText = hostEngine.ToDisplayString(hosted);
if (hostedText != "8|Slow|9|RecursiveAI.OneEcma.AotSmoke.Scheduler.Plan: argument 'job.cost' must be an integer (System.Int32), got string \"many\"")
{
    Console.Error.WriteLine("smoke: host binding gave " + hostedText);
    return 1;
}

try
{
    hostEngine.Evaluate("scheduler.fail()", "host.js");
    Console.Error.WriteLine("smoke: expected the .NET exception to reach script");
    return 1;
}
catch (JsException e) when (e.InnerException is InvalidOperationException)
{
}

// An async function body: top-level await and return with positions from the text itself, then a rejection after the awaited host task.
JsValue bodyPromise = hostEngine.EvaluateAsyncBody(
    "const planned = scheduler.plan({ name: 'b', cost: 4, mode: 'slow' });\nconst n = await scheduler.runAsync(job => job.cost, planned);\nreturn n + '|' + planned.cost;", "body.js");
string bodyText = hostEngine.ToDisplayString(await hostEngine.AwaitAsync(bodyPromise));
if (bodyText.Split('|') is not [var first, var second] || !int.TryParse(first, out _) || !int.TryParse(second, out _))
{
    Console.Error.WriteLine("smoke: async body gave " + bodyText);
    return 1;
}

try
{
    JsValue failing = hostEngine.EvaluateAsyncBody("const n = await scheduler.runAsync(job => job.cost, scheduler.plan({ name: 'b', cost: 4 }));\nreturn n.items.length;", "body.js");
    await hostEngine.AwaitAsync(failing);
    Console.Error.WriteLine("smoke: expected the async body to fail");
    return 1;
}
catch (JsException e) when (e.Report is { Kind: "TypeError" } r && r.Position.Line == 2 && r.ToString().Contains("explanation unavailable", StringComparison.Ordinal))
{
}
catch (JsException e)
{
    Console.Error.WriteLine("smoke: unexpected report for the failing async body\n" + e.Report);
    return 1;
}

// Platform objects: a host-defined global, brands with inheritance, a subclass through new.target and a legacy indexed object.
JsBrand baseBrand = new("Thing");
JsBrand derivedBrand = new("SubThing", baseBrand);
JsInterface? thing = null;
JsInterface? sub = null;
var platform = new ScriptEngine(new ScriptEngineOptions
{
    CreateGlobal = realm =>
    {
        thing = realm.DefineInterface(new JsInterfaceDefinition("Thing", baseBrand) { Constructor = (_, nt) => JsValue.FromObject(thing!.NewObject(new object(), nt)) });
        thing.Operation("name", 0, (self, _) => JsValue.FromString(self.Brand!.Name));
        sub = realm.DefineInterface(new JsInterfaceDefinition("SubThing", derivedBrand) { Parent = thing, LegacyHandler = new SmokeList() });
        sub.Attribute("length", _ => JsValue.FromNumber(3));
        return thing.NewObject(new object());
    },
});
platform.MainRealm.DefineData(platform.Global, "made", JsValue.FromObject(sub!.NewObject(new object())));
string platformText = platform.ToDisplayString(platform.Evaluate(
    "class Mine extends Thing {} const m = new Mine();\n" +
    "let message = ''; try { Thing.prototype.name.call({}); } catch (e) { message = e.message; }\n" +
    "[m instanceof Thing, Thing.prototype.name.call(made), made[2], made[3], made.length, message, Object.getPrototypeOf(globalThis) === Thing.prototype].join()", "platform.js"));
if (platformText != "true,SubThing,20,,3,Illegal invocation,true")
{
    Console.Error.WriteLine("smoke: platform objects gave " + platformText);
    return 1;
}

// An explained runtime report: the traced replay says where the value came from and what the object holds.
try
{
    runner.Evaluate("const order = { id: 1, lineItems: [1, 2] };\nconst total = order.items.reduce((a, b) => a + b);", "smoke.js");
    Console.Error.WriteLine("smoke: expected a JsException");
    return 1;
}
catch (JsException e) when (e.Report is { Kind: "TypeError" } r)
{
    string text = r.ToString();
    if (r.Position.Line != 2 || r.Provenance.Count != 1 || !text.Contains("`order` comes from here: { id, lineItems }", StringComparison.Ordinal)
        || !text.Contains("`order.items` is undefined", StringComparison.Ordinal)
        || !text.Contains("did you mean `order.lineItems`? (Array, 2 items)", StringComparison.Ordinal)
        || r.Stack[0].Locals is not { Count: > 0 })
    {
        Console.Error.WriteLine("smoke: unexpected explained report\n" + text);
        return 1;
    }

    Console.Out.WriteLine(text);
    Console.Out.WriteLine("aot-smoke ok " + ScriptEngine.Version);
    return 0;
}

/// <summary>A zone source with one fixed offset.</summary>
internal sealed class FixedZone(int offsetMs, bool daylight) : ITimeZoneSource
{
    public bool TryGetOffset(string zoneId, double epochMs, out TimeZoneOffset offset)
    {
        offset = new TimeZoneOffset(offsetMs, daylight);
        return true;
    }
}

/// <summary>A legacy platform object handler: three indexed properties.</summary>
internal sealed class SmokeList : JsLegacyPlatformHandler
{
    public override bool SupportsIndexed => true;

    public override uint IndexedLength(JsHostObject self) => 3;

    public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
    {
        value = JsValue.FromNumber(index * 10);
        return index < 3;
    }
}
