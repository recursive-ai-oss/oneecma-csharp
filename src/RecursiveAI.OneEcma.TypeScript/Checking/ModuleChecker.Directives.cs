using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>The comment directives <c>@ts-ignore</c>, <c>@ts-expect-error</c> and <c>@ts-nocheck</c>. They silence type errors, never parse errors. An
/// <c>@ts-expect-error</c> with nothing to silence is not reported: the checker does not find every error the compiler does.</summary>
internal sealed partial class ModuleChecker
{
    /// <summary>Lines that an <c>ignore</c> or <c>expect-error</c> directive covers.</summary>
    private HashSet<int>? _silenced;

    private bool _noCheck;

    private bool _directivesRead;

    private bool IsSilenced(SourceSpan span)
    {
        ReadDirectives();
        return _noCheck || _silenced?.Contains(span.Line) == true;
    }

    private void ReadDirectives()
    {
        if (_directivesRead)
        {
            return;
        }

        _directivesRead = true;
        string text = File.File.Text;
        if (!text.Contains("@ts-", StringComparison.Ordinal))
        {
            return;
        }

        int firstStatement = File.Statements.Count > 0 ? File.Statements[0].Span.Start : text.Length;
        bool silence = false;
        int line = 1;
        for (int start = 0; start < text.Length; line++)
        {
            int end = start;
            while (end < text.Length && text[end] is not ('\n' or '\r' or '\u2028' or '\u2029'))
            {
                end++;
            }

            var content = text.AsSpan(start, end - start).Trim();
            bool comment = content.StartsWith("//") || content.StartsWith("/*") || content.StartsWith("*") || content.StartsWith("{/*");
            if (silence && !comment && content.Length > 0)
            {
                (_silenced ??= []).Add(line);
                silence = false;
            }

            int at = DirectiveComment(content);
            if (at >= 0)
            {
                var directive = content[at..];
                if (directive.StartsWith("@ts-nocheck") && start < firstStatement)
                {
                    _noCheck = true;
                }
                else if (directive.StartsWith("@ts-ignore") || directive.StartsWith("@ts-expect-error"))
                {
                    silence = true;
                }
            }

            start = end + (end + 1 < text.Length && text[end] == '\r' && text[end + 1] == '\n' ? 2 : 1);
        }
    }

    /// <summary>Offset of the <c>@</c> of a directive that opens a comment on this line, or -1.</summary>
    private static int DirectiveComment(ReadOnlySpan<char> line)
    {
        for (int at = line.IndexOf("@ts-"); at >= 2;)
        {
            var before = line[..at].TrimEnd();
            if (before.TrimEnd('/').Length < before.Length - 1 || before.EndsWith("/*") || before.EndsWith("/**") || (before.Length == 1 && before[0] == '*'))
            {
                return at;
            }

            break;
        }

        return -1;
    }
}
