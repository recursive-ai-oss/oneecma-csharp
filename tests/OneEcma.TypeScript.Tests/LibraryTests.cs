using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// The built-in declarations against the engine's real globals, in both directions: a member the engine has and the declarations
/// miss is a false error for a user, and one declared and not there hides a real one.
/// </summary>
public sealed class LibraryTests
{
    private sealed class LanguageOnly : TypeScriptExtension
    {
        public override HostApiSet HostApis => HostApiSet.None;
    }

    private sealed class WithWeb : TypeScriptExtension
    {
        public override HostApiSet HostApis => HostApiSet.All;
    }

    /// <summary>A built-in object: how TypeScript names its value and the type of its instances, and how to reach both in the engine.</summary>
    private sealed record Surface(string Value, string? Instance, string? InstanceExpression);

    private static List<Surface> Surfaces()
    {
        var list = new List<Surface>();
        void Add(string value, string? instance = null) => list.Add(new(value, instance, instance is null ? null : value + ".prototype"));

        Add("Object", "Object");
        Add("Function", "Function");
        Add("Boolean", "Boolean");
        Add("Symbol", "Symbol");
        foreach (var error in (string[])["Error", "TypeError", "RangeError", "ReferenceError", "SyntaxError", "EvalError", "URIError", "AggregateError", "SuppressedError"])
        {
            Add(error, error);
        }

        Add("Number", "Number");
        Add("BigInt", "BigInt");
        Add("Math");
        Add("Date", "Date");
        Add("String", "String");
        Add("RegExp", "RegExp");
        Add("Array", "any[]");
        Add("Iterator", "IteratorObject<any>");
        Add("Map", "Map<any, any>");
        Add("Set", "Set<any>");
        Add("WeakMap", "WeakMap<object, any>");
        Add("WeakSet", "WeakSet<object>");
        Add("WeakRef", "WeakRef<object>");
        Add("FinalizationRegistry", "FinalizationRegistry<any>");
        Add("Promise", "Promise<any>");
        Add("DisposableStack", "DisposableStack");
        Add("AsyncDisposableStack", "AsyncDisposableStack");
        Add("JSON");
        Add("Reflect");
        Add("Proxy");
        Add("ArrayBuffer", "ArrayBuffer");
        Add("SharedArrayBuffer", "SharedArrayBuffer");
        foreach (var array in (string[])["Int8", "Uint8", "Uint8Clamped", "Int16", "Uint16", "Int32", "Uint32", "Float16", "Float32", "Float64", "BigInt64", "BigUint64"])
        {
            Add(array + "Array", array + "Array");
        }

        Add("DataView", "DataView");
        Add("Atomics");
        Add("Intl");
        foreach (var service in (string[])["Locale", "Collator", "NumberFormat", "PluralRules", "ListFormat", "RelativeTimeFormat", "DisplayNames", "DateTimeFormat", "DurationFormat", "Segmenter"])
        {
            Add("Intl." + service, "Intl." + service);
        }

        Add("Temporal");
        Add("Temporal.Now");
        foreach (var type in (string[])["Duration", "Instant", "PlainTime", "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay", "ZonedDateTime"])
        {
            Add("Temporal." + type, "Temporal." + type);
        }

        return list;
    }

    // what every object, function or legacy script has and TypeScript does not declare
    private static readonly HashSet<string> Undeclared =
    [
        "__proto__", "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__", "caller", "arguments",
    ];

    // values of instances, or members of the shared prototypes that only some of the objects under an interface have
    private static readonly HashSet<string> NotOnPrototype =
    [
        "Error.stack", "Error.cause", "AggregateError.errors", "SuppressedError.error", "SuppressedError.suppressed", "RegExp.lastIndex",
        "Function.prototype", "Function.name", "Function.length", "Array.length", "String.length", "Iterator.return", "Iterator.throw", "Iterator.next",
    ];

    private static string Member(string owner, string name) =>
        name.StartsWith("@@", StringComparison.Ordinal) ? $"{owner}[Symbol.{name[2..]}]" : name.Contains('$', StringComparison.Ordinal) && name.Length == 2 && !char.IsAsciiDigit(name[1]) && name != "$_" ? $"{owner}[\"{name}\"]" : $"{owner}.{name}";

    private static List<string> EngineKeys(ScriptEngine engine, string expression) =>
        [.. engine.Evaluate($$"""
            (function (o) {
              const names = [];
              for (; o && o !== Object.prototype && o !== Function.prototype; o = Object.getPrototypeOf(o))
                for (const k of Reflect.ownKeys(o)) names.push(typeof k === "symbol" ? "@@" + k.description.slice(7) : k);
              return names.join("\n");
            })({{(expression is "Object.prototype" or "Function.prototype" ? "{ __proto__: null, ...Object.getOwnPropertyDescriptors(" + expression + ") }" : expression)}})
            """, cancellationToken: TestContext.Current.CancellationToken).ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct()];

