using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

internal static class C
{
    private static readonly Lazy<TypeUniverse> Shared = new(() => new TypeUniverse(SampleExtension.Instance));

    public static TypeUniverse Universe => Shared.Value;

    public static ReplEnvironment Repl(ISymbolProvider? symbols = null, IModuleSources? host = null) => new(Universe, host, symbols);

    /// <summary>Checks <paramref name="src"/> as a cell and returns its result.</summary>
    public static CellResult Cell(string src, ReplEnvironment? repl = null) => (repl ?? Repl()).CheckCell(src, cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>Type of the top-level binding <paramref name="name"/> declared by the cell, printed.</summary>
    public static string TypeOf(string src, string name)
    {
        var r = Cell(src);
        Assert.True(r.Success, "unexpected errors:\n" + string.Join("\n", r.Diagnostics) + "\n" + src);
        // Printing resolves lazily-built members in the shared TypeStore, which is not thread-safe: enter the scope the checker holds (xUnit runs classes in parallel).
        using (Universe.EnterScope())
        {
            return r.Declarations.First(d => d.Name == name).Type.ToString();
        }
    }

    public static IReadOnlyList<TypeScriptDiagnostic> Errors(string src)
    {
        var r = Cell(src);
        return r.Diagnostics.Where(d => d.Severity == Severity.Error).ToList();
    }

    public static void Clean(string src)
    {
        var r = Cell(src);
        Assert.True(r.Success, "unexpected errors:\n" + string.Join("\n", r.Diagnostics) + "\nsource:\n" + src);
    }

    /// <summary>Asserts a single error with the given code on the given 1-based line.</summary>
    public static TypeScriptDiagnostic Fails(string src, string code, int line, string? messagePart = null)
    {
        var errs = Errors(src);
        var hit = errs.FirstOrDefault(e => e.Code == code && e.Line == line);
        Assert.True(hit is not null, $"expected {code} on line {line}; got:\n{string.Join("\n", errs)}\nsource:\n{src}");
        if (messagePart is not null)
        {
            Assert.Contains(messagePart, hit!.Message);
        }

        return hit!;
    }

    public static ProgramResult Program(Dictionary<string, string> files, params string[] entries) =>
        ProgramChecker.Check(Universe, new Checking.InMemoryModuleSources(files), entries.Length == 0 ? files.Keys : entries, cancellationToken: TestContext.Current.CancellationToken);
}
