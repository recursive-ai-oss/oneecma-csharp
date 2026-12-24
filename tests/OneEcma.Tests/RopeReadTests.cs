namespace RecursiveAI.OneEcma.Tests;

/// <summary>Reading a character of a string that is being built by appending does not copy the string each time.</summary>
public sealed class RopeReadTests
{
    // Appends and reads in turn, near the end, near the start and past what a short walk reaches.
    private const string Program = """
        let s = '', expected = '', bad = 0;
        for (let i = 0; i < 1500; i++) {
            const part = String.fromCharCode(97 + i % 26) + (i % 10);
            s += part;
            expected = [expected, part].join('');
            for (const at of [s.length - 1, s.length - 2, i % 50, i, 0]) {
                if (s[at] !== expected[at] || s.charCodeAt(at) !== expected.charCodeAt(at)) bad++;
            }
            if (i % 7 === 0 && (s[s.length] !== undefined || !Number.isNaN(s.charCodeAt(-1)))) bad++;
        }
        for (let i = 0; i < s.length; i++) if (s[i] !== expected[i]) bad++;
        bad + ':' + s.length + ':' + (s === expected)
        """;

    [Fact]
    public void CharactersAreThoseOfTheWholeString() => Assert.Equal("0:3000:true", new ScriptEngine().Evaluate(Program, cancellationToken: TestContext.Current.CancellationToken).ToString());

    private const string Build = "let s = ''; for (let i = 0; i < 4000; i++) { s += 'abcdefghij'; s[s.length - 1]; } s.length";

    [Fact]
    public void TheScriptIsStillChargedForAFlatStringAtEveryRead()
    {
        // 4000 reads of strings averaging 20,000 characters, two bytes each: far past 64 MiB, though little is allocated.
        var options = new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 64 << 20 } };
        Assert.ThrowsAny<Exception>(() => new ScriptEngine(options).Evaluate(Build, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LittleIsAllocated()
    {
        new ScriptEngine().Evaluate(Build, cancellationToken: TestContext.Current.CancellationToken);
        var engine = new ScriptEngine();
        long before = GC.GetAllocatedBytesForCurrentThread();
        engine.Evaluate(Build, cancellationToken: TestContext.Current.CancellationToken);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40L << 20);
    }
}
