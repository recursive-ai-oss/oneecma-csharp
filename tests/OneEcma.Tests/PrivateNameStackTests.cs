namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A private name once left the compiler's count of the operand stack one too low, so that a <c>return</c> out of a loop around the
/// class looked for the loop's iterator in the wrong place.
/// </summary>
public class PrivateNameStackTests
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
            // one loop around the class
            ("function f() { for (const a of it('a')) { class C { #x } return 1 } } [f(), f(), log].join()", "1,1,a,a"),
            ("function f() { for (const a of it('a')) { class C { #x; #y() {} get #z() { return 1 } } return 1 } } [f(), log].join()", "1,a"),
            ("function f() { for (const a of it('a')) { try { class C { #x; #y } return 1 } finally { log.push('f') } } } [f(), log].join()", "1,f,a"),
            ("function f() { for (const a of it('a')) { class C { #x; static #y; static {} } return 1 } } [f(), log].join()", "1,a"),
            // a second loop inside it
            ("function f() { for (const a of it('a')) { class C { #x } for (const b of it('b')) return 1 } } [f(), log].join()", "1,b,a"),
            ("function f() { out: for (const a of it('a')) { class C { #x; #y } for (const b of it('b')) break out } return 2 } [f(), log].join()", "2,b,a"),
            // many names, and then an expression that needs a deep stack
            ("function f() { class C { #a; #b; #c; #d; #e; #f; #g; #h; static r = Math.max(1, 2, 3, 4, 5, 6, 7, 8) } return C.r } f()", "8"),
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
    public void ReturningOutOfALoopAroundAPrivateNameClosesItsIterator(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        JsValue result = engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.ToString());
    }
}
