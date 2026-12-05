using System.Collections.Concurrent;
using System.Diagnostics;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// The test262 agent API (<c>$262.agent</c>, INTERPRETING.md "Agent"): one engine per agent, each on its own thread. The main engine's
/// script starts agents, broadcasts a SharedArrayBuffer to them (structured clone, so they share its memory) and reads the reports they send.
/// </summary>
internal sealed class AgentCluster
{
    /// <summary>Counts down to zero; <see cref="Wait"/> blocks until it is.</summary>
    private sealed class Latch(int count)
    {
        private int _count = count;

        internal void Signal()
        {
            lock (this)
            {
                if (--_count <= 0)
                {
                    Monitor.PulseAll(this);
                }
            }
        }

        internal bool Wait(TimeSpan timeout)
        {
            lock (this)
            {
                long end = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
                while (_count > 0)
                {
                    long left = end - Stopwatch.GetTimestamp();
                    if (left <= 0)
                    {
                        return false;
                    }

                    Monitor.Wait(this, (int)Math.Min(left * 1000 / Stopwatch.Frequency + 1, 100));
                }

                return true;
            }
        }
    }

    private sealed class Message(SerializedValue data, double id, Latch received)
    {
        internal SerializedValue Data { get; } = data;

        internal double Id { get; } = id;

        internal Latch Received { get; } = received;
    }

    private sealed class AgentThread
    {
        private readonly Queue<Message> _mailbox = new();

        internal void Add(Message m)
        {
            lock (_mailbox)
            {
                _mailbox.Enqueue(m);
                Monitor.PulseAll(_mailbox);
            }
        }

        internal bool TryTake(out Message? m, int waitMs)
        {
            lock (_mailbox)
            {
                if (_mailbox.Count == 0)
                {
                    Monitor.Wait(_mailbox, waitMs);
                }

                return _mailbox.TryDequeue(out m);
            }
        }

        internal ScriptEngine? Engine;
        internal JsValue Callback;
        internal volatile bool Leaving;
        internal Thread Thread = null!;
    }

    private readonly List<AgentThread> _agents = [];
    private readonly ConcurrentQueue<string> _reports = new();
    private readonly TimeSpan _timeout;
    private volatile bool _stopped;

    internal AgentCluster(TimeSpan timeout)
    {
        _timeout = timeout;
    }

    private static double Now() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>Installs the main-agent half of <c>$262.agent</c> into the engine the test runs in.</summary>
    internal void InstallMain(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        JsObject host262 = realm.Get(realm.Global, "$262").AsObject!;
        JsObject agent = realm.Get(host262, "agent").AsObject!;

        void Define(string name, int length, HostFunction fn) =>
            realm.DefineData(agent, name, JsValue.FromObject(realm.NewFunction(name, length, fn)), JsAttributes.Writable | JsAttributes.Configurable);

        Define("start", 1, (_, a) =>
        {
            Start(realm.ToDisplayString(a[0]));
            return default;
        });
        Define("broadcast", 2, (_, a) =>
        {
            Broadcast(engine, a[0], a.Length > 1 ? realm.ToNumber(a[1]) : 0);
            return default;
        });
        Define("getReport", 0, (_, _) => _reports.TryDequeue(out string? r) ? JsValue.FromString(r) : JsValue.Null);
        Define("sleep", 1, (_, a) =>
        {
            Thread.Sleep((int)Math.Max(0, realm.ToNumber(a[0])));
            return default;
        });
        Define("monotonicNow", 0, (_, _) => JsValue.FromNumber(Now()));

        // The main agent's timer, as a global: atomicsHelper.js binds $262.agent.setTimeout to it when it exists, and otherwise falls back to a
        // loop over promise jobs that never lets the event loop run. The callback runs on the engine's thread in its event loop.
        engine.DefineGlobalFunction("setTimeout", 2, (_, a) =>
        {
            JsValue callback = a[0];
            int ms = a.Length > 1 ? (int)Math.Max(0, realm.ToNumber(a[1])) : 0;
            HostOperation op = engine.StartHostOperation();
            Task timer = Task.Run(async () =>
            {
                await Task.Delay(ms).ConfigureAwait(false);
                if (!_stopped)
                {
                    engine.Dispatch(() => engine.Call(callback, default));
                }

                op.Complete();
            });
            GC.KeepAlive(timer);
            return default;
        });
    }

