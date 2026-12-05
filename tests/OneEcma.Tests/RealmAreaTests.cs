using System.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A realm creates its built-ins area by area, when a script reaches them. Whatever order that happens in, the realm must end up
/// as the one that was built all at once: the same objects, keys in the same order, the same attributes and links.
/// </summary>
public class RealmAreaTests
{
    private static Realm NewRealm(bool test262Host = false)
    {
        var agent = new Agent(new DefaultHost(), new EngineLimits()) { InstallTest262Host = test262Host };
        Agent? old = Agent.Enter(agent);
        try
        {
            Realm r = Realm.Create(agent);
            agent.Realm = r;
            return r;
        }
        finally
        {
            Agent.Leave(old);
        }
    }

    /// <summary>Creates every area in the original order, with nothing created on demand: the reference realm.</summary>
    private static Realm Sequential(bool test262Host)
    {
        Realm r = NewRealm(test262Host);
        r.SuppressAreas();
        Agent? old = Agent.Enter(r.Agent);
        try
        {
            for (int i = 0; i <= (int)Area.Intl; i++)
            {
                Builtins.FillArea(r, (Area)i);
            }
        }
        finally
        {
            Agent.Leave(old);
        }

        return r;
    }

    private static string KeyText(PropertyKey k) => k.Ref is string s ? s : "@" + ((JsSymbol)k.Ref).Description;

