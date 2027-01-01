namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Operations that both tiers answer in one step when the value allows it: the answer must be the one the general path gives,
/// for every kind of value. The values of <c>document.all</c>'s kind are in <see cref="HtmlDdaPlatformTests"/>.
/// </summary>
public class CheapOperationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each function is run often enough to be compiled; its answer for every value must not change on the way.
    private const string Each = "function each(f, values) { var out = []; for (var i = 0; i < values.length; i++) { var r; for (var j = 0; j < 5; j++) r = f(values[i]); out.push(r); } return out.join(); }";

    private static void Check(string source, string expected)
    {
        foreach ((ExecutionMode mode, int threshold) in new[] { (ExecutionMode.Fast, 0), (ExecutionMode.Fast, 1), (ExecutionMode.Fast, 3), (ExecutionMode.Friendly, 0) })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileHotCode = threshold > 0, CompileThreshold = threshold });
            Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(Each + source, cancellationToken: Ct)));
        }
    }

    [Fact]
    public void LengthOfEveryKindOfValue() => Check(
        """
        class Sub extends Array {}
        var sparse = []; sparse.length = 4294967295;
        var shrunk = [1, 2, 3]; shrunk.length = 1;
        var args = (function () { return arguments })(1, 2);
        var changed = (function () { arguments.length = 7; return arguments })(1);
        var strictArgs = (function () { 'use strict'; return arguments })(1, 2, 3);
        var traps = 0;
        each(function (x) { return x.length; }, [
            [1, 2], [], sparse, shrunk, Object.freeze([1]), Sub.from([1, 2, 3]), Array.prototype, new Uint8Array(3), args, changed, strictArgs,
            new Proxy([1, 2], {}), new Proxy([], { get: function (t, k) { return k === 'length' ? 'trapped' : t[k]; } }),
            { get length() { return 'getter'; } }, Object.create({ length: 'inherited' }), Object.create([1, 2, 3, 4]), Object.create(Array.prototype),
            { length: 'own' }, {}, 'abc', 'ab' + 'cd', new String('ab'), function (a, b) {}, 5, true,
        ]) + ';' + each(function (x) { try { return x.length; } catch (e) { return e.message; } }, [null, undefined])
        """,
        "2,0,4294967295,1,1,3,0,3,2,7,3,2,trapped,getter,inherited,4,0,own,,3,4,2,2,,;Cannot read properties of null (reading 'length'),Cannot read properties of undefined (reading 'length')");

    // Every kind of value the engine has without a host: the object of document.all's kind is in HtmlDdaPlatformTests.
    private const string Values = "[undefined, null, true, false, 0, -0, NaN, 1.5, '', 'a', 'a' + 'b', Symbol(), 0n, 1n, {}, [], function () {}, class {}, new Proxy(function () {}, {}), new Proxy({}, {}), Math.max.bind(null), new String(''), new Boolean(false), Object.create(null)]";

    [Theory]
    [InlineData("undefined", "undefined")]
    [InlineData("object", "null,{},[],proxy,string,boolean,bare")]
    [InlineData("boolean", "true,false")]
    [InlineData("number", "0,-0,NaN,1.5")]
    [InlineData("string", "empty,a,ab")]
    [InlineData("symbol", "symbol")]
    [InlineData("bigint", "0n,1n")]
    [InlineData("function", "function,class,callableProxy,bound")]
    [InlineData("nope", "")]
    [InlineData("Number", "")]
    public void TypeofComparedWithAWord(string word, string expected)
    {
        const string Names = "var names = ['undefined','null','true','false','0','-0','NaN','1.5','empty','a','ab','symbol','0n','1n','{}','[]','function','class','callableProxy','proxy','bound','string','boolean','bare'];";
        string[] tests =
        [
            "typeof x === 'W'", "typeof x == 'W'", "'W' === typeof x", "\"W\" == typeof x", "!(typeof x !== 'W')", "!('W' != typeof x)",
            "'W' === typeof [x][0]", "'W' == typeof ({ p: x }).p", "typeof x === 'W' ? true : false",
        ];
        var forms = new List<string>();
        foreach (string test in tests)
        {
            string t = test.Replace("W", word, StringComparison.Ordinal);
            forms.Add("each(function (x) { return " + t + "; }, " + Values + ")");
            forms.Add("each(function (x) { if (" + t + ") return true; return false; }, " + Values + ")");
        }

        Check(
            Names + "var rows = [" + string.Join(",", forms) + "].map(function (r) { return r.split(',').map(function (b, i) { return b === 'true' ? names[i] : null; }).filter(Boolean).join(); });"
                + "rows.every(function (r) { return r === rows[0]; }) ? rows[0] : rows.join(';')",
            expected);
    }

    [Fact]
    public void TypeofInLargerExpressions() => Check(
        """
        var a = [each(function (x) { return (x === 1 ? 'number' : 'string') === typeof x; }, [1, 2, 'a']),
            each(function (x) { return 'string' === typeof (x || 'd'); }, [0, 1, 'a']),
            each(function (x) { return 'x' + 'y' === typeof x; }, ['a']),
            each(function (x) { return 'string'.length === typeof x; }, ['a']),
            each(function (x) { return typeof typeof x === 'string'; }, [1]),
            each(function (x) { return 'number' === typeof x[0] && 'string' == typeof x.a.b; }, [{ 0: 1, a: { b: '' } }]),
            each(function (x) { switch (typeof x) { case 'number': return 'n'; default: return 'd'; } }, [1, 'a']),
            each(function (x) { return typeof undeclared === 'undefined' && 'undefined' == typeof alsoUndeclared; }, [1]),
            each(function (x) { try { return 'undefined' === typeof x.p; } catch (e) { return e.message; } }, [null])];
        a.join(';')
        """,
        "true,false,true;true,false,true;false;false;true;true;n,d;true;Cannot read properties of null (reading 'p')");

    // Compiled code is shared by functions with the same bytecode, which holds neither names nor strings.
    [Fact]
    public void FunctionsThatDifferOnlyInANameOrAWordKeepTheirOwnAnswers() => Check(
        """
        var a = [1, 2]; a.size = 'size'; a.lengtx = 'x';
        [each(function (x) { return x.length; }, [a]), each(function (x) { return x.size; }, [a]), each(function (x) { return x.lengtx; }, [a]),
            each(function (x) { return typeof x === 'number'; }, [1, 's']), each(function (x) { return typeof x === 'string'; }, [1, 's']),
            each(function (x) { return typeof x === 'nope'; }, [1, 's']), each(function (x) { return typeof x === 'a longer word than a type has'; }, [1, 's']),
            each(function (x) { return 'object' == typeof x; }, [null, 's']), each(function (x) { return 'string' == typeof x; }, [null, 's'])].join(';')
        """,
        "2;size;x;true,false;false,true;false,false;false,false;true,false;false,true");

    [Fact]
    public void TruthAndEqualityWithNullOfEveryKindOfValue()
    {
        const string Tested = "[undefined, null, true, false, 0, -0, NaN, 1.5, '', 'a', ('a' + 'b').slice(2), Symbol(), 0n, 1n, {}, [], function () {}, new Proxy({}, {}), new Boolean(false)]";
        const string Falsy = "false,false,true,false,false,false,false,true,false,true,false,true,false,true,true,true,true,true,true";
        const string Nullish = "true,true,false,false,false,false,false,false,false,false,false,false,false,false,false,false,false,false,false";
        const string NotNullish = "false,false,true,true,true,true,true,true,true,true,true,true,true,true,true,true,true,true,true";
        (string Test, string Expected)[] tests =
        [
            ("!!x", Falsy), ("x ? true : false", Falsy), ("!x === false", Falsy),
            ("x == null", Nullish), ("null == x", Nullish), ("x == undefined", Nullish), ("void 0 == x", Nullish),
            ("x != null", NotNullish), ("null != x", NotNullish), ("x != void 0", NotNullish),
        ];
        foreach ((string test, string expected) in tests)
        {
            Check("each(function (x) { return " + test + "; }, " + Tested + ")", expected);
            Check("each(function (x) { if (" + test + ") return true; return false; }, " + Tested + ")", expected);
        }
    }
}

/// <summary><c>Object.prototype.toString</c> keeps the texts of common tags; kept or built, the text is the same.</summary>
public class ObjectTagTextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheTextIsTheTagInBrackets()
    {
        var engine = new ScriptEngine();
        Assert.Equal(
            "Undefined,Null,Object,Array,Function,String,Number,Boolean,Date,RegExp,Error,Arguments,Map,Set,WeakMap,WeakSet,Promise,Symbol,BigInt,Array,Mine,Object,",
            engine.ToDisplayString(engine.Evaluate(
                """
                [undefined, null, {}, [], function () {}, '', 1, true, new Date(0), /a/, new Error(), (function () { return arguments })(),
                    new Map(), new Set(), new WeakMap(), new WeakSet(), Promise.resolve(), Symbol(), 1n,
                    { [Symbol.toStringTag]: ['Arr', 'ay'].join('') }, { [Symbol.toStringTag]: 'Mine' }, { [Symbol.toStringTag]: 1 }, { [Symbol.toStringTag]: '' }]
                    .map(function (v) { var s = Object.prototype.toString.call(v); if (s.slice(0, 8) !== '[object ' || s.slice(-1) !== ']') throw s; return s.slice(8, -1); }).join()
                """, cancellationToken: Ct)));
    }
}
