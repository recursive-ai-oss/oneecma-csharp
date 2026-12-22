using System.Diagnostics;
using System.Text;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class PerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void Parses_and_prints_a_5k_line_file_quickly()
    {
        string unit = File.ReadAllText(T.CorpusPath("entity-basic.ts"));
        var sb = new StringBuilder();
        int copies = 0;
        int lines = 0;
        while (lines < 5000)
        {
            copies++;
            string body = unit
                .Replace("export default async function main", $"export async function main{copies}", StringComparison.Ordinal)
                .Replace("OpenSource", $"OpenSource{copies}", StringComparison.Ordinal);
            sb.Append(body).Append('\n');
            lines += body.Count(c => c == '\n') + 1;
        }

        string src = sb.ToString();
        Parser.Parse("warm.ts", unit); // JIT warm-up
        var sw = Stopwatch.StartNew();
        SourceFileNode? f = null;
        const int runs = 5;
        for (int i = 0; i < runs; i++)
        {
            f = Parser.Parse("big.ts", src);
        }

        double parseMs = sw.Elapsed.TotalMilliseconds / runs;
        Assert.NotNull(f);
        Assert.DoesNotContain(f!.Diagnostics, d => d.Severity == Severity.Error && d.Code.StartsWith("TS1", StringComparison.Ordinal));
        sw.Restart();
        string js = BrowserJsPrinter.Print(f);
        double printMs = sw.Elapsed.TotalMilliseconds;
        output.WriteLine($"{lines} lines, {src.Length / 1024} KB: parse {parseMs:F1} ms/run ({lines / parseMs * 1000:F0} lines/s), print {printMs:F1} ms, js {js.Length / 1024} KB");
        Assert.True(parseMs < 30_000, $"parse took {parseMs} ms");
    }
}
