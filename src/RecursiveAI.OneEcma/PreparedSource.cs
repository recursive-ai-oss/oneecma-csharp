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
/// An instance that has been run once holds no more than the source text: most sources are run once, and a kept tree would be memory held
/// for nothing. The first run takes the tree made by preparing, and its functions parse their bodies at their first call as in any script.
/// The second run parses the source again, once, and that tree (without the bodies of its functions) is kept for every run that follows.
/// From then on a body parsed at a first call is kept for the engines that follow, so an instance grows with the set of functions called
/// (never beyond a full tree) until <see cref="ReleaseReparsedBodies"/> lets go of those bodies. Nothing else refers to an instance: it is
/// released when the host and the engines that ran it drop it.
/// </para>
/// <para>Instances are thread-safe.</para>
/// </remarks>
public sealed class PreparedSource
{
    // The tree made by preparing, until the first run takes it; then the tree made by the second run, which all later runs share.
    private ParseResult? _first;
    private ParseResult? _shared;

    private PreparedSource(string source, string name, ParseGoal goal, CancellationToken cancellationToken)
    {
        ParseResult result = JsParser.Parse(source, Options(name, goal, keepBodies: false), cancellationToken);
        Source = result.Source;
        IsModule = goal == ParseGoal.Module;
        Diagnostics = result.Diagnostics;
        HasErrors = result.HasErrors;

        // With errors, every engine parses the text itself, so that each gets a report of its own to add to.
        _first = HasErrors ? null : result;
    }

    // Bodies are left out however small the source is: the bodies that are never called then hold nothing.
    private static ParseOptions Options(string name, ParseGoal goal, bool keepBodies)
        => new() { Goal = goal, FileName = name, LazyBodies = true, KeepReparsedBodies = keepBodies, LazySourceMinLength = 0 };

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
    /// Lets go of the function bodies that were parsed again at a first call, in every prepared source of the process that is still
    /// alive: also those the host no longer holds but whose functions some engine does. A host that is short of memory, or has left the
    /// screen, calls it; the memory comes back with the next full garbage collection, which this does not start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing script or a host can observe changes: values, errors, stack traces, fuel and memory bills, limits and record logs are
    /// those of a run without the call. A function called for the first time afterwards parses its body again and keeps it, so what the
    /// call costs is that parsing, once for each function that another engine calls later: its time, which counts towards a time limit,
    /// and some stack, so on a nearly full stack that cannot be extended the call can fail with a RangeError a little earlier. Functions
    /// already compiled are not touched.
    /// </para>
    /// <para>
    /// Safe from any thread at any time, while engines run and sources are prepared. It takes no lock and waits for nothing, calls no
    /// host code, allocates nothing and does not throw, so it may be called under a host's lock or when memory is exhausted. A body
    /// that is being parsed at that moment may be kept. A call soon after another does next to nothing.
    /// </para>
    /// </remarks>
    public static void ReleaseReparsedBodies() => LazyBodies.ReleaseReparsed();

    /// <summary>The text and the name it was prepared with.</summary>
    public SourceText Source { get; }

    /// <summary>True for a module, false for a classic script.</summary>
    public bool IsModule { get; }

    /// <summary>The syntax and early errors found; empty when the source is valid.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>True when running the source fails with a <c>SyntaxError</c>.</summary>
    public bool HasErrors { get; }

    /// <summary>
    /// The tree for one run: the one made by preparing for the first, then one shared by every later run and never changed. Null when
    /// there are errors, or when the stack is too nearly full to parse again; the engine then parses the text itself.
    /// </summary>
    internal ParseResult? TakeParse(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _first, null) is { } first)
        {
            return first;
        }

        if (Volatile.Read(ref _shared) is { } shared)
        {
            return shared;
        }

        if (HasErrors)
        {
            return null;
        }

        ParseResult result = JsParser.Parse(Source, Options(Source.Name, IsModule ? ParseGoal.Module : ParseGoal.Script, keepBodies: true), cancellationToken);
        return result.HasErrors ? null : Interlocked.CompareExchange(ref _shared, result, null) ?? result;
    }
}
