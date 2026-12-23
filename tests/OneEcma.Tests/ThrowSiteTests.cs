using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Where a value left script (<see cref="JsException.ThrowSite"/>). The positions are those the reference Node reports for an uncaught value.</summary>
public sealed class ThrowSiteTests
{
    private static string At(StackFrameInfo? site) => site is null ? "none" : site.Position.Line + ":" + site.Position.Column;

    private static ScriptEngine Engine(string mode) => new(new ScriptEngineOptions
    {
        Mode = mode == "Friendly" ? ExecutionMode.Friendly : ExecutionMode.Fast,
        CompileThreshold = mode == "Compiled" ? 1 : 0,
    });

    public static TheoryData<string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string>();
        (string Source, string Site)[] cases =
        [
            ("function f() {\n   throw 'x';\n}\nf();", "2:4"),
            ("const e = new Error('made');\nfunction later() {\n    throw e;\n}\nlater();", "3:5"),
            ("try {\n  null.x;\n} catch (e) {\n  throw e;\n}", "4:3"),
            ("try {\n  throw 7;\n} finally {\n  try { throw 2 } catch {}\n}", "2:3"),
            ("try {\n  null.x;\n} finally {\n  try { throw 2 } catch {}\n}", "2:8"),
            ("try {\n  throw 1;\n} finally {\n     throw 2;\n}", "4:6"),
            ("const e = new Error();\nfunction* g() {\n  yield 1;\n}\nconst it = g(); it.next();\n   it.throw(e);", "3:3"),
            ("function* g() {\n  throw 'in';\n}\nfunction* h() {\n  yield* g();\n}\nh().next();", "2:3"),
            ("const o = { get p() {\n      throw 'gp';\n} };\no.p;", "2:7"),
            ("[1].forEach(function () {\n      throw 'cb';\n});", "2:7"),
            ("const it = { [Symbol.iterator]() { return { next: () => ({done:false}), return() { try { throw 1 } catch {} return {} } } } };\nfor (const x of it) {\n     throw 'body';\n}", "3:6"),
            ("const k = new Error();\nfunction f(n) {\n  if (n) { try { f(n - 1) } catch (e) { throw e } }\n  throw k;\n}\nf(50);", "3:41"),
            ("async function f() {\n  await 1;\n     throw 6;\n}\nf();", "3:6"),
            ("async function f() {\n     throw 6;\n}\nasync function g() {\n  await f();\n}\ng().then(x => x);", "2:6"),
            ("const e = new Error('m');\nPromise.resolve().then(() => {\n     throw e;\n}).finally(() => {});", "3:6"),
            ("\n   Promise.reject(9);", "2:12"),
            ("new Promise(() => {\n  throw 'executor' });", "2:3"),
            ("for (let i = 0; i < 100; i++) { try { g(i) } catch (e) { if (i > 98) throw e } }\nfunction g(i) {\n  throw i;\n}", "1:70"),
        ];
        foreach (string mode in new[] { "Fast", "Friendly", "Compiled" })
        {
            foreach ((string source, string site) in cases)
            {
                data.Add(mode, source, site);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheSiteIsTheThrowNotTheCreation(string mode, string source, string site)
    {
        JsException e = Assert.Throws<JsException>(() => Engine(mode).Evaluate(source, "case.js", TestContext.Current.CancellationToken));

        Assert.Equal(site, At(e.ThrowSite));
        Assert.StartsWith("case.js:" + site.Split(':')[0] + ":", e.Report!.Source.Name + ":" + e.Report.Position.Line + ":", StringComparison.Ordinal);

        // Fast mode explains a failure by replaying it: the report is the one a traced run gives.
        JsException traced = Assert.Throws<JsException>(() => Engine("Friendly").Evaluate(source, "case.js", TestContext.Current.CancellationToken));
        Assert.Equal(traced.Report!.ToString(), e.Report.ToString());
    }

    [Fact]
    public void AnErrorKeepsItsOwnPositionAndStack()
    {
        ScriptEngine engine = Engine("Fast");
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("const e = new Error('made');\nthrow e;", "case.js", TestContext.Current.CancellationToken));

        Assert.True(JsRealm.TryGetErrorPosition(e.Value, out StackFrameInfo created));
        Assert.Equal("1:11", At(created));
        Assert.Equal("2:1", At(e.ThrowSite));
        Assert.Contains("the error was created here", e.Report!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACallbackTheHostCallsReportsTheSiteOfItsThrow()
    {
        ScriptEngine engine = Engine("Fast");
        JsValue callback = engine.Evaluate("let kept; try { null.x } catch (e) { kept = e }\n(() => {\n    throw kept\n})", "page.js", TestContext.Current.CancellationToken);

        JsException e = Assert.Throws<JsException>(() => engine.Call(callback, JsValue.Undefined, default, TestContext.Current.CancellationToken));

        Assert.Equal("3:5", At(e.ThrowSite));
    }

    [Fact]
    public void AnErrorThrownFromAnotherScriptIsNotedAsCreatedThere()
    {
        ScriptEngine engine = Engine("Fast");
        engine.Evaluate("const kept = new Error('made');", "lib.js", TestContext.Current.CancellationToken);

        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("\nthrow kept;", "page.js", TestContext.Current.CancellationToken));

        Assert.Equal("page.js", e.ThrowSite!.Source.Name);
        Assert.Equal("page.js", e.Report!.Source.Name);
        Assert.Contains("the error was created at lib.js:1:14", e.Report.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARejectedPromiseSaysWhereItWasRejected()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false });
        JsValue promise = engine.Evaluate("async function f() {\n  throw 'late';\n}\nf()", "case.js", TestContext.Current.CancellationToken);

        Assert.Equal("2:3", At(engine.MainRealm.AsPromise(promise)!.ThrowSite));
    }

    [Fact]
    public void ATreeBuiltProgramHasSitesToo()
    {
        const string Source = "function f() {\n   throw 'x';\n}\nf();";
        ParseResult parsed = JsParser.Parse(Source, new ParseOptions { FileName = "case.js" }, TestContext.Current.CancellationToken);

        JsException e = Assert.Throws<JsException>(() => Engine("Fast").Evaluate(parsed.Program, parsed.Source, TestContext.Current.CancellationToken));

        Assert.Equal("2:4", At(e.ThrowSite));
    }
}
