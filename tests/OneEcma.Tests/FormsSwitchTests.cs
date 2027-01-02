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
