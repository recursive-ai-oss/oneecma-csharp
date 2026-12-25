namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A logical assignment to a computed member that did not assign once left the compiler's count of the operand stack one too low,
/// so that a <c>return</c> out of a <c>for</c>...<c>of</c> loop around it looked for the loop's iterator in the wrong place.
/// </summary>
public class LogicalMemberStackTests
{
    private const string Prelude = """
        var log = [], k = 'x';
        function it(n) {
          let i = 0;
          return { [Symbol.iterator]() { return this }, next() { return { value: i++, done: i > 3 } }, return() { log.push(n); return {} } };
        }

        """;

    public static TheoryData<string, string, int> Cases()
    {
        (string Script, string Expected)[] cases =
        [
            ("function f() { var o = {}; for (const a of it('a')) { o[k] ||= 1; return o.x } } [f(), f(), log].join()", "1,1,a,a"),
            ("function f() { var o = { x: 1 }; for (const a of it('a')) { o[k] ||= 2; return o.x } } [f(), log].join()", "1,a"),
            ("function f() { var o = {}; for (const a of it('a')) { o[k] &&= 2; return o.x === undefined } } [f(), log].join()", "true,a"),
            ("function f() { var o = { x: 4 }; for (const a of it('a')) { o[k] ??= 2; return o.x } } [f(), log].join()", "4,a"),
            ("function f() { var o = {}; for (const a of it('a')) { o[k] &&= 2; o[k] ??= 3; return o.x } } [f(), log].join()", "3,a"),
            ("function f() { var o = { x: 1 }; out: for (const a of it('a')) { o[k] ||= 2; o[k] ||= 2; for (const b of it('b')) break out } return 2 } [f(), log].join()", "2,b,a"),
            // with a static block in the same loop, whose count used to make up for the missing one
            ("function f() { var o = { x: 1 }; for (const a of it('a')) { o[k] ||= 1; class C { static {} } return 1 } } [f(), log].join()", "1,a"),
        ];

        var data = new TheoryData<string, string, int>();
        foreach ((string script, string expected) in cases)
        {
            data.Add(script, expected, 0);
            data.Add(script, expected, 1);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ReturningOutOfALoopAroundALogicalAssignmentClosesItsIterator(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        JsValue result = engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.ToString());
    }
}
