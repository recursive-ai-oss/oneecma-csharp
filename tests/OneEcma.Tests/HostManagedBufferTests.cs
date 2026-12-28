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
            realm.SetArrayBufferData(buffer!, bytes = next, next.Length);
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
        realm.Set(realm.Global, "a", JsValue.FromObject(realm.NewSharedArrayBuffer(block, 4)));
        realm.Set(realm.Global, "g", JsValue.FromObject(realm.NewSharedArrayBuffer(block, 16, 4)));

        Assert.Equal("4,8,true,16,7,RangeError,RangeError", Run(engine,
            "const t = n => { try { g.grow(n) } catch (e) { return e.name } }; g.grow(8); new Uint8Array(a)[0] = 7; "
            + "[a.byteLength, g.byteLength, g.growable, g.maxByteLength, new Uint8Array(g)[0], t(9), t(20)].join()"));
        Assert.True(JsRealm.TryGrowSharedArrayBuffer(block, 8, out int before));
        Assert.Equal(8, before);
        Assert.False(JsRealm.TryGrowSharedArrayBuffer(block, 1, out _));
        Assert.Equal("16", Run(engine, "String(g.byteLength)"));
        realm.Set(realm.Global, "l", JsValue.FromObject(realm.NewSharedArrayBuffer(block, 8)));
        // A wait through one buffer is woken through another over the same block.
        Assert.Equal("1", Run(engine, "Atomics.waitAsync(new Int32Array(a), 0, 7); String(Atomics.notify(new Int32Array(l), 0))"));
    }

    [Fact]
    public void ACloneOfAGrowableViewGrowsNoFurtherThanTheBlockHolds()
    {
        const int Page = 65536;
        var owner = new ScriptEngine(new ScriptEngineOptions());
        var other = new ScriptEngine(new ScriptEngineOptions());
        JsRealm realm = owner.MainRealm;
        JsObject block = realm.NewSharedArrayBuffer(Page, 16 * Page);
        Assert.Throws<ArgumentOutOfRangeException>(() => realm.NewSharedArrayBuffer(block, 1000 * Page, Page));
        JsObject view = realm.NewSharedArrayBuffer(block, 16 * Page, Page);
        SerializedValue sent = owner.Serialize(JsValue.FromObject(view), new StructuredCloneOptions { AllowSharedMemory = true });
        other.MainRealm.Set(other.MainRealm.Global, "g", other.Deserialize(sent));
        realm.Set(realm.Global, "g", JsValue.FromObject(view));

        Assert.Equal("RangeError,RangeError,131072,1048576", Run(other,
            "const t = n => { try { g.grow(n) } catch (e) { return e.name } }; const r = [t(40 * 65536), t(65537)]; g.grow(131072); [...r, g.byteLength, g.maxByteLength].join()"));
        Assert.Equal("131072", Run(owner, "String(new Uint8Array(g).length)"));
    }

    [Fact]
    public void OnlyTheOwningEngineRebindsAndADetachedBufferSaysSo()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions());
        var other = new ScriptEngine(new ScriptEngineOptions());
        JsRealm realm = engine.MainRealm;
        JsValue nothing = JsValue.FromObject(realm.NewFunction("", 1, (_, _) => JsValue.Undefined, runAgainInReplay: true));
        JsObject buffer = realm.NewResizableArrayBuffer([1], 1, 1L << 32, nothing, charge: false);
        realm.Set(realm.Global, "b", JsValue.FromObject(buffer));

        Assert.Throws<ArgumentException>(() => other.MainRealm.SetArrayBufferData(buffer, [1, 2], 2));
        // A resize the host did not carry out is not one.
        Assert.Equal("TypeError,1", Run(engine, "let e; try { b.resize(2) } catch (x) { e = x.name } [e, b.byteLength].join()"));
        // The copy says the maximum the original says.
        realm.Set(realm.Global, "c", engine.Deserialize(engine.Serialize(JsValue.FromObject(buffer))));
        Assert.Equal("4294967296,true", Run(engine, "[c.maxByteLength, c.resizable].join()"));
        realm.Detach(buffer);
        Assert.False(realm.SetArrayBufferData(buffer, [1, 2], 2));
    }
}
