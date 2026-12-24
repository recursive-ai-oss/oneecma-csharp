using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A parse does not hold the universe's gate, so it cannot stall the other sessions that share it.</summary>
public class ParseOutsideGateTests
{
    // stops in the middle of parsing an `enum` until it is let go
    private sealed class Pausing : TypeScriptExtension
    {
        public ManualResetEventSlim Parsing { get; } = new();

        public ManualResetEventSlim Resume { get; } = new();

        public override ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span)
        {
            if (feature == LanguageFeature.Enum)
            {
                Parsing.Set();

                // the limit only turns a deadlock into a failure
                Assert.True(Resume.Wait(TimeSpan.FromMinutes(1)), "the other session never finished");
            }

            return null;
        }
    }

    private const string Source = "enum Colour { Red }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Another_session_finishes_while_one_is_parsing(bool program)
    {
        var extension = new Pausing();
        var universe = new TypeUniverse(extension);
        var token = TestContext.Current.CancellationToken;
        bool succeeded = false;
        Exception? failure = null;
        var slow = new Thread(() =>
        {
            try
            {
                // the entry is only the way to the module that pauses, so imports are covered too
                var files = new Dictionary<string, string> { ["main.ts"] = "import './colour';", ["colour.ts"] = "export " + Source };
                succeeded = program
                    ? ProgramChecker.Check(universe, new Checking.InMemoryModuleSources(files), ["main.ts"], cancellationToken: token).Diagnostics.Count == 0
                    : new ReplEnvironment(universe).CheckCell(Source, cancellationToken: token).Success;
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        slow.Start();
        Assert.True(extension.Parsing.Wait(TimeSpan.FromMinutes(1), token));

        Assert.True(new ReplEnvironment(universe).CheckCell("1 + 1", cancellationToken: token).Success);

        extension.Resume.Set();
        slow.Join();
        Assert.Null(failure);
        Assert.True(succeeded);
    }
}
