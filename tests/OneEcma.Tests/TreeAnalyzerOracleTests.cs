using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Test262;
using RecursiveAI.OneEcma.Text;
using Program = RecursiveAI.OneEcma.Syntax.Program;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The direct analysis of a built tree (scopes, bindings, strictness and use flags, every early error) against the reference route that writes the tree as
/// text and parses it: they must find the same errors or give the same scopes and flags.
/// </summary>
public sealed class TreeAnalyzerOracleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (Program Tree, SourceText Source) Build(string text, ParseGoal goal)
    {
        ParseResult r = JsParser.Parse(text, new ParseOptions { Goal = goal, FileName = "t.js" }, Ct);
        return ((Program)TreeCopier.Copy(r.Program), new SourceText(text, "t.js"));
    }

    private static void Agree(string text, ParseGoal goal, bool expectErrors)
    {
        (Program tree, SourceText source) = Build(text, goal);
        OracleOutcome o = TreeOracleCheck.Compare(tree, source, goal, Ct);
        Assert.True(o.Agree, text + "\n" + o.Difference);
        if (expectErrors)
        {
            Assert.True(o.Errors > 0, "the tree should have been refused: " + text);
        }
        else
        {
            Assert.Equal(0, o.Errors);
        }
    }

    [Theory]
    [InlineData("var a = 1; let b = 2; const c = 3; function f(x, y = x, ...z) { var q; return arguments.length + this.v; }")]
    [InlineData("function f() { 'use strict'; return function g(a, b) { return a + b; }; } (function () { return eval('1'); })()")]
    [InlineData("{ function a() {} function a() {} } if (1) function b() {} switch (1) { case 1: function c() {} }")]
    [InlineData("var f = async (a, [b], { c } = {}) => { await a; return this; }; var g = x => arguments;")]
    [InlineData("class A extends B { #p = 1; static #s; static x = this; static { var t = 1; } constructor() { super(); } get v() { return this.#p; } set v(q) {} static async *m() {} [k] = 1; 'str'() {} }")]
    [InlineData("class C { m() { return () => super.m() + new.target; } } var o = { __proto__: null, m() { return super.x; }, get a() { return 1; }, set a(v) {}, async *g() { yield await 1; } };")]
    [InlineData("for (let i = 0; i < 2; i++) { let j = i; } for (var k in {}) {} for (const [a, b] of []) {} for (x of []) ; for (let { y } = o; ;) break;")]
    [InlineData("try { throw 1; } catch ({ message }) { var message2; } try { } catch (e) { var e; } finally { }")]
    [InlineData("label: { break label; } outer: for (;;) { inner: for (;;) { continue outer; } }")]
    [InlineData("with ({}) { var w = 1; function wf() {} } eval('var z'); (0, eval)('1'); eval?.('2');")]
    [InlineData("function f(a, a) { } var arguments; function eval() { } var yield = 1, await = 2, let = 3, static = 4;")]
    [InlineData("function* g() { yield; yield* g(); var x = function* yield2() {}; } async function h() { for await (const x of []) { } }")]
    [InlineData("var { a, b: { c = 1 }, ...rest } = o, [d, , e = 2, ...f] = arr; ({ a, b: [c], ...x } = o); [a.b, c[0], ...d.e] = arr;")]
    [InlineData("function f() { if (1) function inner() {} { function f2() {} } var f2; } function g(f) { { function f() {} } }")]
    [InlineData("a: b: c: while (1) { break a; } do continue; while (0); x = a ? b : c ?? d; y = a ** b ** c; z = `a${b}c`; v = /re/gu;")]
    public void ValidTreesAgreeInScriptsAndFlags(string text) => Agree(text, ParseGoal.Script, expectErrors: false);

    [Theory]
    [InlineData("import a, { b as c, d } from 'm'; import * as ns from 'n'; export { c, ns as nn }; export default function () {} export const k = 1; export * from 'x'; export * as y from 'z'; class K {} export { K as default2 };")]
    [InlineData("export default class { static m() { return import.meta.url; } } export function f() {} export let [p, q] = [1, 2]; await Promise.resolve(); import('x');")]
    [InlineData("import json from './a.json' with { type: 'json' }; export { json }; var await2 = 1; function f() { 'use strict'; }")]
    public void ValidModulesAgree(string text) => Agree(text, ParseGoal.Module, expectErrors: false);

    [Theory]
    [InlineData("let a; let a;")]
    [InlineData("let a; var a;")]
    [InlineData("var a; let a;")]
    [InlineData("{ let a; var a; }")]
    [InlineData("function f() { let x; { var x; } }")]
    [InlineData("function f(a) { let a; }")]
    [InlineData("function f(a, a) { 'use strict'; }")]
    [InlineData("function f(a, a = 1) { }")]
    [InlineData("function f(a, [a]) { }")]
    [InlineData("(a, a) => 1")]
    [InlineData("function f(a = 1) { 'use strict'; }")]
    [InlineData("function f() { 'use strict'; var eval; }")]
    [InlineData("function eval() { 'use strict'; }")]
    [InlineData("function f(eval) { 'use strict'; }")]
    [InlineData("'use strict'; with ({}) {}")]
    [InlineData("'use strict'; var yield;")]
    [InlineData("'use strict'; delete x;")]
    [InlineData("'use strict'; arguments = 1;")]
    [InlineData("'use strict'; eval++;")]
    [InlineData("class A { constructor() {} constructor() {} }")]
    [InlineData("class A { get constructor() {} }")]
    [InlineData("class A { async constructor() {} }")]
    [InlineData("class A { *constructor() {} }")]
    [InlineData("class A { constructor = 1 }")]
    [InlineData("class A { static prototype() {} }")]
    [InlineData("class A { static prototype = 1 }")]
    [InlineData("class A { #a; #a; }")]
    [InlineData("class A { #a; get #a() {} }")]
    [InlineData("class A { get #a() {} set #a(v) {} static get #b() {} get #b() {} }")]
    [InlineData("class A { m() { this.#x; } }")]
    [InlineData("this.#x")]
    [InlineData("class A { #a; m() { delete this.#a; } }")]
    [InlineData("class A { constructor() { super(); } }")]
    [InlineData("class A extends B { m() { super(); } }")]
    [InlineData("class A { x = arguments; }")]
    [InlineData("class A { static { arguments; } }")]
    [InlineData("class A { static { await 1; } }")]
    [InlineData("class A { static { return; } }")]
    [InlineData("function f() { super.x; }")]
    [InlineData("var o = { m() { super(); } };")]
    [InlineData("new.target")]
    [InlineData("return 1;")]
    [InlineData("break;")]
    [InlineData("continue;")]
    [InlineData("while (1) { function f() { break; } }")]
    [InlineData("a: a: ;")]
    [InlineData("break nope;")]
    [InlineData("a: { continue a; }")]
    [InlineData("switch (1) { default: default: }")]
    [InlineData("switch (1) { case 1: let a; case 2: let a; }")]
    [InlineData("try { } catch (e) { let e; }")]
    [InlineData("try { } catch ([e]) { var e; }")]
    [InlineData("for (let a of []) { var a; }")]
    [InlineData("for (let let of []) ;")]
    [InlineData("let let = 1;")]
    [InlineData("const a;")]
    [InlineData("let [a];")]
    [InlineData("for (let i, j of []) ;")]
    [InlineData("for (var i = 1 of []) ;")]
    [InlineData("1 = 2")]
    [InlineData("a++ = 1")]
    [InlineData("++1")]
    [InlineData("1++")]
    [InlineData("[a, ...b, c] = []")]
    [InlineData("({ a: 1 } = {})")]
    [InlineData("({ ...a, b } = {})")]
    [InlineData("a ?? b || c")]
    [InlineData("a || b ?? c")]
    [InlineData("-a ** 2")]
    [InlineData("a?.b`x`")]
    [InlineData("`\\u{110000}`")]
    [InlineData("`\\xZ`")]
    [InlineData("/a/gg")]
    [InlineData("/(/")]
    [InlineData("({ __proto__: 1, __proto__: 2 })")]
    [InlineData("({ a = 1 })")]
    [InlineData("function* g(a = yield) { }")]
    [InlineData("async function f(a = await 1) { }")]
    [InlineData("async (a = await 1) => 1")]
    [InlineData("function* g() { (a = yield) => 1; }")]
    [InlineData("({ get a(b) {} })")]
    [InlineData("({ set a() {} })")]
    [InlineData("({ set a(...b) {} })")]
    [InlineData("if (1) let a;")]
    [InlineData("while (1) function f() {}")]
    [InlineData("a: function* g() {}")]
    [InlineData("while (1) a: function f() {}")]
    [InlineData("import a from 'b';")]
    [InlineData("yield: 1; function* g() { yield: 1; }")]
    [InlineData("function* yield() {} function* g() { function yield() {} (function* yield() {}); }")]
    [InlineData("(function await() {}); async function f() { (function await() {}); (async function await() {}); }")]
    public void InvalidTreesAreRefusedLikeText(string text) => Agree(text, ParseGoal.Script, expectErrors: true);

    [Theory]
    [InlineData("export { a };")]
    [InlineData("export var a; export var a;")]
    [InlineData("export default 1; export default 2;")]
    [InlineData("let a; export { a, a };")]
    [InlineData("export { a as b, c as b }; var a, c;")]
    [InlineData("import a from 'x'; import a from 'y';")]
    [InlineData("import { eval } from 'x';")]
    [InlineData("import { 'a\\uD800' as b } from 'x';")]
    [InlineData("import a from 'x' with { t: '1', t: '2' };")]
    [InlineData("{ import a from 'x'; }")]
    [InlineData("var await;")]
    [InlineData("function f() { var arguments2 = await; }")]
    [InlineData("export { if };")]
    [InlineData("export { 'a' };")]
    [InlineData("with ({}) {}")]
    [InlineData("class A { m() { var let; } }")]
    [InlineData("using x = 1; { using y; }")]
    public void InvalidModulesAreRefusedLikeText(string text) => Agree(text, ParseGoal.Module, expectErrors: true);

    [Fact]
    public void AsyncBodyGoalAgrees()
    {
        const string text = "await 1; const x = 2; return function () { return this; };";
        ParseResult r = JsParser.Parse(text, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = "t.js" }, Ct);
        Assert.False(r.HasErrors);
        var tree = (Program)TreeCopier.Copy(r.Program);
        OracleOutcome o = TreeOracleCheck.Compare(tree, new SourceText(text, "t.js"), ParseGoal.AsyncFunctionBody, Ct);
        Assert.True(o.Agree, o.Difference);
        Assert.Equal(0, o.Errors);
    }

    [Fact]
    public void AnalysisNeverChangesTheBuiltTree()
    {
        const string text = "function f(a, b) { var c = () => this; { function g() {} } return a + b; } class K { #p; m() { return this.#p; } }";
        (Program tree, SourceText source) = Build(text, ParseGoal.Script);
        string before = Dump(tree);
        ParseResult first = TreeBinder.Bind(tree, source, ParseGoal.Script, Ct);
        ParseResult second = TreeBinder.Bind(tree, source, ParseGoal.Script, Ct);
        Assert.False(first.HasErrors);
        Assert.False(second.HasErrors);
        Assert.Equal(before, Dump(tree));
        Assert.NotSame(first.Program.Scope, second.Program.Scope);
    }

    [Fact]
    public void DeepTreesEndInALimitReport()
    {
        // 200,000 nested arrays: far past the depth the analysis walks; it must report, not overflow the stack.
        const string text = "[[]]";
        Expression e = SyntaxFactory.ArrayLiteral([], new Span(0, 2));
        for (int i = 0; i < 200_000; i++)
        {
            e = SyntaxFactory.ArrayLiteral([e], new Span(0, 4));
        }

        Program tree = SyntaxFactory.Program([SyntaxFactory.ExpressionStatement(e, null, new Span(0, 4))], false, new Span(0, 4));
        ParseResult r = TreeBinder.Bind(tree, new SourceText(text, "t.js"), ParseGoal.Script, Ct);
        Assert.True(r.HasErrors);
        Assert.Contains(r.Diagnostics, d => d.Code == "depth-limit");
    }

    [Fact]
    public void LongOperatorChainsAreWalkedWithoutRecursion()
    {
        // A 20,000-term left-leaning chain is as deep as it is long; the analysis walks such chains in a loop.
        const string text = "1 + 1";
        Expression chain = SyntaxFactory.NumberLiteral(1, new Span(0, 1));
        for (int i = 0; i < 20_000; i++)
        {
            chain = SyntaxFactory.BinaryExpression(BinaryOp.Add, chain, SyntaxFactory.NumberLiteral(1, new Span(4, 5)), new Span(0, 5));
        }

        Program tree = SyntaxFactory.Program([SyntaxFactory.ExpressionStatement(chain, null, new Span(0, 5))], false, new Span(0, 5));
        ParseResult r = TreeBinder.Bind(tree, new SourceText(text, "t.js"), ParseGoal.Script, Ct);
        Assert.False(r.HasErrors, string.Join("; ", r.Diagnostics.Select(d => d.Headline)));
    }

    /// <summary>Times binding a large built program by the direct analysis and by the reference route; writes the numbers to the file named by the environment variable, and does nothing without it.</summary>
    [Fact]
    public void BindTimeOfALargeProgram()
    {
        string? outPath = Environment.GetEnvironmentVariable("ONEECMA_BIND_BENCH");
        if (outPath is null)
        {
            return;
        }

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 600; i++)
        {
            sb.Append("function f").Append(i).Append("(a, { b, c = 1 }, ...rest) { let t = 0; const g = (x, y = a) => x + y + b; for (let k = 0; k < rest.length; k++) { t += g(k) * c; } try { t++; } catch (e) { t--; } return { t, h: [a, b, c].map(q => q * 2) }; }\n");
            sb.Append("class K").Append(i).Append(" extends Object { #p = ").Append(i).Append("; static s = [1, 2, 3]; get v() { return this.#p; } m(z) { const { a, ...o } = z; switch (a) { case 1: return `x${o}`; default: return super.toString(); } } }\n");
        }

        string text = sb.ToString();
        (Program tree, SourceText source) = Build(text, ParseGoal.Script);
        (double direct, double reference) = TreeOracleCheck.TimeBind(tree, source, ParseGoal.Script, 7, Ct);
        File.WriteAllText(outPath, $"source {text.Length} chars; direct analysis {direct:F1} ms; print and reparse {reference:F1} ms; ratio {reference / direct:F2}\n");
    }

    [Fact]
    public void TreesAreHeldOnlyWhileTheLogCanBeReplayed()
    {
        const string text = "1 + 1";
        Program Make() => SyntaxFactory.Program([SyntaxFactory.ExpressionStatement(SyntaxFactory.BinaryExpression(BinaryOp.Add, SyntaxFactory.NumberLiteral(1, new Span(0, 1)), SyntaxFactory.NumberLiteral(1, new Span(4, 5)), new Span(0, 5)), null, new Span(0, 5))], false, new Span(0, 5));
        var log = new RecordLog(4096);
        var e = new ScriptEngine(new ScriptEngineOptions { Log = log });
        var source = new SourceText(text, "t.js");
        for (int i = 0; i < 20; i++)
        {
            _ = e.EvaluateCell(Make(), source, Ct);
        }

        Assert.True(log.IsReplayable);
        Assert.Equal(20, log.Trees.Count);

        for (int i = 0; i < 2000 && log.IsReplayable; i++)
        {
            _ = e.EvaluateCell(Make(), source, Ct);
        }

        Assert.False(log.IsReplayable);
        Assert.Empty(log.Trees);
        for (int i = 0; i < 1000; i++)
        {
            _ = e.EvaluateCell(Make(), source, Ct);
        }

        Assert.Empty(log.Trees);
    }

    private static string Dump(Node n)
    {
        var sb = new System.Text.StringBuilder();
        var stack = new Stack<Node>();
        stack.Push(n);
        var kids = new List<Node?>();
        while (stack.Count > 0)
        {
            Node x = stack.Pop();
            sb.Append(x.Kind).Append(':').Append(x.Start).Append('-').Append(x.End);
            if (x is FunctionNode f)
            {
                sb.Append(f.IsStrict).Append(f.UsesThis).Append(f.Scope.Bindings.Count);
            }

            sb.Append(';');
            kids.Clear();
            NodeShape.Children(x, kids);
            for (int i = kids.Count - 1; i >= 0; i--)
            {
                if (kids[i] is { } c)
                {
                    stack.Push(c);
                }
            }
        }

        return sb.ToString();
    }
}
