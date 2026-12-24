using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Use before declaration, call-site wrapping and the access guard's lowered shape.</summary>
public class LoweringGapTests
{
    [Theory]
    [InlineData("const early = new Late();\nclass Late {}", "TS2449", 1)]
    [InlineData("const a = b + 1;\nconst b = 2;", "TS2448", 1)]
    [InlineData("let a = a + 1;", "TS2448", 1)]
    [InlineData("console.log(x);\nlet x = 1;", "TS2448", 1)]
    public void Use_before_declaration_in_straight_line_code_is_refused(string src, string code, int line) => C.Fails(src, code, line);

    [Theory]
    [InlineData("function f() { return later; }\nconst later = 1;\nf();")]
    [InlineData("const g = () => Later;\nclass Later {}\ng();")]
    [InlineData("class C { m() { return new D(); } }\nclass D {}")]
    [InlineData("const o = { run() { return v; } };\nconst v = 1;")]
    [InlineData("let x = 1;\nconst y = x + 1;\nclass E { static s = new E(); f = y; }")]
    [InlineData("var hoisted = typeof h;\nvar h = 1;")]
    public void Deferred_use_and_ordinary_order_stay_valid(string src) => C.Clean(src);

    [Fact]
    public void An_earlier_cells_name_is_not_a_forward_reference()
    {
        var repl = C.Repl();
        var a = repl.CheckCell("const base = 1; class Old {}", cancellationToken: TestContext.Current.CancellationToken);
        repl.Commit(a);
        Assert.True(repl.CheckCell("const next = base + 1; new Old();", cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    // ---------- call sites are tree nodes ----------

    private static (ScriptEngine Engine, ReplEnvironment Repl, List<int> Sites) CallSiteRealm()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        var realm = engine.MainRealm;
        LoweringRuntime.Install(realm);
        var sites = new List<int>();
        int current = -1;
        realm.DefineData(realm.Global, LoweringHooks.SiteWrapperName, JsValue.FromObject(realm.NewFunction(LoweringHooks.SiteWrapperName, 2, (_, a) => { current = (int)a[0].AsNumber; sites.Add(current); return a[1]; })), JsAttributes.Writable | JsAttributes.Configurable);
        realm.DefineData(realm.Global, "ask", JsValue.FromObject(realm.NewFunction("ask", 1, (_, _) => JsValue.FromString("ask@" + current))), JsAttributes.Writable | JsAttributes.Configurable);
        realm.DefineData(realm.Global, "plain", JsValue.FromObject(realm.NewFunction("plain", 1, (_, _) => JsValue.FromString("plain@" + current))), JsAttributes.Writable | JsAttributes.Configurable);
        var repl = C.Repl();
        repl.DeclareHost("declare function ask<T>(prompt: string): string;\ndeclare function plain(prompt: string): string;");
        return (engine, repl, sites);
    }

    [Fact]
    public void A_resolver_gets_every_call_and_lowering_wraps_only_the_callees_it_names_without_changing_the_source()
    {
        var (engine, repl, sites) = CallSiteRealm();
        const string src = "function inner() { return ask<number>('a'); }\n[ask<string>('x'), plain('y'), inner()].join('|')";
        var cell = repl.CheckCell(src, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        var seen = new List<string>();
        int next = 40;
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false, CallSites = (module, call) =>
        {
            // a resolver reads the types of the call it is asked about
            Assert.NotNull(module.TypeOf(call));
            seen.Add(call.Callee is Identifier id ? id.Name : call.Callee.GetType().Name);
            return call.Callee is Identifier { Name: "ask" } ? next++ : null;
        } });

        Assert.Equal(src, lowered.Source.Text);            // no rewritten text: the .ts the spans point into is the agent's own
        var result = engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken).ToString();
        // sites are numbered in lowering order (the function declaration comes first); `plain` is not wrapped, so it still sees the site left by the call before it
        Assert.Equal("ask@41|plain@41|ask@40", result);
        Assert.Equal([41, 40], sites);
        Assert.Equal(["MemberExpression", "ask", "ask", "inner", "plain"], seen.Order(StringComparer.Ordinal).ToArray());   // asked once per call, join included
    }

    [Fact]
    public void Without_a_resolver_nothing_is_wrapped()
    {
        var (engine, repl, sites) = CallSiteRealm();
        var cell = repl.CheckCell("ask<number>('a')", cancellationToken: TestContext.Current.CancellationToken);
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        Assert.Equal("ask@-1", engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken).ToString());
        Assert.Empty(sites);
    }
}
