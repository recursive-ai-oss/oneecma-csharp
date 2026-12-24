namespace RecursiveAI.OneEcma.Tests;

/// <summary>A clone that runs out of memory part-way leaves the engine as usable as before.</summary>
public sealed class StructuredCloneLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Build =
        "var src = []; for (var k = 0; k < 2000; k++) src.push({ s: 'text' + k, m: new Map([[k, [k]]]), set: new Set([k]), " +
        "b: new Uint8Array(64), d: new Date(k), r: /a+/g, e: new Error('e' + k), f: 1n << 200n });";

    private const string Use =
        "var c = src[1999]; [c.s, c.m.get(1999)[0], c.set.has(1999), c.b.length, c.d.getTime(), c.r.test('aa'), c.e.message, typeof c.f].join()";

    private const string Expected = "text1999,1999,true,64,1999,true,e1999,bigint";

    // Every limit stops the clone at another of its charges, from the first object to the last.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEngineWorksAfterACloneReachedTheMemoryLimit(bool inSerialize)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 64L << 20 } });
        engine.Evaluate(Build, cancellationToken: Ct);
        JsValue source = engine.Evaluate("src", cancellationToken: Ct);
        SerializedValue data = engine.Serialize(source);
        // Serializing charges nothing itself; what it can run out of memory in is a getter of the value.
        JsValue lazy = engine.Evaluate("Array.from({ length: 100 }, () => ({ get v() { return new Array(1000).fill(0); } }))", cancellationToken: Ct);
        int refused = 0;
        for (long room = 0; room <= 4L << 20; room = (room * 2) + 1000)
        {
            try
            {
                engine.RunWithBudget(
                    () =>
                    {
                        engine.ChargeMemory((64L << 20) - room);
                        if (inSerialize)
                        {
                            engine.Serialize(lazy);
                        }
                        else
                        {
                            engine.Deserialize(data);
                        }
                    },
                    freshAllocation: true);
            }
            catch (JsLimitException e)
            {
                Assert.Equal(LimitKind.Memory, e.Kind);
                refused++;
            }

            string got = engine.RunWithBudget(
                () =>
                {
                    JsValue copy = engine.Deserialize(engine.Serialize(source));
                    engine.SetProperty(engine.Global, "src", copy);
                    return engine.ToDisplayString(engine.Evaluate(Use, cancellationToken: Ct));
                },
                freshAllocation: true);
            Assert.Equal(Expected, got);
        }

        TestContext.Current.TestOutputHelper!.WriteLine((inSerialize ? "serialize" : "deserialize") + " refused " + refused);
        Assert.True(refused > 5);
    }
}
