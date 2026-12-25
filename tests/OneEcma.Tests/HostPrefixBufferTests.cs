namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Buffers over the first part of a .NET array (<see cref="JsRealm.NewArrayBuffer(byte[], int, bool)"/>): the rest of the array
/// must not exist for script, for copies or for the log.
/// </summary>
public sealed class HostPrefixBufferTests
{
    private const int Visible = 16;
    private const byte Marker = 0xAB;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Bytes 1 to 16, then <paramref name="spare"/> bytes of the marker.</summary>
    private static byte[] Marked(int spare = 48)
    {
        var bytes = new byte[Visible + spare];
        bytes.AsSpan().Fill(Marker);
        for (int i = 0; i < Visible; i++)
        {
            bytes[i] = (byte)(i + 1);
        }

        return bytes;
    }

    private static void AssertSpareUntouched(byte[] bytes, int from = Visible)
        => Assert.Equal(-1, bytes.AsSpan(from).IndexOfAnyExcept(Marker));

    /// <summary>An engine whose <c>mem()</c> returns a buffer over the first 16 bytes of <paramref name="bytes"/>.</summary>
    private static ScriptEngine Engine(byte[] bytes, bool compile = true)
        => new(new ScriptEngineOptions
        {
            CompileHotCode = compile,
            CompileThreshold = compile ? 1 : 0,
            Configure = e => e.DefineGlobalFunction("mem", 0, (self, a) => JsValue.FromObject(e.MainRealm.NewArrayBuffer(bytes, Visible, charge: false))),
        });

