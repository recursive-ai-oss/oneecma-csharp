namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Attributes and operations of platform objects take a shorter way when no log records them. Script and host must not be able to tell:
/// every case runs once recorded and once with a log that no replay can use.
/// </summary>
public sealed class UnloggedMemberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Probe
    {
        public ScriptEngine Engine = null!;
        public int Calls;
        public string Fault = "";

        public JsValue Read()
        {
            Calls++;
            if (Fault == "throw")
            {
                throw new InvalidOperationException("boom");
            }

            if (Fault == "interrupt")
            {
                // Only a function that watches the stop token is ended on its return.
                _ = Engine.StopToken;
                Engine.Interrupt();
            }

            return JsValue.FromString(Fault == "long" ? new string('x', 100_000) : "v");
        }
    }

    private static (ScriptEngine Engine, Probe Probe) Create(bool recorded, EngineLimits? limits = null)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = limits ?? new EngineLimits() });
        if (!recorded)
        {
            engine.RecordLog.NotReplayableReason = "not recorded in this test";
        }

        var probe = new Probe { Engine = engine };
        JsInterface thing = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("Thing", new JsBrand("Thing")));
        thing.Attribute("a", _ => probe.Read());
        thing.Attribute("lenient", _ => probe.Read(), null, JsExtendedAttributes.LenientThis);
        thing.Operation("op", 0, (_, _) => probe.Read());
        JsHostObject made = thing.NewObject(new object());
        engine.DefineGlobalFunction("thing", 0, (_, _) => JsValue.FromObject(made));
        engine.Evaluate("var t = thing(), proto = Object.getPrototypeOf(t);", cancellationToken: Ct);
        return (engine, probe);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MembersAnswerAndCheckTheirReceiver(bool recorded)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded);
        string result = engine.Evaluate(
            "var out = [t.a, t['a'], t.lenient, t.op(), String(Reflect.get(proto, 'lenient', {}))]; try { Reflect.get(proto, 'a', {}) } catch (e) { out.push(e.name) } out.join()",
            cancellationToken: Ct).ToString();
        Assert.Equal("v,v,v,v,undefined,TypeError", result);
        Assert.Equal(4, probe.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADotNetExceptionReachesScriptAsAnError(bool recorded)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded);
        probe.Fault = "throw";
        string result = engine.Evaluate(
            "var out = []; for (const read of [() => t.a, () => t.op()]) { try { read() } catch (e) { out.push(e.message, e.dotnetType) } } out.join()",
            cancellationToken: Ct).ToString();
        Assert.Equal("InvalidOperationException: boom,System.InvalidOperationException,InvalidOperationException: boom,System.InvalidOperationException", result);
    }

    [Theory]
    [InlineData(true, "t.a")]
    [InlineData(false, "t.a")]
    [InlineData(true, "t.op()")]
    [InlineData(false, "t.op()")]
    public void AStopRequestedInAMemberEndsTheRunBeforeScriptGoesOn(bool recorded, string read)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded);
        engine.Evaluate("var after = 0;", cancellationToken: Ct);
        probe.Fault = "interrupt";
        Assert.ThrowsAny<JsLimitException>(() => engine.Evaluate("try { " + read + "; after = 1 } catch (e) { after = 2 }", cancellationToken: Ct));
        Assert.Equal(1, probe.Calls);
        probe.Fault = "";
        Assert.Equal(0, engine.Evaluate("after", cancellationToken: Ct).AsNumber);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatAGetterAnswersIsChargedToTheAllocationLimit(bool recorded)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded, new EngineLimits { MaxAllocatedBytes = 4 << 20 });
        probe.Fault = "long";
        var e = Assert.ThrowsAny<JsLimitException>(() => engine.Evaluate("for (;;) t.a;", cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.InRange(probe.Calls, 2, 11);
    }
}
