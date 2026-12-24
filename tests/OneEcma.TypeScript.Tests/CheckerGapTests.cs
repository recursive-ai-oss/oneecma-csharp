using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Each construct must typecheck and, where it runs, lower and give the right value.</summary>
public class CheckerGapTests
{
    private static string Run(string src)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        var cell = C.Repl().CheckCell(src, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, "typecheck failed:\n" + string.Join("\n", cell.Diagnostics) + "\n" + src);
        var l = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        return engine.Await(engine.EvaluateCell(l.Program, l.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken).ToString();
    }

    [Fact]
    public void Enum_members_reference_earlier_members_by_bare_name_and_by_qualified_name()
    {
        Assert.Equal("3|9|4|7", Run("""
            enum Bits { A = 1 << 0, B = 1 << 1, C = A | B }
            enum Color { Red, Green = 5, Blue = Green + 4, Shade = Color.Red + 7 }
            const flags: Bits = Bits.C;
            [flags, Color.Blue, Bits.C + 1, Color.Shade].join("|")
            """));
    }

    [Fact]
    public void Non_constant_enum_initializer_sees_earlier_members()
    {
        Assert.Equal("5", Run("enum E { A = 2, B = A + \"abc\".length } String(E.B)"));
    }

    [Fact]
    public void Enum_reverse_index_gives_the_member_name_also_in_mixed_enums()
    {
        Assert.Equal("Blue|Green|n", Run("""
            enum Color { Red, Green = 5, Blue, Name = "n" }
            const name: string = Color[6];
            [name, Color[5], Color.Name].join("|")
            """));
    }

    [Fact]
    public void Private_name_in_checks_membership_inside_the_class()
    {
        Assert.Equal("true|false", Run("""
            class P { #p = 1; static has(o: object) { return #p in o; } }
            [P.has(new P()), P.has({})].join("|")
            """));
        C.Fails("class P { #p = 1; }\nconst o = {};\n#p in o;", "TS18016", 3);
    }

    [Fact]
    public void Regexp_exec_and_match_results_index_by_number()
    {
        Assert.Equal("10|20|10-20", Run("""
            const re = /(\d+)-(\d+)/;
            const m = re.exec("10-20")!;
            const first: string = m[1];
            [first, m[2], "10-20".match(re)![0]].join("|")
            """));
    }

    [Fact]
    public void This_in_an_object_literal_accessor_is_the_object()
    {
        Assert.Equal("8", Run("""
            const o = { _v: 1, get v() { return this._v; }, set v(n: number) { this._v = n * 2; }, bump() { return this._v + 1; } };
            o.v = 4;
            String(o.v)
            """));
    }

    [Fact]
    public async Task Promise_then_infers_the_callback_result()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        engine.MainRealm.DefineData(engine.MainRealm.Global, "sleep", JsValue.FromObject(engine.MainRealm.NewFunction("sleep", 1, (_, _) => engine.MainRealm.Get(engine.MainRealm.Global, "Promise").AsObject is { } p ? engine.MainRealm.Call(engine.MainRealm.Get(p, "resolve"), JsValue.FromObject(p)) : default)));
        var cell = C.Repl().CheckCell("const s: Promise<string> = sleep(1).then(() => 'x');\nconst n = await sleep(1).then(() => 'x').then(v => v.length);\nconst t: number = n;\n[await s, n].join()", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        var l = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        var v = await engine.AwaitAsync(engine.EvaluateCell(l.Program, l.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal("x,1", v.ToString());
    }
}
