namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Logical assignment (<c>||=</c>, <c>&amp;&amp;=</c>, <c>??=</c>) as a statement on bindings that live in the frame must leave the operand
/// stack balanced on both of its paths, in both execution modes.
/// </summary>
public sealed class LogicalAssignmentModeTests
{
    public static IEnumerable<TheoryDataRow<string, string>> Cases()
    {
        (string Source, string Expected)[] cases =
        [
            ("function f(){ let c=false; for (var i=0;i<2;i++){ c ||= i; } return c; } f()", "1"),
            ("function f(){ let c=false; for (let i=0;i<2;i++){ c ||= i; } return c; } f()", "1"),
            ("function f(){ let c=true; for (let i=0;i<3;i++){ c &&= i + 1; } return c; } f()", "3"),
            ("function f(){ let c=null; for (let i=0;i<3;i++){ c ??= i + 5; } return c; } f()", "5"),
            ("function f(){ var c; for (var i=0;i<4;i++){ c ??= i; c ||= 9; c &&= c + 1; } return c; } f()", "13"),
            ("function f(v){ let change=false; for (let i=0;i<2;i++){ change ||= v[i] > 0; } return change; } f([0,1])", "true"),
            ("function f(){ let a=0, b=1, n=0; for (let i=0;i<5;i++){ { let t = i; a ||= t; b &&= t; n += (a||0) + (b||0); } } return n + ':' + a + ':' + b; } f()", "4:1:0"),
            ("function f(){ let c=0; const g = () => { c ||= 4; }; for (let i=0;i<3;i++){ g(); c ||= 7; } return c; } f()", "4"),
            ("function* g(){ let c=0; for (let i=0;i<3;i++){ c ||= i; yield c; } } [...g()].join()", "0,1,1"),
            ("function f(){ let o = {x:0}; let c = 0; for (let i=0;i<3;i++){ o.x ||= i; c ||= i; } return o.x + ':' + c; } f()", "1:1"),
            ("function f(){ let c = 0; let r = []; for (let i=0;i<3;i++){ r.push(c ||= i); } return r.join(); } f()", "0,1,1"),
        ];
        foreach ((string src, string expected) in cases)
        {
            foreach (string mode in new[] { "Fast", "Friendly" })
            {
                yield return new TheoryDataRow<string, string>(mode + "|" + src, expected);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ResultIsTheSameInBothModes(string modeAndSource, string expected)
    {
        int bar = modeAndSource.IndexOf('|', StringComparison.Ordinal);
        var mode = modeAndSource[..bar] == "Fast" ? ExecutionMode.Fast : ExecutionMode.Friendly;
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        JsValue v = engine.Evaluate(modeAndSource[(bar + 1)..], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected, engine.ToDisplayString(v));
    }
}
