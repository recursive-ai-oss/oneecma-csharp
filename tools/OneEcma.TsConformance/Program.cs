using System.Text;
using System.Text.Json;
using RecursiveAI.OneEcma.TsConformance;

if (args is ["--worker"])
{
    return Worker.Run();
}

if (args.Length < 2 || args[0] is not ("conformance" or "corpus"))
{
    Console.Error.WriteLine("usage: oneecma-ts-conformance conformance|corpus <root> [--out dir] [--jobs n] [--timeout seconds] [--heap-mb n] [filter ...]");
    return 2;
}

bool corpus = args[0] == "corpus";
string root = System.IO.Path.GetFullPath(args[1]);
string output = "ts-conformance-report";
int workers = Math.Max(1, Environment.ProcessorCount);
int seconds = corpus ? 180 : 30;
long heap = 1024;
var filters = new List<string>();
for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--out": output = args[++i]; break;
        case "--jobs": workers = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--timeout": seconds = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--heap-mb": heap = long.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        default: filters.Add(args[i]); break;
    }
}

var jobs = new List<Job>();
if (corpus)
{
    foreach (var package in Directory.EnumerateDirectories(root).Select(d => System.IO.Path.GetFileName(d)).Order(StringComparer.Ordinal))
    {
        jobs.AddRange(CorpusList.SourceFiles(System.IO.Path.Combine(root, package)).Select(f => new Job(package + "/" + f, root, package + "/" + f, true, "")));
    }
}
else
{
    const string Cases = "tests/cases/conformance/";
    jobs.AddRange(Directory.EnumerateFiles(System.IO.Path.Combine(root, Cases), "*", SearchOption.AllDirectories)
        .Select(f => System.IO.Path.GetRelativePath(root, f).Replace('\\', '/'))
        .Order(StringComparer.Ordinal)
        .Select(f => new Job(f[Cases.Length..], root, f, false, "")));
}

if (filters.Count > 0)
{
    jobs = jobs.Where(j => filters.Any(f => j.Id.StartsWith(f, StringComparison.Ordinal))).ToList();
}

if (jobs.Count == 0)
{
    Console.Error.WriteLine("no tests found");
    return 2;
}

var results = new Pool(TimeSpan.FromSeconds(seconds), heap << 20).Run(jobs, workers);
Directory.CreateDirectory(output);
var lines = new StringBuilder();
foreach (var r in results)
{
    lines.Append(JsonSerializer.Serialize(r, Json.Default.TestResult)).Append('\n');
}

File.WriteAllText(System.IO.Path.Combine(output, "results.jsonl"), lines.ToString());
var summary = Summary.Of(results, corpus);
File.WriteAllText(System.IO.Path.Combine(output, "summary.json"), JsonSerializer.Serialize(summary, Json.Default.Summary));
string text = summary.Text();
File.WriteAllText(System.IO.Path.Combine(output, "summary.txt"), text);
Console.Write(text);
return 0;
