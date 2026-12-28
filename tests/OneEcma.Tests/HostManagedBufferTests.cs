namespace RecursiveAI.OneEcma.Tests;

/// <summary>Buffers over bytes the host manages: resizable ones whose size the host changes, and several SharedArrayBuffers over one block.</summary>
public sealed class HostManagedBufferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Run(ScriptEngine e, string script) => e.ToDisplayString(e.Evaluate(script, "t.js", Ct));

    [Fact]
    public void ResizeIsTheHostsToCarryOut()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions());
        JsRealm realm = engine.MainRealm;
        byte[] bytes = [1, 2];
        JsObject? buffer = null;
        JsValue resize = JsValue.FromObject(realm.NewFunction("", 1, (_, a) =>
        {
            var next = new byte[(int)a[0].AsNumber];
            bytes.CopyTo(next, 0);
            JsRealm.SetArrayBufferData(buffer!, bytes = next, next.Length);
            return JsValue.Undefined;
        }, runAgainInReplay: true));
        buffer = realm.NewResizableArrayBuffer(bytes, 2, 1L << 32, resize, charge: false);
        JsRealm.SetDetachKey(buffer, JsValue.FromString("k"));
        realm.Set(realm.Global, "b", JsValue.FromObject(buffer));

        Assert.Equal("true,4294967296,4,1,2,0,0,TypeError", Run(engine,
            "const v = new Uint8Array(b); b.resize(4); let e; try { b.transfer() } catch (x) { e = x.name } [b.resizable, b.maxByteLength, b.byteLength, ...v, e].join()"));
        bytes[0] = 9;
        Assert.Equal("9", Run(engine, "String(v[0])"));
    }

    [Fact]
    public void SharedBuffersOfSeveralLengthsAreOneBlock()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions());
        JsRealm realm = engine.MainRealm;
        JsObject block = realm.NewSharedArrayBuffer(4, 16);
        JsObject? follows = null;
        JsValue grow = JsValue.FromObject(realm.NewFunction("", 1, (_, a) =>
        {
            JsRealm.GrowSharedArrayBuffer(block, (int)a[0].AsNumber);
            return JsValue.Undefined;
        }, runAgainInReplay: true));
        realm.Set(realm.Global, "a", JsValue.FromObject(realm.NewSharedArrayBuffer(block, 4)));
        follows = realm.NewSharedArrayBuffer(block, 1024, grow);
        realm.Set(realm.Global, "g", JsValue.FromObject(follows));

        Assert.Equal("4,8,true,1024,7,RangeError", Run(engine,
            "g.grow(8); new Uint8Array(a)[0] = 7; let e; try { g.grow(2048) } catch (x) { e = x.name } [a.byteLength, g.byteLength, g.growable, g.maxByteLength, new Uint8Array(g)[0], e].join()"));
        realm.Set(realm.Global, "l", JsValue.FromObject(realm.NewSharedArrayBuffer(block, 8)));
        // A wait through one buffer is woken through another over the same block.
        Assert.Equal("1", Run(engine, "Atomics.waitAsync(new Int32Array(a), 0, 7); String(Atomics.notify(new Int32Array(l), 0))"));
    }
}
