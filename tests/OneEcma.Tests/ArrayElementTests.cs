namespace RecursiveAI.OneEcma.Tests;

/// <summary>Array elements written out of order, read where there is none, and what the prototype chain has to say about either. Both tiers must give what Node gives.</summary>
public class ArrayElementTests
{
    private static void Check(string script, string expected, bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        Assert.Equal(expected, engine.Evaluate(script).AsString);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArraysFilledOutOfOrder(bool compiled) => Check(
        """
        function get(a, k) { return a[k]; }
        function set(a, k, v) { a[k] = v; }
        function strictSet(a, k, v) { 'use strict'; try { a[k] = v; return 'ok'; } catch (e) { return e.constructor.name + ':' + e.message; } }
        function show(a) { var k = Object.keys(a); return a.length + '[' + k.join('|') + ']' + a.join('|'); }
        var out = [];
        for (var n = 0; n < 2; n++) {
          var a = []; for (var i = 40; i >= 0; i -= 2) set(a, i, i); out.push(show(a));
          for (var i = 39; i >= 0; i -= 2) set(a, i, -i); out.push(show(a));
          var b = []; set(b, 127, 1); set(b, 1000, 2); set(b, 3, 3); out.push(show(b), get(b, 0), get(b, 127), get(b, 128), get(b, 5000));
          var c = new Array(8); set(c, 6, 6); set(c, 2, 2); out.push(show(c), 3 in c, get(c, 3), get(c, 8), get(c, -1), get(c, '01'), get(c, '-0'), get(c, -0), get(c, 4294967295), get(c, 1.5));
          set(c, '01', 'a'); set(c, '-0', 'b'); set(c, -0, 'z'); set(c, 4294967295, 'm'); out.push(show(c), get(c, '01'), get(c, '-0'), get(c, 4294967295));
          delete c[2]; out.push(2 in c, get(c, 2)); set(c, 2, 22); out.push(show(c));
        }
        var frozen = []; set(frozen, 5, 5); Object.freeze(frozen); out.push(strictSet(frozen, 2, 1), strictSet(frozen, 9, 1), get(frozen, 2), show(frozen));
        var closed = []; set(closed, 5, 5); Object.preventExtensions(closed); set(closed, 2, 1); out.push(strictSet(closed, 2, 1), strictSet(closed, 5, 6), show(closed));
        var fixedLength = []; set(fixedLength, 5, 5); Object.defineProperty(fixedLength, 'length', { writable: false }); set(fixedLength, 2, 2); set(fixedLength, 9, 9); out.push(strictSet(fixedLength, 9, 1).split(':')[0], show(fixedLength));
        var h = []; set(h, 10, 10);
        Object.defineProperty(Array.prototype, 3, { configurable: true, get() { return 'got' + this.length; }, set(v) { out.push('setter ' + v); } });
        set(h, 3, 'x'); out.push(get(h, 3), get(h, 4), get(h, 99), 3 in h, show(h));
        delete Array.prototype[3];
        Object.prototype[4] = 'from object'; out.push(get(h, 4), get(h, 99)); set(h, 4, 'own'); out.push(get(h, 4)); delete Object.prototype[4];
        Object.defineProperty(Object.prototype, 6, { configurable: true, value: 'ro', writable: false }); out.push(strictSet(h, 6, 1), get(h, 6)); delete Object.prototype[6];
        var asked = [];
        Object.setPrototypeOf(h, new Proxy(Array.prototype, { get(t, k, r) { asked.push('get ' + String(k)); return Reflect.get(t, k, r); }, set(t, k, v, r) { asked.push('set ' + String(k)); return Reflect.set(t, k, v, r); } }));
        set(h, 7, 7); out.push(get(h, 8), get(h, 50), get(h, 7), asked.join());
        var ta = []; set(ta, 9, 9); Object.setPrototypeOf(ta, new Int8Array(3)); out.push(get(ta, 1), get(ta, 4)); set(ta, 1, 'own'); out.push(get(ta, 1));
        var down = new Array(); for (var i = 300; i >= 0; --i) set(down, i, i); out.push(down.length, get(down, 0) + get(down, 150) + get(down, 300), get(down, 301), Object.keys(down).length);
        String(out)
        """,
        """
        41[0|2|4|6|8|10|12|14|16|18|20|22|24|26|28|30|32|34|36|38|40]0||2||4||6||8||10||12||14||16||18||20||22||24||26||28||30||32||34||36||38||40,41[0|1|2|3|4|5|6|7|8|9|10|11|12|13|14|15|16|17|18|19|20|21|22|23|24|25|26|27|28|29|30|31|32|33|34|35|36|37|38|39|40]0|-1|2|-3|4|-5|6|-7|8|-9|10|-11|12|-13|14|-15|16|-17|18|-19|20|-21|22|-23|24|-25|26|-27|28|-29|30|-31|32|-33|34|-35|36|-37|38|-39|40,1001[3|127|1000]|||3||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||1|||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||2,,1,,,8[2|6]||2||||6|,false,,,,,,,,,8[0|2|6|01|-0|4294967295]z||2||||6|,a,b,m,false,,8[0|2|6|01|-0|4294967295]z||22||||6|,41[0|2|4|6|8|10|12|14|16|18|20|22|24|26|28|30|32|34|36|38|40]0||2||4||6||8||10||12||14||16||18||20||22||24||26||28||30||32||34||36||38||40,41[0|1|2|3|4|5|6|7|8|9|10|11|12|13|14|15|16|17|18|19|20|21|22|23|24|25|26|27|28|29|30|31|32|33|34|35|36|37|38|39|40]0|-1|2|-3|4|-5|6|-7|8|-9|10|-11|12|-13|14|-15|16|-17|18|-19|20|-21|22|-23|24|-25|26|-27|28|-29|30|-31|32|-33|34|-35|36|-37|38|-39|40,1001[3|127|1000]|||3||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||1|||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||||2,,1,,,8[2|6]||2||||6|,false,,,,,,,,,8[0|2|6|01|-0|4294967295]z||2||||6|,a,b,m,false,,8[0|2|6|01|-0|4294967295]z||22||||6|,TypeError:Cannot add property 2, object is not extensible,TypeError:Cannot add property 9, object is not extensible,,6[5]|||||5,TypeError:Cannot add property 2, object is not extensible,ok,6[5]|||||6,TypeError,6[2|5]||2|||5,setter x,got11,,,true,11[10]|||got11|||||||10,from object,,own,TypeError:Cannot assign to read only property '6' of object '[object Array]',ro,,,7,set 7,get 8,get 50,0,,own,301,450,,301
        """,
        compiled);
}