    [Fact]
    public void Every_global_and_member_of_the_engine_is_declared()
    {
        var engine = new ScriptEngine();
        var universe = new TypeUniverse(new LanguageOnly());
        var lines = new List<string>();
        var globals = engine.Evaluate("Object.getOwnPropertyNames(globalThis).join()", cancellationToken: TestContext.Current.CancellationToken).ToString().Split(',');
        lines.AddRange(globals.Select(g => g + ";"));
        int instance = 0;
        foreach (var surface in Surfaces())
        {
            lines.AddRange(EngineKeys(engine, surface.Value)
                .Where(k => !Undeclared.Contains(k) && !(k is "length" or "name" && surface.Instance is not null) && k is not ("@@toStringTag" or "@@unscopables") && !(surface.Value == "Intl.Locale" && k == "supportedLocalesOf"))
                .Select(k => Member(surface.Value, k) + ";"));
            if (surface.Instance is { } type)
            {
                string variable = "instance" + instance++;
                lines.Add($"declare const {variable}: {type};");
                lines.AddRange(EngineKeys(engine, surface.InstanceExpression!)
                    .Where(k => !Undeclared.Contains(k))
                    .Select(k => Member(variable, k) + "; // " + type));
            }
        }

        var cell = new ReplEnvironment(universe).CheckCell(string.Join("\n", lines), cancellationToken: TestContext.Current.CancellationToken);
        var missing = cell.Diagnostics.Select(d => $"{lines[d.Line - 1]}  ({d.Code} {d.Message})").ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void Nothing_is_declared_that_the_engine_lacks()
    {
        var engine = new ScriptEngine();
        var universe = new TypeUniverse(new LanguageOnly());
        var extra = new List<string>();
        var globals = engine.Evaluate("Object.getOwnPropertyNames(globalThis).join()", cancellationToken: TestContext.Current.CancellationToken).ToString().Split(',').ToHashSet();
        extra.AddRange(universe.BuiltInValueNames.Where(n => !globals.Contains(n)));

        foreach (var surface in Surfaces())
        {
            Compare(surface.Value, $"declare const x: typeof {surface.Value};", surface.Value);
            if (surface.Instance is { } type && type is not ("Object" or "Function"))
            {
                Compare(type, $"declare const x: {type};", surface.InstanceExpression!);
            }
        }

        Assert.True(extra.Count == 0, string.Join("\n", extra));

        void Compare(string name, string declaration, string expression)
        {
            var cell = new ReplEnvironment(universe).CheckCell(declaration, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(cell.Success, string.Join("\n", cell.Diagnostics) + "\n" + declaration);
            var has = EngineKeys(engine, expression);
            using (universe.EnterScope())
            {
                TypeSymbol declared = cell.Declarations[0].Type;
                var members = name == "any[]" ? universe.GlobalType("Array")!.Members : declared.Members;
                string owner = name.Split('<')[0].Replace("any[]", "Array", StringComparison.Ordinal);
                if (owner == "IteratorObject")
                {
                    owner = "Iterator";
                }

                foreach (var key in members.Keys)
                {
                    if (!has.Contains(key) && !NotOnPrototype.Contains(owner + "." + key) && !(owner.EndsWith("Error", StringComparison.Ordinal) && key is "stack" or "cause") && key is not ("prototype" or "@@unscopables" or "@@toStringTag")
                        && !(key == "constructor" || (owner.EndsWith("Array", StringComparison.Ordinal) && key is "BYTES_PER_ELEMENT")))
                    {
                        extra.Add($"{owner}.{key}");
                    }
                }
            }
        }
    }

    private sealed class Augmenting : TypeScriptExtension
    {
        public override string GlobalDeclarations => "interface Uint8Array { checksum(): number; } interface Date { quarter(): number; }";
    }

    [Fact]
    public void A_host_adds_members_to_built_in_types()
    {
        var cell = new ReplEnvironment(new TypeUniverse(new Augmenting())).CheckCell(
            "new Uint8Array(2).checksum() + new Date().quarter() + new Uint8Array(2).length", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
    }

    [Fact]
    public void Host_apis_are_declared_only_when_the_host_names_them()
    {
        const string source = "new URL('https://a.example/?q=1').searchParams.get('q'); fetch('x').then(r => r.json()); new TextEncoder().encode('a').length;";
        var errors = new ReplEnvironment(C.Universe).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken).Diagnostics;
        Assert.Contains(errors, e => e.Message.Contains("'URL'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("'fetch'", StringComparison.Ordinal));

        var web = new ReplEnvironment(new TypeUniverse(new WithWeb())).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(web.Success, string.Join("\n", web.Diagnostics));

        var none = new ReplEnvironment(new TypeUniverse(new LanguageOnly())).CheckCell("console.log(1); setTimeout(() => {});", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, none.Diagnostics.Count);
    }

    [Fact]
    public void Web_apis_type_check_as_server_code_uses_them()
    {
        var universe = new TypeUniverse(new WithWeb());
        var cell = new ReplEnvironment(universe).CheckCell("""
            async function handle(request: Request): Promise<Response> {
              const url = new URL(request.url);
              const body = await request.json();
              const headers = new Headers({ "content-type": "application/json" });
              headers.set("x-id", crypto.randomUUID());
              for (const [key, value] of url.searchParams) console.log(key.toUpperCase(), value);
              const stream = new ReadableStream<string>({ start(controller) { controller.enqueue("a"); controller.close(); } });
              for await (const chunk of stream) console.log(chunk.length);
              const signal = AbortSignal.timeout(10);
              const form = new FormData(); form.append("f", new Blob(["x"], { type: "text/plain" }), "a.txt");
              await fetch(url, { method: "POST", body: form, signal });
              const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(body));
              return new Response(JSON.stringify([...new Uint8Array(digest)]), { status: 200, headers });
            }
            class Bus extends EventTarget { send(): void { this.dispatchEvent(new CustomEvent<number>("n", { detail: 1 })); } }
            const timer: ReturnType<typeof setTimeout> = setTimeout(() => new AbortController().abort(), 1);
            """, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
    }

    [Fact]
    public void Built_in_iterators_fit_the_iteration_interfaces() => C.Clean("""
        const a: IterableIterator<number> = new Map([[1, 2]]).values();
        const b: Iterable<string> = new Set(["x"]).keys();
        const c: Iterator<number> = [1, 2][Symbol.iterator]();
        function* g(): IterableIterator<number> { yield 1; yield* [2, 3]; yield* new Set([4]).values(); }
        function* h(): Generator<number, void, unknown> { yield* g(); }
        async function* k(): AsyncIterableIterator<string> { yield "a"; }
        function* i(): Iterable<number> { yield 1; }
        const xs: number[] = Array.from(new Map([[1, 2]]).keys());
        const ys: number[] = [...g(), ...h()];
        const es: [string, number][] = Array.from(new Map([["a", 1]]).entries());
        const m = new Map(Object.entries({ a: 1 })); const n: number | undefined = m.get("a");
        const u = new Uint8Array([1]); const t: number[] = [...u]; const w: ArrayLike<number> = u;
        for await (const s of k()) s.toUpperCase();
        const all: number[] = await Promise.all(new Set([Promise.resolve(1)]));
        """);

    [Fact]
    public void Everyday_standard_library_code_type_checks()
    {
        C.Clean("""
            const d = new Date(); d.setHours(0, 0, 0, 0); d.setDate(d.getDate() + 1); const offset: number = d.getTimezoneOffset();
            const money = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" }).format(3);
            const when: Intl.DateTimeFormatOptions = { month: "long", day: "numeric" };
            const text: string = d.toLocaleDateString("en-GB", when);
            const day = Temporal.PlainDate.from("2026-01-31").add({ months: 1 }); const n: number = day.daysInMonth;
            const shared = new Int32Array(new SharedArrayBuffer(16)); Atomics.add(shared, 0, 1);
            const keys: (string | symbol)[] = Reflect.ownKeys({ a: 1 });
            const settled = await Promise.allSettled([1, "a"]);
            for (const r of settled) if (r.status === "rejected") console.log(r.reason); else console.log(r.value);
            const nested: number[] = [[1], [2]].flat();
            const evens: number[] = new Map([[1, 2]]).values().map(v => v * 2).filter(v => v > 0).toArray();
            const union = new Set([1]).union(new Set(["a"]));
            const grouped = Object.groupBy([1, 2, 3], v => v % 2 ? "odd" : "even");
            const big: bigint = BigInt.asUintN(8, 257n);
            type Loud = Uppercase<"a" | "b">; const loud: Loud = "A";
            class Bag { #items: number[] = []; [Symbol.iterator](): Iterator<number> { return this.#items.values(); } }
            for (const item of new Bag()) item.toFixed(1);
            const iso = `${day.toString()} ${money} ${text} ${offset} ${n} ${union.size} ${nested.length} ${evens.length} ${keys.length} ${grouped.odd?.length} ${big} ${loud}`;
            """);
        C.Fails("const day = Temporal.PlainDate.from('2026-01-01');\nconst s: string = day.year;", "TS2322", 2);
        C.Fails("const f = new Intl.NumberFormat('en-US');\nf.nothing(1);", "TS2339", 2);
        C.Fails("type Loud = Uppercase<\"a\">;\nconst l: Loud = \"a\";", "TS2322", 2);
    }
}
