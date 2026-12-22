using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.TypeScript;
using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.Cli;

/// <summary>What the commands need to run and check TypeScript files.</summary>
internal static class TypeScriptCli
{
    internal static bool IsTypeScript(string path) =>
        path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mts", StringComparison.OrdinalIgnoreCase);

    internal static TypeScriptRunner NewRunner(ExecutionMode mode, TypeCheckMode types, RenderOptions render) => new(new TypeScriptRunnerOptions
    {
        TypeCheck = types,
        Modules = new FileModules(),
        Extension = new CliGlobals(),
        ConfigureEngine = o =>
        {
            o.Host = new FileHost();
            o.Mode = mode;
        },
        OnDiagnostics = d => Console.Error.Write(DiagnosticRenderer.RenderAll(d, render)),
    });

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

    /// <summary>Modules are files, resolved relative to the importing file.</summary>
    private sealed class FileModules : IModuleHost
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
