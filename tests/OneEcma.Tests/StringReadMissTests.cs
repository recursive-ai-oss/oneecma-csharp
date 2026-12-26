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
