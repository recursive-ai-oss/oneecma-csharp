using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Generators, async functions and <c>for await</c> used at each of the last levels before recursion is refused, so that the RangeError
/// comes at every step of starting, resuming and completing them. Their frames are reused: a replay, which reuses none, must see the
/// same, the pools must hold only frames that are done with, and later calls must not disturb one another.
/// </summary>
public sealed class DeepResumptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Frames are several times larger in a Debug build: the small thread needs more for the same number of levels.
#if DEBUG
    private const int SmallStackKb = 1024;
#else
    private const int SmallStackKb = 512;
#endif

    private static readonly string[] Suspendables = ["sg", "cg", "dg", "af", "ag", "ys", "poisoned", "loop", "adown", "gdown"];

    private const string Setup = """
        var out = [], n = 0;
        function* sg(a) { var b = a + 1; { let c = b; yield c; } try { yield b + 1 } finally { b++ } return b; }
        function* cg(a) { try { yield 1 } catch (e) { yield 2 } yield* sg(a); return a }
        function* dg(a) { return yield* sg(a) }
        async function af(a) { var b = a; for await (const x of [a, Promise.resolve(a)]) b += x; return await b; }
        async function* ag(a) { yield a; yield (await a) + 1; return a }
        async function* ys(a) { try { yield* ag(a) } catch (e) { yield e.name } }
        var pp = Promise.resolve(1);
        Object.defineProperty(pp, 'constructor', { get() { return [Promise].map(x => x)[0] } });
        async function poisoned(k) { try { await pp; return k } catch (e) { return e.name } }
        async function loop(k) { try { for await (const x of [pp, k]) {} return k } catch (e) { return e.name } }
        function note(k, p) { p.then(v => out.push(k + '=' + JSON.stringify(v)), e => out.push(k + '!' + e.name)) }
        function level(k) {
          try { var g = sg(k); out.push(g.next().value, g.next().value, g.next().value, g.next().done) } catch (e) { out.push(k + e.name) }
          try { var h = cg(k); h.next(); out.push(h.throw(0).value, h.next().value, h.next().value, h.next().value) } catch (e) { out.push(k + e.name) }
          try { for (const x of dg(k)) out.push(x) } catch (e) { out.push(k + e.name) }
          try { sg(k).return(1); var r = dg(k); r.next(); r.return(2); r.next() } catch (e) { out.push(k + e.name) }
          try { note(k + 'a', af(k)) } catch (e) { out.push(k + e.name) }
          try { var a = ag(k); note(k + 'b', a.next()); note(k + 'c', a.next()); note(k + 'd', a.next()); note(k + 'e', a.next()) } catch (e) { out.push(k + e.name) }
          try { var y = ys(k); note(k + 'f', y.next()); note(k + 'g', y.return(pp)); note(k + 'h', y.next()) } catch (e) { out.push(k + e.name) }
          try { note(k + 'i', ys(k).return(pp)); note(k + 'j', ag(k).throw(k)) } catch (e) { out.push(k + e.name) }
          try { note(k + 'p', poisoned(k)); note(k + 'l', loop(k)) } catch (e) { out.push(k + e.name) }
        }
        function here() { if (n < 40) level(++n) }
        """;

    // How the script gets to the limit. The levels it passes on the way back are where level() runs.
    private static readonly string[] Descents =
    [
        "function down() { try { down() } catch (e) {} here() } down()",
        "function down() { try { [1].forEach(down) } catch (e) {} here() } down()",
        "function* gdown() { try { gdown().next() } catch (e) {} here() } gdown().next()",
        "async function adown() { var p; try { p = adown() } catch (e) {} here(); await p } adown().catch(e => {})",
    ];

    // The results of everything above, then calls of the same functions interleaved, which a frame handed out twice would disturb.
    private const string Canary = """
        var live = [], after = [];
        for (var i = 0; i < 24; i++) { var g = sg(i * 10); g.next(); live.push(g); var c = cg(i * 10); c.next(); live.push(c); }
        for (var i = 0; i < 24; i++) { af(i).then(v => after.push(v)); poisoned(i).then(v => after.push(v)); loop(i).then(v => after.push(v)); }
        for (const g of live) after.push(g.next().value);
        for (const g of live) after.push(g.next().value);
        """;

    public static TheoryData<int, bool> Cases()
    {
        var cases = new TheoryData<int, bool>();
        for (int descent = 0; descent < 4; descent++)
        {
            cases.Add(descent, false);
            cases.Add(descent, true);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ARefusalAtAnyStepLeavesThePoolsSoundAndReplays(int descent, bool compiled)
    {
        foreach ((int stackKb, int maxCallDepth) in ((int, int)[])[(SmallStackKb, 10_000), (1536, 150)])
        {
            EngineLimits Limits() => new() { MaxCallDepth = maxCallDepth };
            ScriptEngine? engine = null;
            string recorded = OnThread(stackKb, () =>
            {
                engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = Limits(), ThrowOnUnhandledRejection = false });
                engine.Evaluate(Setup, cancellationToken: CancellationToken.None);
                engine.Evaluate(Descents[descent], cancellationToken: CancellationToken.None);
                AssertPools(engine);
                engine.Evaluate(Canary, cancellationToken: CancellationToken.None);
                AssertPools(engine);
                return engine.Evaluate("n + '|' + out.join() + '|' + after.join()", cancellationToken: CancellationToken.None).ToString()!;
            });

            string[] parts = recorded.Split('|');
            Assert.True(parts.Length == 3, recorded);
            Assert.Equal("40", parts[0]);
            Assert.Contains("RangeError", parts[1], StringComparison.Ordinal);
            // Each generator goes on where it was: sg gives a + 2 and then returns it, the sg that cg delegates to gives a + 1 and
            // then a + 2. The async results (3a, a and a of each) follow once the jobs have run.
            string[] after = parts[2].Split(',');
            Assert.Equal(96 + 72, after.Length);
            for (int i = 0; i < 24; i++)
            {
                Assert.Equal($"{(i * 10) + 2}", after[2 * i]);
                Assert.Equal($"{(i * 10) + 1}", after[(2 * i) + 1]);
                Assert.Equal($"{(i * 10) + 2}", after[48 + (2 * i)]);
                Assert.Equal($"{(i * 10) + 2}", after[49 + (2 * i)]);
                foreach (int v in (int[])[i * 3, i, i])
                {
                    Assert.Contains($"{v}", after[96..]);
                }
            }

            Assert.True(engine!.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
            Assert.Contains(LogTag.Resumption, Tags(engine.RecordLog));
            foreach (int replayKb in (int[])[256, 16384])
            {
                string replayed = OnThread(replayKb, () =>
                {
                    ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = Limits(), ThrowOnUnhandledRejection = false }, CancellationToken.None);
                    return r.Divergence ?? r.Value.ToString()!;
                });
                Assert.Equal(recorded, replayed);
            }
        }
    }

    // next() at the bottom of a recursion is refused for the call depth or the stack; the generator goes on from where it was.
    [Theory]
    [InlineData(512, 10_000, false)]
    [InlineData(512, 10_000, true)]
    [InlineData(4096, 150, false)]
    [InlineData(4096, 150, true)]
    public void ARefusedResumptionLeavesTheGeneratorWhereItWas(int stackKb, int maxCallDepth, bool compiled)
    {
        const string Script = """
            function* g() { var i = 0; for (;;) yield ++i }
            var sync = g(), later = (async function*() { var i = 0; for (;;) yield ++i })(), refused = 0, got = [];
            sync.next(); later.next().then(r => got.push(r.value));
            function down() {
              try { down() } catch (e) {}
              if (refused < 1) { try { sync.next(); } catch (e) { refused++ } later.next().then(r => got.push('a' + r.value), e => got.push(e.name)) }
            }
            down();
            """;
        EngineLimits Limits() => new() { MaxCallDepth = maxCallDepth };
        ScriptEngine? engine = null;
        string recorded = OnThread(stackKb, () =>
        {
            engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = Limits() });
            engine.Evaluate(Script, cancellationToken: CancellationToken.None);
            return engine.Evaluate("var n = sync.next(); later.next().then(r => got.push(r.done)); refused + ' ' + n.done + ' ' + (n.value > 1)", cancellationToken: CancellationToken.None).ToString()!;
        });
        Assert.Equal("1 false true", recorded);
        Assert.Equal("false", engine!.Evaluate("String(got[got.length - 1])", cancellationToken: Ct).ToString());
        foreach (int replayKb in (int[])[256, 16384])
        {
            string replayed = OnThread(replayKb, () =>
            {
                ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = Limits() }, CancellationToken.None);
                return r.Divergence ?? "same";
            });
            Assert.Equal("same", replayed);
        }
    }

    // A pooled frame is one of a completed call that nothing holds on to, and is there once.
    private static void AssertPools(ScriptEngine engine)
    {
        foreach (string name in Suspendables)
        {
            if (engine.Evaluate("typeof " + name + " === 'function' ? " + name + " : null", cancellationToken: CancellationToken.None).AsObject is not ScriptFunction fn)
            {
                continue;
            }

            var seen = new HashSet<Frame>();
            for (int i = 0; i < fn.Code.FreeCount; i++)
            {
                Frame f = fn.Code.FreeFrames![i];
                Assert.True(seen.Add(f), name + ": one frame twice in the pool");
                Assert.True(f.Owner is null && f.Caller is null && f.Env is null && f.Func is null, name + ": a pooled frame still in use");
            }
        }
    }

    private static List<LogTag> Tags(RecordLog log)
    {
        var reader = new LogReader(log);
        var tags = new List<LogTag>();
        while (reader.HasMore)
        {
            LogTag tag = reader.Tag();
            tags.Add(tag);
            reader.SkipBody(tag);
        }

        return tags;
    }

    private static string OnThread(int stackKb, Func<string> work)
    {
        string result = "";
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    result = e.ToString();
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        return result;
    }
}
