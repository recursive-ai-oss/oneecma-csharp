using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Diagnostics;

/// <summary>How serious a diagnostic is.</summary>
public enum Severity
{
    /// <summary>The program is rejected or the run failed.</summary>
    Error,

    /// <summary>The program is accepted but something is likely a mistake.</summary>
    Warning,
}

/// <summary>A binding of a frame with a short preview of its value at the time of the failure.</summary>
/// <param name="Name">The binding name.</param>
/// <param name="Value">A short rendering of the value (an object shows its keys), at most 60 characters.</param>
public sealed record LocalInfo(string Name, string Value);

/// <summary>One step of where a failing value came from.</summary>
/// <param name="Span">The expression that produced the value, in the diagnostic's source.</param>
/// <param name="Description">What happened there, such as <c>`order` comes from here: { id, lineItems, total }</c>.</param>
public sealed record ProvenanceStep(Span Span, string Description);

/// <summary>A candidate the author may have meant, drawn from what the object or scope actually holds.</summary>
/// <param name="Name">The member or binding path, such as <c>order.lineItems</c>.</param>
/// <param name="Description">What it holds, such as <c>Array, 3 items</c>.</param>
public sealed record DidYouMean(string Name, string Description);

/// <summary>A labelled range of source. The primary label marks where the problem is; secondary labels give context.</summary>
/// <param name="Span">The labelled range.</param>
/// <param name="Message">Short text shown beside the underline; may be empty.</param>
/// <param name="IsPrimary">True for the one primary label (underlined with <c>^</c>); secondary labels use <c>-</c>.</param>
public sealed record Label(Span Span, string Message, bool IsPrimary = false);

/// <summary>A single replacement in the source text: the range <c>[Start, Start+Length)</c> becomes <see cref="Text"/>.</summary>
/// <param name="Start">Offset of the first replaced code unit.</param>
/// <param name="Length">Number of code units replaced; 0 for a pure insertion.</param>
/// <param name="Text">The replacement; empty for a pure deletion.</param>
public sealed record TextEdit(int Start, int Length, string Text);

/// <summary>A proposed change to the source that would remove the error.</summary>
/// <param name="Description">What the change does, in plain words.</param>
/// <param name="Edits">The edits, in source order, none overlapping.</param>
public sealed record SuggestedFix(string Description, IReadOnlyList<TextEdit> Edits);

/// <summary>What the recovering parser did to continue after an error; the raw material for repair candidates.</summary>
public enum RecoveryKind
{
    /// <summary>The parser behaved as if a token were present at the offset.</summary>
    InsertedToken,

    /// <summary>The parser skipped the tokens in the range.</summary>
    SkippedTokens,
}

/// <summary>One recovery step recorded next to the error that caused it.</summary>
/// <param name="Kind">Whether a token was assumed or tokens were dropped.</param>
/// <param name="Span">Where: an empty span at the insertion point, or the skipped range.</param>
/// <param name="Text">For an insertion, the token text that was assumed (such as <c>)</c>); empty for a skip.</param>
public sealed record RecoveryAction(RecoveryKind Kind, Span Span, string Text);

/// <summary>A place in some source, as line and column (both 1-based, columns in UTF-16 code units) with the half-open end.</summary>
/// <param name="Source">The file name or URL.</param>
/// <param name="Line">First line, 1-based.</param>
/// <param name="Column">First column, 1-based.</param>
/// <param name="EndLine">Line of the (exclusive) end.</param>
/// <param name="EndColumn">Column of the (exclusive) end.</param>
/// <param name="Name">The identifier the source map names at this place, or null.</param>
public sealed record MappedLocation(string Source, int Line, int Column, int EndLine, int EndColumn, string? Name = null);

/// <summary>How a diagnostic was moved from generated code to its original source by a source map.</summary>
/// <param name="Generated">The primary span in the generated code.</param>
/// <param name="GeneratedSpan">The same span as offsets into the generated source.</param>
/// <param name="Original">The primary span in the original source.</param>
/// <param name="SpansAreOriginal">True when the diagnostic's spans and <see cref="Diagnostic.Source"/> are the original source (its text was available); false when only the location is known and the spans still refer to the generated source.</param>
public sealed record SourceMapping(MappedLocation Generated, Span GeneratedSpan, MappedLocation Original, bool SpansAreOriginal);