    /// <summary>
    /// Every route to a buffer's bytes. Each script runs over a prefix of a marked array and over an exact copy of the visible
    /// bytes: the two must say the same, leave the same visible bytes and leave the marker alone.
    /// </summary>
    [Theory]
    // lengths and construction
    [InlineData("[b.byteLength, b.maxByteLength, b.resizable, b.detached, new Uint8Array(b).join(), new Uint32Array(b).join(), new BigUint64Array(b).join(), new Float16Array(b).length]")]
    [InlineData("[t(() => new Uint8Array(b, 0, 17)), t(() => new Uint8Array(b, 17)), t(() => new Uint32Array(b, 8, 3)), new Uint8Array(b, 16).length, t(() => new DataView(b, 17)), t(() => new DataView(b, 8, 9)), t(() => b.resize(32))]")]
    // indexed reads and writes, hot enough to be compiled
    [InlineData("(() => { const u = new Uint8Array(b), w = new Uint32Array(b), f = new Uint8Array(b, 8, 8); let r = []; for (let n = 0; n < 50; n++) { r = []; for (let i = 0; i < 70; i++) { r.push(u[i], w[i], f[i], u[String(i)], i in u); u[i] = u[i]; w[i] = w[i]; f[i] = f[i]; if (i >= 16) { u[i] = 99; w[i] = 99; f[i] = 99; u['' + i] = 99; } } } return r; })()")]
    [InlineData("(() => { const u = new Uint8Array(b); return [t(() => Object.defineProperty(u, 16, { value: 1 })), Reflect.set(u, 16, 1), Reflect.get(u, 16), Reflect.has(u, 16), Object.keys(u), JSON.stringify(u), Object.getOwnPropertyDescriptor(u, 16), u.at(16), u.at(-1), [...u], Array.from(u), Array.prototype.slice.call(u, 8, 40), Array.prototype.join.call(u)]; })()")]
    // DataView at the end
    [InlineData("(() => { const d = new DataView(b), r = [d.byteLength]; for (const n of ['Int8', 'Uint8', 'Int16', 'Uint16', 'Int32', 'Uint32', 'Float16', 'Float32', 'Float64', 'BigInt64', 'BigUint64']) for (let i = 7; i < 18; i++) { r.push(t(() => d['get' + n](i, true)), t(() => d['get' + n](i))); r.push(t(() => d['set' + n](i, n.startsWith('Big') ? 5n : 5))); } return r; })()")]
    // Atomics
    [InlineData("(() => { const i = new Int32Array(b), u = new Uint8Array(b), r = []; for (const k of [3, 4, 5, 15, 16, 17]) { r.push(t(() => Atomics.load(i, k)), t(() => Atomics.store(i, k, 7)), t(() => Atomics.add(u, k, 1)), t(() => Atomics.exchange(u, k, 2)), t(() => Atomics.compareExchange(u, k, 2, 3)), t(() => Atomics.or(i, k, 1)), t(() => Atomics.notify(i, k)), t(() => Atomics.wait(i, k, 0, 0))); } return r; })()")]
    // copies of the buffer
    [InlineData("[0, 8, 15, 16, 17, 40, -4].map(s => [new Uint8Array(b.slice(s)).join(), new Uint8Array(b.slice(s, 64)).join()])")]
    [InlineData("(() => { class Big extends ArrayBuffer { } const o = new Uint8Array(b); b.constructor = { [Symbol.species]: function () { return new ArrayBuffer(64); } }; return [new Uint8Array(b.slice(4)).join(), o.join()]; })()")]
    [InlineData("(() => { b.constructor = { [Symbol.species]: function () { return mem(); } }; return [t(() => new Uint8Array(b.slice(4, 12)).join()), new Uint8Array(b).join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b), c = b.transfer(); return [b.detached, b.byteLength, u.length, u[0], new Uint8Array(c).join()]; })()")]
    [InlineData("new Uint8Array(b.transfer(64)).join()")]
    [InlineData("new Uint8Array(b.transfer(4).transfer(32)).join()")]
    [InlineData("new Uint8Array(b.transferToFixedLength(40)).join()")]
    // typed array methods
    [InlineData("(() => { const u = new Uint8Array(b); u.copyWithin(12, 0); u.copyWithin(0, 8, 64); u.copyWithin(20, 0); u.reverse(); u.sort(); u.sort((x, y) => y - x); return [u.join(), u.toReversed().join(), u.toSorted().join(), u.with(0, 9).join(), t(() => u.with(16, 9)), u.subarray(8, 99).join(), u.subarray(-99).join(), u.slice(8, 99).join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b); return [u.indexOf(171), u.lastIndexOf(171), u.includes(171), u.includes(undefined, 16), u.findIndex(x => x === 171), u.findLast(x => true), u.reduce((a, x) => a + x, 0), u.reduceRight((a, x) => a + x, ''), u.map(x => x).join(), u.filter(x => true).join(), u.every(x => x !== 171), [...u.entries()].join(), new Uint16Array(b).join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b); u.fill(7, 12, 99); u.fill(8, 16); new Uint32Array(b).fill(3, 3, 99); return u.join(); })()")]
    [InlineData("(() => { const u = new Uint8Array(b); return [t(() => u.set([1, 2], 15)), t(() => u.set([1], 16)), t(() => u.set(new Uint8Array(2), 15)), t(() => u.set(new Uint16Array(2), 15)), t(() => u.set({ length: 40 })), u.join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b), w = new Uint16Array(b); u.set(u.subarray(0, 8), 8); u.set(w.subarray(4), 0); w.set(u.subarray(8)); w.set(w.subarray(2), 0); return u.join(); })()")]
    [InlineData("(() => { const u = new Uint8Array(b); u.set(new Uint8Array(mem()).subarray(4), 2); return u.join(); })()")]
    [InlineData("[new Uint8Array(new Uint8Array(b)).join(), new Int16Array(new Uint8Array(b)).join(), new Uint8Array(new Uint16Array(b)).join(), new Uint8Array(b).slice().buffer.byteLength]")]
    // base64 and hex
    [InlineData("(() => { const u = new Uint8Array(b); return [u.toBase64(), u.toHex(), u.subarray(14).toHex()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b), s = new Uint8Array(40).fill(65).toBase64(); return [u.subarray(8).setFromBase64(s), u.join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b); return [u.subarray(8).setFromHex('22'.repeat(40)), u.join()]; })()")]
    [InlineData("(() => { const u = new Uint8Array(b); return [[1, 2, 3, 4, 5].map(n => u.subarray(16 - n).setFromBase64('QkJCQkJCQkI=')), u.join()]; })()")]
    // iteration and error text
    [InlineData("(() => { const u = new Uint8Array(b), r = []; for (const x of u) r.push(x); for (const k in u) r.push(k); return [r, t(() => u.nothing()), t(() => u[20].x), t(() => b.nothing.x), String(u), String(b), Object.prototype.toString.call(b)]; })()")]
    public void TheSpareRoomDoesNotExist(string body)
    {
        string script = "const t = f => { try { return String(f()); } catch (e) { return e.message; } }; const b = mem(); JSON.stringify([" + body + ", new Uint8Array(mem()).join()], (k, v) => typeof v === 'bigint' ? String(v) : v === undefined ? 'u' : v)";
        foreach (bool compile in new[] { true, false })
        {
            byte[] spare = Marked();
            byte[] exact = Marked(0);
            string over = Engine(spare, compile).Evaluate(script, "t.js", Ct).AsString;
            string plain = Engine(exact, compile).Evaluate(script, "t.js", Ct).AsString;

            Assert.Equal(plain, over);
            Assert.Equal(exact, spare[..Visible]);
            AssertSpareUntouched(spare);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 8)]
    [InlineData(8, 8)]
    public void TheHostSeesTheLengthItGave(int length, int size)
    {
        var engine = new ScriptEngine();
        var bytes = new byte[size];
        JsObject buffer = engine.MainRealm.NewArrayBuffer(bytes, length, charge: true);
        Assert.Equal(length, JsRealm.GetBufferByteLength(buffer));
        Assert.Equal(length, JsRealm.GetMaxByteLength(buffer));
        Assert.Equal(length, engine.MainRealm.GetBytes(buffer).Length);
        Assert.Equal(length, engine.MainRealm.GetWritableMemory(buffer).Length);
        Assert.False(JsRealm.IsResizable(buffer));
        Assert.Throws<JsException>(() => engine.MainRealm.WriteBytes(buffer, new byte[1], length));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(9)]
    [InlineData(int.MaxValue)]
    public void ALengthOutsideTheArrayIsRefused(int length)
    {
        var engine = new ScriptEngine();
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => engine.MainRealm.NewArrayBuffer(new byte[8], length, charge: false));
        Assert.Equal("length", e.ParamName);
        Assert.Throws<ArgumentNullException>(() => engine.MainRealm.NewArrayBuffer(null!, 0, charge: false));
    }

    [Fact]
    public void ChargingCoversTheWholeArrayAndCanBeLeftToTheHost()
    {
        var limits = new EngineLimits { MaxAllocatedBytes = 4 << 20 };
        var big = new byte[8 << 20];
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits });
        _ = engine.MainRealm.NewArrayBuffer(big, 1, charge: false);
        Assert.Throws<JsLimitException>(() => engine.MainRealm.NewArrayBuffer(big, 1, charge: true));
    }

    [Fact]
    public void ASerializedCopyHoldsOnlyTheVisibleBytes()
    {
        byte[] spare = Marked();
        ScriptEngine engine = Engine(spare);
        foreach (string source in new[] { "mem()", "new Uint8Array(mem())", "new DataView(mem(), 8)" })
        {
            SerializedValue data = engine.Serialize(engine.Evaluate(source, "t.js", Ct));
            Assert.DoesNotContain(Marker, data.ToArray()[4..]);
            var other = new ScriptEngine();
            JsObject copy = other.Deserialize(data).AsObject!;
            JsObject buffer = JsRealm.IsArrayBuffer(copy) ? copy : JsRealm.GetViewInfo(copy).Buffer;
            Assert.Equal(Marked(0), other.MainRealm.GetBytes(buffer).ToArray());
        }

        JsValue moved = engine.Evaluate("mem()", "t.js", Ct);
        SerializedValue sent = engine.Serialize(moved, new StructuredCloneOptions { Transfer = [moved.AsObject!] });
        Assert.True(JsRealm.IsDetached(moved.AsObject!));
        var receiver = new ScriptEngine();
        Assert.Equal(Marked(0), receiver.MainRealm.GetBytes(receiver.Deserialize(sent).AsObject!).ToArray());
        AssertSpareUntouched(spare);
    }

    /// <summary><c>memory()</c> is the current buffer; <c>grow(n)</c> detaches it and makes a longer one over the same array.</summary>
    private static void DefineMemory(ScriptEngine engine, byte[] bytes)
    {
        int length = Visible;
        JsObject? current = null;
        JsObject Current() => current ??= engine.MainRealm.NewArrayBuffer(bytes, length, charge: false);
        engine.DefineGlobalFunction("memory", 0, (self, a) => JsValue.FromObject(Current()));
        engine.DefineGlobalFunction("grow", 1, (self, a) =>
        {
            engine.MainRealm.Detach(Current());
            length += (int)a[0].AsNumber;
            current = null;
            return JsValue.FromObject(Current());
        });
    }

    private const string Growth = """
        const old = memory(), u = new Uint8Array(old), d = new DataView(old), w = new Uint32Array(old, 4, 2);
        const read = i => u[i], write = (i, v) => { u[i] = v; };
        for (let i = 0; i < 2000; i++) { read(i % 16); write(i % 16, i % 16 + 1); }
        const next = grow(8), n = new Uint8Array(next);
        for (let i = 0; i < 2000; i++) { write(i % 24, 99); w[i % 2] = 99; }
        const t = f => { try { return String(f()); } catch (e) { return e.constructor.name; } };
        [old.detached, old.byteLength, u.length, u.byteLength, String(read(0)), t(() => u.join()), t(() => d.getUint8(0)), t(() => d.setUint8(0, 9)),
         t(() => old.slice()), t(() => new Uint8Array(old)), t(() => u.set([1])), next.byteLength, n.join()].join('|')
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADetachedBufferNoLongerReachesTheArray(bool compile)
    {
        byte[] bytes = Marked();
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compile, CompileThreshold = compile ? 1 : 0, Configure = e => DefineMemory(e, bytes) });
        string result = engine.Evaluate(Growth, "t.js", Ct).AsString;

        // The longer buffer shows the next eight bytes of the array, which still hold the marker.
        string grown = string.Join(',', Enumerable.Range(1, 16).Concat(Enumerable.Repeat((int)Marker, 8)));
        Assert.Equal("true|0|0|0|undefined|TypeError|TypeError|TypeError|TypeError|TypeError|TypeError|24|" + grown, result);
        Assert.Equal(Marked(), bytes);
    }

    [Fact]
    public void ARunThatGrowsReplaysTheSame()
    {
        const string script = """
            const a = new Uint8Array(memory()); fill(a); const first = a.join();
            const b = new Uint8Array(grow(8)); b[20] = 5; const s = new Uint8Array(b.buffer.slice(12));
            fill(b.subarray(18)); [first, a.length, b.join(), s.join()].join('|')
            """;
        static void Configure(ScriptEngine e, byte[] bytes, byte start)
        {
            DefineMemory(e, bytes);
            e.DefineGlobalFunction("fill", 1, (self, a) =>
            {
                Span<byte> span = e.MainRealm.GetWritableBytes(a[0].AsObject!);
                for (int i = 0; i < span.Length; i++)
                {
                    span[i] = (byte)(start + i);
                }

                return a[0];
            });
        }

        byte[] recorded = Marked();
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = e => Configure(e, recorded, 40) });
        string result = engine.Evaluate(script, "t.js", Ct).AsString;
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        AssertSpareUntouched(recorded, 24);

        // The replay's fill would write other bytes; the recorded ones are in the log and must win.
        byte[] replayed = Marked();
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()),
            new ReplayOptions { Configure = e => Configure(e, replayed, 90) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(result, r.Value.AsString);
        Assert.Equal(recorded, replayed);
    }
}
