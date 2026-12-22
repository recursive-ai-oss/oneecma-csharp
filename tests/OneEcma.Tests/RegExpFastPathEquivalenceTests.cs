namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An untouched RegExp takes direct paths in the built-ins; one with an own property takes the specification's steps. A script
/// must see the same results, lastIndex and legacy statics either way.
/// </summary>
public sealed class RegExpFastPathEquivalenceTests
{
    [Theory]
    [InlineData("/a/", "'bab aaa'")]
    [InlineData("/a/g", "'bab aaa'")]
    [InlineData("/a/y", "'aab'")]
    [InlineData("/a*/g", "'baaac'")]
    [InlineData("/x*/g", "''")]
    [InlineData("/(?=b)/g", "'abababb'")]
    [InlineData("/$/g", "'ab'")]
    [InlineData("/(\\s*)([,;])(x)?/", "'a, b;c ,;x d'")]
    [InlineData("/(?<k>\\w)=(?<v>\\d)?/g", "'a=1 b= c=3'")]
    [InlineData("/(?:(?<n>a)|(?<n>b))/g", "'abcab'")]
    [InlineData("/\\b/", "'hello big world'")]
    [InlineData("/^.*$/gm", "'one\\ntwo\\r\\n\\nthree'")]
    [InlineData("/\\u{1F600}?/gu", "'a\\u{1F600}\\u{1F600}b'")]
    [InlineData("/[\\ude00]/u", "'a\\u{1F600}b\\ude00c'")]
    [InlineData("/S+/giu", "'mi\\u017fs SS'")]
    [InlineData("/z/g", "'abc'")]
    public void DirectAndGenericPathsAgree(string regexp, string text)
    {
        const string Probe = """
            function probe(make, s) {
              const out = [];
              const seen = r => { try { out.push(r.lastIndex, RegExp.lastMatch, RegExp['$1'], RegExp.leftContext); } catch (e) { out.push(r.lastIndex, e.message); } };
              let r;
              for (const at of [0, 2]) {
                r = make(); r.lastIndex = at; out.push(r.test(s)); seen(r);
                r = make(); r.lastIndex = at; out.push(r.exec(s)); seen(r);
                r = make(); r.lastIndex = at; out.push(s.search(r)); seen(r);
                r = make(); r.lastIndex = at; out.push(s.match(r)); seen(r);
                r = make(); r.lastIndex = at; out.push(s.split(r)); seen(r);
                r = make(); r.lastIndex = at; out.push(s.split(r, 3)); seen(r);
                r = make(); r.lastIndex = at; out.push(s.replace(r, '[$&|$1|$<v>|$`]')); seen(r);
                r = make(); r.lastIndex = at; out.push(s.replace(r, (...a) => { out.push(r.lastIndex, a); return '<' + a[0] + '>'; })); seen(r);
              }
              return JSON.stringify(out);
            }
            """;
        static string Run(string source)
        {
            var engine = new ScriptEngine();
            return engine.ToDisplayString(engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken));
        }

        string Call(string make) => Probe + "probe(" + make + ", " + text + ")";
        Assert.Equal(Run(Call("() => Object.assign(" + regexp + ", { touched: 1 })")), Run(Call("() => " + regexp)));
    }
}