/// <summary>
/// A report about one problem. The shape is the stable core of every report the engine produces: syntax
/// and early errors fill it now, and runtime reports add stack frames, locals and provenance as
/// further members later without changing what is here.
/// </summary>
public sealed class Diagnostic
{
    /// <summary>Creates a diagnostic.</summary>
    /// <param name="kind">The JavaScript error constructor name shown in <c>error[Kind]</c>, such as <c>SyntaxError</c>.</param>
    /// <param name="code">A stable machine-readable id such as <c>unexpected-token</c>.</param>
    /// <param name="headline">The message, word for word what V8 puts in <c>err.message</c>.</param>
    /// <param name="source">The source the spans refer to.</param>
    /// <param name="primary">The primary span.</param>
    /// <param name="severity">The severity.</param>
    public Diagnostic(string kind, string code, string headline, SourceText source, Span primary, Severity severity = Severity.Error)
    {
        Kind = kind;
        Code = code;
        Headline = headline;
        Source = source;
        PrimarySpan = primary;
        ParseOffset = primary.Start;
        Severity = severity;
    }

    /// <summary>The error constructor name, such as <c>SyntaxError</c>.</summary>
    public string Kind { get; }

    /// <summary>A stable machine-readable id such as <c>unexpected-token</c>; never reworded once published.</summary>
    public string Code { get; }

    /// <summary>The headline: what V8 puts in <c>err.message</c> for the same mistake.</summary>
    public string Headline { get; }

    /// <summary>The severity.</summary>
    public Severity Severity { get; }

    /// <summary>The source every span in this diagnostic refers to.</summary>
    public SourceText Source { get; }

    /// <summary>
    /// The primary span: where the problem is. The location line of a report (<c>--&gt; file:line:col</c>) is the start of this span.
    /// </summary>
    public Span PrimarySpan { get; private set; }

    /// <summary>
    /// What the primary underline says; may be empty. Supplied by the parser or a later hint pass.
    /// </summary>
    public string PrimaryLabel { get; set; } = "";

    /// <summary>Secondary labelled spans, in no particular order; the renderer sorts them.</summary>
    public List<Label> SecondaryLabels { get; } = [];

    /// <summary>Plain <c>= note:</c> lines.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Plain <c>= help:</c> lines.</summary>
    public List<string> Help { get; } = [];

    /// <summary>Proposed source changes; none is applied automatically by the parser.</summary>
    public List<SuggestedFix> Fixes { get; } = [];

    /// <summary>Where the failing value came from, nearest step first; filled by an explained runtime report, empty otherwise.</summary>
    public List<ProvenanceStep> Provenance { get; } = [];

    /// <summary>Candidates for what was meant, best first; filled by an explained runtime report, empty otherwise.</summary>
    public List<DidYouMean> Suggestions { get; } = [];

    /// <summary>What the parser assumed or skipped to continue after this error.</summary>
    public List<RecoveryAction> Recovery { get; } = [];

    /// <summary>
    /// Set when a source map was applied: where the primary span is in the generated code and in the original source.
    /// Null when no mapping was applied. See <see cref="SourceMaps.SourceMapReports"/>.
    /// </summary>
    public SourceMapping? Mapping { get; internal set; }

    /// <summary>Script frames at the failure, innermost first; empty for syntax errors.</summary>
    public IReadOnlyList<StackFrameInfo> Stack
    {
        get => _stack;
        // A report outlives the run, and a replay may have made it: its frames name no realm (StackFrameInfo.Realm).
        internal set => _stack = value.Any(static f => f.Origin is not null) ? [.. value.Select(static f => f with { Origin = null })] : value;
    }

    private IReadOnlyList<StackFrameInfo> _stack = [];

    /// <summary>Where the parser noticed the problem; a hint may later move <see cref="PrimarySpan"/> to the construct that is actually wrong, this stays.</summary>
    internal int ParseOffset { get; }

    /// <summary>The 1-based line and column where the primary span starts.</summary>
    public LinePosition Position => Source.GetPosition(PrimarySpan.Start);

    /// <summary>Moves the primary span; used when a hint finds the construct that is actually wrong.</summary>
    internal void MovePrimary(Span span) => PrimarySpan = span;

    /// <summary>Adds a secondary label and returns this diagnostic.</summary>
    public Diagnostic WithLabel(Span span, string message)
    {
        SecondaryLabels.Add(new Label(span, message));
        return this;
    }

    /// <summary>Renders this diagnostic as plain text.</summary>
    public override string ToString() => DiagnosticRenderer.Render(this);
}
