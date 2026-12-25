using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An error of the engine that a host function throws is in the log, so a replay throws it without running the function, whose state
/// the calls that were not run again have not changed.
/// </summary>
public sealed class ThrownErrorReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "pick" calls back into script, and on its fourth call throws what "make" says instead.
    private static (string Ran, ReplayResult Replay, int Threw) Run(string script, Func<ScriptEngine, JsValue[], JsException> make, bool trace = false)
    {
        int calls = 0;
        int threw = 0;
        JsException? kept = null;
        void Install(ScriptEngine e)
        {
            e.DefineGlobalFunction("pick", 2, (_, a) =>
            {
                if (++calls == 4)
                {
                    threw++;
                    throw make(e, a.ToArray());
                }

                return e.Call(a[0], default, [], Ct);
            });
            e.DefineGlobalFunction("raise", 1, (_, a) =>
            {
                threw++;
                throw kept ??= make(e, a.ToArray());
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Install, ExplainErrors = false });
        string ran = Outcome(() => engine.Evaluate(script, "a.js", Ct).ToString()!);
        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Install, Trace = trace }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        if (replay.Exception is null)
        {
            Assert.Equal(ran, replay.Value.ToString());
        }
        else
        {
            Assert.Equal(ran, replay.Exception.Message);
        }

        return (ran, replay, threw);
    }

    private static string Outcome(Func<string> run)
    {
        try
        {
            return run();
        }
        catch (JsException e)
        {
            return e.Message;
        }
    }

    private const string Nested = "var s = ''; var D = 0; function f() { D++; try { if (D < 6) pick(f, DESC) } catch (x) { s = SEEN } } f(); D + s";

    private const string Shape = "[x.name, x.message, x instanceof RangeError, x instanceof Error, Object.getOwnPropertyNames(x).join('|'), x.stack].join()";

    private static string Script(string seen, string extra = "0") => Nested.Replace("SEEN", seen, StringComparison.Ordinal).Replace("DESC", extra, StringComparison.Ordinal);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnErrorTheFunctionMadeReplaysWithoutRunningIt(bool trace)
    {
        var (ran, _, threw) = Run(Script(Shape), static (e, _) => e.MainRealm.NewException("RangeError", "x"), trace);
        Assert.StartsWith("4RangeError,x,true,true,", ran, StringComparison.Ordinal);
        Assert.Contains("at pick", ran, StringComparison.Ordinal);
        Assert.Equal(1, threw);
    }

    [Fact]
    public void AnErrorWithItsOwnPrototypeReplays()
    {
        var (ran, _, threw) = Run(
            "class Gone extends Error {} " + Script("[x instanceof Gone, String(x), x.stack].join()", "Gone.prototype"),
            static (e, a) => new JsException(JsValue.FromObject(e.MainRealm.NewErrorObject(a[1].AsObject!, "Gone", "away"))));
        Assert.StartsWith("4true,Error: away,Gone: away", ran, StringComparison.Ordinal);
        Assert.Equal(1, threw);
    }

    [Fact]
    public void AStackNotYetReadStillFollowsANameSetFirst()
    {
        var (ran, _, _) = Run(Script("(x.name = 'Renamed', x.stack)"), static (e, _) => e.MainRealm.NewException("TypeError", "t"));
        Assert.StartsWith("4Renamed: t\n", ran, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorScriptMadeAndTheFunctionPassesOnIsTheSameObject()
    {
        var (ran, _, threw) = Run(
            "var mine = new RangeError('m'); mine.g = () => 1; " + Script("String(x === mine)", "mine"),
            static (_, a) => new JsException(a[1]));
        Assert.Equal("4true", ran);
        Assert.Equal(1, threw);
    }

    [Fact]
    public void AnErrorScriptHoldsAndTheFunctionNeverReceivedStaysThatObject()
    {
        // Thrown by a callback and thrown on anew: script holds it, so a replay must not throw a copy.
        static void Install(ScriptEngine e) => e.DefineGlobalFunction("relay", 1, (_, a) =>
        {
            try
            {
                return e.Call(a[0], default, [], Ct);
            }
            catch (JsException x)
            {
                throw new JsException(x.Value);
            }
        });

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Install, ExplainErrors = false });
        string ran = engine.Evaluate("var mine = new RangeError('m'), s; try { relay(() => { throw mine }) } catch (x) { s = x === mine } s", "a.js", Ct).ToString()!;
        Assert.Equal("true", ran);
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Install, Trace = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(ran, replay.Value.ToString());
    }

    [Theory]
    [InlineData("var seen = []; for (let i = 0; i < 2; i++) { try { raise() } catch (x) { seen.push(x) } } [seen[0] === seen[1], seen[0].stack].join()")]
    [InlineData("var first; function g() { try { raise() } catch (x) { first = x } } g(); var second; try { raise() } catch (x) { second = x } [first === second, second.stack].join()")]
    public void AnErrorTheHostKeptIsOneObjectInTheReplayToo(string script)
    {
        var (ran, _, _) = Run(script, static (e, _) => e.MainRealm.NewException("Error", "kept"));
        Assert.StartsWith("true,Error: kept", ran, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorMadeBeforeTheCallKeepsItsStack()
    {
        // Made while no script ran, so its stack has none of the frames of the call that throws it.
        static void Install(ScriptEngine e)
        {
            JsException early = e.MainRealm.NewException("Error", "early");
            e.DefineGlobalFunction("fail", 0, (_, _) => throw early);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Install, ExplainErrors = false });
        string ran = engine.Evaluate("var s; try { fail() } catch (x) { s = x.stack } s", "a.js", Ct).ToString()!;
        Assert.Equal("Error: early", ran);
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Install, Trace = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(ran, replay.Value.ToString());
    }

    [Fact]
    public void AnUncaughtErrorOfAHostFunctionEndsTheReplayTheSameWay()
    {
        var (ran, replay, threw) = Run("function f() { pick(f) } f()", static (e, _) => e.MainRealm.NewException("RangeError", "x"));
        Assert.Equal("RangeError: x", replay.Exception!.Message);
        Assert.Equal(1, threw);
        Assert.NotNull(ran);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnErrorAPlatformMemberThrowsKeepsItsNumberWhereTheMemberRunsAgain(bool trace)
    {
        var brand = new JsBrand("Box");
        void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            JsInterface box = realm.DefineInterface(new JsInterfaceDefinition("Box", brand));
            box.Operation("open", 0, (_, _) => throw realm.NewException("RangeError", "shut"));
            realm.DefineData(realm.Global, "b", JsValue.FromObject(box.NewObject(new object())));
            engine.DefineGlobalFunction("call", 2, (_, a) => engine.Call(a[0], default, [a[1]], Ct));
            engine.DefineGlobalFunction("again", 1, (_, a) => throw new JsException(a[0]));
        }

        // The errors and the object passed afterwards take numbers in the same order in both runs.
        const string Text = """
            var out = [];
            for (let i = 0; i < 2; i++) {
              let first, later = { i };
              try { b.open() } catch (x) { first = x }
              try { again(first) } catch (x) { out.push(x === first, call(v => v === first, x)) }
              out.push(call(v => v === later, later));
            }
            out.join()
            """;
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        string ran = engine.Evaluate(Text, "a.js", Ct).ToString()!;
        Assert.Equal("true,true,true,true,true,true", ran);
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Configure, Trace = trace }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(ran, replay.Value.ToString());
    }

    // Recorded by 1.6.0: "var s=''; try { err() } catch (x) { s = x.name + x.message } s", err throwing NewError("RangeError", "x"). The
    // function runs again there, as it did.
    [Fact]
    public void ARecordingOfVersion160StillRunsTheFunctionAgain()
    {
        int runs = 0;
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(Convert.FromBase64String("T0VSTAIPBmVycgABfHZhciBzPScnOyB0cnkgeyBlcnIoKSB9IGNhdGNoICh4KSB7IHMgPSB4Lm5hbWUgKyB4Lm1lc3NhZ2UgfSBzCGEuanMLAAAGZXJyAw4A")),
            new ReplayOptions
            {
                Trace = false,
                Configure = e => e.DefineGlobalFunction("err", 0, (_, _) =>
                {
                    runs++;
                    throw e.MainRealm.NewException("RangeError", "x");
                }),
            },
            Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal("RangeErrorx", replay.Value.AsString);
        Assert.Equal(1, runs);
    }
}
