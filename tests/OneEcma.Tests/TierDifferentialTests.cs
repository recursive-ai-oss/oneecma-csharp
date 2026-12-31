using RecursiveAI.OneEcma.Test262;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Every script in <c>testdata/tiers</c> shows the same in every tier as in the interpreter: values, error reports and stacks,
/// printed text, fuel, bytes billed and the record log. A script that once differed is kept there.
/// </summary>
[Collection(nameof(TierDifferentialTests))]
[CollectionDefinition(nameof(TierDifferentialTests), DisableParallelization = true)]
public class TierDifferentialTests
{
    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Root(), "*.js").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(path));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EveryTierShowsWhatTheInterpreterShows(string file)
    {
        string source = File.ReadAllText(Path.Combine(Root(), file));
        Action<ScriptEngineOptions>? setUp = source.Contains("document", StringComparison.Ordinal)
            ? o => o.CreateGlobal = r => MiniDom.MiniDomRuntime.Create(r).WindowObject
            : null;
        bool enabled = Jit.CutCheck.Enabled, guessWrong = Jit.GuessPlan.GuessWrong;
        try
        {
            string expected = TierRun.Script(source, Tier.Interpreter, setUp: setUp);
            Assert.DoesNotContain("INTERNAL ", expected, StringComparison.Ordinal);
            foreach (Tier tier in Tier.All.Skip(1))
            {
                tier.Select();
                Assert.Equal(expected, TierRun.Script(source, tier, setUp: setUp));
            }
        }
        finally
        {
            (Jit.CutCheck.Enabled, Jit.GuessPlan.GuessWrong) = (enabled, guessWrong);
            Jit.Opt.OptSettings.ForThisThread = null;
        }
    }

    private static string Root() => Path.Combine(
        typeof(TierDifferentialTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!,
        "testdata", "tiers");
}
