using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class PrivateNameTests
{
    private static string InClass(string expression) => $"class A {{ #x = 1; m(o: any, a: any) {{ {expression}; }} }}";

    [Theory]
    [InlineData("#x")]
    [InlineData("#x ?? a")]
    [InlineData("#x ?? er")]
    [InlineData("a ?? #x")]
    [InlineData("a + #x")]
    [InlineData("(#x) in o")]
    [InlineData("1 + #x in o")]
    [InlineData("a < #x in o")]
    [InlineData("#x in #x in o")]
    [InlineData("!#x in o")]
    [InlineData("#x.y in o")]
    [InlineData("#x i\\u006e o")]
    [InlineData("for (#x in o) {}")]
    [InlineData("f(#x)")]
    [InlineData("#x = 1")]
    [InlineData("#x => 1")]
    [InlineData("async #x => 1")]
    [InlineData("new #x()")]
    public void A_private_name_used_as_an_expression_is_a_syntax_error(string expression)
    {
        var file = T.Parse(InClass(expression));
        Assert.True(file.HasErrors, expression);
        Survives(InClass(expression));
    }

    [Theory]
    [InlineData("#x")]
    [InlineData("#x ?? er")]
    [InlineData("(#x) in o")]
    [InlineData("f(#x)")]
    public void The_error_has_the_documented_code(string expression) =>
        Assert.Contains(T.Parse(InClass(expression)).Diagnostics, d => d.Code == "TS1451");

    [Theory]
    [InlineData("const o = { #x: 1 };")]
    [InlineData("const o = { #x() {} };")]
    [InlineData("const o = { get #x() { return 1; } };")]
    [InlineData("const { #x: y } = o;")]
    [InlineData("function f({ #x: y }) {}")]
    [InlineData("interface I { #x: number }")]
    public void A_private_name_as_a_property_name_outside_a_class_is_a_syntax_error(string source)
    {
        Assert.Contains(T.Parse(source).Diagnostics, d => d.Code == "TS18016");
        Survives(source);
    }

    // Misplaced names the parser leaves to later passes: none may surface as an unexpected exception.
    [Theory]
    [InlineData("#x ?? er")]
    [InlineData("#x in o;")]
    [InlineData("o.#x; o?.#x; o.#x = 1; delete o.#x; o.#x++; [o.#x] = [1];")]
    [InlineData("class A { m(o: any) { return #y in o ? o.#y : delete this.#y; } }")]
    [InlineData("class A extends Object { #x = 1; m() { return super.#x; } }")]
    [InlineData("class A { #x = 1; #x = 2; #constructor() {} static #prototype = 1; }")]
    [InlineData("class A { declare #x: number; abstract #y: string; private #z = 1; public #w() {} accessor #v = 1; }")]
    [InlineData("abstract class A { abstract #m(): void; abstract accessor #n: number; }")]
    [InlineData("class A { constructor(private #x: number) {} }")]
    [InlineData("declare class A { #x; } const a = new A();")]
    [InlineData("enum E { #a, b = #a }")]
    [InlineData("class A { #x = 1; @dec #y() {} @a.#x z = 1; }")]
    [InlineData("let v: typeof o.#x; type T = A.#x;")]
    [InlineData("export { #x }; import { #y } from 'm';")]
    public void Misplaced_private_names_end_in_diagnostics_or_documented_exceptions(string source) => Survives(source);

    [Fact]
    public void Private_in_checks_parse_run_and_print()
    {
        const string source = """
            class A {
              #x = 1;
              static has(o: object, y: boolean) { return #x in o && y; }
              static more(o: object, p: object) { return [#x in o, !(#x in o), #x in o in p, y() || #x in o, #x in o ? 1 : 2, #x
                in o]; function y() { return false; } }
            }
            return [A.has(new A(), true), A.has({}, true), ...A.more(new A(), { true: 1 } as object)].join();
            """;
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { TypeCheck = TypeCheckMode.Skip });
        Assert.Equal("true,false,true,false,true,true,1,true", runner.RunAsyncBody(source, cancellationToken: TestContext.Current.CancellationToken).Value.ToString());

        const string typed = "class B { #x = 1; static has(o: object, y: boolean): boolean { return #x in o && y; } }";
        C.Clean(typed);
        Assert.Contains("#x in o && y", BrowserJsPrinter.Print(T.Ok(typed)));
    }

    // parse, print, check, lower and hand to the engine; only documented exceptions are tolerated
    private static void Survives(string source)
    {
        var file = T.Parse(source);
        if (!file.HasErrors)
        {
            Tolerate<InvalidOperationException>(() => BrowserJsPrinter.Print(file));
        }

        var cell = C.Cell(source);
        Assert.DoesNotContain(cell.Diagnostics, d => d.Code == "TS9000");
        Tolerate<InvalidOperationException>(() =>
        {
            var lowered = TsLowering.LowerCell(cell, null, null, new LoweringOptions { AllowTypeErrors = true, AccessGuards = false });
            Tolerate<ArgumentException>(() => ScriptEngine.Check(lowered.Program, lowered.Source, ParseGoal.AsyncFunctionBody));
        });
    }

    private static void Tolerate<TException>(Action action)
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
