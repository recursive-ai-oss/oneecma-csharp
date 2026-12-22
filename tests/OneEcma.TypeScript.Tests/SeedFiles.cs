using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>The complete .ts files of the test corpus, and the lexer's own account of their literals and comments.</summary>
internal static class SeedFiles
{
    public static string[] Names =>
        [.. Directory.EnumerateFiles(T.CorpusPath(), "*.ts", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(T.CorpusPath(), f)).Order(StringComparer.Ordinal)];

    public static string Read(string name) => File.ReadAllText(T.CorpusPath(name));
}

internal static class LexerRegions
{
    /// <summary>A region for each character, or null when the file has errors.</summary>
    public static TextRegion[]? Of(string source)
    {
        var file = Parser.Parse("seed.ts", source);
        if (file.HasErrors)
        {
            return null;
        }

        // only the parser knows which '/' starts a regular expression
        var expressions = new HashSet<int>();
        var pending = new Stack<Node>([file]);
        while (pending.TryPop(out var node))
        {
            if (node is LiteralExpression { Kind: LiteralKind.Regex })
            {
                expressions.Add(node.Span.Start);
            }

            SyntaxWalk.ForEachChild(node, pending.Push);
        }

        var regions = new TextRegion[source.Length];
        var lexer = new Lexer(source, []);
        var braces = new Stack<bool>(); // true for a template substitution
        int end = 0;
        while (true)
        {
            var token = lexer.Scan();
            if ((token.IsPunct("/") || token.IsPunct("/=")) && expressions.Contains(token.Start))
            {
                token = lexer.ScanRegex(token);
            }
            else if (token.IsPunct("}") && braces.TryPop(out bool substitution) && substitution)
            {
                token = lexer.ScanTemplateContinuation(token);
            }

            Comments(source, end, token.Start, regions);
            if (token.Kind == TokenKind.EOF)
            {
                return regions;
            }

            if (token.IsPunct("{"))
            {
                braces.Push(false);
            }
            else if (token.Kind == TokenKind.Template && !token.IsTemplateTail)
            {
                braces.Push(true);
            }

            var region = token.Kind switch
            {
                TokenKind.String => TextRegion.String,
                TokenKind.Template => TextRegion.Template,
                TokenKind.Regex => TextRegion.RegularExpression,
                _ => TextRegion.Code,
            };
            Array.Fill(regions, region, token.Start, token.End - token.Start);
            end = token.End;
        }
    }

    // between two tokens there is only white space and comments
    private static void Comments(string source, int from, int to, TextRegion[] regions)
    {
        for (int i = from; i < to; i++)
        {
            int close;
            if (string.CompareOrdinal(source, i, "//", 0, 2) == 0 || (i == 0 && source.StartsWith("#!", StringComparison.Ordinal)))
            {
                close = source.AsSpan(i).IndexOfAny("\r\n\u2028\u2029");
                close = close < 0 ? to : i + close;
            }
            else if (string.CompareOrdinal(source, i, "/*", 0, 2) == 0)
            {
                close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                close = close < 0 ? to : close + 2;
            }
            else
            {
                continue;
            }

            Array.Fill(regions, TextRegion.Comment, i, close - i);
            i = close - 1;
        }
    }
}
