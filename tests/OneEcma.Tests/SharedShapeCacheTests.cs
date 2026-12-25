namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A property site that has learnt where an ordinary object has a property must not give that answer for an object of the same shape
/// that holds the property elsewhere, or answers reads and writes itself. Each script gives what Node gives, in both tiers.
/// </summary>
public class SharedShapeCacheTests
{
    private static void Check(string script, string expected, bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        Assert.Equal(expected, engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).AsString);
    }

    // `a` reads through the site after ordinary objects of its prototype have taught it where the property is.
    private const string Twice = "var r; for (var i = 0; i < 3; i++) r = [f(o), f(o), f(q), f(a)]; String(r)";

    [Theory]
    [InlineData("var p={length:3},o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf([1,2,3,4,5],p);function f(x){return x.length}", "3,3,3,5")]
    [InlineData("var p={length:3},o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf([1,2,3,4,5],p);function f(x){var {length:n}=x;return n}", "3,3,3,5")]
    [InlineData("var p={length:()=>'p'},o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf([],p);function f(x){try{return x.length()}catch(e){return e.name}}", "p,p,p,TypeError")]
    [InlineData("var p={0:'p'},o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf([7],p);function f(x){var {'0':v}=x;return v}", "p,p,p,7")]
    [InlineData("var p={0:'p'},o=Object.create(p),q=Object.create(p);Object.defineProperty(o,'length',{value:3});var a=Object.setPrototypeOf(new String('abc'),p);function f(x){var {'0':v}=x;return v}", "p,p,p,a")]
    [InlineData("var p=Object.setPrototypeOf({NaN:'n',Infinity:'i'},Int8Array.prototype),o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf(new Int8Array(2),p);function f(x){return x.NaN+'/'+x.Infinity}", "n/i,n/i,n/i,undefined/undefined")]
    [InlineData("var p={length:3},o=Object.create(p),q=Object.create(p);q.x=1;var a=Object.setPrototypeOf((function(){return arguments})(1,2),p);function f(x){return x.length+':'+('length' in x)+':'+(1 in x)}", "3:true:false,3:true:false,3:true:false,2:true:true")]
    public void AReadDoesNotAnswerForAnotherKindOfObject(string setup, string expected)
    {
        Check(setup + ";" + Twice, expected, compiled: false);
        Check(setup + ";" + Twice, expected, compiled: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnArraysLengthIsWrittenPastAnInheritedSetter(bool compiled) => Check(
        """
        var seen = 0, p = { set length(v) { seen++; } }, o = Object.create(p), a = Object.setPrototypeOf([1, 2, 3], p);
        function f(x) { x.length = 1; }
        for (var i = 0; i < 3; i++) f(o);
        f(a);
        String([seen, a.length])
        """,
        "3,1",
        compiled);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMappedArgumentIsReadFromItsParameter(bool compiled) => Check(
        """
        function f(a) { a = 2; var v; for (var i = 0; i < 3; i++) ({ '0': v } = arguments); return v; }
        String([f(1), f(1)])
        """,
        "2,2",
        compiled);

    // The engine formats the stack of its own errors when it is first read, so a site must not read or write their slots directly.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnErrorsStackIsNotReadOrWrittenAsAPlainSlot(bool compiled) => Check(
        """
        function thrown() { try { null.x; } catch (e) { return e; } }
        function read(x) { return x.stack.split('\n')[0]; }
        function write(x) { x.stack = 'mine'; return x.stack; }
        var out = [];
        for (var i = 0; i < 3; i++) {
          var e = thrown();
          var o = Object.create(TypeError.prototype, { message: { value: '', writable: true, configurable: true }, stack: { value: 'fake', writable: true, configurable: true } });
          read(o); read(o); e.message = 'changed';
          out.push(read(e));
          write(o); write(o); out.push(write(thrown()), write(new RangeError('r')), write(Object.setPrototypeOf(new Error(), Array.prototype)));
          var k = 'stack', f = thrown(); f[k] = 'element'; out.push(f.stack);
          var g = thrown(); delete g.stack; g.stack = 'again'; out.push(g.stack);
          var h = thrown(); Object.assign(h, { stack: 'assigned' }); out.push(h.stack);
        }
        String(out.slice(-7))
        """,
        "TypeError: changed,mine,mine,mine,element,again,assigned",
        compiled);
}
