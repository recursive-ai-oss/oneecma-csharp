namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Arrays made from a literal of constants read one store until their first write. Whatever writes to one of them, every other
/// array from the same literal must stay as written in the source.
/// </summary>
public sealed class ConstantLiteralTests
{
    private const string Original = """["b",1,true,null,-2,false,true,null]""";

    public static TheoryData<string> Writes => new()
    {
        "a[0] = 9",
        "a[1] += 9",
        "a[7] = 9",
        "a[8] = 9",
        "a[20] = 9",
        "a.x = 1; a['2'] = 9",
        "a.push(9)",
        "a.push(9, 9)",
        "a.pop()",
        "a.pop(); a.push(9)",
        "a.pop(); a[a.length] = 9",
        "a.pop(); a.length = 8; a[7] = 9",
        "a.shift()",
        "a.unshift(9)",
        "a.splice(1, 1)",
        "a.splice(1, 1, 9)",
        "a.splice(1, 0, 9, 9)",
        "a.splice(1, 2, 9)",
        "a.reverse()",
        "a.sort()",
        "a.fill(9)",
        "a.copyWithin(0, 2)",
        "a.length = 2",
        "a.length = 2; a.push(9)",
        "a.length = 0",
        "delete a[1]",
        "Object.defineProperty(a, 1, { value: 9 })",
        "Object.defineProperty(a, 1, { enumerable: false })",
        "Object.freeze(a)",
        "Reflect.set(a, 3, 9)",
        "Reflect.deleteProperty(a, 0)",
        "Object.assign(a, [9, 9])",
        "Array.prototype.push.call(a, 9)",
        "[a[0], a[1]] = [9, 9]",
        "for (a[0] of [9]) {}",
        "({ p: a[2] } = { p: 9 })",
        "a[3]++",
        "Array.prototype.forEach.call(a, (v, i) => { a[i] = 9; })",
    };

    private static string Script(string write) => $$"""
        function make() { return ['b', 1, !0, null, -2, !1, !0, void 0]; }
        var seen = [];
        for (var n = 0; n < 4; n++) {
          var a = make(), other = make();
          {{write}};
          seen.push(JSON.stringify(other), JSON.stringify(make()));
        }
        seen.every(s => s === '{{Original}}') ? 'ok' : seen.join(' ')
        """;

    private static ScriptEngine Engine(string tier) => new(tier switch
    {
        "friendly" => new ScriptEngineOptions { Mode = ExecutionMode.Friendly },
        "interpreted" => new ScriptEngineOptions { CompileHotCode = false },
        _ => new ScriptEngineOptions { CompileThreshold = 1 },
    });

    [Theory]
    [MemberData(nameof(Writes))]
    public void AWriteStaysWithItsArray(string write)
    {
        foreach (string tier in (ReadOnlySpan<string>)["friendly", "interpreted", "compiled"])
        {
            Assert.Equal("ok", Engine(tier).Evaluate(Script(write), cancellationToken: TestContext.Current.CancellationToken).AsString);
        }
    }

    [Theory]
    [InlineData("friendly")]
    [InlineData("interpreted")]
    [InlineData("compiled")]
    public void TheWrittenArrayReadsAsAnyOther(string tier) => Assert.Equal(
        "9,1,true,,-2,false,true,,7|b,1|8:false:false",
        Engine(tier).Evaluate(
            """
            var out;
            for (var n = 0; n < 4; n++) {
              var a = [ 'b', 1, !0, null, -2, !1, !0, void 0 ]; a[0] = 9; a.push(7);
              var b = ['b', 1, 2]; b.length = 2;
              var h = [void 0, 0, -0, !'x']; h.length = 8;
              out = String(a) + '|' + String(b) + '|' + h.length + ':' + (4 in h) + ':' + Object.is(h[1], h[2]);
            }
            out
            """,
            cancellationToken: TestContext.Current.CancellationToken).AsString);

    [Fact]
    public void ArraysOfOneLiteralShareTheirStoreUntilWritten()
    {
        var engine = new ScriptEngine();
        var pair = (JsArray)engine.Evaluate("function make() { return [1, 2, 3]; } [make(), make()]", cancellationToken: TestContext.Current.CancellationToken).AsObject!;
        var first = (JsArray)pair.Items[0].AsObject!;
        var second = (JsArray)pair.Items[1].AsObject!;
        Assert.True(first.Items == second.Items);
        first.Writable[0] = JsValue.FromNumber(9);
        Assert.False(first.Items == second.Items);
        Assert.Equal(1, second.Items[0].AsNumber);
    }

    [Theory]
    [InlineData("function f() { return [1]; } f()")]
    [InlineData("function f(a) { return g(a, g(a, [1, 2])); } function g(a, b) { return b; } f(0)")]
    [InlineData("(function () { var x = 1; return [x, [1, 2, 3, 4, 5]]; })()")]
    [InlineData("var o = { p: [!0, -1, void 0] }; new Function('return [\"a\"]')()")]
    public void BytesBilledAreThoseOfTheTracedCompile(string source)
    {
        var billed = new List<long>();
        foreach (ExecutionMode mode in (ReadOnlySpan<ExecutionMode>)[ExecutionMode.Fast, ExecutionMode.Friendly])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
            engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
            billed.Add(engine.AgentInternal.Allocated);
        }

        Assert.Equal(billed[1], billed[0]);
    }

    [Theory]
    [InlineData(1L << 20)]
    [InlineData(3L << 20)]
    public void TheAllocationLimitIsReachedAtTheSameArrayInBothModes(long limit)
    {
        var reached = new List<string>();
        foreach (ExecutionMode mode in (ReadOnlySpan<ExecutionMode>)[ExecutionMode.Fast, ExecutionMode.Friendly])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Limits = new EngineLimits { MaxAllocatedBytes = limit } });
            engine.Evaluate("var made = 0, kept = []", cancellationToken: TestContext.Current.CancellationToken);
            Assert.ThrowsAny<Exception>(() => engine.Evaluate("for (;;) { kept[made % 8] = [1, 2, 3, 4, 5]; made++; }", cancellationToken: TestContext.Current.CancellationToken));
            reached.Add(engine.MainRealm.Get(engine.Global, "made").AsNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(reached[0], reached[1]);
    }
}
