namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A value without a reference keeps its kind in the same 64 bits a number uses, so a NaN taken from raw bytes or from a host
/// must never turn into anything else: not undefined, null, a boolean or an internal marker.
/// </summary>
public sealed class ValueRepresentationTests
{
    private const long KindSpace = 0x7FFC_0000_0000_0000L;

    // The patterns that would collide with every non-number kind, their neighbours at both ends of that range, and ordinary NaNs.
    public static TheoryData<long> NaNPatterns() =>
    [
        KindSpace,
        KindSpace + 1,
        KindSpace + 0xFFFF_FFFFL,
        KindSpace + (1L << 32) + 1,
        KindSpace + (1L << 32) + 2,
        KindSpace + (1L << 32) + 3,
        KindSpace + (1L << 32) + 4,
        KindSpace + (1L << 32) + 5,
        KindSpace + (1L << 33) - 1,
        KindSpace + (1L << 33),
        KindSpace - 1,
        0x7FF8_0000_0000_0000L,
        unchecked((long)0xFFF8_0000_0000_0000UL),
        unchecked((long)0xFFFC_0000_0000_0000UL),
        0x7FF4_0000_0000_0000L,
        0x7FF0_0000_0000_0001L,
        unchecked((long)0xFFF4_0000_0001_0001UL),
        -1L,
    ];

    [Theory]
    [MemberData(nameof(NaNPatterns))]
    public void AHostNaNIsANumber(long bits)
    {
        JsValue v = JsValue.FromNumber(BitConverter.Int64BitsToDouble(bits));
        Assert.True(v.IsNumber);
        Assert.False(v.IsUndefined || v.IsNull || v.IsBoolean || v.IsHole || v.IsTdz);
        Assert.True(double.IsNaN(v.AsNumber));
        Assert.Equal("number", v.TypeOf);
    }

    [Theory]
    [MemberData(nameof(NaNPatterns))]
    public void AScriptCannotForgeAnotherKindFromBytes(long bits)
    {
        var engine = new ScriptEngine();
        string script = $$"""
            const view = new DataView(new ArrayBuffer(8));
            view.setBigUint64(0, {{unchecked((ulong)bits)}}n);
            const floats = new Float64Array(view.buffer.slice(0));
            new Uint8Array(floats.buffer).reverse();
            const slots = [view.getFloat64(0), floats[0]];
            slots.map(x => [typeof x, x !== x, x === undefined, x === null, 0 in slots, String(x)].join()).join(';')
            """;
        Assert.Equal("number,true,false,false,true,NaN;number,true,false,false,true,NaN", engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).AsString);
    }

    // Compiled code keeps raw doubles between operations, where the interpreter makes a value of each result.
    [Theory]
    [MemberData(nameof(NaNPatterns))]
    public void ArithmeticOnANaNGivesTheSameBitsCompiledAndInterpreted(long bits)
    {
        string script = $$"""
            const bytes = new DataView(new ArrayBuffer(8));
            const out = new DataView(new ArrayBuffer(8));
            function f(n) {
                let seen = '';
                for (let i = 0; i < n; i++) {
                    const x = bytes.getFloat64(0);
                    out.setFloat64(0, -(x * 1)); seen = out.getBigUint64(0).toString(16);
                    out.setFloat64(0, -(-(x + i))); seen += ',' + out.getBigUint64(0).toString(16);
                }
                return seen;
            }
            bytes.setBigUint64(0, {{unchecked((ulong)bits)}}n);
            f(50)
            """;
        string Run(bool compile) => new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compile, CompileThreshold = compile ? 1 : 0 })
            .Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).AsString;
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void ZerosAndTheDefaultValueStayDistinct()
    {
        Assert.True(default(JsValue).IsUndefined);
        Assert.False(default(JsValue).IsNumber);
        JsValue zero = JsValue.FromNumber(0.0);
        JsValue negative = JsValue.FromNumber(-0.0);
        Assert.True(zero.IsNumber && negative.IsNumber);
        Assert.False(zero.IsUndefined);
        Assert.NotEqual(zero, negative);
        Assert.True(double.IsNegative(negative.AsNumber));
        Assert.Equal(0, JsValue.Undefined.AsNumber);
        Assert.Equal(0, JsValue.True.AsNumber);
        Assert.NotEqual(JsValue.Null, JsValue.Undefined);
        Assert.NotEqual(JsValue.False, JsValue.Null);
    }
}
