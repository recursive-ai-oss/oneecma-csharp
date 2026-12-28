using System.Text;

namespace RecursiveAI.OneEcma.Tests;

public class StructuredCloneTests
{
    // A structural comparison written in script, so the same check runs on the clone and proves what script can observe.
    private const string Describe = """
        function describe(v, seen = new Map()) {
          if (v === null) return 'null';
          if (typeof v === 'bigint') return v + 'n';
          if (typeof v === 'string') return JSON.stringify(v);
          if (typeof v !== 'object') return Object.is(v, -0) ? '-0' : String(v);
          if (seen.has(v)) return '#' + seen.get(v);
          seen.set(v, seen.size);
          const tag = Object.prototype.toString.call(v);
          const props = k => Object.keys(v).map(key => JSON.stringify(key) + ':' + describe(v[key], seen)).join(',');
          if (v instanceof Date) return 'Date(' + v.getTime() + ')';
          if (v instanceof RegExp) return 'RegExp(' + v.source + '/' + v.flags + ')';
          if (v instanceof Map) return 'Map[' + [...v].map(([a, b]) => describe(a, seen) + '=>' + describe(b, seen)).join(',') + ']';
          if (v instanceof Set) return 'Set[' + [...v].map(a => describe(a, seen)).join(',') + ']';
          if (v instanceof Error) return v.constructor.name + '(' + v.name + ',' + v.message + ',' + (typeof v.stack) + (('cause' in v) ? ',cause=' + describe(v.cause, seen) : '') + ')';
          if (v instanceof ArrayBuffer) return 'AB(' + new Uint8Array(v).join(' ') + (v.resizable ? ';max' + v.maxByteLength : '') + ')';
          if (v instanceof SharedArrayBuffer) return 'SAB(' + v.byteLength + ')';
          if (ArrayBuffer.isView(v)) return v.constructor.name + '(' + v.byteOffset + ',' + v.byteLength + ',' + describe(v.buffer, seen) + ')';
          if (v instanceof Number || v instanceof Boolean || v instanceof String || Object(v) instanceof BigInt && tag === '[object BigInt]') return tag + '(' + String(v.valueOf()) + ')';
          if (Array.isArray(v)) return '[' + v.length + ':' + props() + ']';
          return '{' + props() + '}';
        }
        """;

    private static string Show(ScriptEngine e, JsValue v)
    {
        e.SetProperty(e.Global, "__v", v);
        return e.ToDisplayString(e.Eval("describe(__v)"));
    }

    private static ScriptEngine Fresh()
    {
        var e = new ScriptEngine();
        e.Eval(Describe);
        return e;
    }

    private const string Sample = """
        (() => {
          const shared = { n: 1 };
          const cyc = { name: 'cyc', shared, list: [shared, 'x'] };
          cyc.self = cyc;
          const buf = new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]).buffer;
          const rab = new ArrayBuffer(4, { maxByteLength: 16 });
          new Uint8Array(rab).set([9, 8, 7, 6]);
          return {
            prims: [undefined, null, true, false, 0, -0, NaN, Infinity, 1.5, 'héllo', '\ud800 lone', 12345678901234567890n, -5n],
            cyc,
            sparse: [1, , 3],
            date: new Date(86400000), badDate: new Date(NaN),
            re: /a(b)+c/giu,
            map: new Map([['k', { v: 1 }], [{ o: 1 }, new Set([1, 2])]]),
            set: new Set(['a', 'b']),
            err: new RangeError('boom', { cause: new Error('why') }),
            plainErr: Object.assign(new Error('e'), { extra: 1 }),
            buf, views: [new Uint8Array(buf, 2, 4), new Int16Array(buf, 0, 2), new Float64Array(buf), new DataView(buf, 1, 3)],
            big: new BigInt64Array([1n, -2n]),
            rab, tracking: new Uint8Array(rab, 1),
            boxed: [new Boolean(true), new Number(-0), new String('str'), Object(7n)],
            symKey: { [Symbol('s')]: 1, ok: 2 },
            nonEnumerable: Object.defineProperty({ shown: 1 }, 'hidden', { value: 2, enumerable: false }),
            proto: new (class P { constructor() { this.a = 1; } })(),
          };
        })()
        """;

    [Fact]
    public void EveryTypeRoundTripsInTheSameEngine()
    {
        ScriptEngine e = Fresh();
        JsValue v = e.Eval(Sample);
        string before = Show(e, v);
        JsValue clone = e.Clone(v);
        Assert.Equal(before, Show(e, clone));
        Assert.NotSame(v.Ref, clone.Ref);
    }

