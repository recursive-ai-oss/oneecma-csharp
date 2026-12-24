using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>An undeclared type name must give a diagnostic with its line, never hang the checker.</summary>
public class UndeclaredTypeTests
{
    private static T Bounded<T>(Func<T> work)
    {
        var t = Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);
        Assert.True(t.Wait(TimeSpan.FromSeconds(120)), "checker did not return within 120s (hang)");
        return t.Result;
    }

    // A private universe per case: a hang must not poison the shared one.
    private static CellResult Cell(string src, ReplEnvironment? repl = null) =>
        Bounded(() => (repl ?? new ReplEnvironment(new TypeUniverse())).CheckCell(src, cancellationToken: TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("type A = Root | string;", 1)]
    [InlineData("const x = 1;\ntype A = string | Root;", 2)]
    [InlineData("interface I {\n  a: Root;\n}", 2)]
    [InlineData("class K {\n  a: Root | null = null;\n}", 2)]
    [InlineData("function f(a: Root): void {}", 1)]
    [InlineData("function f(): Root { return null as any; }", 1)]
    [InlineData("const x: Array<Root> = [];", 1)]
    [InlineData("const x: Map<string, Root> = new Map();", 1)]
    [InlineData("type A = Promise<Root[]>;", 1)]
    [InlineData("interface I { r: Root }\ninterface J extends Root {}", 2)]
    [InlineData("class C extends Root {}", 1)]
    [InlineData("type A = Partial<Root>;", 1)]
    [InlineData("type A = { [k: string]: Root };", 1)]
    [InlineData("type A = (a: Root) => Root;", 1)]
    [InlineData("type A = [Root, string];", 1)]
    public void Undeclared_name_reports_TS2304_with_line(string src, int line)
    {
        var r = Cell(src);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Line == line && d.Message.Contains("Root"));
    }

    [Theory]
    [InlineData("type A = Root | string;\ninterface Root { n: number }\nconst a: A = { n: 1 };")]
    [InlineData("interface I { a: Root }\nclass Root { v = 1 }\nconst i: I = { a: new Root() };")]
    [InlineData("function f(a: Root): Root { return a; }\ninterface Root { n: number }")]
    [InlineData("const x: Array<Root> = [];\ninterface Root { n: number }")]
    [InlineData("type Tree = Leaf | Node;\ninterface Leaf { v: number }\ninterface Node { l: Tree; r: Tree }")]
    public void Name_declared_later_in_the_same_cell_checks(string src)
    {
        var r = Cell(src);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
    }

    [Fact]
    public void Self_referencing_and_cyclic_aliases_return()
    {
        var r = Cell("type A = A | string;\ninterface I extends I {}\nclass C extends C {}");
        Assert.False(r.Success);
    }

    [Fact]
    public void Undeclared_name_in_a_host_declaration_throws_instead_of_hanging()
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        var ex = Bounded(() => Assert.Throws<ArgumentException>(() => repl.DeclareHost("interface Agent { parent: Root | null }")));
        Assert.Contains("Root", ex.Message);
        // declared later via another declaration works afterwards
        repl.DeclareHost("interface Root { n: number }");
        repl.DeclareHost("interface Agent2 { parent: Root | null }");
    }

    [Fact]
    public void Undeclared_name_in_a_later_cell_after_a_commit()
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        var a = Cell("interface A { n: number }", repl);
        Assert.True(a.Success);
        repl.Commit(a);
        var r = Cell("type U = A | Missing;\nconst v: U = { n: 1 };", repl);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Line == 1 && d.Message.Contains("Missing"));
    }

    [Fact]
    public void Undeclared_name_in_a_module_program()
    {
        var files = new Dictionary<string, string>
        {
            ["a.ts"] = "import { B } from './b';\nexport type U = B | Root;\n",
            ["b.ts"] = "export interface B { n: number }\n",
        };
        var r = Bounded(() => ProgramChecker.Check(new TypeUniverse(), new Checking.InMemoryModuleSources(files), ["a.ts"], cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Path == "a.ts" && d.Diagnostic.Line == 2 && d.Diagnostic.Message.Contains("Root"));
    }

    private static ProgramResult Mods(string a, string b) =>
        Bounded(() => ProgramChecker.Check(new TypeUniverse(), new Checking.InMemoryModuleSources(new Dictionary<string, string> { ["a.ts"] = a, ["b.ts"] = b }), ["a.ts"], cancellationToken: TestContext.Current.CancellationToken));

    // These overflowed the stack (killing the process) before the chain walks were made cycle-safe.
    [Theory]
    [InlineData("export * from './b';", "export * from './a';", false)]
    [InlineData("import { X } from './b'; export { X };", "import { X } from './a'; export { X };", true)]
    [InlineData("export { X } from './b';", "export { X } from './a';", true)]
    [InlineData("import D from './b'; export default class A extends D {}", "import A from './a'; export default class B extends A {}", true)]
    [InlineData("import { B } from './b'; export class A extends B {}", "import { A } from './a'; export class B extends A {}", true)]
    [InlineData("import { y } from './b'; export const x = y;", "import { x } from './a'; export const y = x;", true)]
    [InlineData("import * as b from './b'; export const x = b.y;", "import * as a from './a'; export const y = a.x;", true)]
    public void Cyclic_module_graphs_return(string a, string b, bool errors)
    {
        var r = Mods(a, b);
        Assert.Equal(errors, !r.Success);
    }

    [Fact]
    public void Mutually_importing_modules_with_types_declared_in_the_other_check()
    {
        var r = Mods("import { Root } from './b'; export class A { r: Root | null = null; }", "import { A } from './a'; export type Root = A | string;");
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
    }

    [Theory]
    [InlineData("enum E { A = E.B, B = E.A }", "TS2651")]
    [InlineData("class A { x = this.y; y = this.x; }", "TS7022")]
    [InlineData("class A extends A {}", "TS2506")]
    public void Self_referential_declarations_are_diagnostics_not_exceptions(string src, string code)
    {
        var r = Cell(src);
        Assert.Contains(r.Diagnostics, d => d.Code == code && d.Line == 1);
    }

    [Fact]
    public void A_deep_class_hierarchy_is_not_mistaken_for_a_cycle()
    {
        var src = "class C0 {}\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"class C{i} extends C{i - 1} {{}}"));
        Assert.True(Cell(src).Success);
    }
}

