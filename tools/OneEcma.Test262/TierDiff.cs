using System.Collections.Concurrent;
using System.Text;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// Runs the same tests, or the same programs, in several tiers, one tier after the other, and compares everything each run
/// showed with what the first tier showed: outcome, error report, printed text, fuel, bytes billed and record log.
/// </summary>
internal static class TierDiff
{
    private const int Listed = 40;

    internal static async Task<int> Test262Async(RunOptions options, IReadOnlyList<Tier> tiers, string? failPath, CancellationToken cancellationToken)
    {
        var reference = await ObserveAsync(options, tiers[0], cancellationToken).ConfigureAwait(false);
        var mismatches = new List<(string Key, Tier Tier, string Difference)>();
        foreach (Tier tier in tiers.Skip(1))
        {
            long before = Jit.CutCheck.Checked, optimized = Tier.Optimized;
            var seen = await ObserveAsync(options, tier, cancellationToken).ConfigureAwait(false);
            int found = mismatches.Count;
            foreach ((string key, string observation) in reference.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                string other = seen.GetValueOrDefault(key, "(not run)");
                if (other != observation)
                {
                    mismatches.Add((key, tier, TierRun.FirstDifference(observation, other)));
                }
            }

            // Compiled code is shared between engines, so a later tier may compile nothing new.
            Console.WriteLine($"{tier.Name}: {reference.Count} runs compared with {tiers[0].Name}, {mismatches.Count - found} differ, {Jit.CutCheck.Checked - before} methods compiled, {Tier.Optimized - optimized} optimized");
        }

        // A test whose outcome depends on timing or other threads differs from itself too.
        var unstable = new HashSet<string>(StringComparer.Ordinal);
        if (mismatches.Count > 0)
        {
            var again = new RunOptions
            {
                SuiteRoot = options.SuiteRoot,
                Scope = options.Scope,
                Filters = [.. mismatches.Select(m => Relative(options, m.Key)).Distinct()],
                Timeout = options.Timeout,
                Jobs = options.Jobs,
            };
            foreach ((string key, string observation) in await ObserveAsync(again, tiers[0], cancellationToken).ConfigureAwait(false))
            {
                if (reference.GetValueOrDefault(key) != observation)
                {
                    unstable.Add(key);
                }
            }
        }

        var lines = mismatches.Where(m => !unstable.Contains(m.Key)).Select(m => $"{m.Tier.Name}\t{Relative(options, m.Key)}\t{m.Difference}").ToList();
        foreach (string line in lines.Take(Listed))
        {
            Console.WriteLine(line);
        }

        if (failPath is not null)
        {
            File.WriteAllBytes(failPath, new UTF8Encoding(false, false).GetBytes(string.Concat(lines.Select(l => l.ReplaceLineEndings(" ") + "\n"))));
        }

        Console.WriteLine($"differences: {lines.Count}; tests that differ from themselves, left out: {unstable.Count}; compiled methods that failed their check: {Jit.CutCheck.Faults.Count}");
        foreach (string fault in Jit.CutCheck.Faults.Distinct().Take(Listed))
        {
            Console.WriteLine("  " + fault);
        }

        return lines.Count == 0 && Jit.CutCheck.Faults.IsEmpty ? 0 : 1;
    }

    /// <summary>Programs that define <c>__run()</c>, or plain scripts.</summary>
    internal static int Programs(IReadOnlyList<string> paths, IReadOnlyList<Tier> tiers, int iterations)
    {
        int differences = 0;
        // A directory stands for every script under it.
        List<string> files = [.. paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.js", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : Enumerable.Repeat(p, 1))];
        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            int runs = source.Contains("__run", StringComparison.Ordinal) ? iterations : 0;
            // A program that is run again and again needs room; a plain script may be one that a limit is there to end.
            var limits = runs > 0 ? new EngineLimits { Fuel = long.MaxValue / 2, MaxAllocatedBytes = long.MaxValue / 2 } : new EngineLimits { Fuel = 20_000_000 };
            string Observe(Tier tier, string script)
            {
                tier.Select();
                return TierRun.Script(script, tier, limits, runs, started: e => e.Evaluate("const say = (v) => print(String(v)); globalThis.console ??= { log: say, error: say, warn: say, info: say };", "console.js"));
            }

            string reference = Observe(tiers[0], source);
            foreach (Tier tier in tiers.Skip(1))
            {
                string other = Observe(tier, source);
                bool same = other == reference;
                differences += same ? 0 : 1;
                Console.WriteLine($"{file} {tier.Name}: {(same ? "same" : TierRun.FirstDifference(reference, other))}");
                if (!same)
                {
                    string smaller = TierRun.Minimize(source, s => Observe(tiers[0], s) != Observe(tier, s));
                    Console.WriteLine($"--- smallest script found that still differs under {tier.Name}\n{smaller}\n--- {TierRun.FirstDifference(Observe(tiers[0], smaller), Observe(tier, smaller))}");
                }
            }

            string summary = reference.ReplaceLineEndings(" ");
            Console.WriteLine($"  {tiers[0].Name}: {(summary.Length > 200 ? summary[..60] + " ... " + summary[^120..] : summary)}");
        }

        Console.WriteLine($"differences: {differences}; compiled methods: {Jit.CutCheck.Checked}, optimized: {Tier.Optimized}, failed their check: {Jit.CutCheck.Faults.Count}");
        return differences == 0 && Jit.CutCheck.Faults.IsEmpty ? 0 : 1;
    }

    private static async Task<IReadOnlyDictionary<string, string>> ObserveAsync(RunOptions options, Tier tier, CancellationToken cancellationToken)
    {
        tier.Select();
        var observations = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var backend = new EngineBackend(ExecutionMode.Fast) { Tier = tier, Observed = (key, observation) => observations[key] = observation };
        await new Runner(options, backend).RunAsync(cancellationToken).ConfigureAwait(false);
        return observations;
    }

    private static string Relative(RunOptions options, string key) =>
        Path.GetRelativePath(Path.Combine(options.SuiteRoot, "test"), key[..key.LastIndexOf('|')]).Replace('\\', '/');
}
