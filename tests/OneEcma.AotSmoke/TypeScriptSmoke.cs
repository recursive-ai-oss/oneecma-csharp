using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Schema;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.AotSmoke;

/// <summary>Check, lower, run, schema and print one TypeScript program under NativeAOT.</summary>
internal static class TypeScriptSmoke
{
    public static bool Run()
    {
        const string source = """
            interface Point { x: number; y?: string }
            class Box { private total = 0; constructor(public readonly label: string) {} add(p: Point): number { return this.total += p.x; } }
            const box = new Box("b");
            let i = 0; while (i < 3) { box.add({ x: i }); i++; }
            box.add({ x: 1 })
            """;
        var repl = new ReplEnvironment(new TypeUniverse());
        var cell = repl.CheckCell(source);
        if (!cell.Success)
        {
            Console.Error.WriteLine("smoke: typescript did not check: " + string.Join("; ", cell.Diagnostics));
            return false;
        }

        var lowered = TsLowering.LowerCell(cell);
        var engine = new ScriptEngine();
        LoweringRuntime.Install(engine.MainRealm);
        var result = engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source));
        var schema = JsonSchema.From(cell.Declarations.Single(d => d.Name == "Point").Type);
        string script = BrowserJsPrinter.Print(Parser.Parse("a.ts", source));
        bool ok = engine.ToDisplayString(result) == "4" && schema.ToJsonString().Contains("\"x\"", StringComparison.Ordinal) && script.Contains("class Box", StringComparison.Ordinal);
        if (!ok)
        {
            Console.Error.WriteLine($"smoke: typescript gave {engine.ToDisplayString(result)}, {schema.ToJsonString()}");
        }

        return ok;
    }
}
