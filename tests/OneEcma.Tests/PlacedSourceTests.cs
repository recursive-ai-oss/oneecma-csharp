using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A source that is a part of a larger document reports the document's positions.</summary>
public sealed class PlacedSourceTests
{
    private const string Page = "https://host/page.html";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Pad(string source, int line, int column) => new string('\n', line - 1) + new string(' ', column - 1) + source;

    private static JsException Fail(ScriptEngine engine, PreparedSource source)
        => Assert.Throws<JsException>(() => engine.Evaluate(source, Ct));

    private static string Stack(JsException e) => ((JsObject)e.Value.AsObject!).Get("stack").AsString;

    private static string Text(ScriptEngine engine, JsValue value) => engine.ToDisplayString(value);

    private static IEnumerable<(int Line, int Column)> Places(Diagnostic d) => d.Stack.Select(f => (f.Position.Line, f.Position.Column));

    // Failures on the first line and on later ones, with the stack crossing both.
    [Theory]
    [InlineData("function f() { return null.x } f();", 5, 9)]
    [InlineData("function f() { return null.x } f();", 1, 9)]
    [InlineData("function f() { return null.x } f();", 5, 1)]
    [InlineData("function f(o) {\n  return o.items.length;\n}\nconst order = { item: [] };\nf(order);", 12, 30)]
    [InlineData("function f() {\n  null.x\n} f();", 3, 7)]
    public void PositionsAreThoseOfThePaddedText(string source, int line, int column)
    {
        var padded = new ScriptEngine();
        JsException expected = Fail(padded, PreparedSource.Script(Pad(source, line, column), Page, Ct));
        PreparedSource placed = PreparedSource.Script(source, Page, line, column, Ct);

        // More than once: the later evaluations run shared bytecode.
        for (int i = 0; i < 3; i++)
        {
            var engine = new ScriptEngine();
            JsException got = Fail(engine, placed);
            Assert.Equal(expected.Message, got.Message);
            Assert.Equal(Stack(expected), Stack(got));
            Assert.Equal(expected.Report!.Position, got.Report!.Position);
            Assert.Equal(Places(expected.Report), Places(got.Report));

            string text = DiagnosticRenderer.Render(got.Report);
            Assert.Contains($"--> {Page}:{got.Report.Position.Line}:{got.Report.Position.Column}\n", text, StringComparison.Ordinal);

            // The underlines stand under the same characters, though the padding is not shown.
            Assert.Equal(Underlined(DiagnosticRenderer.Render(expected.Report)), Underlined(text));

            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
            Assert.Null(replay.Divergence);
            Assert.Equal(Stack(got), Stack(replay.Exception!));
            Assert.Equal(got.Report.Position, replay.Exception!.Report!.Position);
        }
    }

    // The characters each underline covers, from the rendered report.
    private static string Underlined(string report)
    {
        string[] lines = report.Split('\n');
        var covered = new List<string>();
        for (int i = 1; i < lines.Length; i++)
        {
            int bar = lines[i].IndexOf('|', StringComparison.Ordinal);
            int first = bar < 0 ? -1 : lines[i].IndexOfAny(['^', '-'], bar);
            if (first >= 0 && lines[i - 1].Length > first)
            {
                int end = first;
                while (end < lines[i].Length && lines[i][end] == lines[i][first])
                {
                    end++;
                }

                covered.Add(lines[i - 1][first..Math.Min(end, lines[i - 1].Length)]);
            }
        }

        Assert.NotEmpty(covered);
        return string.Join('|', covered);
    }

    [Fact]
    public void AColumnShiftsTheFirstLineOnly()
    {
        var engine = new ScriptEngine();
        PreparedSource source = PreparedSource.Script("var a = new Error().stack;\nvar b = new Error().stack;\na + '\\n' + b", Page, 10, 20, Ct);
        Assert.Equal($"Error\n    at {Page}:10:28\nError\n    at {Page}:11:9", Text(engine, engine.Evaluate(source, Ct)));
        Assert.Equal(new LinePosition(10, 20), source.Source.GetPosition(0));
        Assert.Equal(12, source.Source.FirstLine + source.Source.LineCount - 1);
        Assert.Equal("a + '\\n' + b", source.Source.GetLineText(12).ToString());
    }

