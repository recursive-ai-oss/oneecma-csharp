using System.Diagnostics;
using System.Globalization;
using RecursiveAI.OneEcma.Test262;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// The interpreter fuzz target run twice over: each mutant runs with the compiler's forms (fused and operand-addressed
/// instructions) and without them, interpreted, as shipped, and compiled early so that compiled code leaves into the middle of
/// a sequence, all under the same random fuel and allocation budgets. Everything a run shows must be identical, and a
/// difference is cut down to a small script.
/// usage: forms &lt;seconds&gt; &lt;outdir&gt; [seed] [seeddir...]; forms-file &lt;path&gt; &lt;fuel&gt; &lt;bytes&gt; checks one input.
/// </summary>
internal static class FormsFuzz
{
    private static readonly Tier[] Arms = [.. new[] { "interp", "interp-plain", "default", "default-plain", "jit", "jit-plain" }.Select(Tier.Named)];

    internal static string? Check(string source, long fuel, long bytes)
    {
        var limits = new EngineLimits { Fuel = fuel, MaxAllocatedBytes = bytes, MaxCallDepth = 600, MaxStringLength = 1 << 22 };
        string reference = Observe(source, limits, Arms[0]);
        foreach (Tier tier in Arms.Skip(1))
        {
            string other = Observe(source, limits, tier);
            if (other != reference)
            {
                return tier.Name + " differs from " + Arms[0].Name + " (fuel " + fuel + ", bytes " + bytes + "): " + TierRun.FirstDifference(reference, other);
            }
        }

        return reference.Contains("INTERNAL ", StringComparison.Ordinal) ? "internal error (fuel " + fuel + ", bytes " + bytes + "): " + reference : null;
    }

    private static string Observe(string source, EngineLimits limits, Tier tier)
    {
        tier.Select();
        return TierRun.Script(source, tier, limits);
    }

    private static string? CheckWatched(string source, long fuel, long bytes, int deadlineSeconds)
    {
        string? result = null;
        var t = new Thread(() => result = Check(source, fuel, bytes), 16 * 1024 * 1024) { IsBackground = true };
        t.Start();
        return t.Join(TimeSpan.FromSeconds(deadlineSeconds)) ? result : "hang: no result after " + deadlineSeconds + " seconds";
    }

    internal static int RunRandom(int seconds, string outDir, int seed, IEnumerable<string> seedDirs)
    {
        Directory.CreateDirectory(outDir);
        List<string> seeds = [.. TierFuzz.Programs];
        foreach (string d in seedDirs)
        {
            foreach (string f in Directory.EnumerateFiles(d, "*.js", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                if (new FileInfo(f).Length < 32 * 1024 && !f.Contains("_FIXTURE", StringComparison.Ordinal))
                {
                    seeds.Add(File.ReadAllText(f));
                }
            }
        }

        var rng = new Random(seed);
        long executions = 0;
        int findings = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            // The small programs with loops and calls, which are where forms run, come first and are picked as often as all the rest.
            string s = seeds[rng.Next(rng.Next(2) == 0 ? TierFuzz.Programs.Length : seeds.Count)];
            string m = rng.Next(8) == 0 ? s : InterpFuzz.Mutate(s, rng);
            // Small budgets end a run inside a sequence.
            long fuel = rng.Next(3) == 0 ? 1 + rng.Next(3000) : 300_000;
            long bytes = rng.Next(4) == 0 ? 4096 + rng.Next(1 << 18) : 24L << 20;
            string? failure = CheckWatched(m, fuel, bytes, 60);
            executions++;
            if (failure is null)
            {
                continue;
            }

            findings++;
            string path = Path.Combine(outDir, "forms-" + findings.ToString(CultureInfo.InvariantCulture) + ".js");
            File.WriteAllText(path, m);
            File.WriteAllText(path + ".txt", failure);
            Console.Error.WriteLine("finding " + findings + ": " + failure.Split('\n')[0]);
            if (failure.StartsWith("hang", StringComparison.Ordinal))
            {
                Console.WriteLine($"forms: executions={executions} findings={findings} (stopped on a hang)");
                return 1;
            }

            string smaller = TierRun.Minimize(m, x => CheckWatched(x, fuel, bytes, 60) is not null, 600);
            File.WriteAllText(path + ".min.js", smaller);
            Console.Error.WriteLine(smaller);
            if (findings == 10)
            {
                break;
            }
        }

        Console.WriteLine($"forms: executions={executions} findings={findings} seeds={seeds.Count} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }
}
