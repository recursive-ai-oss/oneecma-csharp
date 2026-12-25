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
}
