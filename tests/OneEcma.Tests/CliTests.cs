using RecursiveAI.OneEcma.Cli;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The command-line front end: flags of <c>oneecma run</c>.</summary>
[Collection("Console")]
public sealed class CliTests
{
    private static (int Exit, string Err) RunCli(params string[] args)
    {
        TextWriter saved = Console.Error;
        var err = new StringWriter();
        Console.SetError(err);
        try
        {
            return (Program.Main(args), err.ToString().ReplaceLineEndings("\n"));
        }
        finally
        {
            Console.SetError(saved);
        }
    }

    [Fact]
    public void RunLocalsAddsTheBindingsOfEachFrame()
    {
        string dir = Path.Combine(Path.GetTempPath(), "oneecma-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "job.js");
            File.WriteAllText(file, "function total(order) {\n  const rate = 3;\n  return order.lines.length * rate;\n}\ntotal({ id: 7 });\n");
            (int plainExit, string plain) = RunCli("run", file);
            (int exit, string withLocals) = RunCli("run", "--locals", file);
            Assert.Equal(1, plainExit);
            Assert.Equal(1, exit);
            Assert.DoesNotContain("= locals in", plain, StringComparison.Ordinal);
            Assert.Contains("= locals in total: order = { id }, rate = 3", withLocals, StringComparison.Ordinal);
            Assert.StartsWith(plain.TrimEnd('\n'), withLocals, StringComparison.Ordinal);
            Assert.Equal(2, RunCli("run", "--bogus", file).Exit);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TypeScriptFilesRunAndCheckWithTheFilesTheyImport()
    {
        string dir = Path.Combine(Path.GetTempPath(), "oneecma-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string lib = Path.Combine(dir, "lib.mts");
            string main = Path.Combine(dir, "main.ts");
            File.WriteAllText(lib, "export const n: number = 'x';\n");
            File.WriteAllText(main, "import { n } from './lib.mjs';\nif (n.length !== 1) throw new Error('not imported');\n");

            (int exit, string warned) = RunCli("run", main);
            Assert.Equal(0, exit);
            Assert.Contains("warning[TS2322]", warned, StringComparison.Ordinal);
            Assert.Equal(1, RunCli("run", "--types", "require", main).Exit);
            Assert.Equal((0, ""), RunCli("run", "--types", "skip", main));
            (int checkExit, string checkErr) = RunCli("check", main);
            Assert.Equal(1, checkExit);
            Assert.Contains("lib.mts:1:26", checkErr, StringComparison.Ordinal);
            Assert.Equal(2, RunCli("run", "--types", "loose", main).Exit);

            File.WriteAllText(lib, "export const n = (u: any): number => u.a.b;\n");
            File.WriteAllText(main, "import { n } from './lib.mjs';\nn({});\n");
            (int failed, string report) = RunCli("run", main);
            Assert.Equal(1, failed);
            Assert.Contains("lib.mts:1:", report, StringComparison.Ordinal);
            Assert.Contains("`u.a` is undefined", report, StringComparison.Ordinal);

            // the checker knows the console the commands define, and only the methods it has
            File.WriteAllText(main, "console.log('a'); console.warn('b'); print('c');\n");
            Assert.Equal((0, ""), RunCli("check", main));
            File.WriteAllText(main, "console.table([]);\n");
            (int missing, string unknown) = RunCli("check", main);
            Assert.Equal(1, missing);
            Assert.Contains("TS2339", unknown, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
