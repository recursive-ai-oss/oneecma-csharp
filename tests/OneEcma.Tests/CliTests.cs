using RecursiveAI.OneEcma.Cli;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The command-line front end: <c>oneecma run</c> and <c>check</c>, with JavaScript and TypeScript files.</summary>
[Collection("Console")]
public sealed class CliTests
{
    private static (int Exit, string Out, string Err) Cli(params string[] args)
    {
        TextWriter savedOut = Console.Out;
        TextWriter savedError = Console.Error;
        var output = new StringWriter();
        var err = new StringWriter();
        Console.SetOut(output);
        Console.SetError(err);
        try
        {
            int exit = Program.Main(args);
            return (exit, output.ToString().ReplaceLineEndings("\n"), err.ToString().ReplaceLineEndings("\n"));
        }
        finally
        {
            Console.SetOut(savedOut);
            Console.SetError(savedError);
        }
    }

    private static (int Exit, string Err) RunCli(params string[] args)
    {
        (int exit, _, string err) = Cli(args);
        return (exit, err);
    }

    /// <summary>A directory of files that is deleted with the test.</summary>
    private sealed class Files : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "oneecma-cli-" + Guid.NewGuid().ToString("N"));

        public Files() => Directory.CreateDirectory(_dir);

        public string this[string name] => Path.Combine(_dir, name);

        public string Write(string name, string text)
        {
            string path = this[name];
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => Directory.Delete(_dir, true);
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
    public void RunErasesTypesAcrossTypeScriptAndJavaScriptImports()
    {
        using var files = new Files();
        files.Write("types.ts", "export interface User { name: string }\n");
        files.Write("lib.mts", "export const n: number = 'x' as any;\nexport const wrong: number = 'not a number';\n");
        files.Write("util/index.ts", "export function twice(s: string): string { return s + s; }\n");
        files.Write("plain.js", "export const js = 'js';\nexport { back } from './back.js';\n");
        files.Write("back.ts", "export const back: string = 'back';\n");
        files.Write("shim.js", "export const shim = 'shim';\n");
        files.Write("shim.d.ts", "export declare const shim: string;\n");
        string main = files.Write("main.ts",
            "import type { User } from './types';\nimport { n, wrong } from './lib.mjs';\nimport { twice } from './util';\n" +
            "import { js, back } from './plain.js';\nimport { shim } from './shim';\nconst u: User = { name: twice(n) };\n" +
            "console.log(u.name, wrong, js, back, shim);\n");
        const string expected = "xx not a number js back shim\n";
        Assert.Equal((0, expected, ""), Cli("run", main));
        Assert.Equal((0, expected, ""), Cli("run", "--module", "--mode", "friendly", main));

        string entry = files.Write("main.js", "import { back } from './back.ts';\nimport { twice } from './util/index.ts';\nconsole.log(twice(back));\n");
        Assert.Equal((0, "backback\n", ""), Cli("run", "--module", entry));
        string script = files.Write("script.js", $"import('{files["back.ts"].Replace('\\', '/')}').then(m => console.log(m.back));\n");
        Assert.Equal((0, "back\n", ""), Cli("run", script));

        (int exit, string o, string warned) = Cli("run", "--check", main);
        Assert.Equal((0, expected), (exit, o));
        Assert.Contains("warning[TS2322]", warned, StringComparison.Ordinal);
        Assert.Equal(2, Cli("run", "--types", "skip", main).Exit);
        Assert.Equal(2, Cli("check", "--check", main).Exit);
    }

    [Fact]
    public void CheckOptionNeedsSomethingItCanTypeCheck()
    {
        using var files = new Files();
        string script = files.Write("a.js", "console.log(1);\n");
        (int exit, string o, string err) = Cli("run", "--check", script);
        Assert.Equal((2, ""), (exit, o));
        Assert.Contains("--check type checks TypeScript", err, StringComparison.Ordinal);

        files.Write("lib.ts", "export const n: number = 'x';\n");
        string entry = files.Write("main.js", "import { n } from './lib.ts';\nconsole.log(n);\n");
        (int checkedExit, string output, string warned) = Cli("run", "--check", "--module", entry);
        Assert.Equal((0, "x\n"), (checkedExit, output));
        Assert.Contains("warning[TS2322]", warned, StringComparison.Ordinal);

        string broken = files.Write("broken.ts", "const = 1;\n");
        (int failed, string syntax) = RunCli("run", "--check", broken);
        Assert.Equal(1, failed);
        Assert.Contains("error[SyntaxError]", syntax, StringComparison.Ordinal);
        Assert.Equal(1, RunCli("run", "--check", files["absent.ts"]).Exit);
        Assert.Equal(1, RunCli("run", files["absent.ts"]).Exit);
    }

    [Fact]
    public void CheckReadsOneTypeScriptFileForSyntaxOnly()
    {
        using var files = new Files();
        string wrong = files.Write("wrong.ts", "import { x } from './absent';\nconst n: number = 'x';\n");
        Assert.Equal((0, "", ""), Cli("check", wrong));

        string broken = files.Write("broken.mts", "const n: number = 1;\nlet = ;\n");
        (int exit, string err) = RunCli("check", broken);
        Assert.Equal(1, exit);
        Assert.Contains("broken.mts:2:", err, StringComparison.Ordinal);
        Assert.DoesNotContain("--check", err, StringComparison.Ordinal);
        Assert.Contains("SyntaxError", Cli("check", "--format", "json", broken).Out, StringComparison.Ordinal);

        string colors = files.Write("colors.ts", "enum Color { Red }\n");
        (int refused, string why) = RunCli("check", colors);
        Assert.Equal(1, refused);
        Assert.Contains("run --check", why, StringComparison.Ordinal);
        Assert.Equal(2, RunCli("check", "--repair", colors).Exit);
        Assert.Equal(2, RunCli("check", "--source-map", "x.map", colors).Exit);
    }

    [Theory]
    [InlineData("enum Color { Red, Green }\nconsole.log(Color.Green);\n", "1\n")]
    [InlineData("console.log(4);\nexport = 4;\n", "4\n")]
    [InlineData("const n = <number>1;\nconsole.log(n);\n", "1\n")]
    [InlineData("namespace N { export const v: number = 2; }\nconsole.log(N.v);\n", "2\n")]
    [InlineData("class P { constructor(public readonly x: number) {} }\nconsole.log(new P(3).x);\n", "3\n")]
    public void SyntaxThatCannotBeErasedIsRefusedAndCheckRunsIt(string source, string expected)
    {
        using var files = new Files();
        string main = files.Write("main.ts", source);
        (int exit, string o, string err) = Cli("run", main);
        Assert.Equal((1, ""), (exit, o));
        Assert.StartsWith("error[SyntaxError]", err, StringComparison.Ordinal);
        Assert.Contains("main.ts:", err, StringComparison.Ordinal);
        Assert.EndsWith($"oneecma: `oneecma run --check {main}` can run it (type checking is a preview)\n", err, StringComparison.Ordinal);
        Assert.Equal((0, expected), (Cli("run", "--check", main).Exit, Cli("run", "--check", main).Out));
    }

    [Fact]
    public void ARefusedImportIsReportedAsItsOwnFile()
    {
        using var files = new Files();
        files.Write("colors.ts", "export enum Color { Red }\n");
        string main = files.Write("main.js", "console.log('start');\nimport { Color } from './colors.ts';\n");
        (int exit, string o, string err) = Cli("run", "--module", main);
        Assert.Equal((1, ""), (exit, o));
        Assert.Contains("colors.ts:1:", err, StringComparison.Ordinal);
        Assert.Contains($"run --check --module {main}", err, StringComparison.Ordinal);

        string caught = files.Write("later.ts", "import('./colors.ts').catch((e: Error) => console.log(e.name));\n");
        Assert.Equal((0, "SyntaxError\n", ""), Cli("run", caught));
    }

    [Fact]
    public void APlainImportOfATypeSaysToUseImportType()
    {
        using var files = new Files();
        files.Write("types.ts", "export interface User { name: string }\n");
        string main = files.Write("main.ts", "import { User } from './types';\nconst u: User = { name: 'a' };\nconsole.log(u.name);\n");
        (int exit, string err) = RunCli("run", main);
        Assert.Equal(1, exit);
        Assert.Contains("`import type`", err, StringComparison.Ordinal);
        Assert.Equal((0, "a\n", ""), Cli("run", "--check", main));
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("friendly")]
    public void ErrorsInAnErasedFileShowTheLinesAsWritten(string mode)
    {
        using var files = new Files();
        files.Write("lib.ts", "interface Order { lines?: string[] }\nexport function count(order: Order): number {\n  return (order as any).lines!.length;\n}\n");
        string main = files.Write("main.ts", "import { count } from './lib';\ncount({} as any);\n");
        (int exit, string err) = RunCli("run", "--mode", mode, main);
        Assert.Equal(1, exit);
        Assert.StartsWith("error[TypeError]: Cannot read properties of undefined (reading 'length')\n", err, StringComparison.Ordinal);
        Assert.Contains($"--> {files["lib.ts"]}:3:10", err, StringComparison.Ordinal);
        Assert.Contains("return (order as any).lines!.length;", err, StringComparison.Ordinal);
        Assert.Contains("<top-level> (" + main + ":2)", err, StringComparison.Ordinal);
    }

    // The command line hands the engine the erased program as a tree over the original text. If the engine refused such a tree it
    // would quietly run the erased text instead, and reports would show blanked lines.
    [Fact]
    public void TheEngineAcceptsErasedProgramsAsTreesOverTheOriginalText()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string corpus = Path.Combine(RepoPaths.Root, "tests", "OneEcma.TypeScript.Tests", "corpus");
        var sources = Directory.EnumerateFiles(corpus, "*.ts", SearchOption.AllDirectories).Select(File.ReadAllText).Append(TypeStripFixtureTests.OrderRouter);
        int erased = 0;
        foreach (string source in sources)
        {
            if (ScriptEngine.StripTypes(source, cancellationToken: ct).Code is not { } code || code == source)
            {
                continue;
            }

            var parsed = Syntax.JsParser.Parse(code, new Syntax.ParseOptions { Goal = Syntax.ParseGoal.Module }, ct);
            Assert.Empty(ScriptEngine.Check(parsed.Program, new Text.SourceText(source, "a.ts"), Syntax.ParseGoal.Module, ct));
            erased++;
        }

        Assert.True(erased > 10, $"only {erased} files had types to erase");
    }

    [Fact]
    public void TheCheckerKnowsTheConsoleTheCommandsDefineAndOnlyItsMethods()
    {
        using var files = new Files();
        string main = files.Write("main.ts", "console.log('a'); console.info('b'); print('c');\n");
        Assert.Equal((0, "a\nb\nc\n", ""), Cli("run", "--check", main));
        files.Write("main.ts", "console.table([]);\n");
        (int exit, _, string err) = Cli("run", "--check", main);
        Assert.Equal(1, exit);
        Assert.Contains("TS2339", err, StringComparison.Ordinal);
    }

    [Fact]
    public void TheImportCandidatesAreThoseOfTheTypeScriptPackage()
    {
        foreach (string path in (string[])["/a/x", "/a/x.js", "/a/x.mjs", "/a/x.cjs", "/a/x.ts", "/a/x.json"])
        {
            Assert.Equal(TypeScript.TypeScriptPaths.Candidates("/a/from.js", path), FileHost.Candidates(false, path));
            Assert.Equal(TypeScript.TypeScriptPaths.Candidates("/a/from.ts", path), FileHost.Candidates(true, path));
        }
    }

    // A process of its own, with the TypeScript assembly replaced by bytes that cannot be loaded: whatever touches it fails.
    [Fact]
    public async Task RunningWithoutTypeCheckingDoesNotLoadTheTypeScriptAssembly()
    {
        using var files = new Files();
        foreach (string name in (string[])["oneecma.dll", "oneecma.runtimeconfig.json", "oneecma.deps.json", "RecursiveAI.OneEcma.dll"])
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, name), files[name]);
        }

        files.Write("RecursiveAI.OneEcma.TypeScript.dll", "not an assembly");
        files.Write("lib.mjs", "export const a = 1;\n");
        files.Write("lib.ts", "export const b: number = 2;\n");
        string js = files.Write("a.js", "console.log(1);\n");
        string module = files.Write("m.js", "import { a } from './lib.mjs';\nimport { b } from './lib.ts';\nconsole.log(a + b);\n");
        string ts = files.Write("a.ts", "import { b } from './lib.js';\nconsole.log(b as number);\n");
        string thrown = files.Write("t.js", "let u; u.x;\n");

        async Task<(int Exit, string Out, string Err)> Child(string input, params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(files["oneecma.dll"]);
            foreach (string arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using var process = System.Diagnostics.Process.Start(start)!;
            CancellationToken ct = TestContext.Current.CancellationToken;
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            Task<string> o = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> e = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, (await o).ReplaceLineEndings("\n"), (await e).ReplaceLineEndings("\n"));
        }

        Assert.Equal((0, "1\n", ""), await Child("", "run", js));
        Assert.Equal((0, "3\n", ""), await Child("", "run", "--module", module));
        Assert.Equal((0, "2\n", ""), await Child("", "run", ts));
        Assert.Equal((0, "", ""), await Child("", "check", ts));
        Assert.Equal((0, "", ""), await Child("", "check", js));
        Assert.Equal((0, "2\n", ""), await Child("1 + 1\n", "repl"));
        var failed = await Child("", "run", thrown);
        Assert.Equal(1, failed.Exit);
        Assert.StartsWith("error[TypeError]", failed.Err, StringComparison.Ordinal);

        // The control: type checking does need the assembly.
        Assert.NotEqual(0, (await Child("", "run", "--check", ts)).Exit);
        Assert.NotEqual(0, (await Child("", "repl", "--ts")).Exit);
    }
}
