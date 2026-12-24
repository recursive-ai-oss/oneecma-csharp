using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.TypeScript;
using RecursiveAI.OneEcma.TypeScript.Checking;
using TsParser = RecursiveAI.OneEcma.TypeScript.Syntax.Parser;

namespace RecursiveAI.OneEcma.Cli;

/// <summary>
/// Type checking, for <c>run --check</c> and <c>repl --ts</c>. Every use of the TypeScript assembly is in this file, behind methods whose
/// signatures do not name its types, so that the runtime loads it only when one of them is called.
/// </summary>
internal static class TypeScriptCli
{
    /// <summary>
    /// Type checks a program and runs it; type errors are reported and do not stop it. False when the source did not parse, after
    /// its report was written. What the program throws comes out as it is.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Run(string fullPath, ExecutionMode mode, RenderOptions render, Action<ScriptEngine> setUp)
    {
        TypeScriptRunner runner = NewRunner(mode, render);
        setUp(runner.Engine);
        try
        {
            runner.RunModule(fullPath);
            return true;
        }
        catch (TypeScriptException e)
        {
            Console.Error.Write(DiagnosticRenderer.RenderAll(e.Diagnostics, render));
            return false;
        }
    }

    /// <summary>A read-eval-print language that takes TypeScript; each entry is a script of one runner, so declarations carry over.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static (ScriptEngine Engine, IReplLanguage Language) NewRepl(ExecutionMode mode, RenderOptions render)
    {
        TypeScriptRunner runner = NewRunner(mode, render);
        return (runner.Engine, new ReplLanguage(runner));
    }

    private static TypeScriptRunner NewRunner(ExecutionMode mode, RenderOptions render) => new(new TypeScriptRunnerOptions
    {
        Modules = new FileModules(),
        Extension = new CliGlobals(),
        ConfigureEngine = o =>
        {
            o.Host = new CheckedFileHost();
            o.Mode = mode;
        },
        OnDiagnostics = d => Console.Error.Write(DiagnosticRenderer.RenderAll(d, render)),
    });

    private sealed class ReplLanguage(TypeScriptRunner runner) : IReplLanguage
    {
        public bool IsIncomplete(string source)
        {
            var errors = TsParser.Parse("repl.ts", source).Diagnostics;
            int end = source.TrimEnd().Length;
            return errors.Count > 0 && errors.All(d => d.Span.Start >= end || d.Message.StartsWith("Unterminated template", StringComparison.Ordinal));
        }

        public JsValue Evaluate(string source, string name) => runner.RunScript(source, name + ".ts").Value;

        public bool TryReport(Exception error, TextWriter output, RenderOptions render)
        {
            if (error is not TypeScriptException e)
            {
                return false;
            }

            output.Write(DiagnosticRenderer.RenderAll(e.Diagnostics, render));
            return true;
        }
    }

    /// <summary>What the command line adds to the global object, as declarations.</summary>
    private sealed class CliGlobals : TypeScriptExtension
    {
        // the console declared here has the methods the commands define and no others, so that a call to a missing one is found
        public override string GlobalDeclarations => """
            declare function print(...values: unknown[]): void;
            interface Console {
              log(...values: unknown[]): void; error(...values: unknown[]): void; warn(...values: unknown[]): void;
              info(...values: unknown[]): void; debug(...values: unknown[]): void;
            }
            declare var console: Console;
            """;
    }

    /// <summary>Loads what the runner leaves to its host (imports with attributes) the way every other module is loaded.</summary>
    private sealed class CheckedFileHost : TypeScriptModuleHost
    {
        private readonly FileHost _files = new();

        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) =>
            _files.ResolveModule(specifier, referrerId, attributes);
    }

    /// <summary>Modules are files, resolved relative to the importing file.</summary>
    private sealed class FileModules : IModuleSources
    {
        public bool TryGetSource(string path, out string text)
        {
            text = File.Exists(path) ? File.ReadAllText(path) : "";
            return File.Exists(path);
        }

        public bool TryResolve(string fromPath, string specifier, out string resolvedPath)
        {
            string baseDir = Path.IsPathRooted(fromPath) ? Path.GetDirectoryName(fromPath)! : Directory.GetCurrentDirectory();
            string full = Path.GetFullPath(specifier, baseDir);
            foreach (string candidate in TypeScriptPaths.Candidates(fromPath, full))
            {
                if (File.Exists(candidate))
                {
                    resolvedPath = Path.GetFullPath(candidate);
                    return true;
                }
            }

            resolvedPath = "";
            return false;
        }
    }
}
