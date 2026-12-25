namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A class static block once left the compiler's count of the operand stack one too high, so that a <c>return</c> out of a loop
/// around the class looked for the loop's iterator in the wrong place.
/// </summary>
public class StaticBlockStackTests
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
            ("function f() { for (const a of it('a')) { class C { static {} } return 1 } } [f(), f(), log].join()", "1,1,a,a"),
            ("function f() { for (const a of it('a')) { class C { static {} static {} static {} } return a } } [f(), log].join()", "0,a"),
            ("function f() { for (const a of it('a')) { class C { static {} } for (const b of it('b')) return 1 } } [f(), log].join()", "1,b,a"),
            ("function f() { for (const a of [1]) { class C { static {} } for (const b of [2]) { return 'r' } } } f()", "r"),
            ("function f() { for (const a of [1]) { try { throw 1 } catch { class C { static {} } for (const b of [2]) return 'r' } } } f()", "r"),
            ("function f() { for (const a in { x: 1 }) { class C { static {} static {} static {} } for (const b of [2]) return a } } f()", "x"),
            ("function f() { for (const a of it('a')) { try { class C { static {} } return 1 } finally { log.push('f') } } } [f(), log].join()", "1,f,a"),
            ("function f() { for (const a of it('a')) { class C { static {} } switch (a) { case 0: for (const b of it('b')) return 3 } } } [f(), log].join()", "3,b,a"),
            ("function f() { out: for (const a of it('a')) { class C { static {} } for (const b of it('b')) break out } return 2 } [f(), log].join()", "2,b,a"),
            ("function f() { const [x = (class { static {} }, 7)] = it('a'); const [y = (class { static {} }, 8)] = []; return x + y } [f(), log].join()", "8,a"),
            ("function* g() { for (const a of it('a')) { class C { static {} } yield a; return 9 } } [[...g()].join(), log].join()", "0,a"),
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
    public void ReturningOutOfALoopAroundAStaticBlockClosesItsIterator(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        JsValue result = engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.ToString());
    }
}
