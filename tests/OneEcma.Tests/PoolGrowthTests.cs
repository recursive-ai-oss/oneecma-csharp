namespace RecursiveAI.OneEcma.Tests;

/// <summary>Lists of finished frames and environments grow with recursion, and closures share their first values until one changes.</summary>
public sealed class PoolGrowthTests
{
    private static string Run(string source)
    {
        var engine = new ScriptEngine();
        return engine.ToDisplayString(engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RecursionPastEverySizeOfTheFreeListsKeepsEachCallsValues()
    {
        const string source = """
            function sum(n) { let a = n, b = n * 2; if (n === 0) return 0; const r = sum(n - 1); if (a !== n || b !== n * 2) throw 1; return r + a; }
            function fail(n) { let v = n; if (n === 0) throw v; try { fail(n - 1); } finally { if (v !== n) throw 'mixed'; } }
            const out = [];
            for (const depth of [1, 3, 4, 5, 9, 33, 70, 200, 2, 100]) {
                try { fail(depth); } catch (e) { out.push(e); }
                out.push(sum(depth), sum(depth));
            }
            out.join()
            """;
        int[] depths = [1, 3, 4, 5, 9, 33, 70, 200, 2, 100];
        Assert.Equal(string.Join(',', depths.SelectMany(d => new[] { 0, d * (d + 1) / 2, d * (d + 1) / 2 })), Run(source));
    }

    [Fact]
    public void ClosuresOfOneFunctionStayApartWhenOneChanges()
    {
        const string source = """
            const make = () => function f(x) {};
            const a = make(), b = make(), c = make(), d = make(), e = make();
            a.prototype.p = 1;
            Object.defineProperty(b, 'name', { value: 'renamed' });
            delete c.length;
            d.prototype = 7;
            e.extra = 2;
            const fresh = make();
            [a.prototype.p, b.name, b.length, c.length, c.name, d.prototype, e.extra, e.name, e.prototype.constructor === e,
             fresh.name, fresh.length, fresh.prototype.p, typeof fresh.prototype, Object.getOwnPropertyNames(fresh).join(' ')].join()
            """;
        Assert.Equal("1,renamed,1,0,f,7,2,f,true,f,1,,object,length name prototype", Run(source));
    }
}