    [Fact]
    public void CodeFromEvalNamesItsCreatorByDocumentPosition()
    {
        var engine = new ScriptEngine();
        PreparedSource source = PreparedSource.Script("eval('new Error().stack')", Page, 4, 3, Ct);
        Assert.Contains($"{Page}:4:3)", Text(engine, engine.Evaluate(source, Ct)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let a = (1 + ;")]
    [InlineData("let a = 1;\nlet b = 'open;\n")]
    [InlineData("function f() {\n  if (a) {\n    b();\n}\n")]
    public void SyntaxErrorsAreInDocumentCoordinates(string source)
    {
        PreparedSource expected = PreparedSource.Script(Pad(source, 7, 5), Page, Ct);
        PreparedSource got = PreparedSource.Script(source, Page, 7, 5, Ct);
        Assert.True(got.HasErrors);
        Assert.Equal(expected.Diagnostics.Select(d => (d.Headline, d.Position)), got.Diagnostics.Select(d => (d.Headline, d.Position)));

        var engine = new ScriptEngine();
        JsException thrown = Fail(engine, got);
        Assert.Equal(expected.Diagnostics[0].Position, thrown.Report!.Position);
        _ = DiagnosticRenderer.Render(thrown.Report);
        _ = DiagnosticJson.Render([thrown.Report]);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(thrown.Report.Position, replay.Exception!.Report!.Position);
    }

    [Fact]
    public void TheSameTextAtTwoPlacesKeepsEachPlace()
    {
        const string Source = "function f() { return new Error('x').stack }\nf()";
        PreparedSource first = PreparedSource.Script(Source, Page, 3, 11, Ct);
        PreparedSource second = PreparedSource.Script(Source, Page, 40, 2, Ct);
        PreparedSource plain = PreparedSource.Script(Source, Page, Ct);
        var engine = new ScriptEngine();
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal($"Error: x\n    at f ({Page}:3:33)\n    at {Page}:4:1", Text(engine, engine.Evaluate(first, Ct)));
            Assert.Equal($"Error: x\n    at f ({Page}:40:24)\n    at {Page}:41:1", Text(engine, engine.Evaluate(second, Ct)));
            Assert.Equal($"Error: x\n    at f ({Page}:1:23)\n    at {Page}:2:1", Text(engine, engine.Evaluate(plain, Ct)));
        }
    }

    [Fact]
    public void InlineModulesShareAStackNameAndKeepTheirIds()
    {
        PreparedSource lib = PreparedSource.Module("export function fail(o) {\n  return o.missing.x;\n}", Page + "#inline-module-1", 5, 9, Page, Ct);
        PreparedSource main = PreparedSource.Module($"import {{ fail }} from '{Page}#inline-module-1';\nfail({{}});", Page + "#inline-module-2", 20, 13, Page, Ct);
        Assert.Equal(Page, main.Source.Name);
        Assert.Equal(Page + "#inline-module-2", new HostModule(main).Id);

        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new InMemoryModuleHost(1).Add(lib).Add(main) });
        JsException got = Assert.Throws<JsException>(() => engine.EvaluateModule(Page + "#inline-module-2", Ct));
        Assert.Contains($"at fail ({Page}:6:20)", Stack(got), StringComparison.Ordinal);
        Assert.Contains($"{Page}:21:1", Stack(got), StringComparison.Ordinal);
        Assert.DoesNotContain("inline-module", Stack(got), StringComparison.Ordinal);
        Assert.Equal(new LinePosition(6, 12), got.Report!.Position);
        Assert.Contains($"--> {Page}:6:12\n", DiagnosticRenderer.Render(got.Report), StringComparison.Ordinal);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(Stack(got), Stack(replay.Exception!));
        Assert.Equal(DiagnosticRenderer.Render(got.Report), DiagnosticRenderer.Render(replay.Exception!.Report!));
    }

    // A replay finds the frames of an async context by name; parts of one document share theirs.
    [Fact]
    public void AsyncFramesOfPlacedScriptsReplay()
    {
        var engine = new ScriptEngine();
        AsyncStackContext? context = null;
        engine.DefineGlobalFunction("later", 0, (_, _) =>
        {
            context = engine.CaptureAsyncContext();
            return JsValue.Undefined;
        });
        engine.Evaluate(PreparedSource.Script("function queue() { later(); }\nqueue();", Page, 8, 5, Ct), Ct);
        JsValue callback = engine.Evaluate(PreparedSource.Script("(function run() { null.x; })", Page, 30, 7, Ct), Ct);
        JsException got;
        using (AsyncStackContext.Enter(context))
        {
            got = Assert.Throws<JsException>(() => engine.MainRealm.Call(callback, JsValue.Undefined));
        }

        Assert.Contains($"async queue ({Page}:8:24)\n    at {Page}:9:1", Stack(got), StringComparison.Ordinal);
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(Stack(got), Stack(replay.Exception!));
    }

    [Fact]
    public void AStartPositionBelowOneIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PreparedSource.Script("1", Page, 0, 1, Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => PreparedSource.Module("1", Page, 1, 0, null, Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => PreparedSource.Script("1", Page, int.MaxValue, 1, Ct));
    }
}
