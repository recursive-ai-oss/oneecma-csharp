namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class EvolvingVariableTests
{
    [Theory]
    [InlineData("function f(c: boolean) { let x; if (c) x = 1; else x = 'a'; return x; }", "f", "(c: boolean) => string | number")]
    [InlineData("function f() { let x = null; x = 'a'; return x; }", "f", "() => string")]
    [InlineData("function f() { var x; x = 1; return x.toFixed(); }", "f", "() => string")]
    [InlineData("const a = []; a.push(1); a[1] = 2; const b = a;", "b", "number[]")]
    [InlineData("function f(xs: string[]) { const out = []; for (const x of xs) out.push(x.length); return out; }", "f", "(xs: string[]) => number[]")]
    [InlineData("function f(xs: string[]) { let last; for (const x of xs) { if (x) { last = x; continue; } } return last; }", "f", "(xs: string[]) => string | undefined")]
    [InlineData("function f() { const a = []; let i = 0; while (i < 3) { a[i] = i; i++; } return a.length; }", "f", "() => number")]
    public void Types_follow_assignments(string src, string name, string expected)
    {
        var type = C.TypeOf(src, name);
        Assert.Equal(expected.Split(" | ").Order(), type.Split(" | ").Order());
    }

    [Theory]
    [InlineData("let t; function start() { clearTimeout(t); t = setTimeout(() => {}, 1); }")]
    [InlineData("let x; x = 1; [1].map(() => x);")]
    [InlineData("function f() { let found; [1, 2].forEach(n => { found = n; }); if (found) { return found + 1; } return 0; }")]
    [InlineData("const out = []; [1].forEach(n => out.push(n));")]
    [InlineData("function f(xs: string[]) { const out = []; for (const x of xs) { if (x && out.length > 0) { out.pop(); } else { out.push(x); } } return out.join('/'); }")]
    public void Ordinary_programs_are_accepted(string src)
    {
        var errors = C.Errors(src).Where(e => e.Code is not ("TS7005" or "TS7034" or "TS2304")).ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void An_assigned_value_is_checked_where_it_is_used() =>
        C.Fails("let x;\nx = 'a';\nconst n: number = x;", "TS2322", 3);

    [Fact]
    public void A_function_cannot_see_a_variable_that_is_still_changing() =>
        C.Fails("let x;\nfunction f() { return x; }\nx = 1;", "TS7005", 2);

    [Fact]
    public void An_array_nothing_is_added_to_has_no_element_type() =>
        C.Fails("function f() {\n  const a = [];\n  return a;\n}", "TS7005", 3);
}

public class FlowAndContextTests
{
    [Theory]
    [InlineData("function invariant(c: unknown): asserts c {}\nfunction f(s: number[] | null) { invariant(s != null); return s.length; }")]
    [InlineData("function f(s: 'a' | 'b'): number { switch (s) { case 'a': return 1; case 'b': return 2; } }")]
    [InlineData("type Id = number & { brand: 'id' }; declare const a: Id; declare const b: Id; const n: number = a - b; const c = a < b;")]
    [InlineData("function f<T extends number>(a: T, b: T) { return a * b + 1; }")]
    [InlineData("declare const d: Date; const n: number = +d; const later = d < d; const m = -'1';")]
    [InlineData("function f(): { a: number } { let extra = null; extra = { b: 1 }; return { a: 1, ...extra }; }")]
    [InlineData("class C { private v = 1; get p() { return this.v; } set p(x) { this.v = x.valueOf(); } }")]
    [InlineData("const o = { get p() { return 'a'; }, set p(x) { x.toUpperCase(); } };")]
    [InlineData("interface G { (c: number): string; (c: number, key: string): number }\nconst g: G = (c, key?) => c.toFixed() as any;")]
    [InlineData("declare function h(f: (n: number) => void): void; h((...args) => args[0].toFixed());")]
    [InlineData("declare function tag(s: TemplateStringsArray, f: (x: { a: string }) => string): void; tag`${x => x.a}`;")]
    [InlineData("declare const s: symbol; const d = (v: any) => v; class C { @((t: any, c: any) => {}) m() {} }")]
    public void Accepted(string src) => C.Clean(src);

    [Theory]
    [InlineData("declare const s: symbol; const n = -s;", "TS2469")]
    [InlineData("const n = +1n;", "TS2736")]
    [InlineData("function f([a]) {}", "TS7031")]
    [InlineData("declare const o: { a: number }; declare const p: { a: string }; const b = o < p;", "TS2365")]
    public void Rejected(string src, string code) => C.Fails(src, code, 1);
}

public class NarrowingThroughNamesTests
{
    private const string Shape = "type S = { kind: 'c'; r: number } | { kind: 's'; side: number };\n";

    [Theory]
    [InlineData(Shape + "function f(s: S) { const { kind } = s; if (kind === 'c') return s.r; return s.side; }")]
    [InlineData(Shape + "function f(s: S) { const isC = s.kind === 'c'; if (isC) return s.r; return s.side; }")]
    [InlineData("function f(x: string | number) { const isText = typeof x === 'string'; return isText ? x.length : x.toFixed(); }")]
    [InlineData("type R = { ok: true; v: string } | { ok: false; e: Error };\nfunction f(r: R) { const { ok } = r; if (!ok) return r.e.message; return r.v; }")]
    [InlineData("function f(x: string | undefined) { switch (true) { case x !== undefined: return x.length; default: return 0; } }")]
    [InlineData("function f(a: { b?: { c: string } }) { if (a?.b?.c !== undefined) { return a.b.c; } if (a.b?.c === 'x') { return a.b.c; } return ''; }")]
    [InlineData("function f(e: unknown) { if (e && typeof e === 'object' && 'm' in e && typeof e.m === 'string') { return e.m.length; } return 0; }")]
    public void Accepted(string src) => C.Clean(src);

    [Fact]
    public void A_reassigned_subject_does_not_narrow_through_an_earlier_test() =>
        C.Fails("declare function g(): string | number;\nfunction f(x: string | number) {\n  x = g();\n  const isText = typeof x === 'string';\n  if (isText) { return x.length; }\n  return 0;\n}", "TS2339", 5);
}

public class ComputedNameAndSuperTests
{
    [Theory]
    [InlineData("const k = 'name'; class C { [k] = 'a'; ['x' + 1]() {} [Symbol.iterator]() { return 1; } } const n: string = new C().name;")]
    [InlineData("const sym = Symbol(); const o = { [sym]: 1, get [`q`]() { return 1; } }; const n: number = o[sym] + o.q;")]
    [InlineData("declare const s: string; const o = { [s]() { return 1; }, [s + 'a']: 2 }; const { [s]: v } = o;")]
    [InlineData("enum E { A = 'a' } interface I { [E.A]: number } declare const i: I; const n: number = i.a;")]
    [InlineData("declare const o: Record<string, string | undefined>; function f(k: string) { if (o[k]) { return o[k].toUpperCase(); } return ''; }")]
    [InlineData("class B { static s() { return 1; } m() { return 2; } } class D extends B { static t = super.s(); static u = super['s'](); static { super.s(); } n() { return super['m']() + super.m(); } static v() { return super.s(); } }")]
    public void Accepted(string src) => C.Clean(src);

    [Fact]
    public void A_computed_name_that_cannot_be_a_key_is_rejected() => C.Fails("class C { [{}]() {} }", "TS2464", 1);
}

public class SelfReferenceTests
{
    [Theory]
    [InlineData("const task = new Promise<number>((resolve) => { setTimeout(() => { if (task) resolve(1); }, 1); });")]
    [InlineData("const o = { m() { const x = this.m(); return 1; } };")]
    [InlineData("const table = { a: 1, f(): void { const n: number = table.a; } };")]
    [InlineData("function f() { return arguments.length; }")]
    [InlineData("declare const tag: any; tag`x${(v: number) => v}`;")]
    public void Accepted(string src) => C.Clean(src);

    [Fact]
    public void A_returned_self_reference_is_still_circular() => C.Fails("function f() { return f(); }", "TS7023", 1);

    [Fact]
    public void A_variable_read_in_its_own_initializer_is_still_circular() => C.Fails("function g() { const x: number = 1; const y = y + x; }", "TS7022", 1);
}

public class CommentDirectiveTests
{
    [Theory]
    [InlineData("// @ts-ignore\nconst n: number = 'a';")]
    [InlineData("/* @ts-ignore: why */\n// more\n\nconst n: number = 'a';")]
    [InlineData("// @ts-expect-error because\nconst n: number = 'a';")]
    [InlineData("// @ts-nocheck\nconst n: number = 'a';\nconst m: string = 1;")]
    public void Silenced(string src) => C.Clean(src);

    [Fact]
    public void Only_the_next_line_is_silenced() => C.Fails("// @ts-ignore\nconst a = 1;\nconst n: number = 'a';", "TS2322", 3);

    [Fact]
    public void A_directive_in_a_string_does_nothing() => C.Fails("const s = '@ts-ignore';\nconst n: number = 'a';", "TS2322", 2);
}

public class GlobalThisTests
{
    [Theory]
    [InlineData("var count = 1; const n: number = globalThis.count; const m: number = globalThis.Math.max(1, 2);")]
    [InlineData("function f() { return 'a'; } const s: string = globalThis.globalThis.f();")]
    [InlineData("const m: typeof globalThis.Math = Math;")]
    public void Accepted(string src) => C.Clean(src);

    [Fact]
    public void A_const_is_not_a_property() => C.Fails("const hidden = 1; globalThis.hidden;", "TS2339", 1);
}

public class InferenceHostileInputTests
{
    [Fact]
    public void Conditions_made_of_conditions_do_not_multiply()
    {
        var src = "function f(x: string | number) {\nconst c0 = typeof x === 'string';\n";
        for (int i = 1; i <= 8; i++)
        {
            src += $"const c{i} = {string.Join(" && ", Enumerable.Repeat($"c{i - 1}", 40))};\n";
        }

        C.Clean(src + "if (c8) { x; } }");
    }

    [Fact]
    public void Deeply_nested_pushes_finish() =>
        C.Clean("const a = [];\n" + string.Concat(Enumerable.Repeat("a.push(", 40)) + "1" + new string(')', 40) + ";");
}
