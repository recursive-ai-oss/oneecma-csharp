namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>
/// A range in a .ts file. <see cref="Line"/> and <see cref="Column"/> are 1-based and describe the start; the end
/// position is computed on demand with <see cref="SourceFile.EndOf"/> so spans stay 16 bytes.
/// </summary>
public readonly record struct SourceSpan(int Start, int End, int Line, int Column)
{
    public int Length => End - Start;

    public override string ToString() => $"{Line}:{Column}";
}

public enum Severity { Error, Warning }

/// <summary>A compile-time problem. Codes: TS1xxx syntax errors, TS9xxx out-of-scope constructs.</summary>
public sealed record Diagnostic(string Code, string Message, SourceSpan Span, Severity Severity = Severity.Error)
{
    public int Line => Span.Line;

    public int Column => Span.Column;

    public override string ToString() => $"{Span.Line}:{Span.Column}: {Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
}

/// <summary>Source text plus a line table for offset/line/column mapping.</summary>
public sealed class SourceFile
{
    private readonly List<int> _lineStarts = [0];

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

    public string Path { get; }

    public string Text { get; }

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

    public (int Line, int Column) EndOf(SourceSpan span) => PositionOf(span.End);

    public string Slice(SourceSpan span) => Text.Substring(span.Start, span.Length);
}
