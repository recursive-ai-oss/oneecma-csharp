namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A <c>return</c> runs <c>finally</c> blocks with the iterators and for-in state of the loops it is leaving still on the operand
/// stack. A <c>break</c> or <c>continue</c> in such a block takes the return back, so it has to drop them on its way.
/// </summary>
public class FinallyJumpTests
{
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
        function show(p) { p.then(v => out = [v, ...log].join(), e => out = [String(e), ...log].join()) }
        function run(f) { try { out = [f(), ...log].join() } catch (e) { out = [String(e), ...log].join() } }
        var out;

        """;

    public static TheoryData<string, string, int> Cases()
    {
        (string Script, string Expected)[] cases =
        [
            ("run(function () { for (const a of it('a')) { for (const b of [1]) { try { for (const c of it('c')) { return 1 } } finally { break } } return 2 } })", "2,c,a"),
            ("run(function () { for (const a of it('a')) { for (const b of [1]) { try { for (const c in { x: 1 }) { return 1 } } finally { break } } return 2 } })", "2,a"),
            ("run(function () { for (const a of it('a')) { for (const b of [1, 2]) { try { for (const c of it('c')) { return 1 } } finally { continue } } return 2 } })", "2,c,c,a"),
            ("run(function () { out_: for (const a of it('a')) { for (const b of it('b')) { try { for (const c of it('c')) { return 1 } } finally { break out_ } } } return 3 })", "3,c,b,a"),
            ("run(function () { o: for (const a of it('a')) { for (const b of it('b')) { try { for (const c of it('c')) return 1 } finally { continue o } } } return 3 })", "3,c,b,c,b,c,b"),
            ("run(function () { for (const a of it('a')) { l: { try { for (const c in { x: 1 }) for (const d of it('d')) return 1 } finally { break l } } return 2 } })", "2,d,a"),
            ("run(function () { for (const a of it('a')) { switch (1) { case 1: try { for (const c of it('c')) return 1 } finally { break } } return 2 } })", "2,c,a"),
            ("run(function () { for (const a of it('a')) { do { try { for (const c of it('c')) return 1 } finally { continue } } while (false); return 2 } })", "2,c,a"),
            // Nested finally blocks: the jump is in the outer one, and then in one inside a block that is already running.
            ("run(function () { for (const a of it('a')) { for (;;) { try { try { for (const c of it('c')) return 1 } finally { log.push('f') } } finally { break } } return 2 } })", "2,c,f,a"),
            ("run(function () { for (const a of it('a')) { try { for (const c of it('c')) return 1 } finally { for (;;) { try { for (const d of it('d')) return 4 } finally { break } } return 2 } } })", "2,c,d,a"),
            // A jump that stays inside the finally block leaves the return in place.
            ("run(function () { for (const a of it('a')) { try { for (const c of it('c')) return 1 } finally { for (const d of it('d')) break } } })", "1,c,d,a"),
            // Many times over, so that what was left behind would add up.
            ("run(function () { let n = 0; for (let i = 0; i < 100; i++) { for (const b of [1]) { try { for (const c of [1]) return 1 } finally { continue } } n++ } return n })", "100"),
            // Operands of the expression a generator was suspended in are left over too.
            ("function* g() { for (const a of it('a')) { for (const b of [1]) { try { var [{ p: x = yield 1 }] = it('d'); var y = [7, yield 2] } finally { break } } return 2 } } run(function () { const o = g(); o.next(); return JSON.stringify([o.next(), o.return(9)]) })", "[{\"value\":2,\"done\":false},{\"value\":2,\"done\":true}],d,a"),
            ("async function f() { for await (const a of ait('a')) { for (const b of [1]) { try { for await (const c of ait('c')) return 1 } finally { break } } return 2 } } show(f())", "2,c,a"),
            ("async function f() { for await (const a of ait('a')) { for (const b of [1, 2]) { try { for (const c in { x: 1 }) return 1 } finally { for await (const d of ait('d')) break; continue } } return 2 } } show(f())", "2,d,d,a"),
            ("async function f() { o: for await (const a of ait('a')) { try { for (const c of it('c')) return 1 } finally { await 0; continue o } } return 2 } show(f())", "2,c,c,c"),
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
    public void AJumpOutOfAFinallyClosesWhatItLeaves(string script, string expected, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        engine.Evaluate(Prelude + script, cancellationToken: TestContext.Current.CancellationToken);
        engine.RunUntilIdle(TestContext.Current.CancellationToken);

        Assert.Equal(expected, engine.Evaluate("out", cancellationToken: TestContext.Current.CancellationToken).ToString());
    }
}
