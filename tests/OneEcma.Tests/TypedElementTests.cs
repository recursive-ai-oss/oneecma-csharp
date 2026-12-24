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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedArraysAtEveryEdge(bool compiled) => Check(
        """
        function get(a, k) { return a[k]; }
        function set(a, k, v) { a[k] = v; }
        var out = [];
        var kinds = [Int8Array, Uint8Array, Uint8ClampedArray, Int16Array, Uint16Array, Int32Array, Uint32Array, Float32Array, Float64Array];
        for (var n = 0; n < kinds.length; n++) {
          var a = new kinds[n](new ArrayBuffer(48), 8, 3);
          var values = [1.5, -1, 300, -129, 70000, 4294967297, NaN, -0, 1e300, Infinity, '7', true, null, undefined, 2.5];
          for (var i = 0; i < values.length; i++) { set(a, i % 3, values[i]); out.push(Object.is(get(a, i % 3), -0) ? '-0' : get(a, i % 3)); }
        }
        var t = new Int32Array([10, 20, 30]);
        var keys = [0, -0, '-0', 1, '01', '1', 1.5, -1, 3, NaN, Infinity, 4294967295, 4294967296, '1.0'];
        for (var i = 0; i < keys.length; i++) out.push(get(t, keys[i]));
        Int32Array.prototype[5] = 'proto'; Int32Array.prototype['01'] = 'p01';
        for (var i = 0; i < 2; i++) { out.push(get(t, 5), get(t, '01'), get(t, '-0')); }
        for (var i = 0; i < keys.length; i++) set(t, keys[i], i);
        out.push(Object.keys(t).join('|'), t.join('|'), t['01']);
        Object.preventExtensions(t); set(t, 0, 99); out.push(t[0]);
        var gone = new Uint8Array([1, 2, 3]); out.push(get(gone, 1)); gone.buffer.transfer(); set(gone, 1, 5); out.push(get(gone, 1), gone.length);
        var rb = new ArrayBuffer(4, { maxByteLength: 8 }), track = new Uint8Array(rb), fixed = new Uint8Array(rb, 2, 2);
        function look() { set(track, 3, 4); set(fixed, 1, 9); out.push(get(track, 3), get(track, 5), get(fixed, 1), track.length); }
        look(); rb.resize(8); look(); rb.resize(3); look(); rb.resize(4); look();
        var shared = new Int16Array(new SharedArrayBuffer(8)); set(shared, 1, -2); out.push(get(shared, 1), get(shared, 4));
        var big = new BigInt64Array(2); set(big, 0, -5n); out.push(get(big, 0)); try { set(big, 0, 1); } catch (e) { out.push(e.message); }
        try { set(new Uint8Array(1), 0, 1n); } catch (e) { out.push(e.message); }
        var f16 = new Float16Array(1); set(f16, 0, 1.337); out.push(get(f16, 0));
        var o = { valueOf() { conv.buffer.transfer(); return 1; } }, conv = new Uint8Array(2); set(conv, 0, o); out.push(get(conv, 0), conv.length);
        String(out)
        """,
        """
        1,-1,44,127,112,1,0,0,0,0,7,1,0,0,2,1,255,44,127,112,1,0,0,0,0,7,1,0,0,2,2,0,255,0,255,255,0,0,255,255,7,1,0,0,2,1,-1,300,-129,4464,1,0,0,0,0,7,1,0,0,2,1,65535,300,65407,4464,1,0,0,0,0,7,1,0,0,2,1,-1,300,-129,70000,1,0,0,0,0,7,1,0,0,2,1,4294967295,300,4294967167,70000,1,0,0,0,0,7,1,0,0,2,1.5,-1,300,-129,70000,4294967296,NaN,-0,Infinity,Infinity,7,1,0,NaN,2.5,1.5,-1,300,-129,70000,4294967297,NaN,-0,1e+300,Infinity,7,1,0,NaN,2.5,10,10,,20,,20,,,,,,,,,,p01,,,p01,,0|1|2|01|1.0,1|5|30,4,99,2,,0,9,,9,4,9,0,9,8,,,,3,9,,9,4,-2,,-5,Cannot convert 1 to a BigInt,Cannot convert a BigInt value to a number,1.3369140625,,0
        """,
        compiled);
}
