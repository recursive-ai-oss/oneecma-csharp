namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A finally block runs in the scope its try statement is written in (ECMA-262 14.15.3), also when it runs because of a return,
/// break or continue from a block further in: its names, and closures made in it, must not see that block's bindings.
/// </summary>
public sealed class FinallyScopeTests
{
    // Each script defines f and leaves what it saw in `log`.
    private static readonly string[][] Scripts =
    [
        ["function f(){ let x='o'; try { let x='i'; return x } finally { log.push(x) } } log.push(f())", "o,i"],
        ["function f(){ let r='o'; try { { let r='i'; return r } } finally { run(() => r) } } f()", "o"],
        // A closure in the finally block over a binding that a block further in also declares, reached from an await.
        ["async function f(){ let r=false; try { if (r) { r = 1 } else { let r = await 2; return r } } catch (e) { throw r=!0, e } finally { run(() => r) } } f()", "false"],
        ["function f(){ let r='o'; try { let r='i'; throw r } catch (e) { let r='c'; return e } finally { run(() => r) } } log.push(f())", "o,i"],
        ["function f(){ let x='o'; try { for (let x='i';;) return x } finally { run(() => x) } } f()", "o"],
        ["function f(){ let x='o'; try { for (const x of ['i']) return x } finally { run(() => x) } } f()", "o"],
        ["function f(){ let x='o'; try { for (const x in {i:1}) { return x } } finally { run(() => x) } } f()", "o"],
        ["function f(){ let x='o'; try { switch (1) { case 1: let x='i'; return x } } finally { run(() => x) } } f()", "o"],
        ["function f(){ let x='o'; try { try { throw 1 } catch ({x}) { return 2 } } finally { run(() => x) } } f()", "o"],
        ["function f(){ let x='o'; try { with ({x:'w'}) { return x } } finally { run(() => x); log.push(x) } } f()", "o,o"],
        ["function f(){ let x='o'; try { { let x='i'; { let y=x; return y } } } finally { run(() => x += '!'); log.push(x) } } f()", "o!,o!"],
        ["function f(){ let x='o', y='p'; try { let y='q'; try { let x='i'; return x+y } finally { run(() => x + y) } } finally { run(() => x + y) } } log.push(f())", "oq,op,iq"],
        ["function f(){ let x='o'; L: { try { { let x='i'; return x } } finally { run(() => x); break L } } return x + '.' } log.push(f())", "o,o."],
        ["function f(){ let x='o'; try { { let x='i'; return x } } finally { L: for (;;) { let x='l'; run(() => x); break L } run(() => x) } } f()", "l,o"],
        ["function f(){ let x='o'; for (let n=0;n<2;n++) { try { let x='i'; if (n) break; continue } finally { run(() => x + n) } } } f()", "o0,o1"],
        ["function f(){ let x='o'; try { { let x='i'; return x } } finally { run(() => eval('x')) } } f()", "o"],
        ["function f(){ let x='o'; try { { let x='i'; return x } } finally { run(() => class { static v = x }.v); run(() => { class C { [x](){} } return Object.getOwnPropertyNames(C.prototype)[1] }) } } f()", "o,o"],
        ["function f(){ let x='o'; try { { using u = null; let x='i'; return x } } finally { run((a = () => x) => a()) } } f()", "o"],
        ["function* f(){ let x='o'; try { { let x='i'; yield x } } finally { run(() => x) } } var g = f(); g.next(); g.return()", "o"],
        ["function* f(){ let x='o'; try { class x { [yield 1](){} } } finally { run(() => x) } } var g = f(); g.next(); g.return()", "o"],
        ["async function* f(){ let x='o'; try { { let x='i'; return x } } finally { run(() => x) } } f().next()", "o"],
    ];

    public static IEnumerable<TheoryDataRow<string, bool, string, string>> Cases()
    {
        foreach (string[] s in Scripts)
        {
            foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
            {
                // A short body stays in the tree; a long one is dropped and parsed again at the first call.
                foreach (bool dropped in new[] { false, true })
                {
                    yield return new TheoryDataRow<string, bool, string, string>(mode.ToString(), dropped, s[0], s[1]);
                    // Eval code is compiled apart from scripts.
                    yield return new TheoryDataRow<string, bool, string, string>(mode.ToString(), dropped, "(0, eval)(`" + s[0] + "`)", s[1]);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void FinallySeesItsOwnScope(string mode, bool dropped, string source, string expected)
    {
        if (dropped)
        {
            int brace = source.IndexOf("){", StringComparison.Ordinal) + 2;
            source = source[..brace] + " /*" + new string('.', 200) + "*/" + source[brace..];
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = Enum.Parse<ExecutionMode>(mode) });
        CancellationToken ct = TestContext.Current.CancellationToken;
        engine.Evaluate("var log = []; function run(g) { log.push(g()) }", cancellationToken: ct);
        engine.Evaluate(source, cancellationToken: ct);
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate("log.join()", cancellationToken: ct)));
    }
}
