using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Compiled code calls some built-ins by a form of their own, without the bookkeeping of a call (Translator.CallBuiltin, Builtins/ShortForms.cs). Nothing
/// that is counted or seen may tell: the result, where a run ends for every budget of steps and bytes and for a stop request, the bill, the
/// number of the built-in call and of the question for stack.
/// </summary>
public sealed class DirectBuiltinTests
{
    // ONEECMA_BUILTIN_SWEEP=full: every budget; else a few of each case, at places that differ from case to case.
    private static readonly bool Full = Environment.GetEnvironmentVariable("ONEECMA_BUILTIN_SWEEP") == "full";

    // Each case calls built-ins that have a short form and spends steps or bytes in or beside them.
    private const string Cases =
        """
        function one(f, a) { return f(a); }
        function through(f, o, k) { return f.call(o, k); }
        function pair(f, a, b) { return [f(a), f(b)]; }
        var half = 'abcdefghijklmnop'.repeat(20), shared = {};
        var cases = {
          mapSet: function () { var m = new Map(); for (var i = 0; i < 30; i++) m.set(i, i); return m.size + m.get(7) + m.get('q'); },
          weakSet: function () { var m = new WeakMap(), k = [{}, {}, {}, {}]; for (var i = 0; i < 12; i++) m.set(k[i & 3], i); return m.get(k[1]) + (m.has(shared) ? 1 : 0); },
          push: function () { var a = []; for (var i = 0; i < 70; i++) a.push(i); return a.length + a.indexOf(60) + (a.includes(65) ? 1 : 0) + a.indexOf('no'); },
          keys: function () { var n = 0, o = { a: 1, b: 2, c: 3, d: 4, e: 5 }; for (var i = 0; i < 20; i++) n += Object.keys(o).length + Object.keys(shared).length; return n; },
          texts: function () { var n = 0; for (var i = 0; i < 20; i++) n += half.indexOf('q') + (half.includes('pa') ? 1 : 0) + (half.startsWith(half) ? 1 : 0) + half.trim().length + String(i).length; return n; },
          rope: function () { var s = 'r'; for (var i = 0; i < 12; i++) { s = s + half + i; if (i % 4 === 3) s.indexOf('q'); } return s.trim().length + (new Map([[s, 1]]).get(s + '')); },
          objects: function () { var n = 0, o = { a: 1, b: 2 }; for (var i = 0; i < 40; i++) { if (o.hasOwnProperty('b')) n++; if (Array.isArray(o)) n++; if (Object.is(o, o)) n++; if (Object.isExtensible(o)) n++; if (Object.getPrototypeOf(o) === Object.prototype) n++; n += Reflect.get(o, 'a', o) + Math.clz32(n) + Array(3).length; } return n; },
          longKey: function () { var k = 'k'.repeat(5000), m = new Map([['a', 1]]), n = 0; for (var i = 0; i < 6; i++) { m.set(k, i); n += m.get(k); } return n; },
          declines: function () { var p = new Proxy([], {}), n = 0; for (var i = 0; i < 10; i++) { if (Array.isArray(p)) n++; if (Object.isExtensible(p)) n++; n += Object.keys(p).length; try { shared.hasOwnProperty({ toString: function () { throw i; } }); } catch (e) { n += e; } } return n; },
          stop: function () { var m = new Map(), n = 0; for (var i = 0; i < 9; i++) { m.set(i, i); if (i === 5) stopNow(); n += i; if (m.has(i)) n++; } return n; },
          stopPush: function () { var a = []; for (var i = 0; i < 9; i++) { if (i === 5) stopNow(); a.push(i); } return a.length; },
          stopKeys: function () { stopNow(); return Object.keys(shared).length; },
          stopThrow: function () { stopNow(); try { return shared.hasOwnProperty(Symbol()) ; } finally { shared.x; } },
          through: function () { var n = 0, has = Object.prototype.hasOwnProperty, o = { a: 1, b: 2 }, m = new Map([['a', 5]]); for (var i = 0; i < 20; i++) { if (has.call(o, 'a')) n++; if (has.call(o, 'c')) n += 100; if (has.call([1], '0')) n++; n += Array.isArray.call(null, o) ? 1 : 2; n += Map.prototype.get.call(m, 'a') + Object.keys.call(null, o).length + 'a b'.indexOf.call('a b', 'b') + ''.trim.call(' x ').length; } return n; },
          codes: function () { var n = 0, s = 'abc', r = s; r += half; for (var i = -1; i < 12; i++) { n += (s.charCodeAt(i) | 0) + (r.charCodeAt(i) | 0) + r.charCodeAt(1.5) + s.charCodeAt('1') + (''.charCodeAt.call(s, i) | 0); } return n; },
          codesRope: function () { var n = 0, r = 'r'; for (var i = 0; i < 20; i++) { r = r + half + i; n += r.charCodeAt(r.length - 1) + (r.charCodeAt(r.length) | 0); } return n; },
          swapped: function () { var n = 0, fs = [Array.isArray, Array.isArray, Array.isArray, Object.isExtensible, function (x) { return x.length === 2; }, Object.keys, Array.isArray.bind(null), new Proxy(Array.isArray, {})]; for (var i = 0; i < 48; i++) n += one(fs[i % 8], [i, 2]) ? 1 : 0; return n; },
          notCallable: function () { var n = 0; for (var i = 0; i < 24; i++) { try { n += one(i % 6 === 5 ? (i % 4 ? undefined : i) : Array.isArray, []) ? 1 : 0; } catch (e) { n += e.message.length + e.stack.length; } } return n; },
          swappedThrough: function () { var n = 0, has = Object.prototype.hasOwnProperty, own = function (k) { return k === 'a'; }, odd = function () { return true; }; own.call = function () { return 3; }; odd.call = Function.prototype.call; var fs = [has, has, own, has, odd, Object.prototype.propertyIsEnumerable, has, Reflect.has]; for (var i = 0; i < 48; i++) { try { n += +through(fs[i % 8], shared, 'a'); } catch (e) { n += e.message.length; } } return n; },
          shadowed: function () { var n = 0; for (var i = 0; i < 40; i++) { var o = i % 5 === 4 ? { hasOwnProperty: function (k) { return k + '!'; } } : { x: i }; n += String(o.hasOwnProperty('x')).length; var a = [1]; if (i % 7 === 6) a.push = function (v) { return this.length + v; }; n += a.push(i) + a.length; } return n; },
          inTry: function () { var n = 0, has = Object.prototype.hasOwnProperty; for (var i = 0; i < 24; i++) { try { n += has.call(i % 6 === 5 ? null : shared, 'q') ? 1 : 2; n += one(Array.isArray, []) ? 1 : 0; if (Array.isArray(i % 4 ? [] : 1)) n += 'abc'.charCodeAt(i % 4); } catch (e) { n += e.message.length + e.stack.length; } finally { n++; } } return n; },
          declinedThrough: function () { var n = 0, has = Object.prototype.hasOwnProperty, p = new Proxy({ a: 1 }, {}); for (var i = 0; i < 12; i++) { n += has.call(p, 'a') ? 1 : 0; n += has.call('text', 'length') ? 1 : 0; try { has.call(shared, { toString: function () { throw i; } }); } catch (e) { n += e; } try { has.call(undefined, 'a'); } catch (e) { n += e.stack.length; } } return n; },
          stopThrough: function () { var n = 0, has = Object.prototype.hasOwnProperty; for (var i = 0; i < 9; i++) { if (i === 5) stopNow(); n += 'abc'.charCodeAt(i % 3); if (has.call(shared, 'z')) n++; } return n; },
          // the other forms, and what they decline: every one of them once through f.call as well
          forms: function () { var n = 0, s = new Set([1, 'a']), w = new WeakMap([[shared, 4]]), a = [1, 'b', , 3], P = Object.getPrototypeOf; for (var i = 0; i < 12; i++) { n += (s.has('a') ? 1 : 0) + (s.has(i) ? 1 : 0) + w.get(shared) + (w.has(a) ? 1 : 0) + (P(a) === Array.prototype ? 1 : 0) + (Reflect.get(a, 'length') | 0) + (Reflect.get(a, 1) === 'b' ? 1 : 0) + a.indexOf(3) + (a.includes(undefined) ? 1 : 0) + (Object.is(NaN, 0 / 0) ? 1 : 0) + String(null).length + String({}).length + 'abc'.indexOf('c') + ' a '.trim().length; } return n; },
          formsThrough: function () { var n = 0, s = new Set([1, 'a']), w = new WeakMap(), m = new Map(), a = []; for (var i = 0; i < 12; i++) { Array.prototype.push.call(a, i); Map.prototype.set.call(m, i, a); WeakMap.prototype.set.call(w, m, i); n += (Set.prototype.has.call(s, 'a') ? 1 : 0) + WeakMap.prototype.get.call(w, m) + Reflect.get.call(null, a, i) + Array.prototype.indexOf.call(a, i) + (Array.prototype.includes.call(a, 'x') ? 1 : 0) + Math.clz32.call(null, i) + String.call(null, i).length + Array.call(null, i).length + (Object.is.call(null, i, 3) ? 1 : 0) + 'q'.startsWith.call('qa', 'q'); } return n; },
          tooFew: function () { var n = 0; for (var i = 0; i < 12; i++) { n += (Array.isArray() ? 1 : 0) + String().length + [1].indexOf() + (Array.isArray.call() ? 1 : 0) + 'ab'.indexOf('b', 1) + new Map().get.call(new Map(), 1, 2); } return n + ''; },
          wrongReceiver: function () { var n = 0; for (var i = 0; i < 12; i++) { try { Map.prototype.get.call(i % 2 ? {} : new Map(), 1); n++; } catch (e) { n += e.message.length + e.stack.length; } } return n; },
          frozen: function () { var n = 0; for (var i = 0; i < 12; i++) { var a = [1]; if (i % 3 === 2) Object.freeze(a); try { n += a.push(i); } catch (e) { n += e.message.length + e.stack.length; } } return n; },
          thrown: function () { var n = 0, has = Object.prototype.hasOwnProperty; for (var i = 0; i < 12; i++) { try { has.call(shared, { toString: function () { throw new Error('key ' + i); } }); } catch (e) { n += e.stack.length; } } return n; },
          stopCall: function () { stopNow(); return Array.isArray.call(null, []); },
        };
        // and the same in functions with a frame
        for (var n of Object.keys(cases)) cases[n + 'Framed'] = new Function('return ' + cases[n].toString().replace('{', '{ if (arguments.length > 9) return arguments; '))();
        function run(name) { var f = cases[name]; return f() + 0; }
        """;

