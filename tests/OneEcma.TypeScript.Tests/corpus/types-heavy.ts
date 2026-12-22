export interface A<T = string, U extends object = {}> { x: T; y?: U; readonly [k: string]: unknown; }
export type Fn = (a: number, ...rest: string[]) => void;
export type Ctor<T> = new (...args: any[]) => T;
export type AbstractCtor = abstract new () => object;
export type Obj = { a: number; b?: string, c(): void; readonly d: string[] };
export type U = keyof A extends never ? 1 : 2;
type Tup = readonly [a: number, b?: string, ...c: boolean[]];
type Idx = A["x"][number];
type Q = typeof import("./x");
type Imp = import("./y").Foo<string>;
function assertIsString(x: unknown): asserts x is string {}
function isStr(this: Window, x: unknown): x is string { return typeof x === "string"; }
let t: typeof globalThis;
let un: unique symbol;
let arr: Array<Array<number>>= [];
let fnType: ((a: number) => void) | null = null;
class G<in out T, const U> {}
