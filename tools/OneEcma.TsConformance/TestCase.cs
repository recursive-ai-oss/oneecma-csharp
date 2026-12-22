using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.TsConformance;

internal sealed record SourceUnit(string Path, string Text)
{
    public bool IsTypeScript => Path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)
        || Path.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".cts", StringComparison.OrdinalIgnoreCase);

    public bool IsScript => Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase)
        || Path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One file of the suite: its virtual files and the settings of the one variant that is measured.</summary>
internal sealed partial class TestCase
{
    private TestCase(List<SourceUnit> files, Dictionary<string, string> settings, Dictionary<string, string> varied)
    {
        Files = files;
        Settings = settings;
        Varied = varied;
    }

    public List<SourceUnit> Files { get; }

    /// <summary>Lower-cased directive names to the chosen value.</summary>
    public Dictionary<string, string> Settings { get; }

    /// <summary>The settings that had several values; baseline file names carry these.</summary>
    public Dictionary<string, string> Varied { get; }

    public string? Setting(string name) => Settings.GetValueOrDefault(name);

    public bool Is(string name, bool value) => string.Equals(Setting(name), value ? "true" : "false", StringComparison.OrdinalIgnoreCase);

    // The suite's own directive form: at the start of a line.
    [GeneratedRegex(@"^//\s*@(\w+)\s*:\s*([^\r\n]*)")]
    private static partial Regex Directive();

    public static TestCase Parse(string fileName, string text)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        var varied = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<SourceUnit>();
        string? current = null;
        var lines = new List<string>();
        bool sawFileName = false;

        void Flush()
        {
            if (current is null)
            {
                return;
            }

            // the compiler's baselines number lines from the first one that is not blank
            files.Add(new SourceUnit(current, string.Join('\n', lines.SkipWhile(string.IsNullOrWhiteSpace))));
            lines.Clear();
        }

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var m = Directive().Match(line);
            if (!m.Success)
            {
                lines.Add(line);
                continue;
            }

            string name = m.Groups[1].Value.ToLowerInvariant();
            string value = m.Groups[2].Value.Trim().TrimEnd(';').Trim();
            if (name == "filename")
            {
                if (sawFileName)
                {
                    Flush();
                }
                else if (lines.Any(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                {
                    current = fileName;
                    Flush();
                }

                lines.Clear();
                sawFileName = true;
                current = value.TrimStart('/');
                continue;
            }

            if (name is "lib" or "types" or "typeroots")
            {
                settings[name] = value;
                continue;
            }

            var values = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(v => v.ToLowerInvariant()).ToList();
            var usable = values.Where(v => v != "*" && !v.StartsWith('-')).ToList();
            if (usable.Count == 0)
            {
                continue;
            }

            string chosen = Choose(name, usable);
            settings[name] = chosen;
            if (values.Count > 1)
            {
                varied[name] = chosen;
            }
        }

        current ??= fileName;
        Flush();
        return new TestCase(files, settings, varied);
    }

    // One variant per test: the one closest to how this front-end behaves (strict, newest syntax, ES modules).
    private static string Choose(string name, List<string> values)
    {
        string[] preference = name switch
        {
            "strict" or "strictnullchecks" or "noimplicitany" or "alwaysstrict" or "usedefineforclassfields" => ["true"],
            "target" => ["esnext", "es2025", "es2024", "es2023", "es2022", "es2021", "es2020", "es2019", "es2018", "es2017", "es2016", "es2015", "es6", "es5"],
            "module" => ["esnext", "es2022", "es2020", "es2015", "es6", "preserve", "nodenext", "node20", "node18", "node16", "commonjs"],
            _ => [],
        };
        return preference.FirstOrDefault(values.Contains) ?? values[0];
    }
}
