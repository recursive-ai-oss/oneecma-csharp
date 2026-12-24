using RecursiveAI.OneEcma.Diagnostics;

using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary><see cref="JsRealm.GuardObject"/>: every route that changes a guarded object asks first, in every tier.</summary>
public sealed class ObjectGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The host: <c>guard(x, ...)</c> guards objects, <c>refuse(flag)</c> turns refusals on and off, <c>asked()</c> lists the questions.</summary>
    private sealed class Host
    {
        public readonly List<string> Asked = [];
        public bool Refusing = true;

        public void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            engine.DefineGlobalFunction("guard", 1, (_, a) =>
            {
                foreach (JsValue v in a)
                {
                    realm.GuardObject(v.AsObject!, m =>
                    {
                        string question = m.Kind + (m.Key.IsUndefined ? string.Empty : " " + (m.Key.IsObject ? "object" : m.Key.IsSymbol ? "symbol" : realm.ToDisplayString(m.Key)));
                        Asked.Add(question);
                        if (Refusing)
                        {
                            throw realm.NewException("TypeError", "guarded: " + question);
                        }
                    });
                }

                return default;
            });
        }
    }

    // compiled: every function is compiled at its first call; otherwise everything is interpreted.
    public static TheoryData<bool, ExecutionMode> Tiers => new()
    {
        { false, ExecutionMode.Fast },
        { false, ExecutionMode.Friendly },
        { true, ExecutionMode.Fast },
    };

    private static ScriptEngine Engine(Host host, bool compiled = false, ExecutionMode mode = ExecutionMode.Fast, long allocation = 256L << 20)
        => new(new ScriptEngineOptions { Configure = host.Configure, Limits = new EngineLimits { MaxAllocatedBytes = allocation }, Mode = mode, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });

    private static string Run(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source, "guard.js", Ct));

    // Targets of one shape each time, and a description of all the state a guard covers.
    private const string World = """
        const sym = Symbol('s');
        const held = {};
        function make() {
          class Safe { measure(x) { return x; } static make() {} }
          const t = {
            o: { a: 1, b: 2, [sym]: 3 }, arr: [3, 1, 2], sparse: [1, , 3], m: new Map([['k', 1]]), s: new Set([1]),
            d: new Date(0), r: /a/g, Safe, proto: Safe.prototype, f: function () {}, wm: new WeakMap(), ws: new WeakSet(),
            args: (function (p) { return arguments; })(1),
            acc: Object.defineProperty({ hidden: 0 }, 'x', { set(v) { this.hidden = v; }, get() { return this.hidden; }, configurable: true }),
          };
          t.r.test('a');
          return t;
        }
        const names = ['o', 'arr', 'sparse', 'm', 's', 'd', 'r', 'Safe', 'proto', 'f', 'wm', 'ws', 'args', 'acc'];
        const protect = t => guard(...names.map(n => t[n]));
        const ids = new WeakMap(); let nextId = 0;
        const id = x => (typeof x === 'object' && x !== null) || typeof x === 'function' ? (ids.has(x) || ids.set(x, ++nextId), '#' + ids.get(x)) : typeof x === 'symbol' ? x.toString() : typeof x + ':' + x;
        function describe(t) {
          return names.map(n => {
            const x = t[n];
            let text = n + ' ' + id(Object.getPrototypeOf(x)) + ' ' + Object.isExtensible(x);
            for (const k of Reflect.ownKeys(x)) {
              const p = Object.getOwnPropertyDescriptor(x, k);
              text += ' ' + String(k) + '=' + ('value' in p ? id(p.value) : 'accessor ' + id(p.get) + id(p.set)) + (p.writable ? 'w' : '') + (p.enumerable ? 'e' : '') + (p.configurable ? 'c' : '');
            }
            if (n === 'm') text += ' ' + [...x].map(e => id(e[0]) + id(e[1]));
            if (n === 's') text += ' ' + [...x].map(id);
            if (n === 'd') text += ' ' + x.getTime();
            if (n === 'r') text += ' ' + x.source + '/' + x.flags;
            if (n === 'wm') text += ' ' + x.has(held) + id(x.get(held));
            if (n === 'ws') text += ' ' + x.has(held);
            return text;
          }).join('\n');
        }
        """;

    /// <summary>Attacks, each a body over the targets <c>t</c> and a value <c>v</c> that differs from run to run.</summary>
    private static readonly string[] Attacks =
    [
        "t.o.a = v", "t.o.z = v", "t.o['a'] = v", "const k = 'a'; t.o[k] = v", "t.o[0] = v", "t.o[sym] = v", "t.o.a += v", "t.o.a++", "--t.o.a", "t.o.a &&= v", "t.o.z ??= v", "t.o.c ||= v",
        "delete t.o.a", "delete t.o['b']", "delete t.o[sym]", "[t.o.a] = [v]", "({ x: t.o.a } = { x: v })", "[...t.o.a] = [v]", "for (t.o.a of [v]);", "for (t.o.a in { q: 1 });",
        "t.o.__proto__ = { v }", "t.o.__defineGetter__('a', () => v)", "t.o.__defineSetter__('z', x => x)",
        "Object.defineProperty(t.o, 'a', { value: v })", "Object.defineProperties(t.o, { a: { value: v } })", "Object.assign(t.o, { a: v })", "Object.setPrototypeOf(t.o, { v })",
        "Object.preventExtensions(t.o)", "Object.seal(t.o)", "Object.freeze(t.o)", "Reflect.set(t.o, 'a', v)", "Reflect.set({ a: 0 }, 'a', v, t.o)", "Reflect.defineProperty(t.o, 'a', { value: v })",
        "Reflect.deleteProperty(t.o, 'a')", "Reflect.setPrototypeOf(t.o, { v })", "Reflect.preventExtensions(t.o)",
        "class B { a() {} static set() { super.a = v } } B.set.call(t.o)", "const h = { __proto__: { }, set() { super.a = v } }; h.set.call(t.o)",
        "class A { constructor() { return t.o } } class C extends A { z = v } new C()",
        "const child = Object.create(t.o); Reflect.set(t.o, 'a', v, t.o)",
        "new Proxy(t.o, {}).a = v", "delete new Proxy(t.o, {}).a", "new Proxy(new Proxy(t.o, {}), {}).z = v", "Object.freeze(new Proxy(t.o, {}))", "new Proxy(t.o, { set(target, k, x) { target[k] = x; return true } }).a = v",
        "with (t.o) { a = v }", "with (t.o) eval('a = v')", "Function.prototype.call.call(Object.assign, null, t.o, { a: v })", "JSON.parse('[1]', function (k, x) { if (k === '0') { this[0] = t.o; t.o.a = v } return x })",
        "t.proto.measure = x => v", "Object.defineProperty(t.proto, 'measure', { value: () => v })", "delete t.proto.measure", "t.Safe.make = v", "Object.setPrototypeOf(t.Safe, {})", "t.f.prototype = v", "t.f.z = v", "delete t.f.name",
        "t.arr[0] = v", "t.arr[3] = v", "t.arr[9] = v", "t.arr.z = v", "t.arr.length = 0", "t.arr.length = 9", "t.arr[0]++", "delete t.arr[0]", "t.arr.push(v)", "t.arr.pop()", "t.arr.shift()", "t.arr.unshift(v)", "t.arr.splice(0, 1)",
        "t.arr.splice(0, 0, v)", "t.arr.splice(0, 1, v)", "t.arr.sort()", "t.arr.reverse()", "t.arr.fill(v)", "t.arr.copyWithin(0, 1)", "Object.freeze(t.arr)", "Object.defineProperty(t.arr, 'length', { writable: false })",
        "Array.from.call(function () { return t.arr }, [v, v])", "Array.of.call(function () { return t.arr }, v)", "[1].map.call(Object.assign([v], { constructor: { [Symbol.species]: function () { return t.arr } } }), x => x)",
        "const src = [v, v]; src.constructor = { [Symbol.species]: function () { return t.arr } }; src.slice()", "const src = [v]; src.constructor = { [Symbol.species]: function () { return t.arr } }; src.concat()",
        "t.sparse[1] = v", "t.sparse.push(v)", "t.sparse.reverse()",
        "t.args[0] = v", "delete t.args[0]", "Object.defineProperty(t.args, '0', { value: v })",
        "t.acc.x = v", "const c = Object.create(t.acc); c.x = v; t.acc.x = v",
        "t.m.set('k', v)", "t.m.set(v, v)", "t.m.delete('k')", "t.m.clear()", "t.m.getOrInsert(v, v)", "t.m.getOrInsertComputed(v, x => x)", "Map.prototype.set.call(t.m, v, v)", "t.m.z = v",
        "t.s.add(v)", "t.s.delete(1)", "t.s.clear()",
        "t.wm.set(held, v)", "t.wm.getOrInsert(held, v)", "t.wm.getOrInsertComputed(held, () => v)", "t.ws.add(held)",
        "t.d.setTime(v)", "t.d.setMilliseconds(v)", "t.d.setUTCSeconds(v)", "t.d.setMinutes(v)", "t.d.setUTCHours(v)", "t.d.setDate(v + 2)", "t.d.setMonth(v)", "t.d.setFullYear(v)", "t.d.setUTCFullYear(v)", "t.d.setYear(v)",
        "t.r.lastIndex = v", "t.r.compile('b' + v)", "t.r.exec('xxa')", "t.r.test('b')", "'aaa'.match(t.r)", "'aaa'.replace(t.r, 'b')", "'aaa'.search(t.r); t.r.lastIndex = v",
    ];

    private static string Script(string attack) => $$"""
        {{World}}
        const attack = (t, v) => { {{attack}} };
        """;

    [Theory]
    [MemberData(nameof(Tiers))]
    public void EveryRouteAsksBeforeChanging(bool compiled, ExecutionMode mode)
    {
        var failures = new List<string>();
        foreach (string attack in Attacks)
        {
            var host = new Host();
            ScriptEngine engine = Engine(host, compiled, mode);
            engine.Evaluate(Script(attack), "attack.js", Ct);

            // Unguarded, the attack changes something (so a refusal below means something), and warms the site caches on this shape.
            string outcome = Run(engine, """
                (() => {
                  const twin = make(), before = describe(twin);
                  attack(twin, 7);
                  const changed = describe(twin) !== before;
                  for (let i = 0; i < 40; i++) attack(make(), i + 2);
                  const fresh = make(), used = make();
                  for (let i = 0; i < 4; i++) { try { attack(used, i + 2) } catch {} }
                  protect(fresh); protect(used);
                  const report = [changed ? '' : 'the attack changes nothing'];
                  for (const [name, t] of [['fresh', fresh], ['used', used]]) {
                    const state = describe(t);
                    let message = 'nothing';
                    try { attack(t, 1000) } catch (e) { message = e.message }
                    if (describe(t) !== state) report.push(name + ' changed:\n' + state + '\n--\n' + describe(t));
                    if (name === 'fresh' && !message.startsWith('guarded: ')) report.push('threw ' + message);
                  }
                  return report.filter(x => x).join('; ');
                })()
                """);
            if (outcome.Length > 0)
            {
                failures.Add(attack + " -> " + outcome);
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void NoBuiltInChangesAGuardedObject(bool compiled, ExecutionMode mode)
    {
        var host = new Host();
        // The limit counts every byte ever asked for, and this makes some hundred thousand calls.
        ScriptEngine engine = Engine(host, compiled, mode, allocation: 1L << 40);
        engine.Evaluate(World, "world.js", Ct);

        // Every built-in of these objects, with each target as receiver and as first argument, and arguments of several kinds.
        string outcome = Run(engine, """
            (() => {
              const t = make();
              protect(t);
              const before = describe(t), failures = [];
              const sources = [Object, Reflect, Array, Array.prototype, Map, Map.prototype, Set.prototype, WeakMap.prototype, WeakSet.prototype, Date.prototype,
                RegExp.prototype, String.prototype, Function.prototype, Object.prototype, JSON, Iterator.prototype, Promise];
              const argumentLists = [[], [0], [0, 1], [1, 0, 9], ['a'], ['a', 5], ['a', { value: 5 }], [held, 5], [{ z: 5 }], [x => 5], [(a, b) => b - a], ['z', () => 5], [[['q', 1]]], [new Set([9])], ['b', 'g']];
              let calls = 0;
              for (const source of sources) {
                for (const key of Reflect.ownKeys(source)) {
                  const p = Object.getOwnPropertyDescriptor(source, key);
                  for (const f of [p.value, p.set]) {
                    if (typeof f !== 'function') continue;
                    for (const n of names) {
                      for (const args of argumentLists) {
                        for (const [receiver, list] of [[t[n], args], [source, [t[n], ...args]], ['aaa', [t[n], ...args]]]) {
                          try {
                            const result = Reflect.apply(f, receiver, list);
                            calls++;
                            // An unhandled rejection would end the script.
                            if (result instanceof Promise) result.catch(() => {});
                          } catch {}
                        }
                      }
                      if (describe(t) !== before) return String(key) + ' on ' + n + ' changed:\n' + describe(t);
                    }
                  }
                }
              }
              return calls > 5000 ? '' : 'only ' + calls + ' calls';
            })()
            """);

        Assert.Equal(string.Empty, outcome);
    }

    [Fact]
    public void AnAllowedChangeHappensAndIsAskedAbout()
    {
        var host = new Host { Refusing = false };
        ScriptEngine engine = Engine(host);
        engine.Evaluate(World, "world.js", Ct);

        string state = Run(engine, """
            const t = make(); protect(t);
            t.o.a = 5; t.o.z = 6; delete t.o.b; t.arr.push(4); t.m.set('n', 2); t.s.delete(1); t.d.setTime(5);
            Object.setPrototypeOf(t.o, null); Object.preventExtensions(t.o);
            [t.o.a, t.o.z, 'b' in t.o, t.arr, t.m.get('n'), t.s.size, t.d.getTime()].join(' ')
            """);

        Assert.Equal("5 6 false 3,1,2,4 2 0 5", state);
        Assert.Equal(
            ["DefineProperty a", "DefineProperty z", "DeleteProperty b", "DefineProperty 3", "AddEntry n", "DeleteEntry 1", "SetTime", "SetPrototype", "PreventExtensions"],
            host.Asked);
    }

    [Fact]
    public void ABuiltInStopsAtTheRefusedStepAndConversionsRunFirst()
    {
        var host = new Host { Refusing = false };
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = host.Configure });

        // The guard is put on during the argument conversion: the write that follows is still asked about.
        engine.Evaluate("globalThis.d = new Date(0); globalThis.a = [1, 2, 3]; globalThis.m = new Map();", "setup.js", Ct);
        host.Refusing = true;
        Assert.Equal("0 1,2,3 0", Run(engine, """
            try { d.setTime({ valueOf() { guard(d); return 5 } }) } catch {}
            try { a.length = { valueOf() { guard(a); return 0 } } } catch {}
            try { m.getOrInsertComputed(1, () => { guard(m); return 2 }) } catch {}
            [d.getTime(), a.join(), m.size].join(' ')
            """));
    }

    [Fact]
    public void TheHostsOwnChangesAreNotAskedButScriptTheySetOffIs()
    {
        var host = new Host();
        ScriptEngine engine = Engine(host);
        JsRealm realm = engine.MainRealm;
        engine.Evaluate("""
            globalThis.state = { n: 0 };
            globalThis.o = { a: 1, set viaSetter(v) { state.n = v; }, set native(v) { Object.freeze(state); } };
            globalThis.p = new Proxy(state, { defineProperty(t, k, d) { t.n = 9; return true; } });
            guard(o, state);
            """, "page.js", Ct);
        JsObject o = realm.Get(realm.Global, "o").AsObject!;
        JsObject state = realm.Get(realm.Global, "state").AsObject!;

        Assert.True(realm.Set(o, "a", JsValue.FromNumber(2)));
        realm.DefineData(o, "b", JsValue.FromNumber(3));
        realm.DefineData(o, realm.WellKnownSymbol("iterator"), JsValue.Null);
        realm.DefineAccessor(o, "c", null, null);
        Assert.True(realm.Delete(o, "b"));
        engine.SetProperty(state, "h", JsValue.FromNumber(1));
        Assert.Empty(host.Asked);

        Assert.Throws<JsException>(() => realm.Set(o, "viaSetter", JsValue.FromNumber(1)));
        Assert.Throws<JsException>(() => realm.Set(o, "native", JsValue.FromNumber(1)));
        Assert.Throws<JsException>(() => realm.DefineData(realm.Get(realm.Global, "p").AsObject!, "q", JsValue.Null));
        JsValue push = engine.Evaluate("(function () { state.n = 3 })", "f.js", Ct);
        Assert.Throws<JsException>(() => realm.Call(push, default));
        Assert.Equal(["DefineProperty n", "PreventExtensions", "DefineProperty n", "DefineProperty n"], host.Asked);
        Assert.Equal(0, realm.Get(state, "n").AsNumber);
    }

    [Fact]
    public void JobsThatRunOnlyBuiltInsAreAsked()
    {
        var host = new Host();
        ScriptEngine engine = Engine(host);
        engine.Evaluate("globalThis.o = { a: 1 }; guard(o); globalThis.seen = 'none'; Promise.resolve(o).then(Object.freeze.bind(null, o)).catch(e => seen = e.message);", "page.js", Ct);

        Assert.Equal("guarded: PreventExtensions", Run(engine, "seen"));
    }

    [Theory]
    [MemberData(nameof(Tiers))]
    public void TheGlobalObjectAndBuiltInObjectsCanBeGuarded(bool compiled, ExecutionMode mode)
    {
        var host = new Host { Refusing = false };
        ScriptEngine engine = Engine(host, compiled, mode);

        // Guarded before the script touches them, so their built-ins are still to be made when the guard is on.
        engine.Evaluate("var q = 0; var later = 0; guard(globalThis, Array.prototype, Math, Object.prototype, Number.prototype);", "setup.js", Ct);
        engine.Evaluate("[1].map(x => Math.max(x, 0)); (5).toLocaleString(); new Intl.NumberFormat('en'); new Date(0).toLocaleString(); [2].toSorted();", "use.js", Ct);
        Assert.Empty(host.Asked);

        host.Refusing = true;
        Assert.Equal("0 0 undefined undefined undefined", Run(engine, """
            const attempts = [
              () => q = 1, () => globalThis.q = 2, () => implicit = 4, () => Array.prototype[0] = 1, () => Array.prototype.push(1),
              () => Array.prototype.map = null, () => Math.max = null, () => Object.prototype.polluted = 1, () => ({}).__proto__.polluted = 1, () => (0, eval)('var fromEval = 1'),
            ];
            for (const attempt of attempts) { try { attempt() } catch {} }
            try { q = 5 } catch {}
            [q, Array.prototype.length, typeof implicit, typeof ({}).polluted, typeof fromEval].join(' ')
            """));
        Assert.Throws<JsException>(() => engine.Evaluate("later = 9", "later.js", Ct));
        Assert.Throws<JsException>(() => engine.Evaluate("function declared() {}", "declared.js", Ct));
    }

    [Fact]
    public void AGuardOnAProxyGuardsTheTarget()
    {
        var host = new Host();
        ScriptEngine engine = Engine(host);

        Assert.Equal("guarded: DefineProperty a guarded: DefineProperty a 1", Run(engine, """
            const target = { a: 1 }, p = new Proxy(target, {}); guard(p);
            const out = [];
            try { p.a = 2 } catch (e) { out.push(e.message) }
            try { target.a = 2 } catch (e) { out.push(e.message) }
            out.push(target.a); out.join(' ')
            """));
    }

    // What a disposable stack and a finalization registry hold is seen only through what disposing and unregistering do.
    private const string Holders = """
        const log = [];
        const res = { [Symbol.dispose]() { log.push('res') }, [Symbol.asyncDispose]() { log.push('res') } };
        const sync = new DisposableStack(); sync.defer(() => log.push('first'));
        const async_ = new AsyncDisposableStack(); async_.defer(() => log.push('first'));
        const token = {}, registry = new FinalizationRegistry(() => {}); registry.register({}, 1, token);
        """;

    [Theory]
    [MemberData(nameof(Tiers))]
    public void DisposableStacksAndRegistriesAskBeforeChanging(bool compiled, ExecutionMode mode)
    {
        (string Change, string Question)[] changes =
        [
            ("sync.defer(() => log.push('new'))", "AddEntry object"), ("sync.use(res)", "AddEntry object"), ("sync.adopt(5, x => log.push(x))", "AddEntry 5"),
            ("sync.move()", "ReleaseEntries"), ("sync.dispose()", "ReleaseEntries"), ("sync[Symbol.dispose]()", "ReleaseEntries"), ("{ using held = sync; }", "ReleaseEntries"),
            ("async_.defer(() => log.push('new'))", "AddEntry object"), ("async_.use(res)", "AddEntry object"), ("async_.use(null)", "AddEntry null"),
            ("async_.adopt(5, x => log.push(x))", "AddEntry 5"), ("async_.move()", "ReleaseEntries"), ("async_.disposeAsync()", "ReleaseEntries"),
            ("async_[Symbol.asyncDispose]()", "ReleaseEntries"), ("registry.register(res, 2)", "AddEntry object"), ("registry.unregister(token)", "DeleteEntry object"),
        ];
        foreach ((string change, string question) in changes)
        {
            var host = new Host();
            ScriptEngine engine = Engine(host, compiled, mode);
            engine.Evaluate(Holders + "guard(sync, async_, registry);", "holders.js", Ct);
            bool rejects = change.Contains("disposeAsync", StringComparison.Ordinal) || change.Contains("asyncDispose", StringComparison.Ordinal);
            engine.Evaluate(rejects ? change + ".catch(e => { globalThis.error = e.message })" : "try { " + change + " } catch (e) { globalThis.error = e.message }", "change.js", Ct);

            Assert.Equal([question], host.Asked);
            Assert.Equal("guarded: " + question, Run(engine, "globalThis.error"));
            Assert.Equal("false,false,", Run(engine, "String([sync.disposed, async_.disposed, log])"));

            // Nothing was added, removed or taken away: each still holds what it did.
            host.Refusing = false;
            Assert.Equal("true", Run(engine, "String(registry.unregister(token))"));
            engine.Evaluate("sync.dispose()", "after.js", Ct);
            Assert.Equal("first", Run(engine, "String(log)"));
            engine.Evaluate("log.length = 0; async_.disposeAsync()", "after.js", Ct);
            Assert.Equal("first", Run(engine, "String(log)"));

            // Allowed, the change is asked about once and made.
            var allowed = new Host { Refusing = false };
            engine = Engine(allowed, compiled, mode);
            engine.Evaluate(Holders + "guard(sync, async_, registry);", "holders.js", Ct);
            engine.Evaluate(change, "change.js", Ct);
            Assert.Equal([question], allowed.Asked);
        }
    }

    [Fact]
    public void NothingIsAskedWhereNoStackChangesAndAMovedRecordIsAskedAboutAtItsNewStack()
    {
        var host = new Host();
        ScriptEngine engine = Engine(host);
        engine.Evaluate(Holders + "sync.dispose(); guard(sync); sync.dispose(); const empty = new DisposableStack(); guard(empty); empty.use(null); empty.use(undefined); { using x = res; }", "quiet.js", Ct);
        Assert.Empty(host.Asked);

        // The getter moves the stack and has the new one guarded before the resource is added to it.
        Assert.Equal("guarded: AddEntry object", Run(engine, """
            const from = new DisposableStack();
            try { from.use({ get [Symbol.dispose]() { const to = from.move(); guard(to); return () => {}; } }); 'added' } catch (e) { e.message }
            """));
    }

    [Theory]
    [InlineData(ExecutionMode.Friendly, false)]
    [InlineData(ExecutionMode.Fast, false)]
    [InlineData(ExecutionMode.Fast, true)]
    public void RefusalsOfStacksAndRegistriesReplay(ExecutionMode mode, bool compiled)
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = host.Configure, Mode = mode, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        engine.Evaluate(Holders + """
            guard(sync, async_, registry);
            const seen = [];
            for (const f of [() => sync.defer(() => {}), () => sync.use(res), () => sync.adopt(1, () => {}), () => sync.move(), () => async_.use(null), () => registry.register(res, 2), () => registry.unregister(token)]) {
              try { f(); seen.push('made') } catch (e) { seen.push(e.message) }
            }
            async_.disposeAsync().catch(e => seen.push(e.message));
            """, "holders.js", Ct);

        // A second entry, after the job that rejects: it passes only if every change was refused.
        JsException thrown = Assert.Throws<JsException>(() => engine.Evaluate(
            "if (seen.length !== 8 || seen.includes('made')) throw new Error('wrong: ' + seen); sync.dispose();", "after.js", Ct));
        Assert.Contains("guarded: ReleaseEntries", thrown.Message, StringComparison.Ordinal);
        int asked = host.Asked.Count;
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        foreach (bool trace in new[] { false, true })
        {
            ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = host.Configure }, Ct);
            Assert.Null(r.Divergence);
            Assert.Equal(asked, host.Asked.Count);
            Assert.Equal(thrown.Message, r.Exception!.Message);
            Assert.Equal(thrown.Report!.Headline, r.Report!.Headline);
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, false, false)]
    [InlineData(ExecutionMode.Friendly, false, false)]
    [InlineData(ExecutionMode.Fast, true, false)]
    [InlineData(ExecutionMode.Fast, false, true)]
    [InlineData(ExecutionMode.Fast, true, true)]
    public void ARunWithRefusalsReplaysWithTheSameReport(ExecutionMode mode, bool compiled, bool dotNetException)
    {
        int questions = 0;
        void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            engine.DefineGlobalFunction("guard", 1, (_, a) =>
            {
                realm.GuardObject(a[0].AsObject!, m =>
                {
                    // Every other change is allowed.
                    if (++questions % 2 == 0)
                    {
                        throw dotNetException
                            ? new InvalidOperationException("Safe belongs to its module")
                            : realm.NewException("TypeError", "Safe belongs to its module: " + realm.ToDisplayString(m.Key));
                    }
                });
                return default;
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Mode = mode, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        JsException thrown = Assert.Throws<JsException>(() => engine.Evaluate("""
            class Safe { measure() {} }
            guard(Safe.prototype);
            const seen = [];
            for (let i = 0; i < 6; i++) { try { Safe.prototype['k' + i] = i; seen.push('ok') } catch (e) { seen.push(e.constructor.name + ' ' + e.message) } }
            globalThis.seen = seen;
            function attack(p) { p.first = 1; p.measure = () => 0; }
            attack(Safe.prototype);
            """, "module.js", Ct));
        int asked = questions;
        Assert.Equal(8, asked);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        foreach (bool trace in new[] { false, true })
        {
            ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = Configure }, Ct);
            Assert.Null(r.Divergence);
            Assert.Equal(asked, questions);
            Assert.Equal(thrown.Message, r.Exception!.Message);
            if (!trace)
            {
                Assert.Equal(thrown.Report!.Headline, r.Report!.Headline);
            }
        }

        // The same run again gives the same report, explanation included.
        questions = 0;
        var second = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Mode = ExecutionMode.Friendly });
        JsException again = Assert.Throws<JsException>(() => second.Evaluate("""
            class Safe { measure() {} }
            guard(Safe.prototype);
            const seen = [];
            for (let i = 0; i < 6; i++) { try { Safe.prototype['k' + i] = i; seen.push('ok') } catch (e) { seen.push(e.constructor.name + ' ' + e.message) } }
            globalThis.seen = seen;
            function attack(p) { p.first = 1; p.measure = () => 0; }
            attack(Safe.prototype);
            """, "module.js", Ct));
        Assert.Equal(DiagnosticRenderer.Render(thrown.Report!), DiagnosticRenderer.Render(again.Report!));
        Assert.DoesNotContain("explanation unavailable", DiagnosticRenderer.Render(thrown.Report!), StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardMayNotRunScriptButSeesTheStackAndTheJobContext()
    {
        var refused = new List<string>();
        string? stack = null;
        object? context = null;
        ScriptEngine engine = null!;
        engine = new ScriptEngine(new ScriptEngineOptions
        {
            CaptureJobContext = _ => "captured",
            Configure = e => e.DefineGlobalFunction("guard", 1, (_, a) =>
            {
                JsRealm realm = e.MainRealm;
                JsObject target = a[0].AsObject!;
                realm.GuardObject(target, m =>
                {
                    Action[] attempts =
                    [
                        () => realm.Set(target, "x", JsValue.Null), () => realm.Get(target, "x"), () => e.Evaluate("1", "x.js", Ct),
                        () => realm.Call(realm.Get(realm.Global, "Object"), default), () => e.RunJobs(Ct), () => realm.GuardObject(target, _ => { }),
                        () => e.DefineGlobalFunction("g", 0, (_, _) => default),
                    ];
                    foreach (Action attempt in attempts)
                    {
                        refused.Add(Assert.ThrowsAny<Exception>(attempt).GetType().Name);
                    }

                    stack = string.Join(' ', e.CaptureStack().Frames.Select(f => f.Function));
                    context = e.JobContext;
                });
                return default;
            }),
        });

        engine.JobContext = "module A";
        engine.Evaluate("const o = {}; guard(o); function change() { Object.defineProperty(o, 'a', { value: 1 }) } change();", "page.js", Ct);

        Assert.All(refused, name => Assert.Equal(nameof(InvalidOperationException), name));
        Assert.Equal(7, refused.Count);
        Assert.Contains("change", stack, StringComparison.Ordinal);
        Assert.Contains("defineProperty", stack, StringComparison.Ordinal);
        Assert.Equal("module A", context);
    }

    [Fact]
    public void ReleasingTheRealmDropsItsGuards()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        JsObject o = engine.Evaluate("globalThis.o = { a: 1 }", "page.js", Ct).AsObject!;
        frame.GuardObject(o, _ => throw frame.NewException("TypeError", "no"));
        Assert.Throws<JsException>(() => engine.Evaluate("o.a = 2", "page.js", Ct));

        engine.ReleaseRealm(frame);

        Assert.Equal("3", Run(engine, "o.a = 3; o.a"));
    }

    [Fact]
    public void AGuardDoesNotKeepItsObjectAlive()
    {
        var engine = new ScriptEngine();
        WeakReference weak = GuardAndForget(engine);
        engine.Evaluate("o = undefined", "page.js", Ct);

        for (int i = 0; i < 10 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weak.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference GuardAndForget(ScriptEngine engine)
    {
        // Made inside a function, so no script value of an entry call keeps it.
        engine.Evaluate("var o; (() => { o = { a: 1 } })()", "page.js", Ct);
        JsRealm realm = engine.MainRealm;
        JsObject o = realm.Get(realm.Global, "o").AsObject!;
        realm.GuardObject(o, m => GC.KeepAlive(o));
        return new WeakReference(o);
    }
}