    [Fact]
    public void EveryTypeRoundTripsAcrossEngines()
    {
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        JsValue v = a.Eval(Sample);
        SerializedValue data = a.Serialize(v);
        Assert.True(data.IsPersistable);
        Assert.Equal(Show(a, v), Show(b, b.Deserialize(data)));

        // The same data can be read again, from stored bytes, by a third engine.
        ScriptEngine c = Fresh();
        Assert.Equal(Show(a, v), Show(c, c.Deserialize(SerializedValue.FromBytes(data.ToArray()))));
    }

    [Fact]
    public void ObjectsAreBuiltInTheReceivingRealm()
    {
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        JsValue got = b.Deserialize(a.Serialize(a.Eval("({ list: [1, new Map(), new Date(0), new Error('x'), /r/] })")));
        b.SetProperty(b.Global, "__v", got);
        Assert.Equal("true", b.ToDisplayString(b.Eval(
            "Object.getPrototypeOf(__v) === Object.prototype && Array.isArray(__v.list) && __v.list[1] instanceof Map && __v.list[2] instanceof Date && __v.list[3] instanceof Error && __v.list[4] instanceof RegExp")));
    }

    [Fact]
    public void ClassInstancesBecomePlainObjectsAndSymbolKeysAreDropped()
    {
        ScriptEngine e = Fresh();
        e.SetProperty(e.Global, "__c", e.Clone(e.Eval("new (class Point { constructor() { this.x = 1; this[Symbol('s')] = 2; } get y() { return 3; } })()")));
        Assert.Equal("true", e.ToDisplayString(e.Eval("Object.getPrototypeOf(__c) === Object.prototype && Object.getOwnPropertySymbols(__c).length === 0 && !('y' in __c) && __c.x === 1")));
    }

    [Fact]
    public void ObjectPrototypeIsCopiedAsAPlainObject()
    {
        ScriptEngine e = Fresh();
        e.SetProperty(e.Global, "__c", e.Clone(e.Eval("Object.prototype")));
        Assert.Equal("true", e.ToDisplayString(e.Eval(
            "__c !== Object.prototype && Object.getPrototypeOf(__c) === Object.prototype && Object.setPrototypeOf(__c, null) === __c && Object.getPrototypeOf(__c) === null")));
    }

    [Fact]
    public void GettersRunAndSharedReferencesStayShared()
    {
        ScriptEngine e = Fresh();
        e.SetProperty(e.Global, "__c", e.Clone(e.Eval("(() => { const s = {}; return { get computed() { return 42; }, a: s, b: s }; })()")));
        Assert.Equal("true", e.ToDisplayString(e.Eval("__c.computed === 42 && Object.getOwnPropertyDescriptor(__c, 'computed').value === 42 && __c.a === __c.b")));
    }

    [Fact]
    public void ErrorCloneKeepsNameMessageCauseAndStack()
    {
        ScriptEngine e = Fresh();
        e.SetProperty(e.Global, "__e", e.Eval("(() => { const x = new TypeError('bad', { cause: 7 }); x.original = x.stack; return x; })()"));
        e.SetProperty(e.Global, "__c", e.Clone(e.Global.Get("__e")));
        Assert.Equal("true", e.ToDisplayString(e.Eval("__c instanceof TypeError && __c.message === 'bad' && __c.cause === 7 && __c.stack === __e.original && !('original' in __c)")));
        e.SetProperty(e.Global, "__s", e.Clone(e.Eval("new (class MyError extends Error {})('sub')")));
        Assert.Equal("true", e.ToDisplayString(e.Eval("Object.getPrototypeOf(__s) === Error.prototype && __s.message === 'sub'")));
    }

    [Fact]
    public void GoldenBytesPinFormatVersion1()
    {
        ScriptEngine e = Fresh();
        SerializedValue s = e.Serialize(e.Eval("({ a: 1, b: 'x', c: [true, null, undefined, -2n], d: 'é€', e: new Date(5), f: new Map([[1, 2]]), g: new Uint8Array([1, 2]) })"));
        Assert.Equal(GoldenV1, Convert.ToHexString(s.Bytes.Span));
        Assert.Equal(1, s.FormatVersion);
    }

    // The version 1 encoding of the value in GoldenBytesPinFormatVersion1; changing it needs a new format version.
    private const string GoldenV1 =
        "4F4553430100001006016104000000000000F03F060162060178060163110406"
        + "013003060131010601320006013307010102000601640502E900AC2006016512"
        + "0000000000001440060166140104000000000000F03F04000000000000004006"
        + "016719011702000102000300";

