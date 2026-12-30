namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Reads that reach a legacy platform handler take a shorter way when no log records them. Script and host must not be able to tell:
/// every case runs once recorded and once with a log that no replay can use.
/// </summary>
public sealed class UnloggedHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Probe : JsLegacyPlatformHandler
    {
        public ScriptEngine Engine = null!;
        public int Calls;
        public string Fault = "";

        public override bool SupportsIndexed => true;

        public override bool SupportsNamed => true;

        public override uint IndexedLength(JsHostObject self) => 3;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            Act();
            value = JsValue.FromString(Fault == "long" ? new string('x', 100_000) : "i" + index);
            return index < 3;
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            Act();
            value = JsValue.FromString("named");
            return name == "k";
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names) => names.Add("k");

        private void Act()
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
        JsInterface list = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = probe });
        JsHostObject made = list.NewObject(new object());
        engine.DefineGlobalFunction("list", 0, (_, _) => JsValue.FromObject(made));
        engine.Evaluate("var l = list();", cancellationToken: Ct);
        return (engine, probe);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsAnswerAsBefore(bool recorded)
    {
        (ScriptEngine engine, _) = Create(recorded);
        string result = engine.Evaluate(
            "List.prototype[5] = 'inherited'; [l[0], l[2], l[3], l[5], 1 in l, 4 in l, l.k, 'k' in l, l.absent, Object.getOwnPropertyDescriptor(l, 1).value].join()",
            cancellationToken: Ct).ToString();
        Assert.Equal("i0,i2,,inherited,true,false,named,true,,i1", result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADotNetExceptionReachesScriptAsAnError(bool recorded)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded);
        probe.Fault = "throw";
        string result = engine.Evaluate(
            "var out = []; for (const read of [() => l[0], () => l.k]) { try { read() } catch (e) { out.push(e.message, e.dotnetType) } } out.join()",
            cancellationToken: Ct).ToString();
        Assert.Equal("InvalidOperationException: boom,System.InvalidOperationException,InvalidOperationException: boom,System.InvalidOperationException", result);
    }

    [Theory]
    [InlineData(true, "l[0]")]
    [InlineData(false, "l[0]")]
    [InlineData(true, "l.k")]
    [InlineData(false, "l.k")]
    public void AStopRequestedInTheHandlerEndsTheRunBeforeScriptGoesOn(bool recorded, string read)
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
    public void WhatAHandlerAnswersIsChargedToTheAllocationLimit(bool recorded)
    {
        (ScriptEngine engine, Probe probe) = Create(recorded, new EngineLimits { MaxAllocatedBytes = 4 << 20 });
        probe.Fault = "long";
        var e = Assert.ThrowsAny<JsLimitException>(() => engine.Evaluate("for (;;) l[0];", cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.InRange(probe.Calls, 2, 11);
    }
}
