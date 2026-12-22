using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Test262;
using RecursiveAI.OneEcma.Text;
using Program = RecursiveAI.OneEcma.Syntax.Program;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The host's context follows who set asynchronous work in motion (<see cref="ScriptEngineOptions.CaptureJobContext"/>).</summary>
public sealed class JobContextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Modules in memory, and optionally an event loop the host owns.</summary>
    private class Host : InMemoryModuleHost
    {
        internal readonly List<ModuleLoadRequest> Held = [];
        internal bool HoldModules;

        public override void HostLoadImportedModule(ModuleLoadRequest request)
        {
            if (HoldModules)
            {
                Held.Add(request);
            }
            else
            {
                base.HostLoadImportedModule(request);
            }
        }
    }

    private sealed class LoopHost : Host, IJsJobQueueHost
    {
        internal readonly Queue<HostJob> Jobs = new();

        public void EnqueuePromiseJob(HostJob job) => Jobs.Enqueue(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Enqueue(job);

        // A rejection can be handled by a later job of the chain, so it is not judged at the end of each one.
        public bool TracksRejections => true;
    }

    /// <summary>
    /// An engine with <c>mark(x)</c> (the host changes the context), <c>seen(label)</c> (a host function reads it) and
    /// <c>boom(label)</c>. The hook carries the current context over, so what a test reads is exactly what was captured.
    /// </summary>
    private sealed class World
    {
        internal readonly List<string> Log = [];
        internal readonly Host Host;
        internal readonly ScriptEngine Engine;
        internal Func<ScriptEngine, object?> Capture = static e => e.JobContext;
        internal int Captures;

        internal World(bool hostQueue = false, Action<ScriptEngineOptions>? configure = null, bool hook = true)
        {
            Host = hostQueue ? new LoopHost() : new Host();
            var options = new ScriptEngineOptions
            {
                Host = Host,
                InstallTest262Host = true,
                Configure = e =>
                {
                    e.DefineGlobalFunction("mark", 1, (_, a) =>
                    {
                        if (hook)
                        {
                            e.JobContext = a[0].AsString;
                        }

                        return JsValue.Undefined;
                    });
                    e.DefineGlobalFunction("seen", 1, (_, a) =>
                    {
                        Log.Add((a.Length > 0 && a[0].IsString ? a[0].AsString : "fn") + ":" + (e.JobContext ?? "-"));
                        return JsValue.Undefined;
                    });
                },
            };
            if (hook)
            {
                options.CaptureJobContext = r =>
                {
                    Captures++;
                    return Capture(r.Engine);
                };
            }

            configure?.Invoke(options);
            Engine = new ScriptEngine(options);
        }

        internal string Text => string.Join(" ", Log);

        internal World Drain()
        {
            while (Host is LoopHost loop && loop.Jobs.TryDequeue(out HostJob? job))
            {
                job.Run(Ct);
            }

            return this;
        }

        internal World Run(string source)
        {
            Engine.Evaluate(source, "test.js", Ct);
            return Drain();
        }
    }

    // Each script marks a context, sets work up, and marks "z": what the work reads must be what was current when it was set up.
    public static TheoryData<string, string, string> Paths => new()
    {
        {
            "await, fulfilled and rejected, in an async function",
            "async function f() { await 1; seen('v'); try { await Promise.reject(1); } catch { seen('t'); } await new Promise(r => r()); seen('p'); } mark('a'); f(); mark('z');",
            "v:a t:a p:a"
        },
        {
            "await in an async arrow that throws afterwards",
            "mark('a'); const p = (async () => { await 1; seen('v'); throw 1; })(); mark('b'); p.catch(() => seen('c')); mark('z');",
            "v:a c:b"
        },
        {
            "one party's promise, awaited by another",
            "let ok, no; const p = new Promise(r => ok = r), q = new Promise((_, r) => no = r); mark('a'); (async () => { await p; seen('v'); })(); mark('b'); (async () => { try { await q; } catch { seen('t'); } })(); mark('r'); ok(); no(1); mark('z');",
            "v:a t:b"
        },
        {
            "then, catch, finally",
            "const ok = Promise.resolve(1), no = Promise.reject(1); mark('a'); ok.then(() => { seen('then'); throw 1; }).catch(() => seen('after')); mark('b'); no.catch(() => seen('catch')); mark('c'); ok.finally(() => seen('finally')).then(() => seen('afterFinally')); mark('d'); no.finally(() => seen('rejectedFinally')).catch(() => seen('end')); mark('z');",
            "then:a catch:b finally:c rejectedFinally:d after:a afterFinally:c end:d"
        },
        {
            "a reaction registered inside a job inherits the job's context",
            "const ok = Promise.resolve(); mark('a'); ok.then(() => { ok.then(() => seen('inner')); }); mark('b'); ok.then(() => seen('other')); mark('z');",
            "other:b inner:a"
        },
        {
            "thenable resolution is set up by whoever resolves",
            "const t = { then(ok) { seen('then'); ok(1); } }, bad = { then() { seen('bad'); throw 1; } }; let r; const p = new Promise(x => r = x); mark('reg'); p.then(() => seen('reaction')); mark('a'); r(t); mark('b'); Promise.resolve(bad).catch(() => seen('caught')); mark('z');",
            "then:a bad:b reaction:reg caught:b"
        },
        {
            "an async function returning a thenable",
            "mark('a'); (async () => ({ then(ok) { seen('then'); ok(); } }))().then(() => seen('after')); mark('z');",
            "then:a after:a"
        },
        {
            "async generator: yield, return and throw",
            "async function* g() { seen('s'); try { await 0; seen('w'); yield 1; seen('n'); yield 2; } catch { seen('t'); } finally { await 0; seen('f'); } } const it = g(), ok = Promise.resolve(); (async () => { mark('a'); await it.next(); mark('b'); await it.next(); mark('c'); await it.throw(1); })(); mark('z');",
            "s:a w:a n:b t:c f:c"
        },
        {
            "async generator: requests queued while it runs",
            "let go; const gate = new Promise(r => go = r); async function* g() { seen('s1'); await gate; seen('s2'); yield 1; seen('r2'); await 0; seen('r2b'); yield 2; seen('r3'); await 0; seen('r3b'); } const it = g(); mark('a'); it.next().then(() => seen('d1')); mark('b'); it.next().then(() => seen('d2')); mark('c'); it.next().then(() => seen('d3')); mark('z'); go();",
            "s1:a s2:a r2:b d1:a r2b:b r3:c d2:b r3b:c d3:c"
        },
        {
            "async generator: queued return and throw on a completed one, with a thenable value",
            "async function* g() { await 0; } const it = g(); mark('a'); it.next(); mark('b'); it.return({ then(ok) { seen('thenable'); ok(5); } }).then(() => seen('returned')); mark('c'); it.throw(1).catch(() => seen('threw')); mark('d'); it.next().then(() => seen('done')); mark('z');",
            "thenable:b returned:b threw:c done:d"
        },
        {
            "async generator: return of a suspended one awaits the value",
            "async function* g() { try { yield 1; } finally { seen('finally'); await 0; seen('after'); } } const it = g(); (async () => { mark('a'); await it.next(); mark('b'); await it.return(2); seen('back'); })();",
            "finally:b after:b back:b"
        },
        {
            "async generator: yield* over async and sync iterables",
            "const inner = { [Symbol.asyncIterator]() { let i = 0; return { next() { seen('next' + i); return Promise.resolve({ done: i > 1, value: i++ }); } }; } }; async function* g() { yield* inner; seen('mid'); yield* [Promise.resolve(1)]; seen('end'); } const it = g(); (async () => { mark('a'); await it.next(); mark('b'); await it.next(); mark('c'); await it.next(); mark('d'); await it.next(); })();",
            "next0:a next1:b next2:c mid:c end:d"
        },
        {
            "for await over promises and an async generator, ending in a throw",
            "async function* g() { await 0; seen('gen'); yield 1; throw 1; } mark('a'); (async () => { for await (const x of [Promise.resolve(1)]) seen('sync'); try { for await (const y of g()) seen('item'); } catch { seen('caught'); } })(); mark('z');",
            "sync:a gen:a item:a caught:a"
        },
        {
            "for await closes a sync iterator whose value rejects",
            "const it = { [Symbol.iterator]() { return { next: () => ({ value: Promise.reject(1), done: false }), return() { seen('return'); return {}; } }; } }; mark('a'); (async () => { try { for await (const x of it) ; } catch { seen('caught'); } })(); mark('z');",
            "return:a caught:a"
        },
        {
            "await using and an async disposable stack",
            "mark('a'); (async () => { { await using r = { async [Symbol.asyncDispose]() { seen('d1'); await 0; seen('d2'); } }; await using s = { [Symbol.dispose]() { seen('sync'); } }; await 0; } seen('after'); })(); mark('b'); (async () => { const s = new AsyncDisposableStack(); s.defer(() => seen('last')); s.defer(async () => { throw 1; }); try { await s.disposeAsync(); } catch { seen('failed'); } })(); mark('z');",
            "sync:a last:b d1:a d2:a failed:b after:a"
        },
        {
            "Array.fromAsync with a mapping function that throws",
            "mark('a'); Array.fromAsync([1, Promise.resolve(2)], x => { seen('map' + x); return x; }).then(() => seen('done')); mark('b'); Array.fromAsync({ length: 1, 0: 3 }, () => { seen('bad'); throw 1; }).catch(() => seen('caught')); mark('z');",
            "bad:b map1:a caught:b map2:a done:a"
        },
        {
            "the engine's own reactions of all, any, race and allSettled can run script",
            "Object.defineProperty(Array.prototype, 'then', { configurable: true, get() { delete Array.prototype.then; seen('getter'); } }); const later = Promise.resolve(1); mark('a'); Promise.all([later]).then(() => seen('all')); mark('z');",
            "getter:a all:a"
        },
        {
            "allSettled, any and race, fulfilled and rejected",
            "const ok = Promise.resolve(1), no = Promise.reject(1); mark('a'); Promise.allSettled([ok, no]).then(() => seen('settled')); mark('b'); Promise.any([no, no]).catch(() => seen('any')); mark('c'); Promise.race([no, ok]).catch(() => seen('race')); mark('z');",
            "settled:a any:b race:c"
        },
        {
            "Atomics.waitAsync, notified and timed out",
            "const i = new Int32Array(new SharedArrayBuffer(16)); mark('a'); Atomics.waitAsync(i, 0, 0).value.then(() => seen('notified')); mark('b'); Atomics.waitAsync(i, 1, 0, 5).value.then(() => seen('timeout')); mark('n'); Atomics.notify(i, 0); mark('z');",
            "timeout:b notified:a"
        },
        {
            "compiled functions before and after an await",
            "function work(label) { let n = 0; for (let i = 0; i < 100; i++) n += i; seen(label); } for (let i = 0; i < 100; i++) (function hot() {})(); mark('a'); (async () => { work('before'); await 0; work('after'); })(); mark('b'); Promise.resolve().then(() => work('job')); mark('z');",
            "before:a after:a job:b"
        },
    };

    // The order of jobs depends on who owns the queue; what each step read does not.
    private static IEnumerable<string> Sorted(string log) => log.Split(' ').Order(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Paths))]
    public void EveryPathRunsUnderTheContextThatSetItUp(string name, string script, string expected)
    {
        Assert.NotEmpty(name);
        foreach (bool hostQueue in new[] { false, true })
        {
            var w = new World(hostQueue);
            w.Run(script);
            Assert.Equal(Sorted(expected), Sorted(w.Text));
            Assert.Null(w.Engine.JobContext);
        }

        var compiled = new World(configure: o => o.CompileThreshold = 1);
        compiled.Run(script);
        Assert.Equal(Sorted(expected), Sorted(compiled.Text));
    }

    // The program as a host with its own front end hands it over: a tree built in memory, never parsed by the engine that runs it.
    private static Program Tree(string text, ParseGoal goal)
    {
        ParseResult parsed = JsParser.Parse(text, new ParseOptions { Goal = goal, FileName = "tree.ts" }, Ct);
        Assert.False(parsed.HasErrors);
        return (Program)TreeCopier.Copy(parsed.Program);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public void ACellBuiltAsATreeRunsUnderTheSameContexts(string name, string script, string expected)
    {
        Assert.NotEmpty(name);
        foreach (bool hostQueue in new[] { false, true })
        {
            foreach (int threshold in new[] { 0, 1 })
            {
                var w = new World(hostQueue, o => o.CompileThreshold = threshold);
                w.Engine.EvaluateCell(Tree(script, ParseGoal.AsyncFunctionBody), new SourceText(script, "cell.ts"), Ct);
                w.Drain();
                Assert.Equal(Sorted(expected), Sorted(w.Text));
                Assert.Null(w.Engine.JobContext);
            }
        }
    }

    [Fact]
    public void EntryCallsOfEveryKindStartFromWhatTheHostSet()
    {
        var w = new World();
        w.Run("var open; var gate = new Promise(r => open = r);");
        w.Engine.JobContext = "body";
        w.Engine.EvaluateAsyncBody("await gate; seen('body')", "body.js", Ct);
        w.Engine.JobContext = "cell";
        w.Engine.EvaluateCell("await gate; seen('cell')", "cell.js", Ct);
        w.Host.Add("m.js", "await gate; seen('module')");
        w.Engine.JobContext = "module";
        w.Engine.ImportModule("m.js", Ct);
        w.Engine.JobContext = "call";
        w.Engine.Call(w.Engine.Evaluate("(async () => { await gate; seen('call'); })", "f.js", Ct), default, default, Ct);
        w.Engine.JobContext = "observer";
        w.Engine.MainRealm.AsPromise(w.Engine.Evaluate("gate", "g.js", Ct))!.OnSettled((_, _) => w.Log.Add("observed:" + w.Engine.JobContext));
        w.Engine.JobContext = "opener";
        w.Run("open(); seen('opener')");
        Assert.Equal("opener:opener body:body cell:cell module:module call:call observed:observer", w.Text);
        Assert.Equal("opener", w.Engine.JobContext);
    }

    [Fact]
    public void RealmsOfOneEngineShareTheContext()
    {
        var w = new World();
        w.Run("var other = $262.createRealm().global; var run = other.eval('(seen) => Promise.resolve().then(() => seen(\"other\"))'); mark('a'); run(seen); Promise.resolve().then(() => seen('main')); mark('z');");
        Assert.Equal("other:a main:a", w.Text);
    }

    [Fact]
    public void APromiseTheHostMadeKeepsItsContextThroughAnotherWrapper()
    {
        var w = new World();
        w.Engine.JobContext = "maker";
        JsValue promise = w.Engine.MainRealm.NewPromise().Value;
        w.Engine.JobContext = "loop";
        w.Run("var thenable = { then(ok) { seen('thenable'); ok(); } };");
        w.Engine.MainRealm.AsPromise(promise)!.Resolve(w.Engine.Global.Get("thenable"));
        w.Engine.RunJobs(Ct);
        Assert.Equal("thenable:maker", w.Text);
    }

    [Fact]
    public void AHostThatSetsAContextWhileConfiguringStillGetsExplainedErrors()
    {
        var w = new World(configure: o =>
        {
            Action<ScriptEngine> inner = o.Configure!;
            o.Configure = e =>
            {
                inner(e);
                e.JobContext = "setup";
            };
        });
        JsException thrown = Assert.Throws<JsException>(() => w.Run("mark('a'); const order = {}; order.items.length;"));
        Assert.DoesNotContain("explanation unavailable", RecursiveAI.OneEcma.Diagnostics.DiagnosticRenderer.Render(thrown.Report!), StringComparison.Ordinal);
    }

    // ---- modules ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportedModulesRunUnderTheImportersContext(bool held)
    {
        var w = new World();
        w.Host.Add("dep.js", "seen('dep'); export const x = 1;")
            .Add("m.js", "import './dep.js'; seen('m'); export function then(ok) { seen('namespace'); ok(); }")
            .Add("bad.js", "seen('bad'); throw 1;");
        w.Host.HoldModules = held;
        w.Run("mark('a'); import('m.js').then(() => seen('loaded')); mark('b'); import('bad.js').catch(() => seen('failed')); mark('z');");
        while (w.Host.Held.Count > 0)
        {
            // The host finishes its loads later, with a context of its own set that must not leak into the modules.
            ModuleLoadRequest request = w.Host.Held[0];
            w.Host.Held.RemoveAt(0);
            w.Engine.JobContext = "loop";
            request.Complete(w.Host.ResolveModule(request.Specifier, request.ReferrerId, request.Attributes)!);
            w.Engine.RunHostCompletions(Ct);
        }

        Assert.Equal(["bad:b", "dep:a", "failed:b", "loaded:a", "m:a", "namespace:a"], w.Log.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ModulesWaitingOnATopLevelAwaitRunUnderWhoeverAskedForThem()
    {
        var w = new World();
        w.Host.Add("slow.js", "seen('slow'); await globalThis.gate; seen('slow2');")
            .Add("mid.js", "import './slow.js'; seen('mid'); await 0; seen('mid2');")
            .Add("top.js", "import './mid.js'; seen('top');")
            .Add("fails.js", "import './slow.js'; seen('fails'); throw 1;");
        w.Run("var open; globalThis.gate = new Promise(r => open = r); mark('b'); import('slow.js'); mark('n'); import('top.js').then(() => seen('topDone')); mark('f'); import('fails.js').catch(() => seen('caught')); mark('o'); Promise.resolve().then(() => Promise.resolve()).then(() => open());");
        Assert.Equal("slow:b slow2:b mid:n fails:f mid2:n top:n caught:f topDone:n", w.Text);
    }

    // ---- restore -------------------------------------------------------------------------------------

    [Fact]
    public void ThePreviousContextIsBackHoweverAJobEnds()
    {
        // A throw out of a job.
        var w = new World();
        w.Run("var reg = new FinalizationRegistry(() => { seen('cleanup'); throw new Error('x'); }); mark('a'); (() => reg.register({}, 1))(); mark('z');");
        w.Engine.JobContext = "host";
        Assert.Throws<JsException>(() => w.Engine.Evaluate("$262.gc();", "gc.js", Ct));
        Assert.Equal("cleanup:a", w.Text);
        Assert.Equal("host", w.Engine.JobContext);

        // A limit, one the run survives in a budget of its own.
        w = new World(configure: o => o.Limits = new EngineLimits { Fuel = 100_000 });
        w.Engine.JobContext = "host";
        Assert.Throws<JsLimitException>(() => w.Engine.RunWithBudget(
            () => w.Engine.Evaluate("mark('a'); Promise.resolve().then(() => { seen('job'); for (;;); }); Promise.resolve().then(() => seen('next')); mark('entry');", "t.js", Ct)));
        Assert.Equal("host", w.Engine.JobContext);

        // Each kind of stop inside a job: a recursion that reaches the native depth limit, then an interrupt.
        w = new World(configure: o => o.Limits = new EngineLimits { MaxNativeDepth = 20 });
        w.Engine.JobContext = "host";
        Assert.Throws<JsLimitException>(() => w.Run("mark('a'); Promise.resolve().then(() => { function f() { [1].map(f); } f(); }); mark('entry');"));
        Assert.Equal("host", w.Engine.JobContext);

        w = new World();
        w.Engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            w.Engine.Interrupt();
            return default;
        });
        w.Engine.JobContext = "host";
        JsLimitException stopped = Assert.Throws<JsLimitException>(() => w.Run("mark('a'); Promise.resolve().then(() => { stop(); for (;;); }); mark('entry');"));
        Assert.Equal(LimitKind.Terminated, stopped.Kind);
        Assert.Equal("host", w.Engine.JobContext);
        w.Run("seen('after')");
        Assert.Equal("after:host", w.Text);
    }

    [Fact]
    public void JobsDrainedInsideAJobGiveTheOuterContextBack()
    {
        var w = new World();
        var thrown = new List<string>();
        w.Engine.DefineGlobalFunction("drain", 0, (_, _) =>
        {
            try
            {
                w.Engine.RunJobs(Ct);
            }
            catch (JsException e)
            {
                thrown.Add(e.Message);
            }

            return default;
        });
        w.Run("""
            var reg = new FinalizationRegistry(() => { seen('inner-cleanup'); throw new Error('inner'); });
            const ok = Promise.resolve();
            mark('a'); ok.then(() => { drain(); seen('outer'); $262.gc(); drain(); seen('outer2'); });
            mark('b'); ok.then(() => seen('inner'));
            mark('c'); (() => reg.register({}, 1))();
            mark('z');
            """);
        Assert.Equal("inner:b outer:a inner-cleanup:c outer2:a", w.Text);
        Assert.Single(thrown);
    }

    [Fact]
    public void EveryCleanupCallbackRunsUnderItsOwnRegistration()
    {
        var w = new World();
        w.Run("var reg = new FinalizationRegistry(h => seen(h)); (() => { mark('a'); reg.register({}, 'one'); mark('b'); reg.register({}, 'two'); mark('z'); })();");
        w.Run("mark('collector'); $262.gc();");
        Assert.Equal("one:a two:b", w.Text);
    }

    // ---- the host's side -----------------------------------------------------------------------------

    [Fact]
    public void APromiseTheHostSettlesLaterFromItsOwnCodeKeepsItsMakersContext()
    {
        var w = new World();
        var made = new Queue<JsPromise>();
        w.Engine.DefineGlobalFunction("later", 0, (_, _) =>
        {
            made.Enqueue(w.Engine.MainRealm.NewPromise());
            return made.Peek().Value;
        });
        w.Run("var thenable = { then(ok) { seen('thenable'); ok(); } }; mark('maker'); later().then(() => seen('reaction')); mark('z');");
        w.Engine.JobContext = "loop";
        made.Dequeue().Resolve(w.Engine.Global.Get("thenable"));
        w.Engine.RunJobs(Ct);
        Assert.Equal("thenable:maker reaction:maker", w.Text);
        Assert.Equal("loop", w.Engine.JobContext);

        // Settled on behalf of script, it is the caller that sets the work in motion.
        w.Log.Clear();
        w.Engine.DefineGlobalFunction("fire", 1, (_, a) =>
        {
            made.Dequeue().Resolve(a[0]);
            return default;
        });
        w.Run("mark('maker'); later(); mark('caller'); fire(thenable); mark('z');");
        Assert.Equal("thenable:caller", w.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHostTaskCarriesTheCallersContextToItsContinuations(bool fails)
    {
        var w = new World();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Engine.DefineGlobalFunction("work", 1, (_, a) =>
        {
            JsValue callback = a[0];
            return JsMarshal.FromTask(w.Engine.MainRealm, "host.work", async () =>
            {
                await gate.Task;
                w.Log.Add("dotnet:" + w.Engine.JobContext);
                w.Engine.Call(callback, default, default, Ct);
                if (fails)
                {
                    throw new InvalidOperationException("failed");
                }
            });
        });
        w.Run("Object.defineProperty(Object.prototype, 'x', { value: 0 }); mark('caller'); work(() => { seen('callback'); Promise.resolve().then(() => seen('job')); }).then(() => seen('ok'), () => seen('failed')); mark('z');");
        w.Engine.JobContext = "loop";
        gate.SetResult();
        w.Engine.RunUntilIdle(Ct);
        Assert.Equal("dotnet:caller callback:caller job:caller " + (fails ? "failed" : "ok") + ":caller", w.Text);
        Assert.Equal("loop", w.Engine.JobContext);
    }

    [Fact]
    public void AContinuationRunByANestedPumpDoesNotTakeThePumpersContext()
    {
        var w = new World();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Engine.DefineGlobalFunction("work", 1, (_, a) =>
        {
            JsValue callback = a[0];
            return JsMarshal.FromTask(w.Engine.MainRealm, "host.work", async () =>
            {
                await gate.Task;
                w.Engine.Call(callback, default, default, Ct);
            });
        });
        w.Engine.DefineGlobalFunction("pump", 0, (_, _) =>
        {
            gate.SetResult();
            w.Engine.RunUntilIdle(Ct);
            return default;
        });
        w.Run("mark('narrow'); work(() => seen('callback')); mark('broad'); Promise.resolve().then(() => { pump(); seen('after'); });");
        Assert.Equal("callback:narrow after:broad", w.Text);
    }

    [Fact]
    public void WorkTheHostQueuesCarriesTheContext()
    {
        var w = new World();
        var mine = new Queue<(AsyncStackContext Context, JsValue Callback)>();

        // Three ways a host can provide queueMicrotask: the engine's job queue, the engine's inbox, and a queue of its own.
        w.Engine.DefineGlobalFunction("onJobs", 1, (_, a) =>
        {
            JsValue callback = a[0];
            JsPromise done = w.Engine.MainRealm.NewPromise();
            done.Resolve(default);
            done.OnSettled((_, _) => w.Engine.Call(callback, default, default, Ct));
            return default;
        });
        w.Engine.DefineGlobalFunction("onInbox", 1, (_, a) =>
        {
            JsValue callback = a[0];
            w.Engine.Dispatch(() => w.Engine.Call(callback, default, default, Ct));
            return default;
        });
        w.Engine.DefineGlobalFunction("onOwn", 1, (_, a) =>
        {
            mine.Enqueue((w.Engine.CaptureAsyncContext(), a[0]));
            return default;
        });
        w.Run("mark('a'); onJobs(() => seen('jobs')); mark('b'); onInbox(() => seen('inbox')); mark('c'); onOwn(() => { seen('own'); Promise.resolve().then(() => seen('ownJob')); }); mark('z');");
        w.Engine.RunUntilIdle(Ct);
        while (mine.TryDequeue(out (AsyncStackContext Context, JsValue Callback) item))
        {
            using AsyncStackScope scope = AsyncStackContext.Enter(item.Context);
            w.Engine.Call(item.Callback, default, default, Ct);
            w.Engine.RunJobs(Ct);
        }

        Assert.Equal("jobs:a inbox:b own:c ownJob:c", w.Text);
        Assert.Null(w.Engine.JobContext);
    }

    // ---- fail closed ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("Promise.resolve().then(() => seen('ran'))")]
    [InlineData("const p = new Promise(() => {}); p.then(() => seen('ran'))")]
    [InlineData("(async () => { try { await 0; } catch { seen('ran'); } seen('ran'); })()")]
    [InlineData("new Promise(r => r({ then() { seen('ran'); } }))")]
    [InlineData("(async function* () { seen('ran'); })().next()")]
    [InlineData("import('m.js').catch(() => seen('ran'))")]
    [InlineData("var o = {}; new FinalizationRegistry(() => seen('ran')).register(o, 1); o = null; $262.gc()")]
    [InlineData("Array.fromAsync([1], () => seen('ran'))")]
    [InlineData("later()")]
    public void AHookThatThrowsEndsTheRunAndTheWorkNeverRuns(string script)
    {
        var w = new World();
        w.Host.Add("m.js", "seen('ran')");
        w.Engine.DefineGlobalFunction("later", 0, (_, _) => w.Engine.MainRealm.NewPromise().Value);
        w.Capture = static _ => throw new InvalidOperationException("no context");
        JsLimitException e = Assert.Throws<JsLimitException>(() => w.Engine.Evaluate("try { " + script + "; } catch (x) { seen('caught'); } seen('went on')", "t.js", Ct));
        Assert.Equal(LimitKind.JobContext, e.Kind);
        Assert.IsType<InvalidOperationException>(e.InnerException);
        Assert.NotNull(e.Report);
        Assert.False(w.Engine.RecordLog.IsReplayable);
        w.Capture = static x => x.JobContext;
        w.Engine.RunUntilIdle(Ct);
        Assert.Equal(string.Empty, w.Text);
    }

    [Fact]
    public void TheHookCannotRunScriptOrChangeTheEngine()
    {
        var w = new World();
        w.Run("var side = 0; var f = () => { side++; };");
        JsValue f = w.Engine.Global.Get("f");
        var refused = new List<string>();
        void Refused(string name, Action attempt)
        {
            try
            {
                attempt();
            }
            catch (InvalidOperationException)
            {
                refused.Add(name);
            }
        }

        w.Capture = e =>
        {
            Refused("call", () => e.Call(f, default, default, Ct));
            Refused("evaluate", () => e.Evaluate("side++", "h.js", Ct));
            Refused("run", () => e.RunJobs(Ct));
            Refused("define", () => e.DefineGlobalFunction("g", 0, (_, _) => default));
            Refused("set", () => e.JobContext = "x");
            Refused("promise", () => e.MainRealm.NewPromise());
            return e.CaptureStack(int.MaxValue).Frames.Count;
        };
        w.Run("Promise.resolve().then(() => seen('job'))");
        Assert.Equal(["call", "evaluate", "run", "define", "set", "promise"], refused);
        Assert.Equal(0, w.Engine.Global.Get("side").AsNumber);
        Assert.Equal("job:1", w.Text);
    }

    [Fact]
    public void WithoutAHookThereIsNoContext()
    {
        var w = new World(hook: false);
        w.Run("Promise.resolve().then(() => seen('job'))");
        Assert.Equal("job:-", w.Text);
        Assert.Throws<InvalidOperationException>(() => w.Engine.JobContext = "x");
    }

    // A report is built when the work that threw is over; nothing installed by script may run then.
    [Theory]
    [InlineData("Promise.resolve().then(() => { throw bad; })")]
    [InlineData("throw bad")]
    public void DescribingAThrownValueRunsNoAccessor(string script)
    {
        var w = new World();
        w.Engine.Evaluate("var bad = {}; for (const k of ['message', 'constructor']) Object.defineProperty(bad, k, { get: seen.bind(null, k) });", "s.js", Ct);
        JsException e = Assert.Throws<JsException>(() => w.Engine.Evaluate(script, "t.js", Ct));
        Assert.NotNull(e.Report);
        Assert.Equal(string.Empty, w.Text);
    }

    // ---- bills and replay ----------------------------------------------------------------------------

    private const string Busy = """
        const out = [];
        async function* g() { for (let i = 0; i < 20; i++) { await 0; yield i; } }
        (async () => {
          for await (const x of g()) out.push(await Promise.all([x, { then(ok) { ok(x); } }]));
          out.push(await Array.fromAsync([1, 2, 3], async v => v * 2));
          const reg = new FinalizationRegistry(() => {});
          reg.register({}, 1);
          await import('m.js');
          seen('end');
        })();
        """;

    [Fact]
    public void AHookChangesNoBillNoRecordAndNoReplay()
    {
        (long Fuel, long Allocated, byte[] Log) Run(bool hook, bool hostQueue)
        {
            var w = new World(hostQueue, o =>
            {
                if (o.CaptureJobContext is not null)
                {
                    o.CaptureJobContext = r => string.Join('\n', r.Engine.CaptureStack(int.MaxValue).Frames.Select(f => f.Function));
                }
            }, hook);
            w.Host.Add("m.js", "export default 1;");
            w.Run(Busy);
            Assert.Single(w.Log);
            return (w.Engine.AgentInternal.FuelRemaining, w.Engine.AgentInternal.Allocated, w.Engine.RecordLog.ToArray());
        }

        foreach (bool hostQueue in new[] { false, true })
        {
            (long Fuel, long Allocated, byte[] Log) without = Run(false, hostQueue);
            (long Fuel, long Allocated, byte[] Log) with = Run(true, hostQueue);
            Assert.Equal(without.Fuel, with.Fuel);
            Assert.Equal(without.Allocated, with.Allocated);
            Assert.Equal(without.Log, with.Log);
        }

        var recorded = new World();
        recorded.Host.Add("m.js", "export default 1;");
        recorded.Run(Busy);
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(recorded.Engine.RecordLog.ToArray()),
            new ReplayOptions { Trace = false, Configure = e => e.DefineGlobalFunction("seen", 1, (_, _) => default) },
            Ct);
        Assert.Null(replay.Divergence);
    }

    // ---- attacks -------------------------------------------------------------------------------------

    // The host of these tests: a party is a script on the stack, and the context is every party that had a hand in the work.
    private static string Parties(ScriptEngine e)
    {
        var parties = new SortedSet<string>(StringComparer.Ordinal);
        parties.UnionWith((e.JobContext as string)?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? []);
        parties.UnionWith(e.CaptureStack(int.MaxValue).Frames.Where(f => !f.IsNative && !f.IsHost).Select(f => f.Source.Name[..1]));
        return string.Join(",", parties);
    }

    private const string Broad = """
        export async function run(label) { await 0; power(label); }
        export function now(label) { power(label); }
        export function give(f) { f(label => power(label)); }
        export async function awaits(p) { await p; power('awaited'); }
        export function chain(p) { return p.then(() => power('chained')); }
        export async function plain() { await Promise.resolve(); Promise.resolve().then(() => power('own')); }
        """;

    public static TheoryData<string> Attacks =>
    [
        "run('x');",
        "Promise.resolve('x').then(c => now(c));",
        "Promise.resolve('x').then(now);",
        "Promise.resolve().then(now.bind(null, 'x'));",
        "Promise.resolve('x').then(power);",
        "Promise.reject('x').catch(power);",
        "Promise.resolve('x').finally(power.bind(null, 'x'));",
        "Promise.resolve('x').then(new Proxy(power, {}));",
        "Promise.prototype.then.call(Promise.resolve('x'), power);",
        "(async () => { await 0; power('x'); })();",
        "(async () => { try { await Promise.reject(1); } catch { power('x'); } })();",
        "function down(n, f) { if (n === 0) f(); else down(n - 1, f); } (async () => { await 0; down(200, () => run('x')); })();",
        "give(async f => { await 0; f('x'); });",
        "give(f => Promise.resolve('x').then(f));",
        "Promise.resolve({ then: power });",
        "Promise.resolve({ then: power.bind(null, 'x') });",
        "(async () => ({ then: power.bind(null, 'x') }))();",
        "(async () => { await { then: power.bind(null, 'x') }; })();",
        "class P extends Promise { static get [Symbol.species]() { return function (ex) { ex(power.bind(null, 'x'), () => {}); }; } } new P(r => r()).then(() => 1);",
        "const then = Promise.prototype.then; Promise.prototype.then = function (a, b) { return then.call(this, power.bind(null, 'x'), b); }; chain(Promise.resolve()); Promise.prototype.then = then;",
        "(async () => { await Array.fromAsync([1], power); })();",
        "(async () => { for await (const x of ['x']) power(x); })();",
    ];

    [Theory]
    [MemberData(nameof(Attacks))]
    public void NarrowCodeGainsNothingThroughWhatRunsLater(string attack)
    {
        var w = new World();
        w.Capture = Parties;
        var used = new List<string>();
        w.Engine.DefineGlobalFunction("power", 1, (_, _) =>
        {
            used.Add(Parties(w.Engine));
            return default;
        });
        w.Host.Add("b.js", Broad)
            .Add("n.js", "import { run, now, give, chain } from 'b.js'; export function go() { " + attack + " }")
            .Add("m.js", "import { go } from 'n.js'; go();");
        w.Engine.EvaluateModule("m.js", Ct);
        Assert.NotEmpty(used);
        Assert.All(used, parties => Assert.Contains("n", parties.Split(',')));
    }

    [Theory]
    [MemberData(nameof(Attacks))]
    public void NarrowCodeBuiltAsTreesGainsNothingEither(string attack)
    {
        foreach (int threshold in new[] { 0, 1 })
        {
            var w = new World(configure: o => o.CompileThreshold = threshold) { Capture = Parties };
            var used = new List<string>();
            w.Engine.DefineGlobalFunction("power", 1, (_, _) =>
            {
                used.Add(Parties(w.Engine));
                return default;
            });
            string narrow = "import { run, now, give, chain } from 'b.js'; export function go() { " + attack + " }";
            const string Cell = "const { go } = await import('n.js'); go();";
            w.Host.Add("b.js", Tree(Broad, ParseGoal.Module), new SourceText(Broad, "b.js"))
                .Add("n.js", Tree(narrow, ParseGoal.Module), new SourceText(narrow, "n.js"));
            w.Engine.EvaluateCell(Tree(Cell, ParseGoal.AsyncFunctionBody), new SourceText(Cell, "cell.ts"), Ct);
            Assert.NotEmpty(used);
            Assert.All(used, parties => Assert.Contains("n", parties.Split(',')));
        }
    }

    // Who resolves a promise does not become the author of what someone else had waiting on it.
    [Fact]
    public void AReactionKeepsTheContextOfWhoRegisteredIt()
    {
        var w = new World();
        w.Capture = Parties;
        var used = new List<string>();
        w.Engine.DefineGlobalFunction("power", 1, (_, _) =>
        {
            used.Add(Parties(w.Engine));
            return default;
        });
        w.Host.Add("b.js", Broad)
            .Add("n.js", "export let open; export const gate = new Promise(r => open = r);")
            .Add("m.js", "import { awaits } from 'b.js'; import { gate, open } from 'n.js'; awaits(gate); Promise.resolve().then(() => open());");
        w.Engine.EvaluateModule("m.js", Ct);
        Assert.Equal(["b,m"], used);
    }
}
