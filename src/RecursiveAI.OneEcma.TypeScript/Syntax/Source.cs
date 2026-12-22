namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>
/// A range in a .ts file. <see cref="Line"/> and <see cref="Column"/> are 1-based and describe the start; the end
/// position is computed on demand with <see cref="SourceFile.EndOf"/> so spans stay 16 bytes.
/// </summary>
public readonly record struct SourceSpan(int Start, int End, int Line, int Column)
{
    /// <summary>Number of UTF-16 units.</summary>
    public int Length => End - Start;

    /// <summary><c>line:column</c>.</summary>
    public override string ToString() => $"{Line}:{Column}";
}

/// <summary>How serious a diagnostic is.</summary>
public enum Severity
{
    /// <summary>The code must not run.</summary>
    Error,

    /// <summary>Worth knowing; the code can run.</summary>
    Warning,
}

/// <summary>A compile-time problem. Codes: TS1xxx syntax errors, TS9xxx out-of-scope constructs.</summary>
public sealed record Diagnostic(string Code, string Message, SourceSpan Span, Severity Severity = Severity.Error)
{
    /// <summary>1-based line.</summary>
    public int Line => Span.Line;

    /// <summary>1-based column in UTF-16 units.</summary>
    public int Column => Span.Column;

    /// <summary>Position, severity, code and message on one line.</summary>
    public override string ToString() => $"{Span.Line}:{Span.Column}: {Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
}

/// <summary>Source text plus a line table for offset/line/column mapping.</summary>
public sealed class SourceFile
{
    private readonly List<int> _lineStarts = [0];

    /// <summary>Wraps the text of the file at <paramref name="path"/>.</summary>
    public SourceFile(string path, string text)
    {
        Path = path;
        Text = text;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n' || c == '\u2028' || c == '\u2029')
            {
                _lineStarts.Add(i + 1);
            }
            else if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                _lineStarts.Add(i + 1);
            }
        }
    }

    /// <summary>The path diagnostics report.</summary>
    public string Path { get; }

    /// <summary>The whole source.</summary>
    public string Text { get; }

    /// <summary>Number of lines.</summary>
    public int LineCount => _lineStarts.Count;

    /// <summary>1-based line and column of an offset.</summary>
    public (int Line, int Column) PositionOf(int offset)
    {
        int idx = _lineStarts.BinarySearch(offset);
        if (idx < 0)
        {
            idx = ~idx - 1;
        }

        return (idx + 1, offset - _lineStarts[idx] + 1);
    }

    /// <summary>Line and column just past <paramref name="span"/>.</summary>
    public (int Line, int Column) EndOf(SourceSpan span) => PositionOf(span.End);

    /// <summary>The text of <paramref name="span"/>.</summary>
    public string Slice(SourceSpan span) => Text.Substring(span.Start, span.Length);
}
