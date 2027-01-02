namespace RecursiveAI.OneEcma.Tests;

/// <summary>Shared layouts, shared names and direct number text do not change what JSON reads or writes.</summary>
public sealed class JsonShortcutTests
{
    [Theory]
    [InlineData("JSON.stringify([0, -0, 7, -7, 2147483647, 2147483648, -2147483648, 1.5, 1e21, NaN, Infinity])", "[0,0,7,-7,2147483647,2147483648,-2147483648,1.5,1e+21,null,null]")]
    [InlineData("JSON.stringify(JSON.parse('[0,-0,12,-12,999999999999999,1000000000000000,12345678901234567890,1.25e2,0.5]'))", "[0,0,12,-12,999999999999999,1000000000000000,12345678901234567000,125,0.5]")]
    [InlineData("String(Object.is(JSON.parse('-0'), -0))", "true")]
    [InlineData("var a = [{p:1,q:2},{p:3,q:4}]; Object.defineProperty(a[1], 'q', { enumerable: false }); JSON.stringify(a)", "[{\"p\":1,\"q\":2},{\"p\":3}]")]
    [InlineData("var b = {p:2}; var a = [{p:1, toJSON() { b.z = 3; return 'x'; }}, b, {p:4}]; JSON.stringify(a)", "[\"x\",{\"p\":2,\"z\":3},{\"p\":4}]")]
    [InlineData("JSON.stringify(JSON.parse('[{\"a\":1,\"a\":2,\"__proto__\":3,\"1\":4},{\"a\":5}]'))", "[{\"1\":4,\"a\":2,\"__proto__\":3},{\"a\":5}]")]
    [InlineData("JSON.stringify(['plain', 'q\"b\\\\', '\\u0001\\n', '\\ud800', '\\ud83d\\ude00'])", "[\"plain\",\"q\\\"b\\\\\",\"\\u0001\\n\",\"\\ud800\",\"\ud83d\ude00\"]")]
    [InlineData("try { JSON.parse('\"a\\tb\"') } catch (e) { e.message }", "Bad control character in string literal in JSON at position 2 (line 1 column 3)")]
    [InlineData("JSON.stringify(JSON.parse('[{\"ab\":1,\"c\":2},{\"a\":3},{\"abc\":4},{\"ab\":5,\"c\":6},{\"c\":7,\"ab\":8},{\"ab\" : 9,\"c\":{\"ab\":0}}]'))", "[{\"ab\":1,\"c\":2},{\"a\":3},{\"abc\":4},{\"ab\":5,\"c\":6},{\"c\":7,\"ab\":8},{\"ab\":9,\"c\":{\"ab\":0}}]")]
    [InlineData("var x = {}; x['a\"b'] = 1; var r; try { JSON.parse('{\"a\"b\":1}'); r = 'read' } catch (e) { r = e.name } r", "SyntaxError")]
    [InlineData("var x = {}; x['a\\\\b'] = 1; JSON.stringify(Object.keys(JSON.parse('{\"a\\\\b\":2}')))", "[\"a\\b\"]")]
    [InlineData("var x = {}; x['a\\nb'] = 1; var r; try { JSON.parse('{\"a\\nb\":1}'); r = 'read' } catch (e) { r = e.name } r", "SyntaxError")]
    [InlineData("var x = {}; x.key = 1; var r; try { JSON.parse('{\"key'); r = 'read' } catch (e) { r = e.name } r", "SyntaxError")]
    [InlineData("var o = { a: { toJSON() { delete o.b; return 1 } }, b: 2, c: 3 }; JSON.stringify(o)", "{\"a\":1,\"c\":3}")]
    [InlineData("var o = { a: 1, b: 2 }; JSON.stringify(o, function (k, v) { if (k === 'a') { this.b = 9; this.d = 4 } return v })", "{\"a\":1,\"b\":9}")]
    [InlineData("var o = { a: 1, b: 2 }; JSON.stringify(o, function (k, v) { if (k === 'a') Object.defineProperty(this, 'b', { get() { return 'got' }, enumerable: false }); return v })", "{\"a\":1,\"b\":\"got\"}")]
    [InlineData("var a = [{ toJSON() { a[1] = 'x'; delete a[2]; return 0 } }, 'y', 'z']; JSON.stringify(a)", "[0,\"x\",null]")]
    [InlineData("Array.prototype[1] = 'up'; var s = JSON.stringify([0, , 2]); delete Array.prototype[1]; s", "[0,\"up\",2]")]
    [InlineData("var k = 'n'.repeat(65), x = {}; x[k] = 1; var s = '[{\"' + k + '\":2},{\"' + k + '\":3}]'; String(JSON.stringify(JSON.parse(s)) === s)", "true")]
    public void BehavesAsBefore(string source, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).AsString);
}
