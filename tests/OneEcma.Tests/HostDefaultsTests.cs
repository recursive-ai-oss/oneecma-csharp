namespace RecursiveAI.OneEcma.Tests;

/// <summary><see cref="ScriptEngine.ReloadHostDefaults"/>: the host's time zone and locale can change during the life of an engine.</summary>
public sealed class HostDefaultsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class SettingsHost : DefaultHost
    {
        internal string Zone = "Europe/Paris";
        internal string Locale = "en-US";

        public override string TimeZoneId => Zone;

        public override string DefaultLocale => Locale;

        public override double CurrentTimeMs() => 0;

        internal void MoveToTokyo() => (Zone, Locale) = ("Asia/Tokyo", "de-DE");
    }

    private const string Setup = """
        var date = new Date(0);
        var format = new Intl.DateTimeFormat(undefined, { hour: 'numeric', hourCycle: 'h23' });
        var zoned = Temporal.Now.zonedDateTimeISO();
        """;

    // Built-ins read the defaults, then whatever fixed them before the change.
    private const string Read = """
        [
          date.getHours(), date.getTimezoneOffset(), new Date(1970, 0, 1).getTime(),
          new Intl.DateTimeFormat().resolvedOptions().timeZone, date.toLocaleString(),
          Temporal.Now.timeZoneId(), Temporal.Now.plainDateTimeISO().hour,
          new Intl.NumberFormat().resolvedOptions().locale, (1234.5).toLocaleString(),
          new Intl.Collator().resolvedOptions().locale,
          '|', format.resolvedOptions().timeZone, format.resolvedOptions().locale, zoned.timeZoneId, zoned.hour
        ].join(' ; ')
        """;

    private const string Before = "1 ; -60 ; -3600000 ; Europe/Paris ; 1/1/1970, 1:00:00 AM ; Europe/Paris ; 1 ; en-US ; 1,234.5 ; en-US ; | ; Europe/Paris ; en-US ; Europe/Paris ; 1";
    private const string After = "9 ; -540 ; -32400000 ; Asia/Tokyo ; 1.1.1970, 09:00:00 ; Asia/Tokyo ; 9 ; de-DE ; 1.234,5 ; de ; | ; Europe/Paris ; en-US ; Europe/Paris ; 1";

    private static string Show(ScriptEngine engine, string source) => engine.Evaluate(source, "page.js", Ct).AsString;

    private static ReplayResult Replay(ScriptEngine engine, Action<ScriptEngine>? configure = null)
    {
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult result = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = configure }, Ct);
        Assert.Null(result.Divergence);
        return result;
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void TheNewValuesApplyAfterTheCallAndNotBefore(ExecutionMode mode)
    {
        var host = new SettingsHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Mode = mode });
        engine.Evaluate(Setup, "page.js", Ct);
        Assert.Equal(Before, Show(engine, Read));

        host.MoveToTokyo();
        Assert.Equal(Before, Show(engine, Read));

        engine.ReloadHostDefaults();
        Assert.Equal(After, Show(engine, Read));

        // The replay has no settings host: every value comes from the log.
        ReplayResult replay = Replay(engine);
        Assert.Equal(After, replay.Value.AsString);
    }

    [Fact]
    public void EveryRealmSeesTheChange()
    {
        var host = new SettingsHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsRealm frame = engine.CreateRealm();
        const string Source = "new Date(0).getHours() + ' ' + (1234.5).toLocaleString()";
        Assert.Equal("1 1,234.5", Show(engine, Source));
        Assert.Equal("1 1,234.5", frame.Evaluate(Source, "frame.js", Ct).AsString);

        host.MoveToTokyo();
        engine.ReloadHostDefaults();
        Assert.Equal("9 1.234,5", frame.Evaluate(Source, "frame.js", Ct).AsString);
        Assert.Equal("9 1.234,5", Show(engine, Source));
        Assert.Equal("9 1.234,5", Replay(engine).Value.AsString);
    }

    [Fact]
    public void AHostFunctionCanSayItWhileScriptRuns()
    {
        var host = new SettingsHost();
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("move", 0, (_, _) =>
        {
            host.MoveToTokyo();
            e.ReloadHostDefaults();
            return JsValue.Undefined;
        });
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Configure = Configure });
        const string Source = "var d = new Date(0); var seen = [d.getHours()]; move(); seen.push(d.getHours()); seen.join()";
        Assert.Equal("1,9", Show(engine, Source));

        // In a replay the recorded operation stands in for the host function, which is not run again.
        ReplayResult replay = Replay(engine, e => e.DefineGlobalFunction("move", 0, (_, _) => throw new InvalidOperationException("not run")));
        Assert.Equal("1,9", replay.Value.AsString);
    }

    [Fact]
    public void AnErrorAfterTheChangeIsExplainedByReplayingThroughIt()
    {
        var host = new SettingsHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var d = new Date(0); d.getHours()", "page.js", Ct);
        host.MoveToTokyo();
        engine.ReloadHostDefaults();

        JsException error = Assert.Throws<JsException>(() => engine.Evaluate("const order = { hour: d.getHours() }; order.items.length", "page.js", Ct));
        string report = error.Report!.ToString();
        Assert.DoesNotContain("explanation unavailable", report, StringComparison.Ordinal);
        Assert.Contains("hour", report, StringComparison.Ordinal);
    }
}