public class InternalFaultLineTests
{
    [Theory]
    [InlineData("[", "]")]
    [InlineData("(", ")")]
    [InlineData("{ a: ", " }")]
    public void Nesting_past_the_stack_is_refused_on_the_statement_line(string open, string close)
    {
        string src = "const ok = 1;\n\nconst deep = " + string.Concat(Enumerable.Repeat(open, 20000)) + "1" + string.Concat(Enumerable.Repeat(close, 20000)) + ";\n";
        // a thread with a small stack makes the depth deterministic without a huge input
        CellResult? r = null;
        var t = new Thread(() => r = new ReplEnvironment(new TypeUniverse()).CheckCell(src, cancellationToken: TestContext.Current.CancellationToken), 256 * 1024);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(120)));
        Assert.False(r!.Success);
        var d = Assert.Single(r.Diagnostics, x => x.Code.StartsWith("OETS", StringComparison.Ordinal) || x.Message.Contains("deep", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, d.Line);
    }

    [Fact]
    public void A_checker_fault_names_the_statement_line()
    {
        // a left-deep chain parses in a loop but the checker recurses once per term: past what any stack holds the checker, not the parser, gives up
        string src = "const ok = 1;\n\nconst deep = " + string.Join(" + ", Enumerable.Repeat("1", 400_000)) + ";\nconst after = 2;\n";
        CellResult? r = null;
        var t = new Thread(() => r = new ReplEnvironment(new TypeUniverse()).CheckCell(src, cancellationToken: TestContext.Current.CancellationToken), 256 * 1024);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(120)));
        Assert.False(r!.Success);
        var d = Assert.Single(r.Diagnostics, x => x.Code == "OETS0003");
        Assert.Equal(3, d.Line);
    }
}
