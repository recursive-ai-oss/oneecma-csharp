using System.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A <c>WeakMap</c>'s values are held by its keys: long chains do not stall the collector, and entries still die.</summary>
public class WeakMapLifetimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Engine() => new(new ScriptEngineOptions { InstallTest262Host = true });

    private static double Number(ScriptEngine e, string script) => e.Evaluate(script, "t.js", Ct).AsNumber;

    private static string Text(ScriptEngine e, string script) => e.ToDisplayString(e.Evaluate(script, "t.js", Ct));

    [Theory]
    [InlineData("let m = new WeakMap(), h = {}, k = h; for (let i = 0; i < N; i++) m.set(k, k = {});")]
    [InlineData("let m = new WeakMap(), h = {}, k = h; for (let i = 0; i < N; i++) m.set(k, k = { i });")]
    [InlineData("let m = new WeakMap(), h = {}, k = h; for (let i = 0; i < N; i++) m.set(k, { next: k = {} });")]
    [InlineData("let a = new WeakMap(), b = new WeakMap(), h = {}, k = h; for (let i = 0; i < N; i++) (i & 1 ? a : b).set(k, k = {});")]
    [InlineData("let m = new WeakMap(), h = Symbol(), k = h; for (let i = 0; i < N; i++) m.set(k, k = Symbol());")]
    public void AFullCollectionOverALongChainIsFast(string script)
    {
        ScriptEngine engine = Engine();
        engine.Evaluate(script.Replace("N", "50000", StringComparison.Ordinal), "chain.js", Ct);
        var time = Stopwatch.StartNew();
        GC.Collect();
        // Quadratic marking took minutes here; the bound leaves room for a loaded machine.
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(20), $"a full collection took {time.Elapsed}");
        GC.KeepAlive(engine);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("Object.freeze({})")]
    [InlineData("new Proxy({}, { get() { throw 1; }, set() { throw 2; }, defineProperty() { throw 3; } })")]
    [InlineData("Symbol('k')")]
    [InlineData("Symbol.iterator")]
    [InlineData("(function () {})")]
    [InlineData("$262.createRealm().global.Object()")]
    public void EveryKindOfKeyWorksWithSeveralMaps(string key)
    {
        const string Script = """
            const k = KEY, maps = Array.from({ length: 6 }, () => new WeakMap());
            const out = [];
            maps.forEach((m, i) => { out.push(m.has(k), m.get(k) === undefined); m.set(k, i); m.set(k, i * 10); });
            out.push(maps.map(m => m.get(k)).join(), maps.map(m => m.has(k)).every(x => x));
            out.push(maps[0].delete(k), maps[0].delete(k), maps[3].delete(k), maps[0].has(k), maps[3].has(k));
            out.push(maps.map(m => m.get(k)).join());
            maps[3].set(k, 'again'); maps[0].set(k, undefined);
            out.push(maps[0].has(k), maps.map(m => m.get(k)).join(), maps[1].getOrInsert(k, 9), maps[2].getOrInsertComputed(k, () => 9));
            out.join(' ')
            """;
        const string Expected = "false true false true false true false true false true false true 0,10,20,30,40,50 true true false true false false ,10,20,,40,50 true ,10,20,again,40,50 10 20";
        Assert.Equal(Expected, Text(Engine(), Script.Replace("KEY", key, StringComparison.Ordinal)));
    }

    [Fact]
    public void APrototypeKeepsItsEntriesAndItsChildShapes()
    {
        const string Script = """
            const early = {}, late = {}, m = new WeakMap();
            const a = Object.create(early); a.x = 1; m.set(early, 'e');
            m.set(late, 'l'); const b = Object.create(late); b.x = 2;
            const c = Object.create(early); c.x = 3; const d = Object.create(late); d.x = 4;
            [m.get(early), m.get(late), a.x + b.x + c.x + d.x, Object.getPrototypeOf(d) === late].join()
            """;
        Assert.Equal("e,l,10,true", Text(Engine(), Script));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void AValueThatRefersBackToItsKeyDiesWithTheKey(int maps)
    {
        ScriptEngine engine = Engine();
        engine.Evaluate("""
            var maps = Array.from({ length: MAPS }, () => new WeakMap()), freed = [];
            var reg = new FinalizationRegistry(h => freed.push(h));
            (function () {
              const key = {};
              maps.forEach((m, i) => { const value = { back: key }; m.set(key, value); reg.register(value, 'value' + i); });
              reg.register(key, 'key');
            })();
            """.Replace("MAPS", maps.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), "a.js", Ct);
        engine.Evaluate("$262.gc();", "b.js", Ct);
        Assert.Equal(maps + 1, Number(engine, "freed.length"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("Object.create(null)")]
    [InlineData("'text'.repeat(1000).split('')")]
    public void TheValueOfADeadMapGoesThoughItsKeyLives(string value)
    {
        (ScriptEngine engine, List<WeakReference> values) = Watching();
        engine.Evaluate("var key = {}; (function () { var value = VALUE; new WeakMap().set(key, value); watch(value); })();".Replace("VALUE", value, StringComparison.Ordinal), "a.js", Ct);
        Collect(engine);
        Assert.False(values[0].IsAlive);
        GC.KeepAlive(engine);
    }

    [Fact]
    public void MapsInTurnOverOneKeyLeaveNothingBehind()
    {
        (ScriptEngine engine, List<WeakReference> values) = Watching();
        var key = engine.Evaluate("var key = {}, kept = new WeakMap(); kept.set(key, 'kept'); key", "a.js", Ct).AsObject!;
        for (int round = 0; round < 20; round++)
        {
            engine.Evaluate("(function () { for (let i = 0; i < 500; i++) { const v = { i }; new WeakMap().set(key, v); if (i % 100 == 0) watch(v); } })();", "b.js", Ct);
            Collect(engine);
        }

        Assert.Equal(0, values.Count(v => v.IsAlive));
        Assert.Equal(1, Assert.IsType<KeyData>(key.WeakData).Places);
        Assert.Equal("kept", Text(engine, "kept.get(key)"));
    }

    [Fact]
    public void DeletingAndSettingAgainKeepsOnePlace()
    {
        ScriptEngine engine = Engine();
        var key = engine.Evaluate("var key = {}, a = new WeakMap(), b = new WeakMap(); for (let i = 0; i < 100000; i++) { a.set(key, i); a.delete(key); b.set(key, i); b.delete(key); } a.set(key, 'a'); key", "a.js", Ct).AsObject!;
        Assert.Equal(2, Assert.IsType<KeyData>(key.WeakData).Places);
        Assert.Equal("a false", Text(engine, "a.get(key) + ' ' + b.has(key)"));
    }

    [Fact]
    public void AMapOutlivesManyShortLivedKeys()
    {
        ScriptEngine engine = Engine();
        engine.Evaluate("var m = new WeakMap(), kept = Array.from({ length: 100 }, (_, i) => { const k = {}; m.set(k, i); return k; });", "a.js", Ct);
        for (int round = 0; round < 20; round++)
        {
            engine.Evaluate("for (let i = 0; i < 2000; i++) m.set({}, i);", "b.js", Ct);
            GC.Collect();
        }

        Assert.Equal("true", Text(engine, "String(kept.every((k, i) => m.get(k) === i))"));
    }

    // Maps die on the finalizer thread while the engines that own the keys read, write and delete other maps' entries of the same keys.
    [Fact]
    public void MapsDyingWhileTheirKeysAreInUseLoseAndMixUpNothing()
    {
        const string Setup = """
            var keys = Array.from({ length: 50 }, () => ({})), lasting = Array.from({ length: 3 }, () => new WeakMap());
            function round(r) {
              for (const [i, k] of keys.entries()) {
                const short = [new WeakMap(), new WeakMap(), new WeakMap()];
                for (const [j, m] of short.entries()) m.set(k, r * 1000 + i * 10 + j);
                for (const [j, m] of lasting.entries()) m.set(k, 'l' + i + j + r);
                for (const [j, m] of short.entries()) if (m.get(k) !== r * 1000 + i * 10 + j) return 'short ' + r;
                for (const [j, m] of lasting.entries()) if (m.get(k) !== 'l' + i + j + r) return 'lasting ' + r;
                if (!lasting[1].delete(k) || lasting[1].has(k)) return 'delete ' + r;
                const fresh = new WeakMap();
                if (fresh.has(k)) return 'fresh ' + r;
                fresh.set(k, r);
                if (fresh.get(k) !== r) return 'fresh value ' + r;
              }
              return '';
            }
            """;
        bool done = false;
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            try
            {
                ScriptEngine engine = Engine();
                engine.Evaluate(Setup, "s.js", Ct);
                for (int r = 0; r < 300; r++)
                {
                    string bad = Text(engine, "round(" + r.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
                    if (bad.Length > 0)
                    {
                        failures.Enqueue(bad);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                failures.Enqueue(e.ToString());
            }
        })).ToList();
        var collector = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                GC.Collect(1);
                Thread.Sleep(2);
            }
        });
        collector.Start();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Volatile.Write(ref done, true);
        collector.Join();
        Assert.Empty(failures);
    }

    [Fact]
    public void AMemoryLimitAmongNewMapsAndEntriesLeavesNothingBroken()
    {
        for (long limit = 200_000; limit < 400_000; limit += 3_333)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = limit }, ExplainErrors = false });
            Assert.Throws<JsLimitException>(() => engine.Evaluate("var key = {}; for (;;) { const m = new WeakMap(); m.set(key, {}); m.set({}, {}); }", "a.js", Ct));
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    // A host can hand one symbol to engines on different threads, each of which has maps of its own.
    [Fact]
    public void EnginesThatShareASymbolOnSeveralThreadsSeeOnlyTheirOwnEntries()
    {
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        for (int round = 0; round < 40 && failures.IsEmpty; round++)
        {
            JsValue[] symbols = Enumerable.Range(0, 500).Select(_ => JsRealm.NewSymbol("shared")).ToArray();
            using var together = new Barrier(2);
            var threads = Enumerable.Range(0, 2).Select(i => i == 0 ? "A" : "B").Select(tag => new Thread(() =>
            {
                try
                {
                    ScriptEngine engine = Engine();
                    engine.DefineGlobalFunction("symbol", 1, (_, a) =>
                    {
                        together.SignalAndWait(Ct);
                        return symbols[(int)a[0].AsNumber];
                    });
                    string bad = Text(engine, "const m = new WeakMap(), n = new WeakMap(), ks = []; for (let i = 0; i < 500; i++) { const k = symbol(i); ks.push(k); m.set(k, 'TAG' + i); n.set(k, i); } ks.filter((k, i) => m.get(k) !== 'TAG' + i || n.get(k) !== i).length + ''".Replace("TAG", tag, StringComparison.Ordinal));
                    if (bad != "0")
                    {
                        failures.Enqueue(tag + ": " + bad);
                    }
                }
                catch (Exception e)
                {
                    failures.Enqueue(e.Message);
                    together.RemoveParticipant();
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
        }

        Assert.Empty(failures);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(17)]
    public void DeadMapsLeaveNoDictionaryOnAKey(int maps)
    {
        ScriptEngine engine = Engine();
        var key = engine.Evaluate("var key = {}; (function () { for (let i = 0; i < MAPS; i++) new WeakMap().set(key, i); })(); key".Replace("MAPS", maps.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), "a.js", Ct).AsObject!;
        Collect(engine);
        KeyData data = Assert.IsType<KeyData>(key.WeakData);
        Assert.Equal(0, data.Places);
        Assert.False(data.HasFurtherPlaces);
        GC.KeepAlive(engine);
    }

    // The host's object is found dead together with the map, and its finalizer hands the map back.
    private sealed class Reviver(JsValue map, System.Collections.Concurrent.ConcurrentQueue<JsValue> revived)
    {
        ~Reviver() => revived.Enqueue(map);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Drop(ScriptEngine engine, System.Collections.Concurrent.ConcurrentQueue<JsValue> revived) =>
        _ = new Reviver(engine.Evaluate("(function () { const m = new WeakMap(); m.set({}, 1); return m; })()", "d.js", Ct), revived);

    [Fact]
    public void AMapThatAHostFinalizerBringsBackStaysUsable()
    {
        ScriptEngine engine = Engine();
        var revived = new System.Collections.Concurrent.ConcurrentQueue<JsValue>();
        Drop(engine, revived);
        Collect(engine);
        Assert.True(revived.TryDequeue(out JsValue map), "the map was not brought back");
        engine.DefineGlobalFunction("revived", 0, (_, _) => map);
        Assert.Equal("true", Text(engine, "const m = revived(), ks = []; for (let i = 0; i < 100; i++) { ks.push({}); m.set(ks[i], i); } String(ks.every((k, i) => m.get(k) === i))"));
    }

    // Each error keeps the .NET exception that wraps the error before it. Kept in a ConditionalWeakTable, 6,000 of them took over 10 s
    // for one full collection.
    [Fact]
    public void AFullCollectionOverAChainOfWrappedHostErrorsIsFast()
    {
        ScriptEngine engine = Engine();
        engine.DefineGlobalFunction("run", 1, (_, a) =>
        {
            try
            {
                return engine.MainRealm.Call(a[0], default);
            }
            catch (JsException e)
            {
                throw new InvalidOperationException("wrapped", e);
            }
        });
        engine.Evaluate("var p; for (let i = 0; i < 6000; i++) { try { run(() => { throw p }) } catch (x) { p = x } }", "c.js", Ct);
        var time = Stopwatch.StartNew();
        GC.Collect();
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(5), $"a full collection took {time.Elapsed}");
        GC.KeepAlive(engine);
    }

    private static (ScriptEngine, List<WeakReference>) Watching()
    {
        ScriptEngine engine = Engine();
        var values = new List<WeakReference>();
        JsRealm realm = engine.MainRealm;
        realm.DefineData(realm.Global, "watch", JsValue.FromObject(realm.NewFunction("watch", 1, (_, a) =>
        {
            values.Add(new WeakReference(a[0].AsObject));
            return default;
        })), JsAttributes.Writable);
        return (engine, values);
    }

    // Later script overwrites what finished frames still hold; a dead map's values go once its finalizer has run.
    private static void Collect(ScriptEngine engine)
    {
        engine.Evaluate("(function f(n, a, b, c) { return n ? f(n - 1, 0, 0, 0) : 0 })(30)", "clear.js", Ct);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        GC.Collect();
    }
}
