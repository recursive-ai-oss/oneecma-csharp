namespace RecursiveAI.OneEcma.Tests;

/// <summary>Typed array elements read and written by number, including every case that leaves the direct path. Both tiers must give what Node gives.</summary>
public class TypedElementTests
{
    private static void Check(string script, string expected, bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        Assert.Equal(expected, engine.Evaluate(script).AsString);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MinusZeroAsAKey(bool compiled) => Check(
        """
        function set(a, k, v) { a[k] = v; }
        var t = new Int32Array([10, 20]), out = [];
        for (var i = 0; i < 3; i++) { set(t, '-0', 1); out.push(t[0], t['-0']); set(t, -0, 2 + i); out.push(t[0]); }
        var asked = 0; set(t, '-0', { valueOf() { asked++; return 9; } });
        Reflect.set(t, '-0', 5); out.push(t[0], asked, '-0' in t, Object.keys(t).join('|'));
        String(out)
        """,
        """
        10,,2,2,,3,3,,4,4,1,false,0|1
        """,
        compiled);
}
