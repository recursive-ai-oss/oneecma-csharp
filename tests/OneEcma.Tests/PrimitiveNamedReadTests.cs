namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <c>value[name]</c> on a primitive remembers where a prototype holds the name. One place reads again and again while the
/// prototypes, the key and the receiver change under it.
/// </summary>
public sealed class PrimitiveNamedReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Check(string script, string expected)
    {
        foreach (bool compiled in new[] { false, true })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });

            // The prototypes hold their names in an ordinary way only after some reads, so make those first.
            const string Warm = "'use strict'; const read = (v, k) => v[k]; for (let i = 0; i < 100; i++) { read('a', 'at'); read(1, 'toFixed'); read(true, 'valueOf'); } const out = [];";
            Assert.Equal(expected, engine.Evaluate(Warm + script + "; out.map(String).join()", cancellationToken: Ct).ToString());
        }
    }

    [Theory]
    [InlineData("String.prototype", "'ab'", "'cd'.concat('e'.repeat(40))")]
    [InlineData("Number.prototype", "1", "2.5")]
    [InlineData("Boolean.prototype", "true", "false")]
    [InlineData("Symbol.prototype", "Symbol()", "Symbol.iterator")]
    [InlineData("BigInt.prototype", "1n", "2n")]
    public void AChangedPrototypeIsSeen(string prototype, string first, string second)
    {
        Check(
            $"const P = {prototype}, a = {first}, b = {second};" + """
            const see = () => { for (const v of [a, b, a]) { const got = read(v, 'm'); out.push(typeof got === 'function' ? got() : got); } };
            P.m = () => 'one'; see();
            P.m = () => 'two'; see();
            P.other = 1; see();
            Object.defineProperty(P, 'm', { get() { return typeof this; }, configurable: true }); see();
            delete P.m; see();
            Object.prototype.m = 'root'; see();
            Object.setPrototypeOf(P, new Proxy({}, { get: (t, k) => k === 'm' ? 'trap' : undefined })); see();
            Object.setPrototypeOf(P, { m: 'new' }); see();
            P.m = 'own'; see()
            """,
            Expected(prototype));

        static string Expected(string prototype)
        {
            string type = prototype[..prototype.IndexOf('.')].ToLowerInvariant();
            string[] seen = ["one", "two", "two", type, "undefined", "root", "trap", "new", "own"];
            return string.Join(',', seen.SelectMany(s => new[] { s, s, s }));
        }
    }

    [Fact]
    public void OtherKeysAndReceiversAtOnePlaceAreTheirOwn()
    {
        Check(
            """
            String.prototype[7] = 'seven';
            const sym = Symbol(); String.prototype[sym] = 'sym';
            const long = 'abcdefghij'.concat('klmnopqrstuvwxyz').concat('abcdefghij');
            for (let i = 0; i < 2; i++)
                for (const v of ['ab', long, 5])
                    for (const k of ['length', '1', '7', 'charAt', 'toFixed', '', 'nope', sym]) {
                        const got = read(v, k);
                        if (i) out.push(typeof got === 'function' ? got.name : got);
                    }
            """,
            "2,b,seven,charAt,undefined,undefined,undefined,sym,36,b,h,charAt,undefined,undefined,undefined,sym,undefined,undefined,undefined,undefined,toFixed,undefined,undefined,undefined");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStringReadsTheNamesOfTheRealmThatReads(bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        JsRealm other = engine.CreateRealm();
        const string Script = "String.prototype.who = WHO; const read = (v, k) => v[k]; let r; for (let i = 0; i < 100; i++) { read('a', 'at'); r = read('a', 'who'); } r";

        Assert.Equal("main", engine.Evaluate(Script.Replace("WHO", "'main'"), cancellationToken: Ct).ToString());
        Assert.Equal("other", other.Evaluate(Script.Replace("WHO", "'other'"), "o.js", Ct).ToString());
        Assert.Equal("main", engine.Evaluate("r = read('a', 'who')", cancellationToken: Ct).ToString());
    }

    [Fact]
    public void ARopeIsStillBilled()
    {
        // As a named read of it is: far past 16 MiB of flat strings, at keys that are remembered.
        foreach (string key in new[] { "length", "at" })
        {
            string script = "const a = 'x'.repeat(100000), k = '" + key + "'; let r; for (let i = 0; i < 200; i++) { const s = a + i; r = s[k]; }";
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 16 << 20 } });
            var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate("for (let i = 0; i < 100; i++) 'a'['at'];" + script, cancellationToken: Ct));
            Assert.Equal(LimitKind.Memory, limit.Kind);
        }
    }
}