    private const string Threads = "var has = Object.prototype.hasOwnProperty, shared = { a: 1 }, deep = 0;\n"
        + "function warm(n) { return n === 0 ? 0 : (has.call(shared, 'a') ? 1 : 0) + warm(n - 1); }\nfor (var i = 0; i < 60; i++) warm(8);\n"
        + "function down(n) { deep = n; Array.isArray.call(null, n); has.call(shared, 'b'); return [n + 1].map(down)[0]; }\n"
        + "function key(n) { deep = n; return has.call(shared, { toString: function () { return String(key(n + 1)); } }); }\n"
        + "var out = []; for (var r = 0; r < 12; r++) { try { DIVE(0); } catch (e) { out.push(e.name, e.message, DEPTH); } warm(8); }\nout.join()";

    /// <summary>What compiles: the first form only, all forms, and the same with every guess wrong.</summary>
    public static TheoryData<int, int, bool> Tiers() => new()
    {
        { 20, 1_000_000, false },
        { 20, 5, false },
        { 20, 5, true },
    };

    [Theory]
    [MemberData(nameof(Tiers))]
    public void EveryBudgetEndsTheRunAtTheSamePlace(int compileAfter, int hotAfter, bool wrong)
    {
        (List<string> interpreted, List<string> compiled) = OnThread(16 << 20, wrong, () => (Outcomes(0, 0), Outcomes(compileAfter, hotAfter)));
        Assert.Equal(interpreted.Count, compiled.Count);
        for (int i = 0; i < interpreted.Count; i++)
        {
            Assert.Equal(interpreted[i], compiled[i]);
        }
    }