    [Theory]
    [InlineData("", 0x06)]
    [InlineData("a", 0x06)]
    [InlineData("\0\u007F\u0080\u00FF", 0x06)]
    [InlineData("\u0100", 0x05)]
    [InlineData("abc\u0100", 0x05)]
    [InlineData("\uD800 \uDC00 \uFFFF", 0x05)]
    [InlineData("\uD83D\uDE00", 0x05)]
    public void StringsKeepEveryCodeUnit(string text, int tag)
    {
        // Short and long, so that both the scalar and the vector paths of the copies are taken.
        foreach (int repeat in new[] { 1, 1000 })
        {
            string value = string.Concat(Enumerable.Repeat(text, repeat));
            var e = new ScriptEngine();
            byte[] bytes = e.Serialize(JsValue.FromString(value)).ToArray();
            int at = 7; // past the magic, the version, the flags and the empty table
            Assert.Equal(tag, bytes[at++]);
            while ((bytes[at++] & 0x80) != 0)
            {
            }

            byte[] units = tag == 0x06 ? [.. value.Select(c => (byte)c)] : [.. value.SelectMany(c => new[] { (byte)c, (byte)(c >> 8) })];
            Assert.True(bytes.AsSpan(at).StartsWith(units));
            Assert.Equal(value, e.Deserialize(SerializedValue.FromBytes(bytes)).AsString);
        }
    }

    [Fact]
    public void NewerFormatVersionIsRefused()
    {
        byte[] bytes = [.. "OESC"u8, 2, 0, 0, 0];
        Assert.Throws<NotSupportedException>(() => SerializedValue.FromBytes(bytes));
        Assert.Throws<FormatException>(() => SerializedValue.FromBytes("nope-not-it"u8));
    }

    [Fact]
    public void DamagedBytesGiveADataCloneError()
    {
        ScriptEngine e = Fresh();
        byte[] bytes = e.Serialize(e.Eval("({ text: 'hello world', list: [1, 2, 3] })")).ToArray();
        SerializedValue cut = SerializedValue.FromBytes(bytes.AsSpan(0, bytes.Length - 5));
        JsException ex = Assert.Throws<JsException>(() => e.Deserialize(cut));
        Assert.Contains("damaged", ex.Message, StringComparison.Ordinal);
        Assert.Equal("DataCloneError", e.ToDisplayString(e.GetProperty((JsObject)ex.Value.Ref!, "name")));
    }

