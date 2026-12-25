namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A <c>for</c>...<c>in</c> loop once left the compiler's count of the operand stack one too low, so that a <c>return</c> out of a
/// <c>for</c>...<c>of</c> loop around it looked for that loop's iterator in the wrong place.
/// </summary>
public class ForInStackTests
{
    private const string Prelude = """
        var log = [];
        function it(n) {
          let i = 0;
          return { [Symbol.iterator]() { return this }, next() { return { value: i++, done: i > 3 } }, return() { log.push(n); return {} } };
        }

        """;

    public static TheoryData<string, string, int> Cases()
    {
        (string Script, string Expected)[] cases =
        [
            ("function f() { for (const a of it('a')) { for (const k in 1) {} return 1 } } [f(), f(), log].join()", "1,1,a,a"),
            ("function f() { for (const a of it('a')) { for (const k in { x: 1 }) {} return 1 } } [f(), log].join()", "1,a"),
            ("function f() { var k; for (const a of it('a')) { for (k in { x: 1 }); for (k in { y: 1 }); return k } } [f(), log].join()", "y,a"),
            ("function f() { for (const a of it('a')) { for (const k in { x: 1 }) break; try { return 1 } finally { log.push('f') } } } [f(), log].join()", "1,f,a"),
            ("function f() { out: for (const a of it('a')) { for (const k in { x: 1 }) {} for (const b of it('b')) break out } return 2 } [f(), log].join()", "2,b,a"),
            ("function f() { for (const a of it('a')) { for (const k in { x: 1 }) { for (const b of it('b')) return k } } } [f(), log].join()", "x,b,a"),
            // with a static block in the same loop, whose count used to make up for the missing one
            ("function f() { for (const a of it('a')) { for (const k in 1) { class C { [1]() {} static {} } } return 1 } } [f(), log].join()", "1,a"),
            ("function f() { for (const a of it('a')) { for (const k in 1) { class C { static {} } } try { return 1 } finally {} } } [f(), log].join()", "1,a"),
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
    public void ReturningOutOfALoopAroundForInClosesItsIterator(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        JsValue result = engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.ToString());
    }
}