    private static List<string> Outcomes(int compileAfter, int hotAfter)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            ExplainErrors = false,
            CompileHotCode = compileAfter > 0,
            CompileThreshold = compileAfter,
            HotThreshold = hotAfter,
            Log = new RecordLog(0),
            Limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, MaxCallDepth = 10_000 },
        });
        engine.RealmForTests.MethodNow(engine.RealmForTests.Global, "stopNow", 0, (_, _, _) =>
        {
            engine.Interrupt();
            return default;
        });
        engine.Evaluate(Cases, "cases.js", ct);
        string[] names = engine.ToDisplayString(engine.Evaluate("Object.keys(cases).join()", "names.js", ct)).Split(',');
        var outcomes = new List<string>();
        foreach (string name in names)
        {
            for (int i = 0; i < 150; i++)
            {
                Outcome(engine, name, null, null);
            }
        }

        int at = 0;
        foreach (string name in names)
        {
            outcomes.Add(Outcome(engine, name, null, null));
            if (name.StartsWith("stop", StringComparison.Ordinal))
            {
                continue;
            }

            at++;
            for (long b = Full ? 0 : at % 7; b < 400; b += Full ? 1 : 7)
            {
                outcomes.Add(Outcome(engine, name, b, null));
            }

            for (long b = Full ? 0 : at % 16 * 8; b < 9000; b += Full ? 8 : 128)
            {
                outcomes.Add(Outcome(engine, name, null, b));
            }
        }

        return outcomes;
    }

    private static FieldInfo Field(string name) => typeof(Agent).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly FieldInfo FuelTotal = Field("_fuelTotal");
    private static readonly FieldInfo Unpolled = Field("_unpolled");
    private static readonly FieldInfo AllocationLimit = Field("_allocationLimit");

    private static string Outcome(ScriptEngine engine, string name, long? steps, long? bytes)
    {
        Agent agent = engine.AgentInternal;
        FuelTotal.SetValue(agent, steps ?? 1_000_000_000L);
        agent.Fuel = 0;
        Unpolled.SetValue(agent, 0L);
        long before = agent.Allocated;
        AllocationLimit.SetValue(agent, bytes is { } b ? before + b : long.MaxValue);
        string text;
        try
        {
            JsValue v = engine.Evaluate("run('" + name + "')", "run.js", TestContext.Current.CancellationToken);
            text = "ok " + (v.IsNumber ? v.AsNumber.ToString(CultureInfo.InvariantCulture) : v.AsString);
        }
        catch (JsLimitException e)
        {
            text = "limit " + e.Kind + " " + (bytes is null ? e.Message : "") + " " + string.Join(" ", e.Frames.Select(f => f.Function + "@" + f.Span.Start));
        }
        catch (JsException e)
        {
            text = "threw " + e.Message + " " + string.Join(" ", e.Frames.Select(f => f.Function + "@" + f.Span.Start));
        }

        return name + " steps " + steps + " bytes " + bytes + ": " + text + " | calls " + agent.NativeCalls + " checks " + agent.StackChecks + " left " + agent.FuelRemaining
            + " billed " + (agent.Allocated - before) + " unpolled " + Unpolled.GetValue(agent);
    }

    /// <summary>
    /// The recording has the number of the question for stack that was refused, and a replay refuses the same one: whichever of the two ran
    /// compiled. On a small thread the stack ends the recursion, on a large one the engine's limit for nested built-ins, which is met at
    /// one depth in every tier.
    /// </summary>
    [Theory]
    [InlineData("down", 256 << 10, false)]
    [InlineData("key", 256 << 10, false)]
    [InlineData("down", 256 << 10, true)]
    [InlineData("down", 64 << 20, false)]
    [InlineData("key", 64 << 20, false)]
    [InlineData("key", 64 << 20, true)]
    public void ARefusalForWantOfStackReplays(string dive, int threadBytes, bool wrong)
    {
        bool small = threadBytes < 1 << 20;
        string source = Threads.Replace("DIVE", dive, StringComparison.Ordinal).Replace("DEPTH", "deep", StringComparison.Ordinal);
        var seen = new List<string>();
        foreach (int compileAfter in (int[])[0, 20, 3])
        {
            (RecordLog log, string value) = OnThread(threadBytes, wrong, () =>
            {
                ScriptEngine engine = Make(compileAfter);
                return (engine.RecordLog, engine.ToDisplayString(engine.Evaluate(source, "dive.js", TestContext.Current.CancellationToken)));
            });
            Assert.Contains("RangeError", value, StringComparison.Ordinal);
            Assert.True(log.IsReplayable, log.NotReplayableReason);
            foreach (bool trace in (bool[])[false, true])
            {
                string replayed = OnThread(64 << 20, wrong, () =>
                {
                    ReplayResult replay = ScriptEngine.Replay(log, new ReplayOptions { Trace = trace, Limits = Limits() }, TestContext.Current.CancellationToken);
                    return replay.Divergence is { } diverged ? "diverged: " + diverged : replay.TraceBudgetExceeded ? value : replay.Engine.ToDisplayString(replay.Value);
                });
                Assert.Equal(value, replayed);
            }

            seen.Add(value);
        }

        if (!small)
        {
            Assert.Single(seen.Distinct());
        }
    }

    private static EngineLimits Limits() => new() { MaxCallDepth = 5_000 };

    private static ScriptEngine Make(int compileAfter, int hotAfter = 5) => new(new ScriptEngineOptions
    {
        Limits = Limits(),
        CompileHotCode = compileAfter > 0,
        CompileThreshold = compileAfter,
        HotThreshold = hotAfter,
    });

    private const string Kinds = "var has = Object.prototype.hasOwnProperty, isArray = Array.isArray, o = { a: 1 };\n"
        + "function all(x, s, m) { return isArray(x) || has.call(o, 'a') && s.charCodeAt(0) + m.get(1) + Math.abs(1) + isArray.call(null, x, 1); }\n"
        + "for (var i = 0; i < 40; i++) all(1, 'x', new Map([[1, 2]])); all";

    [Fact]
    public void TheBuiltInsACallSawAreGuessed()
    {
        ScriptEngine engine = Make(20);
        FunctionCode code = ((ScriptFunction)engine.Evaluate(Kinds, "kinds.js", TestContext.Current.CancellationToken).Ref!).Code;
        Assert.NotNull(code.Compiled);
        Assert.Null(code.SeenBuiltins);
        var found = new List<string>();
        for (int cell = 0; cell < code.GuessPlan!.Count; cell++)
        {
            found.Add(code.GuessPlan.KindOf(cell) + " " + (KnownBuiltin)code.GuessPlan.ConstantOf(cell));
            Assert.Equal((KnownBuiltin)code.GuessPlan.ConstantOf(cell), code.Guesses[cell].Builtin!.Known);
        }

        Assert.Equal(["Builtin IsArray", "CallOfBuiltin FunctionCall", "CallOfBuiltin HasOwnProperty", "Builtin CharCodeAt", "Builtin MapGet"], found);
    }

    [Fact]
    public void CodeThatStaysColdNotesNothing()
    {
        ScriptEngine engine = Make(1000);
        FunctionCode code = ((ScriptFunction)engine.Evaluate(Kinds, "kinds.js", TestContext.Current.CancellationToken).Ref!).Code;
        Assert.Null(code.SeenBuiltins);
    }

    private const string Shared = "function probe(keys, has, get, o, m) { var r = keys(o), n = r.length + (has.call(o, 'a') ? 1 : 0) + get.call(m, 1); return [n, Object.getPrototypeOf(r) === Array.prototype]; }\n"
        + "function fails(get) { try { get.call({}, 1); return 'no error'; } catch (e) { return [e instanceof TypeError, e.message, e.stack]; } }\n"
        + "function many(parts) { var out; for (var i = 0; i < 50; i++) out = [probe(parts.keys, parts.has, parts.get, { a: 1 }, new Map([[1, 2]])), fails(parts.get)]; return out.join(); }\n"
        + "var parts = { keys: Object.keys, has: Object.prototype.hasOwnProperty, get: Map.prototype.get };";

    /// <summary>Code that guessed the built-ins of one realm is called with those of another, from either realm, and after the first is released.</summary>
    [Fact]
    public void TheBuiltInsOfAnotherRealmAreTheirOwn()
    {
        List<string> interpreted = Realms(0);
        Assert.Equal(interpreted, Realms(20));
        Assert.Equal(interpreted, Realms(3));
        Assert.NotEqual(interpreted[0].Split('|')[0], interpreted[1].Split('|')[0]);
    }

    private static List<string> Realms(int compileAfter)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ScriptEngine engine = Make(compileAfter);
        PreparedSource shared = PreparedSource.Script(Shared, "shared.js");
        JsRealm main = engine.MainRealm;
        JsRealm other = engine.CreateRealm();
        var seen = new List<string>();
        main.Evaluate(shared, ct);
        other.Evaluate(shared, ct);
        main.Set(main.Global, "theirs", other.Evaluate("parts", "o.js", ct));
        other.Set(other.Global, "theirs", main.Evaluate("parts", "m.js", ct));
        Note(main, "many(parts)");
        Note(main, "many(theirs)");
        Note(other, "many(theirs)");
        Note(other, "many(parts)");
        engine.ReleaseRealm(other);
        Note(main, "many(parts)");
        return seen;

        void Note(JsRealm realm, string source)
        {
            long steps = engine.AgentInternal.FuelRemaining, bytes = engine.AgentInternal.Allocated;
            JsValue v = realm.Evaluate(source, "r.js", ct);
            Agent agent = engine.AgentInternal;
            seen.Add(v.AsString + "|calls " + agent.NativeCalls + " checks " + agent.StackChecks + " steps " + (steps - agent.FuelRemaining) + " bytes " + (agent.Allocated - bytes));
        }
    }

    private static T OnThread<T>(int bytes, bool wrong, Func<T> run)
    {
        T result = default!;
        ExceptionDispatchInfo? failed = null;
        var thread = new Thread(
            () =>
            {
                GuessPlan.GuessWrong = wrong;
                try
                {
                    result = run();
                }
                catch (Exception e)
                {
                    failed = ExceptionDispatchInfo.Capture(e);
                }
            },
            bytes);
        thread.Start();
        thread.Join();
        failed?.Throw();
        return result;
    }
}
