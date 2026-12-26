namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <see cref="JsInterface.Operations"/> and the list form of <see cref="JsRealm.DefineDeferredData(JsObject, IReadOnlyList{string}, JsAttributes, Func{JsRealm, int, JsValue})"/>:
/// script must not be able to tell them from the single forms.
/// </summary>
public class HostBatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand Thing = new("Thing");

    private static readonly string[] Ops = ["get", "add", "item"];
    private static readonly int[] Lengths = [0, 1, 2];
    private static readonly string[] Data = ["One", "Two", "Three"];

    private sealed class Box
    {
        internal int Value;
    }

    /// <summary>What the host was asked for.</summary>
    private sealed class Asked
    {
        internal readonly List<string> Made = [];
        internal int Failures;
        internal bool Null;

        internal JsPlatformOperation Operation(int index)
        {
            if (Failures > 0)
            {
                Failures--;
                throw new InvalidOperationException("not yet");
            }

            if (Null)
            {
                Null = false;
                return null!;
            }

            Made.Add(Ops[index]);
            return Implementation(index);
        }

        internal static JsPlatformOperation Implementation(int index) => (self, args) => index switch
        {
            0 => JsValue.FromNumber(((Box)self.Target).Value),
            1 => JsValue.FromNumber(((Box)self.Target).Value += (int)args[0].AsNumber),
            _ => JsValue.FromString("item"),
        };

        internal JsValue Value(int index)
        {
            if (Failures > 0)
            {
                Failures--;
                throw new InvalidOperationException("not yet");
            }

            Made.Add(Data[index]);
            return JsValue.FromString(Data[index] + "!");
        }
    }

    private static void Define(JsRealm r, Asked asked, bool batch, JsExtendedAttributes flags, bool global = false)
    {
        JsInterface thing = r.DefineInterface(new JsInterfaceDefinition("Thing", Thing) { IsGlobal = global });
        if (batch)
        {
            thing.Operations(Ops, Lengths, asked.Operation, flags);
        }
        else
        {
            for (int i = 0; i < Ops.Length; i++)
            {
                thing.Operation(Ops[i], Lengths[i], Asked.Implementation(i), flags);
            }
        }

        JsObject holder = r.NewObject();
        r.DefineData(holder, "zero", JsValue.FromNumber(0));
        if (batch)
        {
            r.DefineDeferredData(holder, Data, JsAttributes.Method, (_, i) => asked.Value(i));
            r.DefineDeferredData(r.Global, Data, JsAttributes.Method, (_, i) => asked.Value(i));
        }
        else
        {
            for (int i = 0; i < Data.Length; i++)
            {
                int index = i;
                r.DefineDeferredData(holder, Data[i], JsAttributes.Method, _ => asked.Value(index));
            }

            for (int i = 0; i < Data.Length; i++)
            {
                int index = i;
                r.DefineDeferredData(r.Global, Data[i], JsAttributes.Method, _ => asked.Value(index));
            }
        }

        r.DefineData(r.Global, "holder", JsValue.FromObject(holder));
        r.DefineData(r.Global, "x", JsValue.FromObject(thing.NewObject(new Box { Value = 5 })));
        r.DefineData(r.Global, "p", JsValue.FromObject(thing.Prototype));
    }

    private static (ScriptEngine Engine, Asked Asked) Make(
        bool batch, bool compiled = false, JsExtendedAttributes flags = JsExtendedAttributes.None, bool global = false, EngineLimits? limits = null)
    {
        var asked = new Asked();
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CompileHotCode = compiled,
            CompileThreshold = compiled ? 1 : 0,
            Limits = limits ?? new EngineLimits(),
            Configure = e => Define(e.MainRealm, asked, batch, flags, global),
        });
        return (engine, asked);
    }

    private static string Run(ScriptEngine engine, string script) => engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));

    [Theory]
    [InlineData("Reflect.ownKeys(p).map(String).join() + ';' + Object.keys(p).join()")]
    [InlineData("const k = []; for (const n in x) k.push(n); k.join()")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(p, 'add'); [d.writable, d.enumerable, d.configurable, d.value.name, d.value.length, d.value === x.add, x.add === p.add]")]
    [InlineData("[x.get(), x.add(2), x.get(), x.item()].join() + String(p.item)")]
    [InlineData("try { p.add.call({}, 1) } catch (e) { e.message }")]
    [InlineData("Function.prototype.call = null; Function.prototype.x = 1; Function = 0; [p.get.x, Object.getPrototypeOf(p.get) === Object.getPrototypeOf(Math.abs)]")]
    [InlineData("Object.defineProperty(p, 'get', { enumerable: false }); [Object.keys(p), x.get()].join()")]
    [InlineData("'use strict'; delete p.get; p.add = 1; p.item.z = 2; ['get' in x, x.add, p.item.z].join()")]
    [InlineData("Object.freeze(p); [Object.isFrozen(p), x.add(1)].join()")]
    [InlineData("for (let i = 0; i < 200; i++) x.add(1), x.get(), x.item(); [x.get(), Object.keys(p)].join()")]
    [InlineData("const u = p[Symbol.unscopables]; u ? Object.keys(u).join() : 'none'")]
    [InlineData("[Object.hasOwn(x, 'get'), x.get.length, x.get()].join()")]
    [InlineData("Reflect.ownKeys(holder).join() + ';' + Reflect.ownKeys(globalThis).filter(k => k === 'One' || k === 'Two' || k === 'Three').join() + ';' + ('Two' in globalThis)")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(holder, 'Two'); [d.writable, d.enumerable, d.configurable, d.value, holder.Two === d.value]")]
    [InlineData("holder.One = 'w'; delete holder.Two; [holder.One, holder.Two, holder.Three, One, One]")]
    [InlineData("Object.defineProperty(holder, 'Two', { enumerable: true }); Object.freeze(holder); [Object.keys(holder), holder.Two, Object.isFrozen(holder)].join()")]
    [InlineData("for (let i = 0; i < 100; i++) holder.Three, Two; [holder.Three, Two]")]
    public void ScriptCannotTellTheFormsApart(string script)
    {
        foreach (bool compiled in new[] { false, true })
        {
            foreach (JsExtendedAttributes flags in new[] { JsExtendedAttributes.None, JsExtendedAttributes.Unforgeable, JsExtendedAttributes.Unscopable, JsExtendedAttributes.ReturnsPromise })
            {
                Assert.Equal(Outcome(false, flags), Outcome(true, flags));
            }

            // A [Global] interface puts its members on the global object.
            Assert.Equal(Outcome(false, JsExtendedAttributes.None, global: true), Outcome(true, JsExtendedAttributes.None, global: true));

            string Outcome(bool batch, JsExtendedAttributes flags, bool global = false)
            {
                try
                {
                    return Run(Make(batch, compiled, flags, global).Engine, script);
                }
                catch (JsException e)
                {
                    return e.Message;
                }
            }
        }
    }

    [Fact]
    public void NothingIsAskedOfTheHostBeforeItIsNeeded()
    {
        (ScriptEngine engine, Asked asked) = Make(true);
        Run(engine, "const k = []; for (const n in x) k.push(n); Object.keys(p); Object.getOwnPropertyDescriptors(p); 'One' in holder; Object.keys(holder); p.add.name");
        Assert.Empty(asked.Made);
        Assert.Equal("5,7,7,Two!,Two!", Run(engine, "[x.get(), x.add(2), x.get(), holder.Two, holder.Two]"));
        Assert.Equal(["get", "add", "Two"], asked.Made);
    }

    [Fact]
    public void AFailedFactoryIsAskedAgain()
    {
        (ScriptEngine engine, Asked asked) = Make(true);
        asked.Failures = 1;
        Assert.Contains("not yet", Run(engine, "try { x.get() } catch (e) { e.message }"), StringComparison.Ordinal);
        asked.Null = true;
        Assert.Contains("gave no operation", Run(engine, "try { x.get() } catch (e) { e.message }"), StringComparison.Ordinal);
        Assert.Equal("5", Run(engine, "x.get()"));
        asked.Failures = 1;
        Assert.Contains("not yet", Run(engine, "try { holder.One } catch (e) { e.message }"), StringComparison.Ordinal);
        Assert.Equal("One!", Run(engine, "holder.One"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BilledMemoryIsThatOfTheSingleForms(bool inScript)
    {
        long Smallest(bool batch)
        {
            // The smallest allocation limit under which the definitions and a few uses fit.
            long low = 0, high = 1 << 22;
            while (low + 1 < high)
            {
                long middle = (low + high) / 2;
                try
                {
                    var asked = new Asked();
                    var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = middle } });
                    if (inScript)
                    {
                        engine.DefineGlobalFunction("define", 0, (_, _) =>
                        {
                            Define(engine.MainRealm, asked, batch, JsExtendedAttributes.None);
                            return default;
                        });
                        Run(engine, "define(); x.get(); holder.One; Two");
                    }
                    else
                    {
                        Define(engine.MainRealm, asked, batch, JsExtendedAttributes.None);
                        Run(engine, "x.get(); holder.One; Two");
                    }

                    high = middle;
                }
                catch (Exception e) when (e is JsLimitException or JsException)
                {
                    low = middle;
                }
            }

            return high;
        }

        Assert.Equal(Smallest(false), Smallest(true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunReplaysToTheSameResult(bool compiled)
    {
        (ScriptEngine engine, Asked asked) = Make(true, compiled);
        const string Script = "[x.add(1), x.get(), x.item(), holder.Two, Three, Three, Object.keys(p)].join()";
        string recorded = Run(engine, Script);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        foreach (bool trace in new[] { false, true })
        {
            ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
            {
                Trace = trace,
                Configure = e => Define(e.MainRealm, new Asked(), true, JsExtendedAttributes.None),
            }, Ct);
            Assert.Null(replay.Divergence);
            Assert.Null(replay.Exception);
            Assert.Equal(recorded, replay.Engine.ToDisplayString(replay.Value));
        }
    }

    [Fact]
    public void AValueDotNetReadsReplays()
    {
        void Configure(ScriptEngine e)
        {
            Define(e.MainRealm, new Asked(), true, JsExtendedAttributes.None);
            e.DefineGlobalFunction("peek", 0, (_, _) => e.MainRealm.Get(e.MainRealm.Global, "Two"));
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        Assert.Equal("Two!,Two!", Run(engine, "[peek(), Two].join()"));
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Configure }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Null(replay.Exception);
    }

    [Fact]
    public void ADefinitionThatCannotBeMadeLeavesThoseBeforeIt()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        JsObject o = r.NewObject();
        r.DefineData(o, "b", JsValue.FromNumber(1), JsAttributes.None);
        r.DefineData(r.Global, "o", JsValue.FromObject(o));
        Assert.Throws<JsException>(() => r.DefineDeferredData(o, ["a", "b", "c"], JsAttributes.All, (_, i) => JsValue.FromNumber(i + 10)));
        Assert.Equal("b,a,10,1", Run(engine, "[Object.getOwnPropertyNames(o), o.a, o.b].join()"));
        Assert.Throws<ArgumentException>(() => r.DefineDeferredData(o, ["d", null!], JsAttributes.All, (_, _) => default));
        Assert.Equal("false", Run(engine, "'d' in o"));
        JsInterface thing = r.DefineInterface(new JsInterfaceDefinition("Thing", Thing));
        Assert.Throws<ArgumentException>(() => thing.Operations(["a"], [], _ => null!));
        Assert.Throws<ArgumentException>(() => thing.Operations([null!], [0], _ => null!));
    }

    [Fact]
    public void RealmsShareTheListsAndKeepTheirOwnFunctions()
    {
        var engine = new ScriptEngine();
        var asked = new Asked();
        JsRealm one = engine.CreateRealm(), two = engine.CreateRealm();
        Define(one, asked, true, JsExtendedAttributes.None);
        Define(two, asked, true, JsExtendedAttributes.None);
        engine.MainRealm.DefineData(engine.MainRealm.Global, "one", JsValue.FromObject(one.Global));
        engine.MainRealm.DefineData(engine.MainRealm.Global, "two", JsValue.FromObject(two.Global));
        Assert.Equal(
            "false,true,true,false,5",
            Run(engine, "[one.p.get === two.p.get, one.p.get instanceof one.Function, two.p.get instanceof two.Function, one.p.get instanceof two.Function, one.p.get.call(two.x)]"));
        engine.ReleaseRealm(one);
        Assert.Equal("5", engine.ToDisplayString(two.Evaluate("x.get()", "t.js", Ct)));
    }
}
