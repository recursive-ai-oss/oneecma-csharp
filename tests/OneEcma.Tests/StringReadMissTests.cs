namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An index past the end of a string primitive is answered without a lookup when no prototype could hold it, and a property of a
/// string being built is read without copying it. Neither may change a result or what the script is charged.
/// </summary>
public sealed class StringReadMissTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Reads through a primitive and a rope of length 30, at its end, far past it, and at a key that is no array index.
    private const string Read = """
        const rope = 'abcdefghijklmno'.concat('') + 'abcdefghijklmno';
        const read = () => ['ab', rope].map(s => [2, 30, 5000, -1, 1.5].map(k => String(s[k])).join()).join('|');
        const out = [];
        for (let i = 0; i < 3; i++) out.push(read());

        """;

    [Theory]
    [InlineData("", "undefined")]
    [InlineData("String.prototype[30] = 'x';", "x")]
    [InlineData("Object.prototype[30] = 'x';", "x")]
    [InlineData("Object.defineProperty(String.prototype, 30, { get() { 'use strict'; return typeof this; } });", "string")]
    [InlineData("Object.defineProperty(Object.prototype, 30, { get() { return 'got'; }, configurable: true });", "got")]
    [InlineData("Object.setPrototypeOf(String.prototype, { 30: 'x' });", "x")]
    [InlineData("Object.setPrototypeOf(String.prototype, Object.create({ 30: 'x' }));", "x")]
    [InlineData("Object.setPrototypeOf(String.prototype, new Proxy({}, { get: (t, k) => k === '30' ? 'trapped' : undefined }));", "trapped")]
    [InlineData("Object.setPrototypeOf(String.prototype, ['x'].concat(Array(29), 'y'));", "y")]
    [InlineData("Object.setPrototypeOf(String.prototype, null); String.prototype[30] = 'x';", "x")]
    [InlineData("String.prototype[30] = 'x'; delete String.prototype[30];", "undefined")]
    public void AnIndexOnThePrototypesIsFound(string setup, string at30)
    {
        foreach (bool compiled in new[] { false, true })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
            string result = engine.Evaluate(setup + Read + "out[2]", cancellationToken: Ct).ToString()!;
            string[] both = result.Split('|');
            Assert.Equal("undefined," + at30, string.Join(',', both[0].Split(',')[..2]));
            Assert.Equal("c," + at30, string.Join(',', both[1].Split(',')[..2]));
        }
    }

    [Fact]
    public void APrototypeChangedBetweenReadsIsSeen()
    {
        foreach (bool compiled in new[] { false, true })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
            const string Script = """
                const read = () => 'ab'[7];
                const seen = [read()];
                String.prototype[7] = 's'; seen.push(read()); delete String.prototype[7];
                seen.push(read());
                Object.prototype[7] = 'o'; seen.push(read()); delete Object.prototype[7];
                seen.push(read());
                seen.map(String).join()
                """;
            Assert.Equal("undefined,s,undefined,o,undefined", engine.Evaluate(Script, cancellationToken: Ct).ToString());
        }
    }

    [Fact]
    public void PropertiesOfARopeAreThoseOfTheString()
    {
        const string Script = """
            const half = 'abcdefghij'.repeat(200);
            const rope = () => half + half;
            String.prototype.extra = function () { 'use strict'; return this.length; };
            [rope().length, rope()['length'], rope()['3999'], rope()['4000'], rope().extra(), rope()['extra'](), rope().missing,
             rope()['charAt'](13), rope() === half, rope() !== half + half, half + half === rope(), rope() == 'x'].map(String).join()
            """;
        Assert.Equal("4000,4000,j,undefined,4000,4000,undefined,d,false,false,true,false", new ScriptEngine().Evaluate(Script, cancellationToken: Ct).ToString());
    }

    // Each of these needs no character of the string it builds, and each is charged for all of them.
    [Theory]
    [InlineData("s[s.length]")]
    [InlineData("s.missing")]
    [InlineData("s['charAt']")]
    [InlineData("s === ''")]
    [InlineData("'' != s")]
    public void ARopeIsStillBilledAsAFlatString(string read)
    {
        // 200 strings of 100,000 characters and more, two bytes each: 40 MB billed, far past 16 MiB.
        string script = "const a = 'x'.repeat(100000); let r; for (let i = 0; i < 200; i++) { const s = a + i; r = " + read + "; } 'done'";
        var limits = new EngineLimits { MaxAllocatedBytes = 16 << 20 };
        var limit = Assert.Throws<JsLimitException>(() => new ScriptEngine(new ScriptEngineOptions { Limits = limits }).Evaluate(script, cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);

        var engine = new ScriptEngine();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("done", engine.Evaluate(script, cancellationToken: Ct).ToString());
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 8 << 20);
    }

    // s and u are ropes, t is flat, and no two have the same length. The first of these need a length at most, the last ones the characters.
    [Theory]
    [InlineData("s === ''", "false", false)]
    [InlineData("'' != s", "true", false)]
    [InlineData("s == 'a text of thirty characters.'", "false", false)]
    [InlineData("s === t", "false", false)]
    [InlineData("t !== s", "true", false)]
    [InlineData("s === u", "false", false)]
    [InlineData("s == t", "false", false)]
    [InlineData("s != u", "true", false)]
    [InlineData("s === i", "false", false)]
    [InlineData("s == null", "false", false)]
    [InlineData("s ? 1 : 2", "1", false)]
    [InlineData("!s", "false", false)]
    [InlineData("typeof s === 'string'", "true", false)]
    [InlineData("('' + s).length === s.length", "true", false)]
    [InlineData("(s + u).length > s.length", "true", false)]
    [InlineData("(() => { switch (s) { case '': return 1; case 'b': return 2; case 'a text of thirty characters.': return 3; } return 4; })()", "4", false)]
    [InlineData("(() => { switch (s) { case 'b': return 1; case t: return 2; case 'c': return 3; case u: return 4; case i: return 5; default: return 6; } })()", "6", false)]
    [InlineData("s === s", "true", true)]
    [InlineData("s < u", "false", true)]
    public void CompiledCodeCopiesARopeOnlyWhenTheInterpreterDoes(string expression, string expected, bool copies)
    {
        string script = "const f = (s, t, u, i) => " + expression + "; const a = 'x'.repeat(100000), b = 'b'.repeat(150000), t = 'x'.repeat(100001); let r;"
            + "for (let i = 0; i < 200; i++) r = f(a + (i + 1000), t, b + i, i); r";
        (string interpreted, long interpretedBytes) = Run(false);
        (string compiled, long compiledBytes) = Run(true);

        Assert.StartsWith(expected + " ", interpreted, StringComparison.Ordinal);
        Assert.Equal(interpreted, compiled);

        // 200 ropes of 200 KB: 40 MB when each is copied.
        Assert.Equal(copies, interpretedBytes > 32 << 20);
        Assert.Equal(copies, compiledBytes > 32 << 20);

        (string, long) Run(bool compile)
        {
            const long Fuel = 100_000_000;
            var limits = new EngineLimits { Fuel = Fuel, MaxAllocatedBytes = long.MaxValue };
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compile, CompileThreshold = compile ? 1 : 0 });
            long before = GC.GetAllocatedBytesForCurrentThread();
            string value = engine.Evaluate(script, cancellationToken: Ct).ToString()!;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            return ($"{value} billed {engine.AgentInternal.Allocated} steps {Fuel - engine.AgentInternal.FuelRemaining}", bytes);
        }
    }

    // A rope is billed at the first case and copied at the first label of its length. A limit stops the script where it does when interpreted.
    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123", 2)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0124", 3)]
    [InlineData("abcdefghijklmnopqrstuvwxyz01234567", 0)]
    [InlineData("abcdefghijklmnopqrstuvwxyz01", 0)]
    public void ASwitchOnARopeTakesTheCaseOfItsText(string text, int taken)
    {
        string script = "const f = s => { switch (s) { case 'b': return 1; case 'abcdefghijklmnopqrstuvwxyz0123': return 2; case 'abcdefghijklmnopqrstuvwxyz0124': return 3; } return 0; };"
            + "const half = '" + text[..15] + "'.repeat(1), rest = '" + text[15..] + "'; let r = ''; for (let i = 0; i < 3; i++) { const s = half + rest; r += f(s) + '' + f(s) + (s === '" + text + "') + ' '; } r";
        string each = $"{taken}{taken}true ";
        for (long bytes = 0; bytes <= 2000; bytes += 20)
        {
            var limits = new EngineLimits { Fuel = 1_000_000, MaxAllocatedBytes = bytes == 0 ? 1 << 30 : 1000 + bytes };
            string interpreted = FramelessCallTests.Run(script, limits, 0, counted: true);
            Assert.Equal(interpreted, FramelessCallTests.Run(script, limits, 1, counted: true));
            if (bytes == 0)
            {
                Assert.Contains(each + each + each, interpreted.Split('\n')[0], StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("s.x = 1")]
    [InlineData("s[i] = 1")]
    [InlineData("s.probe = 1")]
    public void AWriteOnARopeIsBilledAsOnAFlatString(string write)
    {
        // As above, far past 16 MiB. The setter is not reached once the limit is: the first rope alone is past a limit of 300 KB.
        string script = "let ran = 0; Object.defineProperty(String.prototype, 'probe', { set() { ran++; } });"
            + "const a = 'x'.repeat(100000); for (let i = 0; i < 200; i++) { const s = a + i; " + write + "; } 'done'";
        foreach (bool compiled in new[] { false, true })
        {
            var limits = new EngineLimits { MaxAllocatedBytes = 16 << 20 };
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
            var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(script, cancellationToken: Ct));
            Assert.Equal(LimitKind.Memory, limit.Kind);
        }
    }

    [Fact]
    public void TheLimitComesBeforeTheSetterOfARope()
    {
        bool ran = false;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { MaxAllocatedBytes = 300_000 },
            Configure = e => e.DefineGlobalFunction("note", 0, (_, _) =>
            {
                ran = true;
                return default;
            }),
        });
        const string Script = "Object.defineProperty(String.prototype, 'probe', { set() { note(); } }); const s = 'x'.repeat(100000) + 1; s.probe = 1;";

        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, cancellationToken: Ct));

        Assert.Equal(LimitKind.Memory, limit.Kind);
        Assert.False(ran);
    }
}
