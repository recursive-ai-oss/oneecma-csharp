using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Lowered code can be deeper than its source. What lowering returns, the engine accepts.</summary>
public sealed class LoweredDepthTests
{
    private const string Head = "const a: any = {}; a.x = a; a.y = 0; a.f = () => a;\n";

    // long enough to pass the engine's limit whatever the form
    private const int Longest = 4_500;

    private static string R(string text, int n) => string.Concat(Enumerable.Repeat(text, n));

    private static readonly Dictionary<string, Func<int, string>> Forms = new()
    {
        ["member"] = n => Head + "a" + R(".x", n) + ";",
        ["optional"] = n => Head + "a" + R("?.x", n) + ";",
        ["index"] = n => Head + "const k = 'x'; a" + R("[k]", n) + ";",
        ["call"] = n => Head + "a" + R(".f()", n) + ";",
        ["assignment"] = n => Head + "a" + R(".x", n) + ".y = 1;",
        ["compound"] = n => Head + "a" + R(".x", n) + ".y += 1;",
        ["update"] = n => Head + "a" + R(".x", n) + ".y++;",
        ["destructuring target"] = n => Head + "[a" + R(".x", n) + ".y] = [2];",
        ["method"] = n => Head + "class C { m() { return (this as any)" + R(".x", n) + "; } } const c: any = new C(); c.x = c; c.m();",
        ["namespace"] = n => Head + "namespace N { export const v = a" + R(".x", n) + "; }",
        ["binary"] = n => Head + "1" + R(" + 1", n) + ";",
        ["logical"] = n => Head + "a" + R(" && a", n) + ";",
        ["template"] = n => Head + "`" + R("${a.y}", n) + "`;",
        ["template chain"] = n => Head + "`${a" + R(".x", n) + ".y}`;",
    };

    public static TheoryData<string, bool> Chains()
    {
        var data = new TheoryData<string, bool>();
        foreach (string form in Forms.Keys)
        {
            data.Add(form, false);
            data.Add(form, true);
        }

        return data;
    }

    // null when the check or lowering refused the source; anything else must run
    private static LoweredProgram? Lower(string source, bool enforce)
    {
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
        if (!cell.Success)
        {
            Assert.All(cell.Diagnostics, d => Assert.StartsWith("OETS000", d.Code, StringComparison.Ordinal));
            return null;
        }

        try
        {
            return TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = enforce });
        }
        catch (LoweringException e)
        {
            Assert.Equal(TypeScriptDiagnosticCodes.TooDeepToLower, e.Code);
            Assert.InRange(e.Span.Start, 0, source.Length - 1);
            Assert.InRange(e.Span.End, e.Span.Start + 1, source.Length);
            Assert.True(e.Span.Line >= 1 && e.Span.Column >= 1);
            return null;
        }
    }

    private static void Run(LoweredProgram program)
    {
        var engine = new ScriptEngine();
        LoweringRuntime.Install(engine.MainRealm);
        engine.Await(engine.EvaluateCell(program.Program, program.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public void The_longest_chain_lowering_returns_runs(string form, bool enforce)
    {
        var make = Forms[form];
        if (Lower(make(Longest), enforce) is { } whole)
        {
            Run(whole);
            return;
        }

        int runs = 1, refused = Longest;
        while (refused - runs > 1)
        {
            int middle = (runs + refused) / 2;
            if (Lower(make(middle), enforce) is null)
            {
                refused = middle;
            }
            else
            {
                runs = middle;
            }
        }

        // a guard is at most one call around each link
        Assert.True(runs > 1_000, $"{form}: only {runs} links");
        Run(Lower(make(runs), enforce)!);

        // and one link more is refused by lowering, not by the check
        var cell = new ReplEnvironment(new TypeUniverse()).CheckCell(make(refused), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, cell.Diagnostics.FirstOrDefault()?.ToString());
        Assert.Throws<LoweringException>(() => TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = enforce }));
    }

    [Theory]
    [InlineData("if (a.y) { } ", "else if (a.y) { } ", "")]
    [InlineData("a.y = ", "a.y = ", "1;")]
    [InlineData("a.y ? 1 : ", "a.y ? 2 : ", "3;")]
    [InlineData("", "!", "a.y;")]
    public void Constructs_that_nest_as_they_repeat_are_refused_or_run(string head, string link, string tail)
    {
        foreach (bool enforce in (bool[])[false, true])
        {
            foreach (int n in (int[])[500, 1_000, 1_500, 2_100, 3_000, 4_000, 4_200])
            {
                if (Lower(Head + head + R(link, n) + tail, enforce) is { } program)
                {
                    Run(program);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_patterns_functions_classes_and_namespaces_are_refused_or_run(bool enforce)
    {
        string dotted = "n" + R(".n", 99);
        foreach (int n in (int[])[20, 45, 200, 700, 1_400, 2_100, 4_000])
        {
            string[] sources =
            [
                Head + "const " + R("{ x: ", n) + "v" + R(" }", n) + " = a;",
                Head + R("(() => ", n) + "a.y" + R(")()", n) + ";",
                Head + R("class C { m() { ", Math.Min(n, 700)) + R("} }", Math.Min(n, 700)),
                Head + R($"namespace {dotted} {{ ", Math.Min(n, 45)) + "export const v = 1; " + R("}", Math.Min(n, 45)),
            ];
            foreach (string source in sources)
            {
                if (Lower(source, enforce) is { } program)
                {
                    Run(program);
                }
            }
        }
    }

    [Fact]
    public void Modules_and_the_runner_report_it_too()
    {
        string source = Head + "export const v = a" + R(".x", Longest) + ";";
        var sources = new InMemoryModuleSources(new Dictionary<string, string> { ["main.ts"] = source });
        var program = ProgramChecker.Check(new TypeUniverse(), sources, ["main.ts"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(program.Success);
        var refused = Assert.Throws<LoweringException>(() => TsLowering.LowerModule(program.Modules["main.ts"], new LoweringOptions { EnforceAccess = true, Modules = sources }));
        Assert.Equal(TypeScriptDiagnosticCodes.TooDeepToLower, refused.Code);
        Assert.Equal(2, refused.Span.Line);

        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { EnforceAccess = true });
        var error = Assert.Throws<TypeScriptException>(() => runner.RunScript(Head + "a" + R(".x", Longest) + ";", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(TypeScriptDiagnosticCodes.TooDeepToLower, Assert.Single(error.Diagnostics).Code);
    }
}
