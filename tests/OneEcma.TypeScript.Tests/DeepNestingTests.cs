using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using Xunit;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Deeply nested source, on a thread with a 1 MB stack.</summary>
public class DeepNestingTests
{
    private static readonly int Limit = new OneEcma.Syntax.ParseOptions().MaxDepth;

    private static string R(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    // how many levels of the limit one repetition takes in the engine, and the source with n repetitions
    private static readonly Dictionary<string, (int Levels, Func<int, string> Make)> Constructs = new()
    {
        ["parentheses"] = (1, n => "const x = " + R("(", n) + "1" + R(")", n) + ";"),
        ["unary"] = (1, n => "const x = " + R("!", n) + "1;"),
        ["power"] = (1, n => "const x = " + R("1 ** ", n) + "1;"),
        ["binary chain"] = (1, n => "const x = " + R("1 + ", n) + "1;"),
        ["call chain"] = (1, n => "function f(): any { return f; } f" + R("()", n) + ";"),
        ["nested calls"] = (1, n => "const f = (a: number) => a; " + R("f(", n) + "1" + R(")", n) + ";"),
        ["member chain"] = (1, n => "const o: any = {}; o.o = o; o" + R(".o", n) + ";"),
        ["element chain"] = (1, n => "const o: any = []; o[0] = o; o" + R("[0]", n) + ";"),
        ["as chain"] = (1, n => "const x = 1" + R(" as number", n) + ";"),
        ["conditional"] = (1, n => "const c = true; const x = " + R("c ? 1 : ", n) + "1;"),
        ["nested conditional"] = (3, n => "const c = true; const x = " + R("c ? (", n) + "1" + R(") : 1", n) + ";"),
        ["assignment"] = (1, n => "let x = 0; " + R("x = ", n) + "1;"),
        ["arrays"] = (1, n => "const x = " + R("[", n) + "1" + R("]", n) + ";"),
        ["objects"] = (1, n => "const x = " + R("{a: ", n) + "1" + R("}", n) + ";"),
        ["functions"] = (2, n => R("function f() { ", n) + R("} ", n)),
        ["function expressions"] = (6, n => "const x = " + R("(function () { return ", n) + "1" + R("; })()", n) + ";"),
        ["arrows"] = (2, n => "const x = " + R("(a: number) => ", n) + "1;"),
        ["callbacks"] = (3, n => "const f = (g: (a: number) => unknown) => g(1); " + R("f(x => ", n) + "1" + R(")", n) + ";"),
        ["classes"] = (4, n => R("class A { m() { ", n) + R("} } ", n)),
        ["class heritage"] = (2, n => "const x = " + R("class extends ", n) + "Object" + R(" {}", n) + ";"),
        ["templates"] = (1, n => "const x = " + R("`a${", n) + "1" + R("}`", n) + ";"),
        ["blocks"] = (1, n => R("{ ", n) + "1;" + R(" }", n)),
        ["else if"] = (1, n => "const c: number = 1; " + R("if (c === 2) { } else ", n) + "{ }"),
        ["nested if"] = (1, n => "const c = 1; " + R("if (c) ", n) + "c;"),
        ["for"] = (1, n => R("for (;false;) ", n) + ";"),
        ["while"] = (1, n => R("while (false) ", n) + ";"),
        ["array patterns"] = (1, n => "function f(" + R("[", n) + "a" + R("]", n) + ": any) { }"),
        ["object patterns"] = (1, n => "function f(" + R("{a: ", n) + "b" + R("}", n) + ": any) { }"),
        ["namespaces"] = (4, n => R("namespace N { ", n) + "export const a = 1;" + R(" }", n)),
        ["array types"] = (1, n => "let x: number" + R("[]", n) + " = [];"),
        ["union types"] = (1, n => "let x: " + R("string | (", n) + "number" + R(")", n) + " = 1;"),
        ["conditional types"] = (1, n => "let x: " + R("1 extends 1 ? ", n) + "number" + R(" : 0", n) + " = 1;"),
        ["function types"] = (1, n => "let x: " + R("() => ", n) + "number;"),
        ["parameter types"] = (1, n => "let x: " + R("(a: ", n) + "number" + R(") => void", n) + ";"),
        ["object types"] = (1, n => "let x: " + R("{a: ", n) + "number" + R("}", n) + " = " + R("{a: ", n) + "1" + R("}", n) + ";"),
        ["generic types"] = (1, n => "let x: " + R("Array<", n) + "number" + R(">", n) + " = [];"),
        ["tuple types"] = (1, n => "let x: " + R("[", n) + "number" + R("]", n) + " = " + R("[", n) + "1" + R("]", n) + ";"),
        ["template types"] = (1, n => "let x: " + R("`a${", n) + "string" + R("}`", n) + ";"),
        ["keyof"] = (1, n => "let x: " + R("keyof ", n) + "string;"),
        ["type assertions"] = (1, n => "const x = " + R("<any>", n) + "1;"),
    };

    public static TheoryData<string> Names => [.. Constructs.Keys];

    private static void OnSmallStack(Action action, int bytes = 1 << 20)
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            bytes);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(100)), "no end");
        Assert.True(failure is null, failure?.ToString());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Source_nested_to_the_limit_parses_checks_runs_and_prints(string name)
    {
        var (levels, make) = Constructs[name];
        string source = make((Limit - 96) / levels);
        OnSmallStack(() =>
        {
            SourceFileNode file = Parser.Parse("deep.ts", source);
            Assert.Empty(file.Diagnostics);

            var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(cell.Success, cell.Diagnostics.FirstOrDefault()?.ToString());
            TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });

            string js = BrowserJsPrinter.Print(file);
            Assert.NotEmpty(js);

            var run = new TypeScriptRunner().RunScript(source, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(run.Success);
        });
    }

    // JavaScript the engine takes is TypeScript too: at the most levels of each construct the engine accepts, this package
    // must accept and run it, however the two count
    [Theory]
    [InlineData("", "{ ", "", " }")]
    [InlineData("v = ", "!", "1", "")]
    [InlineData("v = ", "(", "1", ")")]
    [InlineData("v = ", "1 ** ", "1", "")]
    [InlineData("v = ", "String(", "1", ")")]
    [InlineData("v = ", "a => ", "1", "")]
    [InlineData("v = ", "`${", "1", "}`")]
    [InlineData("v = ", "[", "1", "]")]
    [InlineData("v = ", "({a: ", "1", "})")]
    [InlineData("v = ", "(function () { return ", "1", "; })()")]
    [InlineData("v = ", "true ? 1 : ", "1", "")]
    [InlineData("v = ", "true ? (", "1", ") : 1")]
    [InlineData("v = ", "v = ", "1", "")]
    [InlineData("", "function f() { ", "", "} ")]
    [InlineData("", "class A { m() { ", "", "} } ")]
    [InlineData("v = ", "class extends ", "Object", " {}")]
    [InlineData("", "if (0) {} else ", "{}", "")]
    [InlineData("", "if (1) ", "1;", "")]
    [InlineData("", "for (;0;) ", ";", "")]
    [InlineData("", "while (0) ", ";", "")]
    [InlineData("v = ", "new ", "Object", "")]
    [InlineData("var ", "[", "a", "] = []")]
    [InlineData("var ", "{a: ", "b", "} = {}")]
    public void Whatever_the_engine_accepts_as_JavaScript_is_accepted(string head, string open, string middle, string close)
    {
        string Make(int n) => head + R(open, n) + middle + (head == "var " ? R(close[..1], n) + close[1..] : R(close, n)) + ";";
        OnSmallStack(() =>
        {
            int most = 0;
            for (int step = Limit; step > 0; step /= 2)
            {
                if (most + step <= Limit && ScriptEngine.Check(Make(most + step), cancellationToken: TestContext.Current.CancellationToken).Count == 0)
                {
                    most += step;
                }
            }

            Assert.True(most > Limit / 8, $"the engine takes only {most}");
            SourceFileNode file = Parser.Parse("deep.ts", Make(most));
            Assert.Empty(file.Diagnostics);
            var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(Make(most), cancellationToken: TestContext.Current.CancellationToken);
            Assert.DoesNotContain(cell.Diagnostics, d => d.Code is "OETS0001" or "OETS0003" or "OETS0005");
        });
    }

    // chains are read in loops and have no limit of their own: past what any stack holds they are refused, not fatal
    [Theory]
    [InlineData("const x = 1", " + 1")]
    [InlineData("const o: any = {}; o", ".o")]
    [InlineData("const o: any = {}; o", "()")]
    [InlineData("const o: any = {}; o", "[0]")]
    [InlineData("const o: any = {}; o", "!")]
    [InlineData("const x = 1", " as number")]
    [InlineData("let x: A", ".a")]
    public void Endless_chains_end_without_taking_the_process_down(string head, string link)
    {
        string source = head + R(link, 200_000) + ";";
        OnSmallStack(() =>
        {
            SourceFileNode file = Parser.Parse("long.ts", source);
            if (file.Diagnostics.Count == 0)
            {
                try
                {
                    BrowserJsPrinter.Print(file);
                }
                catch (InvalidOperationException)
                {
                }
            }

            var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
            if (cell.Success)
            {
                try
                {
                    TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
                }
                catch (LoweringException e)
                {
                    Assert.Equal(TypeScriptDiagnosticCodes.TooDeepToLower, e.Code);
                    Assert.True(e.Span.End > e.Span.Start);
                }
            }
        });
    }

    [Theory]
    [InlineData("(", ")", "1")]
    [InlineData("[", "]", "1")]
    [InlineData("{ a: ", " }", "1")]
    [InlineData("!", "", "1")]
    [InlineData("1 ** ", "", "1")]
    [InlineData("new ", "", "A")]
    public void Source_past_the_limit_gets_one_diagnostic_at_a_position(string open, string close, string middle)
    {
        string source = "const ok = 1;\nconst deep = " + R(open, Limit * 2) + middle + R(close, Limit * 2) + ";\n";
        OnSmallStack(() =>
        {
            var d = Assert.Single(Parser.Parse("deep.ts", source).Diagnostics);
            Assert.Equal("OETS0001", d.Code);
            Assert.Equal(2, d.Line);
            Assert.True(d.Column > 1);

            var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("OETS0001", Assert.Single(cell.Diagnostics).Code);
        }, 256 * 1024);
    }

    // twice the text may not cost much more than twice the tokens read, however it nests or fails to close
    [Theory]
    [InlineData("(")]
    [InlineData("(a = ")]
    [InlineData("(a): ")]
    [InlineData("a<")]
    [InlineData("a < (")]
    [InlineData("x = a < b > (")]
    [InlineData("<")]
    [InlineData("<T>(a: ")]
    [InlineData("async (")]
    [InlineData("a ? (")]
    [InlineData("a ? b : ")]
    [InlineData("a?.<")]
    [InlineData("[")]
    [InlineData("{a: ")]
    [InlineData("({[a]: ")]
    [InlineData("`${")]
    [InlineData("f(x => ")]
    [InlineData("class A extends B<")]
    [InlineData("type T = (")]
    [InlineData("let x: (a: ")]
    [InlineData("let x: {a(b: ")]
    [InlineData("let x: A<(")]
    [InlineData("@d(")]
    public void Work_grows_with_the_length_of_the_source(string opening)
    {
        static long Tokens(string source) => Parser.Parse("work.ts", source).TokensRead;

        // within the limit, where all of it is read, and far past it
        foreach (int n in new[] { Limit / 16, 50_000 })
        {
            long small = Tokens(R(opening, n)), large = Tokens(R(opening, 2 * n));
            Assert.True(large <= (small * 5 / 2) + 1000, $"{n}: {small} tokens, then {large}");
        }
    }

    [Fact]
    public void A_deep_check_can_be_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        string source = "const x = " + R("[", Limit / 2) + "1" + R("]", Limit / 2) + ";";
        var repl = new ReplEnvironment(new TypeUniverse());
        OnSmallStack(() =>
        {
            Assert.Throws<OperationCanceledException>(() => repl.CheckCell(source, cancellationToken: cancelled.Token));
            Assert.True(repl.CheckCell(source, cancellationToken: TestContext.Current.CancellationToken).Success);
        });
    }

    [Fact]
    public void Printing_an_empty_body_keeps_its_semicolon()
    {
        string js = BrowserJsPrinter.Print(T.Ok("for (;false;) ; while (false) ; if (1) ; else ; a: ; do ; while (false);"));
        Assert.Empty(ScriptEngine.Check(js, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_long_class_chain_is_not_taken_for_a_cycle()
    {
        string source = "const x = " + R("class extends ", 1_200) + "Object" + R(" {}", 1_200) + ";";
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(cell.Diagnostics, d => d.Code == "TS2506");
    }
}
