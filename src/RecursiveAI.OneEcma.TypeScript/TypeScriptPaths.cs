namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// The file names an import path can mean in TypeScript, so that every <see cref="Checking.IModuleSources"/> resolves imports the same way:
/// <c>./x</c>, <c>./x.ts</c>, <c>./x.js</c> meaning <c>x.ts</c>, and a directory's index.
/// </summary>
public static class TypeScriptPaths
{
    /// <summary>Whether the path names a JavaScript file (<c>.js</c>, <c>.mjs</c>, <c>.cjs</c>). Such a module is run as it is and never type checked.</summary>
    public static bool IsJavaScript(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal) || path.EndsWith(".cjs", StringComparison.Ordinal);
    }

    /// <summary>Whether the path names a declaration file, which has types and nothing to run.</summary>
    public static bool IsDeclarationFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".d.ts", StringComparison.Ordinal) || path.EndsWith(".d.mts", StringComparison.Ordinal);
    }

    /// <summary>The path without its <c>.js</c> or <c>.mjs</c> ending; other paths come back as they are.</summary>
    public static string WithoutJavaScriptExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".js", StringComparison.Ordinal) ? path[..^3] : path.EndsWith(".mjs", StringComparison.Ordinal) ? path[..^4] : path;
    }

    /// <summary>
    /// The files to try, in order, for an import. From TypeScript, <c>./x.js</c> prefers the source <c>x.ts</c>, and a path without an ending
    /// may add one or name a directory with an index file. From JavaScript only the path as written is tried, then the TypeScript source
    /// behind a <c>.js</c> name that does not exist.
    /// </summary>
    /// <param name="fromPath">The importing module, or the empty string for an entry.</param>
    /// <param name="path">The import path already joined to the importer's directory.</param>
    public static IEnumerable<string> Candidates(string fromPath, string path)
    {
        ArgumentNullException.ThrowIfNull(fromPath);
        ArgumentNullException.ThrowIfNull(path);
        return IsJavaScript(fromPath) ? FromJavaScript(path) : FromTypeScript(path);
    }

    private static IEnumerable<string> FromJavaScript(string path)
    {
        yield return path;
        if (IsJavaScript(path))
        {
            yield return WithoutJavaScriptExtension(path) + (path.EndsWith(".mjs", StringComparison.Ordinal) ? ".mts" : ".ts");
        }
    }

    private static IEnumerable<string> FromTypeScript(string path)
    {
        if (path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal))
        {
            string stem = WithoutJavaScriptExtension(path);
            bool module = path.EndsWith(".mjs", StringComparison.Ordinal);
            yield return stem + (module ? ".mts" : ".ts");
            yield return stem + (module ? ".d.mts" : ".d.ts");
            yield return path;
            yield break;
        }

        yield return path;
        foreach (string ending in (string[])[".ts", ".mts", ".d.ts", "/index.ts", "/index.mts", ".js", ".mjs", "/index.js"])
        {
            yield return path + ending;
        }
    }
}
