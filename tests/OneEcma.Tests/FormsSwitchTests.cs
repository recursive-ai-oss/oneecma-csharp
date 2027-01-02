using System.Globalization;
using RecursiveAI.OneEcma.Jit;
using RecursiveAI.OneEcma.Test262;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The compiler's forms (fused and operand-addressed instructions) can be turned off for the whole process, and a script then
/// shows exactly what it shows with them. Not run beside other tests, which would lose their forms meanwhile.
/// </summary>
[CollectionDefinition(nameof(FormsSwitchTests), DisableParallelization = true)]
[Collection(nameof(FormsSwitchTests))]
public sealed class FormsSwitchTests
{
    public static IEnumerable<TheoryDataRow<string>> Scripts() =>
        Directory.GetFiles(Path.Combine(RepoPaths.Root, "testdata", "forms"), "*.js").Order(StringComparer.Ordinal).Select(f => new TheoryDataRow<string>(Path.GetFileName(f)));

    private static T With<T>(bool forms, Func<T> run)
    {
        bool before = Compiler.Forms;
        Compiler.Forms = forms;
        try
        {
            return run();
        }
        finally
        {
            Compiler.Forms = before;
        }
    }

    private static int Formed(bool forms) => With(forms, () =>
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var f = (ScriptFunction)engine.Evaluate(
            "function f(o, a) { var n = 0; for (var i = 0; i < a.length; i++) { if (o.x === 1) n += 1; } return n; } f({ x: 1 }, [1]); f",
            "f.js",
            TestContext.Current.CancellationToken).Ref!;
        // A fused form shows in Op, an operand-addressed one in Fast alone.
        return f.Code.Ops.Count(ins => ins.Fast != ins.Op || Analysis.Plain(ins.Op) != ins.Op);
    });

    [Fact]
    public void TheSwitchLeavesOnlyPlainInstructions()
    {
        Assert.NotEqual(0, Formed(forms: true));
        Assert.Equal(0, Formed(forms: false));
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void AScriptShowsTheSameWithoutForms(string file)
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "testdata", "forms", file));
        var limits = new EngineLimits { Fuel = 50_000_000 };
        string Observe(bool forms) => With(forms, () => TierRun.Script(source, Tier.Interpreter, limits));

        string with = Observe(true);
        Assert.DoesNotContain("INTERNAL ", with);
        Assert.Equal(with, Observe(false));
    }

    // The scripts written for the forms (InterpreterStepsTests): everything the run and its replays show, also where a limit stops it.
    // ONEECMA_STEP_PROGRAMS: how many of the random programs to run.
    [Fact]
    public void TheStepScriptsAndTheirReplaysShowTheSameWithoutForms()
    {
        int programs = int.TryParse(Environment.GetEnvironmentVariable("ONEECMA_STEP_PROGRAMS"), out int n) ? n : 8;
        IEnumerable<string> sources = Enumerable.Range(0, programs)
            .Select(i => InterpreterStepsTests.Programs + "\n__case(" + i.ToString(CultureInfo.InvariantCulture) + ")")
            .Prepend(InterpreterStepsTests.Forms);
        foreach (string source in sources)
        {
            string Observe(bool forms, EngineLimits limits, int compileAfter) =>
                With(forms, () => FramelessCallTests.Run(source, limits, compileAfter, counted: true));

            var whole = new EngineLimits { Fuel = 100_000_000 };
            string with = Observe(true, whole, 0);
            Assert.StartsWith("value ", with, StringComparison.Ordinal);
            Assert.Equal(with, Observe(false, whole, 0));
            Assert.Equal(with, Observe(false, whole, 1));

            long steps = long.Parse(with.Split('\n').Last(l => l.StartsWith("steps ", StringComparison.Ordinal))[6..], CultureInfo.InvariantCulture);
            for (int part = 1; part <= 3; part++)
            {
                var limited = new EngineLimits { Fuel = Math.Max(1, steps * part / 4) };
                Assert.Equal(Observe(true, limited, 0), Observe(false, limited, 0));
            }
        }
    }

    // A form that skipped or added a charge would move the instruction at which a budget runs out.
    [Fact]
    public void FuelRunsOutAtTheSamePlaceWithoutForms()
    {
        const string Source = "function f(o, a) { var n = 0; for (var i = 0; i < a.length; i++) { switch (o.x) { case 1: n += a[i]; break; } } for (let j = 0; j < 3; j++) { n = n + o.x; } return n; } f({ x: 1 }, [1, 2, 3]) + f({ x: 2 }, 'ab')";
        for (long fuel = 1; fuel < 60; fuel++)
        {
            var limits = new EngineLimits { Fuel = fuel };
            string Observe(bool forms) => With(forms, () => TierRun.Script(Source, Tier.Interpreter, limits));

            Assert.Equal(Observe(true), Observe(false));
        }
    }
}
