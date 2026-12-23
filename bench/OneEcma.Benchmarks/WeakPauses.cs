using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// GC pauses of a long-lived engine with a large live heap whose script uses WeakRef and FinalizationRegistry, and how long dropped
/// targets stay in memory. <c>weak [live-objects-in-thousands] [ticks]</c>; a tick is one entry call, as a page's event handler is.
/// </summary>
internal static class WeakPauses
{
    // Each tick makes ten 32 KB targets, keeps them long enough to grow old, then drops them; it also allocates short-lived garbage.
    private const string Script = """
        var live = [];
        for (var i = 0; i < LIVE; i++) live.push({ id: i, name: 'item ' + i, tags: [i, i + 1], next: null });
        var tick = 0, ring = [], cache = [], droppedAt = [], lags = [], outstanding = 0;
        var registry = new FinalizationRegistry(function (born) { lags.push(tick - born - HOLD); outstanding--; });
        function step() {
          tick++;
          var batch = [];
          for (var k = 0; k < 10; k++) {
            var target = { data: new Array(2000).fill(k) };
            registry.register(target, tick);
            cache.push(new WeakRef(target));
            batch.push(target);
            outstanding++;
          }
          ring[tick % HOLD] = batch;
          for (var j = 0; j < 4000; j++) live[(tick * 4001 + j * 97) % live.length].next = { tick: tick, j: j };
          var found = 0;
          for (var m = 0; m < 20; m++) { var at = (tick * 31 + m * 977) % cache.length; if (cache[at].deref() !== undefined) found++; }
          if (cache.length > 4000) cache.splice(0, 10);
          return outstanding - 10 * Math.min(tick, HOLD);
        }
        """;

    internal static void Run(int thousands, int ticks)
    {
        const int Hold = 100;
        using var pauses = new Pauses();
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue } });
        engine.Evaluate(Script.Replace("LIVE", (thousands * 1000).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("HOLD", Hold.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        GC.Collect();
        double liveMb = GC.GetTotalMemory(false) / 1048576.0;
        Thread.Sleep(500);
        pauses.Start();
        TimeSpan cpu = Environment.CpuUsage.TotalTime;
        var whole = Stopwatch.StartNew();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        double longest = 0, total = 0, mostWaiting = 0, sumWaiting = 0;
        long allocated = GC.GetTotalAllocatedBytes();
        var tickTimes = new List<double>(ticks);
        for (int i = 0; i < ticks; i++)
        {
            var watch = Stopwatch.StartNew();
            double waiting = Convert.ToDouble(engine.ToDisplayString(engine.Evaluate("step()")), CultureInfo.InvariantCulture);
            tickTimes.Add(watch.Elapsed.TotalMilliseconds);
            mostWaiting = Math.Max(mostWaiting, waiting);
            sumWaiting += waiting;
        }

        double perTickMb = (GC.GetTotalAllocatedBytes() - allocated) / 1048576.0 / ticks;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"run: {whole.Elapsed.TotalSeconds:F2} s wall, {(Environment.CpuUsage.TotalTime - cpu).TotalSeconds:F2} s cpu; gcs gen0 {GC.CollectionCount(0) - g0} gen1 {GC.CollectionCount(1) - g1} gen2 {GC.CollectionCount(2) - g2}"));
        Thread.Sleep(500);
        var stops = pauses.Stop().ToList();
        foreach ((double p, _) in stops)
        {
            longest = Math.Max(longest, p);
            total += p;
        }

        tickTimes.Sort();
        string lags = engine.ToDisplayString(engine.Evaluate("lags.sort((a, b) => a - b); lags.length + ' reclaimed; lag in ticks median ' + lags[lags.length >> 1] + ', p95 ' + lags[Math.floor(lags.length * 0.95)] + ', max ' + lags[lags.length - 1]"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"live heap {liveMb:F0} MB, {ticks} ticks of {perTickMb:F2} MB"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"GC pauses: longest {longest:F0} ms, total {total:F0} ms; gen2 collections {GC.CollectionCount(2)}"));
        foreach (var group in stops.GroupBy(s => s.What).OrderByDescending(g => g.Sum(s => s.Milliseconds)))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {group.Key}: {group.Count()} pauses, longest {group.Max(s => s.Milliseconds):F0} ms, total {group.Sum(s => s.Milliseconds):F0} ms"));
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"tick: median {tickTimes[ticks / 2]:F1} ms, p99 {tickTimes[ticks * 99 / 100]:F1} ms, max {tickTimes[^1]:F0} ms; all ticks {tickTimes.Sum() / 1000:F1} s"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"dropped targets not yet reported (32 KB each): mean {sumWaiting / ticks:F0}, most {mostWaiting:F0}; {lags}"));
    }

    /// <summary>The time the runtime holds every thread stopped, per suspension.</summary>
    private sealed class Pauses : EventListener
    {
        private readonly ConcurrentQueue<(double Milliseconds, string What)> _pauses = new();
        private string _what = "suspension without a collection start";
        private volatile bool _on;
        private DateTime _suspended;

        internal void Start() => _on = true;

        internal ConcurrentQueue<(double Milliseconds, string What)> Stop()
        {
            _on = false;
            return _pauses;
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(eventSource, EventLevel.Informational, (EventKeywords)1);
            }
        }

        private static uint Field(EventWrittenEventArgs eventData, string name)
        {
            int at = eventData.PayloadNames?.IndexOf(name) ?? -1;
            return at < 0 ? 0 : Convert.ToUInt32(eventData.Payload![at], CultureInfo.InvariantCulture);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (!_on || eventData.EventName is not { } name)
            {
                return;
            }

            if (name.StartsWith("GCSuspendEEBegin", StringComparison.Ordinal))
            {
                _suspended = eventData.TimeStamp;
                _what = "suspension without a collection start";
            }
            else if (name.StartsWith("GCStart", StringComparison.Ordinal))
            {
                uint depth = Field(eventData, "Depth"), reason = Field(eventData, "Reason"), type = Field(eventData, "Type");
                _what = $"gen{depth} {(type == 1 ? "background" : type == 2 ? "during a background one" : "blocking")}, {(reason is 1 or 7 ? "induced" : "runtime's own")}";
            }
            else if (name.StartsWith("GCRestartEEEnd", StringComparison.Ordinal) && _suspended != default)
            {
                _pauses.Enqueue(((eventData.TimeStamp - _suspended).TotalMilliseconds, _what));
                _suspended = default;
            }
        }
    }
}
