using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A script or module parsed once, to be run by any number of engines: on any thread, at the same time or later. Preparing needs no engine,
/// so a host can do it while a file downloads or while other scripts run, and keep the result for the next engine that needs the same file.
/// </summary>
/// <remarks>
/// <para>
/// Running a prepared source is the same as running its text: the same values, errors, reports, stack traces, limits, fuel and memory bills
/// and record log. A source with a syntax error can be prepared; <see cref="Diagnostics"/> lists the errors, and an engine that runs it throws
/// exactly what it would throw for the text, when it would.
/// </para>
/// <para>
/// An instance holds the source text and its syntax tree without the bodies of its functions. A body is parsed again when some engine first
/// calls the function, and kept for the engines that follow, so an instance grows with the set of functions ever called (never beyond a
/// full tree). Nothing else refers to it: it is released when the host and the engines that ran it drop it.
/// </para>
/// <para>Instances are thread-safe.</para>
/// </remarks>
public sealed class PreparedSource
{
    private PreparedSource(string source, string name, ParseGoal goal, CancellationToken cancellationToken)
    {
        // Bodies are left out however small the source is: parsing one again is paid once here, not once per engine, and the bodies
        // that are never called hold nothing.
        ParseResult result = JsParser.Parse(source, new ParseOptions { Goal = goal, FileName = name, LazyBodies = true, KeepReparsedBodies = true, LazySourceMinLength = 0 }, cancellationToken);
        Source = result.Source;
        IsModule = goal == ParseGoal.Module;
        Diagnostics = result.Diagnostics;
        HasErrors = result.HasErrors;

        // With errors, every engine parses the text itself, so that each gets a report of its own to add to.
        Parsed = HasErrors ? null : result;
    }

    /// <summary>Parses a classic script, as <see cref="ScriptEngine.Evaluate(string, string, CancellationToken)"/> would.</summary>
    /// <param name="source">The script text.</param>
    /// <param name="fileName">The name reports and <c>err.stack</c> use for the script.</param>
    /// <param name="cancellationToken">Cancels the parse.</param>
    /// <returns>The prepared script. Syntax errors are not thrown here; see <see cref="Diagnostics"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static PreparedSource Script(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        return new PreparedSource(source, fileName, ParseGoal.Script, cancellationToken);
    }

    /// <summary>Parses a module. A host hands it to an engine with <see cref="HostModule(PreparedSource)"/>.</summary>
    /// <param name="source">The module text.</param>
    /// <param name="id">The module's resolved identity (see <see cref="HostModule.Id"/>), which is also its file name in reports.</param>
    /// <param name="cancellationToken">Cancels the parse.</param>
    /// <returns>The prepared module. Syntax errors are not thrown here; see <see cref="Diagnostics"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static PreparedSource Module(string source, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(id);
        return new PreparedSource(source, id, ParseGoal.Module, cancellationToken);
    }

    /// <summary>The text and the name it was prepared with.</summary>
    public SourceText Source { get; }

    /// <summary>True for a module, false for a classic script.</summary>
    public bool IsModule { get; }

    /// <summary>The syntax and early errors found; empty when the source is valid.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>True when running the source fails with a <c>SyntaxError</c>.</summary>
    public bool HasErrors { get; }

    /// <summary>The parse, shared by every engine and never changed; null when there are errors.</summary>
    internal ParseResult? Parsed { get; }
}
