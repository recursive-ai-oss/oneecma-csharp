// expect: 3|1|2|-1|2,4,6|a_b_c1+2
function pick<T extends object, K extends keyof T>(o: T, k: K): T[K] { return o[k]; }
const o = { a: { b: [1, 2, 3] }, n: null as string | null };
const { a: { b: [first, ...others] } } = o;
const len = o.n?.length ?? -1;
const v = (o.a.b as number[])!.map((x): number => x * 2) satisfies number[];
const tpl = ((s: TemplateStringsArray, ...xs: number[]) => s.raw.join("_") + xs.join("+"))`a${1}b${2}c`;
[pick(o.a, "b").length, first, others.length, len, v.join(), tpl].join("|")
