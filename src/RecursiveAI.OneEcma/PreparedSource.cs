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
/// An instance holds the source text and its syntax tree without the bodies of its functions, and from the second evaluation of it on also
/// bytecode, which the evaluations that follow share instead of compiling their own. The first evaluation leaves nothing behind. Only what
/// running never writes to is shared: objects, caches, template objects, constant arrays and compiled code belong to each evaluation, so
/// engines and realms that run one instance see nothing of one another and are not kept alive by it. An instance grows with the set of
/// functions ever called, until <see cref="ReleaseReparsedBodies"/> lets go of what was added. Nothing else refers to it: it is released
/// when the host and the engines that ran it drop it. Bytecode is not billed to any engine.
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
        if (Parsed is not null)
        {
            Parsed.Shared = new SharedCode();
        }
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

    /// <summary>
    /// Lets go of the shared bytecode and of the function bodies kept from parsing them again, in every prepared source of the process that
    /// is still alive: also those the host no longer holds but whose functions some engine does. A host that is short of memory, or has left
    /// the screen, calls it; the memory comes back with the next full garbage collection, which this does not start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing script or a host can observe changes: values, errors, stack traces, fuel and memory bills, limits and record logs are
    /// those of a run without the call. Later evaluations parse and compile again, so what the call costs is that work: its time, which
    /// counts towards a time limit, and some stack, so on a nearly full stack that cannot be extended a call can fail with a RangeError a
    /// little earlier. Functions that engines already hold keep the bytecode they use.
    /// </para>
    /// <para>
    /// Safe from any thread at any time, while engines run and sources are prepared. It takes no lock and waits for nothing, calls no
    /// host code, allocates nothing and does not throw, so it may be called under a host's lock or when memory is exhausted. What is
    /// being made at that moment may be kept.
    /// </para>
    /// </remarks>
    public static void ReleaseReparsedBodies() => Releasables.ReleaseAll();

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
