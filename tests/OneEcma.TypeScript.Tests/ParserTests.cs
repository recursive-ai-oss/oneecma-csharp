using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class ParserTests
{
    // Breadth: every snippet below is everyday TS/ES2022 that must parse with zero diagnostics.
    public static TheoryData<string> Snippets => new()
    {
        "class A extends B<string> implements C, D<number> { private x = 1; protected readonly y: string; public static z?: number; constructor(private a: string, public readonly b = 1) { super(); } get v(): number { return 1; } set v(n: number) {} static #p = 2; static { A.#p++; } async *g() {} abstract m(): void; declare d: string; override o(): void {} accessor acc = 1; [k: string]: any; }",
        "abstract class A<T extends object = {}> { abstract get x(): T; protected abstract run(): Promise<void>; }",
        "interface I<T> extends J, K<T> { a: string; b?: number; readonly c: T[]; m(x: number): void; new (x: number): I<T>; (y: string): void; [k: string]: any; get g(): number; set g(v: number); }",
        "type A = string | number | undefined; type B = A & { x: 1 }; type C = A[]; type D = [a: string, b?: number, ...r: boolean[]]; type E = readonly string[]; type F = typeof x; type G = keyof typeof y;",
        "type Fn = <T>(x: T) => T; type Ctor = new (a: number) => Foo; type Abs = abstract new () => Foo; type P = (x: unknown) => x is string; type As = (x: unknown) => asserts x is string;",
        "type Cond<T> = T extends string ? 'a' : T extends number ? 'b' : never; type M<T> = { [K in keyof T]?: T[K] }; type M2<T> = { readonly [K in keyof T]-?: T[K] }; type M3<T> = { -readonly [K in keyof T]+?: T[K] };",
        "type L = 'a' | \"b\" | 1 | -1 | 1n | true | false | null | undefined | void | never | unknown | any | object | symbol | bigint;",
        "function f<T extends keyof U, U = {}>(this: Foo, a: T, b?: U, ...c: number[]): asserts a is T {}",
        "function over(a: string): void; function over(a: number): void; function over(a: any) {}",
        "const a = async <T,>(x: T): Promise<T> => x; const b = async (x) => x; const c = async x => x; const d = <T extends object>(x: T) => x; const e = (x?: number, y = 2, ...z: number[]): void => {};",
        "const x = a as any as string; const y = b satisfies C; const z = c!; const w = <number>d; const q = e as const; const r = f!.g!.h; const s = (g as unknown)!;",
        "const o = { a, b: 1, [c]: 2, 'd': 3, 4: 5, ...e, f() {}, async g() {}, *h() {}, async *i() {}, get j() { return 1; }, set j(v) {}, k: function () {}, l: () => {}, m: class {} };",
        "const { a, b: { c = 1 }, ...rest } = obj; const [x, , y = 2, ...zs] = arr; function f({ a, b }: { a: number; b: string }, [c, d]: [number, number]) {}",
        "a?.b; a?.[0]; a?.(); a?.b.c?.(1); a ?? b; a ||= b; a &&= b; a ??= b; a **= 2; a >>>= 1; a >>= 1; a <<= 1; a >= b; a > b; a >> b; a >>> b;",
        "x = `a${b}c${`d${e}`}f`; y = tag`a${1}b`; z = tag<string>`x`; w = String.raw`\\n`;",
        "f<string>(1); new Foo<string, number>(1); new Foo; new Foo.Bar<T>(); new (foo())(); if (a < b && c > (d)) {}",
        "for (let i = 0, j = 1; i < 10; i++, j--) {} for (const k in o) {} for (const v of xs) {} for await (const v of xs) {} for (;;) {} for (x of y) {} for (var q in o) {}",
        "label: for (;;) { continue label; } switch (x) { case 1: case 2: y(); break; default: z(); } do { x++; } while (x < 5); while (true) { break; } with (o) { a; }",
        "try { a(); } catch { b(); } try { a(); } catch (e: unknown) { b(e); } finally { c(); } throw new Error('x');",
        "if (a) b(); else if (c) d(); else { e(); } debugger; ;",
        "const r = /ab+c/gi.test(s) ? a / 2 / 3 : /[/]\\//u; const q = a / b / c; const big = 10n ** 2n + 0xFFn + 0b11n + 1_000;",
        "const n = [1_000, 0x1f, 0o17, 0b101, .5, 5., 1e3, 1E-3, 1.5e+3];",
        "export default class {} ",
        "export default function () {} ",
        "export default async function* named() {}",
        "export default abstract class X {}",
        "export default interface Foo {}",
        "export default 1 + 2;",
        "export const a = 1, b = 2; export let c; export var d; export function e() {} export class F {} export enum G { A } export const enum H { A } export interface I {} export type J = 1; export abstract class K {} export async function l() {} export declare const m: number;",
        "import a, { b, c as d, type e, type f as g } from 'x'; import * as ns from 'y'; import h, * as ns2 from 'z'; import type { T } from 't'; import type D from 'd'; import 'side'; import json from './x.json' with { type: 'json' };",
        "export { a, b as c, type d, 'str' as e }; export { f } from 'g'; export * from 'h'; export * as i from 'j'; export type { K } from 'k'; export type * from 'l';",
        "const m = await import('./x.js'); const u = import.meta.url; function F() { new.target; }",
        "enum E { A, B = 1, C = B << 1, 'D-1' = 'x', F = A | B } const enum CE { A } declare enum DE { A } declare const x: number; declare function f(): void; declare class C { m(): void; }",
        "class A { @dec x = 1; @dec() @other.thing(1) m() {} @(foo.bar) static s = 1; } @a @b(1) export class B {} export @c class D {}",
        "@a class Z {} @a() export default class {}",
        "function* g() { const x = yield 1; yield* other(); yield; } async function* ag() { for await (const x of y) yield x; }",
        "const f = function* () {}; const h = async function () {}; const k = class Named extends Base {};",
        "let x: Array<Array<number>>= []; let y: Map<string, Array<number>> = new Map(); let z: A<B<C<D>>>;",
        "var yield_ = 1; let async = 2; async = 3; let of = 1; let get = 1, set = 2, type = 3, as = 4, from = 5, declare = 6, abstract = 7, readonly = 8, namespace = 9, module = 10;",
        "type = 5; declare = 1; abstract; readonly = 2;",
        "class C { get = 1; set = 2; static = 3; async = 4; readonly = 5; type = 6; get x() { return 1; } static async *[Symbol.iterator]() {} 'quoted'() {} 123() {} #priv() {} static #sp = 1; }",
        "class C { constructor(); constructor(a?: number) {} m(): void; m(a?: number) {} }",
        "const x = a ? (b) : c; const y = a ? (b) => c : d; const z = a ? b : (c) => d; const t = a ? (x: number) => x : (y: number) => y;",
        "const x = (a, b); const y = (a); const z = ((a)); const w = (a = 1, b = 2);",
        "label: { break label; } x: y: z();",
        "a\n++b\nc\n--d",
        "const o = { async, get, set, static: 1, await: 2, yield: 3, of: 4 };",
        "export {}; type X = { a: 1 }; let v: X['a'];",
        "if (x) { class Local {} } const arrowObj = () => ({ a: 1 }); const nested = () => () => () => 1;",
        "let u = void 0, t = typeof x === 'undefined', d = delete o.p, n = -x, p = +x, b = !x, bi = ~x, nn = - -x, pp = + +x;",
        "x = a ? b : c ? d : e; y = (a, b, c); z = a || b && c ?? d;",
        "class A<T> { static create<T>(): A<T> { return new A<T>(); } m<U extends T>(u: U): U { return u; } }",
        "function f(x: number): x is 1; function g(this: void) {}",
        "let fn: typeof f<string>; let q: Foo<typeof x>;",
        "type G = Promise<ReturnType<typeof setTimeout>>;",
        "let a: { (x: number): string; new (x: number): Foo; readonly [k: string]: any; m?(): void };",
        "namespaceLike.x = 1; moduleLike.y = 2; const namespace = 1; namespace.a = 1;",
        "const re = a++ / 2; const re2 = (a) / 2; const re3 = a[0] / 2; const re4 = x\n/ y / z;",
        "var s = 'it\\'s'; var t = \"\\u{1F600}\\x41\\u0041\\n\"; var u = '\\\n';",
        "#!/usr/bin/env node\nconsole.log(1);",
        "class A { @dec<A>((x) => x) m() {} y: NonNullable<typeof this._z>['k']; }",
    };

    [Theory]
    [MemberData(nameof(Snippets))]
    public void Parses_everyday_ts_without_diagnostics(string src) => T.Ok(src);

    [Fact]
    public void Class_members_carry_modifiers_types_and_access()
    {
        var f = T.Ok("class A extends B<string> implements C { private readonly x: number = 1; static #p = 2; protected m(a: string): void {} public get g(): number { return 1; } constructor(private readonly n: string, public k = 3) { super(); } }");
        var c = f.First<ClassDeclaration>();
        Assert.Equal("A", c.Name!.Name);
        Assert.Equal("B", Assert.IsType<Identifier>(c.Extends!.Expression).Name);
        Assert.Single(c.Extends.TypeArguments);
        Assert.Single(c.Implements);
        var x = c.Members.OfType<PropertyDeclaration>().First(p => p.Name is Identifier { Name: "x" });
        Assert.Equal(Modifiers.Private, x.Access);
        Assert.True(x.IsReadonly);
        Assert.IsType<KeywordType>(x.Type);
        Assert.IsType<LiteralExpression>(x.Initializer);
        var p = c.Members.OfType<PropertyDeclaration>().First(p => p.Name is PrivateIdentifier);
        Assert.True(p.IsStatic);
        Assert.Equal(Modifiers.Protected, c.Members.OfType<MethodDeclaration>().Single().Access);
        var g = c.Members.OfType<AccessorDeclaration>().Single();
        Assert.True(g.IsGetter);
        Assert.Equal(Modifiers.Public, g.Access);
        var ctor = c.Members.OfType<ConstructorDeclaration>().Single();
        Assert.Collection(ctor.Parameters,
            a => { Assert.True(a.IsParameterProperty); Assert.Equal(Modifiers.Private, a.Access); Assert.True(a.IsReadonly); },
            b => { Assert.True(b.IsParameterProperty); Assert.Equal(Modifiers.Public, b.Access); Assert.NotNull(b.Initializer); });
    }

    [Fact]
    public void Generics_keep_constraints_and_defaults()
    {
        var f = T.Ok("function f<T extends keyof U, U = {}, const V = string>(a: T): U {}");
        var fn = f.First<FunctionDeclaration>();
        Assert.Equal(3, fn.TypeParameters.Count);
        Assert.IsType<TypeOperator>(fn.TypeParameters[0].Constraint);
        Assert.IsType<TypeLiteral>(fn.TypeParameters[1].Default);
        Assert.True(fn.TypeParameters[2].IsConst);
    }

    [Fact]
    public void Types_have_the_right_shape()
    {
        var f = T.Ok("type A = string | number & X[] | [a: 1, b?: 2, ...C[]] | 'lit' | -1 | (() => void) | { a: 1 } | typeof q | Foo.Bar<T>;");
        var alias = f.First<TypeAliasDeclaration>();
        var u = Assert.IsType<UnionType>(alias.Type);
        Assert.Equal(9, u.Types.Count);
        var inter = Assert.IsType<IntersectionType>(u.Types[1]);
        Assert.IsType<ArrayType>(inter.Types[1]);
        var tup = Assert.IsType<TupleType>(u.Types[2]);
        Assert.Equal("a", tup.Elements[0].Label!.Name);
        Assert.True(tup.Elements[1].IsOptional);
        Assert.True(tup.Elements[2].IsRest);
        Assert.IsType<LiteralType>(u.Types[3]);
        var neg = Assert.IsType<LiteralType>(u.Types[4]);
        Assert.IsType<UnaryExpression>(neg.Literal);
        Assert.IsType<ParenthesizedType>(u.Types[5]);
        Assert.IsType<TypeLiteral>(u.Types[6]);
        Assert.IsType<TypeQuery>(u.Types[7]);
        var r = Assert.IsType<TypeReferenceType>(u.Types[8]);
        Assert.Equal("Foo.Bar", r.NameText);
    }

    [Fact]
    public void Expression_forms_are_distinguished()
    {
        var f = T.Ok("x = a as T; y = b satisfies U; z = c!; w = <V>d; q = e?.f?.[0]?.(); r = g ?? h; s = i<string>(1);");
        var kinds = f.Statements.Cast<ExpressionStatement>().Select(s => ((AssignmentExpression)s.Expression).Right.GetType()).ToList();
        Assert.Equal(
            [typeof(AsExpression), typeof(SatisfiesExpression), typeof(NonNullExpression), typeof(TypeAssertionExpression), typeof(CallExpression), typeof(BinaryExpression), typeof(CallExpression)],
            kinds);
        var chain = (CallExpression)((AssignmentExpression)((ExpressionStatement)f.Statements[4]).Expression).Right;
        Assert.True(chain.IsOptional);
        var generic = (CallExpression)((AssignmentExpression)((ExpressionStatement)f.Statements[6]).Expression).Right;
        Assert.Single(generic.TypeArguments);
    }

    [Fact]
    public void Compound_greater_than_operators_and_generic_close_do_not_confuse()
    {
        var f = T.Ok("let a: Array<Array<number>>= []; b >>= 1; c = d >>> 2 >= 3; e = f < g > h;");
        Assert.Equal(4, f.Statements.Count);
        var b = (AssignmentExpression)((ExpressionStatement)f.Statements[1]).Expression;
        Assert.Equal(">>=", b.Operator);
    }

    [Fact]
    public void Regex_vs_division_is_decided_by_position()
    {
        var f = T.Ok("a = b / c / d; e = /x\\/y[/]/g; f = (g) / 2; h = i++ / 2;");
        var e = (AssignmentExpression)((ExpressionStatement)f.Statements[1]).Expression;
        Assert.Equal(LiteralKind.Regex, Assert.IsType<LiteralExpression>(e.Right).Kind);
        var a = (AssignmentExpression)((ExpressionStatement)f.Statements[0]).Expression;
        Assert.IsType<BinaryExpression>(a.Right);
    }

    [Fact]
    public void Template_literals_keep_cooked_and_raw_and_nest()
    {
        var f = T.Ok("x = `a\\n${1 + `n${2}`}b`;");
        var t = (TemplateExpression)((AssignmentExpression)((ExpressionStatement)f.Statements[0]).Expression).Right;
        Assert.Equal(2, t.Quasis.Count);
        Assert.Equal("a\n", t.Quasis[0].Cooked);
        Assert.Equal("a\\n", t.Quasis[0].Raw);
        Assert.Single(t.Expressions);
    }

    [Fact]
    public void Every_node_has_line_column_and_utf16_offsets()
    {
        string src = "const a = 1;\n  class B {\n    m(x: number) { return x + 1; }\n  }\n";
        var f = T.Ok(src);
        var cls = f.First<ClassDeclaration>();
        Assert.Equal(2, cls.Span.Line);
        Assert.Equal(3, cls.Span.Column);
        Assert.Equal("class B {\n    m(x: number) { return x + 1; }\n  }", f.File.Slice(cls.Span));
        var m = cls.Members.OfType<MethodDeclaration>().Single();
        Assert.Equal((3, 5), (m.Span.Line, m.Span.Column));
        var ret = (ReturnStatement)m.Body!.Statements[0];
        Assert.Equal("return x + 1;", f.File.Slice(ret.Span));
        Assert.Equal((3, 20), (ret.Span.Line, ret.Span.Column));
        Assert.Equal(3, f.File.EndOf(ret.Span).Line);
        Assert.Equal("number", f.File.Slice(m.Parameters[0].Type!.Span));
    }

    [Fact]
    public void Spans_are_utf16_offsets_with_astral_and_crlf_input()
    {
        string src = "const s = \"\U0001F600\";\r\nlet t = 1;";
        var f = T.Ok(src);
        var second = (VariableStatement)f.Statements[1];
        Assert.Equal(2, second.Span.Line);
        Assert.Equal(1, second.Span.Column);
        Assert.Equal(src.IndexOf("let", StringComparison.Ordinal), second.Span.Start);
    }

    [Fact]
    public void Top_level_await_and_await_as_identifier_in_plain_functions()
    {
        var f = T.Ok("const x = await foo(); function g() { var await = 1; return await; } async function h() { await 1; }");
        var decl = (VariableStatement)f.Statements[0];
        Assert.IsType<AwaitExpression>(decl.List.Declarations[0].Initializer);
    }

    [Fact]
    public void Value_references_ignore_type_positions()
    {
        var f = T.Ok("import { A, B, C } from 'x'; let v: A = new B(); type T = C;");
        Assert.Contains("B", f.ValueReferences);
        Assert.DoesNotContain("A", f.ValueReferences);
        Assert.DoesNotContain("C", f.ValueReferences);
    }
}
