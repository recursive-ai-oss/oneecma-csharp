using System.Security.Cryptography;
using System.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Random class hierarchies, interpreted and compiled, against what Node printed for the same seeds
/// (testdata/class-programs/record.js).
/// </summary>
public sealed class ClassProgramTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Folder = Path.Combine(RepoPaths.Root, "testdata", "class-programs");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void CompiledOrNotTheyPrintWhatNodePrints(int compileAfter)
    {
        string source = File.ReadAllText(Path.Combine(Folder, "programs.js"));
        string[] expected = File.ReadAllLines(Path.Combine(Folder, "expected.txt"));
        var wrong = new List<int>();
        for (int seed = 0; seed < expected.Length; seed++)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                CompileHotCode = compileAfter > 0,
                CompileThreshold = compileAfter,
                ThrowOnUnhandledRejection = false,
            });
            engine.Evaluate(source, "programs.js", Ct);
            string actual = engine.ToDisplayString(engine.Evaluate($"eval(program({seed}))", "run.js", Ct));
            if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(actual)))[..16] != expected[seed])
            {
                wrong.Add(seed);
            }

            if (seed % 20 == 0)
            {
                ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = seed % 40 == 0, ThrowOnUnhandledRejection = false }, Ct);
                Assert.True(replay.Divergence is null, $"seed {seed}: {replay.Divergence}");
                Assert.Equal(actual, replay.Engine.ToDisplayString(replay.Value));
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} seeds differ: {string.Join(' ', wrong.Take(20))}");
    }
}
