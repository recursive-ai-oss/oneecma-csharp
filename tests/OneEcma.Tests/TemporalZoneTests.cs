namespace RecursiveAI.OneEcma.Tests;

/// <summary>Temporal behaviour that depends on host-supplied time zone rules: transitions, their record and replay, and the search limits.</summary>
public sealed class TemporalZoneTests
{
    // A zone at +01:00 that moves to +02:00 at 2024-03-31T01:00Z and back at 2024-10-27T01:00Z, every year of the sampled range.
    private sealed class RuleHost : DefaultHost, IJsHost
    {
        internal int TransitionCalls;
        internal int OffsetCalls;

        public override string TimeZoneId => "Europe/Paris";

        public override bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
        {
            OffsetCalls++;
            isDaylight = epochMs >= 1711846800000 && epochMs < 1729990800000;
            offsetMs = (isDaylight ? 2 : 1) * 3600000;
            return zoneId == "Europe/Paris";
        }

        bool IJsHost.TryGetTimeZoneTransition(string zoneId, double epochMs, bool forward, out double transitionMs)
        {
            TransitionCalls++;
            return RecursiveAI.OneEcma.Intl.TimeZoneTransitions.Find(this, zoneId, epochMs, forward, out transitionMs);
        }
    }

    private const string Script = """
        const z = new Temporal.ZonedDateTime(1711000000000000000n, 'Europe/Paris');
        const n = z.getTimeZoneTransition('next');
        const p = n.getTimeZoneTransition('previous');
        [n.toString(), p === null ? 'none' : p.toString(), z.getTimeZoneTransition('previous') === null].join(' | ')
        """;

    [Fact]
    public void TransitionsAreFoundByTheHostSeamAndReplayWithoutTheHost()
    {
        var host = new RuleHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        string original = engine.ToDisplayString(engine.Evaluate(Script, "t.js", TestContext.Current.CancellationToken));
        Assert.StartsWith("2024-03-31T03:00:00+02:00[Europe/Paris] | ", original, StringComparison.Ordinal);
        Assert.True(engine.RecordLog.IsReplayable);
        int transitions = host.TransitionCalls, offsets = host.OffsetCalls;
        Assert.True(transitions >= 3);

        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, TestContext.Current.CancellationToken);
        Assert.Null(r.Divergence);
        Assert.Equal(original, r.Engine.ToDisplayString(r.Value));
        Assert.Equal(transitions, host.TransitionCalls);
        Assert.Equal(offsets, host.OffsetCalls);
    }

    [Fact]
    public void TransitionSearchFromTheInstantLimitsEndsQuickly()
    {
        var host = new RuleHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        // From the far edges the sampling search must jump over the ranges with no rules instead of stepping through them.
        string o = engine.ToDisplayString(engine.Evaluate("""
            const min = new Temporal.ZonedDateTime(-8640000000000000000000n, 'Europe/Paris');
            const max = new Temporal.ZonedDateTime(8640000000000000000000n, 'Europe/Paris');
            [min.getTimeZoneTransition('previous'), max.getTimeZoneTransition('next'), min.getTimeZoneTransition('next') !== null,
             max.getTimeZoneTransition('previous') !== null].join()
            """, "t.js", TestContext.Current.CancellationToken));
        Assert.Equal(",,true,true", o);
        Assert.True(host.OffsetCalls < 100_000, $"{host.OffsetCalls} offset calls");
    }
}
