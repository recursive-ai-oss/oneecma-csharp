namespace RecursiveAI.OneEcma.Tests;

/// <summary>Host access to ArrayBuffer, SharedArrayBuffer, typed arrays and DataView: filling script's buffers in place, making and detaching buffers, and replay of both.</summary>
public sealed class HostBufferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    /// <summary>Defines <c>fill(view, byte)</c>: fills the view's bytes in place with a pattern starting at <paramref name="start"/>, and returns the view (as getRandomValues does).</summary>
    private static void DefineFill(ScriptEngine e, byte start)
        => e.DefineGlobalFunction("fill", 1, (_, a) =>
        {
            JsObject view = a[0].AsObject!;
            Span<byte> bytes = e.MainRealm.GetWritableBytes(view);
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)(start + i);
            }

            return a[0];
        });

    private static ScriptEngine WithFill(byte start = 0xA0, EngineLimits? limits = null)
        => new(new ScriptEngineOptions { Configure = e => DefineFill(e, start), Limits = limits ?? new EngineLimits() });

    // ---- the getRandomValues shape -------------------------------------------------------------

    [Fact]
    public void AHostFunctionFillsATypedArrayInPlaceAndReturnsIt()
    {
        ScriptEngine engine = WithFill();
        JsValue v = engine.Evaluate("const u = new Uint8Array(6); const r = fill(u); [r === u, Array.from(u).join()].join('|')", "t.js", Ct);
        Assert.Equal("true|160,161,162,163,164,165", v.AsString);
    }

    [Fact]
    public void FillingASubarrayTouchesExactlyItsBytes()
    {
        ScriptEngine engine = WithFill(1);
        JsValue v = engine.Evaluate("const b = new Uint8Array(8); fill(b.subarray(2, 5)); Array.from(b).join()", "t.js", Ct);
        Assert.Equal("0,0,1,2,3,0,0,0", v.AsString);
    }

    [Fact]
    public void FillingAWiderViewAndADataViewWorks()
    {
        ScriptEngine engine = WithFill(1);
        JsValue v = engine.Evaluate("const buf = new ArrayBuffer(8); fill(new DataView(buf, 4, 2)); fill(new Uint16Array(buf, 0, 1)); new Uint8Array(buf).join()", "t.js", Ct);
        Assert.Equal("1,2,0,0,1,2,0,0", v.AsString);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void FillAndDetachBehaveTheSameInBothModes(ExecutionMode mode)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Configure = e => DefineFill(e, 3) });
        string v = Show(engine, engine.Evaluate("const b = new ArrayBuffer(4); const u = new Uint8Array(b); fill(u); const s = Array.from(u).join(); b.transfer(); s + '|' + u.length + '|' + b.detached", "t.js", Ct));
        Assert.Equal("3,4,5,6|0|true", v);
    }

    [Fact]
    public void ARecordedFillReplaysWithoutRunningTheHostFunction()
    {
        ScriptEngine engine = WithFill(0xA0);
        string recorded = Show(engine, engine.Evaluate("const u = new Uint8Array(5); const w = fill(u); [w === u, Array.from(u).join()].join('|')", "t.js", Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        // The replay's host function would write different bytes; the log has the recorded ones, so they must win.
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()),
            new ReplayOptions { Trace = false, Configure = e => DefineFill(e, 0x10) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
        Assert.Equal("true|160,161,162,163,164", recorded);
    }

    [Fact]
    public void AFillFollowedByAnErrorIsExplainedFromAReplay()
    {
        ScriptEngine engine = WithFill();
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("const u = new Uint8Array(3); fill(u);\nu.nope.deeper", "t.js", Ct));
        Assert.DoesNotContain("explanation unavailable", e.Report!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AHostFunctionThatThrowsAfterFillingStillReplaysTheWrite()
    {
        static void Define(ScriptEngine e, byte start)
            => e.DefineGlobalFunction("fillThrow", 1, (_, a) =>
            {
                Span<byte> bytes = e.MainRealm.GetWritableBytes(a[0].AsObject!);
                bytes.Fill(start);
                throw new InvalidOperationException("no more entropy");
            });
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = e => Define(e, 7) });
        string recorded = Show(engine, engine.Evaluate("const u = new Uint8Array(3); let m; try { fillThrow(u); } catch (e) { m = e.message; } m + Array.from(u)", "t.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = e => Define(e, 99) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
        Assert.Equal("InvalidOperationException: no more entropy7,7,7", recorded);
    }

    [Fact]
    public void AHostFunctionThatRunsAgainMatchesItsLoggedWrites()
    {
        // The function also returns a host-made object, which cannot be logged, so a replay runs it again and its fill is real.
        static void Define(ScriptEngine e)
            => e.MainRealm.DefineData(e.MainRealm.Global, "fillAndWrap", JsValue.FromObject(e.MainRealm.NewFunction("fillAndWrap", 1, (_, a) =>
            {
                e.MainRealm.GetWritableBytes(a[0].AsObject!).Fill(5);
                JsObject box = e.MainRealm.NewObject(null);
                e.MainRealm.DefineData(box, "view", a[0]);
                return JsValue.FromObject(e.MainRealm.NewFunction("again", 0, (_, _) => JsValue.FromNumber(1)));
            })));
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Define });
        string recorded = Show(engine, engine.Evaluate("const u = new Uint8Array(2); const f = fillAndWrap(u); typeof f + Array.from(u)", "t.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Define }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
        Assert.Equal("function5,5", recorded);
    }

    [Fact]
    public void WritingThroughASpanOutsideAHostFunctionMakesTheRunNotReplayable()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("globalThis.u = new Uint8Array(4); globalThis.keep = () => u;", "t.js", Ct);
        JsObject u = engine.GetProperty(engine.MainRealm.Global, "u").AsObject!;
        engine.MainRealm.GetWritableBytes(u).Fill(3);
        Assert.False(engine.RecordLog.IsReplayable);
        Assert.Contains("WriteBytes", engine.RecordLog.NotReplayableReason, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteBytesIsReplayedWhereverTheHostMakesIt()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("globalThis.u = new Uint8Array(6); globalThis.dv = new DataView(u.buffer, 2, 3);", "t.js", Ct);
        JsRealm realm = engine.MainRealm;
        realm.WriteBytes(engine.GetProperty(realm.Global, "dv").AsObject!, [9, 8], 1);
        realm.WriteBytes(engine.GetProperty(realm.Global, "u").AsObject!, [1]);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        string recorded = Show(engine, engine.Evaluate("Array.from(u).join()", "end.js", Ct));
        Assert.Equal("1,0,0,9,8,0", recorded);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void WriteBytesRefusesWhatDoesNotFit()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("globalThis.u = new Uint8Array(4);", "t.js", Ct);
        JsObject u = engine.GetProperty(engine.MainRealm.Global, "u").AsObject!;
        JsException e = Assert.Throws<JsException>(() => engine.MainRealm.WriteBytes(u, [1, 2, 3], 2));
        Assert.Contains("RangeError", e.Report!.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => engine.MainRealm.WriteBytes(engine.MainRealm.NewObject(), [1]));
    }

    // ---- creating ------------------------------------------------------------------------------

    [Fact]
    public void ABufferMadeByTheHostIsAnOrdinaryArrayBuffer()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject buffer = realm.NewArrayBuffer(8);
        Assert.True(JsRealm.IsArrayBuffer(buffer));
        Assert.True(JsRealm.IsBufferSource(buffer));
        Assert.False(JsRealm.IsShared(buffer));
        Assert.False(JsRealm.IsResizable(buffer));
        Assert.Equal(8, JsRealm.GetBufferByteLength(buffer));
        realm.GetWritableBytes(buffer)[3] = 42;
        realm.DefineData(realm.Global, "b", JsValue.FromObject(buffer));
        Assert.Equal("true|8|42", Show(engine, engine.Evaluate("[b instanceof ArrayBuffer, b.byteLength, new Uint8Array(b)[3]].join('|')", "t.js", Ct)));
    }

    [Fact]
    public void AnArrayBufferOverGivenBytesSharesThemWithoutCopying()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        byte[] bytes = [1, 2, 3, 4];
        JsObject buffer = realm.NewArrayBuffer(bytes);
        bytes[0] = 77;
        Assert.Equal(77, realm.GetBytes(buffer)[0]);
        realm.DefineData(realm.Global, "b", JsValue.FromObject(buffer));
        engine.Evaluate("new Uint8Array(b)[1] = 66;", "t.js", Ct);
        Assert.Equal(66, bytes[1]);

        JsObject copy = realm.NewArrayBuffer(new ReadOnlySpan<byte>(bytes));
        bytes[2] = 0;
        Assert.Equal(3, realm.GetBytes(copy)[2]);
    }

    [Fact]
    public void AResizableBufferGrowsAndShrinksAndLengthTrackingViewsFollow()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject buffer = realm.NewArrayBuffer(4, 16);
        Assert.True(JsRealm.IsResizable(buffer));
        Assert.Equal(16, JsRealm.GetMaxByteLength(buffer));
        JsObject tracking = realm.NewTypedArray(JsTypedArrayKind.Uint16Array, buffer, 2);
        JsObject fixedView = realm.NewTypedArray(JsTypedArrayKind.Uint8Array, buffer, 1, 3);
        JsViewInfo info = JsRealm.GetViewInfo(tracking);
        Assert.True(info.IsLengthTracking);
        Assert.Equal(1, info.Length);
        Assert.Equal(2, info.ByteLength);
        Assert.Equal(JsTypedArrayKind.Uint16Array, info.Kind);
        Assert.Equal(2, info.ElementSize);
        Assert.Same(buffer, info.Buffer);

        realm.DefineData(realm.Global, "b", JsValue.FromObject(buffer));
        engine.Evaluate("b.resize(10)", "t.js", Ct);
        Assert.Equal(4, JsRealm.GetViewInfo(tracking).Length);
        Assert.Equal(8, realm.GetBytes(tracking).Length);
        Assert.Equal(3, realm.GetBytes(fixedView).Length);

        // Shrinking below the fixed view's end puts it out of bounds (10.4.5.14); the tracking view still has what remains.
        engine.Evaluate("b.resize(3)", "t.js", Ct);
        JsViewInfo gone = JsRealm.GetViewInfo(fixedView);
        Assert.True(gone.IsOutOfBounds);
        Assert.Equal(0, gone.Length);
        Assert.Equal(0, gone.ByteLength);
        Assert.Equal(1, gone.ByteOffset);
        JsException e = Assert.Throws<JsException>(() => realm.GetBytes(fixedView));
        Assert.Contains("out of bounds", e.Message, StringComparison.Ordinal);
        Assert.Contains("TypeError", e.Report!.ToString(), StringComparison.Ordinal);

        // A length-tracking view whose offset is beyond the buffer is out of bounds too; at the end exactly it is empty and fine.
        engine.Evaluate("b.resize(2)", "t.js", Ct);
        Assert.False(JsRealm.GetViewInfo(tracking).IsOutOfBounds);
        Assert.Equal(0, realm.GetBytes(tracking).Length);
        engine.Evaluate("b.resize(1)", "t.js", Ct);
        Assert.True(JsRealm.GetViewInfo(tracking).IsOutOfBounds);
    }

    [Fact]
    public void ADataViewReportsItsBytesAndItsBounds()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject buffer = realm.NewArrayBuffer(8, 8);
        JsObject dv = realm.NewDataView(buffer, 2, 4);
        JsViewInfo info = JsRealm.GetViewInfo(dv);
        Assert.True(info.IsDataView);
        Assert.Null(info.Kind);
        Assert.Equal(4, info.ByteLength);
        Assert.Equal(2, info.ByteOffset);
        Assert.Equal(4, realm.GetBytes(dv).Length);
        Assert.False(info.IsLengthTracking);
        JsObject whole = realm.NewDataView(buffer, 1);
        Assert.Equal(7, realm.GetBytes(whole).Length);
        Assert.Throws<JsException>(() => realm.NewDataView(buffer, 9));
        Assert.Throws<JsException>(() => realm.NewTypedArray(JsTypedArrayKind.Int32Array, buffer, 1));
        Assert.Throws<ArgumentException>(() => realm.NewDataView(dv));
    }

    [Fact]
    public void ATypedArrayWithItsOwnBufferHasTheRightKindAndLength()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        foreach (JsTypedArrayKind kind in Enum.GetValues<JsTypedArrayKind>())
        {
            JsObject view = realm.NewTypedArray(kind, 3);
            JsViewInfo info = JsRealm.GetViewInfo(view);
            Assert.Equal(kind, info.Kind);
            Assert.Equal(3, info.Length);
            Assert.Equal(3 * info.ElementSize, realm.GetBytes(view).Length);
            Assert.True(JsRealm.IsTypedArray(view));
        }
    }

    [Fact]
    public void ASharedBufferIsSharedAndItsBytesAreReadable()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject shared = realm.NewSharedArrayBuffer(4, 8);
        Assert.True(JsRealm.IsSharedArrayBuffer(shared));
        Assert.False(JsRealm.IsArrayBuffer(shared));
        Assert.True(JsRealm.IsShared(shared));
        Assert.True(JsRealm.IsResizable(shared));
        Assert.Equal(4, JsRealm.GetBufferByteLength(shared));
        JsObject view = realm.NewTypedArray(JsTypedArrayKind.Uint8Array, shared);
        Assert.True(JsRealm.IsShared(view));
        Assert.Equal(4, realm.GetBytes(view).Length);
        realm.DefineData(realm.Global, "s", JsValue.FromObject(shared));
        engine.Evaluate("s.grow(6); new Uint8Array(s)[5] = 9;", "t.js", Ct);
        Assert.Equal(6, realm.GetBytes(shared).Length);
        Assert.Equal(9, realm.GetBytes(shared)[5]);
        Assert.Equal(6, realm.GetBytes(view).Length);
        Assert.Throws<ArgumentException>(() => realm.Detach(shared));
    }

    [Fact]
    public void AllocationsAreChargedToTheMemoryLimit()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 1 << 20 } });
        JsRealm realm = engine.MainRealm;
        _ = realm.NewArrayBuffer(100_000);
        JsLimitException e = Assert.Throws<JsLimitException>(() => realm.NewArrayBuffer(2 << 20));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.Throws<JsLimitException>(() => realm.NewArrayBuffer(new byte[2 << 20]));
        Assert.Throws<JsLimitException>(() => realm.NewSharedArrayBuffer(1, 2 << 20));
        Assert.Throws<JsLimitException>(() => realm.NewTypedArray(JsTypedArrayKind.Float64Array, 1 << 20));
    }

    [Fact]
    public void BadArgumentsAreArgumentExceptionsAndSpecErrorsAreJsExceptions()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        Assert.Throws<ArgumentOutOfRangeException>(() => realm.NewArrayBuffer(-1));
        Assert.Throws<ArgumentException>(() => realm.GetBytes(realm.NewObject()));
        Assert.Throws<ArgumentException>(() => JsRealm.GetViewInfo(realm.NewArrayBuffer(1)));
        Assert.Throws<ArgumentException>(() => JsRealm.IsDetached(realm.Global));
        Assert.Throws<JsException>(() => realm.NewArrayBuffer(10, 5));
    }

    // ---- detaching -----------------------------------------------------------------------------

    [Fact]
    public void DetachingIsSeenByScriptAsTheSpecSays()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject buffer = realm.NewArrayBuffer(8);
        JsObject view = realm.NewTypedArray(JsTypedArrayKind.Uint8Array, buffer);
        realm.DefineData(realm.Global, "b", JsValue.FromObject(buffer));
        realm.DefineData(realm.Global, "u", JsValue.FromObject(view));
        Assert.False(JsRealm.IsDetached(buffer));
        realm.Detach(buffer);
        Assert.True(JsRealm.IsDetached(buffer));
        Assert.True(JsRealm.IsDetached(view));
        realm.Detach(buffer);
        Assert.Equal("0|0|0|0|true", Show(engine, engine.Evaluate("[b.byteLength, u.length, u.byteLength, u.byteOffset, b.detached].join('|')", "t.js", Ct)));
        Assert.Equal("TypeError", Show(engine, engine.Evaluate("try { u.fill(1); 'no' } catch (e) { e.constructor.name }", "t.js", Ct)));
        Assert.Equal("TypeError", Show(engine, engine.Evaluate("try { new Uint8Array(b); 'no' } catch (e) { e.constructor.name }", "t.js", Ct)));
        Assert.Equal("TypeError", Show(engine, engine.Evaluate("try { b.slice(0); 'no' } catch (e) { e.constructor.name }", "t.js", Ct)));
        Assert.True(JsRealm.GetViewInfo(view).IsOutOfBounds);
        Assert.Equal(0, JsRealm.GetBufferByteLength(buffer));
        JsException e = Assert.Throws<JsException>(() => realm.GetBytes(buffer));
        Assert.Contains("detached", e.Message, StringComparison.Ordinal);
        Assert.Throws<JsException>(() => realm.GetWritableBytes(view));
        Assert.Throws<JsException>(() => realm.WriteBytes(view, [1]));
    }

    [Fact]
    public void ADetachKeyIsRequiredToDetach()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject buffer = realm.NewArrayBuffer(4);
        JsValue key = JsValue.FromString("owner");
        JsRealm.SetDetachKey(buffer, key);
        JsException e = Assert.Throws<JsException>(() => realm.Detach(buffer));
        Assert.Contains("detach key", e.Message, StringComparison.Ordinal);
        Assert.Throws<JsException>(() => realm.Detach(buffer, JsValue.FromString("other")));
        Assert.False(JsRealm.IsDetached(buffer));
        realm.Detach(buffer, key);
        Assert.True(JsRealm.IsDetached(buffer));
    }

    private static void DefineKeyed(ScriptEngine e)
        => e.DefineGlobalFunction("keyed", 0, (_, _) =>
        {
            JsObject buffer = e.MainRealm.NewArrayBuffer(new byte[] { 1, 2 }, 4);
            JsRealm.SetDetachKey(buffer, JsValue.FromString("owner"));
            return JsValue.FromObject(buffer);
        });

    [Theory]
    [InlineData("transfer")]
    [InlineData("transferToFixedLength")]
    public void ScriptCannotTransferABufferWithADetachKey(string method)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = DefineKeyed });
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("keyed()." + method + "()", "t.js", Ct));
        Assert.StartsWith("TypeError: ArrayBuffer is not detachable and could not be cloned.", e.Message, StringComparison.Ordinal);
        string report = e.Report!.ToString();
        Assert.Contains("set a detach key", report, StringComparison.Ordinal);
        Assert.DoesNotContain("explanation unavailable", report, StringComparison.Ordinal);

        // The buffer keeps its bytes and stays attached; a copy is still allowed.
        const string Script = "const b = keyed(); let n; try { b.METHOD(1); } catch (x) { n = x.name; } [n, b.detached, b.byteLength, new Uint8Array(b).join(' '), b.slice().byteLength].join()";
        Assert.Equal("TypeError,false,2,1 2,2", Show(engine, engine.Evaluate("{" + Script.Replace("METHOD", method, StringComparison.Ordinal) + "}", "t.js", Ct)));

        // ECMA-262 25.1.3.3: the length is converted and the detached check made before the key; allocation comes after it.
        const string Order = """
            const c = keyed(), seen = [];
            const t = (v) => { try { c.METHOD(v); seen.push('moved'); } catch (x) { seen.push(x.name + (x.message.includes('detached ArrayBuffer') ? ' detached' : '')); } };
            t({ valueOf() { seen.push('valueOf'); return 1; } });
            t(-1);
            t(2 ** 40);
            seen.join()
            """;
        Assert.Equal("valueOf,TypeError,RangeError,TypeError", Show(engine, engine.Evaluate("{" + Order.Replace("METHOD", method, StringComparison.Ordinal) + "}", "t.js", Ct)));

        JsObject gone = engine.Evaluate("globalThis.d = keyed()", "t.js", Ct).AsObject!;
        engine.MainRealm.Detach(gone, JsValue.FromString("owner"));
        e = Assert.Throws<JsException>(() => engine.Evaluate("d." + method + "()", "t.js", Ct));
        Assert.Contains("on a detached ArrayBuffer", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTest262HostCannotDetachABufferWithADetachKey()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { InstallTest262Host = true, Configure = DefineKeyed });
        Assert.Equal("TypeError,false", Show(engine, engine.Evaluate("const b = keyed(); let n; try { $262.detachArrayBuffer(b); } catch (x) { n = x.name; } [n, b.detached].join()", "t.js", Ct)));
    }

    [Fact]
    public void ADetachByAHostFunctionReplaysAndScriptTransferStillWorks()
    {
        static void Define(ScriptEngine e)
            => e.DefineGlobalFunction("take", 1, (_, a) =>
            {
                e.MainRealm.Detach(a[0].AsObject!);
                return JsValue.Undefined;
            });
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Define });
        string recorded = Show(engine, engine.Evaluate("const b = new ArrayBuffer(8); const u = new Uint8Array(b); take(b); [b.byteLength, u.length, b.detached, new ArrayBuffer(2).transfer(4).byteLength].join()", "t.js", Ct));
        Assert.Equal("0,0,true,4", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = e => e.DefineGlobalFunction("take", 1, (_, _) => JsValue.Undefined) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void AFillOfAViewWhoseBufferIsDetachedIsRefused()
    {
        ScriptEngine engine = WithFill();
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("const b = new ArrayBuffer(4); const u = new Uint8Array(b); b.transfer(); fill(u);", "t.js", Ct));
        Assert.Contains("TypeError", e.Report!.ToString(), StringComparison.Ordinal);
        Assert.Contains("detached", e.Report.ToString(), StringComparison.Ordinal);
    }

    // ---- host-made buffers crossing --------------------------------------------------------------

    [Fact]
    public void ABufferTheHostMakesAndHandsBackReplaysByRunningTheFunctionAgain()
    {
        static void Define(ScriptEngine e)
            => e.DefineGlobalFunction("make", 1, (_, a) =>
            {
                JsRealm realm = e.MainRealm;
                JsObject buffer = realm.NewArrayBuffer(4);
                realm.GetWritableBytes(buffer).Fill(8);
                realm.WriteBytes(buffer, [1], 1);
                return JsValue.FromObject(buffer);
            });
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Define });
        string recorded = Show(engine, engine.Evaluate("const b = make(); Array.from(new Uint8Array(b)).join()", "t.js", Ct));
        Assert.Equal("8,1,8,8", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Define }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }
}
