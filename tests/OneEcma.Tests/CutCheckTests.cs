using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The check every compiled method goes through in a test run (Jit/CutCheck.cs): that it is on, that it knows every instruction
/// compiled code has, and that it finds each kind of fault a method of a function cut into several can have. The faults are made
/// here by changing what the translator wrote down of a method that is right.
/// </summary>
public class CutCheckTests
{
    [Fact]
    public void EveryMethodCompiledInThisRunIsChecked()
    {
        Assert.True(CutCheck.Enabled);
        long before = CutCheck.Checked;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });

        Assert.Equal("5", engine.Evaluate("function f(a) { return a + 1; } f(1) + f(2)", cancellationToken: TestContext.Current.CancellationToken).ToString());
        Assert.True(CutCheck.Checked > before);
        Assert.Empty(CutCheck.Faults);
    }

    [Fact]
    public void EveryInstructionCompiledCodeHasIsDeclaredToTheCheck()
    {
        foreach (Op op in Enum.GetValues<Op>())
        {
            if (Analysis.Native(op) || Analysis.Shared(op) || Analysis.Leaves(op))
            {
                Assert.True(CutCheck.Knows(op), op + " is compiled, and the check does not know what it reads and writes");
                Assert.True(Analysis.Shared(op) == CutCheck.RunsOnFrame(op), op + " is run by the interpreter for the one and not for the other");
            }
        }
    }

    [Theory]
    [InlineData("LongFunctions", "B")]
    [InlineData("LongFunctions", "B.prototype.big")]
    [InlineData("LongTry", "wide")]
    [InlineData("LongLoop", "loop")]
    public void TheMethodsOfAFunctionCutIntoSeveralPass(string script, string function)
    {
        Assert.Empty(Found(script, function, (_, _) => { }));
        Assert.Empty(Found(script, function, (_, _) => { }, direct: true));
    }

    // The fault of a method entered inside a try block: its exit wrote back a local only the handler reads, which it never had.
    [Fact]
    public void AnExitThatStoresALocalTheMethodNeverTookOverIsFound()
    {
        List<string> found = Found("LongTry", "wide", (record, a) =>
        {
            for (int i = 0; i < record.ExitLocals.Length; i++)
            {
                record.ExitLocals[i] |= a.Pinned[i];
            }
        });

        Assert.Contains(found, fault => fault.Contains("which it never took over", StringComparison.Ordinal));
    }

    // The fault of a jump back to a loop in another method: a constant stored where the loop keeps its iterator.
    [Fact]
    public void AnOperandTakenForAConstantItIsNotIsFound()
    {
        List<string> found = Found("LongLoop", "loop", (record, a) =>
        {
            foreach ((int target, _) in record.Crossings.ToArray())
            {
                if (a.Stack[target]!.Length > 0)
                {
                    record.Constants.Add((-1, -1, target, 0, JsValue.Null.Bits));
                }
            }
        });

        Assert.Contains(found, fault => fault.Contains("for a constant", StringComparison.Ordinal));
    }

    [Fact]
    public void ALocalLeftBehindOnAWayOutIsFound()
    {
        // Where it leaves for the interpreter, in the function as one method: that holds what it writes up to the next way out
        // wherever the cuts are, and a range may be so short that it only leaves before it writes.
        List<string> atExits = Found("LongLoop", "loop", (record, _) => Array.Clear(record.ExitLocals), whole: true);
        List<string> atJumps = Found("LongLoop", "loop", (record, _) =>
        {
            foreach ((int Target, bool[] Locals) crossing in record.Crossings)
            {
                Array.Clear(crossing.Locals);
            }
        });

        Assert.Contains(atExits, fault => fault.Contains("behind where it leaves for the interpreter", StringComparison.Ordinal));
        Assert.Contains(atJumps, fault => fault.Contains("behind on its way out", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEntryThatTakesOverTooLittleIsFound()
    {
        List<string> found = Found("LongLoop", "loop", (record, _) =>
        {
            for (int i = 0; i < record.Entries.Count; i++)
            {
                record.Entries[i] = (record.Entries[i].Pc, record.Entries[i].Operands, new bool[record.Entries[i].Locals.Length]);
            }
        });

        // Read in the method, or stored back by it: whichever way out or read comes first.
        Assert.Contains(found, fault => fault.Contains("did not take over", StringComparison.Ordinal) || fault.Contains("never took over", StringComparison.Ordinal));
    }

    [Fact]
    public void OperandsNotStoredOnAWayOutAreFound()
    {
        List<string> found = Found("LongLoop", "loop", (record, _) => record.Spills.Clear());

        Assert.Contains(found, fault => fault.Contains("does not store all", StringComparison.Ordinal));
    }

    /// <summary>
    /// What the check finds in each method of a function cut into several, after <paramref name="change"/> to what was written down of it;
    /// with <paramref name="whole"/>, in the one method all of the function would be. With <paramref name="direct"/> the methods are those
    /// of the form whose call sites call frameless functions directly, which has cuts of its own.
    /// </summary>
    private static List<string> Found(string script, string function, Action<CutRecord, Analysis> change, bool whole = false, bool direct = false)
    {
        string source = script == "LongTry" ? CompiledTierTests.LongTry : script == "LongLoop" ? CompiledTierTests.LongLoop : CompiledTierTests.LongFunctions;
        var ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });
        engine.Evaluate(source, cancellationToken: ct);
        FunctionCode code = ((ScriptFunction)engine.Evaluate(function, cancellationToken: ct).Ref!).Code;
        Analysis a = Analysis.Of(code)!;
        SplitPlan cut = Assert.IsType<SplitCode>(direct ? Translator.Translate(code, a, direct: true).Target : code.Compiled?.Target).Plan;
        SplitPlan? plan = whole ? null : cut;
        var found = new List<string>();
        for (int range = 0; range < (plan?.Starts.Length ?? 1); range++)
        {
            CutRecord record = Translator.Describe(code, a, plan, range, direct);
            Assert.Null(CutCheck.Find(code, a, plan, range, record));
            change(record, a);
            if (CutCheck.Find(code, a, plan, range, record) is { } fault)
            {
                found.Add(fault);
            }
        }

        return found;
    }
}
