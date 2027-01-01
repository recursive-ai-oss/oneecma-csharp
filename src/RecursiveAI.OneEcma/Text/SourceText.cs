namespace RecursiveAI.OneEcma.Text;

/// <summary>
/// Source text with a name and a line map. Line terminators are the ECMAScript ones
/// (LF, CR, CR LF, U+2028, U+2029; ECMA-262 12.3), so lines and columns agree with what a
/// script's <c>Error.stack</c> reports. The line map is built on first use.
/// </summary>
public sealed class SourceText
{
    private int[]? _lineStarts;
    private string? _key;

    /// <summary>Creates a source text.</summary>
    /// <param name="text">The full text.</param>
    /// <param name="name">The name shown in reports, typically a file name.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public SourceText(string text, string name = "<anonymous>")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(name);
        Text = text;
        Name = name;
    }

    // Text that sits inside a larger document, and a module whose stack name is not its id.
    internal SourceText(string text, string name, int firstLine, int firstColumn, string? id)
        : this(text, name)
    {
        FirstLine = firstLine;
        FirstColumn = firstColumn;
        Id = id == name ? null : id;
    }

    /// <summary>The text.</summary>
    public string Text { get; }

    /// <summary>The name shown in reports.</summary>
    public string Name { get; }

    /// <summary>
    /// The number of the first line of the text: 1, unless the text is a part of a larger document (see
    /// <see cref="PreparedSource.Script(string, string, int, int, CancellationToken)"/>). Every line number this type takes or
    /// returns counts from here, so the last line is <c>FirstLine + LineCount - 1</c>.
    /// </summary>
    public int FirstLine { get; } = 1;

    /// <summary>The column of the first character of the text, 1 unless the text starts inside a line of its document. Later lines always start at column 1.</summary>
    public int FirstColumn { get; } = 1;

    /// <summary>The id of a module that stack traces call something else; null otherwise.</summary>
    internal string? Id { get; }

    internal int LastLine => FirstLine + LineCount - 1;

    /// <summary>How far the columns of <paramref name="line"/> lie to the right of where they are in <see cref="Text"/>.</summary>
    internal int ColumnShift(int line) => line == FirstLine ? FirstColumn - 1 : 0;

    /// <summary>
    /// What the record log calls this source: the name, followed for a placed or separately named source by what a replay needs to
    /// make it again. Parts of one document share a name and differ here.
    /// </summary>
    internal string Key => _key ??= Id is null && FirstLine == 1 && FirstColumn == 1
        ? Name
        : string.Create(System.Globalization.NumberFormatInfo.InvariantInfo, $"{Name}\0@{FirstLine}:{FirstColumn}{(Id is null ? string.Empty : "\0" + Id)}");

    /// <summary>The source <see cref="Key"/> stands for, with this text; null when the key is just a name.</summary>
    internal static SourceText? FromKey(string text, string key)
    {
        int mark = key.IndexOf("\0@", StringComparison.Ordinal);
        if (mark < 0)
        {
            return null;
        }

        ReadOnlySpan<char> rest = key.AsSpan(mark + 2);
        int end = rest.IndexOf('\0');
        ReadOnlySpan<char> place = end < 0 ? rest : rest[..end];
        int colon = place.IndexOf(':');
        var digits = System.Globalization.NumberFormatInfo.InvariantInfo;
        return colon > 0
            && int.TryParse(place[..colon], System.Globalization.NumberStyles.None, digits, out int line)
            && int.TryParse(place[(colon + 1)..], System.Globalization.NumberStyles.None, digits, out int column)
            ? new SourceText(text, key[..mark], line, column, end < 0 ? null : rest[(end + 1)..].ToString())
            : null;
    }

    /// <summary>The number of lines (at least 1).</summary>
    public int LineCount => LineStarts.Length;

    private int[] LineStarts => _lineStarts ??= ComputeLineStarts(Text);

    /// <summary>True for the four ECMAScript line terminator code units.</summary>
    public static bool IsLineTerminator(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>
    /// Converts an offset to a 1-based line and column, counted from <see cref="FirstLine"/> and <see cref="FirstColumn"/>. Offsets
    /// are clamped to the text.
    /// </summary>
    public LinePosition GetPosition(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        int[] starts = LineStarts;
        int lo = 0;
        int hi = starts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (starts[mid] <= offset)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return new LinePosition(lo + FirstLine, offset - starts[lo] + (lo == 0 ? FirstColumn : 1));
    }

    /// <summary>Offset of the first code unit of a line, numbered as <see cref="GetPosition"/> numbers it.</summary>
    public int GetLineStart(int line) => LineStarts[Index(line)];

    private int Index(int line) => Math.Clamp(line, FirstLine, LastLine) - FirstLine;

    /// <summary>The text of a line, numbered as <see cref="GetPosition"/> numbers it, without its terminator.</summary>
    public ReadOnlySpan<char> GetLineText(int line)
    {
        int[] starts = LineStarts;
        int index = Index(line);
        int start = starts[index];
        int end = index + 1 < starts.Length ? starts[index + 1] : Text.Length;
        while (end > start && IsLineTerminator(Text[end - 1]))
        {
            end--;
        }

        return Text.AsSpan(start, end - start);
    }

    private static readonly System.Buffers.SearchValues<char> LineEnds = System.Buffers.SearchValues.Create("\n\r\u2028\u2029");

    private static int[] ComputeLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        // Every source is scanned once for this, so it uses the vectorised search.
        for (int i = 0; ; i++)
        {
            int found = text.AsSpan(i).IndexOfAny(LineEnds);
            if (found < 0)
            {
                break;
            }

            i += found;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            starts.Add(i + 1);
        }

        return [.. starts];
    }
}