    /// <summary>Describes everything reachable from the global object: paths, key order, attributes, links. Does not run any getter.</summary>
    internal static string Dump(Realm r)
    {
        Agent? old = Agent.Enter(r.Agent);
        try
        {
            var names = new Dictionary<JsObject, string>(ReferenceEqualityComparer.Instance);
            var queue = new Queue<JsObject>();
            var sb = new StringBuilder();
            void Visit(JsObject o, string path)
            {
                if (names.TryAdd(o, path))
                {
                    queue.Enqueue(o);
                }
            }

            string Describe(JsValue v)
            {
                if (v.Ref is JsObject o)
                {
                    return "->" + names.GetValueOrDefault(o, "?");
                }

                if (v.IsString)
                {
                    return "\"" + v.AsString + "\"";
                }

                if (v.IsNumber)
                {
                    return Ops.NumberToStr(v.AsNumber);
                }

                if (v.Ref is JsSymbol sy)
                {
                    return "sym:" + sy.Description;
                }

                return v.IsUndefined ? "undefined" : v.IsNull ? "null" : v.IsBoolean ? Ops.ToBoolean(v).ToString() : "other";
            }

            Visit(r.Global, "global");
            Visit(r.ObjectPrototype, "%Object.prototype%");
            Visit(r.FunctionPrototype, "%Function.prototype%");
            while (queue.Count > 0)
            {
                JsObject o = queue.Dequeue();
                string path = names[o];
                var keys = new List<PropertyKey>();
                o.OwnKeys(keys);
                Assert.True(keys.Count == keys.Distinct().Count(), path + " repeats " + string.Join(",", keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => KeyText(g.Key))));

                // First pass names the children so a self-reference prints the path the object was first found at.
                var descs = new List<(PropertyKey Key, PropertyDescriptor Desc)>();
                foreach (PropertyKey k in keys)
                {
                    o.GetOwnProperty(k, out PropertyDescriptor d);
                    descs.Add((k, d));
                    string child = path + "." + KeyText(k);
                    if (d.IsAccessor)
                    {
                        if (d.Get.Ref is JsObject g)
                        {
                            Visit(g, child + "<get>");
                        }

                        if (d.Set.Ref is JsObject s)
                        {
                            Visit(s, child + "<set>");
                        }
                    }
                    else if (d.Value.Ref is JsObject v)
                    {
                        Visit(v, child);
                    }
                }

                if (o.Shape.Proto is { } p)
                {
                    Visit(p, path + ".<proto>");
                }

                sb.Append(path).Append(' ').Append(o.GetType().Name).Append(" class=").Append(o.ClassName)
                    .Append(" ext=").Append(o.Extensible).Append(" proto=").Append(o.Shape.Proto is { } pp ? names[pp] : "null").Append('\n');
                foreach ((PropertyKey key, PropertyDescriptor d) in descs)
                {
                    sb.Append("  ").Append(KeyText(key)).Append(' ')
                        .Append(d.Writable ? 'w' : '-').Append(d.Enumerable ? 'e' : '-').Append(d.Configurable ? 'c' : '-').Append(' ');
                    if (d.IsAccessor)
                    {
                        sb.Append("get=").Append(Describe(d.Get)).Append(" set=").Append(Describe(d.Set));
                    }
                    else
                    {
                        sb.Append(Describe(d.Value));
                    }

                    sb.Append('\n');
                }
            }

            foreach (string n in r.Intrinsics.CreatedNames.Order(StringComparer.Ordinal))
            {
                sb.Append("intrinsic ").Append(n).Append(" = ").Append(names.GetValueOrDefault(r.Intrinsics[n], "unreachable")).Append('\n');
            }

            return sb.ToString();
        }
        finally
        {
            Agent.Leave(old);
        }
    }

    [Fact]
    public void AreaTablesMatchWhatEachAreaCreates()
    {
        Realm r = NewRealm(test262Host: true);
        r.SuppressAreas();
        var global = new List<(string, Area)>();
        var intrinsics = new List<(string, Area)>();
        var seenGlobal = new HashSet<string>();
        var seenIntrinsics = new HashSet<string>();
        Agent? old = Agent.Enter(r.Agent);
        try
        {
            for (int i = 0; i <= (int)Area.Intl; i++)
            {
                Builtins.FillArea(r, (Area)i);
                var keys = new List<PropertyKey>();
                r.Global.Shape.CollectKeys(keys);
                foreach (PropertyKey k in keys)
                {
                    if (k.Ref is string s && seenGlobal.Add(s))
                    {
                        global.Add((s, (Area)i));
                    }
                }

                foreach (string n in r.Intrinsics.CreatedNames.Order(StringComparer.Ordinal))
                {
                    if (seenIntrinsics.Add(n))
                    {
                        intrinsics.Add((n, (Area)i));
                    }
                }
            }
        }
        finally
        {
            Agent.Leave(old);
        }

        var sb = new StringBuilder();
        sb.Append("namespace RecursiveAI.OneEcma;\n\n// Generated by RealmAreaTests (set ONEECMA_WRITE_AREA_TABLES to a file path to rewrite it); do not edit by hand.\ninternal static partial class AreaTables\n{\n");
        sb.Append("    private static readonly (string Name, Area Area)[] GlobalList =\n    [\n");
        foreach ((string n, Area a) in global)
        {
            sb.Append("        (\"").Append(n).Append("\", Area.").Append(a).Append("),\n");
        }

        sb.Append("    ];\n\n    private static readonly (string Name, Area Area)[] IntrinsicList =\n    [\n");
        foreach ((string n, Area a) in intrinsics)
        {
            sb.Append("        (\"").Append(n).Append("\", Area.").Append(a).Append("),\n");
        }

        sb.Append("    ];\n}\n");
        string? outPath = Environment.GetEnvironmentVariable("ONEECMA_WRITE_AREA_TABLES");
        if (!string.IsNullOrEmpty(outPath))
        {
            File.WriteAllText(outPath, sb.ToString());
        }

        Assert.Equal(global.Select(x => x.Item1 + ":" + x.Item2), AreaTables.GlobalOrder.Select(x => x.Name + ":" + x.Area));
        Assert.Equal(intrinsics.OrderBy(x => x.Item1, StringComparer.Ordinal).Select(x => x.Item1 + ":" + x.Item2), AreaTables.IntrinsicAreas.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + ":" + x.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AnyCreationOrderGivesTheSameRealm(int seed)
    {
        string expected = Dump(Sequential(test262Host: true));
        Realm r = NewRealm(test262Host: true);
        int count = (int)Area.Intl + 1;
        var order = Enumerable.Range(0, count).ToList();
        if (seed == 0)
        {
            order.Reverse();
        }
        else
        {
            var rnd = new Random(seed);
            order = [.. order.OrderBy(_ => rnd.Next())];
        }

        // Create a few areas in this order, then let the walk create the rest through the lookups it makes.
        foreach (int i in order.Take(count / 2))
        {
            r.EnsureArea((Area)i);
        }

        Assert.Equal(expected, Dump(r));
    }

    [Fact]
    public void LazyRealmEqualsDumpFile()
    {
        // Set to a dump written by the engine before areas existed to check the lazy realm against the one that was built all at once.
        string? path = Environment.GetEnvironmentVariable("ONEECMA_EAGER_REALM_DUMP");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        Assert.Equal(File.ReadAllText(path), Dump(NewRealm(test262Host: true)).Replace("global GlobalObject ", "global JsObject "));
    }

    [Fact]
    public void ShellKeyListsAreWhatTheAreasCreate()
    {
        Realm r = Sequential(test262Host: true);
        foreach ((JsObject o, Area area) in new[] { (r.ObjectPrototype, Area.Object), (r.FunctionPrototype, Area.Function) })
        {
            var keys = new List<PropertyKey>();
            o.OwnKeys(keys);
            Assert.All(keys, k => Assert.True(ShellContents.Defines(area, k), area + " " + KeyText(k)));
        }
    }

    [Fact]
    public void HostDefinedGlobalCreatesBuiltInsByArea()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CreateGlobal = r => r.NewObject() });
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1;", cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Equal(0, CreatedAreaCount(engine));
        string text = engine.ToDisplayString(engine.Evaluate("Math.abs(-2) + [1, 2].map(x => x * 2).join() + typeof Map + Object.getOwnPropertyNames(globalThis).includes('Reflect');", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("22,4functiontrue", text);
    }

    [Fact]
    public void PlainSumNeedsNoBuiltIns()
    {
        var engine = new ScriptEngine();
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1;", cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Equal(0, CreatedAreaCount(engine));
    }

    private static int CreatedAreaCount(ScriptEngine engine)
    {
        Realm r = engine.RealmForTests;
        int n = 0;
        for (int i = 0; i <= (int)Area.Intl; i++)
        {
            if (r.AreaStarted((Area)i))
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>Runs a script on an engine whose built-ins are created on demand and on one that has them all from the start.</summary>
    private static (string Lazy, string Eager) Both(string script)
    {
        string Run(bool force)
        {
            var engine = new ScriptEngine();
            if (force)
            {
                Agent? old = Agent.Enter(engine.RealmForTests.Agent);
                try
                {
                    engine.RealmForTests.EnsureAllAreas();
                }
                finally
                {
                    Agent.Leave(old);
                }
            }

            try
            {
                return engine.ToDisplayString(engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken));
            }
            catch (JsException e)
            {
                return "threw: " + e.Report?.Headline;
            }
        }

        return (Run(false), Run(true));
    }

    [Theory]
    [InlineData("delete globalThis.Array; globalThis.Array = 1; var mine = 2; Object.getOwnPropertyNames(globalThis).join()")]
    [InlineData("var first = 1; function second() {} ; globalThis.third = 3; Object.keys(globalThis).join() + '|' + Object.getOwnPropertyNames(globalThis).join()")]
    [InlineData("Object.defineProperty(globalThis, 'Map', { value: 5, enumerable: true }); Object.getOwnPropertyNames(globalThis).slice(-3).join() + Object.keys(globalThis)")]
    [InlineData("delete Math.abs; Math.abs === undefined && Object.getOwnPropertyNames(Math).includes('abs') === false")]
    [InlineData("Object.getOwnPropertyDescriptor(globalThis, 'Array').writable + ',' + Object.getOwnPropertyDescriptor(globalThis, 'NaN').configurable + ',' + typeof Intl + ',' + typeof Atomics")]
    [InlineData("const log = []; const p = new Proxy(globalThis, { get(t, k, r) { log.push(String(k)); return Reflect.get(t, k, r); }, has(t, k) { log.push('has ' + String(k)); return Reflect.has(t, k); } }); p.Math.abs(-1); 'parseInt' in p; log.join()")]
    [InlineData("Object.getPrototypeOf(function () {}) === Function.prototype && Function.prototype.constructor === Function && Object.getPrototypeOf(Function.prototype) === Object.prototype && Object.prototype.constructor === Object")]
    [InlineData("[].map === Array.prototype.map && ''.trim === String.prototype.trim && Object.getPrototypeOf(Object.getPrototypeOf([][Symbol.iterator]())) === Iterator.prototype")]
    [InlineData("Array.prototype.map.name + Array.prototype.map.length + Object.getOwnPropertyNames(Array.prototype.map) + Object.getOwnPropertyNames(Object.prototype)")]
    [InlineData("(1234.5).toLocaleString('de') + (12345678901234567890n).toLocaleString('en') + 'b'.localeCompare('a') + new Date(0).toLocaleDateString('en', { timeZone: 'UTC' })")]
    [InlineData("'a-b'.split('-').length + 'abc'.replace(/b/, 'x') + 'aXb'.match(/x/i).index + [...'ab'.matchAll(/./g)].length")]
    [InlineData("try { null.x } catch (e) { e instanceof TypeError && Object.getPrototypeOf(e) === TypeError.prototype && e.constructor === TypeError }")]
    [InlineData("Object.getOwnPropertyNames(globalThis).filter(n => typeof globalThis[n] === 'function').join()")]
    [InlineData("Reflect.ownKeys(globalThis).length + ',' + Reflect.ownKeys(Object.prototype).length + ',' + Reflect.ownKeys(Function.prototype).map(String).join()")]
    [InlineData("Object.freeze(Object.prototype); Object.isFrozen(Object.prototype) && Object.isFrozen(Function.prototype) === false")]
    [InlineData("Object.setPrototypeOf(Function.prototype, { extra: 1 }); (function () {}).extra + ',' + Object.getOwnPropertyNames(Function.prototype)")]
    [InlineData("for (var k in globalThis) {} ; var seen = []; for (var k in globalThis) seen.push(k); seen.join()")]
    [InlineData("const s = new DisposableStack(); let n = 0; s.defer(() => n++); s.dispose(); new SuppressedError(1, 2, 'm').suppressed + ',' + n + ',' + typeof Symbol.dispose + ',' + typeof Iterator.prototype[Symbol.dispose] + ',' + typeof Atomics.pause")]
    [InlineData("Reflect.ownKeys(Iterator.prototype).map(String).join() + Reflect.ownKeys(Object.getPrototypeOf(Object.getPrototypeOf(async function* () {}.prototype))).map(String).join()")]
    [InlineData("Object.getOwnPropertyNames(globalThis).filter(n => /Dispos|Suppress/.test(n)).join() + Object.getPrototypeOf(SuppressedError) .name")]
    [InlineData("typeof Temporal + ',' + Object.getOwnPropertyNames(Temporal).join() + ',' + Temporal.PlainDate.from('2024-02-29').add({ months: 12 }) + ',' + typeof new Date(0).toTemporalInstant")]
    [InlineData("Reflect.ownKeys(Date.prototype).map(String).join() + Reflect.ownKeys(Temporal.Duration.prototype).map(String).join()")]
    [InlineData("new Intl.DateTimeFormat('en', { timeZone: 'UTC' }).format(Temporal.PlainDate.from('2024-05-06')) + Object.getOwnPropertyNames(globalThis).slice(-4)")]
    public void LazyAndEagerRealmsBehaveTheSame(string script)
    {
        (string lazy, string eager) = Both(script);
        Assert.Equal(eager, lazy);
    }

    [Fact]
    public void ACrossRealmCallUsesThatRealmsBuiltIns()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { InstallTest262Host = true });
        string r = engine.ToDisplayString(engine.Evaluate("""
            const other = $262.createRealm().global;
            const OtherArray = other.Array;
            [OtherArray === Array, OtherArray.prototype === Array.prototype, OtherArray.prototype.map.call([1, 2], x => x * 2).join(),
             Object.getPrototypeOf(other.eval('[]')) === OtherArray.prototype, Object.getPrototypeOf(new OtherArray()) === Array.prototype,
             other.Object.getOwnPropertyNames(other).length === Object.getOwnPropertyNames(globalThis).length].join()
            """, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("false,false,2,4,true,false,true", r);
    }

    [Fact]
    public void ARecordedRunReplaysWithTheSameResultWhateverItTouched()
    {
        var engine = new ScriptEngine();
        JsValue v = engine.Evaluate("Math.max(1, 2) + [1, 2, 3].map(x => x * 2).length + JSON.stringify({ a: 1 }).length", cancellationToken: TestContext.Current.CancellationToken);
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(replay.Divergence);
        Assert.Equal(engine.ToDisplayString(v), replay.Engine.ToDisplayString(replay.Value));
    }

    [Fact]
    public void ReadingAGlobalCreatesOnlyItsOwnArea()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("Math.abs(-1)", cancellationToken: TestContext.Current.CancellationToken);
        Realm r = engine.RealmForTests;
        Assert.True(r.AreaStarted(Area.MathJson));
        Assert.False(r.AreaStarted(Area.Intl));
        Assert.False(r.AreaStarted(Area.Date));
        Assert.False(r.AreaStarted(Area.RegExp));
        Assert.False(r.AreaStarted(Area.BinaryData));
    }
}
