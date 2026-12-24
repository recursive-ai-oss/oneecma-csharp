using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Schema;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Very deep or very long source must end in a result or a diagnostic. A stack overflow would end the process.</summary>
public class HostileInputTests
{
    private const int N = 100_000;

    private static string Repeat(string s, int n = N) => string.Concat(Enumerable.Repeat(s, n));

    private const int Chain = 5_000;

    private static string Lines(Func<int, string> line) => string.Join('\n', Enumerable.Range(1, Chain).Select(line));

    public static TheoryData<string> Shapes => new(
        "sum", "members", "calls", "parens", "arrays", "objects", "blocks", "elseif", "arrows", "ternary", "unary", "union",
        "arraytype", "generictype", "objecttype", "templates", "assign", "and", "await", "new", "classes", "index", "nonnull", "as", "decorator", "extends", "aliaschain", "interfacechain", "forwardconst", "qualified", "reexports");

    // one universe for every shape: a refused input must leave it usable for the next check
    private static readonly TypeUniverse Shared = new();

    private static string Source(string shape) => shape switch
    {
        "sum" => "const x = " + Repeat("1+") + "1;",
        "members" => "declare const a: any; a" + Repeat(".b") + ";",
        "calls" => "declare const f: any; f" + Repeat("()") + ";",
        "parens" => "const x = " + Repeat("(") + "1" + Repeat(")") + ";",
        "arrays" => "const x = " + Repeat("[") + Repeat("]") + ";",
        "objects" => "const x = " + Repeat("{a:") + "1" + Repeat("}") + ";",
        "blocks" => Repeat("{") + Repeat("}"),
        "elseif" => "let y = 0; if (y) {} " + Repeat("else if (y) {} "),
        "arrows" => "const x = " + Repeat("() => ") + "1;",
        "ternary" => "declare const c: boolean; const x = " + Repeat("c ? 1 : ") + "1;",
        "unary" => "const x = " + Repeat("!") + "1;",
        "union" => "type T = " + Repeat("'a' | ") + "'b'; const t: T = 'b';",
        "arraytype" => "declare const t: number" + Repeat("[]") + "; const u: string = t;",
        "generictype" => "declare const t: " + Repeat("Array<") + "number" + Repeat(">") + "; const u: string = t;",
        "objecttype" => "declare const t: " + Repeat("{a:") + "number" + Repeat("}") + "; const u: string = t;",
        "templates" => "const x = " + Repeat("`${") + "1" + Repeat("}`") + ";",
        "assign" => "let a = 0; a = " + Repeat("a = ") + "1;",
        "and" => "declare const c: string | null; if (" + Repeat("c && ") + "c) {}",
        "await" => "const x = " + Repeat("await ") + "1;",
        "new" => "declare const F: any; " + Repeat("new ") + "F;",
        "classes" => Repeat("class A { m() { ") + Repeat("} }"),
        "index" => "declare const a: any; a" + Repeat("[0]") + ";",
        "nonnull" => "declare const a: any; a" + Repeat("!") + ";",
        "as" => "const x = 1" + Repeat(" as any") + ";",
        "decorator" => "@a" + Repeat(".b") + " class C {}",
        "extends" => "class C0 {} " + Lines(i => $"class C{i} extends C{i - 1} {{}}") + $" const c: number = new C{Chain}();",
        "aliaschain" => Lines(i => $"type T{i - 1} = T{i} | {i};") + $" type T{Chain} = 0; const t: T0 = 'x';",
        "interfacechain" => "interface I0 { a: number } " + Lines(i => $"interface I{i} extends I{i - 1} {{}}") + $" declare const v: I{Chain}; const n: string = v.a;",
        "forwardconst" => Lines(i => $"function f{i - 1}() {{ return f{i}(); }}") + $" function f{Chain}() {{ return 1; }} const n: string = f0();",
        "qualified" => "declare const t: A" + Repeat(".B") + ";",
        "reexports" => "import { x } from './m0'; const n: string = x;",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Deep_source_ends_in_a_result_or_a_diagnostic(string shape)
    {
        Exception? failure = null;
        // a small stack, so the limit is reached with any host's thread
        var thread = new Thread(() =>
        {
            try
            {
                var source = Source(shape);
                var file = Parser.Parse("deep.ts", source);
                if (!file.HasErrors)
                {
                    Allow<InvalidOperationException>(() => BrowserJsPrinter.Print(file));
                }

                var universe = Shared;
                var files = new Dictionary<string, string>();
                for (int i = 0; shape == "reexports" && i < Chain; i++)
                {
                    files[$"m{i}.ts"] = $"export * from './m{i + 1}';";
                }

                files[$"m{Chain}.ts"] = "export const x = 1;";
                var cell = new ReplEnvironment(universe, new Checking.InMemoryModuleSources(files)).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
                if (cell.Success)
                {
                    foreach (var d in cell.Declarations)
                    {
                        Allow<NotSupportedException>(() => JsonSchema.From(d.Type));
                    }

                    Allow<LoweringException>(() => Evaluate(TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false })));
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        var after = new ReplEnvironment(Shared).CheckCell("const a: number[] = [1, 2].map(x => x * 2); const s: string = a.join(); Promise.resolve(s);", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(after.Success, string.Join("\n", after.Diagnostics));
    }

    private static void Evaluate(LoweredProgram lowered)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false });
        LoweringRuntime.Install(engine.MainRealm);
        try
        {
            engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        }
        catch (JsException)
        {
        }
    }

    [Theory]
    [InlineData("interface I {\n=\n}")]
    [InlineData("interface I { a: number\n) }")]
    [InlineData("let t: {\n% x };")]
    [InlineData("type T = {\n@")]
    public void A_type_member_that_cannot_be_read_does_not_stall_the_parser(string source)
    {
        var file = Parser.Parse("bad.ts", source);
        Assert.True(file.HasErrors);
    }

    // every place the parser reads a list, opened and then fed something it cannot use
    private static readonly string[] ListContexts =
    [
        "interface I {", "interface I { a: string", "type T = {", "let t: [", "type F = (", "let a: A<", "function f<", "function f(", "f(", "const a = [",
        "const o = {", "const {", "const [", "class C {", "class C implements", "class C extends B<", "interface I extends", "enum E {", "switch (x) {",
        "switch (x) { case 1:", "{", "function f() {", "namespace N {", "declare module 'm' {", "import {", "export {", "let a = 1,", "a,", "@d(", "class C { m(",
        "x = `a${", "type L = `a${", "new C(", "a?.[", "type M = { [K in", "import x = require(", "export =", "for (;;",
    ];

    private static readonly string[] Junk =
    [
        "=", ")", "]", "}", ">", ":", ";", ",", ".", "?", "!", "%", "@", "#", "`", "\"", "\\", "=>", "...", "?.", "*", "&", "|", "<", "+", "-", "/", "^", "~",
        "case", "default", "extends", "in", "else", "catch", "1", "\u0001",
    ];

    [Fact]
    public void No_list_in_the_parser_stalls_on_a_token_it_cannot_use()
    {
        var current = "";
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var open in ListContexts)
                {
                    foreach (var junk in Junk)
                    {
                        foreach (var between in new[] { " ", "\n" })
                        {
                            current = open + between + junk;
                            Parser.Parse("bad.ts", current);
                            current = open + between + junk + between + junk + "\n}";
                            Parser.Parse("bad.ts", current);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        }) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the parser did not return for: " + current);
        Assert.True(failure is null, $"{failure?.GetType().Name} for: {current}");
    }

    [Fact]
    public void A_checked_cell_stays_checked_when_its_types_are_read_later()
    {
        // the second `tag` is only resolved when something reads it
        var cell = new ReplEnvironment(Shared).CheckCell("class R { readonly tag?: string; n = 1; readonly tag?: s }\nconst r = new R();", cancellationToken: TestContext.Current.CancellationToken);
        var success = cell.Success;
        var count = cell.Diagnostics.Count;
        foreach (var declaration in cell.Declarations)
        {
            Allow<NotSupportedException>(() => JsonSchema.From(declaration.Type));
        }

        Assert.Equal(success, cell.Success);
        Assert.Equal(count, cell.Diagnostics.Count);
        if (success)
        {
            TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        }
    }

    [Fact]
    public void A_cancelled_check_throws_and_leaves_the_universe_usable()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var repl = new ReplEnvironment(Shared);
        Assert.Throws<OperationCanceledException>(() => repl.CheckCell("const a = 1;", cancellationToken: cancelled.Token));
        Assert.True(repl.CheckCell("const a = 1;", cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    // a "nested too deeply" refusal is a fine outcome; anything else is not
    private static void Allow<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
        }
    }
}
