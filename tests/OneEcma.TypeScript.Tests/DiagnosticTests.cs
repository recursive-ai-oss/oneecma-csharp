using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class DiagnosticTests
{
    private static Diagnostic Single(string src, string code)
    {
        var f = T.Parse(src);
        return Assert.Single(f.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void Namespace_block_is_rejected_with_its_line()
    {
        var d = Single("const a = 1;\n\nnamespace Foo.Bar {\n  export const x = 1;\n}\nconst b = 2;", "TS9001");
        Assert.Equal((3, 1), (d.Line, d.Column));
        Assert.Contains("namespace", d.Message);
        Assert.Contains("line 3", d.Message);
    }

    [Fact]
    public void Exported_namespace_and_module_blocks_are_rejected()
    {
        var f = T.Parse("export namespace A {}\nmodule B { }\ndeclare module 'x' { export const y: number; }\ndeclare module 'z';");
        Assert.Equal([1, 2, 3, 4], f.Diagnostics.Where(d => d.Code == "TS9001").Select(d => d.Line));
        Assert.Contains("module", f.Diagnostics[1].Message);
    }

    [Fact]
    public void Code_after_a_rejected_namespace_still_parses_and_nothing_inside_leaks_errors()
    {
        var f = T.Parse("namespace N { export function f(): void { %%% } }\nlet ok = 1;\nlet bad = ;");
        Assert.Equal(["TS9001", "TS1109"], f.Diagnostics.Select(d => d.Code));
        Assert.Equal(3, f.Diagnostics[1].Line);
    }

    [Fact]
    public void Declare_global_is_rejected()
    {
        var d = Single("export {};\ndeclare global {\n  interface Window { x: number }\n}", "TS9002");
        Assert.Equal((2, 1), (d.Line, d.Column));
        Assert.Contains("declare global", d.Message);
    }

    [Fact]
    public void Infer_in_conditional_type_is_rejected_at_the_infer_keyword()
    {
        var d = Single("type A = 1;\ntype R<T> = T extends Promise<infer U> ? U : never;", "TS9003");
        Assert.Equal((2, 31), (d.Line, d.Column));
        Assert.Contains("infer", d.Message);
    }

    [Fact]
    public void Out_of_scope_types_inside_speculative_type_arguments_are_still_reported()
    {
        var f = T.Parse("expectType<`a${string}`>();\nconst x = foo<T extends U ? infer V : never>(1);");
        Assert.Equal(["TS9005", "TS9003"], f.Diagnostics.Select(d => d.Code));
        Assert.Equal([1, 2], f.Diagnostics.Select(d => d.Line));
        Assert.Equal(1, f.Diagnostics.Count(d => d.Code == "TS9005"));
    }

    [Fact]
    public void Using_declarations_are_rejected()
    {
        var f = T.Parse("using a = b();\nasync function f() { await using c = d(); }\nfor (using e of g) {}");
        Assert.Equal([1, 2, 3], f.Diagnostics.Where(d => d.Code == "TS9007").Select(d => d.Line));
    }

    [Fact]
    public void Plain_conditional_types_are_allowed()
    {
        T.Ok("type C<T> = T extends string ? 'a' : 'b';");
    }

    [Fact]
    public void Mapped_type_key_remapping_is_rejected_at_as()
    {
        var f = T.Parse("type M<T> = {\n  [K in keyof T as Exclude<K, 'a'>]: T[K];\n};");
        var d = Assert.Single(f.Diagnostics);
        Assert.Equal("TS9004", d.Code);
        Assert.Equal((2, 17), (d.Line, d.Column));
    }

    [Fact]
    public void Template_literal_types_are_rejected()
    {
        var d = Single("type A = 1;\ntype B = `get${string}`;", "TS9005");
        Assert.Equal((2, 10), (d.Line, d.Column));
    }

    [Fact]
    public void Commonjs_interop_forms_are_rejected()
    {
        var f = T.Parse("export = foo;\nimport x = require('y');\nexport import z = A.B;");
        Assert.Equal([1, 2, 3], f.Diagnostics.Where(d => d.Code == "TS9006").Select(d => d.Line));
    }

    [Fact]
    public void Syntax_errors_report_line_and_column_and_recover()
    {
        var f = T.Parse("let x = ;\nlet y = 1;\nfunction (a) {}\nclass { }\nconst z = (1 + ;\nlet w = 2;");
        Assert.True(f.Diagnostics.Count >= 3, string.Join("\n", f.Diagnostics));
        Assert.Equal((1, 9), (f.Diagnostics[0].Line, f.Diagnostics[0].Column));
        Assert.Contains(f.Diagnostics, d => d.Line == 3);
        Assert.Contains(f.Diagnostics, d => d.Line == 5);
        // statements after the errors are still in the tree
        Assert.Contains(f.Statements, s => s is VariableStatement v && v.List.Declarations[0].Name is Identifier { Name: "w" });
    }

    [Theory]
    [InlineData("let a = 1 2;", 1, 11)]
    [InlineData("if (a {\n}", 1, 7)]
    [InlineData("const s = 'abc\nlet t;", 1, 11)]
    [InlineData("x = `abc", 1, 5)]
    [InlineData("/* open", 1, 1)]
    [InlineData("a = [1, 2;\n", 1, 10)]
    [InlineData("class A { m( { } }", 1, 18)]
    [InlineData("let = ;", 1, 7)]
    [InlineData("foo(1,\n  2\nbar();", 3, 1)]
    public void First_error_position(string src, int line, int col)
    {
        var f = T.Parse(src);
        Assert.NotEmpty(f.Diagnostics);
        Assert.Equal((line, col), (f.Diagnostics[0].Line, f.Diagnostics[0].Column));
    }

    [Fact]
    public void Invalid_assignment_target_and_duplicate_modifiers()
    {
        var f = T.Parse("1 = 2;\nclass A { static static x; public private y; }");
        Assert.Contains(f.Diagnostics, d => d.Code == "TS2364" && d.Line == 1);
        Assert.Contains(f.Diagnostics, d => d.Code == "TS1030" && d.Line == 2);
        Assert.Contains(f.Diagnostics, d => d.Code == "TS1028" && d.Line == 2);
    }

    [Fact]
    public void Garbage_input_never_throws_and_always_terminates()
    {
        var rng = new Random(7);
        string alphabet = "{}()[]<>;,.:=+-*/%&|^!~?@#`'\"\\ \nabcdefxyz0123 class function interface type enum const let => ... as satisfies extends";
        for (int i = 0; i < 300; i++)
        {
            var chars = new char[rng.Next(1, 120)];
            for (int j = 0; j < chars.Length; j++)
            {
                chars[j] = alphabet[rng.Next(alphabet.Length)];
            }

            var f = T.Parse(new string(chars));
            Assert.NotNull(f);
        }
    }

    [Fact]
    public void Deep_nesting_is_a_diagnostic_not_a_crash()
    {
        string src = "x = " + new string('(', 5000) + "1" + new string(')', 5000) + ";";
        var f = T.Parse(src);
        Assert.NotEmpty(f.Diagnostics);
    }
}
