using System.Numerics;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Test262;
using RecursiveAI.OneEcma.Text;
using Program = RecursiveAI.OneEcma.Syntax.Program;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Programs built in memory through <see cref="SyntaxFactory"/>: they behave as the parsed text does, a malformed tree is refused with a report, and host data, async cells and error positions work.</summary>
public sealed class SyntaxTreeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Program Copy(string text, ParseGoal goal = ParseGoal.Script)
    {
        ParseResult r = JsParser.Parse(text, new ParseOptions { Goal = goal, FileName = "t.ts" }, Ct);
        Assert.False(r.HasErrors, string.Join("; ", r.Diagnostics.Select(d => d.Headline)));
        return (Program)TreeCopier.Copy(r.Program);
    }

    private sealed record Outcome(string Value, string? Kind, string? Headline, string? Report, string? Stack, int Line);

    private static Outcome Run(ScriptEngine e, Func<JsValue> run)
    {
        try
        {
            return new Outcome(e.ToDisplayString(run()), null, null, null, null, 0);
        }
        catch (JsException ex)
        {
            string? stack = ex.Value.IsObject ? e.ToDisplayString(e.GetProperty(ex.Value.AsObject!, "stack")) : null;
            return new Outcome(string.Empty, ex.Report!.Kind, ex.Report.Headline, ex.Report.ToString(), stack, ex.Report.Position.Line);
        }
    }

    // ---- built equals parsed ---------------------------------------------------------------

    [Theory]
    [InlineData("const order = { id: 1, lineItems: [1, 2] };\nconst total = order.items.reduce((s, i) => s + i, 0);")]
    [InlineData("function f() { return g(); }\nfunction g() { return null.x; }\nf();")]
    [InlineData("class A { #p = 1; static s = 2; get v() { return this.#p; } static { A.t = 3; } m() { return super.toString; } }\nnew A().v + A.s + A.t")]
    [InlineData("var out = []; async function f() { await 1; out.push('a'); throw new TypeError('x'); }\nf().catch(e => out.push(e.stack.split('\\n')[0]));\nPromise.resolve().then(() => 0).then(() => out.join())")]
    [InlineData("function* g() { yield 1; yield* [2, 3]; return 4; }\n[...g()].join()")]
    [InlineData("let { a, b: [c, ...d], ...e } = { a: 1, b: [2, 3, 4], x: 5, y: 6 }; [a, c, d, e.x].join()")]
    [InlineData("`a${1 + 1}b` + String.raw`x\\n${2}`")]
    [InlineData("label: for (var i = 0; i < 3; i++) { for (;;) { continue label; } }; i")]
    [InlineData("var o = { get x() { return 1; }, set x(v) {}, async *g() {}, ['k' + 1]: 2, __proto__: null }; Object.keys(o).join()")]
    [InlineData("try { undefinedVar } catch (e) { e.message }")]
    [InlineData("var a = null; a?.b.c ?? 'dflt'")]
    [InlineData("x = 5; typeof x + (function () { return this === undefined; })()")]
    [InlineData("[1, 2, 3].map(x => x ** 2).reduce((a, b) => a + b)")]
    [InlineData("switch (3) { case 1: 'a'; break; default: 'z'; case 4: 'q' }")]
    [InlineData("with ({ q: 4 }) { q + 1 }")]
    [InlineData("var s = 0; for (const k in { a: 1, b: 2 }) s += k; for (const v of [1, 2]) s += v; do { s += '!'; } while (s.length < 8); s")]
    [InlineData("(function () { 'use strict'; return this; })() === undefined")]
    [InlineData("var re = /a(?<n>b+)/gi; 'xABBy'.replace(re, '[$<n>]') + 10n ** 20n + 0xff + 1e21 + .5")]
    [InlineData("var f = async (a, [b], { c } = {}) => a; typeof f + (-(1 + 2)) ** 2 + (1, 2) + !0 + ~1 + void 0")]
    [InlineData("function f(a, b = a + 1, ...r) { return arguments.length + b + r.length; } f(1) + f(1, 2, 3, 4)")]
    [InlineData("var u = 1; u++; --u; u += 2; u **= 2; u ||= 5; u &&= 6; u ??= 7; delete u; typeof u")]
    [InlineData("new (class { constructor() { this.v = new.target.name; } })().v === '' || 1")]
    [InlineData("let t = 1; { let t = 2; } t; function h() { t = 3; } h(); t")]
    public void BuiltTreeBehavesAsTheParsedText(string text)
    {
        var plain = new ScriptEngine();
        Outcome expected = Run(plain, () => plain.Evaluate(text, "t.ts", Ct));
        var built = new ScriptEngine();
        Program tree = Copy(text);
        Outcome actual = Run(built, () => built.Evaluate(tree, new SourceText(text, "t.ts"), Ct));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("let a; let a;")]
    [InlineData("'use strict'; var eval;")]
    [InlineData("function f() { 'use strict'; with (a) {} }")]
    [InlineData("class C { constructor() {} constructor() {} }")]
    [InlineData("var x; let x;")]
    [InlineData("function f(a, a) { 'use strict'; }")]
    [InlineData("class C { m() { this.#nope; } }")]
    [InlineData("function f() { return 1; } return 2;")]
    [InlineData("new.target")]
    [InlineData("({ a: 1 }) = 1;")]
    [InlineData("let let = 1;")]
    [InlineData("for (let i, j of []) ;")]
    [InlineData("'use strict'; 010;")]
    public void EarlyErrorsOfABuiltTreeAreTheParsersEarlyErrors(string text)
    {
        ParseResult parsed = JsParser.Parse(text, new ParseOptions { FileName = "t.ts" }, Ct);
        Assert.True(parsed.HasErrors);
        Program tree;
        try
        {
            tree = (Program)TreeCopier.Copy(parsed.Program);
        }
        catch (NotSupportedException)
        {
            return;
        }

        IReadOnlyList<Diagnostic> d = ScriptEngine.Check(tree, new SourceText(text, "t.ts"), cancellationToken: Ct);
        if (text.Contains("010", StringComparison.Ordinal))
        {
            // A legacy octal literal is spelled in the text, not in the tree (a number has only its value), so the tree is a valid one.
            Assert.Empty(d);
            return;
        }

        Assert.NotEmpty(d);
        Assert.Equal("SyntaxError", d[0].Kind);
        Assert.Equal("t.ts", d[0].Source.Name);
        // The headline is the parser's wording whenever the parser's text fault is a node of the tree.
        Assert.Equal(parsed.Diagnostics[0].Headline, d[0].Headline);
        var e = new ScriptEngine();
        JsException ex = Assert.Throws<JsException>(() => e.Evaluate(tree, new SourceText(text, "t.ts"), Ct));
        Assert.Equal("SyntaxError", ex.Report!.Kind);
        Assert.Equal(d[0].Headline, ex.Report.Headline);
    }

    [Fact]
    public void ABuiltTreeCanBeCompiledMoreThanOnceAndByTwoEngines()
    {
        const string text = "var n = (typeof n === 'number' ? n : 0) + 1; n";
        Program tree = Copy(text);
        var a = new ScriptEngine();
        var b = new ScriptEngine();
        var source = new SourceText(text, "t.ts");
        Assert.Equal("1", a.ToDisplayString(a.Evaluate(tree, source, Ct)));
        Assert.Equal("2", a.ToDisplayString(a.Evaluate(tree, source, Ct)));
        Assert.Equal("1", b.ToDisplayString(b.Evaluate(tree, source, Ct)));
    }

    [Fact]
    public void ReportsAndStackNamesTheOriginalFileLineAndColumn()
    {
        const string text = "// written in another language\nlet x: number = null;\nx.foo;";
        // The tree a front end would build: the types are gone, the spans still point into the original text.
        int decl = text.IndexOf("let x", StringComparison.Ordinal);
        int use = text.IndexOf("x.foo", StringComparison.Ordinal);
        Program tree = SyntaxFactory.Program(
            [
                SyntaxFactory.VariableDeclaration(VarKind.Let, [SyntaxFactory.VariableDeclarator(SyntaxFactory.Identifier("x", new Span(decl + 4, decl + 5)), SyntaxFactory.NullLiteral(new Span(decl + 17, decl + 21)), new Span(decl + 4, decl + 21))], new Span(decl, decl + 22)),
                SyntaxFactory.ExpressionStatement(
                    SyntaxFactory.MemberExpression(SyntaxFactory.Identifier("x", new Span(use, use + 1)), SyntaxFactory.Identifier("foo", new Span(use + 2, use + 5)), false, false, new Span(use, use + 5)),
                    null,
                    new Span(use, use + 6)),
            ],
            false,
            new Span(0, text.Length));
        var engine = new ScriptEngine();
        JsException ex = Assert.Throws<JsException>(() => engine.Evaluate(tree, new SourceText(text, "app/main.ts"), Ct));
        Assert.Equal("Cannot read properties of null (reading 'foo')", ex.Report!.Headline);
        Assert.Equal("app/main.ts", ex.Report.Source.Name);
        Assert.Equal(3, ex.Report.Position.Line);
        string rendered = ex.Report.ToString();
        Assert.Contains("app/main.ts:3:", rendered, StringComparison.Ordinal);
        Assert.Contains("x.foo;", rendered, StringComparison.Ordinal);
        string stack = engine.ToDisplayString(engine.GetProperty(ex.Value.AsObject!, "stack"));
        Assert.Contains("at app/main.ts:3:3", stack, StringComparison.Ordinal);
    }

    // ---- malformed trees -------------------------------------------------------------------

    private static readonly SourceText Text40 = new("0123456789012345678901234567890123456789", "m.ts");

    private static Span S(int a, int b) => new(a, b);

    private static Program Script(params Node[] body) => SyntaxFactory.Program(body, false, S(0, 40));

    private static ExpressionStatement Stmt(Expression e) => SyntaxFactory.ExpressionStatement(e, null, S(0, 10));

    private static Identifier Id(string name, int at = 1) => SyntaxFactory.Identifier(name, S(at, at + 1));

    private static IReadOnlyList<Diagnostic> Check(Program p, ParseGoal goal = ParseGoal.Script) => ScriptEngine.Check(p, Text40, goal, Ct);

    private static void Refused(IReadOnlyList<Diagnostic> d, string headlinePart, int? at = null)
    {
        Assert.NotEmpty(d);
        Assert.Equal("SyntaxError", d[0].Kind);
        Assert.Contains(headlinePart, d[0].Headline, StringComparison.Ordinal);
        Assert.Equal("m.ts", d[0].Source.Name);
        Assert.False(string.IsNullOrEmpty(d[0].ToString()));
        if (at is { } a)
        {
            Assert.Equal(a, d[0].PrimarySpan.Start);
        }
    }

    [Fact]
    public void ANodeUsedTwiceIsRefusedAtTheSecondUse()
    {
        Identifier shared = Id("a", 3);
        Program p = Script(Stmt(SyntaxFactory.BinaryExpression(BinaryOp.Add, shared, shared, S(3, 9))));
        Refused(Check(p), "appears more than once", 3);
        var e = new ScriptEngine();
        Assert.Throws<JsException>(() => e.Evaluate(p, Text40, Ct));
    }

    [Fact]
    public void AChildOfTheWrongCategoryIsRefusedAtTheChild()
    {
        Node ret = SyntaxFactory.ReturnStatement(null, S(7, 12));
        Refused(Check(Script(Stmt(SyntaxFactory.ArrayLiteral([ret], S(5, 15))))), "array literal holds expressions", 7);
        Refused(Check(Script(Stmt(SyntaxFactory.ObjectLiteral([SyntaxFactory.Property(PropertyKind.Init, ret, false, Id("v", 20), false, S(5, 25))], S(5, 26))))), "cannot be the key of a property", 7);
        Refused(Check(Script(SyntaxFactory.IfStatement(Id("c", 4), SyntaxFactory.NullLiteral(S(8, 12)), null, S(0, 20)))), "cannot be used as a statement");
        Refused(Check(Script(SyntaxFactory.VariableDeclaration(VarKind.Var, [SyntaxFactory.VariableDeclarator(SyntaxFactory.NullLiteral(S(4, 8)), null, S(4, 8))], S(0, 9)))), "cannot be declared", 4);
        Refused(Check(Script(Stmt(SyntaxFactory.CallExpression(Id("f", 0), [ret], false, S(0, 10))))), "cannot be an argument", 7);
    }

    [Fact]
    public void ControlWordsWhereTheGrammarForbidsThemAreRefusedWithTheParsersWording()
    {
        Node At(Expression e) => Stmt(e);
        Refused(Check(Script(SyntaxFactory.ReturnStatement(null, S(2, 9)))), "Illegal return statement", 2);
        Refused(Check(Script(SyntaxFactory.BreakStatement(null, S(2, 9)))), "Illegal break statement");
        Refused(Check(Script(At(SyntaxFactory.AwaitExpression(SyntaxFactory.NumberLiteral(1, S(8, 9)), S(2, 9))))), string.Empty);
        Refused(Check(Script(At(SyntaxFactory.YieldExpression(SyntaxFactory.NumberLiteral(1, S(8, 9)), false, S(2, 9))))), string.Empty);
        Refused(Check(Script(At(SyntaxFactory.MemberExpression(SyntaxFactory.SuperExpression(S(2, 7)), Id("x", 8), false, false, S(2, 9))))), "'super' keyword unexpected here");
        Refused(Check(Script(At(SyntaxFactory.MetaProperty("new", "target", S(2, 12))))), "new.target expression is not allowed here");
    }

    [Fact]
    public void ErrorNodesOfARecoveredParseCannotBeRun()
    {
        ParseResult r = JsParser.Parse("f(1 +", new ParseOptions { FileName = "e.ts" }, Ct);
        Assert.True(r.HasErrors);
        IReadOnlyList<Diagnostic> d = ScriptEngine.Check(r.Program, r.Source, ParseGoal.Script, Ct);
        Assert.NotEmpty(d);
        Assert.Contains("error placeholders", d[0].Headline, StringComparison.Ordinal);
        Assert.Equal("e.ts", d[0].Source.Name);
    }

    [Fact]
    public void ASpanOutsideTheTextOrBackwardsIsRefused()
    {
        Refused(Check(Script(Stmt(SyntaxFactory.NumberLiteral(1, S(30, 90))))), "outside the original text", 30);
        Refused(Check(Script(Stmt(SyntaxFactory.NumberLiteral(1, S(30, 20))))), "outside the original text");
        Refused(Check(Script(Stmt(SyntaxFactory.NumberLiteral(1, S(-3, 2))))), "outside the original text");
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("a-b")]
    [InlineData("a;b()")]
    public void AnInvalidIdentifierNameIsRefused(string name)
        => Refused(Check(Script(Stmt(SyntaxFactory.Identifier(name, S(3, 4))))), "not a valid identifier name", 3);

    [Fact]
    public void ReservedWordsAsNamesAndBadLiteralsAreRefused()
    {
        Refused(Check(Script(Stmt(Id("if", 3)))), string.Empty);
        Refused(Check(Script(Stmt(SyntaxFactory.NumberLiteral(-1, S(3, 4))))), "not negative", 3);
        Refused(Check(Script(Stmt(SyntaxFactory.NumberLiteral(double.NaN, S(3, 4))))), "not negative or NaN", 3);
        Refused(Check(Script(Stmt(SyntaxFactory.BigIntLiteral(BigInteger.MinusOne, S(3, 4))))), "not negative", 3);
        Refused(Check(Script(Stmt(SyntaxFactory.RegExpLiteral("(", "", S(3, 6))))), "Invalid regular expression", 4);
        Refused(Check(Script(Stmt(SyntaxFactory.RegExpLiteral(string.Empty, "", S(3, 6))))), "has a pattern", 3);
        Refused(Check(Script(Stmt(SyntaxFactory.RegExpLiteral("a", "gg", S(3, 6))))), string.Empty, 3);
        Refused(Check(Script(SyntaxFactory.ExpressionStatement(SyntaxFactory.StringLiteral("x", S(0, 5)), "a'b\"c", S(0, 6)))), "text of a directive", 0);
        Refused(Check(Script(Stmt(SyntaxFactory.TemplateLiteral([SyntaxFactory.TemplateElement("a", "a", false, S(1, 2))], [Id("q", 3)], S(0, 9))))), "one more literal chunk", 0);
    }

    [Fact]
    public void ALoneSurrogateAndOddCharactersInAStringAreLegalValues()
    {
        string odd = "a\"b\\c\n\u2028\ud800x\0";
        var e = new ScriptEngine();
        Program p = Script(Stmt(SyntaxFactory.StringLiteral(odd, S(0, 8))));
        JsValue v = e.Evaluate(p, Text40, Ct);
        Assert.Equal(odd, v.AsString);
    }

    [Fact]
    public void AShapeNoParserCouldProduceIsRefused()
    {
        // `if (c) if (d) x; else y;` binds the else to the inner if. A tree has no such ambiguity: an outer else over an inner if with no else of its own
        // means `if (c) { if (d) x; } else y;`, which is a valid program, so the tree is accepted.
        IfStatement inner = SyntaxFactory.IfStatement(Id("d", 10), Stmt(Id("x", 14)), null, S(6, 16));
        Assert.Empty(Check(Script(SyntaxFactory.IfStatement(Id("c", 4), inner, Stmt(Id("y", 24)), S(0, 30)))));
        // `(-a) ** b` needs the parentheses to be written; the unparenthesized tree is the one the grammar forbids.
        Expression neg = SyntaxFactory.UnaryExpression(UnaryOp.Minus, Id("a", 5), S(4, 6));
        Refused(Check(Script(Stmt(SyntaxFactory.BinaryExpression(BinaryOp.Exponent, neg, Id("b", 12), S(4, 13))))), string.Empty);
        Expression neg2 = SyntaxFactory.UnaryExpression(UnaryOp.Minus, Id("a", 5), S(4, 6), parenthesized: true);
        Assert.Empty(Check(Script(Stmt(SyntaxFactory.BinaryExpression(BinaryOp.Exponent, neg2, Id("b", 12), S(4, 13))))));
        // `a ?? b || c` is forbidden; with the parentheses it is fine.
        Expression or = SyntaxFactory.LogicalExpression(LogicalOp.Or, Id("b", 6), Id("c", 11), S(6, 12));
        Refused(Check(Script(Stmt(SyntaxFactory.LogicalExpression(LogicalOp.Coalesce, Id("a", 1), or, S(1, 12))))), string.Empty);
    }

    [Fact]
    public void TheGoalMustMatchTheTree()
    {
        Program module = SyntaxFactory.Program([], true, S(0, 40));
        Refused(Check(module), "module tree cannot run as a script");
        Refused(Check(Script(), ParseGoal.Module), "script tree cannot run as a module");
        Assert.Throws<ArgumentException>(() => ScriptEngine.Check(module, Text40, ParseGoal.Eval, Ct));
        Assert.Throws<ArgumentNullException>(() => SyntaxFactory.Identifier(null!, S(0, 1)));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Program([null!], false, S(0, 1)));
    }

    [Fact]
    public void AVeryDeepTreeIsRefusedOrRunWithoutOverflowingTheHostStack()
    {
        // A long left-leaning chain is as deep as it is long, and fine: the parser reads it iteratively.
        Expression chain = SyntaxFactory.NumberLiteral(1, S(0, 1));
        for (int i = 0; i < 20_000; i++)
        {
            chain = SyntaxFactory.BinaryExpression(BinaryOp.Add, chain, SyntaxFactory.NumberLiteral(1, S(0, 1)), S(0, 1));
        }

        var e = new ScriptEngine();
        Assert.Equal("20001", e.ToDisplayString(e.Evaluate(Script(Stmt(chain)), Text40, Ct)));

        // Deep nesting is limited like the parser's: a report, not a crash.
        Expression nested = SyntaxFactory.NumberLiteral(1, S(0, 1));
        for (int i = 0; i < 200_000; i++)
        {
            nested = SyntaxFactory.ArrayLiteral([nested], S(0, 1));
        }

        IReadOnlyList<Diagnostic> d = Check(Script(Stmt(nested)));
        Assert.NotEmpty(d);
        Assert.Equal("SyntaxError", d[0].Kind);
    }

    // ---- modules ---------------------------------------------------------------------------

    [Fact]
    public void ABuiltModuleCanBeImportedByTextAndBuiltModules()
    {
        const string lib = "export const a = 40;\nexport default function two() { return 2; }\nexport function boom() { return null.x; }";
        const string main = "import two, { a, boom as b } from 'lib';\nexport const z = a + two();\nexport { b };";
        var host = new InMemoryModuleHost(1);
        host.Add("lib.ts", Copy(lib, ParseGoal.Module), new SourceText(lib, "lib.ts"));
        host.Add("main.ts", Copy(main, ParseGoal.Module), new SourceText(main, "main.ts"));
        host.Add("lib", "export { default } from 'lib.ts'; export * from 'lib.ts';");
        var e = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsValue ns = e.EvaluateModule("main.ts", Ct);
        Assert.Equal("42", e.ToDisplayString(e.GetProperty(ns.AsObject!, "z")));
        JsValue boom = e.GetProperty(ns.AsObject!, "b");
        JsException ex = Assert.Throws<JsException>(() => e.Call(boom, JsValue.Undefined, default, Ct));
        Assert.Equal("lib.ts", ex.Report!.Source.Name);
        Assert.Equal(3, ex.Report.Position.Line);
    }

    [Fact]
    public void ABuiltModuleWithAnEarlyErrorFailsTheImportWithThePositionInItsText()
    {
        const string lib = "export const a = 1;\nexport const a = 2;";
        var host = new InMemoryModuleHost(1);
        ParseResult parsed = JsParser.Parse(lib, new ParseOptions { Goal = ParseGoal.Module, FileName = "lib.ts" }, Ct);
        host.Add("lib.ts", (Program)TreeCopier.Copy(parsed.Program), new SourceText(lib, "lib.ts"));
        var e = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsException ex = Assert.Throws<JsException>(() => e.EvaluateModule("lib.ts", Ct));
        Assert.Equal("SyntaxError", ex.Report!.Kind);
        Assert.Equal("lib.ts", ex.Report.Source.Name);
        Assert.Equal(2, ex.Report.Position.Line);
    }

    // ---- host data -------------------------------------------------------------------------

    private static string Tag(Node n) => n.Kind + "@" + n.Start;

    [Fact]
    public void HostDataIsReadFromFunctionValuesAndClassMembersFromTheConstructor()
    {
        const string text = "class A { static s = 1; f = 2; #p = 3; m() {} get g() { return 1; } set g(v) {} static sm() {} #pm() {} static #spm() {} static { } constructor() {} }\nfunction top() {}\nconst arrow = () => 1;\nconst o = { meth() {}, get acc() { return 1; } };\n[A, top, arrow, o.meth, Object.getOwnPropertyDescriptor(o, 'acc').get, A.prototype.m, Object.getOwnPropertyDescriptor(A.prototype, 'g').set, parseInt]";
        TreeCopier.HostDataFor = n => n is FunctionNode or ClassNode or PropertyDefinition ? Tag(n) : null;
        Program tree;
        try
        {
            tree = Copy(text);
        }
        finally
        {
            TreeCopier.HostDataFor = null;
        }

        var e = new ScriptEngine();
        JsObject list = e.Evaluate(tree, new SourceText(text, "h.ts"), Ct).AsObject!;
        JsValue At(int i) => e.GetProperty(list, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string Data(JsValue v) => JsRealm.TryGetHostData(v, out object? d) ? (string)d! : "none";
        int Pos(string needle) => text.IndexOf(needle, StringComparison.Ordinal);

        // A class constructor reports its class's data, not that of its explicit constructor.
        Assert.Equal("ClassNode@" + Pos("class A") + "", Data(At(0)));
        Assert.Equal("FunctionNode@" + Pos("function top"), Data(At(1)));
        Assert.Equal("FunctionNode@" + Pos("() => 1"), Data(At(2)));
        Assert.Equal("FunctionNode@" + Pos("meth()"), Data(At(3)));
        Assert.StartsWith("FunctionNode@", Data(At(4)), StringComparison.Ordinal);
        Assert.StartsWith("FunctionNode@", Data(At(5)), StringComparison.Ordinal);
        Assert.StartsWith("FunctionNode@", Data(At(6)), StringComparison.Ordinal);
        Assert.Equal("none", Data(At(7)));
        Assert.False(JsRealm.TryGetHostData(JsValue.FromNumber(1), out _));
        Assert.False(JsRealm.TryGetClassMembers(At(1), out _));

        Assert.True(JsRealm.TryGetClassMembers(At(0), out IReadOnlyList<ClassMemberInfo> members));
        string Describe(ClassMemberInfo m) => $"{m.Name}|{(m.IsPrivate ? "private" : "public")}|{(m.IsStatic ? "static" : "instance")}|{m.Kind}|{((string)m.HostData!)[..(((string)m.HostData!).IndexOf('@', StringComparison.Ordinal))]}";
        Assert.Equal(
            [
                "s|public|static|Field|PropertyDefinition",
                "f|public|instance|Field|PropertyDefinition",
                "#p|private|instance|Field|PropertyDefinition",
                "m|public|instance|Method|FunctionNode",
                "g|public|instance|Getter|FunctionNode",
                "g|public|instance|Setter|FunctionNode",
                "sm|public|static|Method|FunctionNode",
                "#pm|private|instance|Method|FunctionNode",
                "#spm|private|static|Method|FunctionNode",
            ],
            members.Select(Describe).ToArray());
        Assert.Equal("PropertyDefinition@" + Pos("static s"), (string)members[0].HostData!);

        // Parsed code has none.
        var plain = new ScriptEngine();
        JsValue fn = plain.Evaluate("(function () {})", "p.js", Ct);
        Assert.False(JsRealm.TryGetHostData(fn, out _));
    }

    [Fact]
    public void RetargetingAnInstanceKeepsTheClassListingOnTheConstructorAndEnforcesPrivateBrands()
    {
        const string text = "class A { #x = 1; getX() { return this.#x; } }\nclass B { #y = 2; getY() { return this.#y; } }\nconst a = new A();\nObject.setPrototypeOf(a, B.prototype);\nglobalThis.a = a; globalThis.A = A; globalThis.B = B;\n[a instanceof B, a instanceof A, typeof a.getX, A.prototype.getX.call(a)].join()";
        TreeCopier.HostDataFor = n => n is FunctionNode or ClassNode or PropertyDefinition ? Tag(n) : null;
        Program tree;
        try
        {
            tree = Copy(text);
        }
        finally
        {
            TreeCopier.HostDataFor = null;
        }

        var e = new ScriptEngine();
        Assert.Equal("true,false,undefined,1", e.ToDisplayString(e.Evaluate(tree, new SourceText(text, "r.ts"), Ct)));
        JsValue ctor = e.GetProperty(e.GetProperty(e.Global, "a").AsObject!, "constructor");
        Assert.True(JsRealm.TryGetHostData(ctor, out object? data));
        Assert.Equal("ClassNode@" + text.IndexOf("class B", StringComparison.Ordinal), data);
        Assert.True(JsRealm.TryGetClassMembers(ctor, out IReadOnlyList<ClassMemberInfo> members));
        Assert.Equal(["#y", "getY"], members.Select(m => m.Name).ToArray());

        // By design: the instance has no #y, so the brand check against the new class's private names throws, as the specification says.
        JsException ex = Assert.Throws<JsException>(() => e.Evaluate("a.getY()", "q.js", Ct));
        Assert.Equal("TypeError", ex.Report!.Kind);
        Assert.Equal("Cannot read private member #y from an object whose class did not declare it", ex.Report.Headline);
    }

    // ---- async script cells ----------------------------------------------------------------

    private static ScriptEngine CellEngine(out Func<JsPromise?> pending, bool throwUnhandled = true)
    {
        JsPromise? last = null;
        var e = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = throwUnhandled });
        JsRealm realm = e.MainRealm;
        e.DefineGlobalFunction("hostWait", 0, (_, _) =>
        {
            last = realm.NewPromise();
            return last.Value;
        });
        pending = () => last;
        return e;
    }

    private static Program Cell(string text, string name = "cell.ts") => (Program)TreeCopier.Copy(JsParser.Parse(text, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = name }, Ct).Program);

    [Fact]
    public void CellDeclarationsPersistInTheGlobalEnvironmentAcrossCells()
    {
        ScriptEngine e = CellEngine(out _);
        const string one = "let a = 1; const c = 2; var v = 3; function f() { return a + c + v; } class K {}\nclass L { static n = 7; }";
        JsValue first = e.EvaluateCell(Cell(one), new SourceText(one, "cell.ts"), Ct);
        Assert.Equal(JsPromiseState.Fulfilled, e.MainRealm.AsPromise(first)!.State);
        const string two = "a + c + f() + L.n";
        Assert.Equal("16", e.ToDisplayString(e.Await(e.EvaluateCell(Cell(two), new SourceText(two, "cell2.ts"), Ct), Ct)));
        // A later text script, and a text cell, see the same bindings; var and function are properties of the global object, let/const/class are not.
        Assert.Equal("function,function,3,,function", e.ToDisplayString(e.Evaluate("[typeof K, typeof f, globalThis.v, globalThis.a, typeof globalThis.f].join()", "s.js", Ct)));
        Assert.Equal("7", e.ToDisplayString(e.Await(e.EvaluateCell("let a2 = a + 6; a2", "t.js", Ct), Ct)));
        Assert.Equal("7", e.ToDisplayString(e.Evaluate("a2", "s2.js", Ct)));
    }

    [Fact]
    public void ACellSuspendedOnAwaitStaysPendingUntilTheHostSettlesIt()
    {
        ScriptEngine e = CellEngine(out Func<JsPromise?> pending);
        const string text = "const r = await hostWait();\nr + 1";
        JsValue promise = e.EvaluateCell(Cell(text), new SourceText(text, "cell.ts"), Ct);
        JsPromise p = e.MainRealm.AsPromise(promise)!;
        Assert.Equal(JsPromiseState.Pending, p.State);
        // The host keeps turning meanwhile: other code runs, and a name the cell declared is in its temporal dead zone until it is initialized.
        Assert.Equal("1", e.ToDisplayString(e.Evaluate("1", "x.js", Ct)));
        Assert.Throws<JsException>(() => e.Evaluate("r", "x.js", Ct));
        pending()!.Resolve(JsValue.FromNumber(41));
        e.RunJobs(Ct);
        Assert.Equal(JsPromiseState.Fulfilled, p.State);
        Assert.Equal("42", e.ToDisplayString(p.Result));
        Assert.Equal("41", e.ToDisplayString(e.Evaluate("r", "x.js", Ct)));
    }

    [Fact]
    public void ARejectedCellCarriesAFullReportInTheOriginalText()
    {
        ScriptEngine e = CellEngine(out _);
        const string text = "let n: number = 1;\nawait null;\nthrow new TypeError('boom ' + n);";
        int at = text.IndexOf("throw", StringComparison.Ordinal);
        var built = Erase(text);
        JsException ex = Assert.Throws<JsException>(() => e.EvaluateCell(built, new SourceText(text, "cells/3.ts"), Ct));
        Assert.Equal("TypeError", ex.Report!.Kind);
        Assert.Equal("boom 1", ex.Report.Headline);
        Assert.Equal("cells/3.ts", ex.Report.Source.Name);
        Assert.Equal(3, ex.Report.Position.Line);
        Assert.Contains("cells/3.ts:3:", ex.Report.ToString(), StringComparison.Ordinal);
        _ = at;

        ScriptEngine quiet = CellEngine(out _, throwUnhandled: false);
        JsValue rejected = quiet.EvaluateCell(built, new SourceText(text, "cells/3.ts"), Ct);
        Assert.Equal(JsPromiseState.Rejected, quiet.MainRealm.AsPromise(rejected)!.State);

        static Program Erase(string t)
        {
            // The type annotation is not JavaScript; a front end erases it, so the tree is built from the erased text over the same positions.
            string erased = t.Replace(": number", "        ", StringComparison.Ordinal);
            return Cell(erased, "cells/3.ts");
        }
    }

    [Fact]
    public void ACellRedeclaringAGlobalLexicalNameIsTheSameSyntaxErrorAndConstStaysConst()
    {
        ScriptEngine e = CellEngine(out _);
        e.EvaluateCell("let a = 1; const c = 2; var v = 3;", "c1.js", Ct);
        JsException redeclared = Assert.Throws<JsException>(() => e.EvaluateCell(Cell("let a = 5;"), new SourceText("let a = 5;", "c2.ts"), Ct));
        Assert.Equal("SyntaxError", redeclared.Report!.Kind);
        Assert.Equal("Identifier 'a' has already been declared", redeclared.Report.Headline);
        JsException varOverLet = Assert.Throws<JsException>(() => e.EvaluateCell(Cell("var c;"), new SourceText("var c;", "c3.ts"), Ct));
        Assert.Equal("Identifier 'c' has already been declared", varOverLet.Report!.Headline);
        // The script route says the same.
        JsException script = Assert.Throws<JsException>(() => e.Evaluate("let a = 5;", "s.js", Ct));
        Assert.Equal(redeclared.Report.Headline, script.Report!.Headline);
        // Declaring a var again is fine; a const cannot be assigned.
        e.EvaluateCell("var v = 4;", "c4.js", Ct);
        Assert.Equal("4", e.ToDisplayString(e.Evaluate("v", "s.js", Ct)));
        JsException constant = Assert.Throws<JsException>(() => e.EvaluateCell(Cell("c = 3;"), new SourceText("c = 3;", "c5.ts"), Ct));
        Assert.Equal("TypeError", constant.Report!.Kind);
        Assert.Equal("Assignment to constant variable.", constant.Report.Headline);
        Assert.Equal("2", e.ToDisplayString(e.Evaluate("c", "s.js", Ct)));
    }

    [Fact]
    public void ATextCellKeepsItsCompletionValueAcrossAnAwait()
    {
        ScriptEngine e = CellEngine(out _);
        Assert.Equal("20", e.ToDisplayString(e.Await(e.EvaluateCell("let t = 10; await null; t * 2", "t.js", Ct), Ct)));
        Assert.Equal("5", e.ToDisplayString(e.Await(e.EvaluateCell("if (true) { await 0; return 5; }", "t2.js", Ct), Ct)));
    }

    // ---- error positions ---------------------------------------------------------------------

    [Fact]
    public void AnErrorValueSaysWhereItWasCreatedEvenWhenScriptCaughtIt()
    {
        const string text = "function make() {\n  return new RangeError('r');\n}\nlet caught;\ntry {\n  null.x;\n} catch (err) {\n  caught = err;\n}\nglobalThis.thrown = caught; globalThis.made = make();";
        Program tree = Copy(text);
        var e = new ScriptEngine();
        e.Evaluate(tree, new SourceText(text, "pos.ts"), Ct);
        JsValue thrown = e.GetProperty(e.Global, "thrown");
        Assert.True(JsRealm.TryGetErrorPosition(thrown, out StackFrameInfo f));
        Assert.Equal("pos.ts", f.Source.Name);
        Assert.Equal(new LinePosition(6, 8), f.Position);
        string stack = e.ToDisplayString(e.GetProperty(thrown.AsObject!, "stack"));
        Assert.Contains("pos.ts:6:8", stack, StringComparison.Ordinal);
        Assert.Equal(text.IndexOf("x;", StringComparison.Ordinal), f.Span.Start >= 0 ? f.Pos : -1);

        JsValue made = e.GetProperty(e.Global, "made");
        Assert.True(JsRealm.TryGetErrorPosition(made, out StackFrameInfo m));
        Assert.Equal("make", m.Function);
        Assert.Equal(2, m.Position.Line);
        Assert.False(JsRealm.TryGetErrorPosition(JsValue.FromNumber(1), out _));
        Assert.False(JsRealm.TryGetErrorPosition(JsValue.FromObject(e.MainRealm.NewObject()), out _));
    }

    // ---- replay and modes ----------------------------------------------------------------------

    [Fact]
    public void ABuiltTreeIsExplainedAndReplayedInProcess()
    {
        const string text = "const order = { id: 1, lineItems: [1, 2, 3] };\nconst total = order.items.reduce((s, i) => s + i, 0);";
        Program tree = Copy(text);
        var log = new RecordLog();
        var e = new ScriptEngine(new ScriptEngineOptions { Log = log });
        JsException ex = Assert.Throws<JsException>(() => e.Evaluate(tree, new SourceText(text, "o.ts"), Ct));
        string report = ex.Report!.ToString();
        Assert.DoesNotContain("explanation unavailable", report, StringComparison.Ordinal);
        Assert.Contains("o.ts:2:", report, StringComparison.Ordinal);
        Assert.Contains("lineItems", report, StringComparison.Ordinal);
        ReplayResult replay = ScriptEngine.Replay(log, cancellationToken: Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(ex.Report.Headline, replay.Exception!.Report!.Headline);

        // A log read back from bytes holds no trees, and says so instead of guessing.
        RecordLog bytes = RecordLog.FromArray(log.ToArray());
        ReplayResult cold = ScriptEngine.Replay(bytes, cancellationToken: Ct);
        Assert.Contains("syntax tree", cold.Divergence ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltTreesRunInFriendlyAndFastMode()
    {
        const string text = "var s = 0; for (var i = 0; i < 100; i++) { s += i % 7; } s";
        Program tree = Copy(text);
        foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
        {
            var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
            Assert.Equal("295", e.ToDisplayString(e.Evaluate(tree, new SourceText(text, "m.ts"), Ct)));
        }
    }

    [Fact]
    public void LimitsApplyToBuiltTrees()
    {
        const string text = "for (;;) {}";
        Program tree = Copy(text);
        var e = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 100_000 } });
        JsLimitException ex = Assert.Throws<JsLimitException>(() => e.Evaluate(tree, new SourceText(text, "l.ts"), Ct));
        Assert.Equal(LimitKind.Fuel, ex.Kind);
    }
}
