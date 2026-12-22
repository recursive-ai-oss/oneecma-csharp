using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>One error of a baseline. File is null for errors that belong to no file (options, globals).</summary>
internal sealed record ExpectedError(string? File, int Line, string Code);

internal sealed partial class Baseline
{
    private Baseline(List<ExpectedError> errors, List<SourceUnit> outputs)
    {
        Errors = errors;
        Outputs = outputs;
    }

    public List<ExpectedError> Errors { get; }

    /// <summary>The JavaScript files the reference compiler emitted.</summary>
    public List<SourceUnit> Outputs { get; }

    [GeneratedRegex(@"^(.+?)\((\d+|--),(\d+|--)\): error TS(\d+):")]
    private static partial Regex Located();

    [GeneratedRegex(@"^error TS(\d+):")]
    private static partial Regex Global();

    [GeneratedRegex(@"^(.+?):(\d+):(\d+) - error TS(\d+):")]
    private static partial Regex Pretty();

    [GeneratedRegex(@"\u001b\[[0-9;]*m")]
    private static partial Regex Ansi();

    public static Baseline Load(string directory, ILookup<string, string> names, string test, TestCase testCase)
    {
        string? Find(string suffix)
        {
            foreach (var file in names[test])
            {
                if (!file.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                string middle = file[test.Length..^suffix.Length];
                if (middle.Length == 0)
                {
                    return System.IO.Path.Combine(directory, file);
                }

                if (middle[0] == '(' && middle[^1] == ')'
                    && middle[1..^1].Split(',').All(pair => pair.Split('=') is [var k, var v] && testCase.Varied.GetValueOrDefault(k) == v))
                {
                    return System.IO.Path.Combine(directory, file);
                }
            }

            return null;
        }

        var errors = new List<ExpectedError>();
        if (Find(".errors.txt") is { } errorFile)
        {
            foreach (var raw in File.ReadLines(errorFile))
            {
                string line = Ansi().Replace(raw, "");
                if (line.StartsWith("==== ", StringComparison.Ordinal))
                {
                    break;
                }

                if (Located().Match(line) is { Success: true } m)
                {
                    Add(m.Groups[1].Value, m.Groups[2].Value, m.Groups[4].Value);
                }
                else if (Pretty().Match(line) is { Success: true } p)
                {
                    Add(p.Groups[1].Value, p.Groups[2].Value, p.Groups[4].Value);
                }
                else if (Global().Match(line) is { Success: true } g)
                {
                    errors.Add(new ExpectedError(null, 0, "TS" + g.Groups[1].Value));
                }
            }
        }

        var outputs = new List<SourceUnit>();
        if (Find(".js") is { } jsFile)
        {
            var inputs = testCase.Files.Select(f => System.IO.Path.GetFileName(f.Path)).ToHashSet(StringComparer.Ordinal);
            string? current = null;
            var body = new List<string>();

            void Flush()
            {
                if (current is not null)
                {
                    var unit = new SourceUnit(current, string.Join('\n', body));
                    if (unit.IsScript && !inputs.Contains(current))
                    {
                        outputs.Add(unit);
                    }
                }

                body.Clear();
            }

            foreach (var line in File.ReadLines(jsFile))
            {
                if (line.StartsWith("//// [", StringComparison.Ordinal) && line.EndsWith(']'))
                {
                    Flush();
                    current = line[6..^1];
                }
                else if (line.StartsWith("!!!! ", StringComparison.Ordinal))
                {
                    Flush();
                    current = null;
                }
                else
                {
                    body.Add(line);
                }
            }

            Flush();
        }

        return new Baseline(errors, outputs);

        void Add(string file, string line, string code) =>
            errors.Add(new ExpectedError(file.TrimStart('/'), int.TryParse(line, out int n) ? n : 0, "TS" + code));
    }
}
