using Xunit;

namespace RecursiveAI.OneEcma.Tests;

public sealed class ArrayBufferBytesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long Bytes(JsRealm realm)
    {
        GC.Collect();
        return realm.LiveArrayBufferBytes();
    }

    [Fact]
    public void EachRealmCountsItsOwnLiveBuffers()
    {
        var engine = new ScriptEngine();
        JsRealm main = engine.MainRealm;
        JsRealm other = engine.CreateRealm();
        main.TrackArrayBuffers();
        other.TrackArrayBuffers();
        other.TrackArrayBuffers();

        main.Evaluate("var a = new ArrayBuffer(1000), t = new Float64Array(10), r = new ArrayBuffer(8, { maxByteLength: 64 }), s = new SharedArrayBuffer(100); r.resize(16)", cancellationToken: Ct);
        other.Evaluate("var b = new Uint8Array(7)", cancellationToken: Ct);
        Assert.Equal(1000 + 80 + 16 + 100, Bytes(main));
        Assert.Equal(7, Bytes(other));

        // The constructor's realm has the buffer, whoever calls it.
        main.Global.Set("other", JsValue.FromObject(other.Global), JsValue.FromObject(main.Global));
        main.Evaluate("var c = new other.ArrayBuffer(3); a.transfer(0)", cancellationToken: Ct);
        Assert.Equal(80 + 16 + 100, Bytes(main));
        Assert.Equal(10, Bytes(other));
    }

    [Fact]
    public void HostMadeAndClonedBuffersCountInTheirRealm()
    {
        var engine = new ScriptEngine();
        JsRealm other = engine.CreateRealm();
        engine.MainRealm.TrackArrayBuffers();
        other.TrackArrayBuffers();

        JsObject held = other.NewArrayBuffer(new byte[50]);
        JsObject copy = other.NewArrayBuffer(5);
        SerializedValue sent = engine.Serialize(engine.Evaluate("var s = new SharedArrayBuffer(9); s", cancellationToken: Ct));
        JsValue first = engine.MainRealm.Deserialize(sent);
        JsValue second = engine.MainRealm.Deserialize(sent);
        Assert.Equal(55, Bytes(other));

        // Three SharedArrayBuffers over one block.
        Assert.Equal(9, Bytes(engine.MainRealm));
        GC.KeepAlive((held, copy, first, second));
    }

    [Fact]
    public void CollectedBuffersStopCounting()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.TrackArrayBuffers();
        engine.Evaluate("for (let i = 0; i < 1000; i++) new ArrayBuffer(1024)", cancellationToken: Ct);

        // A few can still be held by what the engine keeps for reuse.
        Assert.InRange(Bytes(engine.MainRealm), 0, 16 * 1024);
    }

    [Fact]
    public void ARealmThatWasNotAskedToCountSaysSo()
    {
        var engine = new ScriptEngine();
        Assert.Throws<InvalidOperationException>(() => engine.MainRealm.LiveArrayBufferBytes());
    }
}
