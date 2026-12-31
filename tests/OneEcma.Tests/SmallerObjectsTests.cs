namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Function objects, environments, filter results and RegExp matching keep less than a straightforward layout would. No program can
/// tell.
/// </summary>
public sealed class SmallerObjectsTests
{
    private static string Run(string source, bool module = false)
    {
        var host = new InMemoryModuleHost();
        if (module)
        {
            host.Add("m", source);
            var withModules = new ScriptEngine(new ScriptEngineOptions { Host = host });
            withModules.EvaluateModule("m", TestContext.Current.CancellationToken);
            return withModules.Evaluate("String(globalThis.out)", cancellationToken: TestContext.Current.CancellationToken).AsString;
        }

        var engine = new ScriptEngine();
        return engine.Evaluate(source + "; String(out)", cancellationToken: TestContext.Current.CancellationToken).AsString;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(17)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(10000)]
    public void AFilteredArrayOfAnySizeIsWholeAndGrows(int kept)
    {
        string source = $$"""
            var src = []; for (var i = 0; i < {{kept}} * 2; i++) src.push(i);
            var r = src.filter(x => x % 2 === 0);
            var ok = r.length === {{kept}} && r.every((v, i) => v === i * 2) && Object.keys(r).length === {{kept}};
            r.push('end');
            var out = ok && r.length === {{kept}} + 1 && r[{{kept}}] === 'end';
            """;
        Assert.Equal("true", Run(source));
    }

    [Fact]
    public void AResultFromASpeciesConstructorIsWrittenAsItGoes()
    {
        const string source = """
            var made, seen = [];
            var src = [1, 2, 3, 4, 5, 6];
            src.constructor = { [Symbol.species]: function () { return made = []; } };
            var r = src.filter(x => { seen.push(made.length); return true; });
            var out = (r === made) + ' ' + seen.join();
            """;
        Assert.Equal("true 0,1,2,3,4,5", Run(source));
    }

    [Fact]
    public void NestedAndAbandonedFiltersKeepTheirOwnElements()
    {
        const string source = """
            var src = Array.from({ length: 40 }, (_, i) => i);
            var a = src.filter(x => src.filter(y => y < x).length % 2 === 0);
            try { src.filter(x => { if (x === 30) throw 1; return true; }); } catch (e) {}
            var b = src.filter(x => x > 1);
            var out = a.length + ' ' + a[19] + ' ' + b.length + ' ' + b[0] + ' ' + b[37];
            """;
        Assert.Equal("20 38 38 2 39", Run(source));
    }

    [Fact]
    public void AFilterPastTheAllocationLimitStillEndsInALimit()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 4_000_000 } });
        var e = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = new Array(100000).fill(1); for (var i = 0; i < 100; i++) s.filter(x => true)", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(LimitKind.Memory, e.Kind);
    }

    [Fact]
    public void WithAndEvalEnvironmentsResolveAsBefore()
    {
        const string source = """
            var r = [];
            function f(add) {
                var x = 'own';
                if (add) eval('var y = "added"');
                r.push(x + ':' + (typeof y));
                return add ? function () { return y; } : null;
            }
            var held = f(true); f(false); f(false);
            var g = f(true); f(false);
            function h() { eval('var z = 1'); delete z; return typeof z; }
            function w(o) { var out; with (o) { out = (function () { return p; })(); } return out; }
            var out = r.join() + '|' + held() + g() + '|' + h() + h() + '|' + w({ p: 1 }) + w({ p: 2 });
            """;
        Assert.Equal("own:string,own:undefined,own:undefined,own:string,own:undefined|addedadded|undefinedundefined|12", Run(source));
    }

    [Fact]
    public void FunctionsOfAModuleKeepTheirModuleAndTheirClassParts()
    {
        const string source = """
            const plain = () => typeof import.meta;
            function declared() { return typeof import.meta; }
            class A { #p = 'p'; static s = 's'; f = () => this.#p + typeof import.meta; m() { return super.toString.call(1); } }
            class B extends A { constructor() { super(); } m() { return super.m() + declared(); } }
            const o = { __proto__: { k() { return 'k'; } }, k() { return super.k() + plain(); } };
            const again = function () { return () => import.meta; };
            globalThis.out = plain() + declared() + new A().f() + new B().m() + o.k() + A.s + (again()() === import.meta);
            """;
        Assert.Equal("objectobjectpobject[object Number]objectkobjectstrue", Run(source, module: true));
    }

    [Theory]
    [InlineData("", "a,a|a,0")]
    [InlineData("Object.defineProperty(RegExp.prototype, 'flags', { get() { n++; return ''; } });", "a,0|a,0 n=2")]
    [InlineData("Object.defineProperty(RegExp.prototype, 'global', { get() { n++; return false; } });", "a,0|a,0 n=2")]
    [InlineData("Object.defineProperty(g, 'flags', { get() { n++; return ''; } });", "a,0|a,0 n=1")]
    public void MatchReadsFlagsWhereSomethingCouldTell(string change, string expected)
    {
        string source = $$"""
            var n = 0, g = /a/g, one = /a/;
            {{change}}
            function show(m) { return m.index === undefined ? m.join() : m[0] + ',' + m.index; }
            var out = show('aba'.match(g)) + '|' + show('aba'.match(one)) + (n ? ' n=' + n : '');
            """;
        Assert.Equal(expected, Run(source));
    }
}