    private void Start(string source)
    {
        var me = new AgentThread();
        lock (_agents)
        {
            _agents.Add(me);
        }

        me.Thread = new Thread(() => RunAgent(me, source), 16 << 20) { IsBackground = true };
        me.Thread.Start();
    }

    private void Broadcast(ScriptEngine main, JsValue buffer, double id)
    {
        AgentThread[] agents;
        lock (_agents)
        {
            agents = [.. _agents];
        }

        SerializedValue data = main.Serialize(buffer);
        var received = new Latch(agents.Length);
        foreach (AgentThread a in agents)
        {
            a.Add(new Message(data, id, received));
        }

        // INTERPRETING.md: broadcast blocks until every agent has received the message (its callback has been entered).
        if (!received.Wait(_timeout))
        {
            throw new TimeoutException("an agent never received the broadcast");
        }
    }

    private void RunAgent(AgentThread me, string source)
    {
        var limits = new EngineLimits { WallClockMs = _timeout.TotalMilliseconds, MaxAllocatedBytes = 256L << 20, Fuel = 20_000_000_000L };
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Host = new DefaultHost(1),
            Limits = limits,
            InstallTest262Host = true,
            ProperTailCalls = true,
            ThrowOnUnhandledRejection = false,
            Configure = e => InstallAgentSide(e, me),
        });
        me.Engine = engine;
        try
        {
            engine.Evaluate(source, "<agent>");
            engine.RunUntilIdle();
            while (!me.Leaving && !_stopped)
            {
                if (!me.TryTake(out Message? m, 25))
                {
                    continue;
                }

                m!.Received.Signal();
                if (me.Callback.IsUndefined)
                {
                    continue;
                }

                JsValue arg = engine.Deserialize(m.Data);
                engine.Call(me.Callback, default, [arg, JsValue.FromNumber(m.Id)]);
                engine.RunUntilIdle();
            }
        }
        catch (Exception e) when (e is JsException or JsLimitException or OperationCanceledException)
        {
            // An agent that fails or is terminated just stops; the test notices through the reports it never sent.
        }
        finally
        {
            engine.Terminate();
        }
    }

    private void InstallAgentSide(ScriptEngine engine, AgentThread me)
    {
        JsRealm realm = engine.MainRealm;
        JsObject host262 = realm.Get(realm.Global, "$262").AsObject!;
        JsObject agent = realm.Get(host262, "agent").AsObject!;

        void Define(string name, int length, HostFunction fn) =>
            realm.DefineData(agent, name, JsValue.FromObject(realm.NewFunction(name, length, fn)), JsAttributes.Writable | JsAttributes.Configurable);

        Define("receiveBroadcast", 1, (_, a) =>
        {
            me.Callback = a[0];
            return default;
        });
        Define("report", 1, (_, a) =>
        {
            _reports.Enqueue(realm.ToDisplayString(a[0]));
            return default;
        });
        Define("leaving", 0, (_, _) =>
        {
            me.Leaving = true;
            return default;
        });
        Define("sleep", 1, (_, a) =>
        {
            Thread.Sleep((int)Math.Max(0, realm.ToNumber(a[0])));
            return default;
        });
        Define("monotonicNow", 0, (_, _) => JsValue.FromNumber(Now()));
    }

    /// <summary>Ends every agent (a terminate from this thread, the way a host stops its workers) and waits briefly for the threads.</summary>
    internal void Stop()
    {
        _stopped = true;
        AgentThread[] agents;
        lock (_agents)
        {
            agents = [.. _agents];
        }

        foreach (AgentThread a in agents)
        {
            a.Engine?.Terminate();
        }

        foreach (AgentThread a in agents)
        {
            a.Thread.Join(2000);
        }
    }
}
