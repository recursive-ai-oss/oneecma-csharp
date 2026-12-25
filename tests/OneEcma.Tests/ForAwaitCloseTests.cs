namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A <c>for await</c>...<c>of</c> loop once looked for its iterator on top of the operand stack when a <c>return</c> left it, where the
/// state of an inner loop or the operands of an unfinished expression may lie.
/// </summary>
public class ForAwaitCloseTests
{
    // Each call of return() is logged under the iterator's name, so the log shows which were closed, how often and in what order.
    private const string Prelude = """
        var log = [];
        function it(n) {
          let i = 0;
          return { [Symbol.iterator]() { return this }, next() { return { value: i++, done: i > 3 } }, return() { log.push(n); return {} } };
        }
        function ait(n) {
          let i = 0;
          return { [Symbol.asyncIterator]() { return this }, async next() { return { value: i++, done: i > 3 } }, async return() { log.push(n); return {} } };
        }
        function show(p) { p.then(v => out = [v, ...log].join(), e => out = [e, ...log].join()) }
        var out;

        """;

    public static TheoryData<string, string, int> Cases()
    {
        (string Script, string Expected)[] cases =
        [
            ("async function f() { for await (const a of ait('a')) { for (const k in { x: 1 }) return k } } show(f())", "x,a"),
            ("async function f() { for await (const a of ait('a')) { for (const b of it('b')) return 1 } } show(f())", "1,b,a"),
            ("async function f() { for await (const a of ait('a')) { for (const k in { x: 1 }) for (const b of it('b')) for (const j in [2]) return 1 } } show(f())", "1,b,a"),
            ("async function f() { for await (const a of ait('a')) for await (const b of ait('b')) for (const k in { x: 1 }) return 1 } show(f())", "1,b,a"),
            ("async function f() { for (const a of it('a')) for await (const b of ait('b')) for (const c of it('c')) return 1 } show(f())", "1,c,b,a"),
            ("async function f() { for await (const a of ait('a')) { var [x = await 0] = it('d'); for (const k in { x: 1 }) { var [y = eval('1')] = [] } return 1 } } show(f())", "1,d,a"),
            ("async function f() { for await (const a of ait('a')) { for (const b of it('b')) break; return 1 } } show(f())", "1,b,a"),
            ("async function f() { out_: for await (const a of ait('a')) { for (const k in { x: 1 }) for (const b of it('b')) break out_ } return 2 } show(f())", "2,b,a"),
            ("async function f() { o: for await (const a of ait('a')) for await (const b of ait('b')) for (const c of it('c')) continue o; return 2 } show(f())", "2,c,b,c,b,c,b"),
            ("async function f() { for await (const a of ait('a')) { for (const k in { x: 1 }) for (const b of it('b')) throw 'boom' } } show(f())", "boom,b,a"),
            // An error of return() does not replace the one that is on its way.
            ("async function f() { var bad = { [Symbol.asyncIterator]() { return { async next() { return { done: false } }, async return() { log.push('a'); throw 'no' } } } }; for await (const a of bad) { for (const k in { x: 1 }) throw 'boom' } } show(f())", "boom,a"),
            ("async function f() { for await (const a of ait('a')) { for (const b of it('b')) { try { return 1 } finally { log.push('f') } } } } show(f())", "1,f,b,a"),
            // Generators: return() at a yield leaves through the same loops.
            ("async function* g() { for await (const a of ait('a')) for (const b of it('b')) yield 1 } const o = g(); show(o.next().then(() => o.return(9)).then(r => r.value))", "9,b,a"),
            ("async function* g() { for await (const a of ait('a')) for (const k in { x: 1 }) [await 0, yield 1] } const o = g(); show(o.next().then(() => o.return(9)).then(r => r.value))", "9,a"),
            ("async function* g() { for await (const a of ait('a')) { for (const b of it('b')) return 5 } } show(g().next().then(r => r.value))", "5,b,a"),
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
    public void EveryIteratorIsClosedOnceInnermostFirst(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);
        engine.RunUntilIdle(TestContext.Current.CancellationToken);

        Assert.Equal(expected, engine.Evaluate("out", cancellationToken: TestContext.Current.CancellationToken).ToString());
    }
}