    [Fact]
    public void TransferDetachesTheBufferAndMovesTheBytes()
    {
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        JsValue buf = a.Eval("new Uint8Array([5, 6, 7]).buffer");
        SerializedValue s = a.Serialize(buf, new StructuredCloneOptions { Transfer = [buf.AsObject!] });
        Assert.Equal("0", a.ToDisplayString(a.GetProperty(buf.AsObject!, "byteLength")));
        Assert.Equal("true", a.ToDisplayString(a.GetProperty(buf.AsObject!, "detached")));
        Assert.Equal("AB(5 6 7)", Show(b, b.Deserialize(s)));

        // A detached buffer cannot be cloned or transferred again.
        JsException ex = Assert.Throws<JsException>(() => a.Serialize(buf));
        Assert.Equal("An ArrayBuffer is detached and could not be cloned.", ex.Message.Split('\n')[0].Replace("DataCloneError: ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void ADetachedBufferInTheTransferListIsLookedForAfterTheValue()
    {
        ScriptEngine a = Fresh();
        JsObject gone = a.Eval("const b = new ArrayBuffer(1); b.transfer(); b").AsObject!;
        var options = new StructuredCloneOptions { Transfer = [gone] };

        // HTML StructuredSerializeWithTransfer: the getter's own error comes before the detached buffer's.
        JsException thrown = Assert.Throws<JsException>(() => a.Serialize(a.Eval("({ get x() { throw new RangeError('mine') } })"), options));
        Assert.Equal("RangeError", a.ToDisplayString(a.GetProperty(thrown.Value.AsObject!, "name")));

        // A buffer that a getter moves away is refused too.
        JsObject moved = a.Eval("globalThis.m = new ArrayBuffer(1)").AsObject!;
        JsException late = Assert.Throws<JsException>(() => a.Serialize(a.Eval("({ get x() { m.transfer(); return 1 } })"), new StructuredCloneOptions { Transfer = [moved] }));
        Assert.Equal("DataCloneError", a.ToDisplayString(a.GetProperty(late.Value.AsObject!, "name")));
    }

    [Fact]
    public void ABufferWithADetachKeyCannotBeTransferred()
    {
        ScriptEngine a = Fresh();
        JsObject plain = a.Eval("new ArrayBuffer(2)").AsObject!;
        JsValue keyed = a.Eval("new Uint8Array([5, 6]).buffer");
        JsRealm.SetDetachKey(keyed.AsObject!, JsValue.FromString("owner"));

        JsException ex = Assert.Throws<JsException>(() => a.Serialize(keyed, new StructuredCloneOptions { Transfer = [plain, keyed.AsObject!] }));
        Assert.Equal("TypeError", a.ToDisplayString(a.GetProperty(ex.Value.AsObject!, "name")));
        Assert.False(JsRealm.IsDetached(plain));
        Assert.False(JsRealm.IsDetached(keyed.AsObject!));

        // Copying it is not detaching it.
        ScriptEngine b = Fresh();
        Assert.Equal("AB(5 6)", Show(b, b.Deserialize(a.Serialize(keyed))));
    }

    [Fact]
    public void ViewsKeepSharingTheirBufferAfterTransfer()
    {
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        JsValue pair = a.Eval("(() => { const u = new Uint8Array([1, 2, 3, 4]); return { u, v: new Uint16Array(u.buffer, 2, 1), b: u.buffer }; })()");
        JsObject buffer = a.GetProperty(pair.AsObject!, "b").AsObject!;
        b.SetProperty(b.Global, "__p", b.Deserialize(a.Serialize(pair, new StructuredCloneOptions { Transfer = [buffer] })));
        Assert.Equal("true", b.ToDisplayString(b.Eval("__p.u.buffer === __p.b && __p.v.buffer === __p.b && __p.v.byteOffset === 2")));
    }

    [Fact]
    public void NonCloneableValuesNameTheirPath()
    {
        ScriptEngine e = Fresh();
        JsException ex = Assert.Throws<JsException>(() => e.Clone(e.Eval("({ options: { items: [{ price: 1 }, { price: 2, cb: function handler() { return 1; } }] } })")));
        Assert.StartsWith("DataCloneError: function handler() { return 1; } could not be cloned.", ex.Message, StringComparison.Ordinal);
        string report = ex.Report!.ToString();
        Assert.Contains("value.options.items[1].cb", report, StringComparison.Ordinal);
        Assert.Contains("= help:", report, StringComparison.Ordinal);

        Assert.Equal("Symbol(a) could not be cloned.", Message(e, "({ s: Symbol('a') })"));
        Assert.Equal("#<Promise> could not be cloned.", Message(e, "[Promise.resolve()]"));
        Assert.Equal("#<WeakMap> could not be cloned.", Message(e, "new WeakMap()"));
        Assert.Equal("#<Object> could not be cloned.", Message(e, "new Proxy({}, {})"));
        Assert.Equal("#<WeakRef> could not be cloned.", Message(e, "new Map([['k', new WeakRef({})]])"));
    }

    [Fact]
    public void ABoundStructuredCloneReportsTheScriptLocation()
    {
        ScriptEngine e = Fresh();
        e.DefineGlobalFunction("structuredClone", 1, (_, a) => e.Clone(a[0]));
        Assert.Equal("true", e.ToDisplayString(e.Eval("const o = { k: [1, 2] }; const c = structuredClone(o); c !== o && c.k !== o.k && c.k[1] === 2")));
        JsException ex = Assert.Throws<JsException>(() => e.Eval("const payload = { cb() {} };\nstructuredClone(payload);"));
        string report = ex.Report!.ToString();
        Assert.Contains("2:1", report, StringComparison.Ordinal);
        Assert.Contains("value.cb", report, StringComparison.Ordinal);
    }

    private static string Message(ScriptEngine e, string script)
    {
        JsException ex = Assert.Throws<JsException>(() => e.Clone(e.Eval(script)));
        return ex.Message.Replace("DataCloneError: ", string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void DeepNestingIsRefusedNotOverflowed()
    {
        // On a thread with room for all the levels the depth limit refuses it; on a small one the stack may run out first.
        string? message = null;
        var thread = new Thread(() =>
        {
            ScriptEngine e = Fresh();
            JsValue deep = e.Eval("(() => { let v = {}; for (let i = 0; i < 100000; i++) v = { v }; return v; })()");
            message = Record.Exception(() => e.Clone(deep))?.Message;
        }, 8 << 20);
        thread.Start();
        thread.Join();
        Assert.Contains("Maximum structure depth exceeded", message, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedMemoryRefusedWhenStoring()
    {
        ScriptEngine e = Fresh();
        JsValue sab = e.Eval("new SharedArrayBuffer(8)");
        JsException ex = Assert.Throws<JsException>(() => e.Serialize(sab, new StructuredCloneOptions { AllowSharedMemory = false }));
        Assert.Contains("could not be cloned", ex.Message, StringComparison.Ordinal);
        SerializedValue s = e.Serialize(sab);
        Assert.False(s.IsPersistable);
        Assert.Throws<InvalidOperationException>(() => s.ToArray());
    }

    [Fact]
    public void SharedArrayBufferSharesMemoryBetweenEnginesAndEndsReplayability()
    {
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        Assert.True(a.RecordLog.IsReplayable);
        JsValue sab = a.Eval("globalThis.sab = new SharedArrayBuffer(16, { maxByteLength: 64 }); globalThis.i32 = new Int32Array(sab); sab");
        SerializedValue s = a.Serialize(sab);
        Assert.False(a.RecordLog.IsReplayable);
        Assert.Contains("SharedArrayBuffer", a.RecordLog.NotReplayableReason, StringComparison.Ordinal);
        b.SetProperty(b.Global, "sab", b.Deserialize(s));
        Assert.False(b.RecordLog.IsReplayable);
        b.Eval("globalThis.i32 = new Int32Array(sab); Atomics.store(i32, 1, 77); sab.grow(32);");
        Assert.Equal("77", a.ToDisplayString(a.Eval("Atomics.load(i32, 1)")));
        Assert.Equal("32", a.ToDisplayString(a.Eval("sab.byteLength")));
        Assert.NotSame(sab.Ref, b.Global.Get("sab").Ref);
    }

    [Fact]
    public void HostObjectsGoThroughTheHook()
    {
        var host = new TestHost();
        ScriptEngine a = Fresh();
        ScriptEngine b = Fresh();
        JsObject port = a.MainRealm.NewHostObject(new Port(41), a.MainRealm.NewObject());
        a.SetProperty(a.Global, "port", JsValue.FromObject(port));
        var opts = new StructuredCloneOptions { Host = host };
        JsValue msg = a.Eval("({ cloned: port, again: port })");

        // A serializable platform object is cloned through Serialize/Deserialize, once per identity.
        JsValue got = b.Deserialize(a.Serialize(msg, opts), opts);
        JsObject cloned = b.GetProperty(got.AsObject!, "cloned").AsObject!;
        Assert.Same(cloned, b.GetProperty(got.AsObject!, "again").AsObject);
        Assert.Equal(41, ((Port)((JsHostObject)cloned).Target).Id);
        Assert.Equal(1, host.Serialized);

        // A transferable one moves: the transfer steps run once and the receiver gets it from ReceiveTransfer, also when the message does not mention it.
        var transferOpts = new StructuredCloneOptions { Host = host, Transfer = [port] };
        SerializedValue moved = a.Serialize(a.Eval("({ p: port })"), transferOpts);
        Assert.False(moved.IsPersistable);
        JsValue arrived = b.Deserialize(moved, out IReadOnlyList<JsObject> transferred, transferOpts);
        Assert.Single(transferred);
        Assert.Same(transferred[0], b.GetProperty(arrived.AsObject!, "p").AsObject);
        Assert.Equal("received", ((Port)((JsHostObject)transferred[0]).Target).Note);

        // Without a host hook a platform object is not cloneable.
        JsException ex = Assert.Throws<JsException>(() => a.Serialize(a.Eval("({ deep: { port } })")));
        Assert.Contains("value.deep.port", ex.Report!.ToString(), StringComparison.Ordinal);
    }

    private sealed class Port(int id)
    {
        public int Id { get; } = id;

        public string Note { get; set; } = string.Empty;
    }

    private sealed class TestHost : IStructuredCloneHost
    {
        public int Serialized;

        public HostObjectState? Serialize(JsHostObject o)
        {
            Serialized++;
            return new HostObjectState("port", Encoding.UTF8.GetBytes(((Port)o.Target).Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        public HostObjectState? Transfer(JsHostObject o) => new("port", Encoding.UTF8.GetBytes("41"), native: o.Target);

        public JsObject? Deserialize(HostObjectState s, JsRealm realm) =>
            realm.NewHostObject(new Port(int.Parse(Encoding.UTF8.GetString(s.Payload.Span), System.Globalization.CultureInfo.InvariantCulture)), realm.NewObject());

        public JsObject? ReceiveTransfer(HostObjectState s, JsRealm realm) =>
            realm.NewHostObject(new Port(((Port)s.Native!).Id) { Note = "received" }, realm.NewObject());
    }
}

internal static class EngineTestExtensions
{
    internal static JsValue Eval(this ScriptEngine e, string source) => e.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
}
