using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Cli;

/// <summary>
/// The command-line host: modules are files, resolved relative to the importing module. A TypeScript module has its types erased as it
/// loads. Nothing here may touch the TypeScript assembly: running a program without type checking must not load it.
/// </summary>
internal sealed class FileHost : DefaultHost
{
    private readonly Dictionary<string, IReadOnlyList<Diagnostic>> _refused = new(StringComparer.Ordinal);

    /// <summary>True once a TypeScript module has been loaded by erasing its types.</summary>
    internal bool ErasedTypes { get; private set; }

    internal static bool IsTypeScript(string path) =>
        path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mts", StringComparison.OrdinalIgnoreCase);

    public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) =>
        Find(specifier, referrerId, attributes) is { } path ? new HostModule(path, File.ReadAllText(path)) : null;

    public override void HostLoadImportedModule(ModuleLoadRequest request)
    {
        if (request.Attributes.Count == 0 && Find(request.Specifier, request.ReferrerId, request.Attributes) is { } path && IsTypeScript(path))
        {
            LoadTypeScript(request, path);
            return;
        }

        base.HostLoadImportedModule(request);
    }

    /// <summary>The eraser's reports, when the error message is the one a module load failed with because its file could not be erased.</summary>
    internal IReadOnlyList<Diagnostic>? Refusal(string message) =>
        _refused.FirstOrDefault(r => message.Contains(r.Key, StringComparison.Ordinal)).Value;

    private void LoadTypeScript(ModuleLoadRequest request, string path)
    {
        string source = File.ReadAllText(path);
        TypeStripResult erased = ScriptEngine.StripTypes(source, new TypeStripOptions { FileName = path });
        if (erased.Code is not { } code)
        {
            Diagnostic first = erased.Diagnostics[0];
            string message = $"{path}:{first.Position.Line}:{first.Position.Column}: {first.Headline}";
            _refused[message] = erased.Diagnostics;
            request.Fail("SyntaxError", message);
            return;
        }

        ErasedTypes = true;
        request.Complete(Erased(path, source, code));
    }

    // Reports should show the lines the author wrote, not the blanked ones. Every position is the same in both, so the program parsed
    // from the erased text is handed over as a tree whose text is the original. Should the engine refuse that tree, the erased text runs.
    private static HostModule Erased(string path, string source, string code)
    {
        if (code != source)
        {
            var original = new SourceText(source, path);
            ParseResult parsed = JsParser.Parse(code, new ParseOptions { Goal = ParseGoal.Module, FileName = path });
            if (ScriptEngine.Check(parsed.Program, original, ParseGoal.Module).Count == 0)
            {
                return new HostModule(path, parsed.Program, original);
            }
        }

        return new HostModule(path, code);
    }

    private static string? Find(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
    {
        string baseDir = referrerId is not null && Path.IsPathRooted(referrerId) ? Path.GetDirectoryName(referrerId)! : Directory.GetCurrentDirectory();
        string full = Path.GetFullPath(specifier, baseDir);
        if (attributes.Count > 0)
        {
            return File.Exists(full) ? full : null;
        }

        string? path = Candidates(referrerId is not null && IsTypeScript(referrerId), full).FirstOrDefault(File.Exists);
        if (path is null)
        {
            return null;
        }

        // One spelling per file, so it is one module: a directory's index was found with a forward slash.
        path = Path.GetFullPath(path);
        if (!(path.EndsWith(".d.ts", StringComparison.Ordinal) || path.EndsWith(".d.mts", StringComparison.Ordinal)))
        {
            return path;
        }

        // A declaration file only describes the JavaScript beside it.
        string script = path[..path.LastIndexOf(".d.", StringComparison.Ordinal)] + (path.EndsWith(".d.mts", StringComparison.Ordinal) ? ".mjs" : ".js");
        return File.Exists(script) ? script : null;
    }

    /// <summary>
    /// The files to try for an import: the same order as <c>TypeScriptPaths.Candidates</c>, repeated here because that class is in the
    /// TypeScript assembly. A test holds the two together.
    /// </summary>
    internal static IEnumerable<string> Candidates(bool fromTypeScript, string path)
    {
        bool mjs = path.EndsWith(".mjs", StringComparison.Ordinal);
        bool js = path.EndsWith(".js", StringComparison.Ordinal);
        string stem = mjs ? path[..^4] : js ? path[..^3] : path;
        if (!fromTypeScript)
        {
            yield return path;
            if (js || mjs || path.EndsWith(".cjs", StringComparison.Ordinal))
            {
                yield return stem + (mjs ? ".mts" : ".ts");
            }
        }
        else if (js || mjs)
        {
            yield return stem + (mjs ? ".mts" : ".ts");
            yield return stem + (mjs ? ".d.mts" : ".d.ts");
            yield return path;
        }
        else
        {
            yield return path;
            foreach (string ending in (string[])[".ts", ".mts", ".d.ts", "/index.ts", "/index.mts", ".js", ".mjs", "/index.js"])
            {
                yield return path + ending;
            }
        }
    }
}
